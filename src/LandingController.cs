using System;
using KSP.UI.Screens;
using ModuleWheels;
using UnityEngine;

namespace NavPilot
{
    public enum LandingPhase
    {
        Idle,
        Preparing,
        Braking,
        PoweredDescent,
        Done,
        Failed
    }

    /// <summary>
    /// Simple automatic landing for airless bodies. Starting from a bound orbit
    /// around the target, the controller:
    ///   1. makes sure a powered stage is active (using the same conservative
    ///      auto-staging as the maneuver executor),
    ///   2. brakes surface velocity with full-thrust retrograde thrust,
    ///   3. switches to throttle-controlled retro-propulsive descent: it stays
    ///      retrograde to the surface-relative velocity and tracks a safe speed
    ///      envelope until touchdown. It never switches to a separate
    ///      radial-out/vertical-drop phase.
    ///
    /// The approach is deliberately conservative and only supports bodies
    /// without atmosphere. It requires SAS modes and a thrust-to-weight ratio
    /// comfortably above one.
    /// </summary>
    public class LandingController
    {
        // Switch from full-thrust braking to throttle-controlled powered
        // descent early enough that the final phase is a true retro-propulsive
        // descent, not a stop-and-drop-vertically manoeuvre.
        private const double HorizontalBrakeThreshold = 20.0;
        private const double StageSettleSeconds = 0.35;
        private const double StageTimeoutSeconds = 20.0;
        private const double StatusIntervalSeconds = 0.2;
        private const double ZeroThrustGraceSeconds = 5.0;

        private readonly Vessel _vessel;
        private readonly bool _autoStage;

        private LandingPhase _phase = LandingPhase.Idle;
        private string _status = "";
        private double _throttle;
        private double _phaseStartedRealTime;
        private double _nextStatusRealTime;
        private double _nextAutoStageRealTime;
        private double _stageWaitStartedRealTime = -1.0;
        private double _stageSettleUntilRealTime = -1.0;
        private bool _controlError;
        private string _controlErrorText = "";

        private bool _flyByWireBound;
        private bool _sasSaved;
        private bool _savedSasEnabled;
        private VesselAutopilot.AutopilotMode _savedSasMode;
        private bool _speedModeSaved;
        private FlightGlobals.SpeedDisplayModes _savedSpeedMode;
        private bool _attitudeControlOk = true;
        private double _sasRecoveryStartedRealTime = -1.0;
        private bool _sasRecoveryLogged;
        private double _zeroThrustStartedRealTime = -1.0;
        private int _lastLoggedAltitudeBand = 99;

        public LandingController(Vessel vessel, bool autoStage)
        {
            _vessel = vessel;
            _autoStage = autoStage;
        }

        public LandingPhase Phase
        {
            get { return _phase; }
        }

        public bool IsActive
        {
            get
            {
                return _phase == LandingPhase.Preparing || _phase == LandingPhase.Braking ||
                       _phase == LandingPhase.PoweredDescent;
            }
        }

        public bool IsComplete
        {
            get { return _phase == LandingPhase.Done; }
        }

        public bool IsFailed
        {
            get { return _phase == LandingPhase.Failed; }
        }

        public string Status
        {
            get { return _status; }
        }

        public static bool IsSupportedBody(CelestialBody body, out string error)
        {
            error = null;
            if (body == null)
            {
                error = "没有可用的目标天体。";
                return false;
            }
            if (body.isStar)
            {
                error = "自动着陆当前不支持恒星。";
                return false;
            }
            if (!body.hasSolidSurface)
            {
                error = "该天体没有固体表面，无法自动着陆。";
                return false;
            }
            if (body.atmosphere || body.atmosphereDepth > 0.0)
            {
                error = "自动着陆当前仅支持无大气天体；有大气天体请使用降落伞或手动着陆。";
                return false;
            }
            return true;
        }

        public void Start()
        {
            try
            {
                StartInternal();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Fail("自动着陆启动出错：" + ex.Message);
            }
        }

