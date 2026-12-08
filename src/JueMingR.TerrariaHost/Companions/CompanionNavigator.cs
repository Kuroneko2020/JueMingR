using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 移动决策层的空壳：只保留宿主与任务/聊天/钓鱼层的调用面，不产生任何移动输入。
    internal sealed class CompanionNavigator
    {
        private bool supported;

        internal bool PylonConfirmed => false;
        internal int PylonCandidates => 0;
        internal bool ActionCommitted => false;
        internal NavigationQueryStatus QueryStatus => NavigationQueryStatus.Idle;
        internal bool Supported => supported;
        internal bool TemporaryControl => false;
        internal Point? AwaitingCell => null;
        internal Point? AwaitingRouteCell => null;
        internal bool HasBoundedFollowWait => false;

        internal bool TemporaryStandpointFailed(Vector2 feet) => false;
        internal CompanionNavigationProgress ReadTaskProgress(Vector2 feetGoal) => default;
        internal bool TaskArrived(Player body, Vector2 goal) => false;
        internal Vector2 DeliveredTravelAxis(CompanionMovementDelivery delivery, Vector2 feet) => Vector2.Zero;
        internal bool WithinOwnerFollowBand(Player body) => false;
        internal bool NeedsPlanning(Player body, CompanionMobilityState native) => false;
        internal bool HasTaskPylonReceipt(Guid job, Point? source, Point? destination) => false;
        internal bool HasTaskPylonPending(Guid job, CompanionMobilityState native) => false;
        internal void CarryPylonReceipt(Guid previousJob, Guid nextJob) { }
        internal void ResetPosition() { }
        internal void IntentChanged(CompanionMobilityState native) { }
        internal bool ObserveOwnerTrail(CompanionOwnerTrail trail, CompanionMobilityState native) => false;
        internal void OfferTemporaryControl(Vector2? feet, float spacing) { }
        internal void RecordDelivery(CompanionMovementDelivery delivery) { }
        internal void Observe(Player body, CompanionMobilityState native) => supported = CompanionNativeContact.ObservedSupport(body);

        internal CompanionMobilityFrame Decide(Player body, CompanionMobilityState native, Vector2 feetGoal, Vector2 targetVelocity,
            NavigationAcceptance desired, bool emergency, int threatDirection, bool ownerInAir, bool contactKnown,
            CompanionTravelMethod method, Point? source, Point? destination, Guid job, bool hasTravel, Point? missingSupportCell) =>
            new CompanionMobilityFrame
            {
                ActionId = 0,
                Move = 0,
                Vertical = 0,
                Dash = 0,
                Jump = false,
                Drop = false,
                EmergencyHand = false,
                TemporaryGoal = false,
                Activation = CompanionMovementActivation.None,
                WorldX = 0f,
                WorldY = 0f,
                PylonSource = null,
                ItemSlot = 0,
                Sequence = 0,
                MountTypePlusOne = 0,
                DoorPass = 0,
                DoorFamily = CompanionDoorFamily.None,
                Status = "停留"
            };
    }
}
