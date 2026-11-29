using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private const string MineAreaArgumentsShape = ",\"oneOf\":[" +
            "{\"required\":[\"amount\"],\"not\":{\"required\":[\"extent\"]}}," +
            "{\"required\":[\"extent\"],\"properties\":{\"mode\":{\"enum\":[\"break\"]}},\"not\":{\"required\":[\"amount\"]}}]";

        private static bool MiningProductMatches(int tileType,int product) =>
            ContentSamples.ItemsByType.TryGetValue(product,out var item) && item.createTile==tileType;

        private sealed class TaskMineArea
        {
            internal TaskExecution Travel;
            internal Point Center;
            internal int Scan, Broken, Obtained;
            internal bool Located, Unknown, MissingTool;
            internal WorldUse Work;
            internal CompanionTaskOutcome Result;
            internal int ScanFound, Expected, EmptySweeps;
            internal uint RecheckAt;
            internal short FallingProjectile;
            internal HashSet<Point> Targets;
            internal Dictionary<Point, (Projectile Body, int Identity, Point Last)> Falls;
            internal HashSet<Point> Missing;
        }

        private void RegisterMiningTaskOperation() => RegisterTaskOperation("mine_area",
            "到当前世界的已记矿点或明确的近处位置，重新观察同种前景并依次原版采矿。collect 要求实际入包；break 只计真实破格。" +
            "amount 与 extent 二选一。范围内全挖填 extent=all、mode=break，脚下使用发话时站位；" +
            "effect_evidence、scope_evidence、material_evidence 引用玩家当前原话中的动作、范围和方块。",
            RunMineArea,CancelWorldUse,
            new TaskField("destination","string",true,1,20,"here","companion","selected","memory","reference","marker"),
            new TaskField("reference","string",false,1,120),new TaskField("tile_type","integer",true,0,TileID.Count-1),
            new TaskField("amount","integer",false,1,64),new TaskField("extent","string",false,3,3,"all"),
            new TaskField("mode","string",true,1,10,"break","collect"),
            new TaskField("product_type","integer",false,1,ItemID.Count-1),
            new TaskField("item_type","integer",false,1,ItemID.Count-1),new TaskField("radius","integer",false,1,12),
            new TaskField("effect_evidence","string",false,1,180),new TaskField("scope_evidence","string",false,1,120),
            new TaskField("material_evidence","string",false,1,120));

        private CompanionTaskOutcome RunMineArea(TaskExecution execution)
        {
            var actor=execution.Actor;
            int quota=execution.Number("amount"), tileType=execution.Number("tile_type"), radius=execution.Number("radius",8);
            bool collect=execution.Text("mode")=="collect";
            bool all=execution.Text("extent")=="all";
            bool feetOnly=all && !execution.Arguments.ContainsKey("radius");
            if (all ? quota != 0 || collect || !execution.Anchor.WorkPoint.HasValue : quota == 0)
                return TaskOutcome("failed","需要明确选择挖掘数量，或确认一个局部范围内的同类方块全挖。");
            int product=execution.Number("product_type");
            if (collect && !MiningProductMatches(tileType,product)) return TaskOutcome("failed","需要与目标矿种匹配的原版产物类型。");
            if (!(execution.State is TaskMineArea work))
            {
                var bound=execution.Anchor;
                if (bound.WorkPoint is Point pointAtSend && bound.WorkOreType >= 0)
                {
                    // A live survey pins the exact native tile independently
                    // of the document queue. It cannot substitute another tile.
                    bool current = bound.WorkReference == null ?
                        tileType == bound.WorkOreType && SiteOreAt(pointAtSend) == tileType :
                        SharedWorldMemory?.SavedOreTargetCurrent(bound.WorkReference, pointAtSend, tileType) == true;
                    if (!current) return TaskOutcome("failed", bound.WorkReference == null ? "发话时确认的矿点已变化，这次没有开挖。" :
                        "发话时确认的已保存矿点已变化，请重新确认。");
                }
                execution.State=work=new TaskMineArea();
                if (all)
                {
                    work.Targets = new HashSet<Point>();
                    work.Falls = new Dictionary<Point, (Projectile, int, Point)>();
                    work.Missing = new HashSet<Point>();
                }
                if (all && TileID.Sets.Falling[tileType] && tileType == TileID.Slush)
                    work.FallingProjectile = ProjectileID.SlushBall;
                if (execution.Text("destination")=="companion")
                {
                    work.Center=bound.WorkPoint ?? CompanionNativeContact.Feet(actor.Body).ToTileCoordinates();
                    work.Located=true;
                }
                else if (all && bound.WorkPoint is Point fixedPoint)
                {
                    work.Center=fixedPoint;
                    work.Located=true;
                }
                else work.Travel=new TaskExecution(null)
                {
                    Actor=actor,Job=execution.Job,Anchor=execution.Anchor,Arguments=execution.Arguments,StartedAt=execution.StartedAt
                };
            }
            if (!work.Located)
            {
                var journey=TravelTask(work.Travel);
                if (journey.State!="succeeded") return journey;
                var location=(ArrivalSearch)work.Travel.State;
                work.Center=new Point(location.X,location.Y);
                work.Located=true;
            }
            if (work.Result!=null)
            {
                var result=work.Result;
                if (work.Work.Hand.EffectConfirmed)
                {
                    work.Broken++;
                    work.Targets?.Remove(work.Work.Point);
                }
                if (collect && result.State=="succeeded") work.Obtained+=result.Completed;
                work.Work=null; work.Result=null;
                if (result.State!="succeeded") return MineProgress(work,result.State=="unconfirmed" ? "unconfirmed" :
                    work.Broken>0 ? "partial" : "failed",result.Detail,collect);
            }
            if (!all && (work.Broken>=quota || collect && work.Obtained>=quota))
                return MineProgress(work,!collect || work.Obtained>=quota ? "succeeded" : "partial","本次原版采矿已结算。",collect);
            if (work.Work!=null) return AdvanceMineHand(execution,work,collect?product:0);
            if (all) return RunWholeMineArea(execution, work, tileType, radius, feetOnly);
            int span=radius*2+1,limit=Math.Min(span*span,work.Scan+32);
            for (;work.Scan<limit;work.Scan++)
            {
                int dx=AlternatingOffset(work.Scan%span),dy=AlternatingOffset(work.Scan/span);
                if (dx*dx+dy*dy>radius*radius) continue;
                var point=new Point(work.Center.X+dx,work.Center.Y+dy);
                if (!WorldGen.InWorld(point.X,point.Y,5)) continue;
                if (!CompanionNativeContact.Loaded(point.X,point.Y)) { work.Unknown=true; continue; }
                var fact=new TileFact(Main.tile[point.X,point.Y]);
                if (!fact.Active || fact.Type!=tileType) continue;
                if (WorldToolSlot(actor,"mine",execution.Number("item_type"),fact,point)<0) { work.MissingTool=true; continue; }
                work.Scan++;
                work.Work=new WorldUse { Point=point,Before=fact,Operation="mine" };
                return AdvanceMineHand(execution,work,collect?product:0);
            }
            if (work.Scan<span*span) return MineProgress(work,"running","正在重新观察矿点周围的实地。",collect);
            return MineProgress(work,work.Broken==0 ? "failed" : "partial",work.Unknown ? "还有未同步地形。" :
                work.MissingTool ? "剩余目标没有可用的原版镐或钻头。" : "已知范围内没有更多同类前景。",collect);
        }

        private CompanionTaskOutcome RunWholeMineArea(TaskExecution execution, TaskMineArea work, int type, int radius, bool feetOnly)
        {
            if (unchecked((int)(Main.GameUpdateCount - work.RecheckAt)) < 0)
                return MineProgress(work, "waiting", "正在核对原版落块和剩余图格。", false);
            int width = feetOnly ? 5 : radius * 2 + 1;
            int cells = feetOnly ? width * 4 : width * width;
            int bottom = feetOnly ? 0 : -radius;
            int centerX = feetOnly ? 2 : radius;
            int limit = Math.Min(cells, work.Scan + 32);
            bool measuring = work.EmptySweeps == 0;
            bool InScope(Point point)
            {
                int x = point.X - work.Center.X, y = point.Y - work.Center.Y;
                return feetOnly ? Math.Abs(x) <= 2 && y >= 0 && y < 4 : x * x + y * y <= radius * radius;
            }
            for (; work.Scan < limit; work.Scan++)
            {
                // Top-down mining minimizes releasing another permitted
                // block before its tool action. Both scans stay in the original scope.
                int dx = work.Scan % width - centerX;
                int dy = work.Scan / width + bottom;
                if (!feetOnly && dx * dx + dy * dy > radius * radius) continue;
                var point = new Point(work.Center.X + dx, work.Center.Y + dy);
                if (!WorldGen.InWorld(point.X, point.Y, 5)) continue;
                if (!CompanionNativeContact.Loaded(point.X, point.Y)) { work.Unknown = true; continue; }
                var tile = new TileFact(Main.tile[point.X, point.Y]);
                if (!tile.Active || tile.Type != type)
                {
                    if (!measuring && work.Targets.Remove(point)) work.Missing.Add(point);
                    continue;
                }
                work.ScanFound++;
                if (measuring) { work.Targets.Add(point); continue; }
                if (!work.Targets.Contains(point) || work.Broken >= work.Expected) continue;
                if (WorldToolSlot(execution.Actor, "mine", execution.Number("item_type"), tile, point) < 0)
                { work.MissingTool = true; continue; }
                work.Scan++;
                work.Work = new WorldUse { Point = point, Before = tile, Operation = "mine" };
                return AdvanceMineHand(execution, work, 0);
            }
            if (work.Scan < cells) return MineProgress(work, "running", "正在分批核对发话时指定的范围。", false);
            if (measuring)
            {
                if (work.Unknown) return MineProgress(work, "failed", "范围内有尚未同步的地形，无法确认全部目标。", false);
                if (feetOnly && work.Targets.Count > 1 && !OneFootprint(work.Targets))
                    return MineProgress(work, "failed", "发话时脚下有几堆分开的相同方块，请指定要挖的一片，或明确给出区域半径。", false);
                work.Expected = work.ScanFound;
            }
            else if (!work.Unknown && work.ScanFound == 0 && work.Broken == work.Expected)
                return MineProgress(work, "succeeded", "已复核原区域，授权范围内没有剩余同类方块。", false);
            else if (work.MissingTool || work.EmptySweeps >= 8)
            {
                string reason = work.Unknown ? "范围内仍有未同步的地形。" : work.MissingTool ?
                    "队友缺少能挖剩余方块的镐或钻头。" : "部分方块可能已经掉出授权范围或发生变化，无法确认全清。";
                return MineProgress(work, work.Broken == 0 ? "failed" : "partial", reason, false);
            }
            bool fell = ObserveMineFalls(work, type, InScope);
            work.EmptySweeps++;
            work.Scan = work.ScanFound = 0;
            work.Unknown = work.MissingTool = false;
            work.RecheckAt = Main.GameUpdateCount + (fell ? 24u : 8u);
            return MineProgress(work, "running", "正在核对原版破格与尚未落定的方块。", false);
        }

        private static bool OneFootprint(HashSet<Point> cells)
        {
            var queue = new Queue<Point>();
            var remaining = new HashSet<Point>(cells);
            var first = remaining.First();
            remaining.Remove(first);
            queue.Enqueue(first);
            while (queue.Count != 0 && remaining.Count != 0)
            {
                var point = queue.Dequeue();
                foreach (var offset in new[] { new Point(-1, 0), new Point(1, 0), new Point(0, -1), new Point(0, 1) })
                {
                    var next = new Point(point.X + offset.X, point.Y + offset.Y);
                    if (remaining.Remove(next)) queue.Enqueue(next);
                }
            }
            return remaining.Count == 0;
        }

        private static bool ObserveMineFalls(TaskMineArea work, int type, Func<Point, bool> inScope)
        {
            if (work.FallingProjectile == 0 || Main.projectile == null || work.Missing.Count == 0) return false;
            // Observe only an original target disappearing into a nearby
            // native falling projectile. Never extend authorization to the
            // entire column or to a final tile outside the original scope.
            foreach (var source in work.Missing)
            {
                if (!work.Falls.TryGetValue(source, out var fall))
                {
                    var body = Array.Find(Main.projectile, projectile => projectile?.active == true && projectile.type == work.FallingProjectile &&
                        projectile.Center.ToTileCoordinates().X == source.X &&
                        Math.Abs(projectile.Center.ToTileCoordinates().Y - source.Y) <= 1 &&
                        !work.Falls.Values.Any(value => ReferenceEquals(value.Body, projectile)));
                    if (body != null) work.Falls[source] = (body, (int)body.key, body.Center.ToTileCoordinates());
                    continue;
                }
                if (fall.Body.active && (int)fall.Body.key == fall.Identity && fall.Body.type == work.FallingProjectile)
                {
                    work.Falls[source] = (fall.Body, fall.Identity, fall.Body.Center.ToTileCoordinates());
                    continue;
                }
                // Native projectile centering and tile placement can differ
                // by one row. Uncertain or out-of-scope landings stay partial.
                for (int dy = 0; dy <= 1; dy++)
                {
                    var landed = new Point(fall.Last.X, fall.Last.Y + dy);
                    if (!inScope(landed) || !CompanionNativeContact.Loaded(landed.X, landed.Y) ||
                        !Main.tile[landed.X, landed.Y].active() || Main.tile[landed.X, landed.Y].type != type ||
                        !work.Targets.Add(landed)) continue;
                    break;
                }
            }
            foreach (var settled in work.Falls.Where(entry => !entry.Value.Body.active ||
                (int)entry.Value.Body.key != entry.Value.Identity).Select(entry => entry.Key).ToArray())
            {
                work.Falls.Remove(settled);
                work.Missing.Remove(settled);
            }
            return work.Falls.Count != 0;
        }

        private CompanionTaskOutcome AdvanceMineHand(TaskExecution execution,TaskMineArea work,int product)
        {
            var outcome=AdvanceWorldUse(execution,work.Work,execution.Number("item_type"),product);
            var hand=work.Work.Hand;
            if (work.Targets != null && hand == null && outcome.State == "failed" &&
                CompanionNativeContact.Loaded(work.Work.Point.X, work.Work.Point.Y))
            {
                var tile = Main.tile[work.Work.Point.X, work.Work.Point.Y];
                if (!tile.active() || tile.type != work.Work.Before.Type)
                {
                    work.Targets.Remove(work.Work.Point);
                    work.Missing.Add(work.Work.Point);
                    work.Work = null;
                    return MineProgress(work, "running", "有目标离开了原图格，正在核查落点。", false);
                }
            }
            if (hand!=null && hand.Completed==null)
                hand.Completed=actual=>
                {
                    if (ReferenceEquals(execution.Job.Current,execution)) work.Result=actual;
                    else
                    {
                        if (hand.EffectConfirmed) work.Broken++;
                        if (product>0 && actual.State=="succeeded") work.Obtained+=actual.Completed;
                        execution.Settle(MineProgress(work,actual.State,"停止后的原版回执。",product>0));
                    }
                };
            return MineProgress(work,outcome.State,outcome.Detail,product>0);
        }

        private static CompanionTaskOutcome MineProgress(TaskMineArea work,string state,string detail,bool collect) =>
            TaskOutcome(state,"已挖 " + work.Broken + " 格" + (collect ? "，实收 " + work.Obtained + " 件" : "") + "。" + detail,
                collect ? work.Obtained : work.Broken,(collect ? work.Obtained : work.Broken).ToString(CultureInfo.InvariantCulture));
    }
}