        private void StartInternal()
        {
            if (_vessel == null || _vessel.mainBody == null || _vessel.orbit == null)
            {
                Fail("没有可用的飞船或轨道。");
                return;
            }
            string supportError;
            if (!IsSupportedBody(_vessel.mainBody, out supportError))
            {
                Fail(supportError);
                return;
            }
            if (!_vessel.IsControllable)
            {
                Fail("飞船当前不可控，无法自动着陆。");
                return;
            }
            if (_vessel.Landed || _vessel.Splashed)
            {
                _phase = LandingPhase.Done;
                _status = "飞船已经着陆。";
                return;
            }
            if (_vessel.situation != Vessel.Situations.ORBITING &&
                _vessel.situation != Vessel.Situations.SUB_ORBITAL)
            {
                Fail("自动着陆需要飞船处于环绕或亚轨道状态（当前：" +
                     MissionPlanner.DescribeSituation(_vessel.situation) + "）。");
                return;
            }
            if (_vessel.Autopilot == null)
            {
                Fail("飞船没有可用的 SAS 自动驾驶。");
                return;
            }

            StopWarp();
            _phase = LandingPhase.Preparing;
            _phaseStartedRealTime = Time.realtimeSinceStartup;
            _stageWaitStartedRealTime = -1.0;
            _nextStatusRealTime = 0.0;
            _controlError = false;
            _sasSaved = false;
            _speedModeSaved = false;
            _attitudeControlOk = true;
            _sasRecoveryStartedRealTime = -1.0;
            _sasRecoveryLogged = false;
            _zeroThrustStartedRealTime = -1.0;
            _stageSettleUntilRealTime = -1.0;
            _lastLoggedAltitudeBand = 99;
            _flyByWireBound = true;
            _vessel.OnFlyByWire += OnFlyByWire;
            _throttle = 0.0;
            _status = "自动着陆：正在准备发动机级…";
            Debug.Log("[NavPilot] Landing started at " +
                      BodyTransferPlanner.DisplayName(_vessel.mainBody));
        }

        /// <summary>Physics-time throttle control. Attitude is handled by stock SAS modes.</summary>
        public void FixedUpdate()
        {
            if (_phase == LandingPhase.Braking)
            {
                _throttle = _attitudeControlOk ? 1.0 : 0.0;
                return;
            }
            if (_phase != LandingPhase.PoweredDescent || _vessel == null)
            {
                _throttle = 0.0;
                return;
            }
            if (!_attitudeControlOk)
            {
                _throttle = 0.0;
                return;
            }
            _throttle = ComputePoweredDescentThrottle();
        }

        public void Update(Vessel activeVessel)
        {
            if (!IsActive)
            {
                return;
            }
            try
            {
                if (_vessel == null || activeVessel != _vessel)
                {
                    Fail("活动飞船已切换，自动着陆已停止。");
                    return;
                }
                if (!_vessel.IsControllable)
                {
                    Fail("飞船失去控制，自动着陆已停止。");
                    return;
                }
                if (_vessel.mainBody == null)
                {
                    Fail("目标天体不可用。");
                    return;
                }
                if (_vessel.Landed || _vessel.Splashed)
                {
                    FinishLanded();
                    return;
                }

                switch (_phase)
                {
                    case LandingPhase.Preparing:
                        UpdatePreparing();
                        break;
                    case LandingPhase.Braking:
                        UpdateBraking();
                        break;
                    case LandingPhase.PoweredDescent:
                        UpdatePoweredDescent();
                        break;
                }
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Fail("自动着陆状态机出错：" + ex.Message);
            }
        }

        public void Stop(string reason)
        {
            if (IsActive)
            {
                ReleaseControl();
            }
            _phase = LandingPhase.Idle;
            _status = reason;
        }

