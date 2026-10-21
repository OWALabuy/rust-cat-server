#!/usr/bin/env python3
"""Production night-vote scheduling and majority tests with counted player/sky stand-ins."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',Path(__file__).with_name('test-zao-pills-rewards.py'));helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.Collections.Generic;using System.Linq;
class JsonPropertyAttribute:Attribute{public JsonPropertyAttribute(string key){}}
class BasePlayer{public ulong userID;public bool IsConnected=true,IsNpc;public List<string> Replies=new();public static List<BasePlayer> activePlayerList=new();}
class TOD_Sky{public static TOD_Sky Instance;public bool IsNight;public float SunsetTime=18;public CycleData Cycle=new();public Parts Components=new();public class Parts{public TimeData Time=new();}public class TimeData{public event Action OnSunset;public void Sunset()=>OnSunset?.Invoke();}public class CycleData{DateTime date=new DateTime(2026,10,22,15,0,0);public Action Changed;public DateTime DateTime{get=>date;set{date=value;Changed?.Invoke();}}public float Hour=>(float)date.TimeOfDay.TotalHours;}}
static class ConsoleSystem{public class Arg{public object Connection;public string Reply;public void ReplyWith(string value){Reply=value;}}}
class Test{
 VoteConfig settings=new();HashSet<ulong> yesVotes=new();DateTime voteDate=DateTime.MinValue;bool voteOpen,skySubscribed,countScheduled;int voteGeneration;int logs,errors;
 class Scheduler{public List<(float Delay,Action Run)> Jobs=new();public int EveryCalls;public void Once(float delay,Action action){Jobs.Add((delay,action));}public void Every(float delay,Action action){EveryCalls++;}public void Drain(){int guard=1000;while(Jobs.Count>0&&guard-->0){var job=Jobs[0];Jobs.RemoveAt(0);job.Run();}if(guard<=0)throw new Exception("unbounded callbacks");}}
 Scheduler timer=new();void PrintError(string value){errors++;}void Puts(string value){logs++;}void Say(BasePlayer player,string key,params object[] values){player.Replies.Add(key+":"+string.Join(",",values));}
 MEMBERS
 static int checks;static void Check(bool yes,string label){checks++;if(!yes)throw new Exception(label);}
 static Test Open(int count){BasePlayer.activePlayerList=Enumerable.Range(1,count).Select(id=>new BasePlayer{userID=(ulong)id}).ToList();TOD_Sky.Instance=new TOD_Sky();var p=new Test();p.OnServerInitialized();return p;}
 static int Count(string key)=>BasePlayer.activePlayerList.Sum(player=>player.Replies.Count(reply=>reply.StartsWith(key+":")));
 static void Main(){
 var p=Open(300);Check(p.voteOpen&&p.RequiredVotes()==150&&Count("OpenV2")==300,"one opening reaches each eligible player");
 for(int i=0;i<100;i++)p.VoteDay(BasePlayer.activePlayerList[i],"vt",null);
 Check(p.yesVotes.Count==100&&p.timer.Jobs.Count==1&&Count("Count")==0,"100 burst votes coalesce into one pending count broadcast");p.timer.Drain();Check(Count("Count")==300&&p.voteOpen,"latest count emits once to 300 players instead of 100 times");
 p.VoteDay(BasePlayer.activePlayerList[0],"vt",null);Check(p.yesVotes.Count==100&&BasePlayer.activePlayerList[0].Replies.Last().StartsWith("AlreadyVoted:"),"duplicate vote cannot inflate majority");
 var before=TOD_Sky.Instance.Cycle.DateTime;TOD_Sky.Instance.Cycle.Changed=()=>TOD_Sky.Instance.Components.Time.Sunset();
 for(int i=100;i<150;i++)p.VoteShort(BasePlayer.activePlayerList[i],"vt",Array.Empty<string>());
 Check(!p.voteOpen&&p.logs==1&&TOD_Sky.Instance.Cycle.DateTime==before.Date.AddDays(1).AddHours(9)&&Count("SkippedV2")==300&&Count("Failed")==0,"threshold immediately advances next morning before synchronous sunset callback");p.timer.Drain();Check(Count("Count")==300,"obsolete pending count never follows terminal success");
 p=Open(301);Check(p.RequiredVotes()==151,"odd online majority rounds up");var npc=new BasePlayer{userID=9000,IsNpc=true};var gone=new BasePlayer{userID=9001,IsConnected=false};BasePlayer.activePlayerList.Add(npc);BasePlayer.activePlayerList.Add(gone);Check(p.OnlineCount()==301,"NPC and disconnected accounts do not affect majority");p.VoteDay(npc,"vt",null);p.VoteDay(gone,"vt",null);Check(p.yesVotes.Count==0,"NPC and offline commands cannot vote");
 p=Open(10);for(int i=0;i<4;i++)p.VoteDay(BasePlayer.activePlayerList[i],"vt",null);for(int i=8;i<10;i++){var player=BasePlayer.activePlayerList[i];p.OnPlayerDisconnected(player,"");player.IsConnected=false;}
 Check(p.voteOpen&&p.timer.Jobs.Count==1,"disconnect burst shares outstanding recount");p.timer.Drain();Check(!p.voteOpen&&p.logs==1&&Count("SkippedV2")==8,"updated online population triggers one deferred majority transition");
 p=Open(300);for(int i=0;i<100;i++){var player=BasePlayer.activePlayerList[i];p.OnPlayerDisconnected(player,"");player.IsConnected=false;}Check(p.timer.Jobs.Count==1,"100 disconnects do not enqueue 100 all-player recounts");p.timer.Drain();Check(Count("Count")==200,"disconnect recount emits one latest count to remaining players");
 p=Open(10);p.VoteDay(BasePlayer.activePlayerList[0],"vt",null);p.AtSunset();p.timer.Drain();Check(!p.voteOpen&&Count("Failed")==10&&Count("Count")==0,"sunset invalidates pending counts and fails once");p.AtSunset();Check(Count("Failed")==10,"duplicate sunset is inert");
 p=Open(10);p.VoteDay(BasePlayer.activePlayerList[0],"vt",null);p.AtSunset();TOD_Sky.Instance.Cycle.DateTime=TOD_Sky.Instance.Cycle.DateTime.AddDays(1);p.CheckTime();p.VoteDay(BasePlayer.activePlayerList[1],"vt",null);Check(p.timer.Jobs.Count==2&&p.countScheduled,"new day has its own pending count despite old callback");var old=p.timer.Jobs[0];p.timer.Jobs.RemoveAt(0);old.Run();Check(p.countScheduled&&Count("Count")==0,"old generation cannot reset new generation's scheduling flag");p.timer.Drain();Check(Count("Count")==10,"only new vote count is broadcast");
 p=Open(10);p.VoteDay(BasePlayer.activePlayerList[0],"vt",null);p.Unload();p.timer.Drain();TOD_Sky.Instance.Components.Time.Sunset();Check(!p.voteOpen&&p.yesVotes.Count==0&&Count("Count")==0&&Count("Failed")==0,"unload invalidates delayed work and unsubscribes sky");
 p=Open(0);Check(!p.voteOpen&&p.timer.Jobs.Count==0,"empty server never opens vote");p=Open(10);p.AtSunset();p.CheckTime();Check(!p.voteOpen,"same date cannot reopen ended vote");TOD_Sky.Instance.Cycle.DateTime=TOD_Sky.Instance.Cycle.DateTime.AddDays(1).Date.AddHours(14);p.CheckTime();Check(!p.voteOpen,"before configured lead window remains closed");TOD_Sky.Instance.Cycle.DateTime=TOD_Sky.Instance.Cycle.DateTime.Date.AddHours(15);p.CheckTime();Check(p.voteOpen,"exact opening boundary accepts next day");TOD_Sky.Instance.IsNight=true;p.CheckTime();Check(!p.voteOpen,"night transition closes even without native sunset event");
 p=Open(10);var actor=BasePlayer.activePlayerList[0];p.VoteDay(actor,"vt",new[]{"status"});p.VoteDay(actor,"vt",new[]{"bad"});Check(p.yesVotes.Count==0&&actor.Replies.Any(reply=>reply.StartsWith("StatusV2:"))&&actor.Replies.Last().StartsWith("UsageV2:"),"status and invalid arguments never vote");var arg=new ConsoleSystem.Arg{Connection=new object()};p.StatusCommand(arg);Check(arg.Reply==null,"status command is server console only");arg.Connection=null;p.StatusCommand(arg);Check(arg.Reply.Contains("required=5"),"server status reports actual majority");
 p=Open(10);var joined=new BasePlayer{userID=11};BasePlayer.activePlayerList.Add(joined);p.OnPlayerConnected(joined);p.timer.Drain();Check(joined.Replies.Single()=="OpenV2:6","joined player receives current threshold after existing delay");var leaving=new BasePlayer{userID=12};BasePlayer.activePlayerList.Add(leaving);p.OnPlayerConnected(leaving);leaving.IsConnected=false;p.timer.Drain();Check(leaving.Replies.Count==0,"departed player never receives delayed join prompt");
 TOD_Sky.Instance=null;p=new Test();p.OnServerInitialized();Check(p.errors==1&&!p.voteOpen&&p.timer.EveryCalls==0,"missing sky does not schedule work");TOD_Sky.Instance=new TOD_Sky();p.settings.Enabled=false;p.CheckTime();Check(!p.voteOpen,"disabled configuration cannot open vote");
 Console.WriteLine("PASS: "+checks+" production night-vote burst/lifecycle/majority checks; no live time changes");
 }
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/NightVote.cs').read_text();names=('private sealed class VoteConfig','private void OnServerInitialized(','private void Unload(','private void CheckTime(','private void VoteShort(','private void VoteDay(','private void OnPlayerDisconnected(','private void OnPlayerConnected(','private void ScheduleCount(','private void CloseVote(','private void CheckMajority(','private void AtSunset(','private void StatusCommand(','private int OnlineCount(','private int RequiredVotes(','private void Announce(');pieces='\n'.join(helper.member(source,name) for name in names)
    with tempfile.TemporaryDirectory(prefix='night-vote-tests-')as folder:
        work=Path(folder);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',pieces));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
