using System;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using JueMingR.TerrariaHost.Npcs;

namespace JueMingR.TerrariaHost.Recovery
{
    internal sealed class NurseRecovery
    {
        private readonly HostRecovery host;
        internal readonly NearbyServiceTarget Target;
        private readonly ShopHelper pricing=new ShopHelper();
        private readonly NursePayment payment;
        private ulong next;
        private long token,settingsRevision;
        internal readonly UnsettledService Receipts=new UnsettledService();
        private bool unsettledNeed,refused,zeroPrice,paid;
        private int expectedCost,payCalls;
        internal bool Executing {get;private set;}
#if DEBUG
        internal long Quotes,NativeCalls;
        internal Exception LastFailure;
#endif
        internal NurseRecovery(HostRecovery host,NativeNpcObservation npcs){this.host=host;Target=new NearbyServiceTarget(npcs,18,()=>host.CanMouseInterface?.Invoke()??!host.Input.IsFocused);payment=new NursePayment(host);}
        internal void Reset(){Receipts.Detach();unsettledNeed=refused=zeroPrice=false;next=0;Target.Reset();}
        internal void Rearm(){refused=zeroPrice=false;next=0;}
        internal static bool Need(Player p)
        {if(p.statLife<p.statLifeMax2)return true;for(int i=0;i<Player.maxBuffs;i++){int b=p.buffType[i];if(b>0 && b<BuffID.Count && p.buffTime[i]>60 && Main.debuff[b] && !BuffID.Sets.NurseCannotRemoveDebuff[b])return true;}return false;}
        internal void ObserveRecovery()
        {
            // A manual treatment can finish while its dialog still excludes
            // new automation, even when the service is turned off. Only an
            // outstanding receipt warrants this check, never an in-flight heal.
            if(!Receipts.Any || Executing)return;
            Player p=host.Player;
            if(Receipts.Bind(p,out unsettledNeed) && unsettledNeed && !Need(p))
            {Receipts.Settle();unsettledNeed=false;}
        }
        internal void Update(Player p,ulong tick)
        {
            // Closing the dialog or editing settings cannot charge for the
            // same need twice. A later need is independent after recovery.
            if(!Need(p)){ObserveRecovery();return;}
            if(Receipts.Any && !Receipts.Bind(p,out unsettledNeed))return;
            if(unsettledNeed)return;
            if(refused){if(!Target.Valid(p))refused=false;else return;}
            if(tick<next)return;next=tick+60;
            NPC target=Target.Find(p,tick);if(target==null)return;
            int cost;long funds;
            try
            {
                var quote=pricing.GetShoppingSettings(p,target);var previous=p.currentShoppingSettings;long dialogVersion=host.Dialog.Changes;
                try{p.currentShoppingSettings=quote;cost=Main.GetNurseHealCost();}
                finally{if(dialogVersion==host.Dialog.Changes && p.currentShoppingSettings.Equals(quote))p.currentShoppingSettings=previous;}
#if DEBUG
                Quotes++;
#endif
                if(cost<0 || !payment.Balance(p,out funds)){refused=true;host.Report("护士费用或余额无法确认，未执行治疗。");return;}
            }
            catch{refused=true;host.Report("护士费用无法确认，未执行治疗。");return;}
            if(cost>funds || zeroPrice && cost==0)return;
            if(!host.Admit(p) || !Target.Valid(p) || !Need(p))return;
            if(!Receipts.Bind(p,out unsettledNeed) || unsettledNeed)return;
            bool lease=cost>0;long generation=host.Runtime.Generation,current=++token;
            if(lease && (!payment.Capture(p) || !host.Items.Ownership.TryBeginRecovery(generation,payment.Slots,current)))return;
            bool callStarted=false,completed=false,debitObserved=false;paid=false;payCalls=0;settingsRevision=host.Services.Revision;
            try
            {
                if(!host.Dialog.Open(p,Target) || !host.Dialog.Owns || !Target.Valid(p) || !Need(p) || lease && !payment.Unchanged(p))return;
                expectedCost=Main.GetNurseHealCost();
                if(expectedCost<0 || !payment.Balance(p,out funds) || funds<expectedCost || expectedCost>0 && !lease)return;
                Executing=true;callStarted=true;
#if DEBUG
                NativeCalls++;
#endif
                try{Main.NPCChatText_DoNurseHeal(expectedCost);}
                finally
                {
                    // A throw can follow either the debit or the entire
                    // treatment. Read the raw balance and actual need even
                    // when the native call did not return normally.
                    if(expectedCost==0)zeroPrice=true;
                    else
                    {
                        unsettledNeed=true;
                        if(generation==host.Runtime.Generation && ReferenceEquals(p,host.Player) && payment.Balance(p,out long after))
                        {
                            debitObserved=payCalls==1 && funds-after==expectedCost;
                            completed=debitObserved && !Need(p);
                            if(completed)unsettledNeed=false;
                            else if(!paid && funds==after){refused=true;unsettledNeed=false;}
                        }
                    }
                }
                if(completed)host.Dialog.Success();
            }
            catch(Exception error)
            {
#if DEBUG
                LastFailure=error;
#endif
                host.Items.BusinessReport?.Report("recovery","nurse",error,completed?"treated":debitObserved?"paid-not-treated":unsettledNeed?"debit-unconfirmed":"not-paid");
                if(!callStarted)refused=true;
                if(!unsettledNeed)host.Report(completed?"护士已收费并完成治疗，对话中断。":"护士服务中断，请查看原版对话。");
            }
            finally
            {
                Executing=false;
                if(lease)host.Items.Ownership.EndRecovery(generation,payment.Slots,current);
                if(unsettledNeed)Receipts.Remember();
                if(unsettledNeed)host.Report(debitObserved
                    ?"护士已收费，治疗未完成。请手动处理，恢复后可再次自动治疗。"
                    :"护士扣款或治疗结果未确认。请先核对，恢复后可再次自动治疗。");
                host.Items.World.InvalidateObservation();
            }
        }
        internal bool BeforePayment(Player p,long cost,int currency)
        {
            // Opening/quoting may re-enter other hooks. Only the still-owned
            // target and unchanged physical accounts may reach the debit.
            return ReferenceEquals(p,host.Player) && host.Dialog.Owns && Target.Valid(p) && Need(p) &&
                host.Services.Ready && host.Services.Revision==settingsRevision && host.Services.Value.Nurse &&
                host.Input.CanRunAutomaticActions && !Main.gamePaused && !Main.mapFullscreen && !Main.ServerSideCharacter &&
                !p.dead && !p.CCed && !p.noItems && !p.HasLockedInventory() && !Main.LocalPlayerHasPendingInventoryActions() &&
                payment.Unchanged(p) && currency==-1 && cost==expectedCost && ++payCalls==1;
        }
        internal void Paid(bool success){paid=success;}
    }
}
