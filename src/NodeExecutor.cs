using System;
using System.Collections.Generic;
using UnityEngine;

namespace NavPilot
{
    /// <summary>
    /// Executes the active vessel's maneuver nodes, in time order:
    ///   point early, warp to T-10s, fine-align with stock SAS "Maneuver", burn with stock SAS
    ///   holding the burn vector, throttle by integrating proper acceleration,
    ///   cut off on the residual delta-v, remove the node, repeat.
    ///
    /// The executor intentionally does not handle staging, RCS, ullage or
    /// engine spool compensation in v0.1.
    /// </summary>
    public class NodeExecutor
    {
        private enum Phase { Idle, Preparing, PreAligning, Warping, Aligning, Burning, Done, Error }

        // Stop auto-warp ten seconds before ignition. Pointing is started before
        // the warp so a large stack does not have to turn during these last 10 s.
        private const double WarpLeadTime = 10.0;
        private const double PreAlignToleranceDegrees = 5.0;
        private const double MaxPreAlignSeconds = 60.0;
        private const double WarpMaxTime = 8.0;
        private const double WarpMinTime = 2.5;
        private const double NoThrustTimeout = 15.0;
        private const double IgnitionAlignmentDegrees = 5.0;
        private const double IgnitionAlignmentGrace = 10.0;
        private const double BurningMisalignmentDegrees = 20.0;
        private const double BurningMisalignmentGrace = 1.0;

        private readonly List<ManeuverNode> _nodes = new List<ManeuverNode>();
        private Vessel _vessel;
        private ManeuverNode _node;
        private int _index;
        private Phase _phase = Phase.Idle;
        private string _status = "";
        private string _note = "";
        private double _burnTime;
        private double _ignitionUt;
        private double _warpTargetUt;
        private double _dvLeft;
        private double _dvInitial;
        private double _tolerance = 0.25;
        private double _burnStartedUt;
        private double _lastProgressUt;
        private bool _cutoffRequested;
        private bool _autoStage = true;
        private double _nextAutoStageRealTime;
        private double _autoStageWaitStartedRealTime = -1.0;
        private int _autoStageCount;
        private double _ignitionAlignmentWaitStartedUt = -1.0;
        private double _burningMisalignmentStartedUt = -1.0;
        private double _preAlignStartedRealTime;
        private double _sasRecoveryStartedRealTime = -1.0;
        private bool _sasRecoveryLogged;
        private bool _burnSasUnavailableLogged;
        private double _lastWarpAttemptRealTime = -1.0e9;
        private int _warpRetryCount;
        private bool _flyByWireBound;
        private bool _sasSaved;
        private bool _savedSasEnabled;
        private VesselAutopilot.AutopilotMode _savedSasMode;

        public bool IsActive
        {
            get
            {
                return _phase == Phase.Preparing || _phase == Phase.PreAligning || _phase == Phase.Warping ||
                       _phase == Phase.Aligning || _phase == Phase.Burning;
            }
        }

        public string Status
        {
            get { return _status; }
        }

        public bool Completed
        {
            get { return _phase == Phase.Done; }
        }

        public bool Failed
        {
            get { return _phase == Phase.Error; }
        }

        /// <summary>
        /// When enabled, a maneuver burn may automatically advance to the next
        /// staging step if the current stage has no usable delta-v left. It never
        /// stages a stage that still has delta-v.
        /// </summary>
        public bool AutoStage
        {
            get { return _autoStage; }
            set { _autoStage = value; }
        }

        public void ResetStatus()
        {
            if (!IsActive)
            {
                _status = "";
            }
        }

        /// <summary>Starts executing every future maneuver node of the vessel.</summary>
        public void Begin(Vessel vessel)
        {
            if (IsActive)
            {
                return;
            }

            ReleaseControl();
            _phase = Phase.Idle;
            _vessel = vessel;
            _node = null;
            _index = 0;
            _note = "";
            _autoStageWaitStartedRealTime = -1.0;
            _autoStageCount = 0;
            _nextAutoStageRealTime = 0.0;
            _ignitionAlignmentWaitStartedUt = -1.0;
            _burningMisalignmentStartedUt = -1.0;
            _preAlignStartedRealTime = -1.0;
            _sasRecoveryStartedRealTime = -1.0;
            _sasRecoveryLogged = false;
            _burnSasUnavailableLogged = false;
            _lastWarpAttemptRealTime = -1.0e9;
            _warpRetryCount = 0;
            _nodes.Clear();

            if (_vessel == null || _vessel.patchedConicSolver == null)
            {
                _phase = Phase.Error;
                _status = "没有可用的活动飞船或飞行计划。";
                return;
            }
            if (!_vessel.IsControllable)
            {
                Fail("飞船当前不可控（缺少飞行员、探测器核心或通信信号）。");
                return;
            }

            double now = Planetarium.GetUniversalTime();
            foreach (ManeuverNode node in _vessel.patchedConicSolver.maneuverNodes)
            {
                if (node != null && node.UT > now + 1.0)
                {
                    _nodes.Add(node);
                }
            }
            _nodes.Sort(delegate(ManeuverNode a, ManeuverNode b) { return a.UT.CompareTo(b.UT); });
            if (_nodes.Count == 0)
            {
                _status = "没有可执行的后续机动节点。";
                return;
            }

            StopAutoWarp();
            _vessel.OnFlyByWire += OnFlyByWire;
            _flyByWireBound = true;

            // Wait one frame before reading the stock burn-time estimate: the
            // stock NavBall writes node.startBurnIn during LateUpdate.
            _phase = Phase.Preparing;
            _status = string.Format("正在准备 {0} 个机动节点…", _nodes.Count);
        }

