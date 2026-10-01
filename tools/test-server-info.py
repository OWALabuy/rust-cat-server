#!/usr/bin/env python3
"""Execute production guide navigation and CUI generation with player/UI stand-ins.

Does not connect players, grant rewards or render the actual Rust client.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile
ROOT = Path(__file__).resolve().parents[1]
SOURCE = (ROOT / 'src/third-party/server-info/ServerInfo.cs').read_text()

def extract(pattern):
    match = re.search(pattern, SOURCE, re.M)
    if not match:
        raise ValueError(pattern)
    start = match.start()
    opening = SOURCE.index('{', start)
    arrow = SOURCE.find('=>', start, opening)
    if arrow >= 0:
        return SOURCE[start:SOURCE.index(';', arrow) + 1]
    depth, end = 1, opening + 1
    while depth:
        depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
        end += 1
    return SOURCE[start:end]

def method(name):
    return extract(r'^        private [^\n]+ ' + name + r'\(')

classes = '\n'.join(extract(r'^        public sealed class ' + name + r'\b') for name in
                    ['GuideText', 'GuideBlock', 'GuidePage', 'GuideSection', 'PlayerInfoState'])
methods = '\n'.join(method(name) for name in [
    'ValidateGuide','GuideId','GuideTextValid','GuideGroup','GuidePageVisible','GuideSections',
    'GuidePages','ValidGuideAction','GuideAction','CloseGuide','DrawGuide','GuideAnchor',
    'GuidePanel','GuideLabel','GuideButton'])
CODE = r'''using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using UnityEngine;
namespace UnityEngine {
 public static class Time { public static float realtimeSinceStartup; }
 public enum TextAnchor { UpperLeft, MiddleCenter }
}
static class Id { public static ulong Get(this ulong id)=>id; }
class BasePlayer { public ulong userID; public string UserIDString=>userID.ToString(); public bool IsConnected=true, IsNpc, Dead; public bool IsDead()=>Dead; }
static class ConsoleSystem { public class Arg { public string[] Args; public BasePlayer P; public BasePlayer Player()=>P; } }
class Permission { public bool Allowed=true; public bool UserHasGroup(string id,string group)=>Allowed; }
class LoadedPlugin { public bool IsLoaded=true; }
class Plugins { public Dictionary<string,LoadedPlugin> Items=new(); public LoadedPlugin Find(string name)=>Items.GetValueOrDefault(name); }
class Rect { public string AnchorMin="0 0",AnchorMax="1 1"; }
class Image { public string Color; }
class TextStyle { public string Text,Color; public int FontSize; public TextAnchor Align; }
class Button { public string Command,Color; }
class CuiPanel { public Image Image=new(); public Rect RectTransform=new(); public bool CursorEnabled; }
class CuiLabel { public TextStyle Text=new(); public Rect RectTransform=new(); }
class CuiButton { public Button Button=new();public TextStyle Text=new();public Rect RectTransform=new(); }
class Element { public object Value;public string Parent,Name; }
class CuiElementContainer:List<Element> {
 public string Add(object value,string parent="Overlay",string name=null) {name??=Guid.NewGuid().ToString("N");base.Add(new Element{Value=value,Parent=parent,Name=name});return name;}
}
static class CuiHelper {
 public static CuiElementContainer Last;public static List<string> Destroyed=new();
 public static void AddUi(BasePlayer p,CuiElementContainer ui)=>Last=ui;
 public static void DestroyUi(BasePlayer p,string name)=>Destroyed.Add(name);
}
class Test {
 public class Position {public float MinX,MinY,MaxX,MaxY;public string GetRectTransformAnchorMin()=>GuideAnchor(MinX,MinY);public string GetRectTransformAnchorMax()=>GuideAnchor(MaxX,MaxY);}
 public class Settings { public List<GuideSection> GuideSections {get;set;} public Position Position {get;set;} public int TabToOpenByDefault;public bool ShowInfoOnPlayerInit,ShowInfoOnlyOncePerRuntime; }
 Settings _settings; Permission Permission=new();Plugins plugins=new();Dictionary<ulong,PlayerInfoState> PlayerActiveTabs=new();
 private bool GuideEnabled=>_settings?.GuideSections!=null&&_settings.GuideSections.Count>0;
''' + classes + '\n' + methods + r'''
 static int checks;
 static void Check(bool ok,string label) {checks++;if(!ok)throw new Exception(label);}
 void Click(BasePlayer p,string action,string value=null) {
  var state=PlayerActiveTabs[p.userID];Time.realtimeSinceStartup+=1;
  GuideAction(new ConsoleSystem.Arg{P=p,Args=value==null?new[]{state.GuideToken,action}:new[]{state.GuideToken,action,value}});
 }
 static void Main(string[] args) {
  var t=new Test();t._settings=JsonSerializer.Deserialize<Dictionary<string,Settings>>(File.ReadAllText(args[0]),new JsonSerializerOptions{IncludeFields=true})["settings"];
  foreach(var page in t._settings.GuideSections.SelectMany(s=>s.Pages)) if(page.RequiredPlugin!="")t.plugins.Items[page.RequiredPlugin]=new();
  Check(ValidateGuide(t._settings.GuideSections)==null,"configured catalogue valid");
  var all=t._settings.GuideSections;
  var first=all[0];string oldId=first.Id;first.Id="bad id";Check(ValidateGuide(all)!=null,"command-safe ids");first.Id=oldId;
  first.Id=all[1].Id;Check(ValidateGuide(all)!=null,"unique section ids");first.Id=oldId;
  all.Add(first);Check(ValidateGuide(all)!=null,"layout limits");all.RemoveAt(all.Count-1);
  var block=first.Pages[0].Blocks[0];string oldText=block.Body.En;block.Body.En=new string('x',241);Check(ValidateGuide(all)!=null,"body length limited");block.Body.En=oldText;
  oldText=block.Heading.En;block.Heading.En="";Check(ValidateGuide(all)!=null,"both languages required");block.Heading.En=oldText;
  Check(!ValidGuideAction(null,"token",new[]{"home"},new[]{"welcome"}),"null args");
  foreach(var bad in new[]{new[]{"token","server.save"},new[]{"old","close"},new[]{"token","close","extra"},new[]{"token","language","fr"},new[]{"token","page","other"},new[]{"token","section","admin"}})
   Check(!ValidGuideAction(bad,"token",new[]{"home"},new[]{"welcome"}),"reject invalid action");
  var p=new BasePlayer{userID=1};var q=new BasePlayer{userID=2};var state=new PlayerInfoState(t._settings){Chinese=true};t.PlayerActiveTabs[p.userID]=state;
  var layouts=new List<object>();
  foreach(var sec in all) foreach(var page in sec.Pages) foreach(var zh in new[]{true,false}) {
   state.Chinese=zh;state.GuideSectionId=sec.Id;state.GuidePageId=page.Id;t.DrawGuide(p,state);
   layouts.Add(new {Section=sec.Id,Page=page.Id,Chinese=zh,Ui=CuiHelper.Last});
   var labels=CuiHelper.Last.Where(e=>e.Value is CuiLabel).Select(e=>((CuiLabel)e.Value).Text.Text).ToArray();
   Check(labels.Contains(page.Title.Get(zh)),"actual page title "+page.Id);
   foreach(var b in page.Blocks)Check(labels.Contains(b.Body.Get(zh)),"actual page body "+page.Id);
   foreach(var element in CuiHelper.Last) {
    var rect=element.Value is CuiPanel panel?panel.RectTransform:element.Value is CuiLabel label?label.RectTransform:((CuiButton)element.Value).RectTransform;
    var min=rect.AnchorMin.Split(' ').Select(x=>float.Parse(x,CultureInfo.InvariantCulture)).ToArray();var max=rect.AnchorMax.Split(' ').Select(x=>float.Parse(x,CultureInfo.InvariantCulture)).ToArray();
    Check(min[0]>=0&&min[1]>=0&&max[0]<=1&&max[1]<=1&&min[0]<max[0]&&min[1]<max[1],"valid generated bounds");
   }
  }
  state.GuideSectionId="events";state.GuidePageId="heli";state.Chinese=true;t.DrawGuide(p,state);string token=state.GuideToken;
  t.Click(p,"language","en");Check(!state.Chinese&&state.GuideSectionId=="events"&&state.GuidePageId=="heli","language keeps section and page");
  string current=state.GuideToken;t.GuideAction(new ConsoleSystem.Arg{P=p,Args=new[]{token,"section","home"}});Check(state.GuideToken==current,"old token rejected");
  t.GuideAction(new ConsoleSystem.Arg{P=q,Args=new[]{current,"close"}});Check(state.MainPanelName!="","cross-player token rejected");
  t.GuideAction(new ConsoleSystem.Arg{P=null,Args=new[]{current,"close"}});Check(state.MainPanelName!="","server invocation rejected");
  t.Click(p,"section","daily");Check(state.GuidePageId=="daily","new section selects first visible page");
  t.Click(p,"page","titles");Check(state.GuidePageId=="titles","secondary page navigation");
  current=state.GuideToken;t.GuideAction(new ConsoleSystem.Arg{P=p,Args=new[]{current,"language","zh"}});Check(state.GuideToken==current&&!state.Chinese,"rapid click throttled");
  t.Click(p,"close");Check(state.MainPanelName==""&&state.GuideToken=="","close invalidates session");
  t.GuideAction(new ConsoleSystem.Arg{P=p,Args=new[]{current,"section","home"}});Check(state.MainPanelName=="","closed session stays closed");
  state.GuideSectionId="events";state.GuidePageId="heli";t.DrawGuide(p,state);
  t.plugins.Items["HeliChallenge"].IsLoaded=false;t.DrawGuide(p,state);Check(state.GuidePageId!="heli","unloaded dependency cannot retain page");
  first.OxideGroup="restricted";t.Permission.Allowed=false;Check(!t.GuideSections(p).Contains(first),"section group checked");first.OxideGroup="";
  var target=all[1].Pages[0];target.OxideGroup="restricted";Check(!t.GuidePages(p,all[1]).Contains(target),"page group checked");target.OxideGroup="";
  p.Dead=true;t.Click(p,"language","zh");Check(state.MainPanelName=="","death clears UI");p.Dead=false;
  CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");Check(GuideAnchor(.1f,.9f)=="0.1 0.9","locale-independent coordinates");
  if(args.Length>1)File.WriteAllText(args[1],JsonSerializer.Serialize(layouts,new JsonSerializerOptions{IncludeFields=true}));
  Console.WriteLine(checks+" guide behavior / generated-layout checks passed (player/UI stand-ins; not Rust client acceptance).");
 }
}
'''

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    parser.add_argument('--layout-output',type=Path,help='Optional generated CUI snapshots for local layout previews')
    args=parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='server-info-tests-') as folder:
        work=Path(folder)
        (work/'Program.cs').write_text(CODE)
        (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable><NoWarn>0649</NoWarn></PropertyGroup></Project>')
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        command=[args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(ROOT/'config-templates/server-info/ServerInfo.json')]
        if args.layout_output: command.append(str(args.layout_output.resolve()))
        subprocess.run(command,check=True)
if __name__=='__main__':main()
