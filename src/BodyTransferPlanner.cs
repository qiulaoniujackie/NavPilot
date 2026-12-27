using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace NavPilot
{
    /// <summary>
    /// The injection/correction part of a trip to another celestial body.
    /// The capture and final circularisation are planned later, from the actual
    /// arrival orbit, by BodyMissionController (see also MissionPlanner).
    /// </summary>
    public class BodyTransferPlan
    {
        public TransferDataSimple Data;
        public TransferTypeSimple TransferType;
        public CelestialBody TargetBody;
        public bool SameSoi;
        public string SourceBodyName = "";
        public string TargetBodyName = "";
        public double TargetAltitude;   // metres above target sea level
        public double TargetRadius;     // metres from target centre
        public double DepartureUt;
        public double ArrivalUt;
        public double TransferTime;
        public double InjectionDv;
        public double CorrectionDv;
        public double TotalNodeDv;
        public List<ManeuverNode> Nodes = new List<ManeuverNode>();
        public List<string> Notes = new List<string>();

        /// <summary>
        /// Uses the stock Maneuver Tool's own node creation code so injection and
        /// correction nodes match what the game itself would create.
        /// </summary>
        public bool InstallNodes(Vessel vessel, out string error)
        {
            error = null;
            if (Data == null || TransferType == null || vessel == null || vessel.patchedConicSolver == null)
            {
                error = "没有可用的转移计划或飞船。";
                return false;
            }
            try
            {
                // Set the base field directly: TransferTypeSimple's derived
                // property setter installs a UI callback (UpdateTransferData)
                // that we do not want to trigger.
                ((TransferTypeBase)TransferType).currentSelectedTransfer = Data;
                BodyTransferPlanner.SetTransferInstancePrivateFields(TransferType, Data);
                Data.CalculationState = TransferDataBase.ManeuverCalculationState.complete;

                ManeuverNode node;
                string alarmTitle;
                string alarmDescription;
                bool created = TransferType.CreateManeuver(out node, out alarmTitle, out alarmDescription);
                if (!created)
                {
                    error = "游戏未能根据该转移窗口创建机动节点。";
                    return false;
                }

                Nodes.Clear();
                double now = Planetarium.GetUniversalTime();
                foreach (ManeuverNode candidate in vessel.patchedConicSolver.maneuverNodes)
                {
                    if (candidate != null && candidate.UT > now + 1.0)
                    {
                        Nodes.Add(candidate);
                    }
                }
                if (Nodes.Count == 0)
                {
                    error = "没有生成任何机动节点（转移窗口无效）。";
                    return false;
                }
                Nodes.Sort(delegate(ManeuverNode a, ManeuverNode b) { return a.UT.CompareTo(b.UT); });
                TotalNodeDv = 0.0;
                for (int i = 0; i < Nodes.Count; i++)
                {
                    TotalNodeDv += Nodes[i].DeltaV.magnitude;
                }
                InjectionDv = Data.transferdV.magnitude;
                CorrectionDv = Math.Max(0.0, TotalNodeDv - InjectionDv);
                DepartureUt = Data.startBurnTime;
                ArrivalUt = Data.arrivalTime;
                TransferTime = Data.transferTime;

                if (Nodes.Count > 1)
                {
                    Notes.Add("已生成中途修正节点。");
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "创建机动节点时出错：" + ex.Message;
                Debug.LogException(ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Reuses KSP 1.12's own public transfer math (TransferMath / TransferTypeSimple),
    /// the same code behind the stock Maneuver Creator app. This keeps the
    /// transfer window and ejection-angle handling consistent with the game.
    ///
    /// Two private helpers of TransferTypeSimple are invoked through reflection:
    /// FinalizeTransferDV (ejection-angle alignment + correction burn search) and
    /// DidWeIntercept (intercept verification / collision avoidance). They are
    /// internal to 1.12.5 and can change in another KSP release; the calls are
    /// guarded and fail cleanly if the members are missing.
    /// </summary>
    public static class BodyTransferPlanner
    {
        private struct Candidate
        {
            public double StartUt;
            public double TransferTime;
            public double Cost;
        }

        private const int FallbackDepartureSamples = 21;
        private const int FallbackTofSamples = 21;
        private const int FallbackFinalizeAttempts = 6;

        private static bool _reflectionAttempted;
        private static bool _reflectionReady;
        private static MethodInfo _finalizeTransferDv;
        private static MethodInfo _didWeIntercept;
        private static MethodInfo _interceptBody;
        private static FieldInfo _foundInterceptField;
        private static FieldInfo _bwField;
        private static FieldInfo _transferDataSimpleField;

        public static string DisplayName(CelestialBody body)
        {
            if (body == null)
            {
                return "?";
            }
            if (!string.IsNullOrEmpty(body.displayName))
            {
                return body.displayName;
            }
            return body.bodyName;
        }

        /// <summary>
        /// Direct legs supported by this planner:
        ///   * a direct child body (parent -> moon, or moon -> submoon);
        ///   * a direct parent body (moon -> planet);
        ///   * another planet orbiting the same star (sibling planets).
        /// Arbitrary destination routes are assembled from these legs by
        /// BodyRoutePlanner.
        /// </summary>
        public static bool IsSupportedTarget(CelestialBody source, CelestialBody target, out string reason)
        {
            reason = null;
            if (source == null || target == null || target.orbit == null)
            {
                reason = "没有可用的源天体或目标天体。";
                return false;
            }
            if (source == target)
            {
                reason = "目标不能是当前天体；请使用“当前天体轨道”模式。";
                return false;
            }
            if (source.isStar)
            {
                reason = "当前版本不支持从恒星轨道出发。";
                return false;
            }
            if (target.isStar)
            {
                reason = "当前版本不支持以恒星为目标。";
                return false;
            }
            if (target.referenceBody == source || source.referenceBody == target)
            {
                return true;
            }
            if (source.referenceBody != null && source.referenceBody.isStar &&
                target.referenceBody == source.referenceBody)
            {
                return true;
            }
            reason = "当前版本只能直接规划相邻层级（卫星↔母天体）或同一恒星系内的行星间转移；跨层级目标请使用自动航线。";
            return false;
        }

        public static double DefaultTargetAltitude(CelestialBody target)
        {
            if (target == null)
            {
                return 30000.0;
            }
            double minAltitude = Math.Max(2000.0, target.atmosphereDepth + 1000.0);
            double altitude = Math.Max(30000.0, target.atmosphereDepth + 20000.0);
            if (target.Radius < 100000.0)
            {
                altitude = Math.Max(minAltitude, 10000.0);
            }
            double maxAltitude = target.sphereOfInfluence * 0.5 - target.Radius;
            if (maxAltitude < minAltitude)
            {
                maxAltitude = minAltitude;
            }
            if (altitude > maxAltitude)
            {
                altitude = maxAltitude;
            }
            if (altitude < minAltitude)
            {
                altitude = minAltitude;
            }
            return altitude;
        }

        public static BodyTransferPlan Plan(Vessel vessel, CelestialBody target, double targetAltitudeMeters, out string error)
        {
            error = null;
            if (vessel == null || vessel.orbit == null || target == null)
            {
                error = "没有可用的飞船、轨道或目标天体。";
                return null;
            }
            if (vessel.situation != Vessel.Situations.ORBITING)
            {
                error = string.Format(
                    "需要飞船处于闭合环绕轨道（当前状态：{0}）。请先入轨并圆化。",
                    MissionPlanner.DescribeSituation(vessel.situation));
                return null;
            }
            CelestialBody source = vessel.mainBody;
            string supportError;
            if (!IsSupportedTarget(source, target, out supportError))
            {
                error = supportError;
                return null;
            }
            string altitudeError;
            if (!MissionPlanner.ValidateOrbitAltitude(target, targetAltitudeMeters, out altitudeError))
            {
                error = altitudeError;
                return null;
            }
            if (vessel.orbit.eccentricity >= 1.0)
            {
                error = "当前轨迹不是闭合轨道。";
                return null;
            }
            if (vessel.patchedConicSolver == null)
            {
                error = "当前飞船没有可用的轨道预测器。";
                return null;
            }
            if (!EnsureReflection())
            {
                error = "当前游戏版本缺少所需的转移规划接口，无法自动规划目标天体转移。";
                return null;
            }

            TransferDataSimple data = new TransferDataSimple(null, null);
            data.vessel = vessel;
            data.startingOrbit = vessel.orbit;
            data.SourceBody = source;
            data.TargetBody = target;
            data.transferCircularize = false;

            TransferTypeSimple transferType = new TransferTypeSimple();
            // TransferTypeSimple has a finalizer that blindly dereferences its
            // Maneuver Tool UI frame (appFrame). Our off-screen planning instance
            // never creates that UI, so let the GC finalizer run would throw a
            // NullReferenceException (and spam/crash the process on some runtimes).
            // The finalizer only unregisters UI events we never registered.
            GC.SuppressFinalize(transferType);
            SafeAbortBackgroundWorker worker = new SafeAbortBackgroundWorker();
            // Stock transfer math calls bw.ReportProgress() even when we only
            // want the result synchronously. BackgroundWorker throws from
            // ReportProgress unless reporting is enabled, so enable it.
            worker.WorkerReportsProgress = true;
            worker.WorkerSupportsCancellation = true;
            PrepareType(transferType, data, worker);

            double now = Planetarium.GetUniversalTime();
            bool sameSoi = target.referenceBody == source || source.referenceBody == target;
            bool ok;
            if (sameSoi)
            {
                ok = TryPlanSameSoi(vessel, target, transferType, worker, ref data, now, out error);
            }
            else
            {
                ok = TryPlanInterplanetary(vessel, target, transferType, worker, data, now, out error);
            }
            if (!ok)
            {
                if (error == null)
                {
                    error = "未能找到可用的转移窗口。";
                }
                return null;
            }
            if (data.startBurnTime <= now + 1.0)
            {
                error = "计算出的转移点火时间已经过去，请重新规划。";
                return null;
            }
            if (data.transferdV.magnitude <= 0.0)
            {
                error = "转移点火所需速度增量为零，规划无效。";
                return null;
            }

            BodyTransferPlan plan = new BodyTransferPlan();
            plan.Data = data;
            plan.TransferType = transferType;
            plan.TargetBody = target;
            plan.SameSoi = sameSoi;
            plan.SourceBodyName = DisplayName(source);
            plan.TargetBodyName = DisplayName(target);
            plan.TargetAltitude = targetAltitudeMeters;
            plan.TargetRadius = target.Radius + targetAltitudeMeters;
            plan.DepartureUt = data.startBurnTime;
            plan.ArrivalUt = data.arrivalTime;
            plan.TransferTime = data.transferTime;
            plan.InjectionDv = data.transferdV.magnitude;
            plan.Notes.Add("转移点火时间：T-" + AstroMath.FormatDuration(data.startBurnTime - now) + "。");
            plan.Notes.Add("抵达目标引力影响范围后自动规划捕获，并在捕获后圆化到 " +
                (targetAltitudeMeters / 1000.0).ToString("0.#") + " km。");
            Debug.Log(string.Format(
                "[NavPilot] Transfer planned: {0} -> {1}, sameSOI={2}, startUT={3:0.0}, tof={4:0.0}, injectionDv={5:0.0}",
                source.bodyName, target.bodyName, sameSoi, data.startBurnTime, data.transferTime,
                data.transferdV.magnitude));
            return plan;
        }

        private static bool TryPlanSameSoi(Vessel vessel, CelestialBody target, TransferTypeSimple transferType,
            SafeAbortBackgroundWorker worker, ref TransferDataSimple data, double now, out string error)
        {
            error = null;
            CelestialBody source = vessel.mainBody;
            Orbit targetOrbit = target.orbit;

            // For a child target, AlignmentTime's "same SOI" branch expects the
            // vessel's current orbit and the target's orbit around the current
            // body. For a parent target this is not a phase-aligned transfer, but
            // the additional seeds below cover the stock worker's seed and the
            // parking-orbit phase.
            double phase = TransferMath.AlignmentTime(data, vessel.orbit, targetOrbit, now, 0.0);
            double phaseSeed = now;
            if (!double.IsNaN(phase) && !double.IsInfinity(phase) && phase > 0.0)
            {
                phaseSeed = now + phase;
            }
            // The stock worker passes the parent body's heliocentric orbit to
            // AlignmentTime here. Keep that as an additional seed for parity
            // with the game's own Maneuver Creator (useful for inclined moons).
            double stockPhaseSeed = phaseSeed;
            if (vessel.mainBody != null && vessel.mainBody.orbit != null)
            {
                double stockPhase = TransferMath.AlignmentTime(data, vessel.mainBody.orbit, targetOrbit, now, 0.0);
                if (!double.IsNaN(stockPhase) && !double.IsInfinity(stockPhase) && stockPhase > 0.0)
                {
                    stockPhaseSeed = now + stockPhase;
                }
            }

            List<double> seedList = new List<double>();
            seedList.Add(phaseSeed);
            seedList.Add(stockPhaseSeed);
            seedList.Add(now);
            seedList.Add(now + targetOrbit.period * 0.5);
            if (source != null && source.referenceBody == target)
            {
                double parkingPeriod = vessel.orbit.period;
                if (!double.IsNaN(parkingPeriod) && !double.IsInfinity(parkingPeriod) && parkingPeriod > 0.0)
                {
                    seedList.Add(now + parkingPeriod * 0.25);
                    seedList.Add(now + parkingPeriod * 0.5);
                    seedList.Add(now + parkingPeriod * 0.75);
                }
            }
            // Extra nearby windows: if the first stock intercept is a collision
            // course, a small shift of the departure time usually changes the
            // arrival periapsis enough to make the encounter safe.
            double vesselPeriod = vessel.orbit.period;
            if (!double.IsNaN(vesselPeriod) && !double.IsInfinity(vesselPeriod) && vesselPeriod > 0.0)
            {
                double[] periodOffsets =
                {
                    -0.25, -0.125, -0.0625, 0.0625, 0.125, 0.25
                };
                for (int i = 0; i < periodOffsets.Length; i++)
                {
                    double candidate = phaseSeed + vesselPeriod * periodOffsets[i];
                    if (candidate > now)
                    {
                        seedList.Add(candidate);
                    }
                }
            }
            double targetPeriod = targetOrbit.period;
            if (!double.IsNaN(targetPeriod) && !double.IsInfinity(targetPeriod) && targetPeriod > 0.0)
            {
                double[] targetOffsets = { -0.04, -0.02, 0.02, 0.04 };
                for (int i = 0; i < targetOffsets.Length; i++)
                {
                    double candidate = phaseSeed + targetPeriod * targetOffsets[i];
                    if (candidate > now)
                    {
                        seedList.Add(candidate);
                    }
                }
            }
            double[] seeds = seedList.ToArray();

            for (int attempt = 0; attempt < seeds.Length; attempt++)
            {
                PrepareType(transferType, data, worker);
                data.startBurnTime = seeds[attempt];
                double calcDv = TransferMath.CalcSameSOITransferDV(data, vessel.orbit);
                if (calcDv <= 0.0)
                {
                    continue;
                }

                TransferDataSimple current = data;
                bool intercepted = CallDidWeIntercept(transferType, worker, ref current);
                if (!intercepted)
                {
                    continue;
                }
                data = current;

                // DidWeIntercept can still return true when its bounded collision
                // avoidance could not raise the arrival periapsis. Verify the
                // actual closest approach and try the next window if it is unsafe.
                double closestApproach;
                bool approachKnown = TryGetSameSoiClosestApproach(
                    vessel, target, data, worker, out closestApproach);
                if (approachKnown)
                {
                    double requiredRadius = target.Radius +
                        Math.Max(target.atmosphereDepth + MissionPlanner.MinOrbitClearance, 2000.0) +
                        2000.0;
                    if (closestApproach < requiredRadius)
                    {
                        Debug.LogWarning(string.Format(
                            "[NavPilot] Unsafe transfer window rejected: {0} closest approach {1:0.0} km (need > {2:0.0} km), startUT={3:0.0}",
                            target.bodyName, closestApproach / 1000.0, requiredRadius / 1000.0,
                            data.startBurnTime));
                        continue;
                    }
                    Debug.Log(string.Format(
                        "[NavPilot] Transfer arrival periapsis {0:0.0} km verified, startUT={1:0.0}",
                        (closestApproach - target.Radius) / 1000.0, data.startBurnTime));
                }

                PrepareType(transferType, data, worker);

                if (data.transferdV.magnitude > 0.0)
                {
                    return true;
                }
            }
            error = "未能找到当前天体与目标天体之间的可拦截转移窗口（可能需要先调整停车轨道倾角）。";
            return false;
        }

        private static bool TryGetSameSoiClosestApproach(Vessel vessel, CelestialBody target,
            TransferDataSimple data, SafeAbortBackgroundWorker worker, out double closestApproach)
        {
            closestApproach = double.NaN;
            if (_interceptBody == null || vessel == null || vessel.patchedConicSolver == null ||
                target == null || data == null)
            {
                return false;
            }
            try
            {
                Orbit startOrbit = vessel.patchedConicSolver.FindPatchContainingUT(data.startBurnTime);
                if (startOrbit == null)
                {
                    startOrbit = vessel.orbit;
                }
                Vector3d plannedDv = data.transferdV;
                Vector3d sameSoiDv = new Vector3d(0.0, 0.0, plannedDv.magnitude);
                object[] args =
                {
                    worker, startOrbit, target, sameSoiDv, data.startBurnTime, 5,
                    null, 0.0
                };
                bool intercepted = (bool)_interceptBody.Invoke(null, args);
                if (!intercepted)
                {
                    closestApproach = 0.0;
                    return true;
                }
                if (args[7] is double)
                {
                    closestApproach = (double)args[7];
                    if (double.IsNaN(closestApproach) || double.IsInfinity(closestApproach))
                    {
                        return false;
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                Exception inner = Unwrap(ex);
                Debug.LogWarning("[NavPilot] Could not verify transfer periapsis: " + inner.Message);
            }
            return false;
        }

        private static bool TryPlanInterplanetary(Vessel vessel, CelestialBody target, TransferTypeSimple transferType,
            SafeAbortBackgroundWorker worker, TransferDataSimple data, double now, out string error)
        {
            error = null;
            CelestialBody source = vessel.mainBody;
            Orbit sourceOrbit = source.orbit;
            Orbit targetOrbit = target.orbit;
            if (sourceOrbit == null || targetOrbit == null)
            {
                error = "缺少源天体或目标天体的轨道信息。";
                return false;
            }

            double phase = TransferMath.AlignmentTime(data, sourceOrbit, targetOrbit, now, 0.0);
            double baseStart = now;
            if (!double.IsNaN(phase) && !double.IsInfinity(phase) && phase > 0.0)
            {
                baseStart = now + phase;
            }
            double hohmann = TransferMath.HohmannTimeOfFlight(sourceOrbit, targetOrbit);
            if (double.IsNaN(hohmann) || double.IsInfinity(hohmann) || hohmann <= 0.0)
            {
                error = "无法计算目标天体的 Hohmann 转移时间。";
                return false;
            }

            // Fast path: the Hohmann phase window and the Hohmann time of flight.
            data.transferTime = hohmann;
            PrepareType(transferType, data, worker);
            double dv;
            if (CallFinalizeInterplanetary(transferType, data, worker, baseStart, out dv))
            {
                return true;
            }

            // Fallback: coarse search over a full transfer window, then refine/verify
            // the best few candidates with the stock ejection-angle alignment.
            double targetPeriod = targetOrbit.period;
            double sourcePeriod = sourceOrbit.period;
            if (targetPeriod <= 0.0 || sourcePeriod <= 0.0 ||
                double.IsNaN(targetPeriod) || double.IsNaN(sourcePeriod))
            {
                error = "无法计算转移窗口（轨道周期无效）。";
                return false;
            }

            double rateDifference = 1.0 / targetPeriod - 1.0 / sourcePeriod;
            double departureSpan;
            if (Math.Abs(rateDifference) < 1e-14)
            {
                departureSpan = 2.0 * sourcePeriod;
            }
            else
            {
                departureSpan = Math.Min(2.0 * Math.Abs(1.0 / rateDifference), 2.0 * sourcePeriod);
            }
            double lowerTof = Math.Max(hohmann - targetPeriod, hohmann * 0.5);
            double upperTof = lowerTof + Math.Min(2.0 * targetPeriod, hohmann);
            if (departureSpan <= 0.0 || upperTof <= lowerTof)
            {
                error = "无法计算转移窗口范围。";
                return false;
            }

            List<Candidate> candidates = new List<Candidate>();
            for (int i = 0; i < FallbackDepartureSamples; i++)
            {
                double startUt = now + departureSpan * i / (FallbackDepartureSamples - 1);
                for (int j = 0; j < FallbackTofSamples; j++)
                {
                    double tof = lowerTof + (upperTof - lowerTof) * j / (FallbackTofSamples - 1);
                    data.transferTime = tof;
                    double cost = TransferMath.TransferDV(data, startUt);
                    if (double.IsNaN(cost) || double.IsInfinity(cost) || cost <= 0.0)
                    {
                        continue;
                    }
                    Candidate candidate = new Candidate();
                    candidate.StartUt = startUt;
                    candidate.TransferTime = tof;
                    candidate.Cost = cost;
                    candidates.Add(candidate);
                }
            }
            candidates.Sort(delegate(Candidate a, Candidate b) { return a.Cost.CompareTo(b.Cost); });

            int attempts = Math.Min(candidates.Count, FallbackFinalizeAttempts);
            for (int i = 0; i < attempts; i++)
            {
                Candidate candidate = candidates[i];
                data.transferTime = candidate.TransferTime;
                PrepareType(transferType, data, worker);
                if (CallFinalizeInterplanetary(transferType, data, worker, candidate.StartUt, out dv))
                {
                    return true;
                }
            }

            error = "在搜索范围内没有找到可验证拦截的转移窗口（请先提高停车轨道高度或等待下一个窗口）。";
            return false;
        }

        private static void PrepareType(TransferTypeSimple transferType, TransferDataSimple data, SafeAbortBackgroundWorker worker)
        {
            ((TransferTypeBase)transferType).currentSelectedTransfer = data;
            SetTransferInstancePrivateFields(transferType, data);
            if (_bwField != null)
            {
                _bwField.SetValue(transferType, worker);
            }
            if (_foundInterceptField != null)
            {
                _foundInterceptField.SetValue(transferType, false);
            }
        }

        internal static void SetTransferInstancePrivateFields(TransferTypeSimple transferType, TransferDataSimple data)
        {
            if (transferType == null || data == null)
            {
                return;
            }
            if (_transferDataSimpleField != null)
            {
                _transferDataSimpleField.SetValue(transferType, data);
            }
        }

        private static bool CallDidWeIntercept(TransferTypeSimple transferType, SafeAbortBackgroundWorker worker,
            ref TransferDataSimple data)
        {
            try
            {
                object[] args = new object[] { worker, data };
                object result = _didWeIntercept.Invoke(transferType, args);
                data = (TransferDataSimple)args[1];
                return result is bool && (bool)result;
            }
            catch (Exception ex)
            {
                Exception inner = Unwrap(ex);
                Debug.LogWarning("[NavPilot] DidWeIntercept failed: " + inner.Message + "\n" + inner.StackTrace);
                return false;
            }
        }

        private static bool CallFinalizeInterplanetary(TransferTypeSimple transferType, TransferDataSimple data,
            SafeAbortBackgroundWorker worker, double startUt, out double dv)
        {
            dv = -1.0;
            if (_foundInterceptField != null)
            {
                _foundInterceptField.SetValue(transferType, false);
            }
            try
            {
                object result = _finalizeTransferDv.Invoke(transferType, new object[] { data, startUt, worker });
                dv = result is double ? (double)result : -1.0;
                bool found = false;
                if (_foundInterceptField != null)
                {
                    object fieldValue = _foundInterceptField.GetValue(transferType);
                    found = fieldValue is bool && (bool)fieldValue;
                }
                return found && dv > 0.0;
            }
            catch (Exception ex)
            {
                Exception inner = Unwrap(ex);
                Debug.LogWarning("[NavPilot] FinalizeTransferDV failed: " + inner.Message + "\n" + inner.StackTrace);
                dv = -1.0;
                return false;
            }
        }

        private static Exception Unwrap(Exception ex)
        {
            TargetInvocationException invocation = ex as TargetInvocationException;
            if (invocation != null && invocation.InnerException != null)
            {
                return invocation.InnerException;
            }
            return ex;
        }

        private static bool EnsureReflection()
        {
            if (_reflectionAttempted)
            {
                return _reflectionReady;
            }
            _reflectionAttempted = true;
            try
            {
                Type type = typeof(TransferTypeSimple);
                BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                _finalizeTransferDv = type.GetMethod(
                    "FinalizeTransferDV", flags, null,
                    new Type[] { typeof(TransferDataSimple), typeof(double), typeof(SafeAbortBackgroundWorker) }, null);
                _didWeIntercept = type.GetMethod(
                    "DidWeIntercept", flags, null,
                    new Type[] { typeof(SafeAbortBackgroundWorker), typeof(TransferDataSimple).MakeByRefType() }, null);
                _interceptBody = typeof(TransferMath).GetMethod(
                    "InterceptBody",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new Type[]
                    {
                        typeof(SafeAbortBackgroundWorker), typeof(Orbit), typeof(CelestialBody),
                        typeof(Vector3d), typeof(double), typeof(int),
                        typeof(Orbit).MakeByRefType(), typeof(double).MakeByRefType()
                    },
                    null);
                _foundInterceptField = type.GetField("foundIntercept", flags);
                _bwField = type.GetField("bw", flags);
                _transferDataSimpleField = type.GetField("transferDataSimple", flags);
                _reflectionReady = _finalizeTransferDv != null && _didWeIntercept != null && _foundInterceptField != null;
                if (!_reflectionReady)
                {
                    Debug.LogWarning("[NavPilot] KSP transfer planner internals were not found; body transfers are unavailable.");
                }
            }
            catch (Exception ex)
            {
                _reflectionReady = false;
                Debug.LogWarning("[NavPilot] Could not inspect KSP transfer planner: " + ex.Message);
            }
            return _reflectionReady;
        }
    }
}
