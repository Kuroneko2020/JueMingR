using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed class NavigationReadSet
    {
        private readonly NavigationWorld world;
        private readonly Dictionary<Point, int> chunks = new Dictionary<Point, int>();
        private readonly List<Point> order = new List<Point>();
        private readonly HashSet<Point> unknownAreas = new HashSet<Point>();
        private readonly List<Point> unknownTiles = new List<Point>();
        private int checkedRevision;
        private int probeChunk, probeCell, probeUnknown;
        private bool changed;
        internal Point? UnknownCell
        {
            get
            {
                for (int i = 0; i < unknownTiles.Count; i++)
                {
                    var cell = unknownTiles[(probeUnknown + i) % unknownTiles.Count];
                    if (!world.HasNativeCell(cell)) return cell;
                }
                return null;
            }
        }

        internal NavigationReadSet(NavigationWorld world)
        {
            this.world = world;
            checkedRevision = world.EditRevision;
        }

        internal void Record(Point cell)
        {
            if (!world.TryEditVersion(cell, out Point chunk, out int version)) return;
            if (!chunks.TryGetValue(chunk, out int previous))
            {
                chunks.Add(chunk, version);
                order.Add(chunk);
            }
            else changed |= previous != version;
        }

        internal void RecordUnknown(Point cell)
        {
            if (!NavigationWorld.InWorld(cell)) return;
            Point area = Main.netMode == 1 ?
                new Point(Netplay.GetSectionX(cell.X), Netplay.GetSectionY(cell.Y)) :
                new Point(cell.X / NavigationWorld.ChunkSize, cell.Y / NavigationWorld.ChunkSize);
            if (unknownAreas.Add(area)) unknownTiles.Add(cell);
        }

        internal bool ProbeChange(NavigationBudget budget, int maxProbes = 12)
        {
            if (!Current()) return true;
            // Synchronization belongs to the original section manager, not
            // to a resident geometry chunk. Keep checking the actual
            // outstanding frontier even when another body evicts its chunk.
            int unknownProbes = Math.Min(maxProbes / 2, unknownTiles.Count);
            for (int i = 0; i < unknownProbes && budget.TryTiles(); i++)
            {
                Point unresolved = unknownTiles[probeUnknown];
                probeUnknown = (probeUnknown + 1) % unknownTiles.Count;
                maxProbes--;
                if (world.HasNativeCell(unresolved)) return changed = true;
            }
            if (order.Count == 0) return false;
            const int size = NavigationWorld.ChunkSize;
            for (int probe = 0; probe < maxProbes; probe++)
            {
                var origin = order[probeChunk];
                var cell = new Point(origin.X + probeCell % size, origin.Y + probeCell / size);
                if (!world.TryVerify(cell, budget, out var edited)) return changed;
                changed |= edited;
                if (++probeCell != size * size) continue;
                probeCell = 0;
                probeChunk = (probeChunk + 1) % order.Count;
            }
            return changed;
        }

        internal bool Current()
        {
            if (changed) return false;
            if (checkedRevision == world.EditRevision) return true;
            checkedRevision = world.EditRevision;
            // Reloading an unchanged coarse block is a cache event. An
            // actual edit retains its dependency version across eviction.
            foreach (var pair in chunks)
            {
                if (world.EditVersion(pair.Key) != pair.Value)
                {
                    changed = true;
                    return false;
                }
            }
            return true;
        }
    }

    // Goal changes create a fresh OPEN, best labels and parent tree. The
    // shared terrain survives generation changes and never stores CLOSED.
    internal sealed class NavigationQuery
    {
        private const int NodeLimit = 1800;
        private const int LabelLimit = 4200;

        private sealed class Label
        {
            internal NavigationNode Node;
            internal Label Parent;
            internal NavigationTransition Edge;
            internal float Cost, Estimate;
            internal int Sequence;
            internal NavigationNode? FacilityExit;
            internal float ContinuationScore;
            internal bool HasFacilityContinuation;
            internal int RemainingEnergy => Node.Energy;
        }

        internal readonly struct OutletApproach
        {
            internal readonly NavigationNode Node;
            internal readonly NavigationTransition ReceivingEdge;
            internal readonly NavigationReadSet Reads;

            internal OutletApproach(NavigationNode node, NavigationTransition edge, NavigationReadSet reads)
            { Node = node; ReceivingEdge = edge; Reads = reads; }
        }

        private sealed class OpenOrder : IComparer<Label>
        {
            internal static readonly OpenOrder Instance = new OpenOrder();
            public int Compare(Label a, Label b)
            {
                int score = (a.Cost + a.Estimate).CompareTo(b.Cost + b.Estimate);
                if (score != 0) return score;
                int heuristic = a.Estimate.CompareTo(b.Estimate);
                if (heuristic != 0) return heuristic;
                return a.Sequence.CompareTo(b.Sequence);
            }
        }

        private readonly SortedSet<Label> open = new SortedSet<Label>(OpenOrder.Instance);
        private readonly SortedSet<Label> facilityFrontiers = new SortedSet<Label>(Comparer<Label>.Create((a, b) =>
        {
            int score = a.ContinuationScore.CompareTo(b.ContinuationScore);
            return score != 0 ? score : a.Sequence.CompareTo(b.Sequence);
        }));
        private readonly Dictionary<NavigationNode, List<Label>> labels = new Dictionary<NavigationNode, List<Label>>();
        private readonly NavigationFacilityIndex facilities;
        private readonly List<NavigationTransition> nearbyFacilities = new List<NavigationTransition>();
        private readonly NavigationTraversal traversal;
        private readonly NavigationWorld world;
        private readonly NavigationCapabilities capabilities;
        private readonly NavigationReadSet readSet;
        private readonly Dictionary<NavigationRegion, Label> outlets = new Dictionary<NavigationRegion, Label>();
        private readonly Predicate<NavigationNode> alreadyVisited;
        private Label current, closest, frontier, smallFrontier, result;
        private int option, branch, sequence, expanded;
        private bool unknown, capacity;
        private float closestDistance;
        internal readonly NavigationNode Start, Goal;
        private readonly NavigationNode observedGoal;
        private readonly Vector2? actualStart, actualGoal;
        internal Vector2? StartPose => actualStart;
        internal Vector2? GoalPose => Goal.EqualsRegion(observedGoal) ? actualGoal : null;
        internal bool Valid => readSet.Current();
        internal NavigationReadSet Dependencies => readSet;
        internal NavigationQueryStatus Status { get; private set; }
        internal NavigationNode? FrontierNode => Status == NavigationQueryStatus.NeedsMoreRegion ? result?.Node : null;

        internal NavigationQuery(NavigationTraversal traversal, NavigationCapabilities capabilities,
            NavigationNode start, NavigationNode goal, NavigationFacilityIndex facilities,
            NavigationWorld world, NavigationNode? observedGoal = null,
            Vector2? actualStart = null, Vector2? actualGoal = null, Predicate<NavigationNode> alreadyVisited = null)
        {
            this.traversal = traversal;
            this.world = world;
            this.alreadyVisited = alreadyVisited;
            this.capabilities = capabilities;
            this.facilities = capabilities.Has(NavigationModes.Facility) ? facilities : null;
            readSet = new NavigationReadSet(world);
            Start = start;
            Goal = goal;
            this.observedGoal = observedGoal ?? goal;
            this.actualStart = actualStart;
            this.actualGoal = actualGoal;
            readSet.Record(start.Cell);
            readSet.Record(goal.Cell);
            readSet.Record(this.observedGoal.Cell);
            closest = Add(start, null, default, 0);
            closestDistance = GoalDistance(start);
            Status = NavigationQueryStatus.PendingBudget;
        }

        internal void Advance(NavigationBudget budget, Predicate<NavigationTransition> rejected)
        {
            if (Status != NavigationQueryStatus.PendingBudget) return;
            int candidates = NavigationTraversal.CandidateCount(capabilities);
            while (budget.ExpansionsRemaining > 0)
            {
                if (current == null)
                {
                    if (open.Count == 0 || expanded >= NodeLimit || sequence >= LabelLimit)
                    {
                        capacity = open.Count != 0;
                        Finish();
                        return;
                    }
                    current = open.Min;
                    open.Remove(current);
                    if (current.HasFacilityContinuation) facilityFrontiers.Remove(current);
                    facilities?.ReadNearby(CoarseFeet(current.Node), nearbyFacilities);
                    option = -1;
                    branch = NavigationTraversal.FirstBranch;
                    expanded++;
                    budget.RecordExpansion();
                }
                int count = candidates + nearbyFacilities.Count;
                traversal.Begin(capabilities, budget, readSet);
                if (option < 0)
                {
                    budget.TryExpand();
                    bool projected = !Goal.EqualsRegion(observedGoal);
                    var goalFeet = projected ? traversal.Feet(Goal) : actualGoal ?? traversal.Feet(Goal);
                    // Only the navigator knows whether its live body is
                    // already in follow range. The root has no action to offer.
                    bool accepted = current.Parent != null && (traversal.GoalEndpoint(current.Node, Goal, goalFeet) ||
                        projected && traversal.GoalEndpoint(current.Node, observedGoal, actualGoal ?? traversal.Feet(observedGoal)));
                    if (traversal.Pending) return;
                    unknown |= traversal.Unknown;
                    if (accepted)
                    {
                        result = current;
                        Status = NavigationQueryStatus.ReadyPrefix;
                        return;
                    }
                    // The connected part of the destination support band is
                    // an ordinary graph edge. Publishing its label avoids
                    // expanding every interior point on a traversable run.
                    bool linked = traversal.GroundGoalLink(current.Node, Goal, out var goalNode,
                        out var groundEdge, out float groundCost, current.Parent == null ? actualStart : null, goalFeet);
                    if (traversal.Pending) return;
                    bool direct = linked && !rejected(groundEdge);
                    if (current.Parent == null && TryLocalFacility(current, budget, rejected, goalFeet,
                        direct ? groundCost : float.PositiveInfinity))
                    {
                        Status = NavigationQueryStatus.ReadyPrefix;
                        return;
                    }
                    if (traversal.Pending) return;
                    unknown |= traversal.Unknown;
                    if (direct)
                    {
                        // The precise last step can share a coarse label
                        // with its parent. Do not let label dominance erase it.
                        result = new Label { Node = goalNode, Parent = current, Edge = groundEdge,
                            Cost = current.Cost + TravelCost(groundEdge, groundCost) };
                        Status = NavigationQueryStatus.ReadyPrefix;
                        return;
                    }
                    option = 0;
                    continue;
                }
                if (option < candidates && !traversal.IsApplicable(current.Node, option))
                {
                    if (++option == count) current = null;
                    continue;
                }
                budget.TryExpand();
                budget.RecordCandidate();
                bool offered = option < candidates
                    ? traversal.OfferNext(current.Node, option, ref branch, out var destination, out var edge, out var cost)
                    : TryFacility(current.Node, option - candidates, out destination, out edge, out cost);
                if (traversal.Pending) return;
                unknown |= traversal.Unknown;
                if (offered && !rejected(edge)) Add(destination, current, edge, current.Cost + TravelCost(edge, cost));
                if (branch != NavigationTraversal.FirstBranch) continue;
                if (++option == count) current = null;
            }
        }

        private bool TryLocalFacility(Label source, NavigationBudget budget, Predicate<NavigationTransition> rejected,
            Vector2 goalFeet, float directCost)
        {
            if (nearbyFacilities.Count == 0 || !source.Node.Grounded) return false;
            Label best = null;
            // This local shortcut need not see every inlet. The normal
            // candidate loop continues through the rest with its own cursor.
            int quickChecks = Math.Min(8, nearbyFacilities.Count);
            for (int i = 0; i < quickChecks && budget.TryExpand(); i++)
            {
                budget.RecordCandidate();
                if (!TryFacility(source.Node, i, out var destination, out var edge, out float cost) || rejected(edge))
                    continue;
                var approach = edge;
                var inlet = destination;
                float approachCost = cost;
                bool walksToInlet = edge.Kind == NavigationAction.Walk;
                if (walksToInlet &&
                    (!TryFacility(inlet, i, out destination, out edge, out cost) || edge.Kind != NavigationAction.Facility ||
                        rejected(edge))) continue;
                float prefix = (walksToInlet ? approachCost : 0f) + cost;
                bool atGoal = traversal.GoalEndpoint(destination, Goal, goalFeet);
                NavigationNode last = default;
                NavigationTransition terminal = default;
                float suffixCost = 0f;
                if (!atGoal && (!traversal.GroundGoalLink(destination, Goal, out last, out terminal,
                    out suffixCost, actualGoal: goalFeet) || rejected(terminal))) continue;
                float total = atGoal ? prefix : prefix + suffixCost;
                if (total >= directCost || best != null && total >= best.Cost) continue;
                var head = walksToInlet ? new Label { Node = inlet, Parent = source, Edge = approach } : source;
                var receipt = new Label { Node = destination, Parent = head, Edge = edge, Cost = prefix };
                best = atGoal ? receipt : new Label { Node = last, Parent = receipt, Edge = terminal, Cost = total };
            }
            result = best;
            return best != null;
        }

        internal void CopyCorridor(List<NavigationTransition> corridor)
        {
            corridor.Clear();
            for (var label = result; label?.Parent != null; label = label.Parent)
                corridor.Add(label.Edge);
            corridor.Reverse();
        }

        internal void CopyFrontierAlternatives(List<OutletApproach> alternatives)
        {
            alternatives.Clear();
            if (Status != NavigationQueryStatus.NeedsMoreRegion || result == null) return;
            foreach (var entry in outlets)
            {
                var label = entry.Value;
                if (!label.Node.EqualsRegion(result.Node) && label.Node.Grounded && alternatives.Count < 16)
                    alternatives.Add(new OutletApproach(label.Node, label.Edge, readSet));
            }
        }

        private Label Add(NavigationNode node, Label parent, NavigationTransition edge, float cost)
        {
            // Only equal portal/body-mode envelopes are comparable. A lower
            // cost with less flight time cannot dominate an otherwise legal label.
            var portal = new NavigationNode(node.Cell, node.Medium, node.Gravity, node.Mounted, 0,
                node.MountMode, node.RailFrame, node.OffsetX, node.MountChoice);
            if (!labels.TryGetValue(portal, out var peers))
            {
                peers = new List<Label>(1);
                labels.Add(portal, peers);
            }
            NavigationNode? facilityExit = edge.Kind == NavigationAction.Facility ? node : parent?.FacilityExit;
            bool crossedFacility = facilityExit.HasValue;
            for (int i = peers.Count - 1; i >= 0; i--)
            {
                var peer = peers[i];
                if (peer.Cost <= cost && peer.RemainingEnergy >= node.Energy && (!peer.FacilityExit.HasValue || crossedFacility)) return peer;
                if (cost <= peer.Cost && node.Energy >= peer.RemainingEnergy && (!crossedFacility || peer.FacilityExit.HasValue))
                {
                    open.Remove(peer);
                    if (peer.HasFacilityContinuation) facilityFrontiers.Remove(peer);
                    peers.RemoveAt(i);
                }
            }
            float distance = GoalDistance(node);
            var label = new Label
            {
                Node = node, Parent = parent, Edge = edge, Cost = cost,
                Estimate = Estimate(node, distance),
                FacilityExit = facilityExit,
                Sequence = sequence++
            };
            peers.Add(label);
            open.Add(label);
            // A grounded exit is independently useful when this body can
            // survive reaching it. Native refinement owns that life proof.
            bool decisionBoundary = !edge.Irreversible || node.Grounded;
            bool unvisitedBoundary = parent != null && decisionBoundary && alreadyVisited?.Invoke(node) != true;
            if (unvisitedBoundary && facilityExit is NavigationNode landing && Distance(node, landing) >= 5f)
            {
                // The original exit plus a distinct connected boundary is
                // needed for a capacity checkpoint. A bare transfer never
                // qualifies, nor does a suffix the local search has exhausted.
                label.HasFacilityContinuation = true;
                label.ContinuationScore = FrontierScore(label);
                facilityFrontiers.Add(label);
            }
            bool newRegion = unvisitedBoundary && !crossedFacility;
            if (newRegion && distance < closestDistance)
            {
                closest = label;
                closestDistance = distance;
            }
            if (newRegion && node.Grounded && Distance(node, Start) >= 2f &&
                (smallFrontier == null || FrontierScore(label) < FrontierScore(smallFrontier))) smallFrontier = label;
            if (newRegion && Distance(node, Start) >= 5f)
            {
                // Prefer distinct exits over multiple labels for the same
                // floor/air strip. Keep a fallback even when a necessary
                // detour starts by moving away from the final goal.
                var region = new NavigationRegion(world, node);
                if (!outlets.TryGetValue(region, out var previous) || FrontierScore(label) < FrontierScore(previous))
                    outlets[region] = label;
                if (frontier == null || FrontierScore(label) < FrontierScore(frontier)) frontier = label;
            }
            return label;
        }

        private float FrontierScore(Label label) => GoalDistance(label.Node) + label.Cost * .25f;

        private bool TryFacility(NavigationNode from, int index, out NavigationNode to, out NavigationTransition edge, out float cost)
        {
            edge = nearbyFacilities[index];
            to = default;
            cost = 0;
            var feet = traversal.Feet(from);
            float distance = Vector2.DistanceSquared(feet, edge.From);
            if (distance > 30f * 30f)
            {
                // Link the ordinary supported approach to an already
                // qualified entrance. Its independent facility edge stays
                // in the graph and must still get its own native receipt.
                if (!from.Grounded || distance > 128f * 128f || !KnowsFacilityTile(edge, edge.EntryTile)) return false;
                var entry = traversal.Anchor(edge.From, true);
                return traversal.GroundGoalLink(from, entry, out to, out edge, out cost);
            }
            if (!KnowsFacilityTile(edge, edge.EntryTile) || !KnowsFacilityTile(edge, edge.ExitTile)) return false;
            if (!traversal.KnownClear(feet, edge.From, from.Gravity, from.MountMode, 3, from.MountChoice)) return false;
            to = traversal.FacilityExit(edge.To, from);
            cost = 12;
            return true;
        }

        private bool KnowsFacilityTile(NavigationTransition edge, Point cell)
        {
            if (edge.Detail == NavigationTraversalDetail.Rod || world.HasNativeCell(cell)) return true;
            unknown = true;
            readSet.RecordUnknown(cell);
            return false;
        }

        private float TravelCost(NavigationTransition edge, float cost) =>
            Start.Medium == NavigationMedium.Track && edge.Detail != NavigationTraversalDetail.TrackRide
                ? cost / NavigationRail.RelativeTravelCost : cost;

        private float Estimate(NavigationNode node, float distance)
        {
            if (facilities == null) return Math.Max(0f, distance - 3f);
            // Allow a relaxed suffix of further facilities. Charging only
            // the approach to the first inlet keeps the estimate admissible.
            float first = facilities.DistanceToAnyInletBand(CoarseFeet(node)) / 16f;
            return Math.Max(0f, Math.Min(distance, first + 12f) - 3f);
        }

        private static Vector2 CoarseFeet(NavigationNode node) =>
            new Vector2(node.Cell.X * 16f + 8f, node.Cell.Y * 16f + 8f);

        private void Finish()
        {
            // A discoverable frontier is a checkpoint, never a claim that
            // the target is reached or that the omitted area cannot connect.
            // Even a thoroughly searched local graph can have a usable
            // decision boundary short of the requested pose (for example a
            // native hook can reach its anchor but not the owner's ledge).
            // Continue from that actual contact before declaring exhaustion.
            Label ordinary = closest?.Parent != null ? closest : capacity ? frontier ?? smallFrontier : null;
            Label transfer = capacity && facilityFrontiers.Count != 0 ? facilityFrontiers.Min : null;
            if (transfer != null && (ordinary == null || !open.Contains(ordinary) ||
                transfer.ContinuationScore < FrontierScore(ordinary)))
            {
                result = transfer;
                Status = NavigationQueryStatus.NeedsMoreRegion;
                return;
            }
            if (ordinary != null)
            {
                result = ordinary;
                Status = NavigationQueryStatus.NeedsMoreRegion;
                return;
            }
            Status = capacity ? NavigationQueryStatus.NeedsMoreRegion : unknown
                ? NavigationQueryStatus.AwaitingWorldData : NavigationQueryStatus.NoRouteInKnownGraph;
        }

        private static float Distance(NavigationNode a, NavigationNode b)
        {
            float dx = a.Cell.X - b.Cell.X, dy = a.Cell.Y - b.Cell.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        private float GoalDistance(NavigationNode node) =>
            Math.Min(Distance(node, Goal), Distance(node, observedGoal));
    }
}