        private void UpdatePreparing()
        {
            double realNow = Time.realtimeSinceStartup;
            if (realNow - _phaseStartedRealTime > StageTimeoutSeconds)
            {
                Fail("准备着陆发动机超时。");
                return;
            }
            if (StagingHelper.NeedsStaging(_vessel))
            {
                if (!_autoStage)
                {
                    Fail("当前级已耗尽，自动分级未启用，无法继续自动着陆。");
                    return;
                }
                if (_stageWaitStartedRealTime < 0.0)
                {
                    _stageWaitStartedRealTime = realNow;
                }
                if (realNow - _stageWaitStartedRealTime > StageTimeoutSeconds)
                {
                    Fail("自动分级等待超时，无法为着陆准备可用发动机级。");
                    return;
                }
                if (realNow >= _nextAutoStageRealTime)
                {
                    bool staged = StagingHelper.TryStageNext(_vessel);
                    _nextAutoStageRealTime = realNow + (staged ? 0.8 : 0.3);
                    if (staged)
                    {
                        _stageSettleUntilRealTime = realNow + StageSettleSeconds;
                    }
                }
                SetStatusThrottled("自动着陆：正在切换到可用发动机级…");
                return;
            }

            if (realNow < _stageSettleUntilRealTime)
            {
                SetStatusThrottled("自动着陆：发动机级切换中…");
                return;
            }

            double oldMass = _vessel.totalMass;
            double thrust = StagingHelper.GetIgnitedThrust(_vessel);
            if (thrust <= 0.0 || oldMass <= 0.0)
            {
                Fail("没有可用的点火发动机，无法自动着陆。");
                return;
            }

            double surfaceSpeed = _vessel.srf_velocity.magnitude;
            double g = GetLocalGravity();
            double maxAccel = thrust / oldMass;
            if (maxAccel <= g * 1.05)
            {
                Fail(string.Format(
                    "当前级推重比不足，无法安全自动着陆（推力加速度约 {0:0.0} m/s²，重力约 {1:0.0} m/s²）。",
                    maxAccel, g));
                return;
            }

            // Estimate how much altitude the brake + vertical arrest can consume.
            // The formula ignores the helpful upward component of retrograde
            // thrust, so it is conservative.
            double upAxisSpeed = Vector3d.Dot(_vessel.srf_velocity, _vessel.upAxis);
            double horizontalSpeed = Math.Sqrt(Math.Max(0.0,
                surfaceSpeed * surfaceSpeed - upAxisSpeed * upAxisSpeed));
            double brakeTime = horizontalSpeed / Math.Max(0.05, maxAccel);
            double netAccel = maxAccel - g;
            if (netAccel <= 0.05)
            {
                Fail("当前级无法抵消重力，无法自动着陆。");
                return;
            }
            double verticalSpeedAtHandover = Math.Abs(upAxisSpeed) + g * brakeTime;
            double fallDuringBrake = Math.Abs(upAxisSpeed) * brakeTime +
                                     0.5 * g * brakeTime * brakeTime;
            double fallDuringArrest = verticalSpeedAtHandover * verticalSpeedAtHandover /
                                      (2.0 * netAccel);
            double requiredAltitude = 1.5 * (fallDuringBrake + fallDuringArrest) + 1000.0;
            double radarAltitude = _vessel.radarAltitude;
            if (radarAltitude < requiredAltitude)
            {
                Fail(string.Format(
                    "当前轨道高度不足以完成安全动力制动（约 {0:0.0} km，建议至少 {1:0.0} km）。",
                    radarAltitude / 1000.0, requiredAltitude / 1000.0));
                return;
            }

            if (!EnableSas(FlightGlobals.SpeedDisplayModes.Surface, VesselAutopilot.AutopilotMode.Retrograde))
            {
                return;
            }
            _phase = LandingPhase.Braking;
            _phaseStartedRealTime = realNow;
            _throttle = 1.0;
            _status = "自动着陆：正在制动并消除水平速度…";
        }

