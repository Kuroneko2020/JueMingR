using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 短期现选层：每一步从真实位置出发，试几个候选动作，用 CompanionMotionForecast 推演，
    // 用同一套打分挑一个，然后按的就是预演的那串键。
    //
    // 所有候选都推演同一个时间窗口 Horizon 再比较：不同长度的程序不能直接比"谁离目标近"，
    // 否则跳因为在空中跑得久，会在平地上也显得更优（实测就是这样乱跳的）。
    //
    // 只有一套判断：候选之间只比落点/窗口末位置离目标还差多少 + 罚分，
    // 不再有第二套"能不能走/够不够得着"的规则在旁边否决。
    // 绝不能愣住：站着不动不在候选里；顶着墙原地不动的候选重罚，让"退开"赢过它。
    internal sealed class CompanionStepSelector
    {
        private const int MinHorizon = 36;
        private const int MaxHorizon = 120;
        private const float VerticalWeight = 1.5f;
        private const float AirbornePenalty = 40f;
        private const float NoProgressPenalty = 8f;
        private const float ProgressEpsilon = 2f;
        // 原地不动的候选（顶着墙、卡在缝里）重罚：站着就是愣住。
        private const float StuckMovement = 2f;
        private const float StuckPenalty = 100f;
        // 推演里到达目标的候选直接算最好的结果：到达判定与调用方同一份。
        private const float ArrivedBonus = 50f;

        internal enum Kind { Stand, Walk, JumpFull, JumpShort, Drop }

        // 选中的程序：从决定那一刻的状态出发，按 Kind/Direction/JumpHold/ReleasePrefix 逐帧出键。
        internal struct Program
        {
            internal Kind Kind;
            internal int Direction, JumpHold, ReleasePrefix, Length;
            internal Vector2 Goal;
            // 偏差判断用的共用缓冲：所有候选都往里写，最后写入的不一定是选中的那条。
            internal Vector2[] Predicted;
            // 这条程序自己的推演轨迹（每个候选一份缓冲），路径线只读这一份。
            internal Vector2[] Trail;
            internal bool Landed;
        }

        private readonly Vector2[] bestTrail = new Vector2[MaxHorizon + 1];
        private readonly Vector2[] ownTrail = new Vector2[MaxHorizon + 1];
        private readonly Vector2[] awayTrail = new Vector2[MaxHorizon + 1];
        private readonly Vector2[] trialTrail = new Vector2[MaxHorizon + 1];
        private int noProgressDecisions;
        private int horizon = MinHorizon;

#if DEBUG
        private static int stepsThisTick, worstStepsPerTick;
        internal static int WorstStepsPerTick => worstStepsPerTick;
        internal static void BeginTick() { stepsThisTick = 0; }
        internal static int EndTick() { if (stepsThisTick > worstStepsPerTick) worstStepsPerTick = stepsThisTick; return stepsThisTick; }
        // 断言里按场景重置，避免把别的场景的峰值算进来。
        internal static void ResetWorst() { worstStepsPerTick = 0; }
#endif

        internal int NoProgressDecisions => noProgressDecisions;

        // 按程序第 frame 帧的按键。跳的按下沿：前 ReleasePrefix 帧必须不按跳，原版才肯起跳。
        internal static CompanionMotionInput InputAt(in Program program, int frame) =>
            InputFor(program.Kind, program.Direction, program.JumpHold, program.ReleasePrefix, frame);

        private static CompanionMotionInput InputFor(Kind kind, int direction, int jumpHold, int release, int frame)
        {
            bool left = direction < 0, right = direction > 0;
            switch (kind)
            {
                case Kind.Stand:
                    return new CompanionMotionInput(false, false, false, false, false);
                case Kind.Walk:
                    return new CompanionMotionInput(left, right, false, false, false);
                case Kind.Drop:
                    // 穿平台：只按"下"，不按方向。落地就停，落地之后朝哪走由下一个目标决定；
                    // 带着方向落下去再一路跑开，会把"下去"这个动作的落点算到几百像素外去。
                    return new CompanionMotionInput(false, false, false, true, false);
                default:
                    bool jump = frame >= release && frame < release + jumpHold;
                    return new CompanionMotionInput(left, right, jump, false, false);
            }
        }

        // 选一个程序。feet 是身体脚点，goal 是这一步要去的脚点。
        // desired 与调用方同一份到达判定：推演里"到了就停"，否则长窗口会把走过头的走法判成更差。
        // allowRetreat：路线已经给了子目标时不要"认准退开"——路线自己会放弃，退开只会把身体带离它。
        internal bool Choose(Player body, CompanionMobilitySnapshot mobility, Vector2 feet, Vector2 goal,
            bool supported, NavigationAcceptance desired, bool allowRetreat, out Program program)
        {
            var parameters = CompanionMotionBody.Capture(body);
            var start = new CompanionMotionState
            {
                Position = body.position,
                Velocity = body.velocity,
                StairFall = body.stairFall,
                ReleaseJump = body.releaseJump,
                Jump = body.jump,
            };
            // 起跳要求上一帧没按跳：原版 releaseJump 就是上一帧的判定结果。
            int release = start.ReleaseJump ? 0 : 1;
            // 窗口必须够一次起跳落地，否则跳永远"还悬在空中"而被罚。
            // 按身体当前重力与起跳速度算：真实世界约四十帧，低重力世界更长。
            float gravity = Math.Max(0.02f, Math.Abs(body.gravity));
            horizon = (int)Math.Ceiling(2f * Player.jumpSpeed / gravity) + 16;
            if (horizon < MinHorizon) horizon = MinHorizon;
            if (horizon > MaxHorizon) horizon = MaxHorizon;
            int direction = Math.Abs(goal.X - feet.X) > 2f ? Math.Sign(goal.X - feet.X) : 0;
            float startCost = DistanceCost(feet, goal);

            Program best = default;
            float bestCost = float.MaxValue;
            bool any = false;

            // 走：朝目标与反方向各一条；目标在正上/正下方时两个方向都试，避免原地不动。
            int toward = direction != 0 ? direction : 1;
            Consider(Kind.Walk, toward, 0, release, body, mobility, parameters, start, feet, goal, desired, startCost, ref best, ref bestCost, ref any, ownTrail);
            // 反方向这条单独留着：连续没进展时要"认准就走"，不能每轮回头再比一次。
            Program away = default;
            float awayCost = float.MaxValue;
            bool awayAny = false;
            Consider(Kind.Walk, -toward, 0, release, body, mobility, parameters, start, feet, goal, desired, startCost, ref away, ref awayCost, ref awayAny, awayTrail);
            if (awayAny && awayCost < bestCost) { best = away; bestCost = awayCost; any = true; }

            // 跳与穿平台只在需要时推演：走没进展、目标在上方，或目标在下方（可能需要穿平台）。
            float rise = (feet.Y - goal.Y) * body.gravDir;
            bool needExpensive = !any || bestCost >= startCost - ProgressEpsilon || rise > 16f || rise < -16f;
            if (needExpensive && supported)
            {
                int fullHold = start.Jump > 0 ? 0 : Player.jumpHeight;
                if (CompanionFallSafety.CanJump(body, mobility, toward))
                    Consider(Kind.JumpFull, toward, fullHold, release, body, mobility, parameters, start, feet, goal, desired, startCost, ref best, ref bestCost, ref any, ownTrail);
                if (CompanionFallSafety.CanJump(body, mobility, toward))
                    Consider(Kind.JumpShort, toward, 1, release, body, mobility, parameters, start, feet, goal, desired, startCost, ref best, ref bestCost, ref any, ownTrail);
                if (CompanionFallSafety.CanJump(body, mobility, -toward))
                    Consider(Kind.JumpFull, -toward, fullHold, release, body, mobility, parameters, start, feet, goal, desired, startCost, ref best, ref bestCost, ref any, ownTrail);
                bool canDropShape = CompanionTerrain.TryDropThrough(body, out _);
                bool canDropSafe = canDropShape && CompanionFallSafety.CanDropThrough(body, mobility);
                if (canDropSafe)
                    Consider(Kind.Drop, 0, 0, release, body, mobility, parameters, start, feet, goal, desired, startCost, ref best, ref bestCost, ref any, ownTrail);
            }

            if (!any)
            {
                // 所有候选都被否掉：要么每一步都会摔死，要么推演需要本模型不覆盖的高速分片。
                // 这时站着比送死好；连续没进展会唤醒路线搜索去给一个子目标。
                program = new Program
                {
                    Kind = Kind.Stand,
                    Direction = 0,
                    JumpHold = 0,
                    ReleasePrefix = release,
                    Length = horizon,
                    Goal = goal,
                    Predicted = null,
                    Landed = false,
                };
                noProgressDecisions++;
                return false;
            }

            noProgressDecisions = bestCost >= startCost - ProgressEpsilon ? noProgressDecisions + 1 : 0;
            // 认准就走：连续没进展时不再每轮回头比较，认准"退开"走完整个窗口。
            // 计数不清零，路线层仍会继续尝试给一个子目标。
            if (noProgressDecisions >= 2 && awayAny && allowRetreat)
            {
                program = away;
                return true;
            }
            program = best;
            return true;
        }

        private void Consider(Kind kind, int direction, int jumpHold, int release,
            Player body, CompanionMobilitySnapshot mobility, in CompanionMotionBody parameters, in CompanionMotionState start,
            Vector2 feet, Vector2 goal, NavigationAcceptance desired, float startCost, ref Program best, ref float bestCost, ref bool any,
            Vector2[] trail)
        {
            var state = start;
            int frames = 0;
            bool leftSupport = false, rejected = false, grounded = true, arrived = false;
            Vector2 leftAt = state.Position;
            trialTrail[0] = state.Position;
            while (frames < horizon)
            {
                var input = InputFor(kind, direction, jumpHold, release, frames);
                if (!CompanionMotionForecast.Step(parameters, input, ref state, out bool substepped, out grounded)) { rejected = true; break; }
#if DEBUG
                stepsThisTick++;
#endif
                frames++;
                trialTrail[frames] = state.Position;
                if (!grounded && !leftSupport) { leftSupport = true; leftAt = state.Position; }
                // 推演里到了就停：调用方到了会停，走过头不该被算成更差。
                // 必须落地才算到：空中路过目标不算，否则跳会为了"路过"拿到到达奖励。
                if (grounded && desired.Near(feet + (state.Position - start.Position), goal))
                {
                    arrived = true;
                    break;
                }
                // 穿平台：落地就算这个动作做完，按落点评分。
                if (kind == Kind.Drop && leftSupport && grounded) break;
            }
            if (rejected) return;
            bool rescue = CompanionFallSafety.HasAerialRescue(body, mobility);
            // 起跳的落点已由 CanJump 判定过；这里只管走出边缘与穿平台之后的落点。
            if (leftSupport && (kind == Kind.Walk || kind == Kind.Stand) && !rescue &&
                !CompanionFallSafety.CanWalkOff(body, mobility, leftAt)) return;

            Vector2 endFeet = feet + (state.Position - start.Position);
            float cost = DistanceCost(endFeet, goal);
            if (arrived)
            {
                // 到了就是最好的结果，不再罚"没进展"或"原地不动"。
                cost -= ArrivedBonus;
            }
            else
            {
                if (!grounded) cost += AirbornePenalty;
                if (cost >= startCost - ProgressEpsilon) cost += NoProgressPenalty;
                // 顶着墙原地不动就是愣住：位移几乎为零的候选重罚，让"退开一步"赢过它。
                if (Vector2.Distance(state.Position, start.Position) < StuckMovement) cost += StuckPenalty;
            }
            if (cost >= bestCost) return;

            bestCost = cost;
            any = true;
            // 偏差判断沿用原来的共用缓冲（已验证的行为本步不动）；路径线要的是"这条程序自己的推演"，
            // 所以另外抄一份到本候选专属的缓冲。
            Array.Copy(trialTrail, bestTrail, frames + 1);
            Array.Copy(trialTrail, trail, frames + 1);
            best = new Program
            {
                Kind = kind,
                Direction = direction,
                JumpHold = jumpHold,
                ReleasePrefix = release,
                Length = frames,
                Goal = goal,
                Predicted = bestTrail,
                Trail = trail,
                Landed = grounded,
            };
        }

        private static float DistanceCost(Vector2 feet, Vector2 goal) =>
            Math.Abs(goal.X - feet.X) + VerticalWeight * Math.Abs(goal.Y - feet.Y);
    }
}