        public void Update()
        {
            if (_phase == Phase.Idle || _phase == Phase.Done || _phase == Phase.Error)
            {
                return;
            }
            if (_vessel == null || _vessel != FlightGlobals.ActiveVessel)
            {
                Fail("活动飞船已改变。");
                return;
            }
            if (!_vessel.IsControllable)
            {
                Fail("飞船失去控制。");
                return;
            }

            double now = Planetarium.GetUniversalTime();

            if (_phase == Phase.Preparing)
            {
                if (_index >= _nodes.Count)
                {
                    Finish();
                    return;
                }
                if (_autoStage && StagingHelper.NeedsStaging(_vessel))
                {
                    double realNow = Time.realtimeSinceStartup;
                    if (_autoStageWaitStartedRealTime < 0.0)
                    {
                        _autoStageWaitStartedRealTime = realNow;
                    }
                    if (realNow - _autoStageWaitStartedRealTime <= 12.0)
                    {
                        if (realNow >= _nextAutoStageRealTime)
                        {
                            bool staged = StagingHelper.TryStageNext(_vessel);
                            _nextAutoStageRealTime = realNow + (staged ? 0.8 : 0.3);
                        }
                        _status = "当前级已耗尽，正在自动分级…";
                        return;
                    }
                }
                else
                {
                    _autoStageWaitStartedRealTime = -1.0;
                }
                BeginNode(_index);
                return;
            }

            if (_node == null || _vessel.patchedConicSolver == null ||
                !_vessel.patchedConicSolver.maneuverNodes.Contains(_node))
            {
                Fail("机动节点已消失。");
                return;
            }

            if (_phase == Phase.PreAligning)
            {
                StopAutoWarp();
                if (!EnsureManeuverSas("预对准"))
                {
                    if (_phase == Phase.Error)
                    {
                        return;
                    }
                    _status = "正在恢复姿态控制，预对准继续…";
                    return;
                }
                double preAlignAngle;
                int preAlignEngines;
                bool preAlignKnown = TryGetThrustAlignment(out preAlignAngle, out preAlignEngines);
                double preAlignElapsed = Time.realtimeSinceStartup - _preAlignStartedRealTime;
                if ((preAlignKnown && preAlignAngle <= PreAlignToleranceDegrees) ||
                    preAlignElapsed >= MaxPreAlignSeconds)
                {
                    Debug.Log(string.Format(
                        "[NavPilot] Pre-align {0}: node={1}/{2}, angle={3:0.0} deg, engines={4}, waited={5:0.0} s",
                        (preAlignKnown && preAlignAngle <= PreAlignToleranceDegrees) ? "ready" : "timeout",
                        _index + 1, _nodes.Count, preAlignAngle, preAlignEngines, preAlignElapsed));
                    if (Planetarium.GetUniversalTime() >= _warpTargetUt - 1.0)
                    {
                        EnterAligning();
                    }
                    else
                    {
                        StartWarp();
                    }
                }
                else
                {
                    _status = preAlignKnown
                        ? string.Format("正在预先对准第 {0}/{1} 次点火（偏差 {2:0.0}°）…",
                            _index + 1, _nodes.Count, preAlignAngle)
                        : string.Format("正在预先对准第 {0}/{1} 次点火方向…", _index + 1, _nodes.Count);
                }
                return;
            }

            if (_phase == Phase.Warping)
            {
                if (now >= _warpTargetUt - 1.0 || now >= _ignitionUt - 1.0 ||
                    _ignitionUt - now <= WarpLeadTime)
                {
                    EnterAligning();
                }
                else
                {
                    RefreshWarpIfStalled();
                    _status = string.Format(
                        "正在时间加速，前往第 {0}/{1} 次点火（距点火 {2}）",
                        _index + 1, _nodes.Count, AstroMath.FormatDuration(_ignitionUt - now));
                }
                return;
            }

            if (_phase == Phase.Aligning)
            {
                // Never let a saved warp or a manual warp run while pointing.
                StopAutoWarp();
                if (!EnsureManeuverSas("点火前对准"))
                {
                    if (_phase == Phase.Error)
                    {
                        return;
                    }
                    _status = "正在恢复姿态控制，点火前对准继续…";
                    return;
                }

                if (now >= _ignitionUt)
                {
                    double alignmentDegrees;
                    int activeEngines;
                    if (!TryGetThrustAlignment(out alignmentDegrees, out activeEngines))
                    {
                        if (_ignitionAlignmentWaitStartedUt < 0.0)
                        {
                            _ignitionAlignmentWaitStartedUt = now;
                        }
                        if (now - _ignitionAlignmentWaitStartedUt > IgnitionAlignmentGrace)
                        {
                            Fail("点火前没有可用的主发动机推力方向，已取消点火。");
                            return;
                        }
                        _status = string.Format(
                            "正在等待可用的主发动机（第 {0}/{1} 次点火）…",
                            _index + 1, _nodes.Count);
                        return;
                    }
                    if (alignmentDegrees > IgnitionAlignmentDegrees)
                    {
                        if (_ignitionAlignmentWaitStartedUt < 0.0)
                        {
                            _ignitionAlignmentWaitStartedUt = now;
                        }
                        if (now - _ignitionAlignmentWaitStartedUt > IgnitionAlignmentGrace)
                        {
                            Fail(string.Format(
                                "点火前姿态未对准机动方向（偏差 {0:0.0}°），已取消点火以避免烧错方向。请检查飞船的姿控能力/SAS。",
                                alignmentDegrees));
                            return;
                        }
                        _status = string.Format(
                            "正在等待姿态对准第 {0}/{1} 次点火（偏差 {2:0.0}°）…",
                            _index + 1, _nodes.Count, alignmentDegrees);
                        return;
                    }
                    _ignitionAlignmentWaitStartedUt = -1.0;
                    _dvInitial = _node.DeltaV.magnitude;
                    _dvLeft = _dvInitial;
                    // Tight residuals matter: a 0.5 m/s error on a Lunar
                    // injection can shift arrival periapsis by hundreds of km.
                    _tolerance = Math.Max(0.02, Math.Min(0.1, _dvInitial * 0.0002));
                    _cutoffRequested = false;
                    _burnStartedUt = now;
                    _lastProgressUt = now;
                    _burningMisalignmentStartedUt = -1.0;
                    _burnSasUnavailableLogged = false;
                    _phase = Phase.Burning;
                    _status = string.Format("正在点火 {0}/{1}（姿态偏差 {2:0.0}°）…",
                        _index + 1, _nodes.Count, alignmentDegrees);
                    Debug.Log(string.Format(
                        "[NavPilot] Ignition {0}/{1}: dv={2:0.0} m/s, alignment={3:0.0} deg, engines={4}, nodeUT={5:0.0}, now={6:0.0}",
                        _index + 1, _nodes.Count, _dvInitial, alignmentDegrees, activeEngines,
                        _node.UT, now));
                }
                else
                {
                    _status = string.Format(
                        "正在对准第 {0}/{1} 次点火（距开始 {2}）",
                        _index + 1, _nodes.Count, AstroMath.FormatDuration(_ignitionUt - now));
                }
                return;
            }

            // Phase.Burning
            // Never allow warp while engines are burning.
            StopAutoWarp();
            // A nearly finished burn is allowed to complete even if KSP has
            // already cleared its automatic Maneuver mode. Checking cutoff first
            // is important: stock SAS commonly drops that mode at burn completion,
            // and the previous code mistook this normal event for a user abort.
            if (_cutoffRequested)
            {
                CompleteBurn();
                return;
            }
            // Unlike pointing phases, a SAS mode change must never cut off an
            // in-progress burn. KSP can clear Maneuver mode a little before our
            // own delta-v integration thinks the burn is finished. Keep burning
            // while trying to restore SAS; the thrust-direction guard below is
            // the independent safety check that actually protects the mission.
            KeepManeuverSasDuringBurn();
            if (_autoStage)
            {
                double realNow = Time.realtimeSinceStartup;
                if (realNow >= _nextAutoStageRealTime &&
                    StagingHelper.NeedsStaging(_vessel))
                {
                    bool staged = StagingHelper.TryStageNext(_vessel);
                    _nextAutoStageRealTime = realNow + (staged ? 0.8 : 0.3);
                    if (staged)
                    {
                        _autoStageCount++;
                        _status = "当前级已耗尽，已自动分级，继续点火…";
                    }
                }
            }
            if (now - _lastProgressUt > NoThrustTimeout)
            {
                double failDegrees;
                int failEngines;
                bool alignmentKnown = TryGetThrustAlignment(out failDegrees, out failEngines);
                Debug.LogWarning(string.Format(
                    "[NavPilot] No effective thrust at node {0}/{1}: dvLeft={2:0.0}, alignmentKnown={3}, alignment={4:0.0} deg, engines={5}, sas={6}/{7}, autoStage={8}",
                    _index + 1, _nodes.Count, _dvLeft, alignmentKnown, failDegrees, failEngines,
                    _vessel.Autopilot.Enabled, _vessel.Autopilot.Mode, _autoStage));
                Fail("连续 " + NoThrustTimeout.ToString("0") +
                     " 秒没有有效推力，请检查燃料、发动机状态以及是否需要手动分级。");
                return;
            }
            if (now - _burnStartedUt > _burnTime * 4.0 + 60.0)
            {
                Fail("点火时间远超预计，已中止。");
                return;
            }
            if (!_cutoffRequested && _dvLeft > 2.0)
            {
                double alignmentDegrees;
                int activeEngines;
                if (TryGetThrustAlignment(out alignmentDegrees, out activeEngines) &&
                    activeEngines > 0 &&
                    alignmentDegrees > BurningMisalignmentDegrees)
                {
                    if (_burningMisalignmentStartedUt < 0.0)
                    {
                        _burningMisalignmentStartedUt = now;
                    }
                    if (now - _burningMisalignmentStartedUt > BurningMisalignmentGrace)
                    {
                        Fail(string.Format(
                            "点火过程中姿态偏差过大（{0:0.0}°），已提前关机。",
                            alignmentDegrees));
                        return;
                    }
                }
                else
                {
                    _burningMisalignmentStartedUt = -1.0;
                }
            }
            _status = string.Format("正在点火 {0}/{1}：剩余 {2:0.0} m/s",
                _index + 1, _nodes.Count, Math.Max(0.0, _dvLeft));
        }