        private void UpdateBraking()
        {
            EnsureStageDuringDescent();
            if (_phase == LandingPhase.Failed)
            {
                return;
            }
            double brakeThrust = StagingHelper.GetIgnitedThrust(_vessel);
            if (brakeThrust <= 0.0)
            {
                double realNow = Time.realtimeSinceStartup;
                if (_zeroThrustStartedRealTime < 0.0)
                {
                    _zeroThrustStartedRealTime = realNow;
                    Debug.LogWarning("[NavPilot] Braking thrust lost; waiting for a usable stage.");
                    LogLandingState("braking thrust lost");
                }
                if (_autoStage &&
                    (realNow < _stageSettleUntilRealTime ||
                     realNow - _zeroThrustStartedRealTime < ZeroThrustGraceSeconds))
                {
                    SetStatusThrottled("自动着陆：已切换发动机级，正在等待推力恢复…");
                    return;
                }
                Fail("制动阶段没有可用的发动机推力，自动着陆已停止。");
                return;
            }
            _zeroThrustStartedRealTime = -1.0;
            if (!EnsureSasMode(VesselAutopilot.AutopilotMode.Retrograde))
            {
                return;
            }

            double vUp;
            double horizontalSpeed;
            GetSurfaceComponents(out vUp, out horizontalSpeed);
            if (horizontalSpeed <= HorizontalBrakeThreshold)
            {
                EnterPoweredDescent();
                return;
            }
            if (_vessel.radarAltitude < 2000.0 && horizontalSpeed > 80.0)
            {
                Fail("制动阶段高度过低且水平速度仍然过大，已中止自动着陆。");
                return;
            }
            if (Time.realtimeSinceStartup >= _nextStatusRealTime)
            {
                _nextStatusRealTime = Time.realtimeSinceStartup + StatusIntervalSeconds;
                _status = string.Format(
                    "自动着陆：制动中，高度 {0:0.0} km，水平速度 {1:0.0} m/s。",
                    _vessel.radarAltitude / 1000.0, horizontalSpeed);
            }
        }

        private void UpdatePoweredDescent()
        {
            EnsureStageDuringDescent();
            if (_phase == LandingPhase.Failed)
            {
                return;
            }
            // Stay retrograde to the surface velocity for the entire descent.
            // The engine therefore always reverses the actual motion vector;
            // as the trajectory steepens the same mode naturally points the
            // nose upward instead of asking for a separate vertical-drop phase.
            if (!EnsureSasMode(VesselAutopilot.AutopilotMode.Retrograde))
            {
                return;
            }
            if (_controlError)
            {
                double realNow = Time.realtimeSinceStartup;
                if (_zeroThrustStartedRealTime >= 0.0 && _autoStage &&
                    (realNow < _stageSettleUntilRealTime ||
                     realNow - _zeroThrustStartedRealTime < ZeroThrustGraceSeconds))
                {
                    SetStatusThrottled("自动着陆：已切换发动机级，正在等待推力恢复…");
                    return;
                }
                LogLandingState("powered descent control failure");
                Fail(_controlErrorText);
                return;
            }
            double altitude = _vessel.radarAltitude;
            int band = altitude > 5000.0 ? 5 : (altitude > 1000.0 ? 4 : (altitude > 200.0 ? 3 : (altitude > 50.0 ? 2 : 1)));
            if (band != _lastLoggedAltitudeBand)
            {
                _lastLoggedAltitudeBand = band;
                LogLandingState("powered descent altitude band " + band);
            }
            if (Time.realtimeSinceStartup >= _nextStatusRealTime)
            {
                _nextStatusRealTime = Time.realtimeSinceStartup + StatusIntervalSeconds;
                _status = string.Format(
                    "自动着陆：反推软着陆中，高度 {0:0.0} km，速度 {1:0.0} m/s。",
                    _vessel.radarAltitude / 1000.0, _vessel.srf_velocity.magnitude);
            }
        }

