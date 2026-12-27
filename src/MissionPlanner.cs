using System;
using System.Collections.Generic;
using UnityEngine;

namespace NavPilot
{
    public class PlannedBurn
    {
        public double Ut;
        public double Radial;
        public double Normal;
        public double Prograde;
        public string Label;

        public double Magnitude
        {
            get { return Math.Sqrt(Radial * Radial + Normal * Normal + Prograde * Prograde); }
        }
    }

    public class MissionPlan
    {
        public string BodyName = "";
        public double TargetAltitude;   // metres above sea level
        public double TargetRadius;     // metres from the body centre
        public double TotalDv;
        public double AvailableDv;
        public bool HasDeltaVInfo;
        public bool InsufficientDeltaV;
        public bool AlreadyInTargetOrbit;
        public double CreatedAtUt;
        public List<PlannedBurn> Burns = new List<PlannedBurn>();
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Orbit planning helpers.
    ///
    /// v0.1 planner: circularise into a target altitude around the CURRENT body,
    /// in the current orbital plane.
    ///
    /// The first burn is placed at the next apoapsis of the current orbit. At an
    /// apsis the velocity has no radial component, so the node is purely
    /// prograde/retrograde. That keeps the node axes unambiguous and means the
    /// planner does not need any plane-change or radial-component handling yet.
    /// </summary>
    public static class MissionPlanner
    {
        public const double MinOrbitClearance = 1000.0;

        public static string DescribeSituation(Vessel.Situations situation)
        {
            switch (situation)
            {
                case Vessel.Situations.LANDED: return "已着陆";
                case Vessel.Situations.SPLASHED: return "已溅落";
                case Vessel.Situations.PRELAUNCH: return "发射前";
                case Vessel.Situations.FLYING: return "飞行中";
                case Vessel.Situations.SUB_ORBITAL: return "亚轨道";
                case Vessel.Situations.ORBITING: return "环绕轨道";
                case Vessel.Situations.ESCAPING: return "逃逸轨道";
                case Vessel.Situations.DOCKED: return "已对接";
                default: return situation.ToString();
            }
        }

        public static bool ValidateOrbitAltitude(CelestialBody body, double targetAltitudeMeters, out string error)
        {
            error = null;
            if (body == null)
            {
                error = "没有可用的天体。";
                return false;
            }
            if (double.IsNaN(targetAltitudeMeters) || double.IsInfinity(targetAltitudeMeters))
            {
                error = "目标高度不是有效数字。";
                return false;
            }
            double minAltitude = Math.Max(2000.0, body.atmosphereDepth + MinOrbitClearance);
            if (targetAltitudeMeters <= minAltitude)
            {
                error = string.Format(
                    "目标高度必须高于 {0:0.0} km（大气层 {1:0.0} km 加安全余量）。",
                    minAltitude / 1000.0, body.atmosphereDepth / 1000.0);
                return false;
            }
            double targetRadius = body.Radius + targetAltitudeMeters;
            double maxRadius = body.sphereOfInfluence * 0.9;
            if (targetRadius >= maxRadius)
            {
                error = string.Format(
                    "目标高度必须低于 {0:0.0} km（{1} 引力影响范围的 90%）。",
                    (maxRadius - body.Radius) / 1000.0, body.displayName);
                return false;
            }
            return true;
        }