        public void FixedUpdate()
        {
            if (_phase != Phase.Burning || _vessel == null || _node == null || TimeWarp.fetch == null)
            {
                return;
            }

            // The stock burn vector is the remaining impulse at the node.
            Vector3d burn = _node.GetBurnVector(_vessel.orbit);
            double magnitude = burn.magnitude;
            if (magnitude < 1e-6)
            {
                _cutoffRequested = true;
                return;
            }

            Vector3d direction = burn * (1.0 / magnitude);
            // acceleration_immediate includes gravity; subtract it so we only
            // accumulate the proper acceleration actually produced by engines.
            Vector3d properAcceleration = _vessel.acceleration_immediate - _vessel.graviticAcceleration;
            double dvThisTick = Vector3d.Dot(properAcceleration, direction) * TimeWarp.fixedDeltaTime;
            if (dvThisTick > 0.0)
            {
                _dvLeft -= dvThisTick;
                _lastProgressUt = Planetarium.GetUniversalTime();
            }
            if (_dvLeft <= _tolerance)
            {
                _cutoffRequested = true;
            }
        }

        /// <summary>Stops the autopilot but leaves the remaining nodes in the flight plan.</summary>
        public void Abort(string reason)
        {
            if (IsActive)
            {
                ReleaseControl();
            }
            _phase = Phase.Idle;
            _status = reason;
            _node = null;
        }

