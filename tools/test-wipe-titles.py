#!/usr/bin/env python3
"""Run production WipeTitles state/adaptor tests with game doubles; optionally compile locally.

python3 tools/test-wipe-titles.py --dotnet /path/to/dotnet --compile
.NET 8 SDK required. --compile uses this checkout's Rust/Carbon assemblies read-only.
No running server, permissions, player files or deployment directories are modified.
"""
import argparse
import json
import pathlib
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = pathlib.Path(__file__).resolve().parents[1]
SOURCE = (ROOT / 'src/plugins/WipeTitles.cs').read_text()


def extract(marker):
    start = SOURCE.index(marker)
    brace = SOURCE.index('{', start)
    arrow = SOURCE.find('=>', start, brace)
    if arrow >= 0:
        return SOURCE[start:SOURCE.index(';', arrow) + 1]
    depth, end = 1, brace + 1
    # Selected members contain balanced braces even inside their string literals.
    while depth:
        depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
        end += 1
    return SOURCE[start:end]


members = '\n'.join(extract(marker) for marker in (
    'private sealed class Settings', 'private sealed class View',
    'private bool Eligible(', 'private void Record(', 'private bool CountEntity(',
    'private void OnEntityDeath(', 'private void OnEntityKill(', 'private bool API_ExcludeEntity(',
    'private void ObserveGather(', 'private static string CropMetric(', 'private static string ResourceMetric(',
    'private static string Plain(', 'private static string StripChatFormatting(',
    'private sealed class ProfileMeta', 'private static void ApplyProfileRecord(', 'private void OpenProfileJournal(', 'private bool SaveData(', 'private void OnServerSave(', 'private string Language(', 'private string Message(',
    'private string Text(', 'protected override void LoadDefaultMessages(',
    'private string ChatTitle(', 'private object OnBetterChat(', 'private void UiCommand(',
    'private bool AllowRequest(',
)).replace('protected override void LoadDefaultMessages', 'private void LoadDefaultMessages')
domain = SOURCE.split('#region Domain', 1)[1].split('#endregion', 1)[0].replace('public Dictionary<ulong, PlayerData> Players = new Dictionary<ulong, PlayerData>();','public CountingDictionary<ulong, PlayerData> Players = new CountingDictionary<ulong, PlayerData>();')
domain = domain.replace('private static void WriteState(string path, SavedData data)\n        {', 'private static void WriteState(string path, SavedData data)\n        {\n            SnapshotWrites++;')
constants = '\n'.join(re.search(r'^        private (?:const|static readonly).*\b' + key + r'\b.*$', SOURCE, re.M).group(0)
                      for key in ('MaxScore', 'Ids', 'ExcludePermission', 'Panel'))