        private void EnsureStageDuringDescent()
        {
            if (!StagingHelper.NeedsStaging(_vessel))
            {
                _stageWaitStartedRealTime = -1.0;
                return;
            }
            if (!_autoStage)
            {
                Fail("当前级已耗尽，自动分级未启用，自动着陆无法继续。");
                return;
            }
            double realNow = Time.realtimeSinceStartup;
            if (_stageWaitStartedRealTime < 0.0)
            {
                _stageWaitStartedRealTime = realNow;
            }
            if (realNow - _stageWaitStartedRealTime > StageTimeoutSeconds)
            {
                Fail("自动分级等待超时，自动着陆无法继续。");
                return;
            }
            if (realNow >= _nextAutoStageRealTime)
            {
                bool staged = StagingHelper.TryStageNext(_vessel);
                _nextAutoStageRealTime = realNow + (staged ? 0.8 : 0.3);
                if (staged)
                {
                    _stageSettleUntilRealTime = realNow + StageSettleSeconds;
                    Debug.Log("[NavPilot] Landing staged during descent to stage " +
                              StageManager.CurrentStage + ". Waiting for thrust settle.");
                }
            }
        }

        private void EnterPoweredDescent()
        {
            if (!EnableSas(FlightGlobals.SpeedDisplayModes.Surface,
                    VesselAutopilot.AutopilotMode.Retrograde))
            {
                return;
            }
            DeployLandingGear();
            _phase = LandingPhase.PoweredDescent;
            _phaseStartedRealTime = Time.realtimeSinceStartup;
            _throttle = 0.0;
            _status = "自动着陆：已进入反推软着陆段，持续对准逆行方向减速…";
            Debug.Log("[NavPilot] Landing powered descent phase at radar altitude " +
                      (_vessel.radarAltitude / 1000.0).ToString("0.0") + " km");
        }

        private double ComputePoweredDescentThrottle()
        {
            _controlError = false;
            _controlErrorText = "";
            if (_phase != LandingPhase.PoweredDescent || _vessel == null)
            {
                return 0.0;
            }
            double mass = _vessel.totalMass;
            double thrust = StagingHelper.GetIgnitedThrust(_vessel);
            if (mass <= 0.0 || thrust <= 0.0)
            {
                if (_zeroThrustStartedRealTime < 0.0)
                {
                    _zeroThrustStartedRealTime = Time.realtimeSinceStartup;
                    Debug.LogWarning("[NavPilot] Powered-descent thrust lost; waiting for a usable stage.");
                    LogLandingState("powered descent thrust lost");
                }
                _controlError = true;
                _controlErrorText = "着陆发动机没有推力（可能燃料耗尽或未点火）。";
                return 0.0;
            }
            _zeroThrustStartedRealTime = -1.0;
            double maxAccel = thrust / mass;
            double g = GetLocalGravity();
            double netAccel = maxAccel - g;
            if (netAccel <= 0.05)
            {
                _controlError = true;
                _controlErrorText = "着陆级推重比不足，无法维持可控反推缓降。";
                return 0.0;
            }

            double altitude = _vessel.radarAltitude;
            if (altitude < 0.0)
            {
                altitude = 0.0;
            }
            // Desired total surface speed (the speed at which the retrograde
            // thrust must be applied to arrive softly). The altitude tiers are
            // capped by the same conservative stopping-distance envelope used
            // by the old vertical controller, but here the law controls the
            // magnitude of the entire velocity vector, not just vertical speed.
            double targetSpeed;
            if (altitude > 5000.0)
            {
                targetSpeed = 150.0;
            }
            else if (altitude > 1000.0)
            {
                targetSpeed = 80.0;
            }
            else if (altitude > 200.0)
            {
                targetSpeed = 25.0;
            }
            else if (altitude > 50.0)
            {
                targetSpeed = 8.0;
            }
            else
            {
                targetSpeed = 2.0;
            }

            double stoppingLimit = Math.Sqrt(2.0 * netAccel * Math.Max(1.0, altitude)) * 0.75;
            if (stoppingLimit > 0.0)
            {
                targetSpeed = Math.Min(targetSpeed, stoppingLimit);
            }
            if (altitude < 50.0)
            {
                targetSpeed = Math.Min(targetSpeed, 2.5);
            }
            if (targetSpeed < 1.0)
            {
                targetSpeed = 1.0;
            }

            double vUp;
            double horizontalSpeed;
            GetSurfaceComponents(out vUp, out horizontalSpeed);
            double speed = _vessel.srf_velocity.magnitude;
            if (speed < 0.0001)
            {
                speed = Math.Sqrt(vUp * vUp + horizontalSpeed * horizontalSpeed);
            }
            const double responseTime = 1.5;
            double desiredSpeedRate = (targetSpeed - speed) / responseTime;
            // Gravity accelerates (positive) or decelerates (negative) the
            // speed along the current motion vector by -g * (vUp / speed).
            // Retrograde thrust always gives a negative rate -a_throttle.
            double gravityAlongVelocity = speed > 0.25 ? -g * (vUp / speed) : g;
            double requiredThrustAccel = gravityAlongVelocity - desiredSpeedRate;
            double throttle = requiredThrustAccel / maxAccel;
            if (double.IsNaN(throttle) || double.IsInfinity(throttle))
            {
                return 0.0;
            }
            if (throttle < 0.0)
            {
                throttle = 0.0;
            }
            else if (throttle > 1.0)
            {
                throttle = 1.0;
            }
            return throttle;
        }

