using System.Collections.Generic;

namespace NavPilot
{
    /// <summary>
    /// Shared maneuver-node helpers.
    ///
    /// IMPORTANT: remove nodes with ManeuverNode.RemoveSelf(). Calling
    /// PatchedConicSolver.RemoveManeuverNode() alone leaves the map gizmo
    /// (the visible node icon) alive. RemoveSelf detaches the gizmo, removes
    /// the scaled-space target and THEN removes the node from the solver.
    /// </summary>
    internal static class KspNodeUtil
    {
        public static void ClearAllNodes(Vessel vessel)
        {
            if (vessel == null || vessel.patchedConicSolver == null)
            {
                return;
            }
            PatchedConicSolver solver = vessel.patchedConicSolver;
            ManeuverNode[] nodes = solver.maneuverNodes.ToArray();
            for (int i = 0; i < nodes.Length; i++)
            {
                if (nodes[i] != null)
                {
                    nodes[i].RemoveSelf();
                }
            }
            // Defensive fallback: RemoveSelf should have emptied the list.
            if (solver.maneuverNodes.Count > 0)
            {
                ManeuverNode[] rest = solver.maneuverNodes.ToArray();
                for (int i = 0; i < rest.Length; i++)
                {
                    if (rest[i] != null)
                    {
                        solver.RemoveManeuverNode(rest[i]);
                    }
                }
            }
            solver.UpdateFlightPlan();
        }

        public static void InstallBurns(Vessel vessel, List<PlannedBurn> burns)
        {
            if (vessel == null || vessel.patchedConicSolver == null || burns == null)
            {
                return;
            }
            PatchedConicSolver solver = vessel.patchedConicSolver;
            for (int i = 0; i < burns.Count; i++)
            {
                PlannedBurn burn = burns[i];
                if (burn == null)
                {
                    continue;
                }
                ManeuverNode node = solver.AddManeuverNode(burn.Ut);
                if (node == null)
                {
                    continue;
                }
                node.OnGizmoUpdated(new Vector3d(burn.Radial, burn.Normal, burn.Prograde), burn.Ut);
            }
        }

        public static List<ManeuverNode> GetFutureNodes(Vessel vessel)
        {
            List<ManeuverNode> result = new List<ManeuverNode>();
            if (vessel == null || vessel.patchedConicSolver == null)
            {
                return result;
            }
            double now = Planetarium.GetUniversalTime();
            foreach (ManeuverNode node in vessel.patchedConicSolver.maneuverNodes)
            {
                if (node != null && node.UT > now + 1.0)
                {
                    result.Add(node);
                }
            }
            result.Sort(delegate(ManeuverNode a, ManeuverNode b) { return a.UT.CompareTo(b.UT); });
            return result;
        }

        public static bool HasFutureNodes(Vessel vessel)
        {
            if (vessel == null || vessel.patchedConicSolver == null)
            {
                return false;
            }
            double now = Planetarium.GetUniversalTime();
            foreach (ManeuverNode node in vessel.patchedConicSolver.maneuverNodes)
            {
                if (node != null && node.UT > now + 1.0)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