DOUBLES = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
class NetId { public ulong Value; }
class Connection { public int authLevel; }
class Network { public NetId ID = new NetId(); public Connection connection = new Connection(); }
class BaseNetworkable { public Network net = new Network(); }
class BaseEntity : BaseNetworkable { public ulong OwnerID; public BaseEntity Parent; public string ShortPrefabName = ""; public BaseEntity GetParentEntity() => Parent; }
class BaseCombatEntity : BaseEntity { }
class BasePlayer : BaseCombatEntity { public ulong userID; public string UserIDString => userID.ToString(); public string displayName="Player"; public bool IsNpc; public bool IsAdmin; public bool IsConnected=true; }
class TreeEntity : BaseEntity { }
class OreResourceEntity : BaseEntity { }
class CollectibleEntity : BaseEntity { }
class GrowableEntity : BaseEntity { }
class PlanterBox : BaseEntity { }
class HitInfo { public BasePlayer InitiatorPlayer; }
static class SteamIds { public static bool IsSteamId(this ulong id) => id > 0; }
static class Interface { public static object Veto; public static object CallHook(string name, object entity) => ReferenceEquals(Veto, entity) ? (object)false : null; }
class Permissions { public HashSet<string> Excluded = new HashSet<string>(); public bool UserHasPermission(string id, string p) => Excluded.Contains(id); }
static class Time { public static float realtimeSinceStartup; }
static class CuiHelper { public static void DestroyUi(BasePlayer p, string name) { } }
class ConsoleSystem { public class Arg { public BasePlayer Who; public string[] Args; public BasePlayer Player() => Who; } }
interface IPlayer { string Id { get; } bool IsAdmin { get; } }
class ChatPlayer : IPlayer { public string Id {get;set;} public bool IsAdmin {get;set;} }
class Languages {
 public Dictionary<string, Dictionary<string,string>> Messages = new Dictionary<string, Dictionary<string,string>>();
 public string GetLanguage(string id) => "en";
 public string GetMessageByLanguage(string key, object plugin, string language) => Messages.TryGetValue(language,out var m) && m.TryGetValue(key,out var s) ? s : key;
 public void RegisterMessages(Dictionary<string,string> messages, object plugin, string language) { Messages[language]=messages; }
}
class CountingDictionary<K,V>:Dictionary<K,V>,IEnumerable<KeyValuePair<K,V>> {
 public static long Visits; public new IEnumerator<KeyValuePair<K,V>> GetEnumerator(){foreach(var pair in (Dictionary<K,V>)this){Visits++;yield return pair;}}
 IEnumerator<KeyValuePair<K,V>> IEnumerable<KeyValuePair<K,V>>.GetEnumerator()=>GetEnumerator();System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
}
class Harness {
 private static int SnapshotWrites;
 private RecordJournal profileJournal;private Settings settings = new Settings(); private Ledger ledger; private bool ready=true; private string dataPath;
 private readonly HashSet<ulong> countedDeaths = new HashSet<ulong>();
 private readonly Dictionary<ulong,View> views = new Dictionary<ulong,View>();
 private readonly Dictionary<ulong,float> nextRequest = new Dictionary<ulong,float>();
 private readonly Permissions permission = new Permissions(); private readonly Languages lang = new Languages();
 private readonly List<string> notices = new List<string>(); private readonly Queue<Action> ticks = new Queue<Action>();
 private void NextTick(Action a) { ticks.Enqueue(a); }
 private void Notify(ulong id,string message,string metric) { notices.Add(id+":"+message+":"+metric); }
 private void SendReply(BasePlayer p,string message) { notices.Add(message); }
 private void Show(BasePlayer p,View view) { }
 private void FailClosed(Exception ex) { ready=false; }
'''

TESTS = r'''
 static int checks;
 static void Check(bool condition,string description) { if(!condition) throw new Exception(description); checks++; }
 static void Reject(Action action,string description) { bool failed=false;try{action();}catch{failed=true;}Check(failed,description); }
 static SavedData Committed(string path) { var data=ReadState(path);new RecordJournal(Path.ChangeExtension(path,".journal"),data.Epoch,data.JournalSequence,(key,value)=>ApplyProfileRecord(data,key,value));Ledger.Validate(data);return data; }
 static Ledger Fresh() { var d=new SavedData { Wipe="2026-09-01T00:00:00Z" };return new Ledger(d,new Settings().Minimums); }
 static BasePlayer Player(ulong id) => new BasePlayer { userID=id, displayName="Player"+id };
 void Ui(BasePlayer p,params string[] args) { Time.realtimeSinceStartup+=1;UiCommand(new ConsoleSystem.Arg { Who=p,Args=args }); }
 public static void Main(string[] args) {
  var l=Fresh(); l.Add(1,"A","boar",9); Check(!l.Owns(1,"boar"),"below minimum");
  l.Add(1,"A","boar",1);Check(l.Owns(1,"boar"),"reach minimum");Check(l.Wear(1,"boar"),"wear owned");
  Check(!l.Wear(2,"boar")&&!l.Wear(1,"forged"),"reject forged ownership/id");
  l.Add(2,"B","boar",10); Check(l.Owns(1,"boar"),"tie keeps first arrival");
  l.Add(2,"B","boar",1); Check(l.Owns(2,"boar")&&l.Player(1).Wearing=="","overtake removes old wear");
  l.Add(1,"A","boar",1); Check(l.Owns(2,"boar"),"catchup tie preserves leader");
  l.Add(2,"B","bear",10); Check(l.Owns(2,"boar")&&l.Owns(2,"bear"),"multiple titles");
  l.Wear(2,"boar"); l.Wear(2,"bear"); Check(l.Player(2).Wearing=="bear","only one equipped");
  Check(l.Wear(2,"")&&l.Player(2).Wearing=="","hide");
  Check(!l.Add(1,"A","boar",0)&&!l.Add(1,"A","boar",-1)&&!l.Add(0,"A","boar",1)&&!l.Add(1,"A","invalid",10),"reject invalid increments");
  l.Add(3,"C","wood",long.MaxValue);Check(l.Value(3,"wood")==MaxScore,"no overflow");
  Check(!l.Add(3,"C","wood",long.MaxValue),"saturated does not change tie ordering");
  l.Player(2).Language="zh-CN";l.Wear(2,"boar");
  string path=Path.Combine(args[0],"state.json");WriteState(path,l.Data);
  var restored=new Ledger(ReadState(path),new Settings().Minimums);
  Check(restored.Owns(2,"boar")&&restored.Player(2).Wearing=="boar","roundtrip retains ties and wearing");
  Check(restored.Player(2).Language=="zh-CN","language persistence");
  Check(!restored.Rotate(restored.Data.Wipe,"now",12),"restart isn't wipe");
  var precision=new Ledger(new SavedData { Wipe="2026-10-02T02:38:42.0628760Z" },new Settings().Minimums);
  precision.Add(1,"A","boar",10);precision.Wear(1,"boar");precision.Data.ExcludedEntities.Add(42);
  Check(!precision.Rotate("2026-10-02T02:38:42.0000000Z","now",12),"save reload truncates fractional seconds without rotating");
  Check(precision.Value(1,"boar")==10&&precision.Player(1).Wearing=="boar"&&precision.Data.Sequence==1&&precision.Data.History.Count==0&&precision.Data.ExcludedEntities.Contains(42),"precision-only reload preserves scores wear order history and exclusions");
  Check(precision.Data.Wipe=="2026-10-02T02:38:42.0628760Z","preserve original stored identity");
  Check(!precision.Rotate("2026-10-02T10:38:42+08:00","now",12),"equivalent UTC instant is same wipe");
  Reject(()=>precision.Rotate("2026-10-02T02:38:41Z","now",12),"previous second remains rejected");
  precision.Rotate("2026-10-02T02:38:43Z","now",12);
  Check(precision.Data.History.Count==1&&precision.Data.History[0].Champions["boar"].PlayerId==1&&precision.Value(1,"boar")==0,"next second still creates new wipe");
  restored.Rotate("2026-09-15T00:00:00Z","2026-09-15T00:00:00Z",12);
  Check(restored.Data.History.Count==1&&restored.Data.History[0].Champions["boar"].PlayerId==2,"archive champion");
  Check(restored.Value(2,"boar")==0&&restored.Player(2).Wearing==""&&restored.Leaders.Count==0,"new wipe resets scores/wear/leaders");
  Check(restored.Player(2).Language=="zh-CN","wipe retains language");
  restored.Rotate("2026-09-15T00:00:00Z","now",12);Check(restored.Data.History.Count==1,"no duplicate archive");
  Reject(()=>restored.Rotate("2026-09-01T00:00:00Z","now",12),"reject restored old save");
  for(int i=16;i<=28;i++)restored.Rotate("2026-09-"+i+"T00:00:00Z","now",3);
  Check(restored.Data.History.Count==3,"bounded history");
  WriteState(path,restored.Data); Check(File.Exists(path+".bak")&&!File.Exists(path+".tmp"),"atomic replace leaves backup");
  Check(ReadState(path+".bak").Players[2].Wearing=="boar","backup is previous valid snapshot");
  File.WriteAllText(path+".tmp","partial");Check(ReadState(path).Wipe==restored.Data.Wipe,"interrupted temp ignored with valid primary");
  File.WriteAllText(path,"{");Reject(()=>ReadState(path),"reject truncated primary");Check(File.ReadAllText(path)=="{","corrupt data unchanged");
  File.WriteAllText(path,"{}");Reject(()=>ReadState(path),"reject missing schema");
  var bad=JObject.FromObject(l.Data);bad["Version"]=99;File.WriteAllText(path,bad.ToString());Reject(()=>ReadState(path),"reject unknown schema");
  bad=JObject.FromObject(l.Data);bad["Players"]=null;File.WriteAllText(path,bad.ToString());Reject(()=>ReadState(path),"reject null records");
  File.Delete(path);Reject(()=>ReadState(path),"missing primary with recovery files must not reset");
  var invalid=Fresh().Data;invalid.Players[1]=new PlayerData();invalid.Players[1].Scores["boar"]=new Score{Value=-1,Order=1};Reject(()=>Ledger.Validate(invalid),"negative stored score");
  l.Data.Version=2;Reject(()=>new Ledger(l.Data,new Settings().Minimums),"bad domain version");l.Data.Version=1;

  var h=new Harness { ledger=Fresh(), dataPath=Path.Combine(args[0],"integration.json") };h.OpenProfileJournal(h.ledger.Data);h.LoadDefaultMessages();
  var p=Player(1);var p2=Player(2);var boar=new BaseCombatEntity { ShortPrefabName="boar" };boar.net.ID.Value=100;
  h.OnEntityDeath(boar,new HitInfo{InitiatorPlayer=p});h.OnEntityDeath(boar,new HitInfo{InitiatorPlayer=p});Check(h.ledger.Value(1,"boar")==1,"death counted once");
  h.OnEntityDeath(boar,null);Check(h.ledger.Value(1,"boar")==1,"no player death credit ignored");
  boar.net.ID.Value++;p.IsAdmin=true;h.OnEntityDeath(boar,new HitInfo{InitiatorPlayer=p});p.IsAdmin=false;Check(h.ledger.Value(1,"boar")==1,"admin no credit");
  p.net.connection.authLevel=1;h.OnEntityDeath(boar,new HitInfo{InitiatorPlayer=p});p.net.connection.authLevel=0;Check(h.ledger.Value(1,"boar")==1,"moderator no credit");
  h.permission.Excluded.Add("1");h.OnEntityDeath(boar,new HitInfo{InitiatorPlayer=p});h.permission.Excluded.Clear();Check(h.ledger.Value(1,"boar")==1,"test permission exclusion");
  p2.ShortPrefabName="scientistnpc_heavy";p2.net.ID.Value=200;h.OnEntityDeath(p2,new HitInfo{InitiatorPlayer=p});Check(h.ledger.Value(1,"scientist")==0,"real player never scientist credit");
  boar.OwnerID=8;h.OnEntityDeath(boar,new HitInfo{InitiatorPlayer=p});boar.OwnerID=0;Check(h.ledger.Value(1,"boar")==1,"owned entity excluded");
  Check(!h.API_ExcludeEntity(new BaseEntity()),"unspawned network id cannot create invalid exclusion journal");
  Check(h.API_ExcludeEntity(boar),"exclude API persists");h.OnEntityDeath(boar,new HitInfo{InitiatorPlayer=p});Check(h.ledger.Value(1,"boar")==1,"excluded spawn no credit");
  Check(Committed(h.dataPath).ExcludedEntities.Contains(boar.net.ID.Value),"exclusion survives restart");
  h.OnEntityKill(boar);while(h.ticks.Count>0)h.ticks.Dequeue()();Check(!h.ledger.Data.ExcludedEntities.Contains(boar.net.ID.Value),"despawn cleans exclusion");
  var wolf=new BaseCombatEntity { ShortPrefabName="wolf2" };wolf.net.ID.Value=250;h.OnEntityDeath(wolf,new HitInfo{InitiatorPlayer=p});Check(h.ledger.Value(1,"wolf")==1,"modern wolf compatibility entry");
  var tree=new TreeEntity();tree.net.ID.Value=300;
  h.ObserveGather("wood",100,tree,p);h.ObserveGather("wood",200,tree,p);Check(h.ledger.Value(1,"wood")==300,"uses emitted day and night amounts exactly");
  h.ObserveGather("wood",25000,tree,p);Check(h.ledger.Value(1,"wood")==25300,"pre-split yield counted as whole");
  h.ObserveGather("cloth",20,new BaseCombatEntity(),p);h.ObserveGather("wood",50,new BaseCombatEntity(),p);Check(h.ledger.Value(1,"hemp")==0&&h.ledger.Value(1,"wood")==25300,"corpse and other sources excluded");
  h.ObserveGather("stones",50,new CollectibleEntity(),p);Check(h.ledger.Value(1,"stones")==50,"ground collectible");
  var crop=new GrowableEntity { OwnerID=1 };crop.net.ID.Value=301;
  h.ObserveGather("cloth",30,crop,p);h.ObserveGather("cloth",40,crop,p);Check(h.ledger.Value(1,"hemp")==70,"manual and aura share one observer");
  h.ObserveGather("clone.hemp",10,crop,p);h.ObserveGather("seed.hemp",10,crop,p);Check(h.ledger.Value(1,"hemp")==70,"clones and seeds excluded");
  h.ObserveGather("cloth",30,new GrowableEntity(),p);Check(h.ledger.Value(1,"hemp")==70,"wild crop excluded");
  crop.OwnerID=0;crop.Parent=new PlanterBox();h.ObserveGather("red.berry",10,crop,p);h.ObserveGather("blue.berry",15,crop,p);Check(h.ledger.Value(1,"berry")==25,"planter cultivation / berry colors");
  Interface.Veto=crop;h.ObserveGather("pumpkin",20,crop,p);Interface.Veto=null;Check(h.ledger.Value(1,"pumpkin")==0,"source veto hook");
  p.IsConnected=false;h.ObserveGather("wood",100,tree,p);p.IsConnected=true;Check(h.ledger.Value(1,"wood")==25300,"disconnected identity excluded");
  h.Record(p,"boar",9);Check(h.notices.Contains("1:Gained:boar"),"gain notification");h.ledger.Wear(1,"boar");h.Record(p2,"boar",11);Check(h.notices.Contains("1:Lost:boar")&&h.ledger.Player(1).Wearing=="","loss notification and revoke");

  h.views[1]=new View();h.Ui(p,"wear","boar");Check(h.ledger.Player(1).Wearing=="","forged UI wear rejected");
  h.Ui(p,"wear","wood");Check(h.ledger.Player(1).Wearing=="wood","valid UI wear");
  h.Ui(p,"metric","not-a-metric");Check(h.views[1].Metric=="boar","invalid metric rejected");
  h.Ui(p,"tab","titles");h.Ui(p,"language","zh-CN");Check(h.views[1].Tab=="titles"&&h.Text(p,"Title.hemp")=="大麻大亨","language switch preserves tab and renamed title");
  h.Ui(p,"language","../../bad");Check(h.ledger.Player(1).Language=="zh-CN","language whitelist");
  h.Ui(p,"history","-1");Check(h.views[1].History==0,"negative page rejected");
  Check(h.lang.Messages["en"].Keys.OrderBy(x=>x).SequenceEqual(h.lang.Messages["zh-CN"].Keys.OrderBy(x=>x)),"i18n key parity");
  foreach(var key in h.lang.Messages["en"].Keys){var en=Regex.Matches(h.lang.Messages["en"][key],@"\{\d+\}").Cast<Match>().Select(m=>m.Value).OrderBy(x=>x);var zh=Regex.Matches(h.lang.Messages["zh-CN"][key],@"\{\d+\}").Cast<Match>().Select(m=>m.Value).OrderBy(x=>x);Check(en.SequenceEqual(zh),"i18n placeholders "+key);}
  h.lang.Messages["zh-CN"].Remove("Title.boar");Check(h.Text(p,"Title.boar")=="Boar King","missing translation falls back to English");
  var chat=new ChatPlayer{Id="1"};Check(h.ChatTitle(chat).Contains("伐木之王"),"sender-localized chat title");
  var message=new Dictionary<string,object>{{"Player",chat},{"Titles",new List<string>{"[#FFFFFF][+15][玩家][/+][/#]",h.ChatTitle(chat)}}};h.OnBetterChat(message);Check(((List<string>)message["Titles"]).Count==1,"ordinary base label replaced");
  chat.IsAdmin=true;message["Titles"]=new List<string>{"[#FFFFFF][管理员][/#]",h.ChatTitle(chat)};h.OnBetterChat(message);Check(((List<string>)message["Titles"]).Count==2,"admin identity retained");
  Check(Plain("<color=red>Bad</color>\n[#FFFF00]Name")=="BadName","name formatting stripped");
  h.ledger.Wear(1,"");Check(h.ChatTitle(chat)=="","no title falls back to BetterChat");
  h.Ui(p,"close");h.Ui(p,"wear","wood");Check(h.ledger.Player(1).Wearing=="","closed UI cannot mutate selection");
  h.ledger.SnapshotRequired=true;h.dataPath=Path.Combine(args[0],"directory-as-file");Directory.CreateDirectory(h.dataPath);Check(!h.SaveData()&&!h.ready,"write failure fails closed");
  long before=h.ledger.Value(1,"wood");h.ObserveGather("wood",100,tree,p);Check(h.ledger.Value(1,"wood")==before,"no counting after persistence failure");


  var largeData=new SavedData{Wipe="2026-09-01T00:00:00Z"};for(ulong uid=1;uid<=100000;uid++)largeData.Players.Add(uid,new PlayerData());var indexed=new Ledger(largeData,new Settings().Minimums);CountingDictionary<ulong,PlayerData>.Visits=0;for(ulong uid=100001;uid<=100100;uid++)indexed.Add(uid,"current","wood",100101-(long)uid);for(int i=0;i<100;i++){Check(indexed.Ranked("wood").Count==100&&indexed.Ranked("wood")[0]==100001,"ranking contains only current participants beside 100000 historical names");foreach(string metric in Ids)indexed.Ranked(metric);}Check(CountingDictionary<ulong,PlayerData>.Visits==0,"score updates and repeated twelve-metric views never enumerate historical player records");Check(indexed.RankOf(1,"wood")==0&&indexed.RankOf(100001,"wood")==1&&indexed.Ranked("wood",0).Count==0,"rank lookup distinguishes old nonparticipants and current leaders without constructing a full list");var isolated=indexed.Ranked("wood");isolated.Clear();Check(indexed.Ranked("wood").Count==100,"caller cannot mutate the internal ranking by editing a returned list");
  var random=new Random(1137);for(int round=0;round<100;round++){for(int j=0;j<20;j++){ulong uid=(ulong)random.Next(100001,100301);string metric=Ids[random.Next(Ids.Length)];indexed.Add(uid,"current",metric,random.Next(1,1000));}foreach(string metric in Ids){var expected=indexed.Data.Players.Where(pair=>pair.Value.Scores.ContainsKey(metric)).OrderByDescending(pair=>pair.Value.Scores[metric].Value).ThenBy(pair=>pair.Value.Scores[metric].Order).ThenBy(pair=>pair.Key).Select(pair=>pair.Key).ToList();ulong selected=(ulong)random.Next(100001,100301);Check(indexed.Ranked(metric).SequenceEqual(expected)&&indexed.Ranked(metric,10).SequenceEqual(expected.Take(10))&&indexed.RankOf(selected,metric)==expected.IndexOf(selected)+1,"incremental ordering/top ten/personal rank equal the original comparator after interleaved metrics");}}
  var coldRank=new Ledger(JsonConvert.DeserializeObject<SavedData>(JsonConvert.SerializeObject(indexed.Data)),new Settings().Minimums);foreach(string metric in Ids)Check(coldRank.Ranked(metric).SequenceEqual(indexed.Ranked(metric)),"cold reconstruction retains exact ranking and tie order");indexed.Rotate("2026-09-02T00:00:00Z","now",12);CountingDictionary<ulong,PlayerData>.Visits=0;foreach(string metric in Ids)Check(indexed.Ranked(metric).Count==0,"wipe clears ranking nodes while retaining player preferences");indexed.Add(100001,"after wipe","wood",1);Check(indexed.Ranked("wood").SequenceEqual(new ulong[]{100001})&&CountingDictionary<ulong,PlayerData>.Visits==0,"new wipe ranking cannot resurrect old scores or scan retained profiles");

  var store=new Harness{ledger=indexed,dataPath=Path.Combine(args[0],"profiles.json")};store.OpenProfileJournal(indexed.Data);var snapshot=File.ReadAllBytes(store.dataPath);store.ledger.Player(100001).Language="zh-CN";Check(store.SaveData(100001)&&File.ReadAllBytes(store.dataPath).SequenceEqual(snapshot)&&store.profileJournal.Bytes<2048,"current preference writes below 2 KiB beside 100000 historical profiles without rewriting snapshot");var restoredData=ReadState(store.dataPath);var profileCold=new Harness{dataPath=store.dataPath};profileCold.OpenProfileJournal(restoredData);profileCold.ledger=new Ledger(restoredData,new Settings().Minimums);Check(profileCold.ledger.Player(100001).Language=="zh-CN"&&profileCold.ledger.Data.Wipe==indexed.Data.Wipe&&profileCold.ledger.Data.Sequence==indexed.Data.Sequence&&profileCold.ledger.Ranked("wood").SequenceEqual(indexed.Ranked("wood")),"real-file profile replay preserves exact ISO identity/counter/current scores and rebuilds ranking");
  profileCold.ledger.Add(100001,"new champion","wood",new Settings().Minimums["wood"]);profileCold.ledger.Wear(100001,"wood");Check(profileCold.SaveData(100001),"explicit current-player choice commits that player's current score and ordering before UI success");var choiceData=ReadState(store.dataPath);var choiceCold=new Harness{dataPath=store.dataPath};choiceCold.OpenProfileJournal(choiceData);choiceCold.ledger=new Ledger(choiceData,new Settings().Minimums);Check(choiceCold.ledger.Owns(100001,"wood")&&choiceCold.ledger.Player(100001).Wearing=="wood","cold replay does not separate a wearing choice from its required current score");
  string profileLog=Path.ChangeExtension(store.dataPath,".journal");snapshot=File.ReadAllBytes(store.dataPath);using(var held=new FileStream(profileLog,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){choiceCold.ledger.Player(100001).Language="en";Check(!choiceCold.SaveData(100001)&&!choiceCold.ready,"actual journal lock failure closes title updates");Check(!choiceCold.SaveData(),"failed append cannot checkpoint uncertain preference memory");}Check(File.ReadAllBytes(store.dataPath).SequenceEqual(snapshot),"write failure preserves original title checkpoint");
  var beforeRotate=ReadState(store.dataPath);var rotating=new Harness{dataPath=store.dataPath};rotating.OpenProfileJournal(beforeRotate);rotating.ledger=new Ledger(beforeRotate,new Settings().Minimums);rotating.ledger.Rotate("2026-09-03T00:00:00Z","now",12);Check(rotating.SaveData(),"new wipe checkpoints all cleared scores before journal truncation");var afterRotate=ReadState(store.dataPath);var rotateCold=new Harness{dataPath=store.dataPath};rotateCold.OpenProfileJournal(afterRotate);rotateCold.ledger=new Ledger(afterRotate,new Settings().Minimums);Check(rotateCold.ledger.Ranked("wood").Count==0&&rotateCold.ledger.Player(100001).Language=="zh-CN"&&new FileInfo(profileLog).Length==0,"new wipe retains stored language without reviving prior scores or the failed preference change");

  // Execute real journal + snapshot methods. Count actual snapshot entries, not equal bytes.
  int beforeIdleWrites=SnapshotWrites;CountingDictionary<ulong,PlayerData>.Visits=0;
  var idleClock=System.Diagnostics.Stopwatch.StartNew();for(int i=0;i<1000;i++){Check(rotateCold.SaveData(),"unchanged periodic title save stays healthy");rotateCold.OnServerSave();}idleClock.Stop();
  Check(SnapshotWrites==beforeIdleWrites&&CountingDictionary<ulong,PlayerData>.Visits==0&&new FileInfo(profileLog).Length==0,"100000 retained profiles and 2000 idle saves cause zero snapshot entries, profile visits or journal bytes");
  var scorer=Player(100001);scorer.displayName="2026-10-02T02:38:42Z";rotateCold.Record(scorer,"boar",3);rotateCold.Record(scorer,"boar",2);
  Check(rotateCold.ledger.Changed&&SnapshotWrites==beforeIdleWrites,"score changes keep original periodic durability boundary");snapshot=File.ReadAllBytes(store.dataPath);CountingDictionary<ulong,PlayerData>.Visits=0;
  var changedClock=System.Diagnostics.Stopwatch.StartNew();rotateCold.OnServerSave();changedClock.Stop();long changedJournalBytes=new FileInfo(profileLog).Length;long changedVisits=CountingDictionary<ulong,PlayerData>.Visits;
  var scoreSaved=Committed(store.dataPath);Check(SnapshotWrites==beforeIdleWrites&&!rotateCold.ledger.Changed&&scoreSaved.Players[100001].Scores["boar"].Value==5&&scoreSaved.Players[100001].Name==scorer.displayName,"one changed save commits exact score/date-shaped name and retires dirty state without snapshot");
  Check(File.ReadAllBytes(store.dataPath).SequenceEqual(snapshot)&&changedJournalBytes<4096&&changedVisits==0,"one changed player beside 100000 historical profiles writes below4KiB and never scans full player table");
  long savedSequence=rotateCold.profileJournal.Sequence;for(int i=0;i<1000;i++)rotateCold.OnServerSave();Check(rotateCold.profileJournal.Sequence==savedSequence&&new FileInfo(profileLog).Length==changedJournalBytes,"committed nonempty journal does not cause idle rewrites or truncation");
  rotateCold.ledger.Rename(100001,"2026-11-07T08:09:10Z");Check(rotateCold.ledger.DirtyPlayers.SetEquals(new ulong[]{100001}),"existing profile display-name change marks only that player dirty");rotateCold.OnServerSave();Check(Committed(store.dataPath).Players[100001].Name=="2026-11-07T08:09:10Z","date-shaped display-only rename survives real journal cold replay");long renameSequence=rotateCold.profileJournal.Sequence;rotateCold.ledger.Rename(100001,"2026-11-07T08:09:10Z");rotateCold.OnServerSave();Check(!rotateCold.ledger.Changed&&rotateCold.profileJournal.Sequence==renameSequence,"unchanged display name neither marks dirty nor appends");
  rotateCold.Record(scorer,"boar",long.MaxValue);rotateCold.OnServerSave();long afterSaturation=rotateCold.profileJournal.Sequence;rotateCold.Record(scorer,"boar",long.MaxValue);rotateCold.OnServerSave();
  Check(!rotateCold.ledger.Changed&&rotateCold.profileJournal.Sequence==afterSaturation,"saturated score updates do not append again");
  var excluded=new BaseCombatEntity();excluded.net.ID.Value=9922;Check(rotateCold.API_ExcludeEntity(excluded)&&Committed(store.dataPath).ExcludedEntities.Contains(9922),"new exclusion durable in journal before API success");long exclusionSequence=rotateCold.profileJournal.Sequence;
  Check(rotateCold.API_ExcludeEntity(excluded)&&rotateCold.profileJournal.Sequence==exclusionSequence,"duplicate exclusion produces no writes");rotateCold.OnEntityKill(excluded);while(rotateCold.ticks.Count>0)rotateCold.ticks.Dequeue()();rotateCold.OnServerSave();
  Check(rotateCold.profileJournal.Sequence==exclusionSequence+1&&!Committed(store.dataPath).ExcludedEntities.Contains(9922)&&SnapshotWrites==beforeIdleWrites,"exclusion retirement is one incremental boolean tombstone, no historical serialization");
  rotateCold.ledger.Player(100001).Language="en";Check(rotateCold.SaveData(100001),"preference retains synchronous journal guarantee");long preferenceSequence=rotateCold.profileJournal.Sequence;rotateCold.OnServerSave();
  Check(rotateCold.profileJournal.Sequence==preferenceSequence&&Committed(store.dataPath).Players[100001].Language=="en"&&SnapshotWrites==beforeIdleWrites,"periodic save does not rewrite committed preferences");
  // Champion replacement dirties both the scorer and prior wearing holder.
  rotateCold.ledger.Wear(100001,"boar");rotateCold.SaveData(100001);rotateCold.Record(Player(100002),"boar",long.MaxValue); // Tie cannot replace saturated champion.
  Check(rotateCold.ledger.Player(100001).Wearing=="boar","equal maximum score retains first champion");rotateCold.OnServerSave();
  rotateCold.Record(Player(100001),"wood",10000);rotateCold.ledger.Wear(100001,"wood");rotateCold.SaveData(100001);rotateCold.Record(Player(100002),"wood",10001);
  Check(rotateCold.ledger.DirtyPlayers.SetEquals(new ulong[]{100001,100002}),"overtake tracks old wearer plus new scorer");rotateCold.OnServerSave();var revoke=Committed(store.dataPath);var revokeLedger=new Ledger(revoke,new Settings().Minimums);
  Check(revoke.Players[100001].Wearing==""&&revokeLedger.Owns(100002,"wood"),"one periodic batch durably retains ownership and old-wear revocation");
  var normalizedData=Committed(store.dataPath);normalizedData.Players[100003].Wearing="boar";normalizedData.JournalSequence=rotateCold.profileJournal.Sequence;WriteState(store.dataPath,normalizedData);var normalized=new Harness{dataPath=store.dataPath};normalized.OpenProfileJournal(normalizedData);normalized.ledger=new Ledger(normalizedData,new Settings().Minimums);int beforeNormalize=SnapshotWrites;
  Check(normalized.ledger.Changed&&normalized.SaveData()&&SnapshotWrites==beforeNormalize&&Committed(store.dataPath).Players[100003].Wearing=="","cold invalid wearing correction journals only affected profile");
  normalized.ledger.Player(999999);Check(normalized.SaveData()&&Committed(store.dataPath).Players.ContainsKey(999999),"new browse profile saved incrementally");
  // At128 dirty keys retain one current-record batch.129 keys use old atomic full snapshot.
  for(ulong uid=200000;uid<200128;uid++)normalized.ledger.Add(uid,"batch","bear",1);int beforeBound=SnapshotWrites;long beforeBatch=normalized.profileJournal.Sequence;normalized.SaveData();
  Check(SnapshotWrites==beforeBound&&normalized.profileJournal.Sequence==beforeBatch+1&&Committed(store.dataPath).Players.ContainsKey(200127),"128 changed profiles commit in one bounded journal frame");
  for(ulong uid=200000;uid<200129;uid++)normalized.ledger.Add(uid,"batch","bear",1);Check(normalized.SaveData()&&SnapshotWrites==beforeBound+1&&new FileInfo(profileLog).Length==0,"129 changed keys retain one snapshot instead of an unbounded append loop");
  normalized.ledger.Add(200000,new string('名',30000),"bear",1);int beforeLarge=SnapshotWrites;Check(normalized.SaveData()&&SnapshotWrites==beforeLarge+1&&Committed(store.dataPath).Players[200000].Name.Length==30000,"legitimate oversized UTF8 profile falls back to snapshot without poisoning journal");
  normalized.ledger.Player(200000).Name="batch";normalized.ledger.DirtyPlayers.Add(200000);normalized.SaveData();
  // Real bytes threshold compacts even when no domain mutation remains.
  string padding=new string('x',70000);while(normalized.profileJournal.Bytes<4*1024*1024){normalized.ledger.Player(200000).Name=padding;Check(normalized.SaveData(200000),"production explicit profile append fills compaction watermark");}int beforeCompact=SnapshotWrites;
  Check(normalized.SaveData()&&SnapshotWrites==beforeCompact+1&&new FileInfo(profileLog).Length==0,"journal4MiB watermark performs atomic compaction, not every timer");
  normalized.Record(Player(100004),"wood",7);snapshot=File.ReadAllBytes(store.dataPath);var checkpointLog=File.ReadAllBytes(profileLog);
  using(var held=new FileStream(profileLog,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){Check(!normalized.SaveData()&&!normalized.ready&&normalized.ledger.Changed,"actual append lock preserves pending dirty set and fails closed");}
  Check(File.ReadAllBytes(store.dataPath).SequenceEqual(snapshot)&&File.ReadAllBytes(profileLog).SequenceEqual(checkpointLog)&&!normalized.SaveData(),"failed incremental save preserves committed files and cannot retry uncertain writes");
  var failedReloadData=ReadState(store.dataPath);var failedReload=new Harness{dataPath=store.dataPath};failedReload.OpenProfileJournal(failedReloadData);failedReload.ledger=new Ledger(failedReloadData,new Settings().Minimums);
  Check(failedReload.ledger.Value(100004,"wood")==0&&failedReload.SaveData(),"cold reload cannot resurrect uncommitted dirty score");
  // Full-snapshot failure retains rotation evidence and never truncates old journal.
  failedReload.Record(Player(100004),"wood",9);failedReload.ledger.SnapshotRequired=true;var oldPrimary=File.ReadAllBytes(store.dataPath);var oldJournal=File.ReadAllBytes(profileLog);
  using(var held=new FileStream(store.dataPath+".tmp",FileMode.Create,FileAccess.ReadWrite,FileShare.None)){Check(!failedReload.SaveData()&&!failedReload.ready&&failedReload.ledger.SnapshotRequired,"actual fallback snapshot lock preserves required snapshot flag");}
  Check(File.ReadAllBytes(store.dataPath).SequenceEqual(oldPrimary)&&File.ReadAllBytes(profileLog).SequenceEqual(oldJournal),"failed fallback snapshot does not truncate journal");
  var cleanData=ReadState(store.dataPath);failedReload=new Harness{dataPath=store.dataPath};failedReload.OpenProfileJournal(cleanData);failedReload.ledger=new Ledger(cleanData,new Settings().Minimums);
  Console.WriteLine("Incremental snapshot runtime=net8.0/Linux; retainedProfiles="+rotateCold.ledger.Data.Players.Count+"; idleSaveCalls=2000; idleSnapshotWrites=0; changedProfileVisits=0; changedJournalBytes="+changedJournalBytes+"; idleTotalMs="+idleClock.Elapsed.TotalMilliseconds+"; changedSaveMs="+changedClock.Elapsed.TotalMilliseconds+" (stand-ins and real temporary files)");

  failedReload.profileJournal.Append("player:100001",new PlayerData{Language="invalid"});var validSnapshot=File.ReadAllBytes(store.dataPath);var invalidJournal=File.ReadAllBytes(profileLog);var invalidData=ReadState(store.dataPath);var invalidBoot=new Harness{dataPath=store.dataPath};bool badProfile=false;try{invalidBoot.OpenProfileJournal(invalidData);}catch(Exception ex){badProfile=true;invalidBoot.FailClosed(ex);}Check(badProfile&&!invalidBoot.SaveData()&&File.ReadAllBytes(store.dataPath).SequenceEqual(validSnapshot)&&File.ReadAllBytes(profileLog).SequenceEqual(invalidJournal),"invalid profile replay cannot checkpoint uncertain data or truncate original evidence");
  File.Delete(store.dataPath);bool unbound=false;try{var missing=new Harness{dataPath=store.dataPath};missing.OpenProfileJournal(new SavedData());}catch{unbound=true;}Check(unbound&&!File.Exists(store.dataPath)&&File.ReadAllBytes(profileLog).SequenceEqual(invalidJournal),"missing profile snapshot with retained journal cannot manufacture a fresh title ledger");
  var journalRules=Fresh().Data;ApplyProfileRecord(journalRules,"excluded:99",new JValue(true));Check(journalRules.ExcludedEntities.Contains(99),"production exclusion replay adds exact id");ApplyProfileRecord(journalRules,"excluded:99",new JValue(false));Check(!journalRules.ExcludedEntities.Contains(99),"production exclusion replay retires exact id");
  foreach(string key in new[]{"excluded:0","excluded:-1","excluded:not-id","excluded:","different:99"})Reject(()=>ApplyProfileRecord(journalRules,key,new JValue(true)),"reject malformed exclusion journal key "+key);
  foreach(JToken value in new JToken[]{new JValue("true"),new JValue(1),JValue.CreateNull(),new JObject()})Reject(()=>ApplyProfileRecord(journalRules,"excluded:99",value),"reject nonboolean exclusion journal value");
  var defaults=JObject.FromObject(new Settings());var example=JObject.Parse(File.ReadAllText(args[1]));Check(JToken.DeepEquals(defaults,example),"config template matches implementation defaults");
  Console.WriteLine("PASS: "+checks+" assertions; ranking, persistence, adapters, UI authorization, chat and i18n.");
 }
}
'''


def run(command):
    result = subprocess.run(command, cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    if result.returncode:
        raise SystemExit(result.stdout)
    return result.stdout


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--compile', action='store_true')
    args = parser.parse_args()
    newtonsoft = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
    if not newtonsoft.is_file():
        raise SystemExit('Local Newtonsoft.Json.dll is required; this check does not download dependencies.')
    with tempfile.TemporaryDirectory(prefix='wipe-titles-check-') as folder:
        temp = pathlib.Path(folder)
        (temp / 'Program.cs').write_text(DOUBLES + constants + domain + (ROOT/'src/shared/RecordJournal.cs').read_text() + members + TESTS)
        (temp / 'Test.csproj').write_text(f'''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems>
<NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Compile Include="Program.cs"/>
<Reference Include="Newtonsoft.Json"><HintPath>{escape(str(newtonsoft))}</HintPath></Reference></ItemGroup></Project>''')
        print(run([args.dotnet, 'run', '--project', str(temp / 'Test.csproj'), '--verbosity', 'quiet', '--', str(temp),
                   str(ROOT / 'config-templates/wipe-titles/WipeTitles.json')]).strip())
        if args.compile:
            assemblies = {}
            for base in (ROOT / 'RustDedicated_Data/Managed', ROOT / 'carbon/managed'):
                for path in sorted(base.rglob('*.dll')):
                    if path.stem in ('mscorlib', 'netstandard', 'SQLite.Interop') or path.name.startswith('System.'):
                        continue
                    assemblies[path.stem] = path
            references = '\n'.join(f'<Reference Include="{escape(name)}"><HintPath>{escape(str(path))}</HintPath><Private>false</Private></Reference>' for name, path in assemblies.items())
            (temp / 'SignatureCheck.cs').write_text('''static class SignatureCheck {
static void Verify(string item, int amount, BaseEntity source, BasePlayer player, AttackEntity weapon) {
Facepunch.Rust.Analytics.Azure.OnGatherItem(item, amount, source, player, weapon);
}}
''')
            (temp / 'Plugin.csproj').write_text(f'''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems>
<LangVersion>7.3</LangVersion><NoWarn>1701;1702;0649;MSB3277</NoWarn></PropertyGroup><ItemGroup>
<Compile Include="{escape(str(ROOT / 'src/plugins/WipeTitles.cs'))}"/><Compile Include="SignatureCheck.cs"/>{references}</ItemGroup></Project>''')
            output = run([args.dotnet, 'build', str(temp / 'Plugin.csproj'), '--verbosity', 'quiet'])
            print(output.strip())
            print('PASS: plugin compiled against local Rust/Carbon assemblies (offline; not a runtime/game test).')


if __name__ == '__main__':
    main()