        private bool EnableSas(FlightGlobals.SpeedDisplayModes speedMode,
            VesselAutopilot.AutopilotMode mode)
        {
            SaveSasState();
            FlightGlobals.SetSpeedMode(speedMode);
            if (!_vessel.Autopilot.CanSetMode(mode))
            {
                Fail("SAS 模式不可用：" + mode + "。");
                return false;
            }
            bool enabled = _vessel.Autopilot.Enable(mode);
            if (!enabled || !_vessel.Autopilot.Enabled || _vessel.Autopilot.Mode != mode)
            {
                // Enter the new phase without thrust and let EnsureSasMode()
                // retry. KSP can briefly reject a mode change at a phase edge.
                _attitudeControlOk = false;
                _sasRecoveryStartedRealTime = -1.0;
                _sasRecoveryLogged = false;
                Debug.LogWarning("[NavPilot] Landing SAS mode not confirmed yet: " + mode +
                                 "; will retry with throttle at zero.");
                return true;
            }
            _attitudeControlOk = true;
            _sasRecoveryStartedRealTime = -1.0;
            _sasRecoveryLogged = false;
            return true;
        }

        /// <summary>
        /// Treat a stock SAS mode change as a recoverable event. Reassert the
        /// expected mode for a short grace period while cutting throttle; only
        /// fail if the mode genuinely cannot be restored.
        /// </summary>
        private bool EnsureSasMode(VesselAutopilot.AutopilotMode expected)
        {
            VesselAutopilot autopilot = _vessel != null ? _vessel.Autopilot : null;
            if (autopilot != null && autopilot.Enabled && autopilot.Mode == expected)
            {
                if (_sasRecoveryStartedRealTime >= 0.0)
                {
                    Debug.Log("[NavPilot] Landing SAS mode restored: " + expected);
                }
                _attitudeControlOk = true;
                _sasRecoveryStartedRealTime = -1.0;
                _sasRecoveryLogged = false;
                return true;
            }

            _attitudeControlOk = false;
            double realNow = Time.realtimeSinceStartup;
            if (_sasRecoveryStartedRealTime < 0.0)
            {
                _sasRecoveryStartedRealTime = realNow;
            }
            bool enabled = false;
            try
            {
                enabled = autopilot != null && autopilot.CanSetMode(expected) &&
                          autopilot.Enable(expected);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NavPilot] Landing SAS recovery exception: " + ex.Message);
            }
            if (enabled && autopilot.Enabled && autopilot.Mode == expected)
            {
                if (_sasRecoveryStartedRealTime >= 0.0)
                {
                    Debug.Log("[NavPilot] Landing SAS mode restored: " + expected);
                }
                _attitudeControlOk = true;
                _sasRecoveryStartedRealTime = -1.0;
                _sasRecoveryLogged = false;
                return true;
            }
            if (!_sasRecoveryLogged)
            {
                _sasRecoveryLogged = true;
                Debug.LogWarning("[NavPilot] Landing SAS mode unavailable: " + expected +
                                 "; pausing throttle and retrying.");
            }
            if (realNow - _sasRecoveryStartedRealTime > 3.0)
            {
                Fail("无法恢复 SAS 的“" + expected + "”模式，自动着陆已停止。");
                return false;
            }
            SetStatusThrottled("自动着陆：姿态控制模式暂时切换，已暂停推力并正在恢复…");
            return false;
        }

