using System;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.Movement;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 离开地面与空中自救的致命判定。本能层与路线搜索共用这一份，避免两套规则。
    internal static class CompanionFallSafety
    {
        // 落点扫掠视野。默认 48 tick 在低重力下连十格落差都扫不到，会被误判成"落点未知"，
        // 所以这里统一加长；扫到落点即停，正常情况开销不变。
        internal const int SweepHorizon = 240;

        internal static SmartFallContact Sweep(Player body, Vector2 position, Vector2 velocity, bool down)
        {
            long reads = 0;
            return SmartFallGeometry.Contact(position, velocity, body.width, body.height, body.gravity,
                body.maxFallSpeed, body.gravDir, down, ref reads, null, SweepHorizon);
        }

        // 走出边缘：落点必须摔不死。
        internal static bool CanWalkOff(Player body, CompanionMobilitySnapshot state, Vector2 from)
        {
            if (HasAerialRescue(body, state)) return true;
            return LandingIsSafe(body, Sweep(body, from, Vector2.Zero, false), from.Y);
        }

        // 穿平台：按着"下"扫掠，平台视为可穿过，落点才是真正的下方。
        internal static bool CanDropThrough(Player body, CompanionMobilitySnapshot state)
        {
            if (HasAerialRescue(body, state)) return true;
            return LandingIsSafe(body, Sweep(body, body.position, Vector2.Zero, true), body.position.Y);
        }

        // 起跳：先按原版起跳速度与重力算出最高点，再从最高点带水平速度向下扫。
        // 直接从地面扫整条弧线时，低重力下弧线会超出扫掠视野而被误判成危险。
        internal static bool CanJump(Player body, CompanionMobilitySnapshot state, int direction)
        {
            if (HasAerialRescue(body, state)) return true;
            float rise = 0f, speed = state.JumpSpeed, gravity = Math.Abs(body.gravity);
            for (int tick = 0; tick < 120 && speed > 0f; tick++)
            {
                rise += speed;
                speed -= gravity;
            }
            var apex = body.position - new Vector2(0f, rise * body.gravDir);
            var velocity = new Vector2(direction * Math.Max(Math.Abs(body.velocity.X), 3f), 0f);
            return LandingIsSafe(body, Sweep(body, apex, velocity, false), apex.Y);
        }

        // 扫不到落点说明落差远超致命阈值，按危险处理。
        internal static bool LandingIsSafe(Player body, SmartFallContact contact, float fromY)
        {
            if (!contact.Found) return false;
            float impact = Math.Min(body.maxFallSpeed, Math.Abs(body.gravity) * contact.Ticks);
            return !SmartFallCapabilities.ProspectiveRisk(body, contact, fromY, impact);
        }

        // Player.Update owns fallStart (top-left tile row), including all
        // native resets. Replanning in midair must keep the accrued drop without
        // resurrecting an older launch after a reset. An ascent can extend it.
        internal static float AirborneOriginY(Player body)
        {
            float origin = body.fallStart * 16f;
            return (body.position.Y - origin) * body.gravDir > 0f ? origin : body.position.Y;
        }

        // 空中：扫不到落点同样按致命处理，否则最深的坠落反而不自救。
        internal static bool FallingIsFatal(Player body)
        {
            var contact = Sweep(body, body.position, body.velocity, false);
            if (!contact.Found) return true;
            float impact = Math.Min(body.maxFallSpeed, body.velocity.Y * body.gravDir + Math.Abs(body.gravity) * contact.Ticks);
            return SmartFallCapabilities.ProspectiveRisk(body, contact, AirborneOriginY(body), impact);
        }

        // 粗路线层用的落差上限（格）：只做粗筛，真正走不走仍由现选层的扫掠判定。
        // 原版结算坠落伤害的阈值是 25 格加额外抗摔（SmartFallDecision.Risk），
        // 这里再留三格余量给起跳、斜坡和半格误差带来的额外落差。
        private const int DropMargin = 3;
        internal const int UnboundedDrop = 48;
        internal static int MaxSafeDropRows(Player body)
        {
            if (SmartFallCapabilities.FallImmune(body)) return UnboundedDrop;
            if (body.stoned) return 2;
            if (body.mount.Active && body.mount.FallDamage <= .001f) return UnboundedDrop;
            int extra = body.extraFall + (body.mount.Active ? body.mount.ExtraFall : 0);
            return Math.Max(2, 25 + extra - DropMargin);
        }

        // 钩爪必须真的能用：被诅咒、禁用物品或被控制时手里有钩爪也放不出去。
        internal static bool HasAerialRescue(Player body, CompanionMobilitySnapshot state)
        {
            if (CanRise(state)) return true;
            if (body.noItems || body.cursed || body.CCed || state.HandBusy) return false;
            var hook = body.QuickGrapple_GetItemToUse();
            return hook != null && !hook.IsAir && state.HookRange > 0f;
        }

        internal static bool CanFly(CompanionMobilitySnapshot state) =>
            state.UnlimitedWings || state.Wings > 0 && state.WingTime > 0f || state.RocketAvailable ||
            state.MountFly || state.MountHover;

        internal static bool CanRise(CompanionMobilitySnapshot state) => CanFly(state) || state.ExtraJumps > 0;

        internal static bool HasFlightGear(CompanionMobilitySnapshot state) =>
            state.Wings > 0 || state.RocketBoots > 0 || state.MountFly || state.MountHover || state.UnlimitedWings;

        // 有飞行道具但飞行时间已耗尽：原版要站在地上并松开跳才回满，
        // 这时继续原地连跳会让它永远恢复不了。
        internal static bool FlightSpent(CompanionMobilitySnapshot state) =>
            HasFlightGear(state) && !CanFly(state) && state.ExtraJumps <= 0;
    }
}
