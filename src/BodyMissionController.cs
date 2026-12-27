using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace NavPilot
{
    public enum BodyMissionPhase
    {
        Injection,
        Coast,
        Capture,
        FinalOrbitPlanning,
        FinalOrbit,
        Landing,
        Done,
        Failed
    }

    /// <summary>
    /// Runs a complete trip to another body:
    ///   1. execute the injection/correction nodes (NodeExecutor),
    ///   2. coast and time-warp to the target SOI using the stock patched-conic
    ///      prediction (target patch StartUT),
    ///   3. capture at the arrival periapsis,
    ///   4. hand the now-bound orbit to the normal current-body planner for the
    ///      final circularisation at the requested altitude.
    /// </summary>
    public class BodyMissionController
    {
        private const double WarpEntryMargin = 10.0;
        private const double NoPatchGraceRealSeconds = 8.0;
        private const double EntryWaitGraceRealSeconds = 15.0;
        private const double FinalPlanningGraceRealSeconds = 4.0;
        private const double CoastPredictionFreshSeconds = 0.5;
        private const double SoiEntrySettleSeconds = 0.25;

        private readonly Vessel _vessel;
        private readonly CelestialBody _target;
        private readonly double _targetAltitude;
        private readonly NodeExecutor _executor;
        private readonly bool _autoLand;
        private LandingController _landing;

        private BodyMissionPhase _phase = BodyMissionPhase.Injection;
        private string _status = "";
        private bool _warpActive;
        private double _warpTargetUt;
        private double _expectedEntryUt = -1.0;
        private double _noPatchSinceRealTime;
        private double _entryWaitStartedRealTime = -1.0;
        private double _finalPlanningStartedRealTime = -1.0;
        private double _coastStartedRealTime;
        private double _soiEntrySettleStartedRealTime = -1.0;

        public BodyMissionController(Vessel vessel, CelestialBody target, double targetAltitude,
            NodeExecutor executor, bool autoLand)
        {
            _vessel = vessel;
            _target = target;
            _targetAltitude = targetAltitude;
            _executor = executor;
            _autoLand = autoLand;
        }

        public BodyMissionPhase Phase
        {
            get { return _phase; }
        }

        public string Status
        {
            get { return _status; }
        }

        public bool IsActive
        {
            get
            {
                return _phase == BodyMissionPhase.Injection ||
                       _phase == BodyMissionPhase.Coast ||
                        _phase == BodyMissionPhase.Capture ||
                        _phase == BodyMissionPhase.FinalOrbitPlanning ||
                        _phase == BodyMissionPhase.FinalOrbit ||
                        _phase == BodyMissionPhase.Landing;
            }
        }

        public bool IsComplete
        {
            get { return _phase == BodyMissionPhase.Done; }
        }

        public bool IsFailed
        {
            get { return _phase == BodyMissionPhase.Failed; }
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
                Fail("目标天体任务启动失败：" + ex.Message);
            }
        }

        private void StartInternal()
        {
            _phase = BodyMissionPhase.Injection;
            _status = "注入阶段：正在准备…";
            StopWarp();
            if (_executor != null)
            {
                _executor.ResetStatus();
                _executor.Begin(_vessel);
            }
        }

        public void Update(Vessel activeVessel)
        {
            try
            {
                UpdateInternal(activeVessel);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Fail("任务状态机出错：" + ex.Message);
            }
        }

        private void UpdateInternal(Vessel activeVessel)
        {
            if (!IsActive)
            {
                return;
            }
            if (_vessel == null || activeVessel != _vessel)
            {
                Fail("活动飞船已切换。");
                return;
            }

            double now = Planetarium.GetUniversalTime();
            switch (_phase)
            {
                case BodyMissionPhase.Injection:
                    if (_executor.IsActive)
                    {
                        _status = "注入阶段：" + _executor.Status;
                        return;
                    }
                    if (_executor.Completed)
                    {
                        EnterCoast(now);
                        return;
                    }
                    if (_executor.Failed)
                    {
                        Fail("注入阶段失败：" + _executor.Status);
                        return;
                    }
                    Fail("注入阶段没有可执行的节点。" + _executor.Status);
                    return;

                case BodyMissionPhase.Coast:
                    CoastTick(now);
                    return;

                case BodyMissionPhase.Capture:
                    if (_executor.IsActive)
                    {
                        _status = "捕获阶段：" + _executor.Status;
                        return;
                    }
                    if (_executor.Completed)
                    {
                        _phase = BodyMissionPhase.FinalOrbitPlanning;
                        _finalPlanningStartedRealTime = Time.realtimeSinceStartup;
                        _status = "捕获完成，正在规划目标轨道…";
                        return;
                    }
                    if (_executor.Failed)
                    {
                        Fail("捕获阶段失败：" + _executor.Status);
                        return;
                    }
                    Fail("捕获阶段没有可执行的节点。" + _executor.Status);
                    return;

                case BodyMissionPhase.FinalOrbitPlanning:
                    if (Planetarium.Pause || Time.timeScale <= 0f)
                    {
                        _finalPlanningStartedRealTime = Time.realtimeSinceStartup;
                        return;
                    }
                    if (_vessel.situation != Vessel.Situations.ORBITING)
                    {
                        if (Time.realtimeSinceStartup - _finalPlanningStartedRealTime > FinalPlanningGraceRealSeconds)
                        {
                            Fail("捕获后未进入闭合环绕轨道（可能捕获点火失败或近拱点过低）。");
                            return;
                        }
                        _status = "等待飞船进入稳定环绕轨道…";
                        return;
                    }
                    TryPlanFinalOrbit();
                    return;

                case BodyMissionPhase.FinalOrbit:
                    if (_executor.IsActive)
                    {
                        _status = "圆化阶段：" + _executor.Status;
                        return;
                    }
                    if (_executor.Completed)
                    {
                        FinishFinalOrbit();
                        return;
                    }
                    if (_executor.Failed)
                    {
                        Fail("圆化阶段失败：" + _executor.Status);
                        return;
                    }
                    Fail("圆化阶段没有可执行的节点。" + _executor.Status);
                    return;

                case BodyMissionPhase.Landing:
                    if (_landing == null)
                    {
                        Fail("着陆控制器不可用。");
                        return;
                    }
                    _landing.Update(activeVessel);
                    if (_landing.IsFailed)
                    {
                        Fail("着陆阶段失败：" + _landing.Status);
                        return;
                    }
                    if (_landing.IsComplete)
                    {
                        MarkLanded();
                        return;
                    }
                    _status = "着陆阶段：" + _landing.Status;
                    return;
            }
        }

        public void FixedUpdate()
        {
            if (_phase == BodyMissionPhase.Landing && _landing != null)
            {
                _landing.FixedUpdate();
            }
        }

        public void Stop(string reason)
        {
            StopWarp();
            if (_landing != null && _landing.IsActive)
            {
                _landing.Stop(reason);
            }
            _status = reason;
        }

        private void EnterCoast(double now)
        {
            _phase = BodyMissionPhase.Coast;
            _warpActive = false;
            _expectedEntryUt = -1.0;
            _entryWaitStartedRealTime = -1.0;
            _noPatchSinceRealTime = Time.realtimeSinceStartup;
            _coastStartedRealTime = Time.realtimeSinceStartup;
            _soiEntrySettleStartedRealTime = -1.0;
            StopWarp();
            LogPatches("Coast start");
            if (_vessel.mainBody == _target)
            {
                EnterCapture();
                return;
            }
            _status = "巡航前往 " + BodyTransferPlanner.DisplayName(_target) + "…";
        }

        private void CoastTick(double now)
        {
            if (_vessel.mainBody == _target)
            {
                StopWarp();
                double settleNow = Time.realtimeSinceStartup;
                if (_soiEntrySettleStartedRealTime < 0.0)
                {
                    _soiEntrySettleStartedRealTime = settleNow;
                }
                if (settleNow - _soiEntrySettleStartedRealTime < SoiEntrySettleSeconds)
                {
                    _status = "已进入 " + BodyTransferPlanner.DisplayName(_target) +
                              " 引力影响范围，正在确认到达轨道…";
                    return;
                }
                EnterCapture();
                return;
            }

            double realNow = Time.realtimeSinceStartup;
            if (Planetarium.Pause || Time.timeScale <= 0f)
            {
                _noPatchSinceRealTime = realNow;
                if (_entryWaitStartedRealTime >= 0.0)
                {
                    _entryWaitStartedRealTime = realNow;
                }
                return;
            }
            // Give PatchedConicSolver a moment to rebuild the flight plan after
            // NodeExecutor removed the last injection/correction node, so we do
            // not start auto-warp on a stale target patch.
            if (realNow - _coastStartedRealTime < CoastPredictionFreshSeconds)
            {
                _status = "正在更新轨道预测…";
                return;
            }
            if (_warpActive)
            {
                if (now >= _warpTargetUt - 0.5)
                {
                    StopWarp();
                    _warpActive = false;
                    _entryWaitStartedRealTime = realNow;
                }
                else
                {
                    double remaining = _expectedEntryUt > 0.0
                        ? _expectedEntryUt - now
                        : _warpTargetUt - now;
                    _status = "巡航前往 " + BodyTransferPlanner.DisplayName(_target) +
                              "：预计进入引力影响范围还有 " + AstroMath.FormatDuration(Math.Max(0.0, remaining));
                    return;
                }
            }

            double entryUt;
            if (TryGetTargetEntryUt(_vessel, _target, out entryUt))
            {
                _expectedEntryUt = entryUt;
                _noPatchSinceRealTime = realNow;
                if (entryUt - now > WarpEntryMargin + 10.0)
                {
                    _entryWaitStartedRealTime = -1.0;
                    StartWarp(entryUt - WarpEntryMargin);
                    _status = "巡航前往 " + BodyTransferPlanner.DisplayName(_target) +
                              "：预计进入引力影响范围还有 " + AstroMath.FormatDuration(entryUt - now);
                    return;
                }

                if (_entryWaitStartedRealTime < 0.0)
                {
                    _entryWaitStartedRealTime = realNow;
                }
                if (TimeWarp.fetch != null && TimeWarp.CurrentRateIndex != 0)
                {
                    StopWarp();
                }
                _status = "即将进入 " + BodyTransferPlanner.DisplayName(_target) + " 的引力影响范围…";
                if (now > entryUt + 120.0 || realNow - _entryWaitStartedRealTime > EntryWaitGraceRealSeconds)
                {
                    Fail("未能进入 " + BodyTransferPlanner.DisplayName(_target) + " 的引力影响范围（转移轨迹可能已偏离）。");
                }
                return;
            }

            if (_expectedEntryUt > 0.0 && now < _expectedEntryUt + 20.0)
            {
                if (_entryWaitStartedRealTime < 0.0)
                {
                    _entryWaitStartedRealTime = realNow;
                }
                _status = "正在等待进入 " + BodyTransferPlanner.DisplayName(_target) + " 的引力影响范围…";
                if (realNow - _entryWaitStartedRealTime > EntryWaitGraceRealSeconds ||
                    now > _expectedEntryUt + 120.0)
                {
                    Fail("未能进入 " + BodyTransferPlanner.DisplayName(_target) + " 的引力影响范围（转移轨迹可能已偏离）。");
                }
                return;
            }

            if (realNow - _noPatchSinceRealTime > NoPatchGraceRealSeconds)
            {
                LogPatches("No target patch");
                Fail("未预测到对 " + BodyTransferPlanner.DisplayName(_target) +
                     " 的拦截（找不到目标引力影响范围片段）。");
                return;
            }

            if (TimeWarp.fetch != null && TimeWarp.CurrentRateIndex != 0)
            {
                StopWarp();
            }
            _status = "正在等待轨道预测更新…";
        }

        private void EnterCapture()
        {
            StopWarp();
            _phase = BodyMissionPhase.Capture;
            _status = "到达 " + BodyTransferPlanner.DisplayName(_target) + " 引力影响范围，正在规划捕获…";
            LogPatches("Entered target SOI");

            PlannedBurn burn;
            string error;
            bool ok = MissionPlanner.TryPlanCaptureBurn(_vessel, _target, _targetAltitude, out burn, out error);
            if (!ok)
            {
                Fail("捕获规划失败：" + (error ?? "未知原因"));
                return;
            }
            if (burn == null)
            {
                _phase = BodyMissionPhase.FinalOrbitPlanning;
                _finalPlanningStartedRealTime = Time.realtimeSinceStartup;
                _status = "无需捕获点火，正在检查目标轨道…";
                return;
            }

            KspNodeUtil.ClearAllNodes(_vessel);
            List<PlannedBurn> burns = new List<PlannedBurn>();
            burns.Add(burn);
            KspNodeUtil.InstallBurns(_vessel, burns);

            _executor.ResetStatus();
            _executor.Begin(_vessel);
            _status = "捕获阶段：" + _executor.Status;
        }

        private void TryPlanFinalOrbit()
        {
            string error;
            MissionPlan plan = MissionPlanner.PlanCircularOrbit(_vessel, _targetAltitude, out error);
            if (plan == null)
            {
                Fail("目标轨道规划失败：" + (error ?? "未知原因"));
                return;
            }
            if (plan.Burns.Count == 0)
            {
                FinishFinalOrbit();
                return;
            }

            KspNodeUtil.ClearAllNodes(_vessel);
            KspNodeUtil.InstallBurns(_vessel, plan.Burns);
            _executor.ResetStatus();
            _executor.Begin(_vessel);
            _phase = BodyMissionPhase.FinalOrbit;
            _status = "圆化阶段：" + _executor.Status;
            if (plan.InsufficientDeltaV)
            {
                _status += "（注意：Δv 可能不足）";
            }
        }

        private void MarkDone()
        {
            StopWarp();
            _phase = BodyMissionPhase.Done;
            string orbitInfo = "";
            if (_vessel != null && _vessel.orbit != null)
            {
                orbitInfo = string.Format(" 当前轨道：近拱点 {0:0.0} km / 远拱点 {1:0.0} km。",
                    _vessel.orbit.PeA / 1000.0, _vessel.orbit.ApA / 1000.0);
            }
            _status = "已抵达 " + BodyTransferPlanner.DisplayName(_target) + " 的目标轨道。" + orbitInfo;
            LogPatches("Mission complete");
        }

        private void FinishFinalOrbit()
        {
            if (_autoLand)
            {
                string supportError;
                if (!LandingController.IsSupportedBody(_target, out supportError))
                {
                    Fail("无法自动着陆：" + (supportError ?? "目标天体不支持自动着陆。"));
                    return;
                }
                if (_landing == null)
                {
                    _landing = new LandingController(_vessel,
                        _executor != null ? _executor.AutoStage : true);
                    _landing.Start();
                }
                if (_landing.IsFailed)
                {
                    Fail("着陆阶段失败：" + _landing.Status);
                    return;
                }
                if (_landing.IsComplete)
                {
                    MarkLanded();
                    return;
                }
                _phase = BodyMissionPhase.Landing;
                _status = "着陆阶段：" + _landing.Status;
                return;
            }
            MarkDone();
        }

        private void MarkLanded()
        {
            StopWarp();
            _phase = BodyMissionPhase.Done;
            string landingStatus = _landing != null ? _landing.Status : "";
            _status = "已抵达 " + BodyTransferPlanner.DisplayName(_target) +
                      " 并完成自动着陆。" + landingStatus;
            LogPatches("Mission complete after landing");
        }

        private void Fail(string message)
        {
            StopWarp();
            if (_executor != null && _executor.IsActive)
            {
                _executor.Abort("目标天体任务失败，自动驾驶已停止。");
            }
            if (_landing != null && _landing.IsActive)
            {
                _landing.Stop("目标天体任务失败，自动着陆已停止。");
            }
            _phase = BodyMissionPhase.Failed;
            _status = message;
            Debug.LogWarning("[NavPilot] Body mission failed: " + message);
        }

        private void StartWarp(double targetUt)
        {
            if (TimeWarp.fetch == null)
            {
                return;
            }
            StopWarp();
            TimeWarp.fetch.WarpTo(targetUt, 8.0, 2.5);
            _warpActive = true;
            _warpTargetUt = targetUt;
        }

        private void StopWarp()
        {
            if (TimeWarp.fetch != null)
            {
                TimeWarp.fetch.CancelAutoWarp(0, false);
                TimeWarp.SetRate(0, true, false);
            }
            _warpActive = false;
        }

        private static bool TryGetTargetEntryUt(Vessel vessel, CelestialBody target, out double entryUt)
        {
            entryUt = 0.0;
            if (vessel == null || target == null || vessel.patchedConicSolver == null)
            {
                return false;
            }
            List<Orbit> patches = vessel.patchedConicSolver.patches;
            if (patches == null)
            {
                return false;
            }
            double now = Planetarium.GetUniversalTime();
            double best = double.MaxValue;
            for (int i = 0; i < patches.Count; i++)
            {
                Orbit patch = patches[i];
                if (patch == null || !patch.activePatch)
                {
                    continue;
                }
                if (patch.referenceBody == target && patch.StartUT > now + 1.0 && patch.StartUT < best)
                {
                    best = patch.StartUT;
                }
            }
            if (best == double.MaxValue)
            {
                return false;
            }
            entryUt = best;
            return true;
        }

        private void LogPatches(string label)
        {
            try
            {
                if (_vessel == null || _vessel.patchedConicSolver == null)
                {
                    return;
                }
                List<Orbit> patches = _vessel.patchedConicSolver.patches;
                if (patches == null)
                {
                    return;
                }
                StringBuilder builder = new StringBuilder();
                for (int i = 0; i < patches.Count; i++)
                {
                    Orbit patch = patches[i];
                    if (patch == null || !patch.activePatch)
                    {
                        continue;
                    }
                    CelestialBody body = patch.referenceBody;
                    builder.Append(body != null ? body.bodyName : "?");
                    builder.Append('@');
                    builder.Append(patch.StartUT.ToString("0"));
                    builder.Append("->");
                    builder.Append(patch.EndUT.ToString("0"));
                    builder.Append("  ");
                }
                Debug.Log("[NavPilot] " + label + " patches: " + builder.ToString());
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NavPilot] Could not dump patches: " + ex.Message);
            }
        }
    }
}
