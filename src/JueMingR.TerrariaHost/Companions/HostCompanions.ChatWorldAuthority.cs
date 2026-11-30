using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using JueMingR.Features.MapMarkers;
using JueMingR.Platform.Companions;
using JueMingR.Features.Fishing;
using Terraria.ID;
using JueMingR.TerrariaHost.World;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private sealed class ChatWorldSite
        {
            internal string Destination, Reference;
            internal Point? Point;
            internal IReadOnlyDictionary<int,(string Reference,Point Point)> Ore;
        }

        private static readonly Regex RememberedPlace = new Regex(
            @"^(?:(?:之前|上次|刚才|此前|前面)?(?:记(?:下|住|录|过)|保存|标记)(?:过)?的|(?:之前|上次|刚才|此前|前面)(?:那个|那处|的)?)\s*",
            RegexOptions.CultureInvariant);

        private void CaptureChatWorldAuthority(ChatAuthority authority,FishingAnchor anchor)
        {
            if (authority.ReferencesLastShimmer)
            {
                authority.PriorShimmer=LastTaskMemoryShimmerReference();
                if (TryTaskMemoryDestination(authority.PriorShimmer,out var point,out _,out _)) authority.PriorShimmerPoint=point;
            }
            string location=authority.WorkLocation();
            if (location==null) return;
            authority.PreparePlacementName();
            switch(location)
            {
                case "这里": case "这儿": case "我脚边": case "我脚下": case "我身边": case "我旁边": case "我附近": case "我刚才那里":
                    authority.WorldSite=new ChatWorldSite { Destination="here",Point=anchor.Feet.ToTileCoordinates() };
                    return;
                case "脚下": case "原地": case "你脚边": case "你脚下": case "你身边": case "你旁边": case "你附近": case "队友脚边": case "队友附近":
                    authority.WorldSite=new ChatWorldSite { Destination="companion", Point=anchor.CompanionPoint };
                    return;
                case "指定位置": case "指定的地点": case "选中的标记": case "选中的位置": case "地图选点": case "定位的标记":
                    var selected=TaskMarkers()?.FirstOrDefault(marker=>marker.Id==anchor.SelectedMarkerId);
                    authority.WorldSite=MarkerWorkSite("selected",selected);
                    return;
            }
            string title=RememberedPlace.Replace(location,"").Trim();
            bool genericOre=title=="矿点" || title=="矿脉" || title=="矿区" || title=="那个矿点" || title=="那处矿点";
            var matches=(TaskMarkers() ?? Array.Empty<MarkerRecord>()).Where(marker=>
                String.Equals(marker.Name,location,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length == 0 && authority.RefersSurveyedOre && ChatAuthority.IsSurveyOreObject(location)) return;
            var ores=SharedWorldMemory?.CaptureSavedOreTargets(genericOre?null:title);
            if (matches.Length==1 && (ores?.Count ?? 0)==0 && location==title && !genericOre)
                authority.WorldSite=MarkerWorkSite("marker",matches[0]);
            else authority.WorldSite=new ChatWorldSite { Destination="memory",Ore=matches.Length==0?ores:null };
        }

        private static ChatWorldSite MarkerWorkSite(string destination,MarkerRecord marker) => new ChatWorldSite
        {
            Destination=destination,Reference=marker==null?null:"marker:"+marker.Id,
            Point=marker==null?(Point?)null:new Point((int)marker.X,(int)marker.Y)
        };

        private static string StepText(IReadOnlyDictionary<string,object> args,string key) =>
            args.TryGetValue(key,out var field)?field as string:null;

        private Guid CaptureSurveyedOreAuthority(ChatAuthority authority, ChatGoal goal, ChatBoundary boundary)
        {
            if (authority.WorldSite != null || authority.NamesLocalMiningPlace || goal?.Action != "survey" || !goal.Boundary.Equals(boundary) ||
                !taskLedger.TryGetValue(goal.TaskId, out var prior) || prior.SurveyOre < 0 ||
                !authority.RefersSurveyedOre && !authority.NamesSurveyOre(prior.SurveyOre)) return Guid.Empty;
            authority.SurveyOreType = prior.SurveyOre;
            return prior.Id;
        }

        private static bool ResolvePlayerSiteConditions(ChatRun run, ref string biome, ref string liquid, out string denial, bool locate = false, bool fishing = true)
        {
            // Only stable, independently identifiable game nouns are resolved
            // here. The model supplies the meaning of the action and references.
            var sources = locate ? new[] { run.Authority.LocationText } : run.Authority.SiteSources(fishing).ToArray();
            var areas = SiteBiomes.Where(row => row.Key != "shimmer" && sources.Any(source => NamesBiome(source, row))).Take(2).ToArray();
            var liquids = sources.Select(NamedChatLiquid).Where(value => value != null).Distinct().Take(2).ToArray();
            if (areas.Length > 1 || liquids.Length > 1)
            { denial = "本条消息涉及不同群系或液体，请确定这次要去的地点。"; return false; }
            if (areas.Length == 1 && biome != null && biome != areas[0].Key)
            { denial = "目标需保留本条消息指定的群系：" + areas[0].Label + "。"; return false; }
            if (liquids.Length == 1 && liquid != null && liquid != liquids[0])
            { denial = "目标水域与本条消息中指定的液体不一致。"; return false; }
            if (areas.Length == 1) biome = areas[0].Key;
            if (liquids.Length == 1) liquid = liquids[0];
            denial = null;
            return true;
        }

        private static bool RunsSiteFishing(CompanionTaskStep step) => step.Operation == "fish_at" ||
            step.Operation == "investigate_site" && StepText(step.Arguments, "finish") == "fish";

        private bool TryResolveFishingEffect(ChatAuthority authority, int proposedType, bool? proposedStop,
            out int type, out string condition, out string denial, PlayerSemantics player = null)
        {
            var clauses = authority.FishingProductClauses();
            var products = companionFishDirectory.KnownProducts().Where(row => row.Kind == FishKind.Item)
                .Where(row => NamesProduct(Fishing.FishingCatalog.Name(row)) || NamesProduct(ItemID.Search.GetName(row.Id)) ||
                    player?.UniqueScopeValue("fish_at", "item_type") is int named && named == row.Id &&
                    (authority.ContainsRaw(Fishing.FishingCatalog.Name(row)) || authority.ContainsRaw(ItemID.Search.GetName(row.Id))))
                .Take(2).ToArray();
            type = products.Length == 1 ? products[0].Id : 0;
            condition = authority.FishingFinishCondition;
            denial = null;
            if (products.Length > 1) denial = "本条消息提到多个不同渔获，请确认这次要哪一种。";
            else if (proposedType != 0 && proposedType != type)
                denial = "鱼种筛选须保留本条消息指定的原版渔获。";
            else if (proposedStop.HasValue && proposedStop.Value != (condition != null))
                denial = "收竿条件须保留本条消息指定的鱼饵或背包状态。";
            return denial == null;

            bool NamesProduct(string name) => !String.IsNullOrWhiteSpace(name) && clauses.Any(clause =>
                name.Any(character => character > 127) ? NamesSite(clause, name) :
                    Regex.IsMatch(clause, "(?<![A-Za-z0-9_])" + Regex.Escape(name) + "(?![A-Za-z0-9_])",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }

        private bool FishingHereVerified(ChatRun run, FishingAnchor anchor, string biome, string liquid, int radius)
        {
            const int naturalReach = CompanionFishingWater.Radius / 16;
            if (radius <= 0 || !anchor.Valid || !actors.TryGetValue(run.Boundary.Profile, out var actor) ||
                !TrySiteSpec(actor, anchor, biome, liquid, "fish", "here", null, radius, out var spec)) return false;
            var feet = CompanionNativeContact.Feet(actor.Body);
            int near = Math.Min(radius, naturalReach);
            if (SiteDistance(feet.ToTileCoordinates(), spec.Center) > (long)near * near ||
                !CompanionNativeContact.ObservedSupport(actor.Body) ||
                biome != null && (!ReadActorEnvironment(actor, exactOrigin: true) || !OriginalSiteBiome(actor.Body, biome)))
                return false;

            // A scoped here shortcut needs an observable current shore. The
            // normal task still owns its route, actual cast and wet receipt.
            var water = new CompanionFishingWater(feet);
            int budget = 2 * (2 * naturalReach + 2) * (2 * naturalReach + 2);
            return water.Advance(ref budget, ReadFishingTile) == CompanionFishingWater.Result.Ready &&
                water.Entries.Any(entry => SiteDistance(spec.Center, entry.Cell) <= (long)radius * radius &&
                    ActualSiteResource(entry.Cell, spec, true) && SiteFootingNearWater(actor.Body, feet, entry.Cell, null, out _));
        }

        private bool BindChatFishingEffects(ChatRun run, IReadOnlyList<CompanionTaskStep> steps, out IReadOnlyList<CompanionTaskStep> bound, out string denial)
        {
            bound = steps;
            CompanionTaskStep[] replacements = null;
            denial = null;
            const int nearby = CompanionFishingWater.Radius / 16;
            var goal = run.ResumeGoal ?? run.Goal;
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                if (!RunsSiteFishing(step)) continue;
                var options = step.Arguments.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
                if (run.Authority.ForbidsFishing) { denial = "玩家明确要求别钓鱼。"; return false; }
                int requestedType = options.TryGetValue("item_type", out var filter) && filter is int itemType ? itemType : 0;
                bool? requestedStop = options.TryGetValue("finish_if_blocked", out var flag) && flag is bool enabled ? enabled : (bool?)null;
                string condition;
                int fishType;
                if (goal?.Action == "fish")
                {
                    condition = goal.FishingFinishCondition;
                    fishType = goal.FishType;
                    if (requestedType != 0 && requestedType != fishType || requestedStop.HasValue && requestedStop.Value != (condition != null))
                    { denial = "钓鱼步骤须保留当前委托已确定的鱼种和收竿条件。"; return false; }
                }
                else if (!TryResolveFishingEffect(run.Authority, requestedType, requestedStop, out fishType, out condition, out denial,
                    goal?.PlayerPermission ?? run.Semantics))
                    return false;
                if (options.TryGetValue("finish_when", out var when) && !Equals(when, condition))
                { denial = "收竿条件须来自当前委托指定的鱼饵或背包状态。"; return false; }
                bool bindsEffect = fishType > 0 || condition != null;
                if (bindsEffect && step.Each.Count != 0)
                { denial = "指定鱼种或收竿条件的多个钓位须分别提交。"; return false; }
                if (fishType > 0) options["item_type"] = fishType;
                if (condition != null)
                {
                    options["finish_when"] = condition;
                    options["finish_if_blocked"] = true;
                }
                if (step.Operation != "fish_at" || StepText(step.Arguments, "destination") != "here")
                {
                    if (bindsEffect) Bind(new CompanionTaskStep(step.Operation, options, step.Repeat, step.Condition, step.Each), i);
                    continue;
                }
                string biome = null, liquid = null;
                if (!ResolvePlayerSiteConditions(run, ref biome, ref liquid, out denial)) return false;
                biome = goal?.Biome ?? biome;
                liquid = goal?.Liquid ?? liquid;
                if (biome == null && liquid == null && !run.Authority.LocalSearchRadius.HasValue)
                {
                    if (bindsEffect) Bind(new CompanionTaskStep(step.Operation, options, step.Repeat, step.Condition, step.Each), i);
                    continue;
                }

                // "Here" is the send-time player's location. The bounded
                // native scout can reuse a confirmed shore here, but cannot
                // downgrade the biome or silently reinterpret a remote place.
                int radius = run.Authority.LocalSearchRadius ?? goal?.Radius ?? 0;
                if (radius == 0) radius = nearby;
                string around = ExplicitSiteOrigin(run.Authority.GameRequestText);
                var anchor = goal?.Anchor ?? run.Anchor;
                if (step.Each.Count != 0 || step.Condition != null || step.Repeat != 1 ||
                    step.Arguments.ContainsKey("quest_fish") || step.Arguments.ContainsKey("reference") ||
                    around != null && around != "here" || !FishingHereVerified(run, anchor, biome, liquid ?? "water", radius))
                { denial = "当前发送位置附近还不能核实委托指定的群系和水域。可登记该地点，让队友查找合适岸边。"; return false; }

                options.Remove("destination");
                options["finish"] = options["purpose"] = "fish";
                options["relative_to"] = "here";
                options["radius"] = radius;
                options["liquid"] = liquid ?? "water";
                if (biome != null) options["biome"] = biome;
                Bind(new CompanionTaskStep("investigate_site", options), i);
            }
            if (replacements != null) bound = replacements;
            return true;

            void Bind(CompanionTaskStep step, int index)
            {
                if (replacements == null) replacements = steps.ToArray();
                replacements[index] = step;
            }
        }

        private bool AuthorizeFishingPlan(ChatRun run, IReadOnlyList<CompanionTaskStep> steps, FishingAnchor anchor, ChatAuthority.Cost cost)
        {
            foreach (var step in steps)
            {
                if (step.Each.Count == 0)
                {
                    if (RunsSiteFishing(step) && !ValidateFishingStep(step)) return false;
                    continue;
                }
                foreach (var binding in step.Each)
                {
                    var iteration = new CompanionTaskStep(step.Operation, MergeTaskArguments(step.Arguments, binding));
                    if (RunsSiteFishing(iteration) && !ValidateFishingStep(iteration)) return false;
                }
            }
            return true;

            bool ValidateFishingStep(CompanionTaskStep step)
            {
                if (AuthorizeFishingStep(run, step, anchor, out var denial)) return true;
                cost.Denial = denial;
                return false;
            }
        }

        private bool AuthorizeFishingStep(ChatRun run, CompanionTaskStep step, FishingAnchor anchor, out string denial)
        {
            var args = step.Arguments;
            int requestedType = args.TryGetValue("item_type", out var filter) && filter is int item ? item : 0;
            bool requestedStop = args.TryGetValue("finish_if_blocked", out var stop) && Equals(stop, true);
            if (!TryResolveFishingEffect(run.Authority, requestedType, requestedStop, out int type, out string condition, out denial,
                run.ResumeGoal?.PlayerPermission ?? run.Semantics)) return false;
            if (type != requestedType || condition != StepText(args, "finish_when"))
            { denial = "钓鱼步骤须保留本条委托指定的鱼种和收竿条件。"; return false; }

            bool field = step.Operation == "investigate_site";
            string destination = StepText(args, "destination");
            string token = StepText(args, field ? "site" : "reference");
            string biome = field ? NormalizeSiteBiome(StepText(args, "biome")) : null;
            string liquid = field ? StepText(args, "liquid") : null;
            string declaredBiome = biome, declaredLiquid = liquid;
            SiteWitness witness = null;
            if (field && token != null || destination == "site")
            {
                if (!actors.TryGetValue(run.Boundary.Profile, out var actor) || !TryResolveSite(token, actor, out witness) ||
                    witness.Spec.Purpose != "fish" || witness.Spec.Liquid < 0 ||
                    field && !TryChatSite(token, actor, anchor, biome, liquid, StepText(args, "purpose") ?? "fish",
                        StepText(args, "relative_to"), StepText(args, "reference"), ChatSiteRadius(args)))
                { denial = "需要与当前委托地点和钓鱼用途相符的原版现场凭据。"; return false; }
                biome = witness.Spec.Biome;
                declaredBiome = biome;
                declaredLiquid = liquid = witness.Spec.Liquid == 0 ? "water" : witness.Spec.Liquid == 1 ? "lava" :
                    witness.Spec.Liquid == 2 ? "honey" : "shimmer";
            }
            else if (!field && (destination == "left_ocean" || destination == "right_ocean"))
            { declaredBiome = biome = "ocean"; declaredLiquid = liquid = "water"; }

            if (!ResolvePlayerSiteConditions(run, ref biome, ref liquid, out denial)) return false;
            if (declaredBiome != biome || declaredLiquid != liquid)
            { denial = "钓鱼步骤没有保留委托指定的群系或水域。请登记原条件，由队友查证合适的水边。"; return false; }
            if (field && StepText(args, "relative_to") == "here" && ExplicitSiteOrigin(run.Authority.GameRequestText) != "here" &&
                !FishingHereVerified(run, anchor, biome, liquid ?? "water", ChatSiteRadius(args)))
            { denial = "当前发送位置附近还不能核实委托指定的群系和水域。"; return false; }
            int? radius = run.Authority.LocalSearchRadius;
            if (radius.HasValue && !(witness != null && witness.Spec.Radius == radius ||
                field && ChatSiteRadius(args) == radius && (ExplicitSiteOrigin(run.Authority.GameRequestText) is string around
                    ? StepText(args, "relative_to") == around : true)))
            { denial = ChatAuthority.ScopedSearchRequired; return false; }
            return true;
        }

        private static int ChatSiteRadius(IReadOnlyDictionary<string, object> args) =>
            args.TryGetValue("radius", out var raw) && raw is int radius ? radius : 0;

        private const string SurveyOreUnavailable = "刚才核实的那个矿点已变化、过期或无法确认。这次没有开挖，请先重新查看该处。";

        private bool AuthorizeChatWorldSite(ChatRun run,IReadOnlyList<CompanionTaskStep> steps,ChatAuthority.Cost cost,ref FishingAnchor anchor)
        {
            var site=run.Authority.WorldSite;
            if (site==null)
            {
                if (steps.Any(step => step.Operation == "mine_area") &&
                    (run.SurveyTaskAtSend != Guid.Empty || run.Authority.RefersSurveyedOre))
                {
                    if (run.SurveyEpochAtSend != (SharedWorldMemory?.Epoch ?? 0) ||
                        !taskLedger.TryGetValue(run.SurveyTaskAtSend, out var survey) || !(survey.SurveyPoint is Point surveyed) ||
                        survey.State != "succeeded" || Main.GameUpdateCount - survey.SurveyObservedAt > 7200 ||
                        !taskLatest.TryGetValue((run.Boundary.Owner, run.Boundary.Profile), out Guid latest) || latest != survey.Id ||
                        SiteOreAt(surveyed) != survey.SurveyOre || steps.Any(step => step.Operation == "mine_area" &&
                            (step.Each.Count != 0 || StepText(step.Arguments, "destination") != "companion" ||
                             !step.Arguments.TryGetValue("tile_type", out var requested) || !Equals(requested, survey.SurveyOre))))
                    { cost.Denial = SurveyOreUnavailable; return false; }
                    // A fresh live survey can pin the local mining center even
                    // while its shared document is still being saved.
                    anchor = new FishingAnchor(anchor, null, surveyed, survey.SurveyOre);
                }
                if (anchor.WorkPoint == null)
                {
                    var mining = steps.FirstOrDefault(step => step.Operation == "mine_area");
                    if (mining != null && StepText(mining.Arguments, "destination") == "companion" && anchor.CompanionPoint is Point origin)
                        anchor = new FishingAnchor(anchor, null, origin);
                    else if (mining != null && StepText(mining.Arguments, "destination") == "here" && run.Anchor.Valid)
                        anchor = new FishingAnchor(anchor, null, run.Anchor.Feet.ToTileCoordinates());
                }
                if (!steps.Any(step=>step.Operation=="mine_area" && (step.Each.Count!=0 ||
                    StepText(step.Arguments,"destination")!="here" && StepText(step.Arguments,"destination")!="companion"))) return true;
                cost.Denial="本条消息没有明确指定远处矿点。请指定已保存的地点或从当前位置查找。";
                return false;
            }
            string reference=site.Reference;
            Point? point=site.Point;
            int oreType=-1;
            if (site.Destination=="memory")
            {
                var mining=steps.FirstOrDefault(step=>step.Operation=="mine_area");
                if (mining==null || mining.Each.Count!=0 || !mining.Arguments.TryGetValue("tile_type",out var type) || !(type is int tileType) ||
                    site.Ore?.TryGetValue(tileType,out var remembered)!=true ||
                    SharedWorldMemory?.SavedOreTargetCurrent(remembered.Reference,remembered.Point,tileType)!=true)
                { cost.Denial="无法确认发话时指定的已保存矿点，请确认地点和矿物名称。"; return false; }
                reference=remembered.Reference;
                point=remembered.Point;
                oreType=tileType;
            }
            if (!point.HasValue || reference?.StartsWith("marker:",StringComparison.Ordinal)==true && !MarkerWorkSiteCurrent(reference,point.Value))
            { cost.Denial="发话时指定的位置无法确认，请重新指定。"; return false; }

            bool beganWork=false;
            foreach (var step in steps)
            {
                if (step.Operation=="follow_owner" && (!beganWork || !run.Authority.ReturnsToOwner))
                { cost.Denial="当前指令没有要求在作业前后切换为跟随主人。"; return false; }
                if (step.Operation=="move_to" && (beganWork || run.ResumeGoal != null) &&
                    run.Authority.RequestsQuestReturn && StepText(step.Arguments,"destination")=="owner" &&
                    step.Each.Count==0) continue;
                if (step.Operation=="move_to" || step.Operation=="mine_area")
                {
                    string destination=StepText(step.Arguments,"destination");
                    if (step.Each.Count!=0 || !(destination==site.Destination || destination=="reference" && reference!=null) ||
                        reference!=null && destination!="selected" && StepText(step.Arguments,"reference")!=reference)
                    { cost.Denial="操作地点与本条消息指定的位置不一致。"; return false; }
                    if (step.Operation=="mine_area") beganWork=true;
                }
                if (step.Operation!="world_use") continue;
                if (site.Destination=="memory" || !actors.TryGetValue(run.Boundary.Profile,out var actor) ||
                    (step.Each.Count==0 ? !MatchesWorldTile(actor,step.Arguments,point.Value) :
                        step.Each.Any(binding=>!MatchesWorldTile(actor,MergeTaskArguments(step.Arguments,binding),point.Value))))
                { cost.Denial="需要发话时指定位置的实际图格引用。远处矿点请到场重新观察。"; return false; }
                beganWork=true;
            }
            anchor=new FishingAnchor(anchor,reference,point.Value,oreType);
            return true;
        }

        private bool MarkerWorkSiteCurrent(string reference,Point point) => TaskMarkers()?.Any(marker=>
            "marker:"+marker.Id==reference && (int)marker.X==point.X && (int)marker.Y==point.Y)==true;

        private static bool MatchesWorldTile(Actor actor,IReadOnlyDictionary<string,object> args,Point point)
        {
            string token=StepText(args,"target");
            return token!=null && actor.TaskTiles?.TryGetValue(token,out var target)==true && target.Point==point;
        }
    }
}
