using System;
using System.Collections.Generic;
using System.Text;

namespace NavPilot
{
    public enum BodyRouteLegKind
    {
        ToParent,
        ToChild,
        PlanetSibling
    }

    /// <summary>
    /// A sequence of bodies starting at the current body and ending at the
    /// destination. Each leg is either child -> parent, parent -> child, or
    /// planet -> planet around the same star.
    /// </summary>
    public class BodyRoute
    {
        public List<CelestialBody> Bodies = new List<CelestialBody>();
        public List<BodyRouteLegKind> LegKinds = new List<BodyRouteLegKind>();
        private string _displayPath;

        public int LegCount
        {
            get { return Bodies.Count > 1 ? Bodies.Count - 1 : 0; }
        }

        public string DisplayPath()
        {
            if (_displayPath != null)
            {
                return _displayPath;
            }
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < Bodies.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(" → ");
                }
                builder.Append(BodyTransferPlanner.DisplayName(Bodies[i]));
            }
            _displayPath = builder.ToString();
            return _displayPath;
        }
    }

    /// <summary>
    /// Builds routes through the celestial-body tree.
    ///
    /// The route uses only stock-supported direct transfers:
    ///   * a body and its direct parent (same-SOI, both directions);
    ///   * planets orbiting the same star (stock interplanetary transfer math).
    /// If the lowest common ancestor is not a star, the route simply goes up to
    /// that ancestor and then down to the target. If it is a star, the route
    /// goes up to the source planet, crosses to the target planet, and goes down.
    /// This intentionally avoids sibling-moon "interplanetary" calculations;
    /// sibling moons instead transit through their parent body.
    /// </summary>
    public static class BodyRoutePlanner
    {
        public static BodyRoute BuildRoute(CelestialBody source, CelestialBody target, out string error)
        {
            error = null;
            if (source == null || target == null)
            {
                error = "没有可用的起点或目标天体。";
                return null;
            }
            if (source == target)
            {
                error = "目标不能是当前天体；请使用“当前天体轨道”模式。";
                return null;
            }
            if (source.isStar || target.isStar)
            {
                error = "当前版本不支持把恒星作为起点或目的地。";
                return null;
            }
            if (source.orbit == null || target.orbit == null)
            {
                error = "缺少起点或目标天体的轨道信息。";
                return null;
            }

            List<CelestialBody> sourceChain = BuildChain(source);
            List<CelestialBody> targetChain = BuildChain(target);
            CelestialBody lca = null;
            for (int i = 0; i < sourceChain.Count && lca == null; i++)
            {
                for (int j = 0; j < targetChain.Count; j++)
                {
                    if (sourceChain[i] == targetChain[j])
                    {
                        lca = sourceChain[i];
                        break;
                    }
                }
            }
            if (lca == null)
            {
                error = "无法在同一个天体树中找到共同母天体。";
                return null;
            }

            BodyRoute route = new BodyRoute();
            if (lca.isStar)
            {
                CelestialBody sourcePlanet = DirectChildUnder(lca, sourceChain);
                CelestialBody targetPlanet = DirectChildUnder(lca, targetChain);
                if (sourcePlanet == null || targetPlanet == null)
                {
                    error = "无法确定行星级的出发/到达中转天体。";
                    return null;
                }

                // Climb from the source to its planet.
                for (int i = 0; i < sourceChain.Count; i++)
                {
                    route.Bodies.Add(sourceChain[i]);
                    if (sourceChain[i] == sourcePlanet)
                    {
                        break;
                    }
                }
                if (route.Bodies[route.Bodies.Count - 1] != sourcePlanet)
                {
                    error = "无法构造出发行星段。";
                    return null;
                }

                // Cross from the source planet to the target planet.
                if (route.Bodies[route.Bodies.Count - 1] != targetPlanet)
                {
                    route.Bodies.Add(targetPlanet);
                }

                // Descend from the target planet to the target.
                List<CelestialBody> descent = new List<CelestialBody>();
                CelestialBody current = target;
                int descentGuard = 0;
                while (current != null && current != targetPlanet && descentGuard++ < 64)
                {
                    descent.Add(current);
                    current = current.referenceBody;
                }
                if (current != targetPlanet)
                {
                    error = "无法构造到达目标段。";
                    return null;
                }
                for (int i = descent.Count - 1; i >= 0; i--)
                {
                    route.Bodies.Add(descent[i]);
                }
            }
            else
            {
                // Climb to the lowest common ancestor (which is not a star).
                for (int i = 0; i < sourceChain.Count; i++)
                {
                    route.Bodies.Add(sourceChain[i]);
                    if (sourceChain[i] == lca)
                    {
                        break;
                    }
                }
                if (route.Bodies[route.Bodies.Count - 1] != lca)
                {
                    error = "无法构造共同母天体段。";
                    return null;
                }

                // Descend to the target.
                List<CelestialBody> descent = new List<CelestialBody>();
                CelestialBody current = target;
                int descentGuard = 0;
                while (current != null && current != lca && descentGuard++ < 64)
                {
                    descent.Add(current);
                    current = current.referenceBody;
                }
                if (current != lca)
                {
                    error = "无法构造目标下降段。";
                    return null;
                }
                for (int i = descent.Count - 1; i >= 0; i--)
                {
                    route.Bodies.Add(descent[i]);
                }
            }

            if (route.Bodies.Count < 2 || route.Bodies[0] != source ||
                route.Bodies[route.Bodies.Count - 1] != target)
            {
                error = "生成的航线起止点不正确。";
                return null;
            }

            for (int i = 0; i < route.Bodies.Count - 1; i++)
            {
                CelestialBody from = route.Bodies[i];
                CelestialBody to = route.Bodies[i + 1];
                BodyRouteLegKind kind;
                if (from.referenceBody == to)
                {
                    kind = BodyRouteLegKind.ToParent;
                }
                else if (to.referenceBody == from)
                {
                    kind = BodyRouteLegKind.ToChild;
                }
                else if (from.referenceBody != null && from.referenceBody == to.referenceBody)
                {
                    kind = BodyRouteLegKind.PlanetSibling;
                }
                else
                {
                    error = "航线包含不连续的天体段。";
                    return null;
                }

                string legError;
                if (!BodyTransferPlanner.IsSupportedTarget(from, to, out legError))
                {
                    error = legError ?? "该航段暂不支持。";
                    return null;
                }
                route.LegKinds.Add(kind);
            }
            return route;
        }

        /// <summary>
        /// All non-star bodies in the source's celestial tree except the source
        /// itself, in parent-before-child order grouped by planet.
        /// </summary>
        public static List<CelestialBody> GetAllDestinations(CelestialBody source)
        {
            if (source == null || source.isStar || FlightGlobals.fetch == null)
            {
                return new List<CelestialBody>();
            }
            return GetAllDestinations(source, FlightGlobals.fetch.bodies);
        }

        public static List<CelestialBody> GetAllDestinations(CelestialBody source, IEnumerable<CelestialBody> bodies)
        {
            List<CelestialBody> result = new List<CelestialBody>();
            if (source == null || source.isStar || bodies == null)
            {
                return result;
            }

            Dictionary<CelestialBody, List<CelestialBody>> children =
                new Dictionary<CelestialBody, List<CelestialBody>>();
            foreach (CelestialBody body in bodies)
            {
                if (body == null || body.referenceBody == null)
                {
                    continue;
                }
                // KSP's Sun reports itself as its own reference body. Never add
                // that self-reference to the child map, or the traversal would
                // recurse forever and overflow the stack during flight startup.
                if (body.referenceBody == body)
                {
                    continue;
                }
                List<CelestialBody> list;
                if (!children.TryGetValue(body.referenceBody, out list))
                {
                    list = new List<CelestialBody>();
                    children[body.referenceBody] = list;
                }
                list.Add(body);
            }

            CelestialBody root = source;
            int guard = 0;
            while (root.referenceBody != null && root.referenceBody != root && guard < 64)
            {
                root = root.referenceBody;
                guard++;
            }
            // Iterative pre-order traversal. Avoids recursion depth limits and
            // uses visited to tolerate self-referencing roots (KSP's Sun) or any
            // modded cycle.
            Stack<CelestialBody> stack = new Stack<CelestialBody>();
            HashSet<CelestialBody> visited = new HashSet<CelestialBody>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                CelestialBody node = stack.Pop();
                if (node == null || !visited.Add(node))
                {
                    continue;
                }
                if (node != source && !node.isStar && node.orbit != null)
                {
                    result.Add(node);
                }
                List<CelestialBody> childList;
                if (!children.TryGetValue(node, out childList))
                {
                    continue;
                }
                childList.Sort(CompareBodies);
                for (int i = childList.Count - 1; i >= 0; i--)
                {
                    stack.Push(childList[i]);
                }
            }

            // Put the current body's direct children first, then its (non-star)
            // direct parent, then every other reachable body. This makes the
            // first entry (and the auto-selected target) a natural local target.
            List<CelestialBody> directChildren = new List<CelestialBody>();
            List<CelestialBody> directParent = new List<CelestialBody>();
            List<CelestialBody> others = new List<CelestialBody>();
            for (int i = 0; i < result.Count; i++)
            {
                CelestialBody body = result[i];
                if (source != null && body.referenceBody == source)
                {
                    directChildren.Add(body);
                }
                else if (source != null && source.referenceBody != null &&
                         body == source.referenceBody)
                {
                    directParent.Add(body);
                }
                else
                {
                    others.Add(body);
                }
            }
            result.Clear();
            result.AddRange(directChildren);
            result.AddRange(directParent);
            result.AddRange(others);
            return result;
        }

        /// <summary>
        /// Parking altitude for the destination body of a leg. Intermediate
        /// bodies use the safe default altitude; the last leg uses the altitude
        /// chosen by the player.
        /// </summary>
        public static double GetLegAltitude(BodyRoute route, int destinationIndex, double finalAltitude)
        {
            if (route == null || route.Bodies == null)
            {
                return finalAltitude;
            }
            return GetLegAltitude(route.Bodies, destinationIndex, finalAltitude);
        }

        public static double GetLegAltitude(List<CelestialBody> bodies, int destinationIndex, double finalAltitude)
        {
            if (bodies == null || bodies.Count == 0)
            {
                return finalAltitude;
            }
            if (destinationIndex <= 0 || destinationIndex >= bodies.Count)
            {
                return finalAltitude;
            }
            if (destinationIndex == bodies.Count - 1)
            {
                return finalAltitude;
            }
            return BodyTransferPlanner.DefaultTargetAltitude(bodies[destinationIndex]);
        }

        private static List<CelestialBody> BuildChain(CelestialBody body)
        {
            List<CelestialBody> chain = new List<CelestialBody>();
            CelestialBody current = body;
            HashSet<CelestialBody> visited = new HashSet<CelestialBody>();
            int guard = 0;
            while (current != null && guard < 64)
            {
                if (!visited.Add(current))
                {
                    break;
                }
                chain.Add(current);
                if (current.referenceBody == current)
                {
                    break;
                }
                current = current.referenceBody;
                guard++;
            }
            return chain;
        }

        private static CelestialBody DirectChildUnder(CelestialBody ancestor, List<CelestialBody> chain)
        {
            for (int i = 0; i < chain.Count; i++)
            {
                if (chain[i].referenceBody == ancestor)
                {
                    return chain[i];
                }
            }
            return null;
        }

        private static int CompareBodies(CelestialBody a, CelestialBody b)
        {
            double aa = a.orbit != null ? a.orbit.semiMajorAxis : double.MaxValue;
            double ab = b.orbit != null ? b.orbit.semiMajorAxis : double.MaxValue;
            int byDistance = aa.CompareTo(ab);
            if (byDistance != 0)
            {
                return byDistance;
            }
            return string.CompareOrdinal(a.bodyName, b.bodyName);
        }
    }
}
