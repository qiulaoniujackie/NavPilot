using System;
using System.Collections.Generic;
using UnityEngine;

namespace NavPilot
{
    /// <summary>
    /// Runs a multi-leg route assembled by BodyRoutePlanner. Each leg reuses the
    /// single-destination BodyMissionController (injection -> coast -> capture
    /// -> final circularisation). After a leg circularises at an intermediate
    /// body, the next leg is planned from that body's actual parking orbit and
    /// started automatically.
    /// </summary>
    public class BodyRouteMissionController
    {
        private const double NextLegPlanDelaySeconds = 0.5;

        private readonly Vessel _vessel;
        private readonly List<CelestialBody> _route;
        private readonly double _finalAltitude;
        private readonly NodeExecutor _executor;
        private readonly bool _autoLandOnFinalTarget;

        private BodyMissionController _legMission;
        private BodyTransferPlan _currentLegPlan;
        private int _legIndex;
        private bool _started;
        private bool _done;
        private bool _failed;
        private bool _stopped;
        private bool _waitingForNextLegPlan;
        private double _nextLegPlanAtRealTime;
        private string _status = "";

        public BodyRouteMissionController(Vessel vessel, IEnumerable<CelestialBody> route,
            double finalAltitude, NodeExecutor executor, bool autoLandOnFinalTarget)
        {
            _vessel = vessel;
            _route = new List<CelestialBody>();
            if (route != null)
            {
                foreach (CelestialBody body in route)
                {
                    _route.Add(body);
                }
            }
            _finalAltitude = finalAltitude;
            _executor = executor;
            _autoLandOnFinalTarget = autoLandOnFinalTarget;
        }

        public int LegCount
        {
            get { return _route.Count > 1 ? _route.Count - 1 : 0; }
        }

        public int CurrentLegIndex
        {
            get { return _legIndex; }
        }

        public BodyTransferPlan CurrentLegPlan
        {
            get { return _currentLegPlan; }
        }

        public List<CelestialBody> Route
        {
            get { return _route; }
        }

        public CelestialBody FinalTarget
        {
            get { return _route.Count > 0 ? _route[_route.Count - 1] : null; }
        }

        public double FinalAltitude
        {
            get { return _finalAltitude; }
        }

        public bool IsActive
        {
            get { return _started && !_done && !_failed && !_stopped; }
        }

        public bool IsComplete
        {
            get { return _done; }
        }

        public bool IsFailed
        {
            get { return _failed; }
        }

        public string Status
        {
            get
            {
                if (!_started || _done || _failed || _stopped || _waitingForNextLegPlan)
                {
                    return _status;
                }
                if (_legMission != null)
                {
                    return WrapLegStatus(_legMission.Status);
                }
                return _status;
            }
        }

        public void StartWithPreparedFirstLeg(BodyTransferPlan firstLegPlan)
        {
            if (_started)
            {
                return;
            }
            _started = true;
            try
            {
                if (_vessel == null || _route.Count < 2)
                {
                    Fail("航线数据无效。");
                    return;
                }
                if (_vessel.mainBody != _route[0])
                {
                    Fail("当前飞船不在航线起点天体。");
                    return;
                }
                if (firstLegPlan == null || firstLegPlan.TargetBody != _route[1])
                {
                    Fail("第一段转移计划与航线不一致。");
                    return;
                }
                if (!KspNodeUtil.HasFutureNodes(_vessel))
                {
                    Fail("第一段没有可执行的机动节点。");
                    return;
                }

                _legIndex = 0;
                _currentLegPlan = firstLegPlan;
                _legMission = new BodyMissionController(_vessel, firstLegPlan.TargetBody,
                    firstLegPlan.TargetAltitude, _executor,
                    _autoLandOnFinalTarget && LegCount == 1);
                _legMission.Start();
                Debug.Log("[NavPilot] Route started: " + RouteText());
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Fail("航线任务启动失败：" + ex.Message);
            }
        }

        public void Update(Vessel activeVessel)
        {
            if (!IsActive)
            {
                return;
            }
            try
            {
                UpdateInternal(activeVessel);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Fail("航线任务状态机出错：" + ex.Message);
            }
        }

        public void FixedUpdate()
        {
            if (_legMission != null && IsActive)
            {
                _legMission.FixedUpdate();
            }
        }

        public void Stop(string reason)
        {
            if (_legMission != null && _legMission.IsActive)
            {
                _legMission.Stop(reason);
            }
            _waitingForNextLegPlan = false;
            _stopped = true;
            _status = reason;
        }

