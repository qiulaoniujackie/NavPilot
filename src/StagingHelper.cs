using System;
using System.Collections.Generic;
using KSP.UI.Screens;
using UnityEngine;

namespace NavPilot
{
    /// <summary>
    /// Conservative automatic staging. The current stage is only abandoned when
    /// it has no ignited, non-flameout engine able to produce thrust, while a
    /// later stage still has usable delta-v in the stock staging plan.
    ///
    /// Do not look for the current stage in OperatingStageInfo: with KSP's
    /// multiple-info-list optimisation that public list normally contains only
    /// stages below StageManager.CurrentStage. The previous implementation did
    /// just that, so NeedsStaging() returned false forever and a stage that
    /// burned dry was never replaced. Actual thrust availability does not depend
    /// on which delta-v list version is currently active.
    /// </summary>
    public static class StagingHelper
    {
        private const double UsableDeltaV = 0.01;

        /// <summary>
        /// True when the current stage is out of usable delta-v and a later stage
        /// still has delta-v. Returns false if the stock data is not ready yet.
        /// </summary>
        public static bool NeedsStaging(Vessel vessel)
        {
            if (vessel == null || StageManager.Instance == null)
            {
                return false;
            }
            int currentStage = StageManager.CurrentStage;
            if (currentStage <= 0)
            {
                return false;
            }
            // An engine that is ignited (even at zero throttle) and not flameout
            // can still produce thrust if its stage has propellant. Never throw
            // such a stage away merely because a delta-v cache listing omitted it.
            if (GetIgnitedThrust(vessel) > 0.0)
            {
                return false;
            }
            VesselDeltaV vesselDv = vessel.VesselDeltaV;
            if (vesselDv == null || !vesselDv.IsReady)
            {
                return false;
            }
            List<DeltaVStageInfo> stages;
            try
            {
                stages = vesselDv.OperatingStageInfo;
            }
            catch
            {
                return false;
            }
            if (stages == null || stages.Count == 0)
            {
                return false;
            }

            bool futureHasDeltaV = false;
            for (int i = 0; i < stages.Count; i++)
            {
                DeltaVStageInfo stage = stages[i];
                if (stage == null)
                {
                    continue;
                }
                if (stage.stage < currentStage &&
                    GetDeltaV(vessel, stage) > UsableDeltaV)
                {
                    futureHasDeltaV = true;
                    break;
                }
            }
            return futureHasDeltaV;
        }

        /// <summary>
        /// Activates exactly one staging step. Returns true only when KSP really
        /// moved to a new stage (not when the staging cooldown rejected it).
        /// </summary>
        public static bool TryStageNext(Vessel vessel)
        {
            if (vessel == null || StageManager.Instance == null || !vessel.IsControllable)
            {
                return false;
            }
            try
            {
                int before = StageManager.CurrentStage;
                if (before <= 0)
                {
                    return false;
                }
                StageManager.ActivateNextStage();
                int after = StageManager.CurrentStage;
                if (after == before)
                {
                    return false;
                }
                Debug.Log("[NavPilot] Auto-staged: " + before + " -> " + after +
                          " (" + vessel.vesselName + ")");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NavPilot] Auto-staging failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Maximum vacuum thrust of currently ignited engines, in kN.
        /// </summary>
        public static double GetIgnitedThrust(Vessel vessel)
        {
            if (vessel == null || vessel.parts == null)
            {
                return 0.0;
            }
            double total = 0.0;
            for (int i = 0; i < vessel.parts.Count; i++)
            {
                Part part = vessel.parts[i];
                if (part == null || part.Modules == null)
                {
                    continue;
                }
                for (int j = 0; j < part.Modules.Count; j++)
                {
                    ModuleEngines engine = part.Modules[j] as ModuleEngines;
                    if (engine == null || !engine.EngineIgnited || engine.flameout)
                    {
                        continue;
                    }
                    double thrust = engine.MaxThrustOutputVac(true);
                    if (!double.IsNaN(thrust) && thrust > 0.0)
                    {
                        total += thrust;
                    }
                }
            }
            return total;
        }

        private static double GetDeltaV(Vessel vessel, DeltaVStageInfo stage)
        {
            double vacuum = stage.deltaVinVac;
            if (!double.IsNaN(vacuum) && !double.IsInfinity(vacuum) && vacuum > 0.0)
            {
                if (vessel != null && vessel.atmDensity > 0.000001)
                {
                    double atAsl = stage.deltaVatASL;
                    if (!double.IsNaN(atAsl) && !double.IsInfinity(atAsl) && atAsl > 0.0)
                    {
                        return atAsl;
                    }
                }
                return vacuum;
            }
            double actual = stage.deltaVActual;
            return double.IsNaN(actual) || double.IsInfinity(actual) ? 0.0 : actual;
        }
    }
}
