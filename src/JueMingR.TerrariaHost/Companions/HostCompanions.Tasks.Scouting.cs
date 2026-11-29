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
            internal SiteSpec Spec;
            internal readonly Queue<SiteCandidate> Choices = new Queue<SiteCandidate>();
            internal readonly HashSet<Point> Tried = new HashSet<Point>();
            internal SiteCandidate Chosen;
            internal SiteCandidate Scout;
            internal ArrivalSearch Arrival;
            internal TaskFish Fish;
            internal CompanionFishingWater.Pond Pond;
            internal Point? ProbeWater;
            internal Point? Awaiting;
            internal int ProbeOffset;
            internal int ScoutOffset, ScoutRetries;
            internal readonly List<CompanionFishingWater.Pond> RejectedPonds = new List<CompanionFishingWater.Pond>();
            internal uint CandidateStarted;
            internal uint FishStarted;
            internal string LastFailure, Finish;
            internal long MemoryEpoch;
            internal bool SurveyDeparted, SurveyRefreshed;
            internal bool FixedOption;
            internal TaskJob SurveyJob;
            internal HashSet<string> SurveyChanges;
            internal uint? SurveySaveStarted;
            internal uint NextSurveySave;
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
                if (witness != null) spec = witness.Spec;
                else if (!TrySiteSpec(actor, execution.Anchor, execution.Text("biome"), execution.Text("liquid"),
                    execution.Text("purpose", finish == "fish" ? "fish" : "observe"), execution.Text("relative_to"),
                    execution.Text("reference"), execution.Number("radius"), out spec, execution.Number("ore_type", -1)))
                    return TaskOutcome("failed", "地点条件或参照点当前不可核实。");
                if (finish == "observe") return QuerySiteEvidence(actor, spec, 4);
                if (finish == "fish" && (spec.Purpose != "fish" || spec.Liquid < 0 || spec.Liquid == 3))
                    return TaskOutcome("failed", "此地点未以实际钓鱼用途查询。");
                if (finish == "fish" && !SiteFishingReady(actor, spec.Liquid, out string equipment)) return TaskOutcome("failed", equipment);
                work = new SiteWork { Spec = spec, Finish = finish, MemoryEpoch = SharedWorldMemory?.Epoch ?? 0,
                    SurveyJob = finish == "survey" ? execution.Job : null, FixedOption = witness?.FixedOption == true };
                if (!work.FixedOption && (witness == null || execution.Operation == "investigate_site"))
                {
                    var candidates = ReadSiteCandidates(actor, spec);
                    // A suggested witness is useful evidence. It cannot make
                    // a farther pool the first stop for this measured search.
                    if (witness != null) candidates = new[] { witness.Candidate }.Concat(candidates).ToArray();
                    foreach (var candidate in RankSiteCandidates(candidates, spec).GroupBy(site => site.Point).Take(6))
                        work.Choices.Enqueue(candidate.First());
                    work.Choices.Enqueue(new SiteCandidate { Point = spec.Center, Clue = spec.NeedsResource,
                        Name = "参照点附近", Evidence = "请求的调查中心" });
                    int reach = spec.Radius == 0 ? 32 : Math.Min(32, spec.Radius);
                    if (reach >= 12)
                    {
                        // Fixed, finite local search around the admitted
                        // origin. No speculative travel beyond the goal.
                        foreach (var offset in new[] { new Point(reach, 0), new Point(-reach, 0), new Point(0, reach), new Point(0, -reach) })
                        {
                            var point = new Point(spec.Center.X + offset.X, spec.Center.Y + offset.Y);
                            if (WorldGen.InWorld(point.X, point.Y, 12))
                                work.Choices.Enqueue(new SiteCandidate { Point = point, Clue = spec.NeedsResource, Name = "参照点周边" });
                        }
                    }
                }
                else work.Choices.Enqueue(witness.Candidate);
                if (actor.Fishing != null) EndFishingActivity(actor);
                SetTaskTravel(actor, null);
                actor.TaskControlId = execution.Job.Id;
                execution.State = work;
            }
            if (work.MemoryEpoch != (SharedWorldMemory?.Epoch ?? 0))
                return TaskOutcome("failed", "世界地形来源已变化，已停止原地点调查。");
            if (work.Fish != null) return ReadSiteFishing(execution, work);
            if (Main.GameUpdateCount - execution.StartedAt > 7200)
                return TaskOutcome("failed", work.LastFailure ?? "调查已达到这次可执行的范围，还未找到可确认地点。");
            if (work.Chosen == null)
            {
                if (finish == "survey" && work.Choices.Count == 0 && !work.SurveyRefreshed && !work.FixedOption)
                {
                    work.SurveyRefreshed = true;
                    foreach (var candidate in RankSiteCandidates(ReadSiteCandidates(actor, work.Spec), work.Spec)
                        .Where(candidate => !work.Tried.Contains(candidate.Point)).Take(6)) work.Choices.Enqueue(candidate);
                }
                while (work.Choices.Count != 0 && work.Chosen == null)
                {
                    var next = work.Choices.Dequeue();
                    if (work.Tried.Add(next.Point)) work.Chosen = next;
                }
                if (work.Chosen == null) return TaskOutcome("failed", (work.LastFailure ?? "目前没有核实到合适地点。") +
                    " " + (SharedWorldMemory?.SiteCoverage ?? "只查了当前已知范围。"));
                work.CandidateStarted = Main.GameUpdateCount;
                work.ScoutRetries = 0;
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
                chosen = work.Chosen = new SiteCandidate { Point = chosen.Point, Name = chosen.Name, Clue = true,
                    ProbeBounds = chosen.ProbeBounds, Memory = chosen.Memory };
            }
            if (chosen.Clue && needsResource && SiteDistance(chosen.Point, CompanionNativeContact.Feet(actor.Body).ToTileCoordinates()) <= 18 * 18)
                return ReconnoiterSite(actor, work, fishing);

            if (work.Arrival == null)
                work.Arrival = new ArrivalSearch { X = chosen.Point.X, Y = chosen.Point.Y, HorizontalRadius = fishing ? 12 : 8,
                    VerticalRadius = fishing ? 10 : 12, Name = chosen.Name,
                    SiteWater = work.Spec.Liquid >= 0 && !chosen.Clue ? (Point?)chosen.Point : null };
            if (actor.TaskTravel == null)
            {
                if (!FindTaskFooting(actor, work.Arrival, out var feet, out bool exhausted))
                {
                    if (exhausted || Main.GameUpdateCount - work.CandidateStarted > 480)
                        return RejectSiteCandidate(actor, work, "这一处没有找到可确认的安全落脚点。");
                    return TaskOutcome("waiting", work.Arrival.Awaiting.HasValue ? "正在等待目标附近的原版地形。" : "正在核对落脚点。");
                }
                SetTaskTravel(actor, new TaskTravel { Feet = feet, Name = chosen.Name });
                if (finish == "survey" && !work.SurveyDeparted)
                {
                    work.SurveyDeparted = true;
                    PublishChatTaskFact(execution.Job.Identity.OwnerId, execution.Job.Identity.ProfileId,
                        execution.Job.Title + " · 正在前往" + chosen.Name + "核查。");
                }
            }
            if (actor.TaskTravel.Temporary) return TaskOutcome("waiting", "队友暂时避险，保留正在调查的地点。");
            if (!actor.TaskTravel.Arrived)
            {
                if (Main.GameUpdateCount - work.CandidateStarted > 1500)
                    return RejectSiteCandidate(actor, work, "没有在已知地形中找到通往这一处的路线。");
                return TaskOutcome("running", "正在前往" + chosen.Name + "核实。");
            }
            if (chosen.Clue && needsResource) return ReconnoiterSite(actor, work, fishing);
            if (!OriginalSiteBiome(actor.Body, work.Spec.Biome))
                return RejectSiteCandidate(actor, work, "到场后原版没有判定为" + SiteBiomeName(work.Spec.Biome) + "，正在换一个候选。");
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

            work.Pond = work.Pond ?? new CompanionFishingWater.Pond(chosen.Point);
            int budget = CompanionFishingWater.ScanBudget;
            var condition = work.Pond.ValidateMinimum(ref budget, (x, y) =>
            {
                var tile = ReadFishingTile(x, y);
                if (tile == null) work.Awaiting = new Point(x, y);
                return tile;
            });
            if (condition == CompanionFishingWater.Result.Pending) return TaskOutcome("waiting", "在池边按原版规则核对水量。");
            if (condition == CompanionFishingWater.Result.Unknown)
            {
                if (Main.GameUpdateCount - work.CandidateStarted < 1500) return TaskOutcome("waiting", "仍在等待池边同步。");
                return RejectSiteCandidate(actor, work, "池边资料不足，无法确认原版钓鱼条件。");
            }
            work.Awaiting = null;
            if (!work.Pond.Eligible || work.Pond.Liquid != work.Spec.Liquid)
            {
                work.RejectedPonds.Add(work.Pond);
                return RejectSiteCandidate(actor, work, "这一处水量或液体种类不符合原版钓鱼条件。");
            }
            if (!SiteFishingReady(actor, work.Spec.Liquid, out string reason)) return TaskOutcome("failed", reason);
            var fishingSite = new FishingAnchor(actor.TaskTravel.Feet, actor.Body.gravDir);
            work.Fish = new TaskFish { Site = work.Arrival, Quantity = execution.Number("quantity"), Activity = BeginFishingActivity(actor, fishingSite) };
            work.Fish.Activity.OwnerTaskId = execution.Job.Id;
            work.Fish.Activity.RequiredSiteLiquid = work.Spec.Liquid;
            work.Fish.Activity.RequiredSiteBiome = work.Spec.Biome;
            work.Fish.Activity.RequiredSiteWater = chosen.Point;
            work.FishStarted = Main.GameUpdateCount;
            SetTaskTravel(actor, null);
            return TaskOutcome("running", "已核实池边，正在使用队友自己的钓具。");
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
                        work.RejectedPonds.Any(pond => pond.Contains(point.X, point.Y))) continue;
                    work.ProbeWater = point;
                    break;
                }
            }
            if (!work.ProbeWater.HasValue && work.ProbeOffset == count && work.Awaiting.HasValue && work.ScoutRetries == 0 &&
                Main.GameUpdateCount - work.CandidateStarted < 480)
            {
                var pending = work.Awaiting.Value;
                if (!WorldTileKnowledge.CellKnown(pending.X, pending.Y)) return TaskOutcome("waiting", "这片区域有地形尚未同步。");
                work.Awaiting = null;
                work.ProbeOffset = 0;
                work.ScoutRetries++;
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
                Memory = work.Scout.Memory };
            work.Arrival = null;
            work.ProbeOffset = 0;
            work.ProbeWater = null;
            work.Awaiting = null;
            work.CandidateStarted = Main.GameUpdateCount;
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
            work.Chosen = work.Scout;
            work.Scout = null;
            work.Arrival = null;
            work.ProbeOffset = work.Chosen != null ? work.ScoutOffset : 0;
            work.SurveySaveStarted = null;
            work.NextSurveySave = 0;
            work.ProbeWater = null;
            work.Awaiting = null;
            if (work.Chosen != null) work.CandidateStarted = Main.GameUpdateCount;
            work.LastFailure = reason;
            if (work.SurveyJob != null && (work.SurveyChanges ?? (work.SurveyChanges = new HashSet<string>())).Add(reason))
                PublishChatTaskFact(work.SurveyJob.Identity.OwnerId, work.SurveyJob.Identity.ProfileId, work.SurveyJob.Title + " · " + reason);
            SetTaskTravel(actor, null);
            return TaskOutcome("running", reason);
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
            if (!SiteFishingReady(actor, work.Spec.Liquid, out var reason))
                return TaskOutcome(work.Fish.Caught > 0 ? "partial" : "failed", reason, work.Fish.Caught);
            if (activity.CastConfirmed && work.Fish.Quantity == 0)
            {
                actor.TaskLastFeet = activity.FeetGoal;
                // The FishingActivity remains the already admitted owner
                // after the finite proof step closes.
                execution.Job.KeepControl = true;
                return TaskOutcome("succeeded", "原版浮漂已进入核实后的水域，队友会继续钓鱼。");
            }
            if (TaskFishCapacityBlocked(actor, work.Fish))
                return TaskOutcome("waiting", "已钓到渔获，队友主背包暂时放不下。清出空间后继续。", work.Fish.Caught);
            if (activity.SiteWaterExhausted || activity.SiteBiomeMismatch ||
                !activity.CastConfirmed && Main.GameUpdateCount - work.FishStarted > 1500)
            {
                if (work.Fish.Caught > 0)
                    return TaskOutcome("partial", "钓位条件已变化，保留已取得的 " + work.Fish.Caught + " 件渔获。", work.Fish.Caught);
                return RejectSiteCandidate(actor, work, "这处没有得到符合原版条件的实际入水浮漂，正在核对其他候选。");
            }
            if (work.Fish.Quantity > 0 && Main.GameUpdateCount - execution.StartedAt > 216000)
                return TaskOutcome(work.Fish.Caught > 0 ? "partial" : "failed", "在任务期限内未取得足够渔获。", work.Fish.Caught);
            return TaskOutcome("running", activity.Status ?? "正在用原版方式抛竿。", work.Fish.Caught);
        }

        private bool SiteFishingReady(Actor actor, int liquid, out string reason)
        {
            reason = CompanionHooks.FishingUnavailable != null ? "当前原版钓鱼接口不可用。" :
                !TryFishingRod(actor, liquid, out _) ? "队友没有适用于这种液体的鱼竿。" : null;
            if (reason != null) return false;
            FishingNativeBait(actor.Body, out int bait, out _);
            if (bait > 0) return true;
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