        public static MissionPlan PlanCircularOrbit(Vessel vessel, double targetAltitudeMeters, out string error)
        {
            error = null;

            if (vessel == null || vessel.orbit == null)
            {
                error = "没有可用的飞船或轨道。";
                return null;
            }
            CelestialBody body = vessel.mainBody;
            if (body == null)
            {
                error = "没有可用的主天体。";
                return null;
            }
            if (vessel.situation != Vessel.Situations.ORBITING)
            {
                error = string.Format(
                    "需要飞船处于闭合环绕轨道（当前状态：{0}）。请先入轨并圆化。",
                    DescribeSituation(vessel.situation));
                return null;
            }
            if (vessel.orbit.eccentricity >= 1.0)
            {
                error = "当前轨迹不是闭合轨道。";
                return null;
            }
            if (!ValidateOrbitAltitude(body, targetAltitudeMeters, out error))
            {
                return null;
            }

            double mu = body.gravParameter;
            double now = Planetarium.GetUniversalTime();
            Orbit orbit = vessel.orbit;

            MissionPlan plan = new MissionPlan();
            plan.BodyName = body.displayName;
            plan.TargetAltitude = targetAltitudeMeters;
            plan.TargetRadius = body.Radius + targetAltitudeMeters;
            plan.CreatedAtUt = now;

            // Read the stock delta-v readout when it is ready. This is only a
            // warning, never a hard requirement (RCS/staging edge cases exist).
            VesselDeltaV vesselDv = vessel.VesselDeltaV;
            if (vesselDv != null && vesselDv.IsReady)
            {
                plan.AvailableDv = vesselDv.TotalDeltaVVac;
                plan.HasDeltaVInfo = true;
            }

            bool circularEnough =
                Math.Abs(orbit.PeA - targetAltitudeMeters) < 100.0 &&
                Math.Abs(orbit.ApA - targetAltitudeMeters) < 100.0;
            if (circularEnough)
            {
                plan.AlreadyInTargetOrbit = true;
                plan.Notes.Add("已经在目标高度的圆轨道上。");
                plan.InsufficientDeltaV = false;
                return plan;
            }

            // First impulse at the next apoapsis. ApR is the apoapsis radius of
            // the current orbit; speed there comes from the vis-viva equation.
            double ut1 = orbit.GetNextApoapsisTime(now);
            if (double.IsNaN(ut1) || double.IsInfinity(ut1))
            {
                error = "无法确定当前轨道的下一条远拱点。";
                return null;
            }
            double utPe = orbit.GetNextPeriapsisTime(now);
            if (double.IsNaN(utPe) || double.IsInfinity(utPe))
            {
                error = "无法确定当前轨道的下一条近拱点。";
                return null;
            }
            double period = orbit.period;
            if (period <= 0.0 || double.IsNaN(period) || double.IsInfinity(period))
            {
                error = "无法确定当前轨道的周期。";
                return null;
            }
            // Do not place a node in the next few seconds.
            if (ut1 < now + 10.0)
            {
                double laps = Math.Ceiling((now + 10.0 - ut1) / period);
                ut1 += laps * period;
            }
            if (utPe < now + 10.0)
            {
                double laps = Math.Ceiling((now + 10.0 - utPe) / period);
                utPe += laps * period;
            }

            double r1 = orbit.ApR;
            double v1 = Math.Sqrt(mu * (2.0 / r1 - 1.0 / orbit.semiMajorAxis));
            double transferSma = AstroMath.HohmannTransferSma(r1, plan.TargetRadius);
            double transferSpeed1 = AstroMath.TransferSpeedAtRadius(mu, r1, transferSma);
            double dv1 = transferSpeed1 - v1;
            double transferTime = AstroMath.HohmannTransferTime(mu, r1, plan.TargetRadius);
            double dv2 = AstroMath.CircularSpeed(mu, plan.TargetRadius) -
                         AstroMath.TransferSpeedAtRadius(mu, plan.TargetRadius, transferSma);

            // After the improved capture plan the craft can already be on the
            // transfer ellipse with its periapsis at the requested altitude.
            // In that case burn 1 would be zero and waiting for "next apoapsis
            // + half a transfer period" would skip the very next periapsis.
            // Circularise at the next periapsis instead.
            bool alreadyOnTransferToTargetPeri =
                Math.Abs(dv1) <= 0.01 &&
                Math.Abs(orbit.PeR - plan.TargetRadius) < 500.0;

            if (!alreadyOnTransferToTargetPeri && Math.Abs(dv1) > 0.01)
            {
                PlannedBurn burn = new PlannedBurn();
                burn.Ut = ut1;
                burn.Radial = 0.0;
                burn.Normal = 0.0;
                burn.Prograde = dv1;
                burn.Label = dv1 >= 0.0 ? "转移点火（顺行）" : "转移点火（逆行）";
                plan.Burns.Add(burn);
            }

            if (Math.Abs(dv2) > 0.01)
            {
                PlannedBurn burn = new PlannedBurn();
                burn.Ut = alreadyOnTransferToTargetPeri ? utPe : ut1 + transferTime;
                burn.Radial = 0.0;
                burn.Normal = 0.0;
                burn.Prograde = dv2;
                burn.Label = "在目标高度圆化";
                plan.Burns.Add(burn);
            }

            foreach (PlannedBurn burn in plan.Burns)
            {
                plan.TotalDv += burn.Magnitude;
            }

            plan.Notes.Add("目标轨道为圆轨道，与当前轨道同平面。");
            if (alreadyOnTransferToTargetPeri)
            {
                plan.Notes.Add("当前轨道已到达目标近拱点，直接在下一个近拱点圆化。");
            }
            else
            {
                plan.Notes.Add("第 1 次点火安排在下一条远拱点；第 2 次点火在半个转移周期之后。");
            }
            if (plan.Burns.Count == 0)
            {
                plan.AlreadyInTargetOrbit = true;
                plan.Notes.Add("无需点火。");
            }

            if (plan.HasDeltaVInfo)
            {
                plan.InsufficientDeltaV = plan.TotalDv > plan.AvailableDv + 0.01;
            }

            Debug.Log(string.Format(
                "[NavPilot] Circular orbit planned: body={0}, PeA={1:0.0} km, ApA={2:0.0} km, targetAlt={3:0.0} km, burns={4}, totalDv={5:0.0}, alreadyTransferToPeri={6}",
                body.bodyName, orbit.PeA / 1000.0, orbit.ApA / 1000.0,
                targetAltitudeMeters / 1000.0, plan.Burns.Count, plan.TotalDv,
                alreadyOnTransferToTargetPeri));

            return plan;
        }