        private void OnFlyByWire(FlightCtrlState state)
        {
            state.mainThrottle = (float)_throttle;
        }

        private void SaveSasState()
        {
            if (_sasSaved)
            {
                return;
            }
            _sasSaved = true;
            _savedSasEnabled = _vessel.Autopilot.Enabled;
            _savedSasMode = _vessel.Autopilot.Mode;
            if (!_speedModeSaved)
            {
                _speedModeSaved = true;
                _savedSpeedMode = FlightGlobals.speedDisplayMode;
            }
        }

        private void ReleaseControl()
        {
            StopWarp();
            _throttle = 0.0;
            _attitudeControlOk = false;
            _sasRecoveryStartedRealTime = -1.0;
            _sasRecoveryLogged = false;
            if (_vessel != null)
            {
                if (_flyByWireBound)
                {
                    _vessel.OnFlyByWire -= OnFlyByWire;
                    _flyByWireBound = false;
                }
                if (_speedModeSaved)
                {
                    FlightGlobals.SetSpeedMode(_savedSpeedMode);
                    _speedModeSaved = false;
                }
                if (_sasSaved)
                {
                    if (_savedSasEnabled)
                    {
                        _vessel.Autopilot.Enable(_savedSasMode);
                    }
                    else
                    {
                        _vessel.Autopilot.Enabled = false;
                    }
                    _sasSaved = false;
                }
                _vessel.ctrlState.mainThrottle = 0f;
                if (FlightInputHandler.state != null)
                {
                    FlightInputHandler.state.mainThrottle = 0f;
                }
            }
        }

        private void FinishLanded()
        {
            ReleaseControl();
            _phase = LandingPhase.Done;
            string bodyName = BodyTransferPlanner.DisplayName(_vessel != null ? _vessel.mainBody : null);
            string altitudeText = "";
            if (_vessel != null)
            {
                altitudeText = string.Format(" 地形高度约 {0:0.0} km。",
                    _vessel.radarAltitude / 1000.0);
            }
            _status = "自动着陆完成：已着陆于 " + bodyName + "。" + altitudeText;
            Debug.Log("[NavPilot] Landing complete on " + bodyName);
        }

        private void Fail(string message)
        {
            if (IsActive || _flyByWireBound || _sasSaved)
            {
                ReleaseControl();
            }
            _phase = LandingPhase.Failed;
            _status = message;
            Debug.LogWarning("[NavPilot] Landing failed: " + message);
        }

        private void SetStatusThrottled(string message)
        {
            if (Time.realtimeSinceStartup >= _nextStatusRealTime)
            {
                _nextStatusRealTime = Time.realtimeSinceStartup + StatusIntervalSeconds;
                _status = message;
            }
        }

