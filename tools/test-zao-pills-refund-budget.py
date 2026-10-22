#!/usr/bin/env python3
"""Run production refund scheduling, native-order doubles and real journal/snapshot I/O.

This checks operation bounds and item/receipt conservation. It does not measure
Rust native inventory callbacks, Carbon scheduling, actual disk tail latency or
client behavior. The per-item durable write remains synchronous and unpreemptible.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def module(name, file):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(file))
    value = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(value)
    return value


TESTS = r'''
 private static ZaoPills Load(){var p=new ZaoPills();p.InitRespawn();p.Activate();return p;}
 private static ZaoPills Case(string root,string name){AppDomain.CurrentDomain.SetData(RespawnRefundHandoff,null);AppDomain.CurrentDomain.SetData(RespawnRefundReview,null);Interface.Oxide.DataDirectory=System.IO.Path.Combine(root,name);System.IO.Directory.CreateDirectory(Interface.Oxide.DataDirectory);Item.All.Clear();BasePlayer.All.Clear();BasePlayer.Finds=0;BasePlayer.FindIds.Clear();BasePlayer.FindDelay=0;BasePlayer.FailFind=0;Item.Moves=0;Item.ThrowAfterMove=false;var p=Load();p.respawnStore.Wipe=p.CurrentWipe;Check(p.WriteRespawnState(force:true),"real initial snapshot succeeds");return p;}
 private string FilePath=>System.IO.Path.Combine(Interface.Oxide.DataDirectory,RespawnStatePath+".json");
 private string JournalPath=>System.IO.Path.ChangeExtension(FilePath,".journal");
 private static RespawnReceipt Receipt(Item item,string state="refunding")=>new RespawnReceipt{State=state,ItemUid=item.uid.ToString(),LifeId="2026-10-22T12:34:56Z",ItemId=SodiumId};
 private static BasePlayer Player(ulong id){var player=new BasePlayer{userID=id};BasePlayer.All.Remove(1);BasePlayer.All[id]=player;return player;}
 private static Item Pending(ZaoPills p,ulong id){var item=new Item();p.respawnStore.Players[id]=Receipt(item);p.respawnEscrow[id]=item;p.TrackRespawnRefund(id);return item;}
 private static int Pass(ZaoPills p){int before=BasePlayer.Finds;p.RetryRespawnRefunds();int calls=BasePlayer.Finds-before;if(calls>16)throw new Exception("one timer pass exceeded 16 player lookups");return calls;}
 public static void Main(string[]args){string root=args[0];var p=Case(root,"scale");
 for(ulong id=1;id<=100000;id++)p.respawnStore.Players[id]=new RespawnReceipt{State=id%2==0?"done":"review",ItemUid=(id+9000000).ToString(),LifeId="old-life",ItemId=SodiumId};
 p.WriteRespawnState(force:true);p.RecoverRespawnState();Check(p.respawnRefunds.Count==0&&BasePlayer.Finds==0,"100000 terminal receipts create no retry work or player lookups");
 var exact=new Dictionary<ulong,Item>();for(ulong id=200001;id<=200512;id++){exact[id]=Pending(p,id);if(id>200032){var player=Player(id);player.inventory.containerMain.Reject=id<=200064;player.inventory.containerBelt.Reject=id<=200064;}}
 p.WriteRespawnState(force:true);var snapshot=System.IO.File.ReadAllBytes(p.FilePath);p.StopRespawn();p=Load();p.RecoverRespawnState();Check(p.respawnRefunds.Count==512&&p.respawnRefundNodes.Count==512,"cold exact-UID recovery builds one retry node per pending refund");
 for(int duplicate=0;duplicate<100;duplicate++)p.TrackRespawnRefund(200001);Check(p.respawnRefundNodes.Count==512,"repeated pending index updates cannot multiply nodes");
 BasePlayer.Finds=0;int moves=Item.Moves;Pass(p);Check(Item.Moves==moves&&p.respawnRefunds.Count==512,"offline head stays pending without inventory calls");
 int turns=0;while(p.respawnRefunds.Count>64&&turns++<2000)Pass(p);
 Check(p.respawnRefunds.Count==64&&p.respawnRefundNodes.Count==64,"offline/full players rotate without starving all 448 deliverable refunds");
 Check(exact.Where(pair=>pair.Key>200064).All(pair=>pair.Value.parent!=null&&ReferenceEquals(pair.Value,BasePlayer.All[pair.Key].inventory.containerMain.Items.Single())),"all completed refunds return their original exact UID once");
 Check(p.respawnJournal.Sequence==448&&p.respawnJournal.Bytes<262144&&System.IO.File.ReadAllBytes(p.FilePath).SequenceEqual(snapshot),"448 completions append bounded current-player deltas beside unchanged 100000-row snapshot");
 BasePlayer.FindDelay=4;Check(Pass(p)==1,"elapsed budget includes player lookup and stops before a second unpreemptible item");BasePlayer.FindDelay=0;
 var offlineIds=p.respawnRefunds.ToArray();foreach(ulong id in offlineIds){var player=BasePlayer.All.TryGetValue(id,out var present)?present:Player(id);player.inventory.containerMain.Reject=false;player.inventory.containerBelt.Reject=false;}
 for(turns=0;p.respawnRefunds.Count>0&&turns++<1000;)Pass(p);
 Check(p.respawnRefunds.Count==0&&p.respawnRefundNodes.Count==0&&exact.Values.All(item=>item.parent!=null)&&Item.All.Count==512,"eventual offline/full release preserves all 512 original pills and empties indexes");
 int finds=BasePlayer.Finds;long sequence=p.respawnJournal.Sequence;for(int tick=0;tick<1000;tick++)p.RetryRespawnRefunds();Check(BasePlayer.Finds==finds&&p.respawnJournal.Sequence==sequence,"idle retry beside full historical ledger performs zero lookup or persistence");
 var cold=Load();cold.RecoverRespawnState();Check(!cold.respawnLoadFailed&&cold.respawnStore.Players.Count==100512&&cold.respawnStore.Players.Values.All(r=>r.State=="done"||r.State=="review")&&cold.respawnRefunds.Count==0,"cold replay preserves history and terminal completion without regrant");
 Check(cold.respawnStore.Players[200512].LifeId=="2026-10-22T12:34:56Z","date-shaped life identifier survives real journal/snapshot roundtrip");
 p=Case(root,"failure");var first=Player(21);var second=Player(22);var one=Pending(p,21);var two=Pending(p,22);p.WriteRespawnState(force:true);p.StopRespawn();p=Load();p.RecoverRespawnState();BasePlayer.Finds=0;
 using(var locked=new System.IO.FileStream(p.JournalPath,System.IO.FileMode.OpenOrCreate,System.IO.FileAccess.ReadWrite,System.IO.FileShare.None)){
  Check(Pass(p)==1&&p.respawnStorageFailed&&one.parent==first.inventory.containerMain&&two.parent==null,"actual completion append failure stops the current pass before a second refund");
  p.RespawnPlayerConnected(second);p.RefundRespawnItem(second,null,-1,false);Pass(p);Check(two.parent==null&&p.respawnRefunds.Count==1,"connection/direct/timer retries cannot grant another item after storage failure");
 }
 p.StopRespawn();cold=Load();cold.RecoverRespawnState();Check(cold.respawnStore.Players[21].State=="done"&&cold.respawnStore.Players[22].State=="refunding"&&cold.respawnRefunds.Count==1,"real reload classifies already-returned exact UID and retains unpaid refund");Pass(cold);Pass(cold);Check(Item.All.Count==2&&one.parent==first.inventory.containerMain&&two.parent==second.inventory.containerMain&&cold.respawnRefunds.Count==0,"recovery returns only the second original item and never creates replacements");
 p=Case(root,"cancel");var actor=Player(31);var medicine=new Item();Attach(medicine,actor.inventory.containerMain);actor.Cancel=true;actor.BeforeDeath=()=>{actor.inventory.containerMain.Reject=true;actor.inventory.containerBelt.Reject=true;};
 Check(!p.TryConsumeRespawn(medicine,actor)&&!actor.Dead&&p.respawnRefunds.Count==1&&p.respawnEscrow[31]==medicine,"cancelled native death journals exact detached refund when both bags reject it");
 sequence=p.respawnJournal.Sequence;Pass(p);Check(p.respawnJournal.Sequence==sequence&&medicine.parent==null,"unsuccessful full-bag retry does not append unchanged state");p.StopRespawn();Check(p.respawnRefunds.Count==0&&medicine.parent==null&&!medicine.Removed,"unload clears scheduling while retaining actual detached item for recovery");
 cold=Load();cold.RecoverRespawnState();actor.inventory.containerMain.Reject=false;Pass(cold);cold.RespawnPlayerConnected(actor);Check(cold.Count(actor)==1&&ReferenceEquals(actor.inventory.containerMain.Items.Single(),medicine)&&cold.respawnRefunds.Count==0,"normal reload and repeat callbacks return cancelled-death pill once");
 p=Case(root,"native-error");first=Player(41);second=Player(42);one=Pending(p,41);two=Pending(p,42);p.WriteRespawnState(force:true);p.StopRespawn();p=Load();p.RecoverRespawnState();BasePlayer.FailFind=41;Pass(p);BasePlayer.FailFind=0;
 for(turns=0;p.respawnRefunds.Count>0&&turns++<50;)Pass(p);Check(one.parent!=null&&two.parent!=null,"throwing native lookup rotates before retry and cannot starve tail");
 p=Case(root,"post-move-error");first=Player(51);one=Pending(p,51);p.WriteRespawnState(force:true);p.StopRespawn();p=Load();p.RecoverRespawnState();Item.ThrowAfterMove=true;Pass(p);Check(one.parent!=null&&p.respawnRefunds.Count==1,"native callback exception after attaching preserves pending receipt and exact item");Pass(p);Check(p.respawnRefunds.Count==0&&first.inventory.containerMain.Items.Count==1&&p.respawnStore.Players[51].State=="done","next pass recognizes already attached exact item without duplicate move");
 p=Case(root,"reset");first=Player(61);one=Pending(p,61);p.WriteRespawnState(force:true);p.StopRespawn();p=Load();p.RecoverRespawnState();p.ResetRespawnState();Check(one.Removed&&p.respawnRefunds.Count==0&&p.respawnRefundNodes.Count==0&&p.respawnEscrow.Count==0,"explicit wipe reset clears actual old detached items and all retry indexes");

 p=Case(root,"handoff-repeat");actor=Player(71);medicine=Pending(p,71);actor.inventory.containerMain.Reject=actor.inventory.containerBelt.Reject=true;p.WriteRespawnState(force:true);p.StopRespawn();
 Check(!ItemManager.GetAllItems().Contains(medicine)&&((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundHandoff)).Length==1,"native-reachable enumeration excludes detached medicine and explicit handoff owns its exact reference");
 cold=Load();cold.RecoverRespawnState();cold.RecoverRespawnState();Check(cold.respawnEscrow[71]==medicine&&cold.respawnRefunds.Count==1,"duplicate recovery takes original escrow once without duplicate retry node");cold.StopRespawn();cold.StopRespawn();
 var third=Load();third.RecoverRespawnState();Check(third.respawnEscrow[71]==medicine&&third.respawnRefunds.Count==1,"second hot reload retains original item through idempotent stop");actor.inventory.containerMain.Reject=false;Pass(third);third.RespawnPlayerConnected(actor);Pass(third);Check(ReferenceEquals(actor.inventory.containerMain.Items.Single(),medicine)&&Item.All.Count==1&&third.respawnRefunds.Count==0,"repeat hot loads and callbacks deliver the same one pill without replacements");
 p=Case(root,"handoff-missing");actor=Player(81);medicine=Pending(p,81);p.WriteRespawnState(force:true);p.StopRespawn();AppDomain.CurrentDomain.SetData(RespawnRefundHandoff,null);cold=Load();cold.RecoverRespawnState();Pass(cold);Check(cold.respawnStore.Players[81].State=="review"&&cold.respawnEscrow.Count==0&&medicine.parent==null&&!medicine.Removed&&Item.All.Count==1,"missing carrier cannot discover or recreate unreachable medicine; receipt enters manual review");
 for(int mismatch=0;mismatch<7;mismatch++){
  p=Case(root,"handoff-mismatch-"+mismatch);actor=Player(91);medicine=Pending(p,91);p.WriteRespawnState(force:true);p.StopRespawn();var carrier=(object[][])AppDomain.CurrentDomain.GetData(RespawnRefundHandoff);var row=carrier[0];
  if(mismatch==0)row[0]="same-seed-new-save";else if(mismatch==1)row[1]=Guid.NewGuid().ToString("N");else if(mismatch==2)row[2]=92UL;else if(mismatch==3)row[3]="99999999";else if(mismatch==4)row[4]="another-life";else if(mismatch==5)row[5]=GlassId;else medicine.amount=2;
  cold=Load();cold.RecoverRespawnState();Pass(cold);var review=(object[][])AppDomain.CurrentDomain.GetData(RespawnRefundReview);Check(cold.respawnEscrow.Count==0&&medicine.parent==null&&!medicine.Removed&&review.Length==1&&ReferenceEquals(((object[])review[0][0])[6],medicine),"map/epoch/owner/UID/life/medicine/amount mismatch cannot refund and preserves original object with metadata");cold.StopRespawn();third=Load();third.RecoverRespawnState();Pass(third);Check(((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundReview)).Length==1&&medicine.parent==null&&Item.All.Count==1,"review carrier survives later loads without automatic grant or duplicate audit rows");
 }

 p=Case(root,"handoff-terminal-receipt");actor=Player(96);medicine=Pending(p,96);p.WriteRespawnState(force:true);p.StopRespawn();p.respawnStore.Players[96].State="done";p.WriteRespawnState(96);cold=Load();cold.RecoverRespawnState();cold.RespawnPlayerConnected(actor);Pass(cold);Check(cold.respawnStore.Players[96].State=="done"&&medicine.parent==null&&!medicine.Removed&&cold.respawnEscrow.Count==0&&((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundReview)).Length==1,"terminal durable receipt rejects refunding carrier without changing completion or destroying original item");
 p=Case(root,"handoff-duplicate-rows");actor=Player(97);medicine=Pending(p,97);p.WriteRespawnState(force:true);p.StopRespawn();var duplicateRow=((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundHandoff))[0];AppDomain.CurrentDomain.SetData(RespawnRefundHandoff,new[]{duplicateRow,(object[])duplicateRow.Clone()});cold=Load();cold.RecoverRespawnState();cold.RecoverRespawnState();Check(cold.respawnEscrow.Count==1&&cold.respawnRefunds.Count==1,"duplicate identity rows claim one original item and one retry node");Pass(cold);Pass(cold);Check(actor.inventory.containerMain.Items.Count==1&&ReferenceEquals(actor.inventory.containerMain.Items.Single(),medicine)&&Item.All.Count==1,"duplicate handoff cannot create or deliver a second pill");
 p=Case(root,"handoff-new-world");actor=Player(101);medicine=Pending(p,101);p.WriteRespawnState(force:true);p.StopRespawn();cold=Load();cold.TestWipe="same-seed-new-created-time";cold.StartRespawn();Check(cold.respawnStore.Wipe==cold.CurrentWipe&&cold.respawnStore.Players.Count==0&&cold.respawnEscrow.Count==0&&medicine.parent==null&&!medicine.Removed&&((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundReview)).Length==1,"same-seed new save rejects previous-world handoff before refund and preserves quarantined item");
 p=Case(root,"handoff-load-failed");actor=Player(111);medicine=Pending(p,111);p.WriteRespawnState(force:true);p.StopRespawn();var validSnapshot=System.IO.File.ReadAllBytes(p.FilePath);var beforeCarrier=AppDomain.CurrentDomain.GetData(RespawnRefundHandoff);System.IO.File.WriteAllText(p.FilePath,"{broken");cold=Load();cold.RestoreRespawnRefundHandoff();cold.StopRespawn();Check(cold.respawnLoadFailed&&ReferenceEquals(((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundHandoff))[0],((object[][])beforeCarrier)[0])&&((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundHandoff)).Length==1&&medicine.parent==null,"failed ledger load/unload leaves original item in carrier and authorizes no delivery");System.IO.File.WriteAllBytes(p.FilePath,validSnapshot);third=Load();third.RecoverRespawnState();Pass(third);Check(third.Count(actor)==1&&ReferenceEquals(actor.inventory.containerMain.Items.Single(),medicine),"corrected ledger reclaims previously untouched carrier exactly once");
 p=Case(root,"handoff-initial-write-failed");actor=Player(121);medicine=new Item();Attach(medicine,actor.inventory.containerMain);actor.inventory.containerMain.Reject=actor.inventory.containerBelt.Reject=true;using(var locked=new System.IO.FileStream(p.JournalPath,System.IO.FileMode.OpenOrCreate,System.IO.FileAccess.ReadWrite,System.IO.FileShare.None)){Check(!p.TryConsumeRespawn(medicine,actor)&&p.respawnStorageFailed&&actor.DeathCalls==0&&medicine.parent==null,"initial real append failure leaves exact original medicine detached when all bags reject");p.StopRespawn();}cold=Load();cold.RecoverRespawnState();Pass(cold);Check(cold.respawnEscrow.Count==0&&medicine.parent==null&&!medicine.Removed&&((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundReview)).Length==1,"missing durable refund receipt after failed intent cannot authorize automatic handoff; original remains for review");

 p=Case(root,"handoff-refund-intent-write-failed");actor=Player(122);medicine=new Item();Attach(medicine,actor.inventory.containerMain);actor.Cancel=true;System.IO.FileStream refundLock=null;actor.BeforeDeath=()=>{actor.inventory.containerMain.Reject=actor.inventory.containerBelt.Reject=true;refundLock=new System.IO.FileStream(p.JournalPath,System.IO.FileMode.OpenOrCreate,System.IO.FileAccess.ReadWrite,System.IO.FileShare.None);};try{Check(!p.TryConsumeRespawn(medicine,actor)&&p.respawnStorageFailed&&!actor.Dead&&medicine.parent==null,"durable charged receipt with failed refunding append leaves original medicine retained without death");}finally{refundLock?.Dispose();}p.StopRespawn();cold=Load();cold.RecoverRespawnState();Pass(cold);Check(cold.respawnStore.Players[122].State=="review"&&cold.respawnEscrow.Count==0&&medicine.parent==null&&!medicine.Removed&&ReferenceEquals(((object[])((object[][])AppDomain.CurrentDomain.GetData(RespawnRefundReview))[0][0])[6],medicine),"charged durable state cannot authorize refunding handoff after append failure; original UID remains in manual review");
 AppDomain.CurrentDomain.SetData(RespawnRefundHandoff,null);AppDomain.CurrentDomain.SetData(RespawnRefundReview,null);
 Console.WriteLine("PASS: "+checks+" production refund budget/real-file/fairness/failure/conservation checks; maximum 16 lookups/pass; game integration pending");}}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    behavior = module('respawn_behavior', 'test-zao-pills-respawn.py')
    helper = module('reward_members', 'test-zao-pills-rewards.py')
    stubs = behavior.STUBS.replace('public static Dictionary<ulong,BasePlayer> All=', 'public static int Finds,FindDelay;public static ulong FailFind;public static List<ulong> FindIds=new List<ulong>();public static Dictionary<ulong,BasePlayer> All=')
    stubs = stubs.replace('public static BasePlayer FindByID(ulong id)=>All.TryGetValue(id,out var p)?p:null;', 'public static BasePlayer FindByID(ulong id){Finds++;FindIds.Add(id);if(FindDelay>0)System.Threading.Thread.Sleep(FindDelay);if(FailFind==id)throw new Exception("native lookup failure");return All.TryGetValue(id,out var p)?p:null;}')
    stubs = stubs.replace('public static List<Item> All=new List<Item>();static ulong Next;', 'public static int Moves;public static bool ThrowAfterMove;public static List<Item> All=new List<Item>();static ulong Next;')
    stubs = stubs.replace('public bool MoveToContainer(ItemContainer target,int position=-1){', 'public bool MoveToContainer(ItemContainer target,int position=-1){Moves++;')
    stubs = stubs.replace('parent=target;target.Items.Add(this);return true;', 'parent=target;target.Items.Add(this);if(ThrowAfterMove){ThrowAfterMove=false;throw new Exception("native callback after attach");}return true;')
    core = (ROOT/'src/zao-pills/ZaoPills.Core.cs').read_text()
    stubs = stubs.replace(helper.member(stubs, 'private void WriteJsonAtomically('), helper.member(core, 'private void WriteJsonAtomically('))
    code = stubs + (ROOT/'src/zao-pills/ZaoPills.Respawn.cs').read_text() + (ROOT/'src/shared/RecordJournal.cs').read_text() + TESTS
    with tempfile.TemporaryDirectory(prefix='zao-refund-budget-') as folder:
        work = Path(folder)
        (work/'Program.cs').write_text(code)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work/'Test.csproj'), '--verbosity', 'quiet', '--', str(work/'data')], check=True)


if __name__ == '__main__':
    main()
