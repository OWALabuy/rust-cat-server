#!/usr/bin/env python3
"""Run production menu dispatch/policy with player and plugin stand-ins; no live UI or rewards."""
import argparse
import os
from pathlib import Path
import re
import subprocess
import tempfile
ROOT = Path(__file__).resolve().parents[1]
SOURCE = (ROOT / 'src/plugins/ServerMenu.cs').read_text()

def method(name):
    match = re.search(r'^        private [^(){};=\n]+ ' + name + r'\(', SOURCE, re.M)
    if match is None:
        raise ValueError(name)
    start = match.start()
    opening = SOURCE.index('{', start)
    arrow = SOURCE.find('=>', start, opening)
    if arrow != -1:
        return SOURCE[start:SOURCE.index(';', arrow) + 1]
    end, depth = opening + 1, 1
    while depth:
        depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
        end += 1
    return SOURCE[start:end]

assert 'Label(ui, PlayerCountText(s), 14, "0.04 0.735", "0.96 0.785")' in method('DrawHome')

CODE = r'''using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
static class Interface { public static Paths Oxide=new Paths(); public class Paths {public string DataDirectory,ConfigDirectory;} }
namespace Oxide.Core.Libraries.Covalence {interface IPlayer {string Id {get;}}}
class KnownPlayer : Oxide.Core.Libraries.Covalence.IPlayer {public string Id {get;set;}}
class Covalence {public Manager Players=new Manager();public class Manager {public IEnumerable<Oxide.Core.Libraries.Covalence.IPlayer> All=new List<KnownPlayer>();}}
class TrackedAccounts : IEnumerable<Oxide.Core.Libraries.Covalence.IPlayer> {
 public List<KnownPlayer> Items=new List<KnownPlayer>(); public int Moves,Starts,Disposed;public Action OnMove;
 public IEnumerator<Oxide.Core.Libraries.Covalence.IPlayer> GetEnumerator() {Starts++;return new Cursor(this);}
 System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
 class Cursor : IEnumerator<Oxide.Core.Libraries.Covalence.IPlayer> {
  TrackedAccounts owner; List<KnownPlayer>.Enumerator inner;
  public Cursor(TrackedAccounts value){owner=value;inner=value.Items.GetEnumerator();}
  public Oxide.Core.Libraries.Covalence.IPlayer Current=>inner.Current;
  object System.Collections.IEnumerator.Current=>Current;
  public bool MoveNext(){owner.Moves++;owner.OnMove?.Invoke();return inner.MoveNext();}
  public void Reset()=>throw new NotSupportedException();
  public void Dispose(){owner.Disposed++;inner.Dispose();}
 }
}
class TestTimer {public Dictionary<float,Action> Periodic=new Dictionary<float,Action>();public void Once(float seconds,Action callback){}public void Every(float seconds,Action callback){Periodic[seconds]=callback;}}
class Plugin {
 public bool IsLoaded=true; public object State, Saved=true, DailyReady=true;
 public int Writes; public ulong LastOwner;
 public Dictionary<string,double> Balances=new Dictionary<string,double>();
 public string Behavior="ok"; public int Transfers, Flushes; public bool FlushFail; public string SavedSuffix=""; public Action Callback;
 public double Balance(string id)=>Balances.ContainsKey(id)?Balances[id]:0;
 public object Call(string name,params object[] args) {
  if(name=="Balance") return Balance((string)args[0]);
  if(name=="Transfer") {
   Transfers++; string sender=(string)args[0],target=(string)args[1];double amount=(double)args[2];
   if(Behavior=="reject") return false;
   if(Behavior=="throw") throw new Exception("simulated API failure");
   Balances[sender]=Balance(sender)-amount;Callback?.Invoke();
   if(Behavior=="partial") return false;
   Balances[target]=Balance(target)+amount;
   return Behavior=="unknown"?null:(object)true;
  }
  if(name=="OnServerSave") {Flushes++;if(FlushFail)throw new Exception("simulated economy write failure");
   File.WriteAllText(Path.Combine(Interface.Oxide.DataDirectory,"Economics.json"),JsonConvert.SerializeObject(new {Balances})+SavedSuffix);return null;}
  if(name=="GetServerMenuState") return State;
  if(name=="IsServerMenuAvailable") return DailyReady;
  if(name=="IsEventGiftAvailable") return DailyReady;
  if(name=="OpenEventGift") { Writes++; LastOwner=((BasePlayer)args[0]).userID; return null; }
  if(name=="SetServerMenuStowTime") { Writes++; LastOwner=((BasePlayer)args[0]).userID; return Saved; }
  throw new Exception("Unexpected API "+name);
 }
}
class BasePlayer {
 public ulong userID; public string UserIDString => userID.ToString();
 public bool IsConnected=true, IsNpc, Dead, Sleeping; public string displayName="Player";
 public static List<BasePlayer> activePlayerList=new List<BasePlayer>(), sleepingPlayerList=new List<BasePlayer>();
 public static BasePlayer FindByID(ulong id)=>activePlayerList.Find(x=>x.userID==id);
 public bool IsDead()=>Dead; public bool IsSleeping()=>Sleeping;
 public List<string> Sent=new List<string>();
 public void SendConsoleCommand(string command,string value) { Sent.Add(command+" "+value); }
}
static class ConsoleSystem { public class Arg {
 public object Connection;public string[] Args; public BasePlayer P; public BasePlayer Player()=>P;public void ReplyWith(string message){}
}}
static class Time { public static float realtimeSinceStartup; }
enum TextAnchor {MiddleCenter,MiddleRight}
class CuiLabel {public TextData Text=new TextData();public RectData RectTransform=new RectData();public class TextData {public string Text,Color;public int FontSize;public TextAnchor Align;} public class RectData {public string AnchorMin,AnchorMax,OffsetMin,OffsetMax;}}
class CuiElementContainer {public void Add(CuiLabel label,string parent,string name){}}
static class CuiHelper { public static int Adds,Destroys; public static void DestroyUi(BasePlayer p,string name){Destroys++;}public static void AddUi(BasePlayer p,CuiElementContainer ui){Adds++;} }
class TOD_Sky {public static TOD_Sky Instance=new TOD_Sky();public CycleData Cycle=new CycleData();public class CycleData{public float Hour;}}
class Permission { public void RegisterPermission(string value,object plugin){} public bool Allowed=true; public bool UserHasPermission(string id,string perm)=>Allowed; }
class HitInfo {}
class Test {
 void ShowEntry(BasePlayer p){}
 class Settings { public bool ShowClock=true;public string ClockAnchor="1 1",ClockOffsetMin="-126 -24",ClockOffsetMax="-6 -4";public bool Enabled=true, Shop=true, Mini=true, Daily=true, Kits=true, EventGift=true, Guide=true, Transfer=true; }
 class Session { public string Token="fresh", Page="home", Draft="", Notice=""; public bool Chinese=true; public float LastAction=-100; public List<ulong> Recipients=new List<ulong>();public int RecipientPage;
 public ulong Recipient;public string AmountDraft="",TransferId="";public decimal TransferAmount; }
 Covalence covalence=new Covalence();
 Settings settings=new Settings(); Permission permission=new Permission();
 Plugin Economics=new Plugin(), GUIShop=new Plugin(), PortableMini=new Plugin{State=new Dictionary<string,object>{{"Seconds",30f},{"UsesDefault",true}}}, DailyRewards=new Plugin(), Kits=new Plugin(), ServerInfo=new Plugin();
 Dictionary<ulong,Session> sessions=new Dictionary<ulong,Session>(); Dictionary<ulong,bool> languages=new Dictionary<ulong,bool>();
 const string Name="ServerMenu", Entry="ServerMenu.Entry",Clock="ServerMenu.Clock";
 Dictionary<ulong,string> clockTexts=new Dictionary<ulong,string>();
 bool Chinese(BasePlayer p)=>!languages.ContainsKey(p.userID)||languages[p.userID];
 Dictionary<ulong,float> lastOpen=new Dictionary<ulong,float>();
 const decimal MaxCurrency=9999999999.99m;
 class TransferRecord {public string Id,State; public ulong Sender,Recipient;public decimal Amount,SenderBefore,RecipientBefore;public DateTime CreatedUtc;}
 class MenuData {public HashSet<ulong> HiddenEntries=new HashSet<ulong>();public HashSet<ulong> HiddenClocks=new HashSet<ulong>();public List<TransferRecord> Transfers=new List<TransferRecord>();public string Epoch="";public long Sequence;}
 class MenuPreference {[JsonProperty(Required = Required.Always)] public bool EntryHidden, ClockHidden;}
 RecordJournal menuJournal;
 Dictionary<string,int> replayPositions=new Dictionary<string,int>();
 Dictionary<string,TransferRecord> transferById=new Dictionary<string,TransferRecord>();
 HashSet<string> pendingTransfers=new HashSet<string>();Dictionary<ulong,int> pendingAccounts=new Dictionary<ulong,int>();
 MenuData saved=new MenuData();bool dataReady=true;HashSet<ulong> hiddenEntry=>saved.HiddenEntries;
 string DataPath; int saveCalls, failSaveAt, snapshotWrites; string lastWarning;
 Test() {string directory=Path.Combine(Environment.GetEnvironmentVariable("SERVER_MENU_TEST_ROOT")??Path.GetTempPath(),"server-menu-fixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
  Interface.Oxide.DataDirectory=directory;Interface.Oxide.ConfigDirectory=directory;DataPath=Path.Combine(directory,"ServerMenu.json");
  File.WriteAllText(Path.Combine(directory,"Economics.json"),"{\"Balances\":{}}");Init();
 }
 // ConfigDirectory must differ from DataDirectory, as on the actual server.
 void ConfigLimit(int limit) {string dir=Path.Combine(Interface.Oxide.DataDirectory,"config");Directory.CreateDirectory(dir);Interface.Oxide.ConfigDirectory=dir;
  File.WriteAllText(Path.Combine(dir,"Economics.json"),"{\"Balance limit for accounts (0 to disable)\":"+limit+"}");}
 bool SaveMenuData(ulong playerId=0,TransferRecord record=null){saveCalls++;return saveCalls==failSaveAt?false:WriteMenuData(playerId,record);}
 void PrintError(string message){lastWarning=message;}void PrintWarning(string message){lastWarning=message;}
 TestTimer timer=new TestTimer();void SendReply(BasePlayer player,string text){}
 Queue<Action> nextCounts=new Queue<Action>();
 void NextTick(Action action) {nextCounts.Enqueue(action);}
 void RefreshCounts() {StartAccountRefresh();while(nextCounts.Count>0) nextCounts.Dequeue()();}
 int draws, closes;
 void Close(BasePlayer p,bool entry=true) {sessions.Remove(p.userID);closes++;}
 void Draw(BasePlayer p,Session s) {draws++;s.Token=Guid.NewGuid().ToString("N");}
''' + SOURCE[SOURCE.index('        // Carbon\'s registry includes'):SOURCE.index('        private static bool HumanAccount')] + '\n'.join(method(n).replace('private void WriteMenuSnapshot(long sequence)\n        {','private void WriteMenuSnapshot(long sequence)\n        {\n            snapshotWrites++;') for n in ['ToggleClock','GameTime','ClockText','RemoveClock','UpdateClocks','ShowClock','OnPlayerConnected','OnServerInitialized','OnPlayerDeath','OnPlayerSleepEnded','Eligible','T','Loaded','MiniState','Available','ValidSeconds','AllowedOnPage','Action','PlayerCommand','ToggleEntry','HumanAccount','OnlineRecipient','RefreshRecipients','ValidAmount','CurrencyBalance','PendingAccount','RecipientLimit','DurableTransfer','ExecuteTransfer','TrimTransfers','SafeName','Init','OnPlayerDisconnected','Unload','ResolveTransfer','PendingDelta','IndexTransfer','RebuildTransferIndexes','SetTransferState','ValidateMenuData','ReplayMenuRecord','WriteMenuSnapshot','OnServerSave','CheckpointMenu']) + '\n' + (ROOT / 'src/shared/RecordJournal.cs').read_text() + '\n' + (ROOT / 'src/shared/AccountSnapshot.cs').read_text() + '\n' + method('SaveMenuData').replace('bool SaveMenuData(', 'bool WriteMenuData(') + '''
 static void GrowPolicyJournal(RecordJournal journal,string key,object record){var body=Newtonsoft.Json.Linq.JObject.FromObject(record);body["fixture_padding"]=new string('x',60000);while(journal.Bytes<4L*1024*1024)journal.Append(key,body);}
 static int checks;
 static void Check(bool ok,string label) {if(!ok) throw new Exception(label);checks++;}
 Session New(BasePlayer p,string page="home") {var s=new Session{Page=page};sessions[p.userID]=s;return s;}
 void Click(BasePlayer p,string action,params string[] extra) {
  var s=sessions[p.userID]; var args=new List<string>{s.Token,action};args.AddRange(extra);
  Time.realtimeSinceStartup+=1;Action(new ConsoleSystem.Arg{P=p,Args=args.ToArray()});
 }
 static void Main() {
  var t=new Test();var a=new BasePlayer{userID=1};var b=new BasePlayer{userID=2};int n;
  Check(GameTime(0)=="00:00"&&GameTime(12.5f)=="12:30"&&GameTime(23.999f)=="23:59","game hour to HH:mm");
  Check(GameTime(24)=="00:00"&&GameTime(-0.5f)=="23:30","midnight wrap");
  Check(GameTime(float.NaN)=="--:--"&&GameTime(float.PositiveInfinity)=="--:--","invalid sky time fallback");
  TOD_Sky.Instance=null;Check(t.ClockText()=="--:--","missing sky fallback");TOD_Sky.Instance=new TOD_Sky();
  int adds=CuiHelper.Adds;t.ShowClock(a);t.ShowClock(a);Check(CuiHelper.Adds==adds+1,"unchanged clock not resent");
  TOD_Sky.Instance.Cycle.Hour=12.5f;t.ShowClock(a);Check(CuiHelper.Adds==adds+2,"minute change updates HUD");
  t.New(a);t.Click(a,"clock");Check(t.saved.HiddenClocks.Contains(1)&&!t.clockTexts.ContainsKey(1),"menu hides HUD immediately");
  var clockReload=new Test();clockReload.DataPath=t.DataPath;clockReload.Init();Check(clockReload.saved.HiddenClocks.Contains(1),"HUD preference survives Init");t.Init();
  t.Click(a,"clock");Check(!t.saved.HiddenClocks.Contains(1)&&t.clockTexts.ContainsKey(1),"menu restores HUD");
  t.failSaveAt=t.saveCalls+1;Check(!t.ToggleClock(1)&&!t.saved.HiddenClocks.Contains(1),"failed HUD preference save rolls back");
  t.settings.ShowClock=false;Check(!t.ToggleClock(1),"global clock switch rejects toggle");t.ShowClock(a);Check(!t.clockTexts.ContainsKey(1),"global switch removes HUD");t.settings.ShowClock=true;
  t.dataReady=false;t.ShowClock(a);Check(!t.clockTexts.ContainsKey(1)&&!t.ToggleClock(1),"bad data cannot render or overwrite preferences");t.dataReady=true;
  a.Sleeping=true;t.ShowClock(a);Check(!t.clockTexts.ContainsKey(1),"sleep hides clock");a.Sleeping=false;t.OnPlayerSleepEnded(a);Check(t.clockTexts.ContainsKey(1),"wake restores clock");
  t.OnPlayerDeath(a,new HitInfo());Check(!t.clockTexts.ContainsKey(1),"death cleans clock");t.ShowClock(a);
  t.OnPlayerDisconnected(a,"");Check(!t.clockTexts.ContainsKey(1),"disconnect cleans clock");
  t.ShowClock(a);BasePlayer.activePlayerList.Add(a);t.Unload();Check(t.clockTexts.Count==0,"unload clears clocks");BasePlayer.activePlayerList.Clear();
  var legacyMenu=JsonConvert.DeserializeObject<MenuData>(JsonConvert.SerializeObject(new {HiddenEntries=new[]{1UL},Transfers=new TransferRecord[0]}));Check(legacyMenu.HiddenClocks!=null&&legacyMenu.HiddenClocks.Count==0&&legacyMenu.HiddenEntries.Contains(1),"old menu data migrates without losing entry preference");
  Check(AllowedOnPage("home","clock")&&!AllowedOnPage("transferConfirm","clock"),"clock action bound to home page");
  foreach(var v in new[]{"0","-1","3601","1.2","+30"," 30","NaN","999999999"}) Check(!ValidSeconds(v,out n),"reject seconds "+v);
  Check(ValidSeconds("1",out n)&&n==1,"lower bound");Check(ValidSeconds("3600",out n),"upper bound");
  foreach(var page in new[]{"home","settings","confirm"}) Check(!AllowedOnPage(page,"server.save"),"unknown command "+page);
  Check(!AllowedOnPage("home","confirm")&&!AllowedOnPage("home","save"),"can't skip pages");
  Check(PlayerCommand("server.save")==null&&PlayerCommand("helichallenge.give")==null,"no admin dispatch");
  t.Action(new ConsoleSystem.Arg{P=a,Args=new[]{"x","shop"}});Check(a.Sent.Count==0,"no session");
  var s=t.New(a);t.Action(new ConsoleSystem.Arg{P=a,Args=new[]{"old","shop"}});Check(a.Sent.Count==0,"wrong nonce");
  t.Action(new ConsoleSystem.Arg{P=b,Args=new[]{s.Token,"shop"}});Check(b.Sent.Count==0,"nonce can't cross player");
  t.Action(new ConsoleSystem.Arg{P=null,Args=new[]{s.Token,"shop"}});Check(a.Sent.Count==0,"server call rejected");
  t.permission.Allowed=false;t.Click(a,"shop");Check(a.Sent.Count==0&&t.sessions.ContainsKey(1),"no shop permission");
  t.permission.Allowed=true;t.GUIShop.IsLoaded=false;t.Click(a,"shop");Check(a.Sent.Count==0,"unloaded shop");
  t.GUIShop.IsLoaded=true;t.settings.Shop=false;t.Click(a,"shop");Check(a.Sent.Count==0,"disabled shop");t.settings.Shop=true;
  t.Click(a,"shop");Check(a.Sent[0]=="chat.say /shop"&&!t.sessions.ContainsKey(1),"close then player chat command");
  t.New(a);t.Click(a,"mini");Check(t.sessions[1].Page=="confirm"&&a.Sent.Count==1,"mini waits for confirmation");
  s=t.sessions[1];string old=s.Token;t.Click(a,"language");
  t.Action(new ConsoleSystem.Arg{P=a,Args=new[]{old,"confirm"}});Check(a.Sent.Count==1,"old confirmation rejected");
  t.Click(a,"confirm");Check(a.Sent.Count==2&&a.Sent[1]=="chat.say /mini","one confirmed dispatch");
  t.Action(new ConsoleSystem.Arg{P=a,Args=new[]{old,"confirm"}});Check(a.Sent.Count==2,"replay after close");
  t.New(a,"confirm");t.PortableMini.State=null;t.Click(a,"confirm");Check(a.Sent.Count==2,"mini not ready");
  t.PortableMini.State=new Dictionary<string,object>();t.New(a,"settings");t.Click(a,"save");Check(t.PortableMini.Writes==0,"empty draft");
  t.Click(a,"input","25");t.Click(a,"input","bad","extra");t.Click(a,"save");Check(t.PortableMini.Writes==0,"malformed draft replaces old");
  t.Click(a,"input","60");t.Click(a,"save");Check(t.PortableMini.Writes==1&&t.PortableMini.LastOwner==1,"save only current owner");
  t.Click(a,"input","15");t.PortableMini.Saved=false;t.Click(a,"save");Check(t.sessions[1].Notice.Contains("失败"),"failed save not success");
  t.Click(a,"reset");Check(t.PortableMini.Writes==3,"reset same API");
  t.New(a);t.DailyRewards.DailyReady=false;t.Click(a,"daily");Check(a.Sent.Count==2,"daily not ready");
  t.DailyRewards.DailyReady=true;t.Click(a,"daily");Check(a.Sent[2]=="chat.say /daily","daily open only");
  t.New(a);t.DailyRewards.DailyReady=false;t.Click(a,"event");Check(t.DailyRewards.Writes==0,"closed event does not open");
  t.DailyRewards.DailyReady=true;t.Click(a,"event");Check(t.DailyRewards.Writes==1&&t.DailyRewards.LastOwner==1&&!t.sessions.ContainsKey(1),"event opens owner panel without chat command");
  t.New(a);a.Dead=true;t.Click(a,"shop");Check(a.Sent.Count==3&&!t.sessions.ContainsKey(1),"death invalidates");a.Dead=false;
  s=t.New(a);t.Click(a,"refresh");int draws=t.draws; t.Action(new ConsoleSystem.Arg{P=a,Args=new[]{s.Token,"refresh"}});Check(t.draws==draws,"fast clicks throttled");
  foreach(var action in new[]{"kits","guide"}) {t.New(a);t.Click(a,action);}
  Check(a.Sent[3]=="chat.say /kit"&&a.Sent[4]=="chat.say /info","existing panels only");
  var u=new Test();u.ConfigLimit(0);u.Economics.Balances["1"]=100;u.Economics.Balances["2"]=20;
  BasePlayer.activePlayerList=new List<BasePlayer>{a,b};BasePlayer.sleepingPlayerList.Clear();
  Check(u.ToggleEntry(1)&&u.hiddenEntry.Contains(1),"hidden preference saved");
  u.OnPlayerDisconnected(a,"test");Check(u.hiddenEntry.Contains(1),"disconnect preserves hidden preference");
  u.Unload();Check(u.hiddenEntry.Contains(1),"unload does not clear preference");
  u.Init();Check(u.dataReady&&u.hiddenEntry.Contains(1),"real Init reloads preference");
  var reloaded=JsonConvert.DeserializeObject<MenuData>(File.ReadAllText(u.DataPath));
  Check(reloaded.HiddenEntries.Contains(1),"preference survives disk reload");
  u.saved=reloaded;Check(u.ToggleEntry(1)&&!u.hiddenEntry.Contains(1),"show preference persisted");
  u.failSaveAt=u.saveCalls+1;Check(!u.ToggleEntry(1)&&!u.hiddenEntry.Contains(1),"preference save failure rolls back");u.failSaveAt=0;
  using(var locked=new FileStream(Path.ChangeExtension(u.DataPath,".journal"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)) Check(!u.ToggleEntry(1)&&!u.hiddenEntry.Contains(1)&&!u.dataReady,"actual filesystem failure rolls back and locks storage");u.Init();
  u.dataReady=false;Check(!u.ToggleEntry(1)&&!u.Available(a,"transfer"),"data failure prevents overwriting preferences or money");u.dataReady=true;
  int online,sleeping;var c=new BasePlayer{userID=3,IsConnected=false,Sleeping=true};var npc=new BasePlayer{userID=4,IsNpc=true};
  BasePlayer.activePlayerList.Add(a);BasePlayer.activePlayerList.Add(npc);b.Sleeping=true;
  BasePlayer.sleepingPlayerList=new List<BasePlayer>{b,c,c,npc};u.RefreshCounts();u.PlayerCounts(out online,out sleeping);
  Check(online==2&&sleeping==1,"deduplicated counts exclude NPC and online sleeping players");b.Sleeping=false;
  const ulong historical=76561198000000001UL;
  u.covalence.Players.All = new[]{new KnownPlayer{Id=historical.ToString()},new KnownPlayer{Id=historical.ToString()},new KnownPlayer{Id="123"},new KnownPlayer{Id="server_console"}};
  u.RefreshCounts();u.PlayerCounts(out online,out sleeping);Check(online==2&&sleeping==2,"bodyless historical account included once, NPC and invalid IDs excluded");
  var deadOnline=new BasePlayer{userID=historical,Dead=true};BasePlayer.activePlayerList.Add(deadOnline);
  u.RefreshCounts();u.PlayerCounts(out online,out sleeping);Check(online==3&&sleeping==1,"connected dead player counted online, not offline");
  deadOnline.IsConnected=false;BasePlayer.activePlayerList.Remove(deadOnline);BasePlayer.sleepingPlayerList.Clear();
  u.RefreshCounts();u.PlayerCounts(out online,out sleeping);Check(online==2&&sleeping==1,"bodyless disconnected player remains offline through registry");
  u.covalence.Players.All=null;u.RefreshCounts();u.PlayerCounts(out online,out sleeping);Check(online==2&&sleeping==0,"null historical registry still counts current connections");
  // Execute the production refresh and menu read path against a large lazy mutable registry.
  string countDataDirectory=Interface.Oxide.DataDirectory,countConfigDirectory=Interface.Oxide.ConfigDirectory;
  var counter=new Test();var registry=new TrackedAccounts();
  for(int i=0;i<100000;i++) registry.Items.Add(new KnownPlayer{Id=(76561198010000000UL+(ulong)i).ToString()});
  registry.Items.Add(registry.Items[0]);registry.Items.Add(null);registry.Items.Add(new KnownPlayer{Id="server_console"});
  counter.covalence.Players.All=registry;counter.knownAccounts.Add(historical);
  counter.OnServerInitialized();Check(counter.timer.Periodic.ContainsKey(30f),"server initialization registers one shared 30-second history refresh");Check(registry.Moves>0&&registry.Moves<=256&&counter.nextCounts.Count==1,"cold refresh has at most 256 visits and one continuation");
  Check(counter.knownAccounts.Count==1&&counter.knownAccounts.Contains(historical)&&!counter.accountRefreshReady,"partial historical view is never published");
  int menuMoves=registry.Moves;
  for(int i=0;i<1000;i++) counter.PlayerCounts(out online,out sleeping);
  Check(registry.Moves==menuMoves&&registry.Starts==1&&counter.nextCounts.Count==1,"1000 menu reads neither visit history nor enqueue refresh work");
  int slices=1,maxVisits=registry.Moves;double maxSliceMs=0;bool allSlicesBounded=true;
  while(counter.nextCounts.Count>0) {
   int before=registry.Moves;var clock=System.Diagnostics.Stopwatch.StartNew();counter.nextCounts.Dequeue()();
   maxSliceMs=Math.Max(maxSliceMs,clock.Elapsed.TotalMilliseconds);maxVisits=Math.Max(maxVisits,registry.Moves-before);
   allSlicesBounded &= registry.Moves-before<=256&&counter.nextCounts.Count<=1;slices++;
  }
  Check(allSlicesBounded,"every continuation stays within 256 native iterator operations and one queued job");
  Check(counter.accountRefreshReady&&counter.knownAccounts.Count==100000&&registry.Disposed==1&&!counter.knownAccounts.Contains(historical),"full refresh replaces stale entries, deduplicates and disposes iterator");
  counter.PlayerCounts(out online,out sleeping);Check(online==2&&sleeping==100000,"complete historical count includes bodyless accounts without scanning history in menu");
  menuMoves=registry.Moves;for(int i=0;i<1000;i++) counter.PlayerCounts(out online,out sleeping);
  Check(registry.Moves==menuMoves&&counter.nextCounts.Count==0,"1000 warm menu reads have zero historical visits or refresh jobs");
  var live=new BasePlayer{userID=76561198222222222UL};counter.OnPlayerConnected(live);
  Check(counter.knownAccounts.Contains(live.userID),"connection hook retains newly discovered account even after its body disappears");
  counter.timer.Periodic[30f]();int coalescedMoves=registry.Moves;counter.timer.Periodic[30f]();
  Check(counter.nextCounts.Count==1&&registry.Moves==coalescedMoves,"periodic refresh coalesces with an in-progress pass instead of starting a second iterator");
  counter.OnPlayerConnected(live);Check(counter.refreshingAccounts.Contains(live.userID),"connection during refresh is included in replacement view");
  registry.Items.RemoveAt(0);int completeCount=counter.knownAccounts.Count;counter.nextCounts.Dequeue()();
  Check(counter.accountEnumerator==null&&counter.nextCounts.Count==0&&counter.knownAccounts.Count==completeCount&&counter.accountRefreshError.Length>0,"native dictionary-style iterator invalidation retains last complete view and stops without retry storm");
  counter.RefreshCounts();Check(counter.accountRefreshError.Length==0&&counter.knownAccounts.Count==100000,"later full refresh repairs invalidation and observes registry removals");
  counter.StartAccountRefresh();int pendingMoves=registry.Moves;counter.Unload();
  while(counter.nextCounts.Count>0) counter.nextCounts.Dequeue()();
  Check(registry.Moves==pendingMoves&&counter.accountEnumerator==null&&counter.refreshingAccounts==null,"unload disposes native iterator and invalidates already queued callbacks");
  var coldCounter=new Test();coldCounter.covalence.Players.All=registry;coldCounter.RefreshCounts();
  Check(coldCounter.accountRefreshReady&&coldCounter.knownAccounts.Count==100000,"new plugin instance rebuilds current registry without old runtime state");
  var slowRegistry=new TrackedAccounts();slowRegistry.Items.Add(new KnownPlayer{Id=historical.ToString()});
  slowRegistry.OnMove=()=>System.Threading.Thread.Sleep(3);coldCounter.covalence.Players.All=slowRegistry;coldCounter.StartAccountRefresh();
  Check(slowRegistry.Moves==1&&coldCounter.nextCounts.Count==1,"time budget yields after one expensive native item instead of consuming 256");
  coldCounter.RefreshCounts();Check(coldCounter.knownAccounts.Count==1,"time-sliced slow registry still publishes complete result");
  coldCounter.covalence.Players.All=null;coldCounter.RefreshCounts();
  Check(coldCounter.accountRefreshReady&&coldCounter.knownAccounts.Count==0,"null registry clears stale history on completed refresh while retaining live body counting");
  Console.WriteLine("Historical registry=100003, maxVisits="+maxVisits+", slices="+slices+", measuredMaxContinuationMs="+maxSliceMs.ToString("0.000",CultureInfo.InvariantCulture)+" (stand-ins, not online frame measurement)");
  var displayCounter=new Test();var displayRegistry=new TrackedAccounts();
  for(int i=0;i<1000;i++)displayRegistry.Items.Add(new KnownPlayer{Id=(76561198020000000UL+(ulong)i).ToString()});
  displayCounter.covalence.Players.All=displayRegistry;displayCounter.knownAccounts.Add(historical);
  var chineseCounts=new Session{Chinese=true};var englishCounts=new Session{Chinese=false};
  Check(displayCounter.PlayerCountText(chineseCounts).EndsWith("离线：统计中")&&displayCounter.PlayerCountText(englishCounts).EndsWith("Offline: Counting"),"cold homepage text labels incomplete history instead of displaying a partial count");
  displayCounter.StartAccountRefresh();
  Check(displayCounter.PlayerCountText(chineseCounts).EndsWith("离线：统计中"),"in-progress first slice keeps actual generated homepage text in counting state");
  displayRegistry.Items.RemoveAt(0);while(displayCounter.nextCounts.Count>0)displayCounter.nextCounts.Dequeue()();
  Check(!displayCounter.accountRefreshReady&&displayCounter.accountRefreshError.Length>0&&displayCounter.PlayerCountText(chineseCounts).EndsWith("离线：统计中"),"cold invalidation keeps homepage counting rather than publishing partial history");
  displayCounter.RefreshCounts();
  Check(displayCounter.PlayerCountText(chineseCounts).EndsWith("离线：999")&&displayCounter.PlayerCountText(englishCounts).EndsWith("Offline: 999"),"first successful full pass publishes actual bilingual homepage count text");
  string lastCompleteCounts=displayCounter.PlayerCountText(chineseCounts);displayCounter.StartAccountRefresh();displayRegistry.Items.RemoveAt(0);
  while(displayCounter.nextCounts.Count>0)displayCounter.nextCounts.Dequeue()();
  Check(displayCounter.accountRefreshReady&&displayCounter.accountRefreshError.Length>0&&displayCounter.PlayerCountText(chineseCounts)==lastCompleteCounts,"warm invalidation preserves last complete homepage count instead of reverting to counting");
  Interface.Oxide.DataDirectory=countDataDirectory;Interface.Oxide.ConfigDirectory=countConfigDirectory;
  decimal money;
  foreach(var v in new[]{"0","-1","+1","NaN","Infinity","1e2","1,25"," 1","1.001",".1","1.","999999999999.99"}) Check(!ValidAmount(v,out money),"bad coin amount "+v);
  Check(ValidAmount("0.01",out money)&&money==0.01m&&ValidAmount("12.34",out money),"valid cents");
  Check(SafeName("<color=red>fake</color>\\n").Contains("‹")&&!SafeName("<b>x</b>").Contains("<"),"player names cannot inject UI tags");
  var transferView=u.New(a);u.Click(a,"transfer");Check(transferView.Page=="transferList"&&transferView.Recipients.Count==1,"only other connected human recipients");
  u.Click(a,"choose","0");Check(transferView.Page=="transferAmount"&&transferView.Recipient==2,"choose server-held recipient index");
  u.Click(a,"amount","12.34");u.Click(a,"review");Check(transferView.Page=="transferConfirm"&&u.Economics.Transfers==0,"review doesn't move money");
  string confirmation=transferView.Token;u.Click(a,"pay");
  Check(u.Economics.Balance("1")==87.66&&u.Economics.Balance("2")==32.34&&u.Economics.Flushes==1,"native transfer and save");
  Check(u.saved.Transfers[0].State=="complete"&&u.DurableTransfer(u.saved.Transfers[0]),"success only after durable two-account verification");
  u.Action(new ConsoleSystem.Arg{P=a,Args=new[]{confirmation,"pay"}});Check(u.Economics.Transfers==1,"confirmation replay not paid twice");
  // Restore test identities and use new persisted intent for each case.
  Func<Test> fixture=()=>{var x=new Test();x.ConfigLimit(0);x.Economics.Balances["1"]=100;x.Economics.Balances["2"]=20;BasePlayer.activePlayerList=new List<BasePlayer>{a,b};b.IsConnected=true;return x;};
  Func<Test,Session> intent=x=>{var y=x.New(a,"transferConfirm");y.Recipient=2;y.TransferAmount=25;y.TransferId=Guid.NewGuid().ToString("N");return y;};
  var q=fixture();var qs=intent(q);b.IsConnected=false;q.Click(a,"pay");Check(q.Economics.Transfers==0&&q.saved.Transfers.Count==0,"disconnect before confirmation no debit");b.IsConnected=true;
  q=fixture();qs=intent(q);q.permission.Allowed=false;q.Click(a,"pay");Check(q.Economics.Transfers==0,"permission revoked no debit");
  q=fixture();qs=intent(q);qs.Recipient=1;q.Click(a,"pay");Check(q.Economics.Transfers==0,"self transfer rejected");
  q=fixture();qs=intent(q);qs.TransferAmount=101;q.Click(a,"pay");Check(q.Economics.Transfers==0,"insufficient funds no debit");
  q=fixture();q.ConfigLimit(30);qs=intent(q);q.Click(a,"pay");Check(q.Economics.Transfers==0,"recipient cap no truncation or debit");
  q=fixture();qs=intent(q);File.WriteAllText(Path.Combine(Interface.Oxide.DataDirectory,"Economics.json"),"{}");q.Click(a,"pay");Check(q.Economics.Transfers==0,"unknown economic snapshot schema blocks debit");
  foreach(string malformed in new[]{"{\\"Balances\\":{}}{}","{\\"Balances\\":{},\\"Balances\\":{}}","{\\"Balances\\":{\\"9\\":{}}}"}) {
   q=fixture();qs=intent(q);File.WriteAllText(Path.Combine(Interface.Oxide.DataDirectory,"Economics.json"),malformed);q.Click(a,"pay");Check(q.Economics.Transfers==0,"malformed snapshot rejected before debit");
  }
  q=fixture();qs=intent(q);q.Economics.SavedSuffix="{}";q.Click(a,"pay");Check(q.saved.Transfers[0].State=="review","trailing bank content cannot confirm successful persistence");
  q=fixture();qs=intent(q);var stale=new TransferRecord{Sender=1,Recipient=2,SenderBefore=125,RecipientBefore=5,Amount=25};File.WriteAllText(Path.Combine(Interface.Oxide.DataDirectory,"Economics.json"),"{\\"Balances\\":{\\"1\\":100,\\"2\\":30}}");q.Economics.Balances["1"]=125;q.Economics.Balances["2"]=5;Check(!q.DurableTransfer(stale),"matching stale file cannot substitute for live transfer effect");
  q=fixture();qs=intent(q);q.failSaveAt=1;q.Click(a,"pay");Check(q.Economics.Transfers==0&&q.saved.Transfers.Count==0,"intent write failure no debit");
  q=fixture();qs=intent(q);q.Economics.Behavior="reject";q.Click(a,"pay");Check(q.saved.Transfers[0].State=="cancelled"&&!q.PendingAccount(1),"confirmed rejection no account block");
  q=fixture();qs=intent(q);q.Economics.Behavior="partial";q.Click(a,"pay");
  Check(q.saved.Transfers[0].State=="review"&&q.Economics.Balance("1")==75&&q.Economics.Balance("2")==20,"partial native failure preserved for review without refund or repeat");
  int paid=q.Economics.Transfers;qs=intent(q);q.Click(a,"pay");Check(q.Economics.Transfers==paid,"unresolved sender or recipient blocks another transfer");
  var restartMenu=new Test();restartMenu.DataPath=q.DataPath;restartMenu.Init();var restart=restartMenu.saved;Check(restart.Transfers[0].State=="review","pending review survives restart");
  q=fixture();qs=intent(q);q.Economics.FlushFail=true;q.Click(a,"pay");Check(q.saved.Transfers[0].State=="review"&&q.Economics.Transfers==1,"economy persistence failure not retried");
  q=fixture();qs=intent(q);q.failSaveAt=2;q.Click(a,"pay");
  Check(q.saved.Transfers[0].State=="review"&&q.Economics.Transfers==1&&q.DurableTransfer(q.saved.Transfers[0]),"receipt write failure keeps delivered funds and blocks retry");
  restartMenu=new Test();restartMenu.DataPath=q.DataPath;restartMenu.Init();restart=restartMenu.saved;Check(restart.Transfers[0].State=="processing","durable pre-call intent retained on failed receipt write");
  q=fixture();qs=intent(q);q.Economics.Behavior="throw";q.Click(a,"pay");Check(q.saved.Transfers[0].State=="review","API exception preserves pending review");
  q=fixture();qs=intent(q);q.Economics.Behavior="unknown";q.Click(a,"pay");Check(q.saved.Transfers[0].State=="review","unknown API result freezes review");
  q=fixture();qs=intent(q);string nonce=qs.Token;var held=q;
  q.Economics.Callback=()=>held.Action(new ConsoleSystem.Arg{P=a,Args=new[]{nonce,"pay"}});q.Click(a,"pay");Check(q.Economics.Transfers==1,"economy callback cannot reenter confirmation");
  q=fixture();qs=intent(q);q.saved.Transfers.Add(new TransferRecord{Id=qs.TransferId,State="complete",Sender=1,Recipient=2});q.RebuildTransferIndexes();q.Click(a,"pay");Check(q.Economics.Transfers==0,"persisted operation id prevents duplicate");
  q=fixture();File.WriteAllText(q.DataPath,"bad JSON");q.dataReady=false;q.Init();Check(!q.dataReady&&!q.ToggleEntry(1)&&File.ReadAllText(q.DataPath)=="bad JSON","invalid data not overwritten");
  q=fixture();qs=intent(q);q.Economics.Behavior="partial";q.Click(a,"pay");string reviewId=q.saved.Transfers[0].Id;
  q.ResolveTransfer(new ConsoleSystem.Arg{Connection=new object(),Args=new[]{reviewId,"cancelled"}});Check(q.PendingAccount(1),"players cannot resolve transfers");
  q.ResolveTransfer(new ConsoleSystem.Arg{Args=new[]{reviewId,"cancelled"}});Check(!q.PendingAccount(1)&&q.Economics.Balance("1")==75&&q.Economics.Balance("2")==20,"admin resolution changes journal only");
  q=fixture();
  for(int i=0;i<100000;i++) {q.saved.HiddenEntries.Add((ulong)i+400000);q.saved.Transfers.Add(new TransferRecord{Id=Guid.NewGuid().ToString("N"),State="complete",Sender=(ulong)i+1000,Recipient=(ulong)i+200000,Amount=1,SenderBefore=10,RecipientBefore=10});}
  var debt=new TransferRecord{Id=Guid.NewGuid().ToString("N"),State="review",Sender=300001,Recipient=300002,Amount=1};
  var debt2=new TransferRecord{Id=Guid.NewGuid().ToString("N"),State="processing",Sender=300001,Recipient=300003,Amount=1};q.saved.Transfers.Add(debt);q.saved.Transfers.Add(debt2);
  q.RebuildTransferIndexes();q.WriteMenuSnapshot(0);string baseline=Convert.ToBase64String(File.ReadAllBytes(q.DataPath));
  Check(q.ToggleClock(1),"current preference commits beside 100000 historical profiles");qs=intent(q);string transferResult=q.ExecuteTransfer(a,qs);
  Check(q.transferById[qs.TransferId].State=="complete"&&q.Economics.Transfers==1&&q.menuJournal.Bytes<4096,"full current transfer and preference append under 4 KiB beside 100000 records");
  Check(Convert.ToBase64String(File.ReadAllBytes(q.DataPath))==baseline,"ordinary preference and transfer leave historical snapshot bytes untouched");
  var history=q.saved.Transfers;q.saved.Transfers=null;
  Check(q.PendingAccount(300001)&&!q.PendingAccount(1)&&q.ExecuteTransfer(a,qs).Contains("已处理"),"pending and duplicate lookup do not enumerate or access history");q.saved.Transfers=history;
  q.SetTransferState(debt,"settled");Check(q.PendingAccount(300001)&&!q.PendingAccount(300002),"one settled receipt cannot clear another pending receipt on the same account");q.SetTransferState(debt,"review");
  restartMenu=new Test();restartMenu.DataPath=q.DataPath;restartMenu.Init();
  Check(restartMenu.dataReady&&restartMenu.saved.HiddenClocks.Contains(1)&&restartMenu.transferById[qs.TransferId].State=="complete"&&restartMenu.PendingAccount(300001),"cold replay restores both preference and exact current receipt with pending indexes");
  Check(restartMenu.ToggleClock(2),"new cold instance can append after checkpoint");int policyBefore=restartMenu.snapshotWrites;restartMenu.OnServerSave();Check(restartMenu.snapshotWrites==policyBefore&&restartMenu.menuJournal.Bytes>0,"small periodic menu increments do not rewrite historical transfers");restartMenu.CheckpointMenu(true);
  Check(restartMenu.saved.Transfers.Count==500&&restartMenu.PendingAccount(300001)&&restartMenu.transferById.ContainsKey(debt.Id)&&restartMenu.transferById.ContainsKey(qs.TransferId)&&new FileInfo(Path.ChangeExtension(q.DataPath,".journal")).Length==0,"checkpoint retires only oldest terminal history and preserves every unresolved receipt");
  string checkpoint=Convert.ToBase64String(File.ReadAllBytes(q.DataPath));restartMenu.OnServerSave();Check(Convert.ToBase64String(File.ReadAllBytes(q.DataPath))==checkpoint,"idle periodic save does not rewrite snapshot");
  int idleWrites=restartMenu.snapshotWrites;for(int i=0;i<1000;i++)restartMenu.OnServerSave();Check(restartMenu.snapshotWrites==idleWrites,"1000 idle server-save callbacks never enter the actual menu snapshot writer");

  var unresolved=fixture();for(int i=0;i<100000;i++)unresolved.saved.Transfers.Add(new TransferRecord{Id=Guid.NewGuid().ToString("N"),State="review",Sender=1,Recipient=2,Amount=9999999999.99m,SenderBefore=9999999999.99m,RecipientBefore=.02m,CreatedUtc=new DateTime(2026,10,22,1,2,3,DateTimeKind.Utc)});
  unresolved.RebuildTransferIndexes();unresolved.WriteMenuSnapshot(unresolved.menuJournal.Sequence);var pendingHistory=unresolved.saved.Transfers;var trimClock=System.Diagnostics.Stopwatch.StartNew();for(int i=0;i<1000;i++)unresolved.TrimTransfers();trimClock.Stop();
  Check(ReferenceEquals(pendingHistory,unresolved.saved.Transfers)&&unresolved.saved.Transfers.Count==100000&&unresolved.pendingAccounts[1]==100000&&unresolved.pendingAccounts[2]==100000,"1000 trims beside 100000 unresolved transfers retain the original list and all account locks without copying history");
  int changedWrites=unresolved.snapshotWrites;Check(unresolved.ToggleEntry(7),"unresolved history does not block unrelated durable preference changes");unresolved.OnServerSave();
  Check(unresolved.snapshotWrites==changedWrites&&ReferenceEquals(pendingHistory,unresolved.saved.Transfers)&&unresolved.menuJournal.Bytes>0,"small changed menu save retains durable increment without rewriting unresolved history");
  var unresolvedReload=new Test();unresolvedReload.DataPath=unresolved.DataPath;unresolvedReload.Init();
  Check(unresolvedReload.dataReady&&unresolvedReload.saved.Transfers.Count==100000&&unresolvedReload.PendingAccount(1)&&unresolvedReload.saved.Transfers[0].Amount==9999999999.99m&&unresolvedReload.saved.Transfers[0].RecipientBefore==.02m,"large unresolved checkpoint reload retains account locks and exact large/fractional balances");
  var settled=unresolvedReload.saved.Transfers[0];unresolvedReload.SetTransferState(settled,"settled");Check(unresolvedReload.SaveMenuData(record:settled),"operator settled receipt commits before retirement");unresolvedReload.CheckpointMenu(true);
  Check(!unresolvedReload.transferById.ContainsKey(settled.Id)&&unresolvedReload.saved.Transfers.Count==99999&&unresolvedReload.pendingAccounts[1]==99999&&unresolvedReload.pendingAccounts[2]==99999,"a newly settled oldest receipt retires while every other unresolved receipt stays indexed and locked");
  Console.WriteLine("Menu retirement runtime=net8.0/Linux; unresolved=100000; no-opTrimCalls=1000; listReplacements=0; totalMs="+trimClock.Elapsed.TotalMilliseconds+" (full changed checkpoints remain synchronous)");
  q=fixture();qs=intent(q);string beforeFailure=Convert.ToBase64String(File.ReadAllBytes(q.DataPath));
  using(var locked=new FileStream(Path.ChangeExtension(q.DataPath,".journal"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) q.ExecuteTransfer(a,qs);
  Check(!q.dataReady&&q.Economics.Transfers==0&&q.saved.Transfers.Count==0,"actual intent append failure blocks bank call and closes storage");q.OnServerSave();q.Unload();Check(Convert.ToBase64String(File.ReadAllBytes(q.DataPath))==beforeFailure,"failure cannot overwrite original snapshot through save or unload");
  q=fixture();var invalid=new TransferRecord{Id=Guid.NewGuid().ToString("N"),State="bad",Sender=1,Recipient=2,Amount=1};q.menuJournal.Append("t:"+invalid.Id,invalid);string evidence=Convert.ToBase64String(File.ReadAllBytes(Path.ChangeExtension(q.DataPath,".journal")));beforeFailure=Convert.ToBase64String(File.ReadAllBytes(q.DataPath));q.Init();q.OnServerSave();
  Check(!q.dataReady&&Convert.ToBase64String(File.ReadAllBytes(q.DataPath))==beforeFailure&&Convert.ToBase64String(File.ReadAllBytes(Path.ChangeExtension(q.DataPath,".journal")))==evidence,"semantic invalid replay retains both files without checkpoint");
  q=fixture();q.ToggleEntry(1);string missingJournal=Path.ChangeExtension(q.DataPath,".journal");File.Delete(q.DataPath);q.Init();Check(!q.dataReady&&!File.Exists(q.DataPath)&&new FileInfo(missingJournal).Length>0,"missing identity snapshot cannot bind existing preference or transfer journal");
  q=fixture();q.ToggleEntry(1);beforeFailure=Convert.ToBase64String(File.ReadAllBytes(q.DataPath));evidence=Convert.ToBase64String(File.ReadAllBytes(Path.ChangeExtension(q.DataPath,".journal")));
  using(var locked=new FileStream(q.DataPath+".tmp",FileMode.Create,FileAccess.ReadWrite,FileShare.None)) q.CheckpointMenu(true);q.Unload();
  Check(!q.dataReady&&Convert.ToBase64String(File.ReadAllBytes(q.DataPath))==beforeFailure&&Convert.ToBase64String(File.ReadAllBytes(Path.ChangeExtension(q.DataPath,".journal")))==evidence,"failed checkpoint never truncates journal or overwrites committed snapshot");
  q=fixture();q.menuJournal.Append("p:1",new{EntryHidden=true});beforeFailure=Convert.ToBase64String(File.ReadAllBytes(q.DataPath));q.Init();Check(!q.dataReady&&Convert.ToBase64String(File.ReadAllBytes(q.DataPath))==beforeFailure,"missing preference fields fail closed before checkpoint");
  q=fixture();var duplicate=new TransferRecord{Id=Guid.NewGuid().ToString("N"),State="complete",Sender=1,Recipient=2,Amount=1};q.saved.Transfers.Add(duplicate);q.saved.Transfers.Add(duplicate);q.WriteMenuSnapshot(0);q.Init();Check(!q.dataReady,"duplicate snapshot identities cannot build an ambiguous index");
  {
   var policy=fixture();policy.ToggleEntry(1);var original=File.ReadAllBytes(policy.DataPath);long small=policy.menuJournal.Bytes;int writes=policy.snapshotWrites;for(int i=0;i<2000;i++)policy.OnServerSave();Check(policy.snapshotWrites==writes&&policy.menuJournal.Bytes==small&&File.ReadAllBytes(policy.DataPath).SequenceEqual(original),"2000 menu periodic saves preserve durable small preference journal without full history");GrowPolicyJournal(policy.menuJournal,"p:1",new MenuPreference{EntryHidden=true,ClockHidden=false});policy.OnServerSave();Check(policy.menuJournal.Bytes==0&&policy.dataReady,"menu threshold performs actual checkpoint and truncation");var restored=new Test();restored.DataPath=policy.DataPath;restored.Init();Check(restored.dataReady&&restored.saved.HiddenEntries.Contains(1),"menu threshold retains exact preference in cold actual snapshot");GrowPolicyJournal(policy.menuJournal,"p:1",new MenuPreference{EntryHidden=true,ClockHidden=false});var full=File.ReadAllBytes(Path.ChangeExtension(policy.DataPath,".journal"));original=File.ReadAllBytes(policy.DataPath);Directory.CreateDirectory(policy.DataPath+".tmp");policy.OnServerSave();Check(!policy.dataReady&&File.ReadAllBytes(Path.ChangeExtension(policy.DataPath,".journal")).SequenceEqual(full)&&File.ReadAllBytes(policy.DataPath).SequenceEqual(original),"real menu threshold failure retains both files before any truncation");Directory.Delete(policy.DataPath+".tmp");policy.Init();Check(policy.dataReady&&policy.saved.HiddenEntries.Contains(1),"menu threshold failure repairs from confirmed increments without changing preferences");
  }
  Console.WriteLine(checks+" ServerMenu behavior checks passed (player/plugin stand-ins).");
 }
}
'''

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    args=parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='server-menu-tests-') as folder:
        work=Path(folder)
        (work/'Program.cs').write_text(CODE)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project=work/'Test.csproj'
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>__NEWTONSOFT__</HintPath></Reference></ItemGroup></Project>'.replace('__NEWTONSOFT__', str(ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll')))
        subprocess.run([args.dotnet,'run','--project',str(project),'--verbosity','quiet'],check=True,env={**os.environ, 'SERVER_MENU_TEST_ROOT': str(work)})
if __name__=='__main__': main()