        private void BeginNode(int index)
        {
            while (index < _nodes.Count &&
                   (_vessel == null || _vessel.patchedConicSolver == null ||
                    !_vessel.patchedConicSolver.maneuverNodes.Contains(_nodes[index])))
            {
                index++;
            }
            if (index >= _nodes.Count)
            {
                Finish();
                return;
            }

            _index = index;
            _node = _nodes[index];
            double now = Planetarium.GetUniversalTime();
            if (_node.UT - now < 0.5)
            {
                Fail("错过了机动节点（节点时间已过）。");
                return;
            }

            _burnTime = EstimateBurnTime(_vessel, _node, now);
            _dvInitial = _node.DeltaV.magnitude;
            _tolerance = Math.Max(0.02, Math.Min(0.1, _dvInitial * 0.0002));
            _ignitionUt = _node.UT - 0.5 * _burnTime;
            _dvLeft = _dvInitial;
            _cutoffRequested = false;
            _warpTargetUt = _ignitionUt - WarpLeadTime;

            if (now < _warpTargetUt - 1.0)
            {
                StartPreAligning();
            }
            else
            {
                EnterAligning();
            }
        }

        private void StartPreAligning()
        {
            StopAutoWarp();
            _ignitionAlignmentWaitStartedUt = -1.0;
            _sasRecoveryStartedRealTime = -1.0;
            _sasRecoveryLogged = false;
            _burnSasUnavailableLogged = false;
            if (!_sasSaved)
            {
                _sasSaved = true;
                _savedSasEnabled = _vessel.Autopilot.Enabled;
                _savedSasMode = _vessel.Autopilot.Mode;
            }
            if (!_vessel.Autopilot.CanSetMode(VesselAutopilot.AutopilotMode.Maneuver))
            {
                Fail("SAS 的“机动”模式不可用。请使用飞行员或带 SAS 的探测器核心。");
                return;
            }
            if (!_vessel.Autopilot.Enable(VesselAutopilot.AutopilotMode.Maneuver))
            {
                // The game can briefly reject a mode change right after warp.
                // Update() keeps retrying and only fails after a sustained outage.
            }
            _preAlignStartedRealTime = Time.realtimeSinceStartup;
            _phase = Phase.PreAligning;
            _status = string.Format("正在预先对准第 {0}/{1} 次点火方向…", _index + 1, _nodes.Count);
        }