        /// <summary>
        /// Plans the single capture burn at the arrival periapsis around the
        /// target body. The resulting orbit is bound:
        ///   * arrival periapsis below the requested final altitude: capture into
        ///     an ellipse with apoapsis at the requested altitude;
        ///   * otherwise: capture into a circular orbit at the arrival periapsis,
        ///     and the normal circular-orbit planner lowers it afterwards.
        /// The regular PlanCircularOrbit pass (after this burn) does the final
        /// circularisation, so it uses the actual post-capture orbit.
        /// </summary>
        public static bool TryPlanCaptureBurn(Vessel vessel, CelestialBody target, double targetAltitudeMeters,
            out PlannedBurn burn, out string error)
        {
            burn = null;
            error = null;

            if (vessel == null || vessel.orbit == null || target == null)
            {
                error = "没有可用的飞船或目标天体。";
                return false;
            }
            if (vessel.mainBody != target)
            {
                error = "飞船尚未进入目标天体的引力影响范围。";
                return false;
            }
            string altitudeError;
            if (!ValidateOrbitAltitude(target, targetAltitudeMeters, out altitudeError))
            {
                error = altitudeError;
                return false;
            }

            Orbit orbit = vessel.orbit;
            double now = Planetarium.GetUniversalTime();
            double rp = orbit.PeR;
            double safetyAltitude = Math.Max(target.atmosphereDepth + MinOrbitClearance, 2000.0);
            double safetyRadius = target.Radius + safetyAltitude;
            if (rp <= safetyRadius)
            {
                error = string.Format(
                    "预计到达近拱点高度约 {0:0.0} km（距中心 {1:0.0} km），低于安全高度 {2:0.0} km，无法安全捕获。",
                    (rp - target.Radius) / 1000.0, rp / 1000.0, safetyAltitude / 1000.0);
                return false;
            }

            double peUt;
            if (orbit.eccentricity < 1.0)
            {
                peUt = orbit.GetNextPeriapsisTime(now);
            }
            else
            {
                // Orbit.timeToPe is valid for hyperbolic orbits as well; positive
                // before periapsis and negative after it.
                peUt = now + orbit.timeToPe;
            }
            if (double.IsNaN(peUt) || double.IsInfinity(peUt) || peUt <= now + 1.0)
            {
                error = "已错过到达近拱点，无法自动捕获。";
                return false;
            }

            double mu = target.gravParameter;
            double targetRadius = target.Radius + targetAltitudeMeters;
            double vp = orbit.getOrbitalSpeedAtDistance(rp);
            // Always capture into an ellipse whose opposite apsis is the final
            // target altitude. This avoids first circularising at a high arrival
            // periapsis and then lowering again; the following normal circular
            // orbit pass simply circularises at the target apsis.
            double captureSma = 0.5 * (rp + targetRadius);
            double targetPeSpeed = AstroMath.TransferSpeedAtRadius(mu, rp, captureSma);
            double dv = targetPeSpeed - vp;

            // A negligible burn is not worth a node. For virtually all real
            // arrivals (hyperbolic or a high ellipse) dv is far larger than this.
            if (Math.Abs(dv) < 0.05)
            {
                return true;
            }

            PlannedBurn capture = new PlannedBurn();
            capture.Ut = peUt;
            capture.Radial = 0.0;
            capture.Normal = 0.0;
            capture.Prograde = dv;
            capture.Label = "捕获点火";
            burn = capture;
            Debug.Log(string.Format(
                "[NavPilot] Capture planned: body={0}, PeA={1:0.0} km, ApA={2:0.0} km, targetAlt={3:0.0} km, dv={4:0.0} m/s, ut={5:0.0}, captureSma={6:0.0} km",
                target.bodyName, (rp - target.Radius) / 1000.0, orbit.ApA / 1000.0,
                targetAltitudeMeters / 1000.0, dv, peUt, captureSma / 1000.0));
            return true;
        }
    }
}