        private void UpdateInternal(Vessel activeVessel)
        {
            if (_vessel == null || activeVessel != _vessel)
            {
                Fail("活动飞船已切换。");
                return;
            }

            if (_waitingForNextLegPlan)
            {
                if (Planetarium.Pause || Time.timeScale <= 0f)
                {
                    // Do not time out while the game is paused; the patched-conic
                    // solver may not have refreshed yet.
                    _nextLegPlanAtRealTime = Time.realtimeSinceStartup + NextLegPlanDelaySeconds;
                    return;
                }
                if (Time.realtimeSinceStartup < _nextLegPlanAtRealTime)
                {
                    return;
                }
                _waitingForNextLegPlan = false;
                StartNextLeg();
                return;
            }

            if (_legMission == null)
            {
                Fail("没有正在执行的航段。");
                return;
            }

            _legMission.Update(activeVessel);
            if (_legMission.IsFailed)
            {
                Fail(WrapLegStatus(_legMission.Status));
                return;
            }
            if (_legMission.IsComplete)
            {
                if (_legIndex >= LegCount - 1)
                {
                    MarkDone();
                    return;
                }
                _waitingForNextLegPlan = true;
                _nextLegPlanAtRealTime = Time.realtimeSinceStartup + NextLegPlanDelaySeconds;
                _status = "第 " + (_legIndex + 1) + "/" + LegCount +
                          " 段完成，正在准备下一段…";
                return;
            }
        }

        private void StartNextLeg()
        {
            try
            {
                int nextLegIndex = _legIndex + 1;
                if (nextLegIndex > LegCount - 1)
                {
                    MarkDone();
                    return;
                }

                CelestialBody expectedCurrent = _route[nextLegIndex];
                if (_vessel.mainBody != expectedCurrent)
                {
                    Fail("飞船未到达航段中转天体：" + BodyTransferPlanner.DisplayName(expectedCurrent));
                    return;
                }

                CelestialBody nextTarget = _route[nextLegIndex + 1];
                double altitude = BodyRoutePlanner.GetLegAltitude(_route, nextLegIndex + 1, _finalAltitude);

                KspNodeUtil.ClearAllNodes(_vessel);
                string error;
                BodyTransferPlan plan = BodyTransferPlanner.Plan(_vessel, nextTarget, altitude, out error);
                if (plan == null)
                {
                    Fail("第 " + (nextLegIndex + 1) + "/" + LegCount + " 段规划失败：" +
                         (error ?? "未知原因"));
                    return;
                }
                if (!plan.InstallNodes(_vessel, out error))
                {
                    KspNodeUtil.ClearAllNodes(_vessel);
                    Fail("第 " + (nextLegIndex + 1) + "/" + LegCount + " 段生成机动节点失败：" +
                         (error ?? "未知原因"));
                    return;
                }

                _legIndex = nextLegIndex;
                _currentLegPlan = plan;
                _legMission = new BodyMissionController(_vessel, nextTarget, altitude, _executor,
                    _autoLandOnFinalTarget && nextLegIndex == LegCount - 1);
                _legMission.Start();
                Debug.Log("[NavPilot] Route leg " + (_legIndex + 1) + "/" + LegCount +
                          " started: " + BodyTransferPlanner.DisplayName(_route[_legIndex]) +
                          " -> " + BodyTransferPlanner.DisplayName(nextTarget));
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Fail("后续航段规划出错：" + ex.Message);
            }
        }

        private void MarkDone()
        {
            _done = true;
            _waitingForNextLegPlan = false;
            string legStatus = _legMission != null ? _legMission.Status : "";
            if (LegCount > 1)
            {
                _status = "全部 " + LegCount + " 段航行完成：" + legStatus;
            }
            else
            {
                _status = legStatus;
            }
            if (string.IsNullOrEmpty(_status))
            {
                _status = "航线任务完成。";
            }
            Debug.Log("[NavPilot] " + _status);
        }

        private void Fail(string message)
        {
            if (_legMission != null && _legMission.IsActive)
            {
                _legMission.Stop("航线失败，航段已中止。");
            }
            if (_executor != null && _executor.IsActive)
            {
                _executor.Abort("航线任务失败，自动驾驶已停止。");
            }
            _failed = true;
            _waitingForNextLegPlan = false;
            _status = message;
            Debug.LogWarning("[NavPilot] Route mission failed: " + message);
        }

        private string WrapLegStatus(string legStatus)
        {
            if (LegCount <= 1)
            {
                return legStatus;
            }
            return "第 " + (_legIndex + 1) + "/" + LegCount + " 段：" + legStatus;
        }

        private string RouteText()
        {
            BodyRoute route = new BodyRoute();
            route.Bodies.AddRange(_route);
            return route.DisplayPath() + "（共 " + LegCount + " 段）";
        }
    }
}