        private void StartWarp()
        {
            if (TimeWarp.fetch == null)
            {
                EnterAligning();
                return;
            }
            _lastWarpAttemptRealTime = Time.realtimeSinceStartup;
            _warpRetryCount = 0;
            TimeWarp.fetch.CancelAutoWarp(0, false);
            TimeWarp.SetRate(0, true, false);
            TimeWarp.fetch.WarpTo(_warpTargetUt, WarpMaxTime, WarpMinTime);
            LogWarpRequest("request");
            _phase = Phase.Warping;
            _status = string.Format("正在时间加速，前往第 {0}/{1} 次点火…", _index + 1, _nodes.Count);
        }

        /// <summary>
        /// KSP's auto-warp refuses to engage while the vessel is still under
        /// acceleration (for example, during engine spool-down after the
        /// previous burn). Its coroutine then exits immediately and the player
        /// is left coasting at 1x for the whole orbit. Re-request auto-warp
        /// periodically until the game actually leaves 1x.
        /// </summary>
        private void RefreshWarpIfStalled()
        {
            if (TimeWarp.fetch == null || TimeWarp.CurrentRateIndex > 0)
            {
                return;
            }
            double realNow = Time.realtimeSinceStartup;
            if (realNow - _lastWarpAttemptRealTime < 2.0)
            {
                return;
            }
            _lastWarpAttemptRealTime = realNow;
            _warpRetryCount++;
            TimeWarp.fetch.CancelAutoWarp(0, false);
            TimeWarp.SetRate(0, true, false);
            TimeWarp.fetch.WarpTo(_warpTargetUt, WarpMaxTime, WarpMinTime);
            if (_warpRetryCount <= 2 || _warpRetryCount % 5 == 0)
            {
                LogWarpRequest("retry " + _warpRetryCount);
            }
        }

        private void LogWarpRequest(string kind)
        {
            if (_vessel == null || TimeWarp.fetch == null)
            {
                return;
            }
            int altitudeRate = TimeWarp.fetch.GetMaxRateForAltitude(_vessel.altitude, _vessel.mainBody);
            Debug.Log(string.Format(
                "[NavPilot] Warp {0}: now={1:0.0}, target={2:0.0}, altitude={3:0}, PeA={4:0}, gee={5:0.000}, currentRateIndex={6}, maxRateForAltitudeIndex={7}, maxRailsMode={8}, surfaceMargin={9:0}",
                kind, Planetarium.GetUniversalTime(), _warpTargetUt, _vessel.altitude,
                _vessel.orbit.PeA, _vessel.geeForce, TimeWarp.CurrentRateIndex, altitudeRate,
                GameSettings.ORBIT_WARP_MAXRATE_MODE, GameSettings.ORBIT_WARP_PEMODE_SURFACE_MARGIN));
        }

