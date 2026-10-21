#!/usr/bin/env python3
"""Production smoking UI members with a counted in-memory CUI surface, never a live client."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('smoke',Path(__file__).with_name('test-zao-pills-smoking.py'));smoke=importlib.util.module_from_spec(spec);spec.loader.exec_module(smoke)
UI=r'''
enum TextAnchor{MiddleCenter}
class Rect{public string AnchorMin,AnchorMax;}
class CuiPanel{public Data Image=new();public Rect RectTransform=new();public bool CursorEnabled,KeyboardEnabled;public class Data{public string Color,Sprite;public bool BlocksRaycast;}}
class CuiLabel{public Data Text=new();public Rect RectTransform=new();public class Data{public string Text,Color;public int FontSize;public TextAnchor Align;}}
class CuiElementContainer{public List<(object Element,string Parent,string Name)> Rows=new();public void Add(object element,string parent,string name=null){Rows.Add((element,parent,name));}}
static class CuiHelper{public static int Adds,Destroys;public static bool Fail;public static Dictionary<(ulong,string),CuiElementContainer> Active=new();public static CuiElementContainer Last;
 public static bool AddUi(BasePlayer player,CuiElementContainer ui){Adds++;if(Fail)return false;Last=ui;foreach(var row in ui.Rows)if(row.Name!=null)Active[(player.userID,row.Name)]=ui;return true;}
 public static void DestroyUi(BasePlayer player,string name){Destroys++;Active.Remove((player.userID,name));}public static void Counters(){Adds=Destroys=0;}}
'''
TESTS=r'''
 private const string SmokingStatusPanel="ZaoPills.Smoking.Status",SmokingDizzyPanel="ZaoPills.Smoking.Dizziness";
 private HashSet<ulong> smokingDizzyShown=new();private int clockReads;
 private void SurfaceReset(){BasePlayer.activePlayerList.Clear();smokingUiKeys.Clear();smokingDizzyShown.Clear();smokingStore=new SmokingStore();smokingClocks.Clear();smokingDirtyPlayers.Clear();ready=smokingReady=true;CuiHelper.Active.Clear();CuiHelper.Fail=false;CuiHelper.Counters();UnityEngine.Time.realtimeSinceStartup=0;}
 private void TestSurface(){SurfaceReset();for(ulong id=100;id<1100;id++)BasePlayer.activePlayerList.Add(new BasePlayer{userID=id});clockReads=0;SmokingTick();
 Check(clockReads==1000&&CuiHelper.Adds==0&&CuiHelper.Destroys==0&&smokingUiKeys.Count==0,"1000 ordinary players settle clocks once without CUI RPCs or empty UI cache rows");
 var player=Player(max:10000);BasePlayer.activePlayerList.Add(player);CuiHelper.Counters();SmokingTick();Check(CuiHelper.Adds==1&&CuiHelper.Destroys==0&&!smokingDizzyShown.Contains(1),"held cigarette shows one status panel without spurious dizziness");
 var panel=CuiHelper.Active[(1,SmokingStatusPanel)];var text=((CuiLabel)panel.Rows.Single(row=>row.Element is CuiLabel).Element).Text;Check(text.Text.Contains("8/8")&&text.FontSize==14&&((CuiPanel)panel.Rows[0].Element).RectTransform.AnchorMin=="0.32 0.19","existing charge text, typography and anchors remain intact in preview");
 CuiHelper.Counters();for(int i=0;i<100;i++)SmokingTick();Check(CuiHelper.Adds==0&&CuiHelper.Destroys==0,"unchanged held status never redraws");CuiHelper.Counters();Check(TrySmokingPuff(player,player.Active)&&CuiHelper.Adds==2&&CuiHelper.Destroys==1&&smokingDizzyShown.Contains(1),"puff draws one visible tint and replaces status once");
 var tint=CuiHelper.Active[(1,SmokingDizzyPanel)];Check(tint.Rows.Count==3&&((CuiPanel)tint.Rows[0].Element).Image.Color=="0.23 0.17 0.07 0.38"&&((CuiPanel)tint.Rows[2].Element).RectTransform.AnchorMin=="0 0.88","static tint and edge geometry are preserved");
 CuiHelper.Counters();for(int i=0;i<100;i++)SmokingTick();Check(CuiHelper.Adds==0&&CuiHelper.Destroys==0,"active tint and unchanged counters do not redraw");
 UnityEngine.Time.realtimeSinceStartup=1;CuiHelper.Counters();SmokingTick();Check(CuiHelper.Adds==1&&CuiHelper.Destroys==1&&smokingDizzyShown.Contains(1),"new second replaces only status, retaining same tint");
 CuiHelper.Counters();Check(SmokingClearDizziness(player)&&!smokingDizzyShown.Contains(1)&&CuiHelper.Adds==1&&CuiHelper.Destroys==2,"clearing dizziness removes tint once and updates cooldown status");
 UnityEngine.Time.realtimeSinceStartup=5;player.Active=new Item{Id="ordinary"};CuiHelper.Counters();SmokingTick();Check(CuiHelper.Adds==0&&CuiHelper.Destroys==1&&!smokingUiKeys.ContainsKey(1),"expired unheld state removes status and no empty cache row");CuiHelper.Counters();for(int i=0;i<100;i++)SmokingTick();Check(CuiHelper.Adds==0&&CuiHelper.Destroys==0,"idle state has no repeated teardown RPCs");
 player.Active=new Item{Id="huazi.q1"};CuiHelper.Counters();SmokingTick();player.Dead=true;CuiHelper.Counters();SmokingTick();Check(CuiHelper.Destroys==1,"death tears down visible status once");CuiHelper.Counters();for(int i=0;i<100;i++)SmokingTick();Check(CuiHelper.Destroys==0,"dead players do not repeat teardown");player.Dead=false;CuiHelper.Counters();SmokingTick();Check(CuiHelper.Adds==1,"respawn restores held-item status");
 smokingReady=false;CuiHelper.Counters();SmokingTick();Check(CuiHelper.Destroys==1,"module failure clears previously visible UI");CuiHelper.Counters();for(int i=0;i<100;i++)SmokingTick();Check(CuiHelper.Destroys==0&&CuiHelper.Adds==0,"disabled module does not flood UI destruction");
 SurfaceReset();player=new BasePlayer();CuiHelper.Active[(1,SmokingStatusPanel)]=new CuiElementContainer();CuiHelper.Active[(1,SmokingDizzyPanel)]=new CuiElementContainer();SmokingPlayerConnected(player);Check(CuiHelper.Destroys==2&&CuiHelper.Active.Count==0,"connect/startup force-clears stale client roots even without local cache");
 SurfaceReset();player=Player(amount:3,max:10000);CuiHelper.Fail=true;Check(!TrySmokingPuff(player,player.Active)&&player.health==10&&Count(player)==3&&player.Active.condition==100&&smokingDizzyShown.Count==0,"failed initial tint gives no healing or resource charge and records no shown state");
 Console.WriteLine("PASS: "+checks+" production smoking CUI preview/RPC/lifecycle/clock checks; client rendering pending");}
 public static void Main(string[]args){new ZaoPills(JObject.Parse(System.IO.File.ReadAllText(args[0]))).TestSurface();}}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/zao-pills/ZaoPills.Smoking.cs').read_text();writer=smoke.member(source,'private void WriteSmokingState(');source=source.replace(writer,'private void WriteSmokingState(ulong playerId=0,bool force=false)=>WriteJsonAtomically(SmokingStatePath,smokingStore);\n');fixture=smoke.FIXTURE
    for prefix in ('private bool ShowSmokingDizziness(','private void RenderSmokingUi(','private void DestroySmokingUi('):fixture=fixture.replace(smoke.member(fixture,prefix),'')
    fixture=fixture.replace('class ZaoPills {',UI+'\nclass ZaoPills {',1);members=smoke.production_members(source).replace('SmokingClock state; double prior;','clockReads++; SmokingClock state; double prior;');members+='\n'.join(smoke.member(source,prefix)for prefix in ('private void SmokingTick(','private bool ShowSmokingDizziness(','private void RenderSmokingUi(','private void DestroySmokingUi('))
    with tempfile.TemporaryDirectory(prefix='zao-smoking-ui-')as folder:
        work=Path(folder);(work/'Program.cs').write_text(fixture+members+TESTS);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll';(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(ROOT/'config-templates/zao-pills/ZaoPills.json')],check=True)
if __name__=='__main__':main()