        private void LogLandingState(string tag)
        {
            if (_vessel == null)
            {
                return;
            }
            double thrust = StagingHelper.GetIgnitedThrust(_vessel);
            string dvSummary = "unavailable";
            try
            {
                VesselDeltaV dv = _vessel.VesselDeltaV;
                if (dv != null && dv.IsReady)
                {
                    var stages = dv.OperatingStageInfo;
                    dvSummary = "";
                    if (stages != null)
                    {
                        for (int i = 0; i < stages.Count; i++)
                        {
                            DeltaVStageInfo stage = stages[i];
                            if (stage == null)
                            {
                                continue;
                            }
                            dvSummary += string.Format(" [stage {0}: {1:0.0} m/s]", stage.stage,
                                GetStageDv(stage));
                        }
                    }
                    if (dvSummary.Length == 0)
                    {
                        dvSummary = "none-listed";
                    }
                }
            }
            catch (Exception ex)
            {
                dvSummary = "error:" + ex.Message;
            }
            Debug.Log(string.Format(
                "[NavPilot] Landing diagnostics ({0}): radarAlt={1:0.0} m, stage={2}, thrust={3:0.0} kN, mass={4:0.0} t, needsStaging={5}, throttle={6:0.000}, sas={7}/{8}, orbitStages={9}",
                tag, _vessel.radarAltitude, StageManager.CurrentStage, thrust, _vessel.totalMass,
                StagingHelper.NeedsStaging(_vessel), _throttle, _vessel.Autopilot != null && _vessel.Autopilot.Enabled,
                _vessel.Autopilot != null ? _vessel.Autopilot.Mode.ToString() : "none", dvSummary));
        }

        private static double GetStageDv(DeltaVStageInfo stage)
        {
            if (!double.IsNaN(stage.deltaVinVac) && !double.IsInfinity(stage.deltaVinVac) &&
                stage.deltaVinVac > 0.0)
            {
                return stage.deltaVinVac;
            }
            double actual = stage.deltaVActual;
            return double.IsNaN(actual) || double.IsInfinity(actual) ? 0.0 : actual;
        }

        private void GetSurfaceComponents(out double verticalSpeed, out double horizontalSpeed)
        {
            Vector3d surfaceVelocity = _vessel.srf_velocity;
            verticalSpeed = Vector3d.Dot(surfaceVelocity, _vessel.upAxis);
            double horizontalSquared = surfaceVelocity.sqrMagnitude - verticalSpeed * verticalSpeed;
            horizontalSpeed = Math.Sqrt(Math.Max(0.0, horizontalSquared));
        }

        private double GetLocalGravity()
        {
            double magnitude = _vessel.graviticAcceleration.magnitude;
            if (double.IsNaN(magnitude) || magnitude <= 0.0)
            {
                CelestialBody body = _vessel.mainBody;
                double radius = (body.position - _vessel.transform.position).magnitude;
                magnitude = body.gravParameter / Math.Max(1.0, radius * radius);
            }
            return magnitude;
        }

        private void DeployLandingGear()
        {
            try
            {
                for (int i = 0; i < _vessel.parts.Count; i++)
                {
                    Part part = _vessel.parts[i];
                    if (part == null || part.Modules == null)
                    {
                        continue;
                    }
                    for (int j = 0; j < part.Modules.Count; j++)
                    {
                        ModuleWheelDeployment deployment = part.Modules[j] as ModuleWheelDeployment;
                        if (deployment == null || deployment.fsm == null ||
                            deployment.st_deployed == null || deployment.st_deploying == null)
                        {
                            continue;
                        }
                        if (deployment.fsm.CurrentState == deployment.st_deployed ||
                            deployment.fsm.CurrentState == deployment.st_deploying)
                        {
                            continue;
                        }
                        deployment.EventToggle();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NavPilot] Could not deploy landing gear: " + ex.Message);
            }
        }

        private static void StopWarp()
        {
            if (TimeWarp.fetch != null)
            {
                TimeWarp.fetch.CancelAutoWarp(0, false);
                TimeWarp.SetRate(0, true, false);
            }
        }
    }
}