        private void EnterAligning()
        {
            StopAutoWarp();
            _ignitionAlignmentWaitStartedUt = -1.0;
            _sasRecoveryStartedRealTime = -1.0;
            _sasRecoveryLogged = false;
            _burnSasUnavailableLogged = false;

            if (!_sasSaved)
            {
                _sasSaved = true;
                _savedSasEnabled = _vessel.Autopilot.Enabled;
                _savedSasMode = _vessel.Autopilot.Mode;
            }
            if (!_vessel.Autopilot.CanSetMode(VesselAutopilot.AutopilotMode.Maneuver))
            {
                Fail("SAS 的“机动”模式不可用。请使用飞行员或带 SAS 的探测器核心。");
                return;
            }
            if (!_vessel.Autopilot.Enable(VesselAutopilot.AutopilotMode.Maneuver))
            {
                // Update() reasserts the mode and only fails if it cannot recover.
            }

            _phase = Phase.Aligning;
            _status = string.Format("正在对准第 {0}/{1} 次点火…", _index + 1, _nodes.Count);
        }

        /// <summary>
        /// Stock SAS may drop or switch its mode without user input (notably
        /// when a burn completes, after warp, or while staging). SAS mode is
        /// therefore a recoverable steering state, not a fatal health check.
        /// Reassert Maneuver mode; fail only if it stays unavailable for 3 s.
        /// Burn direction is independently guarded by TryGetThrustAlignment().
        /// </summary>
        private bool EnsureManeuverSas(string context)
        {
            VesselAutopilot autopilot = _vessel != null ? _vessel.Autopilot : null;
            if (autopilot != null && autopilot.Enabled &&
                autopilot.Mode == VesselAutopilot.AutopilotMode.Maneuver)
            {
                if (_sasRecoveryStartedRealTime >= 0.0)
                {
                    Debug.Log("[NavPilot] SAS Maneuver mode restored during " + context + ".");
                }
                _sasRecoveryStartedRealTime = -1.0;
                _sasRecoveryLogged = false;
                return true;
            }

            double realNow = Time.realtimeSinceStartup;
            if (_sasRecoveryStartedRealTime < 0.0)
            {
                _sasRecoveryStartedRealTime = realNow;
            }

            bool enabled = false;
            try
            {
                enabled = autopilot != null &&
                          autopilot.CanSetMode(VesselAutopilot.AutopilotMode.Maneuver) &&
                          autopilot.Enable(VesselAutopilot.AutopilotMode.Maneuver);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NavPilot] SAS mode recovery exception: " + ex.Message);
            }
            if (enabled && autopilot.Enabled &&
                autopilot.Mode == VesselAutopilot.AutopilotMode.Maneuver)
            {
                if (_sasRecoveryStartedRealTime >= 0.0)
                {
                    Debug.Log("[NavPilot] SAS Maneuver mode restored during " + context + ".");
                }
                _sasRecoveryStartedRealTime = -1.0;
                _sasRecoveryLogged = false;
                return true;
            }

            if (!_sasRecoveryLogged)
            {
                _sasRecoveryLogged = true;
                Debug.LogWarning(string.Format(
                    "[NavPilot] SAS Maneuver mode unavailable during {0}; retrying before aborting.",
                    context));
            }
            if (realNow - _sasRecoveryStartedRealTime > 3.0)
            {
                Fail("无法恢复 SAS 的“机动”模式，自动驾驶已停止（" + context + "）。");
            }
            return false;
        }

        /// <summary>
        /// During a burn, SAS is only an attitude-keeping convenience. KSP can
        /// drop Maneuver mode near the end of a burn by itself. Never interrupt
        /// thrust because of that: try to restore the mode, log the outage once,
        /// and let the independent thrust-direction and delta-v checks decide
        /// whether the burn is actually safe to continue.
        /// </summary>
        private void KeepManeuverSasDuringBurn()
        {
            VesselAutopilot autopilot = _vessel != null ? _vessel.Autopilot : null;
            if (autopilot != null && autopilot.Enabled &&
                autopilot.Mode == VesselAutopilot.AutopilotMode.Maneuver)
            {
                if (_burnSasUnavailableLogged)
                {
                    Debug.Log("[NavPilot] SAS Maneuver mode returned during burn; continuing normally.");
                    _burnSasUnavailableLogged = false;
                }
                return;
            }

            bool enabled = false;
            try
            {
                enabled = autopilot != null &&
                          autopilot.CanSetMode(VesselAutopilot.AutopilotMode.Maneuver) &&
                          autopilot.Enable(VesselAutopilot.AutopilotMode.Maneuver);
            }
            catch (Exception ex)
            {
                if (!_burnSasUnavailableLogged)
                {
                    Debug.LogWarning("[NavPilot] SAS restore exception during burn: " + ex.Message);
                }
            }
            if (enabled && autopilot.Enabled &&
                autopilot.Mode == VesselAutopilot.AutopilotMode.Maneuver)
            {
                if (_burnSasUnavailableLogged)
                {
                    Debug.Log("[NavPilot] SAS Maneuver mode returned during burn; continuing normally.");
                    _burnSasUnavailableLogged = false;
                }
                return;
            }

            if (!_burnSasUnavailableLogged)
            {
                _burnSasUnavailableLogged = true;
                Debug.LogWarning(string.Format(
                    "[NavPilot] SAS mode changed during burn (enabled={0}, mode={1}); keeping the burn running and relying on actual thrust-direction guard (dvLeft={2:0.0} m/s).",
                    autopilot != null && autopilot.Enabled,
                    autopilot != null ? autopilot.Mode.ToString() : "no autopilot",
                    _dvLeft));
            }
        }

