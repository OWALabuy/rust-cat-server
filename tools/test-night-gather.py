#!/usr/bin/env python3
"""Check the production night-gather multiplier with item/player/sky stand-ins."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
SOURCE=(ROOT/'src/plugins/NightGather.cs').read_text()
def extract(pattern):
    m=re.search(pattern,SOURCE,re.M)
    if not m:raise ValueError(pattern)
    start=m.start();opening=SOURCE.index('{',start);end=opening+1;depth=1
    while depth:
        depth+=(SOURCE[end]=='{')-(SOURCE[end]=='}');end+=1
    return SOURCE[start:end]
CONFIG=re.sub(r'\[JsonProperty\([^\n]+\)\]\s*','',extract(r'^        private sealed class GatherConfig'))
APPLY=extract(r'^        private void ApplyNightMultiplier\(')
CODE='''using System;using System.Linq;
using System.Collections.Generic;
namespace UnityEngine{static class Time{public static int frameCount;}}
class BasePlayer {public ulong userID;public string UserIDString=>userID.ToString();public bool IsConnected=true,IsNpc;public List<string> Replies=new();public static List<BasePlayer> activePlayerList=new();}
class Definition {public string shortname;}
class Item {public Definition info;public int amount;}
class TOD_Sky {public static TOD_Sky Instance;public bool IsNight;}
class Test {
'''+CONFIG+'''
 GatherConfig settings=new GatherConfig();HashSet<string> affectedItems;
'''+APPLY+SOURCE.split('// BEGIN NIGHT GATHER ANNOUNCEMENT')[1].split('// END NIGHT GATHER ANNOUNCEMENT')[0]+extract(r'^        private void CheckDayNight\(')+'''
 bool? lastNight;class Language{public string GetLanguage(string id)=>ulong.Parse(id)%2==0?"zh-CN":"en";}Language lang=new();int sent;void SendReply(BasePlayer p,string text){p.Replies.Add(text);sent++;}
 class Scheduler{public Queue<Action> Jobs=new();public void Once(float delay,Action action){Jobs.Enqueue(action);}public void Step(){UnityEngine.Time.frameCount++;Jobs.Dequeue()();}public void Drain(){int remaining=10000;while(Jobs.Count>0&&remaining-->0)Step();if(Jobs.Count>0)throw new Exception("unbounded announcements");}}Scheduler timer=new();
 static int checks;static void Check(bool ok,string label){checks++;if(!ok)throw new Exception(label);}
 static void Main(){var t=new Test();t.affectedItems=new HashSet<string>(t.settings.Shortnames);var p=new BasePlayer();
 Check(t.settings.NightMultiplier==5,"source default is 5x");
 foreach(var night in new[]{false,true})foreach(var name in new[]{"wood","stones","metal.ore","sulfur.ore","hq.metal.ore","hemp","scrap"}){
  TOD_Sky.Instance=new TOD_Sky{IsNight=night};var item=new Item{info=new Definition{shortname=name},amount=100};t.ApplyNightMultiplier(p,item);
  Check(item.amount==(night&&t.affectedItems.Contains(name)?500:100),"scope and rate "+name+night);
 }
 var n=new Item{info=new Definition{shortname="wood"},amount=10};TOD_Sky.Instance=new TOD_Sky{IsNight=true};t.settings.Enabled=false;t.ApplyNightMultiplier(p,n);Check(n.amount==10,"disabled");t.settings.Enabled=true;
 p.IsConnected=false;t.ApplyNightMultiplier(p,n);Check(n.amount==10,"disconnected");p.IsConnected=true;
 TOD_Sky.Instance=null;t.ApplyNightMultiplier(p,n);Check(n.amount==10,"missing sky");TOD_Sky.Instance=new TOD_Sky{IsNight=true};
 n.amount=int.MaxValue;t.ApplyNightMultiplier(p,n);Check(n.amount==int.MaxValue,"no integer overflow");
 n.amount=0;t.ApplyNightMultiplier(p,n);Check(n.amount==0,"zero amount");
 t.ApplyNightMultiplier(null,n);t.ApplyNightMultiplier(p,null);Check(true,"null inputs do not throw");

 BasePlayer.activePlayerList=Enumerable.Range(1,1000).Select(id=>new BasePlayer{userID=(ulong)id}).ToList();t=new Test();t.affectedItems=new HashSet<string>(t.settings.Shortnames);foreach(var audience in BasePlayer.activePlayerList)t.IndexDayPlayer(audience);t.lastNight=false;TOD_Sky.Instance=new TOD_Sky{IsNight=true};t.CheckDayNight();Check(t.sent==0&&t.timer.Jobs.Count==1,"day transition queues one constant-size announcement without eager per-player work");n=new Item{info=new Definition{shortname="wood"},amount=10};t.ApplyNightMultiplier(BasePlayer.activePlayerList[0],n);Check(n.amount==50,"gathering multiplier changes immediately while announcements wait");int frames=0;while(t.timer.Jobs.Count>0){int before=t.sent;t.timer.Step();Check(t.sent-before<=16,"one announcement slice sends at most16 replies");frames++;}Check(frames>=63&&t.sent==1000&&BasePlayer.activePlayerList.All(x=>x.Replies.Count==1)&&BasePlayer.activePlayerList[0].Replies[0].StartsWith("Night")&&BasePlayer.activePlayerList[1].Replies[0].StartsWith("夜晚"),"1000 recipients receive exactly one announcement in their language");
 TOD_Sky.Instance.IsNight=false;t.CheckDayNight();t.timer.Step();int dayCount=t.sent;TOD_Sky.Instance.IsNight=true;t.CheckDayNight();while(t.timer.Jobs.Count>0){int before=t.sent;t.timer.Step();Check(t.sent-before<=16,"a superseding transition retains the per-frame budget");}Check(t.sent==dayCount+1000&&BasePlayer.activePlayerList.All(x=>x.Replies.Last().StartsWith(x.userID%2==0?"夜晚":"Night")),"superseded day work is cancelled and latest night reaches every current player");
 TOD_Sky.Instance.IsNight=false;t.CheckDayNight();foreach(var departing in BasePlayer.activePlayerList.Take(900).ToArray()){t.OnPlayerDisconnected(departing,"");BasePlayer.activePlayerList.Remove(departing);}t.timer.Drain();Check(BasePlayer.activePlayerList.All(x=>x.Replies.Count(r=>r.StartsWith("白天")||r.StartsWith("Day"))<=2),"shrinking the audience cannot repeatedly send the same transition to surviving players");
 TOD_Sky.Instance.IsNight=true;t.CheckDayNight();int beforeUnload=t.sent;t.Unload();t.timer.Drain();Check(t.sent==beforeUnload&&t.dayRecipients.Count==0&&t.dayAudience.Count==0&&t.dayAnnouncementRemaining==0,"unload releases current audience state and stops queued replies");


 BasePlayer.activePlayerList=Enumerable.Range(1,1000).Select(id=>new BasePlayer{userID=(ulong)id}).ToList();t=new Test();foreach(var audience in BasePlayer.activePlayerList)t.IndexDayPlayer(audience);t.BeginDayAnnouncement(true);t.timer.Step();int firstSlice=t.sent;Check(firstSlice>0&&firstSlice<=16,"actual pending announcement executes one bounded initial slice");var deliveredPrefix=BasePlayer.activePlayerList.Take(Math.Min(2,firstSlice)).ToArray();foreach(var leaving in deliveredPrefix){t.OnPlayerDisconnected(leaving,"");BasePlayer.activePlayerList.Remove(leaving);}t.timer.Drain();Check(BasePlayer.activePlayerList.All(x=>x.Replies.Count==1)&&t.sent==1000,"removing a delivered prefix across real production slices cannot skip the still-online middle recipients");
 var obsolete=BasePlayer.activePlayerList[0];var freshBody=new BasePlayer{userID=obsolete.userID};int audienceCount=t.dayAudience.Count;t.OnPlayerConnected(freshBody);t.OnPlayerDisconnected(obsolete,"old connection");Check(ReferenceEquals(t.dayRecipients[freshBody.userID].Player,freshBody)&&t.dayAudience.Count==audienceCount,"stale disconnect preserves a replacement's exact audience slot");t.OnPlayerDisconnected(freshBody,"current connection");Check(t.dayAudience.Count==audienceCount-1&&!t.dayRecipients.ContainsKey(freshBody.userID),"current disconnect retires both audience indexes");
 Console.WriteLine(checks+" production NightGather scope/rate checks passed (stand-ins; not in-game gathering acceptance).");
 }}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='night-gather-tests-') as folder:
        work=Path(folder);(work/'Program.cs').write_text(CODE)
        (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings></PropertyGroup></Project>')
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
