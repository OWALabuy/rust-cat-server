#!/usr/bin/env python3
"""Run production menu dispatch/policy with player and plugin stand-ins; no live UI or rewards."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile
ROOT = Path(__file__).resolve().parents[1]
SOURCE = (ROOT / 'src/plugins/ServerMenu.cs').read_text()

def method(name):
    match = re.search(r'^        private [^\n]+ ' + name + r'\(', SOURCE, re.M)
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

CODE = '''using System;
using System.Collections.Generic;
using System.Globalization;
class Plugin {
 public bool IsLoaded=true; public object State, Saved=true, DailyReady=true;
 public int Writes; public ulong LastOwner;
 public object Call(string name,params object[] args) {
  if(name=="GetServerMenuState") return State;
  if(name=="IsServerMenuAvailable") return DailyReady;
  if(name=="SetServerMenuStowTime") { Writes++; LastOwner=((BasePlayer)args[0]).userID; return Saved; }
  throw new Exception("Unexpected API "+name);
 }
}
class BasePlayer {
 public ulong userID; public string UserIDString => userID.ToString();
 public bool IsConnected=true, IsNpc, Dead, Sleeping;
 public bool IsDead()=>Dead; public bool IsSleeping()=>Sleeping;
 public List<string> Sent=new List<string>();
 public void SendConsoleCommand(string command,string value) { Sent.Add(command+" "+value); }
}
static class ConsoleSystem { public class Arg {
 public string[] Args; public BasePlayer P; public BasePlayer Player()=>P;
}}
static class Time { public static float realtimeSinceStartup; }
class Permission { public bool Allowed=true; public bool UserHasPermission(string id,string perm)=>Allowed; }
class Test {
 class Settings { public bool Enabled=true, Shop=true, Mini=true, Daily=true, Kits=true, Guide=true; }
 class Session { public string Token="fresh", Page="home", Draft="", Notice=""; public bool Chinese=true; public float LastAction=-100; }
 Settings settings=new Settings(); Permission permission=new Permission();
 Plugin GUIShop=new Plugin(), PortableMini=new Plugin{State=new Dictionary<string,object>{{"Seconds",30f},{"UsesDefault",true}}}, DailyRewards=new Plugin(), Kits=new Plugin(), ServerInfo=new Plugin();
 Dictionary<ulong,Session> sessions=new Dictionary<ulong,Session>(); Dictionary<ulong,bool> languages=new Dictionary<ulong,bool>();
 int draws, closes;
 void Close(BasePlayer p,bool entry=true) {sessions.Remove(p.userID);closes++;}
 void Draw(BasePlayer p,Session s) {draws++;s.Token=Guid.NewGuid().ToString("N");}
''' + '\n'.join(method(n) for n in ['Eligible','T','Loaded','MiniState','Available','ValidSeconds','AllowedOnPage','Action','PlayerCommand']) + '''
 static int checks;
 static void Check(bool ok,string label) {if(!ok) throw new Exception(label);checks++;}
 Session New(BasePlayer p,string page="home") {var s=new Session{Page=page};sessions[p.userID]=s;return s;}
 void Click(BasePlayer p,string action,params string[] extra) {
  var s=sessions[p.userID]; var args=new List<string>{s.Token,action};args.AddRange(extra);
  Time.realtimeSinceStartup+=1;Action(new ConsoleSystem.Arg{P=p,Args=args.ToArray()});
 }
 static void Main() {
  var t=new Test();var a=new BasePlayer{userID=1};var b=new BasePlayer{userID=2};int n;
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
  t.New(a);a.Dead=true;t.Click(a,"shop");Check(a.Sent.Count==3&&!t.sessions.ContainsKey(1),"death invalidates");a.Dead=false;
  s=t.New(a);t.Click(a,"refresh");int draws=t.draws; t.Action(new ConsoleSystem.Arg{P=a,Args=new[]{s.Token,"refresh"}});Check(t.draws==draws,"fast clicks throttled");
  foreach(var action in new[]{"kits","guide"}) {t.New(a);t.Click(a,action);}
  Check(a.Sent[3]=="chat.say /kit"&&a.Sent[4]=="chat.say /info","existing panels only");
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
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(project),'--verbosity','quiet'],check=True)
if __name__=='__main__': main()