        private bool TryGetThrustAlignment(out double angleDegrees, out int activeEngines)
        {
            angleDegrees = 180.0;
            activeEngines = 0;
            if (_vessel == null || _node == null || _vessel.orbit == null)
            {
                return false;
            }
            Vector3d burn = _node.GetBurnVector(_vessel.orbit);
            if (burn.sqrMagnitude < 1e-10)
            {
                angleDegrees = 0.0;
                return false;
            }
            Vector3d thrustDirection = Vector3d.zero;
            for (int i = 0; i < _vessel.parts.Count; i++)
            {
                Part part = _vessel.parts[i];
                if (part == null || part.Modules == null)
                {
                    continue;
                }
                for (int j = 0; j < part.Modules.Count; j++)
                {
                    ModuleEngines engine = part.Modules[j] as ModuleEngines;
                    if (engine == null || !engine.EngineIgnited || engine.flameout ||
                        engine.thrustTransforms == null)
                    {
                        continue;
                    }
                    float engineWeight = engine.MaxThrustOutputVac(true);
                    if (float.IsNaN(engineWeight) || engineWeight <= 0f)
                    {
                        engineWeight = 1f;
                    }
                    activeEngines++;
                    for (int k = 0; k < engine.thrustTransforms.Count; k++)
                    {
                        Transform thrustTransform = engine.thrustTransforms[k];
                        if (thrustTransform == null)
                        {
                            continue;
                        }
                        float multiplier = 1f;
                        if (engine.thrustTransformMultipliers != null &&
                            k < engine.thrustTransformMultipliers.Count)
                        {
                            multiplier = engine.thrustTransformMultipliers[k];
                        }
                        // ModuleEngines pushes the part opposite to the thrust
                        // transform's forward axis, so the actual thrust force
                        // direction is -forward.
                        thrustDirection += -(Vector3d)thrustTransform.forward *
                                           (engineWeight * Math.Max(0f, multiplier));
                    }
                }
            }
            if (activeEngines == 0 || thrustDirection.sqrMagnitude < 1e-10)
            {
                return false;
            }
            thrustDirection.Normalize();
            burn.Normalize();
            double dot = Vector3d.Dot(thrustDirection, burn);
            if (dot > 1.0)
            {
                dot = 1.0;
            }
            else if (dot < -1.0)
            {
                dot = -1.0;
            }
            angleDegrees = Math.Acos(dot) * (180.0 / Math.PI);
            return true;
        }

        private void CompleteBurn()
        {
            double residual = _dvLeft;
            Debug.Log(string.Format(
                "[NavPilot] Burn {0}/{1} complete: residual={2:0.00} m/s.",
                _index + 1, _nodes.Count, residual));

            if (_node != null && _vessel != null && _vessel.patchedConicSolver != null &&
                _vessel.patchedConicSolver.maneuverNodes.Contains(_node))
            {
                // RemoveSelf also detaches the maneuver gizmo / map icon.
                _node.RemoveSelf();
            }

            if (residual > _tolerance)
            {
                _note += string.Format(" 第 {0} 次点火提前关机，仍差 {1:0.0} m/s。", _index + 1, residual);
            }
            else if (residual < -_tolerance)
            {
                _note += string.Format(" 第 {0} 次点火超出 {1:0.0} m/s。", _index + 1, -residual);
            }

            _node = null;
            _index++;
            if (_index >= _nodes.Count)
            {
                Finish();
                return;
            }

            // Let the stock NavBall catch up with the new first node and write
            // its startBurnIn value before we estimate the next burn time.
            _autoStageWaitStartedRealTime = -1.0;
            _phase = Phase.Preparing;
            _status = string.Format("正在准备第 {0}/{1} 次点火…", _index + 1, _nodes.Count);
        }

