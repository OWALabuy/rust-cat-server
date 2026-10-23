#!/usr/bin/env python3
"""Run production effect transactions, clocks and journal against real files.

Native consumption/visuals/Harmony use doubles; health patch installation records
the state it sees, proving replay ordering without claiming live patch acceptance.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def module(name, file):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(file))
    result = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(result)
    return result


bags = module('bags', 'test-zao-pills-sleep-bags.py')
helper = module('members', 'test-zao-pills-rewards.py')

EXTRA = r'''
 private int OtherModuleSaves;private void SaveHarvestState(){OtherModuleSaves++;}private void SaveSmokingState(){OtherModuleSaves++;}private bool WriteRespawnState(){OtherModuleSaves++;return true;}private void SaveCatalystState(){OtherModuleSaves++;}
 private RecordJournal effectJournal;
 private Dictionary<ulong,string> effectRenderedRows=new();
 private static ZaoPills effectHost;private Harmony effectHarmony;private bool effectHealthPatchReady,configValid=true;
 private string HealthSaw;private int Reminders,Errors;private const string EffectDataPath="ZaoPills/Effects";
 private void InstallEffectHealthPatches(){effectHealthPatchReady=true;HealthSaw=PlayerEffects(1)?.Values.FirstOrDefault()?.InstanceId;}
 private static void Require(bool yes,string why){if(!yes)throw new InvalidOperationException(why);}
 private string EffectWipeIdentity()=>SaveRestore.WipeId;
 private static int checks;private static void Check(bool yes,string name){if(!yes)throw new Exception(name);checks++;}
 private string FilePath=>Path.Combine(Interface.Oxide.DataDirectory,EffectDataPath+".json");
 private string JournalPath=>Path.ChangeExtension(FilePath,".journal");
 private static ZaoPills Boot(JObject cfg){
  var p=new ZaoPills{package=cfg};p.items=p.Rows("items").ToDictionary(r=>S(r,"item_id"));p.drugs=p.Rows("drugs").ToDictionary(r=>S(r,"drug_id"));
  p.effectsByDrug=p.Rows("drug_effects").GroupBy(r=>S(r,"drug_id")).ToDictionary(g=>g.Key,g=>g.ToList());p.InitEffects();
  if(!p.effectLoadingFailed&&p.effectJournal==null){p.effectStore.WipeIdentity=SaveRestore.WipeId;p.WriteEffectState(force:true);}return p;
 }
 private static ZaoPills Fresh(string root,string name,JObject cfg){
  Interface.Oxide.DataDirectory=Path.Combine(root,name);Directory.CreateDirectory(Interface.Oxide.DataDirectory);
  Time.realtimeSinceStartupAsDouble=0;SaveRestore.WipeId="fixture-wipe";BasePlayer.activePlayerList.Clear();return Boot(cfg);
 }
 private Item Pill(BasePlayer p,string id="deep_breath.q1",int amount=3)=>new Item{Owner=p,Id=id,amount=amount};
 private ActiveDrug Buff(ulong id,double remaining=100){var a=EffectFromDefinition(drugs["deep_breath.q1"]);a.Remaining=remaining;PlayerEffects(id,true)[a.GroupId]=a;return a;}
 public static void Main(string[] args){
  var cfg=JObject.Parse(File.ReadAllText(args[0]));string root=args[1];var p=Fresh(root,"large",cfg);
  for(ulong id=1000;id<101000;id++)p.Buff(id);p.WriteEffectState(force:true);var baseline=File.ReadAllBytes(p.FilePath);int writes=p.writes;
  var player=new BasePlayer();BasePlayer.activePlayerList.Add(player);p.EffectPlayerConnected(player);var pill=p.Pill(player);
  bool durableAtDebit=false;pill.BeforeDebit=()=>{var c=Boot(cfg);durableAtDebit=c.PlayerEffects(1)?["deep_breath"].Remaining==600;};
  Check(p.TryConsumeEffect(pill,player,p.drugs[pill.Id])&&pill.amount==2&&pill.Debited==1&&durableAtDebit,"current effect is replayable before exactly one native item debit");
  // The ordering probe boot checkpoints by design; establish a fresh baseline for the scale assertion.
  p=Boot(cfg);p.EffectPlayerConnected(player);baseline=File.ReadAllBytes(p.FilePath);writes=p.writes;long seq=p.effectJournal.Sequence;
  var same=p.Pill(player);Check(p.TryConsumeEffect(same,player,p.drugs[same.Id])&&same.Debited==1,"same-grade refresh consumes one and creates a new instance");
  Time.realtimeSinceStartupAsDouble=10;player.Dead=true;p.EffectPlayerDied(player);Time.realtimeSinceStartupAsDouble=20;p.EffectPlayerDisconnected(player);
  Check(p.effectJournal.Bytes<8192&&p.writes==writes&&File.ReadAllBytes(p.FilePath).SequenceEqual(baseline)&&p.effectJournal.Sequence==seq+3,"refresh, death and disconnect write only three current-player frames beside 100000 offline players");
  var instance=p.PlayerEffects(1)["deep_breath"].InstanceId;var cold=Boot(cfg);
  Check(!cold.effectLoadingFailed&&cold.effectStore.Players.Count==100001&&cold.PlayerEffects(1)["deep_breath"].Remaining==580&&cold.HealthSaw==instance,"cold replay precedes startup health patch installation and preserves online time");
  Time.realtimeSinceStartupAsDouble=1000;player.Dead=false;cold.EffectPlayerConnected(player);Check(cold.PlayerEffects(1)["deep_breath"].Remaining==580,"offline interval is paused");
  writes=cold.writes;cold.SaveEffectState();cold.SaveEffectState();Check(cold.writes==writes,"idle periodic snapshots do not rewrite unchanged state");
  baseline=File.ReadAllBytes(cold.FilePath);writes=cold.writes;seq=cold.effectJournal.Sequence;
  Time.realtimeSinceStartupAsDouble=1001;cold.OnServerSave();Check(cold.writes==writes&&cold.effectJournal.Sequence==seq+1&&File.ReadAllBytes(cold.FilePath).SequenceEqual(baseline),"online periodic clock appends one actor beside100000 history without whole snapshot");
  Check(Boot(cfg).PlayerEffects(1)["deep_breath"].Remaining==579,"periodic actor clock reaches cold recovery at original save boundary");
  baseline=File.ReadAllBytes(cold.FilePath);writes=cold.writes;seq=cold.effectJournal.Sequence;for(ulong id=200000;id<200065;id++){cold.Buff(id,10000);cold.effectDirtyPlayers.Add(id);}cold.SaveEffectState();Check(cold.effectJournal.Sequence==seq+3&&cold.writes==writes&&File.ReadAllBytes(cold.FilePath).SequenceEqual(baseline),"65 dirty actors use three bounded frames beside100000 offline history");for(int tick=0;tick<2000;tick++)cold.OnServerSave();Check(cold.writes==writes&&cold.effectJournal.Sequence==seq+3,"2000 idle saves leave small effects log and history unchanged");
  seq=cold.effectJournal.Sequence;cold.EndEffect(player,cold.PlayerEffects(1)["deep_breath"]);Check(cold.effectJournal.Sequence==seq+1&&cold.PlayerEffects(1)==null,"last-group cancellation commits one tombstone without a second write");
  Check(Boot(cfg).PlayerEffects(1)==null,"canceled effect cannot resurrect on cold load");
  p=Fresh(root,"priority",cfg);player=new BasePlayer();p.EffectPlayerConnected(player);pill=p.Pill(player,"deep_breath.q4");p.TryConsumeEffect(pill,player,p.drugs[pill.Id]);var original=p.PlayerEffects(1)["deep_breath"];seq=p.effectJournal.Sequence;var lower=p.Pill(player);
  Check(!p.TryConsumeEffect(lower,player,p.drugs[lower.Id])&&lower.amount==3&&p.effectJournal.Sequence==seq&&ReferenceEquals(p.PlayerEffects(1)["deep_breath"],original),"weaker same-group drug neither charges nor appends");
  var life=p.Pill(player,"blue_small.q1");p.TryConsumeEffect(life,player,p.drugs[life.Id]);Check(p.PlayerEffects(1).Count==2&&ReferenceEquals(p.PlayerEffects(1)["deep_breath"],original),"other gameplay groups remain intact");
  p=Fresh(root,"expire",cfg);player=new BasePlayer();p.Buff(1,1);p.effectDirtyPlayers.Add(1);p.WriteEffectState(1);p.EffectPlayerConnected(player);Time.realtimeSinceStartupAsDouble=2;p.AdvancePlayerEffects(player,2,true);
  Check(p.PlayerEffects(1)==null&&Boot(cfg).PlayerEffects(1)==null,"expiry persists a current-player tombstone");
  p=Fresh(root,"reminder",cfg);player=new BasePlayer();p.Buff(1,61);p.effectDirtyPlayers.Add(1);p.WriteEffectState(1);p.EffectPlayerConnected(player);Time.realtimeSinceStartupAsDouble=2;p.AdvancePlayerEffects(player,2,true);cold=Boot(cfg);
  Check(p.Reminders==1&&cold.PlayerEffects(1)["deep_breath"].RemindersSent.Contains("breath.reminder60"),"threshold acknowledgement is durable in the same player frame");
  cold.EffectPlayerConnected(player);Time.realtimeSinceStartupAsDouble=3;cold.AdvancePlayerEffects(player,3,true);Check(cold.Reminders==0,"reloaded reminder is not repeated");
  p=Fresh(root,"consume-failure",cfg);player=new BasePlayer();p.EffectPlayerConnected(player);pill=p.Pill(player);baseline=File.ReadAllBytes(p.FilePath);
  using(var locked=new FileStream(p.JournalPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))Check(!p.TryConsumeEffect(pill,player,p.drugs[pill.Id])&&pill.amount==3&&pill.Debited==0&&p.PlayerEffects(1)==null&&p.effectPersistenceFailed,"actual append lock rolls back new effect without consuming medicine");
  int errors=p.Errors;Check(!p.WriteEffectState(force:true)&&File.ReadAllBytes(p.FilePath).SequenceEqual(baseline)&&p.Errors==errors,"uncertain storage stays latched and cannot overwrite through subsequent snapshots");
  p=Fresh(root,"replacement-failure",cfg);player=new BasePlayer();original=p.Buff(1);p.effectDirtyPlayers.Add(1);p.WriteEffectState(1);p.EffectPlayerConnected(player);pill=p.Pill(player,"deep_breath.q4");
  using(var locked=new FileStream(p.JournalPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Check(!p.TryConsumeEffect(pill,player,p.drugs[pill.Id])&&ReferenceEquals(p.PlayerEffects(1)["deep_breath"],original)&&pill.Debited==0,"failed stronger replacement preserves the exact existing instance");
  p=Fresh(root,"cancel-failure",cfg);player=new BasePlayer();original=p.Buff(1);p.effectDirtyPlayers.Add(1);p.WriteEffectState(1);
  using(var locked=new FileStream(p.JournalPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){p.EndEffect(player,original);Check(ReferenceEquals(p.PlayerEffects(1)["deep_breath"],original),"failed cancellation rolls back its group");}
  p=Fresh(root,"checkpoint-failure",cfg);p.Buff(1);p.effectDirtyPlayers.Add(1);p.WriteEffectState(1);string directory=Interface.Oxide.DataDirectory,file=p.FilePath,jfile=p.JournalPath;baseline=File.ReadAllBytes(file);var journal=File.ReadAllBytes(jfile);Interface.Oxide.DataDirectory=file;p.WriteEffectState(force:true);Interface.Oxide.DataDirectory=directory;
  Check(p.effectPersistenceFailed&&File.ReadAllBytes(file).SequenceEqual(baseline)&&File.ReadAllBytes(jfile).SequenceEqual(journal)&&Boot(cfg).PlayerEffects(1)!=null,"actual snapshot path failure preserves durable actor delta and does not throw from module save");
  p=Fresh(root,"wipe",cfg);p.Buff(1);p.effectDirtyPlayers.Add(1);p.WriteEffectState(1);seq=p.effectJournal.Sequence;SaveRestore.WipeId="next-world";p.ResetEffectState();cold=Boot(cfg);
  Check(cold.effectStore.WipeIdentity=="next-world"&&cold.effectStore.Players.Count==0&&cold.effectStore.Sequence==seq,"wipe checkpoint retains sequence and prevents prior-world effect replay");
  p=Fresh(root,"bad-frame",cfg);p.effectJournal.Append("1",new Dictionary<string,ActiveDrug>{{"deep_breath",new ActiveDrug{InstanceId="bad",GroupId="deep_breath",Remaining=double.NaN}}});baseline=File.ReadAllBytes(p.FilePath);journal=File.ReadAllBytes(p.JournalPath);cold=Boot(cfg);
  Check(cold.effectLoadingFailed&&!cold.effectHealthPatchReady&&File.ReadAllBytes(p.FilePath).SequenceEqual(baseline)&&File.ReadAllBytes(p.JournalPath).SequenceEqual(journal),"checksummed invalid business frame closes before installing health patch and preserves evidence");
  p=Fresh(root,"missing",cfg);p.Buff(1);p.effectDirtyPlayers.Add(1);p.WriteEffectState(1);File.Delete(p.FilePath);cold=Boot(cfg);Check(cold.effectLoadingFailed&&!File.Exists(p.FilePath),"missing identity snapshot cannot adopt old journal");
  p=Fresh(root,"legacy",cfg);var legacy=new EffectStore{WipeIdentity="fixture-wipe"};var active=p.EffectFromDefinition(p.drugs["deep_breath.q1"]);active.RemindersSent=null;legacy.Players[1]=new Dictionary<string,ActiveDrug>{{"deep_breath",active},{"invalid",new ActiveDrug{Remaining=-1}}};legacy.Players[2]=null;File.WriteAllText(p.FilePath,JsonConvert.SerializeObject(legacy));cold=Boot(cfg);
  Check(!cold.effectLoadingFailed&&cold.effectStore.Epoch.Length==32&&cold.effectStore.Players.Count==1&&cold.PlayerEffects(1).Count==1&&cold.PlayerEffects(1)["deep_breath"].RemindersSent!=null,"legacy migration preserves prior sanitation and initializes reminder set");
  p=Fresh(root,"dispatch-failure",cfg);p.Buff(1,10000);p.effectDirtyPlayers.Add(1);using(var locked=new FileStream(p.JournalPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))p.OnServerSave();Check(p.effectPersistenceFailed&&p.OtherModuleSaves==4,"actual ServerSave dispatch continues all other modules after real passive append failure");
  p=Fresh(root,"byte-batches",cfg);for(ulong id=1;id<=32;id++){var big=p.Buff(id,10000);big.RemindersSent.Add(new string('x',40000));p.effectDirtyPlayers.Add(id);}p.SaveEffectState();Check(!p.effectPersistenceFailed&&p.effectJournal.Sequence==3&&Boot(cfg).effectStore.Players.Count==32,"byte-sized batches preserve individually valid large actors instead of exceeding1MiB append limit");
  p=Fresh(root,"ordinary",cfg);player=new BasePlayer();writes=p.writes;p.EffectPlayerConnected(player);p.EffectPlayerDied(player);p.EffectPlayerDisconnected(player);Check(p.writes==writes&&p.effectJournal.Bytes==0,"ordinary death and disconnect perform no empty actor or whole-store writes");
  Console.WriteLine("PASS: "+checks+" production effect current-player/real-file/consume/clock/failure checks; native Harmony/client acceptance pending");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/zao-pills/ZaoPills.Effects.cs').read_text()
    core = (ROOT / 'src/zao-pills/ZaoPills.Core.cs').read_text()
    fixture = bags.FIXTURE.split('// PRODUCTION')[0]
    fixture = fixture[:fixture.index('public class SleepingBag')] + fixture[fixture.index('public class ZaoPills'):]
    fixture = fixture.replace('public static class Time', 'public static class Interface {public static class Oxide {public static string DataDirectory;}}\npublic static class SaveRestore {public static string WipeId;}\npublic static class Time', 1)
    fixture = fixture.replace('private const string EffectDataPath="Effects",EffectConfirmPanel="Confirm";', 'private const string EffectConfirmPanel="Confirm";private bool sleepBagReady=true;')
    fixture = fixture.replace('public void ReduceItemOwnership(int n){Debited+=n;}', 'public Action BeforeDebit;public void ReduceItemOwnership(int n){BeforeDebit?.Invoke();Debited+=n;}')
    fixture = fixture.replace('private void PrintError(string s){}', 'private void PrintError(string s){Errors++;}')
    fixture = fixture.replace('private void ShowEffectReminder(BasePlayer p,string text){}', 'private void ShowEffectReminder(BasePlayer p,string text){Reminders++;}')
    fixture = fixture.replace(helper.member(fixture, 'private bool WriteEffectState('), '')
    fixture = fixture.replace(helper.member(fixture, 'private void WriteJsonAtomically('), helper.member(core, 'private void WriteJsonAtomically(').replace('var path =', 'writes++; var path =', 1))
    fixture += 'private void RefreshSleepBagOptions(BasePlayer player){}\n'
    names = ('InitEffects', 'PlayerEffects', 'AdvancePlayerEffects', 'DecideEffectReminder', 'EffectFromDefinition', 'EffectRendererAvailable', 'EffectPriority', 'TryConsumeEffect', 'EffectDisplayName', 'WriteEffectState', 'WriteEffectSnapshot', 'OpenEffectJournal', 'NormalizeLegacyEffects', 'ValidateEffectStore', 'EndEffect', 'EffectPlayerDied', 'EffectPlayerConnected', 'EffectPlayerDisconnected', 'SaveEffectState', 'ResetEffectState')
    fixture += helper.member(core, 'private void OnServerSave()')
    members = ''.join(bags.runtime.block(source, name) for name in names)
    members += ''.join(helper.member(source, 'private static bool ' + name + '(') for name in ('ValidActiveDrug', 'ValidEffectGroups'))
    members += ''.join(bags.runtime.block(source, name, True) for name in ('ActiveDrug', 'EffectStore'))
    members += 'private enum EffectReminderDecision { Ignore, RecordSilently, Notify }\n'
    members += ''.join(bags.runtime.block(core, name) for name in ('S', 'I', 'F'))
    members += (ROOT / 'src/shared/RecordJournal.cs').read_text()
    with tempfile.TemporaryDirectory(prefix='zao-effect-journal-') as folder:
        work = Path(folder)
        (work / 'Program.cs').write_text(fixture + members + EXTRA)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        refs = [ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll', ROOT / 'carbon/managed/lib/0Harmony.dll', ROOT / 'carbon/managed/lib/Mono.Cecil.dll']
        references = ''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in refs)
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169;0414;8981</NoWarn></PropertyGroup><ItemGroup>' + references + '</ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet', '--', str(ROOT / 'config-templates/zao-pills/ZaoPills.json'), str(work / 'data')], check=True)


if __name__ == '__main__':
    main()
