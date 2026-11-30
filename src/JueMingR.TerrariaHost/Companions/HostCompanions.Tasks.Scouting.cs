using System;
using System.Collections.Generic;
using System.Linq;
using JueMingR.Platform.Companions;
using JueMingR.TerrariaHost.World;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private sealed class SiteWork
        {
            internal readonly SiteSpec Spec;
            internal readonly Queue<SiteCandidate> Choices = new Queue<SiteCandidate>();
            internal readonly SortedSet<SiteCandidate> Observed;
            internal int CandidateCount => Choices.Count + Observed.Count;
            internal readonly HashSet<Point> Tried = new HashSet<Point>();
            internal readonly Dictionary<(Point, bool), long> CandidateVersions = new Dictionary<(Point, bool), long>();
            internal readonly WorldMemory.SiteSearchCursor Index = new WorldMemory.SiteSearchCursor();
            internal readonly List<(SiteCandidate Candidate, Point Missing)> Deferred = new List<(SiteCandidate, Point)>();
            internal SiteCandidate Chosen;
            internal SiteCandidate Suggested;
            internal Queue<SiteCandidate> LocalFishingCandidates;
            internal SiteCandidate Scout;
            internal ArrivalSearch Arrival;
            internal TaskFish Fish;
            internal CompanionFishingWater.Pond Pond;
            internal Point? ProbeWater;
            internal Point? Awaiting;
            internal int ProbeOffset;
            internal int ScoutOffset;
            internal readonly List<(Rectangle Surface, int TerrainRevision)> RejectedPonds = new List<(Rectangle, int)>();
            internal string LastFailure, Finish;
            internal long MemoryEpoch;
            internal bool SurveyDeparted, PondMeasured, BiomeRejected;
            internal bool FixedOption;
            internal bool CandidatesSeeded, LocalWaterTried;
            internal CompanionFishingWater LocalWater;
            internal TaskJob SurveyJob;
            internal HashSet<string> SurveyChanges;
            internal uint? SurveySaveStarted;
            internal uint NextSurveySave;

            internal SiteWork(SiteSpec spec)
            {
                Spec = spec;
                Observed = new SortedSet<SiteCandidate>(Comparer<SiteCandidate>.Create((left, right) =>
                {
                    int distance = SiteDistance(spec.Center, left.Point).CompareTo(SiteDistance(spec.Center, right.Point));
                    if (distance != 0) return distance;
                    int biome = right.BiomeClue.CompareTo(left.BiomeClue);
                    if (biome != 0) return biome;
                    int row = left.Point.Y.CompareTo(right.Point.Y);
                    if (row != 0) return row;
                    int column = left.Point.X.CompareTo(right.Point.X);
                    return column != 0 ? column : right.ObservedAt.CompareTo(left.ObservedAt);
                }));
            }

            internal void Add(SiteCandidate site)
            {
                if (site.Clue) Choices.Enqueue(site); else Observed.Add(site);
            }

            internal SiteCandidate Peek() => Observed.Count == 0 ? Choices.Peek() : Observed.Min;

            internal void Take(SiteCandidate site)
            {
                if (Observed.Count == 0) Choices.Dequeue(); else Observed.Remove(site);
            }
        }

        private CompanionTaskOutcome TaskInvestigateSite(TaskExecution execution)
        {
            string finish = execution.Operation == "investigate_site" ? execution.Text("finish") :
                execution.Operation == "fish_at" ? "fish" : "arrive";
            var actor = execution.Actor;
            if (!(execution.State is SiteWork work))
            {
                string reference = execution.Text(execution.Operation == "investigate_site" ? "site" : "reference");
                SiteWitness witness = null;
                if (reference != null && !TryResolveSite(reference, actor, out witness))
                    return TaskOutcome("failed", "这条现场地点引用已过期或不属于该队友。");
                SiteSpec spec;
                if (witness != null)
                {
                    // A replaceable shoreline hint cannot replace the native
                    // task's selectors, even when both use the same actor.
                    if (execution.Operation == "investigate_site" && !TryChatSite(reference, actor, execution.Anchor,
                        execution.Text("biome"), execution.Text("liquid"), execution.Text("purpose", finish == "fish" ? "fish" : "observe"),
                        execution.Text("relative_to"), execution.Text("reference"), execution.Number("radius"), execution.Number("ore_type", -1)))
                        return TaskOutcome("failed", "地点凭据与所需群系、水域、范围或用途不符。", reason: "evidence_changed");
                    spec = witness.Spec;
                }
                else if (!TrySiteSpec(actor, execution.Anchor, execution.Text("biome"), execution.Text("liquid"),
                    execution.Text("purpose", finish == "fish" ? "fish" : "observe"), execution.Text("relative_to"),
                    execution.Text("reference"), execution.Number("radius"), out spec, execution.Number("ore_type", -1)))
                    return TaskOutcome("failed", "地点条件或参照点当前不可核实。");
                if (finish == "observe") return QuerySiteEvidence(actor, spec, 4);
                if (finish == "fish" && (spec.Purpose != "fish" || spec.Liquid < 0 || spec.Liquid == 3))
                    return TaskOutcome("failed", "此地点未以实际钓鱼用途查询。");
                if (finish == "fish" && !SiteFishingReady(actor, spec.Liquid, out string equipment, out bool noBait))
                    return SiteFishingBlocked(execution, equipment, noBait, 0);
                work = new SiteWork(spec) { Finish = finish, MemoryEpoch = SharedWorldMemory?.Epoch ?? 0,
                    SurveyJob = finish == "survey" ? execution.Job : null,
                    FixedOption = witness?.FixedOption == true || witness != null && execution.Operation != "investigate_site",
                    Suggested = witness?.Candidate, LocalWaterTried = !execution.Job.PreferObservedShore };
                if (work.FixedOption) work.Add(witness.Candidate);
                else if (finish != "fish")
                    SeedSiteSearch(actor, work, witness?.Candidate);
                if (actor.Fishing != null) EndFishingActivity(actor);
                SetTaskTravel(actor, null);
                actor.TaskControlId = execution.Job.Id;
                execution.State = work;
            }
            if (work.MemoryEpoch != (SharedWorldMemory?.Epoch ?? 0))
                return TaskOutcome("failed", "世界地形来源已变化，已停止原地点调查。", reason: "evidence_changed");
            if (work.Fish != null) return ReadSiteFishing(execution, work);
            if (finish == "fish" && !work.FixedOption && !work.LocalWaterTried)
            {
                var local = ProbeLocalFishingCandidate(actor, work);
                if (local != null) return local;
            }
            if (work.Chosen == null)
            {
                while (work.LocalFishingCandidates?.Count > 0 && work.Chosen == null)
                {
                    var candidate = work.LocalFishingCandidates.Dequeue();
                    if (SitePoolRejected(work, candidate.Point) || !work.Tried.Add(candidate.Point)) continue;
                    work.Chosen = candidate;
                    work.CandidateVersions[(candidate.Point, false)] = candidate.ObservedAt;
                }
            }
            if (work.Chosen == null)
            {
                if (!work.FixedOption && !work.CandidatesSeeded) SeedSiteSearch(actor, work, work.Suggested);
                if (!work.FixedOption && SharedWorldMemory?.HasSiteSearchWork(work.Index) == true &&
                    (work.Observed.Count < 4 || NeedsCloserSitePages(work, work.Observed.Min)))
                {
                    foreach (var candidate in ReadSiteCandidates(actor, work.Spec, work.Index, local: false))
                        work.Add(candidate);
                }
                for (int i = work.Deferred.Count - 1; i >= 0; i--)
                {
                    var deferred = work.Deferred[i];
                    if (!WorldTileKnowledge.CellKnown(deferred.Missing.X, deferred.Missing.Y)) continue;
                    work.Deferred.RemoveAt(i);
                    work.CandidateVersions.Remove((deferred.Candidate.Point, deferred.Candidate.Clue));
                    work.Add(deferred.Candidate);
                }
                for (int budget = 24; budget > 0 && work.CandidateCount != 0 && work.Chosen == null; budget--)
                {
                    var next = work.Peek();
                    var key = (next.Point, next.Clue);
                    if (work.CandidateVersions.TryGetValue(key, out long tried) && tried >= next.ObservedAt ||
                        SitePoolRejected(work, next.Point))
                    {
                        work.Take(next);
                        continue;
                    }
                    if (NeedsCloserSitePages(work, next))
                        return TaskOutcome("running", "正在分批比较更近的已知地点。", reason: "search_budget");
                    work.Take(next);
                    work.CandidateVersions[key] = next.ObservedAt;
                    work.Tried.Add(next.Point);
                    work.Chosen = next;
                }
                if (work.Chosen == null)
                {
                    work.Awaiting = work.Deferred.Count == 0 ? (Point?)null : work.Deferred[0].Missing;
                    if (work.Index.Scanning || work.Index.Catalog != null || work.CandidateCount != 0)
                        return TaskOutcome("running", "继续分批核查其他区域。", reason: "search_budget");
                    if (work.Awaiting.HasValue || SharedWorldMemory != null && work.Index.WaitingForIndex)
                        return TaskOutcome("waiting", "当前已查范围没有合适地点，正在等待相关地形或索引。",
                            reason: work.Awaiting.HasValue ? "waiting_for_world" : "waiting_for_index");
                    return TaskOutcome("failed", (work.LastFailure ?? "当前已查范围没有核实到合适地点。") + " " +
                        (SharedWorldMemory?.SiteCoverage ?? "只查了当前已知范围。"), reason: "site_candidates_exhausted");
                }
                work.Awaiting = null;
            }

            var chosen = work.Chosen;
            bool fishing = finish == "fish";
            bool needsResource = work.Spec.NeedsResource;
            if (needsResource && !chosen.Clue && !ActualSiteResource(chosen.Point, work.Spec, fishing))
            {
                // A confirmed choice is a particular observed resource, not
                // a search hint that can be replaced as conditions change.
                if (work.FixedOption) return TaskOutcome("failed", "选定地点的资源已变化或无法核实，队友已停止。");
                if (WorldTileKnowledge.CellKnown(chosen.Point.X, chosen.Point.Y))
                    return RejectSiteCandidate(actor, work, work.Spec.Ore >= 0 ? "先前看到的矿物已变化，正在核对其他候选。" :
                        "先前看到的液体已变化，正在核对其他候选。");
                return DeferSiteCandidate(actor, work, chosen.Point);
            }
            if (chosen.Clue && needsResource && SiteDistance(chosen.Point, CompanionNativeContact.Feet(actor.Body).ToTileCoordinates()) <= 18 * 18)
                return ReconnoiterSite(actor, work, fishing);

            Rectangle? pondSurface = null;
            if (work.Spec.Liquid >= 0 && !chosen.Clue)
            {
                work.Pond = work.Pond ?? new CompanionFishingWater.Pond(chosen.Point);
                if (!work.PondMeasured)
                {
                    int budget = CompanionFishingWater.ScanBudget;
                    Tile Read(int x, int y)
                    {
                        var tile = ReadFishingTile(x, y);
                        if (tile == null) work.Awaiting = new Point(x, y);
                        return tile;
                    }
                    var scan = fishing ? work.Pond.ValidateMinimum(ref budget, Read) : work.Pond.ReadSurface(ref budget, Read);
                    if (scan == CompanionFishingWater.Result.Unknown && work.Awaiting is Point waiting)
                        return DeferSiteCandidate(actor, work, waiting);
                    if (scan == CompanionFishingWater.Result.Pending)
                        return TaskOutcome("running", "正在分批核对池界与原版水量。", reason: "search_budget");
                    if (fishing && (!work.Pond.Eligible || work.Pond.Liquid != work.Spec.Liquid))
                    {
                        RejectPool(work);
                        return RejectSiteCandidate(actor, work, "这一处水量或液体种类不符合原版钓鱼条件。");
                    }
                    work.PondMeasured = true;
                }
                pondSurface = work.Pond.SurfaceBounds;
            }
            if (work.Arrival == null)
            {
                Point bodyFeet = CompanionNativeContact.Feet(actor.Body).ToTileCoordinates();
                int x = pondSurface is Rectangle span ? Math.Max(span.Left, Math.Min(span.Right - 1, bodyFeet.X)) : chosen.Point.X;
                work.Arrival = new ArrivalSearch { X = x, Y = chosen.Point.Y, HorizontalRadius = fishing ? 20 : 8,
                    VerticalRadius = 12, Name = chosen.Name, ResourceBounds = pondSurface, CastWater = fishing,
                    PreferredFooting = chosen.Footing, SiteWater = work.Spec.Liquid >= 0 && !chosen.Clue ? (Point?)chosen.Point : null };
            }
            RotateTaskFooting(actor, work.Arrival);
            // The actual current stand is eligible even before a route has
            // been assigned. The same pond, biome, support and cast geometry
            // gates apply here and after a navigation arrival.
            if (fishing && !chosen.Clue && actor.TaskTravel == null && TryObservedSiteFeet(actor, work, out var localFeet))
                SetTaskTravel(actor, new TaskTravel { Feet = localFeet, Arrived = true, Name = chosen.Name });
            if (actor.TaskTravel == null)
            {
                if (!FindTaskFooting(actor, work.Arrival, out var feet, out bool exhausted))
                {
                    if (exhausted)
                    {
                        if (work.Pond != null) RejectPool(work);
                        return RejectSiteCandidate(actor, work, work.BiomeRejected ? "已核的站位原版没有判定为" + SiteBiomeName(work.Spec.Biome) +
                            "，正在核对其他候选。" :
                            work.Arrival.RejectedRoute ? "已知通路未能抵达这一处可站立的位置，正在核对其他候选。" :
                            "这一处没有找到可确认的安全落脚点。");
                    }
                    if (work.Arrival.Awaiting is Point missing && work.CandidateCount != 0)
                        return DeferSiteCandidate(actor, work, missing);
                    return TaskFootingWait(work.Arrival);
                }
                SetTaskTravel(actor, new TaskTravel { Feet = feet, Name = chosen.Name });
                if (finish == "survey" && !work.SurveyDeparted)
                {
                    work.SurveyDeparted = true;
                    PublishTaskChatProgress(execution.Job, "正在前往" + chosen.Name + "核查。");
                }
            }
            if (actor.TaskTravel.Temporary || !actor.TaskTravel.Arrived && !AcceptObservedSiteStand(actor, work))
                return TaskTravelProgress(actor, "正在前往" + chosen.Name + "核实。");
            if (chosen.Clue && needsResource) return ReconnoiterSite(actor, work, fishing);
            if (work.Spec.Biome != null && !ReadActorEnvironment(actor, exactOrigin: true))
                return TaskOutcome("waiting", "正在等实际落脚点附近的原版群系资料。", reason: "waiting_for_world");
            if (!OriginalSiteBiome(actor.Body, work.Spec.Biome))
            {
                work.BiomeRejected = true;
                if (work.Spec.Biome == "desert" && SharedWorldMemory?.SiteSceneCannotBeDesert(SiteSceneSearchBounds(actor.Body, work.Arrival)) == true)
                {
                    if (work.Pond != null) RejectPool(work);
                    return RejectSiteCandidate(actor, work, "已核的站位原版没有判定为沙漠，附近已知地形也不足以形成沙漠。");
                }
                // A native rejection is valid only for the same sample
                // origin. Interior stands at the same height can differ.
                work.Arrival.RejectedBiomeOrigins = work.Arrival.RejectedBiomeOrigins ?? new HashSet<Point>();
                work.Arrival.RejectedBiomeOrigins.Add(actor.Environment.Center);
                RotateTaskFooting(actor, work.Arrival, arrivedOutsideReach: true);
                return TaskOutcome("running", "到场后原版没有判定为" + SiteBiomeName(work.Spec.Biome) + "，正在核对同一处其他站位。");
            }
            if (!fishing)
            {
                Vector2 actual = CompanionNativeContact.Feet(actor.Body);
                actor.TaskLastFeet = actual;
                if (finish == "survey") return SettleSiteSurvey(execution, work, actual.ToTileCoordinates());
                if (finish == "stay")
                {
                    SetTaskTravel(actor, new TaskTravel { Feet = actual, Arrived = true, Name = chosen.Name });
                    execution.Job.KeepControl = true;
                }
                return TaskOutcome("succeeded", "已到场并确认" + chosen.Name + "的实际落脚点。" +
                    (finish == "stay" ? "队友留在这里等候。" : ""), 1);
            }

            if (!SiteFishingReady(actor, work.Spec.Liquid, out string reason, out bool noBaitAtBank))
                return SiteFishingBlocked(execution, reason, noBaitAtBank, 0);
            var fishingSite = new FishingAnchor(actor.TaskTravel.Feet, actor.Body.gravDir);
            work.Fish = new TaskFish
            {
                Site = work.Arrival, Quantity = execution.Number("quantity"), Type = execution.Number("item_type"),
                FinishOnBait = FinishFishingOn(execution, "bait"), FinishOnOverflow = FinishFishingOn(execution, "inventory"),
                Activity = BeginFishingActivity(actor, fishingSite)
            };
            work.Fish.Activity.OwnerTaskId = execution.Job.Id;
            work.Fish.Activity.RequiredSiteLiquid = work.Spec.Liquid;
            work.Fish.Activity.RequiredSiteBiome = work.Spec.Biome;
            work.Fish.Activity.RequiredSiteWater = chosen.Point;
            SetTaskTravel(actor, null);
            return TaskOutcome("running", "已核实池边，正在使用队友自己的钓具。");
        }

        private bool NeedsCloserSitePages(SiteWork work, SiteCandidate candidate) => !work.FixedOption && work.Spec.NeedsResource &&
            SharedWorldMemory?.UnreadSitePagesMayBeCloser(work.Index, work.Spec.Center, work.Spec.Radius,
                candidate == null || candidate.Clue ? Int64.MaxValue : SiteDistance(work.Spec.Center, candidate.Point)) == true;

        private void SeedSiteSearch(Actor actor, SiteWork work, SiteCandidate suggestion)
        {
            work.CandidatesSeeded = true;
            var spec = work.Spec;
            var candidates = ReadSiteCandidates(actor, spec, work.Index);
            if (suggestion != null) candidates = new[] { suggestion }.Concat(candidates).ToArray();
            foreach (var candidate in RankSiteCandidates(candidates, spec)) work.Add(candidate);
            work.Choices.Enqueue(new SiteCandidate { Point = spec.Center, Clue = spec.NeedsResource,
                Name = "参照点附近", Evidence = "请求的调查中心" });
            int reach = spec.Radius == 0 ? 32 : Math.Min(32, spec.Radius);
            if (reach < 12) return;
            foreach (var offset in new[] { new Point(reach, 0), new Point(-reach, 0), new Point(0, reach), new Point(0, -reach) })
            {
                var point = new Point(spec.Center.X + offset.X, spec.Center.Y + offset.Y);
                if (WorldGen.InWorld(point.X, point.Y, 12))
                    work.Choices.Enqueue(new SiteCandidate { Point = point, Clue = spec.NeedsResource, Name = "参照点周边" });
            }
        }

        private CompanionTaskOutcome ProbeLocalFishingCandidate(Actor actor, SiteWork work)
        {
            var feet = CompanionNativeContact.Feet(actor.Body);
            var spec = work.Spec;
            if (work.LocalWater == null)
            {
                if (SiteDistance(feet.ToTileCoordinates(), spec.Center) > 20 * 20 ||
                    !CompanionNativeContact.ObservedSupport(actor.Body) ||
                    spec.Biome != null && (!ReadActorEnvironment(actor, exactOrigin: true) || !OriginalSiteBiome(actor.Body, spec.Biome)))
                {
                    work.LocalWaterTried = true;
                    return null;
                }
                work.LocalWater = new CompanionFishingWater(feet);
            }
            // Use the same bounded surface search as the original fishing
            // activity. Do not start distant index work until this opportunity is checked.
            int budget = CompanionFishingWater.ScanBudget;
            var scan = work.LocalWater.Advance(ref budget, ReadFishingTile);
            if (scan == CompanionFishingWater.Result.Pending)
                return TaskOutcome("running", "正在核对当前岸边的可抛竿水面。");
            work.LocalWaterTried = true;
            if (scan == CompanionFishingWater.Result.Ready)
                foreach (var entry in work.LocalWater.Entries)
                {
                    var point = entry.Cell;
                    if (!ActualSiteResource(point, spec, true) || !SiteFootingNearWater(actor.Body, feet, point, null, true)) continue;
                    if (work.LocalFishingCandidates == null) work.LocalFishingCandidates = new Queue<SiteCandidate>();
                    work.LocalFishingCandidates.Enqueue(new SiteCandidate { Point = point, Surface = true, Name = "当前岸边" });
                }
            work.LocalWater = null;
            return null;
        }

        private static Rectangle SiteSceneSearchBounds(Player body, ArrivalSearch arrival)
        {
            var stands = arrival.ResourceBounds ?? new Rectangle(arrival.X, arrival.Y, 1, 1);
            stands.Inflate(arrival.HorizontalRadius + 2, arrival.VerticalRadius + (body.height + 31) / 32 + 2);
            return Rectangle.Union(Utils.CenteredRectangle(new Point(stands.Left, stands.Top), SceneMetrics.ZoneScanSize),
                Utils.CenteredRectangle(new Point(stands.Right - 1, stands.Bottom - 1), SceneMetrics.ZoneScanSize));
        }

        private bool AcceptObservedSiteStand(Actor actor, SiteWork work)
        {
            var target = actor.TaskTravel;
            if (actor.Behavior.Navigator.ReadTaskProgress(target.Feet).Waiting == CompanionNavigationWait.NativeAction ||
                !TryObservedSiteFeet(actor, work, out var feet)) return false;
            if (work.Finish != "fish" && Vector2.DistanceSquared(target.Departure, feet) < 32f * 32f) return false;
            SetTaskTravel(actor, new TaskTravel { Feet = feet, Arrived = true, Name = target.Name });
            return true;
        }

        private static bool TryObservedSiteFeet(Actor actor, SiteWork work, out Vector2 feet)
        {
            feet = CompanionNativeContact.Feet(actor.Body);
            if (work.Chosen.Clue || !work.Spec.NeedsResource || Math.Abs(actor.Body.velocity.X) > 1.25f ||
                Math.Abs(actor.Body.velocity.Y) > 0.25f) return false;
            var area = work.Arrival;
            var site = area.ResourceBounds ?? new Rectangle(area.X, area.Y, 1, 1);
            site.Inflate(area.HorizontalRadius, area.VerticalRadius);
            if (!site.Contains(feet.ToTileCoordinates()) || !OriginalSiteBiome(actor.Body, work.Spec.Biome) ||
                !CompanionNativeContact.ObservedSupport(actor.Body) ||
                area.SiteWater is Point water && !SiteFootingNearWater(actor.Body, feet, water, area.ResourceBounds, area.CastWater))
                return false;
            return true;
        }

        private CompanionTaskOutcome ReconnoiterSite(Actor actor, SiteWork work, bool surface)
        {
            const int radius = 24, step = 112;
            var target = work.Chosen.ProbeBounds;
            var center = target?.Center ?? work.Chosen.Point;
            // The original 74eaf7ef index can carry a full count but no
            // sample for water. Visit its entire known page, including edges.
            int spanX = target?.Width ?? 2 * radius + 1;
            int spanY = target?.Height ?? 2 * radius + 1;
            int count = spanX * spanY;
            if (!work.ProbeWater.HasValue)
            {
                int end = Math.Min(count, work.ProbeOffset + step);
                for (; work.ProbeOffset < end; work.ProbeOffset++)
                {
                    var point = target.HasValue ? new Point(target.Value.Left + work.ProbeOffset % spanX,
                        target.Value.Top + work.ProbeOffset / spanX) :
                        new Point(center.X + AlternatingOffset(work.ProbeOffset % spanX), center.Y + AlternatingOffset(work.ProbeOffset / spanX));
                    if (!WorldGen.InWorld(point.X, point.Y, 4)) continue;
                    if (work.Spec.Radius > 0 && SiteDistance(work.Spec.Center, point) > (long)work.Spec.Radius * work.Spec.Radius) continue;
                    if (!WorldTileKnowledge.CellKnown(point.X, point.Y))
                    { if (!work.Awaiting.HasValue) work.Awaiting = point; continue; }
                    if (!ActualSiteResource(point, work.Spec, surface) || work.Tried.Contains(point) ||
                        SitePoolRejected(work, point)) continue;
                    work.ProbeWater = point;
                    break;
                }
            }
            if (!work.ProbeWater.HasValue && work.ProbeOffset == count && work.Awaiting.HasValue)
            {
                var pending = work.Awaiting.Value;
                if (!WorldTileKnowledge.CellKnown(pending.X, pending.Y)) return DeferSiteCandidate(actor, work, pending);
                work.Awaiting = null;
                work.ProbeOffset = 0;
                return TaskOutcome("running", "收到新的地形，继续调查。");
            }
            if (!work.ProbeWater.HasValue)
                return work.ProbeOffset < count ? TaskOutcome("running", "正在这片区域分批核查实际资源。") :
                    RejectSiteCandidate(actor, work, "已调查这处附近的已知地形，未找到符合条件的资源。");

            var wet = work.ProbeWater.Value;
            work.Tried.Add(wet);
            work.Scout = work.Chosen;
            work.ScoutOffset = work.ProbeOffset + 1;
            work.Chosen = new SiteCandidate { Point = wet, Surface = true,
                Name = SiteBiomeName(work.Spec.Biome) + (work.Spec.Ore >= 0 ? "矿点" : SiteLiquidName(work.Spec.Liquid)),
                Memory = work.Scout.Memory, Footing = work.Scout.Footing };
            work.Arrival = null;
            work.ProbeOffset = 0;
            work.ProbeWater = null;
            work.Awaiting = null;
            SetTaskTravel(actor, null);
            return TaskOutcome("running", "已核实资源，正在寻找实际可站立的位置。");
        }

        private CompanionTaskOutcome SettleSiteSurvey(TaskExecution execution, SiteWork work, Point footing)
        {
            Point source = work.Chosen.Point;
            if (work.Spec.NeedsResource && !ActualSiteResource(source, work.Spec, false))
                return RejectSiteCandidate(execution.Actor, work, "到场时资源已变化，正在核对其他候选。");
            uint now = Main.GameUpdateCount;
            const string saving = "已到场核实，正在等世界文档接收地点。";
            if (work.SurveySaveStarted.HasValue && now < work.NextSurveySave)
                return TaskOutcome("waiting", saving);
            int ore = work.Spec.Ore >= 0 ? SiteOreAt(source) : -1;
            var record = SharedWorldMemory?.SaveSurveyPlace(ore >= 0 ? "ore" : work.Spec.Liquid == 3 ? "shimmer" : "place", source, footing);
            if (record?.State == "waiting" && record.Value == null)
            {
                // No write has been admitted. Keep this on-site witness in
                // the active native task for a short, cancellable retry.
                work.SurveySaveStarted = work.SurveySaveStarted ?? now;
                if (now - work.SurveySaveStarted.Value < 180)
                {
                    work.NextSurveySave = now + 15;
                    return TaskOutcome("waiting", saving);
                }
            }
            execution.Job.SurveyOre = ore;
            execution.Job.SurveyPoint = source;
            execution.Job.SurveyPlace = record?.Value;
            execution.Job.SurveyObservedAt = now;
            var oreItem = ore >= 0 ? ContentSamples.ItemsByType.Values.FirstOrDefault(item => item.createTile == ore) : null;
            string resource = oreItem == null ? work.Chosen.Name : Lang.GetItemNameValue(oreItem.type);
            string detail = "已到场核实" + resource + "在图格（" + source.X + "，" + source.Y + "）。";
            if (record != null) detail += record.State == "succeeded" ? "已记入此世界。" : record.Value != null ?
                "已交给世界记录保存。" : "这次还没有保存地点记录。";
            return TaskOutcome("succeeded", detail, 1, record?.Value);
        }

        private CompanionTaskOutcome RejectSiteCandidate(Actor actor, SiteWork work, string reason)
        {
            if (work.Finish == "survey" && work.Spec.Liquid == 3 && work.Chosen?.Memory != null &&
                SharedWorldMemory?.TryGetPlace(work.Chosen.Memory, out var recorded) == true && !recorded.Invalid)
                SharedWorldMemory.RecheckShimmer(recorded, actor.Body.Center, out _, out _);
            if (work.FixedOption)
            {
                int retry = reason.IndexOf("，正在", StringComparison.Ordinal);
                return TaskOutcome("failed", retry < 0 ? reason : reason.Substring(0, retry) + "。");
            }
            if (work.Fish != null && ReferenceEquals(actor.Fishing, work.Fish.Activity)) EndFishingActivity(actor);
            work.Fish = null;
            work.Pond = null;
            work.PondMeasured = work.BiomeRejected = false;
            work.Chosen = work.Scout;
            work.Scout = null;
            work.Arrival = null;
            work.ProbeOffset = work.Chosen != null ? work.ScoutOffset : 0;
            work.SurveySaveStarted = null;
            work.NextSurveySave = 0;
            work.ProbeWater = null;
            work.Awaiting = null;
            work.LastFailure = reason;
            if (work.SurveyJob != null && (work.SurveyChanges ?? (work.SurveyChanges = new HashSet<string>())).Add(reason))
                PublishTaskChatProgress(work.SurveyJob, reason);
            SetTaskTravel(actor, null);
            return TaskOutcome("running", reason);
        }

        private CompanionTaskOutcome DeferSiteCandidate(Actor actor, SiteWork work, Point missing)
        {
            work.Awaiting = missing;
            if (!work.FixedOption)
            {
                // Defer the local request while other known places can be
                // evaluated. The original resource identity is retained.
                work.Deferred.Add((work.Chosen, missing));
                work.Chosen = work.Scout = null;
                work.Arrival = null;
                work.Pond = null;
                work.PondMeasured = work.BiomeRejected = false;
                work.ProbeOffset = 0;
                SetTaskTravel(actor, null);
            }
            return TaskOutcome("waiting", "正在等待这处的原版地形。", reason: "waiting_for_world");
        }

        private void RejectPool(SiteWork work)
        {
            var surface = work.Pond.SurfaceBounds;
            work.RejectedPonds.Add((surface, SharedWorldMemory?.SiteTerrainRevision(surface) ?? 0));
        }

        private bool SitePoolRejected(SiteWork work, Point sample)
        {
            for (int i = work.RejectedPonds.Count - 1; i >= 0; i--)
            {
                var rejected = work.RejectedPonds[i];
                if (!rejected.Surface.Contains(sample)) continue;
                if (rejected.TerrainRevision == (SharedWorldMemory?.SiteTerrainRevision(rejected.Surface) ?? 0)) return true;
                // Actual edits in the resource's own pages reopen its evidence.
                // A newer page elsewhere cannot send the body back here.
                work.RejectedPonds.RemoveAt(i);
            }
            return false;
        }

        private CompanionTaskOutcome ReadSiteFishing(TaskExecution execution, SiteWork work)
        {
            var actor = execution.Actor;
            var activity = work.Fish.Activity;
            if (!ReferenceEquals(actor.Fishing, activity)) return TaskOutcome("cancelled", "原钓鱼活动已结束。");
            if (work.Fish.Quantity > 0 && work.Fish.Caught >= work.Fish.Quantity)
            {
                actor.TaskLastFeet = activity.FeetGoal;
                EndFishingActivity(actor);
                return TaskOutcome("succeeded", "已在实际合格的水面钓到 " + work.Fish.Caught + " 件渔获。", work.Fish.Caught);
            }
            if (!SiteFishingReady(actor, work.Spec.Liquid, out var reason, out bool noBait))
            {
                if (noBait && work.Fish.FinishOnBait) EndFishingActivity(actor);
                return SiteFishingBlocked(execution, reason, noBait, work.Fish.Caught);
            }
            if (work.Fish.FinishOnOverflow && work.Fish.Overflow != null)
            {
                EndFishingActivity(actor);
                return TaskOutcome("succeeded", "队友背包已无法接收渔获，已按委托收竿，实际渔获 " + work.Fish.Caught + " 件。", work.Fish.Caught);
            }
            if (activity.CastConfirmed && work.Fish.Quantity == 0 && !work.Fish.FinishIfBlocked)
            {
                actor.TaskLastFeet = activity.FeetGoal;
                // The FishingActivity remains the already admitted owner
                // after the finite proof step closes.
                execution.Job.KeepControl = true;
                return TaskOutcome("succeeded", "原版浮漂已进入核实后的水域，队友会继续钓鱼。");
            }
            if (TaskFishCapacityBlocked(actor, work.Fish))
                return TaskOutcome("waiting", "已钓到渔获，队友主背包暂时放不下。清出空间后继续。", work.Fish.Caught);
            if (activity.SiteWaterExhausted || activity.SiteBiomeMismatch)
            {
                if (work.Fish.Caught > 0)
                    return TaskOutcome("partial", "钓位条件已变化，保留已取得的 " + work.Fish.Caught + " 件渔获。", work.Fish.Caught);
                if (!ActualSiteResource(work.Chosen.Point, work.Spec, true))
                    return RejectSiteCandidate(actor, work, "先前的水域已变化，正在核对其他候选。");
                EndFishingActivity(actor);
                work.Fish = null;
                return TaskOutcome("running", "该站位没有得到符合原版条件的浮漂，正在尝试同一池的其他站位。");
            }
            if (work.Fish.Quantity > 0 && work.Fish.ActiveFishingExpired())
                return TaskOutcome(work.Fish.Caught > 0 ? "partial" : "failed", "在实际钓鱼时间内未取得足够渔获。", work.Fish.Caught);
            return TaskOutcome("running", activity.Status ?? "正在用原版方式抛竿。", work.Fish.Caught);
        }

        private CompanionTaskOutcome SiteFishingBlocked(TaskExecution execution, string reason, bool noBait, int caught)
        {
            var actor = execution.Actor;
            if (noBait && execution.Flag("notify_no_bait"))
                NotifyTaskFishing(actor.Profile.OwnerId, actor.Profile.Id, actor.Body.name + "缺少可用鱼饵。");
            return noBait && FinishFishingOn(execution, "bait")
                ? TaskOutcome("succeeded", reason + "已按委托收竿，实际渔获 " + caught + " 件。", caught)
                : TaskOutcome(caught > 0 ? "partial" : "failed", reason, caught,
                    reason: noBait ? "fishing_bait" : "fishing_gear");
        }

        private bool SiteFishingReady(Actor actor, int liquid, out string reason, out bool noBait)
        {
            reason = CompanionHooks.FishingUnavailable != null ? "当前原版钓鱼接口不可用。" :
                !TryFishingRod(actor, liquid, out _) ? "队友没有适用于这种液体的鱼竿。" : null;
            noBait = false;
            if (reason != null) return false;
            FishingNativeBait(actor.Body, out int bait, out _);
            if (bait > 0) return true;
            noBait = true;
            reason = "队友没有可用鱼饵。";
            return false;
        }

        private void CancelSiteTask(TaskExecution execution)
        {
            var actor = execution.Actor;
            if (execution.State is SiteWork work && work.Fish != null && ReferenceEquals(work.Fish.Activity, actor.Fishing))
                EndFishingActivity(actor);
            SetTaskTravel(actor, null);
        }
    }
}
