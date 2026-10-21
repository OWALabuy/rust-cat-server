#!/usr/bin/env python3
"""Exercise production daily reward indexes and ordering against large history."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.Linq;using System.Collections.Generic;using System.Globalization;using Newtonsoft.Json;
class BasePlayer{}static class SaveRestore{public static string WipeId="wipe-A";}
class CountingList<T>:List<T>{public static int Visits;public new IEnumerator<T> GetEnumerator(){foreach(var item in (List<T>)this){Visits++;yield return item;}}}
class Test{
 private readonly Dictionary<long,int> claimPositions=new(),ticketPositions=new();
 void DirtyClaim(Claim c){}void DirtyTicket(Ticket t){}void DirtyRecord(ulong id){}
 const int ShanghaiOffsetHours=8;Settings settings=new();SavedData data=new();string Msg(string key,BasePlayer p)=>key;
 MEMBERS
 static int checks;static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static Reward RewardItem()=>new(){Shortname="scrap",Amount=500,NameZh="scrap",NameEn="scrap"};
 static void Main(){var p=new Test();var now=new DateTime(2026,10,21,10,0,0,DateTimeKind.Utc);for(long id=1;id<=100000;id++){p.data.Claims.Add(new(){Id=id,PlayerId=(ulong)(id%1000+1),Shortname="scrap",Amount=1,State="paid",Source="draw-"+id});p.data.Tickets.Add(new(){Id=id,PlayerId=(ulong)(id%1000+1),DrawClaimId=id,ExpiresUtc=now.AddDays(-1)});}p.data.NextClaimId=p.data.NextTicketId=100001;p.RebuildDailyIndexes(now);
 Check(p.unpaidByPlayer.Count==0&&p.availableByPlayer.Count==0&&p.pendingByPlayer.Count==0,"100000 completed claims/tickets are excluded from live indexes");CountingList<Claim>.Visits=CountingList<Ticket>.Visits=0;
 var claim=p.CreateClaim(123,"playtime-30-"+p.DayKey(now),RewardItem(),now);Check(p.FixedClaimState(123,p.DayKey(now),30,null)=="Pending"&&p.claimCounts[123].Pending==1,"new fixed reward has direct source lookup and exact pending count");p.SetClaimState(claim,"delivering");Check(p.claimCounts[123].Pending==0&&p.claimCounts[123].Review==1,"intent transition updates both counters");p.SetClaimState(claim,"paid");Check(!p.unpaidByPlayer.ContainsKey(123)&&p.claimCounts[123].Review==0&&p.FixedClaimState(123,p.DayKey(now),30,null)=="Paid","paid record retires from work but retains fixed reward status");p.SetClaimState(claim,"paid");Check(p.claimCounts[123].Pending==0&&p.claimCounts[123].Review==0,"duplicate state transition does not decrement twice");
 var first=p.CreateClaim(123,"draw-new",RewardItem(),now);var second=p.CreateClaim(123,"another",RewardItem(),now);Check(p.UnpaidClaims(123).Select(c=>c.Id).SequenceEqual(new[]{second.Id,first.Id})&&p.UnpaidClaims(123,true).First()==first,"UI shows newest first, collection preserves oldest-first order");Check(p.LatestDrawClaim(123)==first,"latest draw is exact cached record");p.SetClaimState(claim,"pending");Check(p.LatestDrawClaim(123)==first,"review of an older claim cannot replace latest draw");
 p.AddTicket(123,"sign",now);var normal=p.OldestTicket(123,now);Check(p.AvailableTickets(123,now)==1&&normal.Source=="sign","normal ticket indexes without historical scan");var expiry=normal.ExpiresUtc;Check(p.AvailableTickets(123,expiry)==0&&p.OldestTicket(123,expiry)==null,"expiry equality is unavailable");Check(p.AvailableTickets(123,expiry.AddTicks(-1))==1,"UTC correction backwards rebuilds original expiry semantics");p.AvailableTickets(123,now);Check(CountingList<Ticket>.Visits==200002,"two explicit UTC rollbacks each rebuild the ticket index once");CountingList<Ticket>.Visits=0;
 var gift=new EventGift{Id="summer-item-ticket-camp"};string key=EventKey(gift,123);var eventClaim=p.CreateClaim(123,"event-"+key+"-item-0",RewardItem(),now);p.settings.MaxTickets=1;p.GrantEventTicket(123,"event-"+key+"-ticket-0",new DrawGrant{Count=1,LifetimeResetCycles=3},now);Check(p.PendingTickets(123)==1&&p.EventPendingCount(gift,123)==2,"event keys containing item/ticket text retain exact claim and deferred-ticket association");
 normal.DrawClaimId=first.Id;p.IndexTicket(normal);Check(p.ActivateTickets(123,now)&&p.PendingTickets(123)==0&&p.AvailableTickets(123,now)==1&&p.EventPendingCount(gift,123)==1,"spending one ticket activates next reserved event ticket and updates event count");var activated=p.OldestTicket(123,now);Check(activated.ExpiresUtc==p.NextResetUtc(now).AddDays(2),"event ticket lifetime starts at activation, not original reward date");p.SetClaimState(eventClaim,"paid");Check(p.EventPendingCount(gift,123)==0&&p.EventClaims(key).Single()==eventClaim,"completed event reward remains visible without pending count");
 bool correct=true;for(int i=0;i<1000;i++)correct&=p.AvailableTickets(456,now)==0&&p.PendingTickets(456)==0&&p.UnpaidClaims(456).Count()==0;Check(correct,"1000 unrelated-player lookups ignore global history");
 Check(CountingList<Claim>.Visits==0,"normal claim queries/state updates never enumerate global claim history");
 // Queries after explicit UTC correction again use only live indexes.
 Check(CountingList<Ticket>.Visits==0,"ordinary ticket queries never enumerate global history");
 // A large cohort expires while offline; maintenance processes at most 128 and leaves persistent tickets untouched.
 p=new Test();for(long id=1;id<=1000;id++)p.data.Tickets.Add(new(){Id=id,PlayerId=(ulong)id,ExpiresUtc=now.AddHours(1)});p.data.NextTicketId=1001;p.RebuildDailyIndexes(now);CountingList<Ticket>.Visits=0;p.PruneTicketIndex(now.AddHours(2));Check(p.ticketExpiry.Count==872&&p.data.Tickets.Count==1000&&CountingList<Ticket>.Visits==0,"expiry maintenance visits at most 128 indexed deadlines and preserves history");for(int i=0;i<7;i++)p.PruneTicketIndex(now.AddHours(2));Check(p.ticketExpiry.Count==0&&p.availableByPlayer.Count==0,"later maintenance drains expired offline indexes");
 p=new Test();p.settings.MaxTickets=3;p.RebuildDailyIndexes(now);for(int i=0;i<10;i++)p.GrantEventTicket(123,"event-event|wipe-A|123-ticket-"+i,new DrawGrant{LifetimeResetCycles=3},now);Check(p.AvailableTickets(123,now)==3&&p.PendingTickets(123)==7,"activation obeys original cap and retains all pending grants");var used=p.OldestTicket(123,now);used.DrawClaimId=100;p.IndexTicket(used);Check(p.ActivateTickets(123,now)&&p.AvailableTickets(123,now)==3&&p.PendingTickets(123)==6,"consume/replenish maintains exact cap");
 var saved=JsonConvert.SerializeObject(p.data);p.data=JsonConvert.DeserializeObject<SavedData>(saved);p.RebuildDailyIndexes(now);Check(p.AvailableTickets(123,now)==3&&p.PendingTickets(123)==6,"persistent data rebuilds identical ticket state");
 p.data.Tickets.Add(p.data.Tickets[0]);bool denied=false;try{p.RebuildDailyIndexes(now);}catch{denied=true;}Check(denied,"duplicate persisted ticket IDs refuse ambiguous index construction");
 Console.WriteLine("PASS: "+checks+" production daily index/history/state/order/expiry checks");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/DailyRewards.cs').read_text();classes=('Reward','Settings','EventGift','EventSchedule','EventPolicy','EventTheme','EventCopy','EventWords','EventRewards','DrawGrant','SignInDay','PlayerRecord','Ticket','Claim','SavedData','ClaimCounts');names=('EventSourceKey','IndexNewClaim','AddUnpaidClaim','SetClaimState','UnpaidClaims','EventClaims','IndexTicket','TrimTicketSets','RebuildTicketIndexes','RefreshTicketClock','AvailableTicketSet','PruneTicketIndex','RebuildDailyIndexes','PendingTickets','AvailableTickets','OldestTicket','ActivateTickets','NextResetUtc','CreateClaim','AddTicket','GrantEventTicket','EventPendingCount','LatestDrawClaim','FixedClaimState','Record')
    import re
    pieces=[helper.member(source,'private sealed class '+name)for name in classes]
    for name in names:
        match=re.search(r'^        private (?:static )?[^\n]+\b'+name+r'\(',source,re.M);pieces.append(helper.member(source,source[match.start():source.index('(',match.start())+1].strip()))
    for name in ('DayKey','EventKey'):
        pieces.append(re.search(r'^        private (?:static )?[^\n]+\b'+name+r'\([^;]+;',source,re.M).group())
    fields=source.split('// BEGIN DAILY LIVE INDEXES')[1].split('// END DAILY LIVE INDEXES')[0];fields=fields[fields.index('        private readonly'):];pieces.append(fields);members='\n'.join(pieces).replace('public List<Ticket> Tickets = new List<Ticket>();','public CountingList<Ticket> Tickets = new CountingList<Ticket>();').replace('public List<Claim> Claims = new List<Claim>();','public CountingList<Claim> Claims = new CountingList<Claim>();');members=members.replace('private Settings settings;','')
    with tempfile.TemporaryDirectory(prefix='daily-index-tests-')as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',members));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'));(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