        private void Finish()
        {
            string message = "全部点火完成。" + _note;
            if (_vessel != null && _vessel.orbit != null)
            {
                message += string.Format(" 当前轨道：近拱点 {0:0.0} km / 远拱点 {1:0.0} km。",
                    _vessel.orbit.PeA / 1000.0, _vessel.orbit.ApA / 1000.0);
            }
            if (_autoStageCount > 0)
            {
                message += " 已自动分级 " + _autoStageCount + " 次。";
            }
            ReleaseControl();
            _phase = Phase.Done;
            _status = message;
            _node = null;
            Debug.Log("[NavPilot] Node execution finished. " + message);
        }

        private void Fail(string message)
        {
            if (IsActive || _flyByWireBound || _sasSaved)
            {
                ReleaseControl();
            }
            _phase = Phase.Error;
            _status = message;
            _node = null;
            Debug.LogWarning("[NavPilot] Node executor stopped: " + message);
        }

        private void ReleaseControl()
        {
            StopAutoWarp();
            bool hadControl = _flyByWireBound || _sasSaved;
            if (_vessel != null)
            {
                if (_flyByWireBound)
                {
                    _vessel.OnFlyByWire -= OnFlyByWire;
                    _flyByWireBound = false;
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
                }
                if (hadControl)
                {
                    _vessel.ctrlState.mainThrottle = 0f;
                    if (FlightInputHandler.state != null)
                    {
                        FlightInputHandler.state.mainThrottle = 0f;
                    }
                }
            }
            _sasSaved = false;
            _cutoffRequested = true;
            _sasRecoveryStartedRealTime = -1.0;
            _sasRecoveryLogged = false;
        }

        private void StopAutoWarp()
        {
            if (TimeWarp.fetch == null)
            {
                return;
            }
            TimeWarp.fetch.CancelAutoWarp(0, false);
            if (TimeWarp.CurrentRateIndex != 0 ||
                Math.Abs(TimeWarp.fetch.tgt_rate - 1f) > 0.001f)
            {
                TimeWarp.SetRate(0, true, false);
            }
        }

        private void OnFlyByWire(FlightCtrlState state)
        {
            state.mainThrottle = (_phase == Phase.Burning && !_cutoffRequested) ? 1f : 0f;
        }

        /// <summary>
        /// Burn duration estimate. Primary source: the stock NavBall writes the
        /// time-to-burn-start into node.startBurnIn, using an estimate based on
        /// VesselDeltaV and the player's burn-timing percentage. We invert that
        /// to recover the total burn time. If it is not available (navball hidden,
        /// percentage set to zero, node not yet processed), fall back to a stage
        /// burn-time weighted by the requested delta-v.
        /// </summary>
        private static double EstimateBurnTime(Vessel vessel, ManeuverNode node, double now)
        {
            double timeToNode = node.UT - now;

            double fraction = Math.Round(
                (double)GameSettings.DELTAV_BURN_PERCENTAGE * 100.0 / 10.0) * 10.0 / 100.0;
            double startBurnIn = node.startBurnIn;
            if (fraction > 0.01 && fraction <= 1.0 &&
                !double.IsNaN(startBurnIn) && !double.IsInfinity(startBurnIn) &&
                Math.Abs(startBurnIn) > 0.01 && timeToNode > 0.0)
            {
                double total = (timeToNode - startBurnIn) / fraction;
                if (total > 0.0 && total < 1.0e7)
                {
                    return total;
                }
            }

            // Fallback: stock per-stage burn time, weighted for the requested
            // delta-v. This is approximate but only used when the primary source
            // is unavailable.
            double remaining = node.DeltaV.magnitude;
            double totalTime = 0.0;
            VesselDeltaV vesselDv = vessel.VesselDeltaV;
            if (vesselDv != null && vesselDv.IsReady)
            {
                var stages = vesselDv.OperatingStageInfo;
                if (stages != null)
                {
                    for (int i = 0; i < stages.Count && remaining > 0.0; i++)
                    {
                        DeltaVStageInfo stage = stages[i];
                        if (stage == null || stage.stageBurnTime <= 0.0 || stage.stageBurnTime > 1.0e7)
                        {
                            continue;
                        }
                        double stageDv = vessel.atmDensity > 0.0 ? stage.deltaVatASL : stage.deltaVinVac;
                        if (stageDv <= 0.0)
                        {
                            continue;
                        }
                        double used = Math.Min(remaining, stageDv);
                        totalTime += stage.stageBurnTime * (used / stageDv);
                        remaining -= used;
                    }
                }
            }
            if (totalTime <= 0.0 || double.IsNaN(totalTime) || double.IsInfinity(totalTime))
            {
                // Last resort: no usable engine data. A small lead beats
                // starting the burn after the node.
                totalTime = Math.Min(30.0, Math.Max(0.0, timeToNode * 0.1));
            }
            return totalTime;
        }
    }
}
