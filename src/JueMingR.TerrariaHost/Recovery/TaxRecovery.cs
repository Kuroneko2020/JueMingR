using System;
using Terraria;
using Terraria.IO;
using System.Collections.Generic;
using JueMingR.TerrariaHost.Onboarding;
using JueMingR.TerrariaHost.Npcs;

namespace JueMingR.TerrariaHost.Recovery
{
    // Only unresolved native side effects survive the session. A character's
    // save path is stable across Rename. Track verified cloud moves separately.
    // No file reads, player edits, names or raw paths enter these receipts.
    internal sealed class UnsettledService
    {
        private readonly Dictionary<string, TimeSpan> balances = new Dictionary<string, TimeSpan>();
        private PlayerFileData current;
        private string path, key;
        private bool cloud;
        private WeakReference<Player> unbound;
        private bool maySettle;

        internal bool Any => balances.Count!=0 || unbound!=null;
        internal void Detach() { current=null;path=key=null; }

        internal bool Bind(Player p, out bool pending)
        {
            pending=false;
            var file=Main.ActivePlayerFileData;
            if(p==null || !ReferenceEquals(p,file?.Player))return false;
            // Runtime admission already identified this live client. Native
            // settlement belongs to the local file, independent of the socket.
            string origin=file.Path;
            bool remote=file.IsCloudSave;
            if(string.IsNullOrEmpty(origin) || origin.Length>32768)
            {
                current=file;key=path=null;
                pending=unbound!=null && unbound.TryGetTarget(out var prior) && ReferenceEquals(p,prior);
                maySettle=pending;
                return pending || !Any;
            }
            if(!ReferenceEquals(file,current) || origin!=path || remote!=cloud)
            {
                key=CharacterIdentity.Key(origin,remote);
                current=file;path=origin;cloud=remote;
            }
            if(unbound!=null)
            {
                if(!unbound.TryGetTarget(out var prior) || !ReferenceEquals(p,prior))return false;
                balances[key]=file.GetPlayTime();unbound=null;
            }
            // A shorter elapsed time can also be a rollback. It cannot grant
            // a retry or settle a previous occupant's receipt on its own.
            pending=balances.TryGetValue(key,out var elapsed);
            maySettle=!pending || file.GetPlayTime()>=elapsed;
            return true;
        }

        internal void Remember()
        {
            maySettle=true;
            if(key!=null)balances[key]=current.GetPlayTime();
            else unbound=new WeakReference<Player>(current.Player);
        }

        internal void Settle()
        {
            if(!maySettle)return;
            if(key!=null)balances.Remove(key);
            else unbound=null;
        }

        internal void CopyStatus(string from,string to)
        {
            if(from==null || to==null || from==to)return;
            // Successful replacement gives the target the source's actual
            // status, including no pending service. A failed delete is a copy.
            if(balances.TryGetValue(from,out var elapsed))balances[to]=elapsed;
            else balances.Remove(to);
            if(key==to || key==from)Detach();
        }

        // Only a successful native creation may supersede the old occupant.
        // A fresh Player object or a shorter reported play time is also
        // possible on a load/rollback and does not retire this receipt.
        internal void Replaced(string createdKey)
        {
            if(createdKey!=null && balances.Remove(createdKey) && key==createdKey)Detach();
        }
    }

    internal sealed class TaxRecovery
    {
        private readonly HostRecovery host;
        internal readonly NearbyServiceTarget Target;
        internal readonly UnsettledService Receipts=new UnsettledService();
        private bool unconfirmed,refused;
#if DEBUG
        internal long NativeCalls;
        internal Exception LastFailure;
#endif
        internal TaxRecovery(HostRecovery host,NativeNpcObservation npcs){this.host=host;Target=new NearbyServiceTarget(npcs,441,()=>host.CanMouseInterface?.Invoke()??!host.Input.IsFocused);}
        internal void Reset(){Receipts.Detach();unconfirmed=refused=false;Target.Reset();}
        internal void ObserveSettlement()
        {
            // The unknown cycle belongs to the player's tax balance, not an
            // NPC. Growth, another collector and toggles cannot settle it.
            var p=host.Player;
            if(Receipts.Any && p!=null && p.taxMoney==0 && Receipts.Bind(p,out unconfirmed) && unconfirmed)
            {Receipts.Settle();unconfirmed=false;}
        }
        internal void Update(Player p,ulong tick)
        {
            if(p.taxMoney<=0 || !Receipts.Bind(p,out unconfirmed) || unconfirmed)return;
            if(refused){if(Target.Valid(p))return;refused=false;}
            if(Target.Find(p,tick)==null || !host.Admit(p))return;
            bool started=false;
            try
            {
                if(!host.Dialog.Open(p,Target) || !host.Dialog.Owns || !Target.Valid(p) || p.taxMoney<=0)return;
                // Vanilla requests world items, then clears taxMoney. There is
                // no request-specific server ACK, and pickup is a later action.
                if(!Receipts.Bind(p,out unconfirmed) || unconfirmed)return;
                Receipts.Remember();
                started=true;
#if DEBUG
                NativeCalls++;
#endif
                Main.NPCChatText_DoTaxCollector();
                if(p.taxMoney==0){Receipts.Settle();host.Dialog.Success();}else unconfirmed=true;
            }
            catch(Exception error)
            {
#if DEBUG
                LastFailure=error;
#endif
                // A failure after vanilla cleared this balance still observes
                // settlement now; later tax growth must not hide that boundary.
                if(started){unconfirmed=p.taxMoney!=0;if(!unconfirmed)Receipts.Settle();}else refused=true;
                host.Items.BusinessReport?.Report("recovery","tax",error,!started?"dialog-failed":unconfirmed?"drop-unconfirmed":"balance-cleared");
                host.Report(started && !unconfirmed?"税款已清零，对话中断。请查看掉落的钱币。":started?"收税结果未确认，保留原版对话；本次税款不会重复领取。":"税收官对话未完成，已停止重复打开。");
            }
        }
    }
}
