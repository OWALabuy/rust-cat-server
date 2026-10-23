#!/usr/bin/env python3
"""Exercise production TC repair methods with deterministic game/inventory doubles.

Usage: python3 tools/test-tc-repair.py [path/to/dotnet]
Requires .NET 8 SDK. This is not a Unity/Carbon or in-game integration test.
"""
import pathlib
import subprocess
import sys
import tempfile

source = (pathlib.Path(__file__).resolve().parents[1] / 'src/plugins/TcBatchUpgrade.cs').read_text()


def extract(marker):
    start = source.index(marker)
    brace = source.index('{', start)
    arrow = source.find('=>', start, brace)
    if arrow >= 0:
        return source[start:source.index(';', arrow) + 1]
    depth = 1
    end = brace + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end]


parts = '\n'.join(extract(marker) for marker in (
    'private class Job', 'private bool HasAccess(', 'private bool TryGetBuilding(',
    'private bool OwnsBlock(', 'private bool RepairEligible(', 'private bool RepairContextValid(',
    'private static bool RepairCoolingDown(', 'private static Dictionary<int, int> RepairCost(',
    'private static bool CanPay(', 'private static bool TakeIntoEscrow(',
    'private static void ReturnRepairEscrow(', 'private bool RepairBlock(',
    'private void StartRepair(', 'private void CancelPlayerJobs(',
))
parts = parts.replace('private void StartRepair(', 'private void StartRepairRaw(')
parts += source.split('// BEGIN TC PREPARATION', 1)[1].split('// END TC PREPARATION', 1)[0]
parts = parts.replace('TcBatchUpgrade', 'Tests')

code = r'''
using System;
using System.Linq;
using System.Collections.Generic;
struct Vector3 {
    public float x,y,z;
    public static Vector3 up => new Vector3{y=1}; public static Vector3 zero => new Vector3();
    public static Vector3 operator +(Vector3 a,Vector3 b)=>new Vector3{x=a.x+b.x,y=a.y+b.y,z=a.z+b.z};
    public static float Distance(Vector3 a,Vector3 b)=>MathF.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));
}
class Transform { public Vector3 position; }
class BuildingGrade { public enum Enum { Twigs, Wood, Stone, Metal, TopTier } }
class BuildingManager { public class Building {
    public uint ID=1; public BuildingPrivlidge Tc; public List<DecayEntity> decayEntities=new();
    public BuildingPrivlidge GetDominatingBuildingPrivilege()=>Tc;
} }
class ItemDefinition { public int itemid=1; }
class ItemAmount { public ItemDefinition itemDef=new(); public float amount=30; }
class Item {
    public ItemDefinition info=new(); public int amount; public bool Removed;
    public static int Consumed,Dropped;
    public bool MoveToContainer(Inventory inventory){if(inventory.Full)return false;inventory.itemList.Add(this);return true;}
    public void Drop(Vector3 p,Vector3 v){Dropped+=amount;}
    public void Remove(){if(!Removed){Consumed+=amount;Removed=true;}}
}
class Inventory {
    public List<Item> itemList=new(); public bool Full; public int Limit=int.MaxValue; public Action AfterTake;
    public int Take(List<Item> escrow,int id,int wanted){
        int taken=0;
        foreach(var item in itemList.Where(i=>i.info.itemid==id).ToList()){
            int n=Math.Min(Math.Min(wanted-taken,item.amount),Limit-taken);
            if(n<=0)break;
            item.amount-=n; taken+=n; escrow.Add(new Item{info=item.info,amount=n});
            if(item.amount==0)itemList.Remove(item);
        }
        AfterTake?.Invoke(); return taken;
    }
    public int Count=>itemList.Sum(i=>i.amount);
}
class Loot { public object entitySource; }
class PlayerInventory { public Loot loot=new(); }
class BasePlayer {
    public ulong userID=1,currentTeam=1; public string UserIDString=>userID.ToString();
    public bool IsConnected=true,Build=true; public Transform transform=new(); public PlayerInventory inventory=new();
    public bool CanBuild()=>Build; public void ChatMessage(string s){}
}
class BuildingPrivlidge {
    public bool IsDestroyed,Authed=true; public Transform transform=new(); public Inventory inventory=new();
    public BuildingManager.Building Building; public bool IsAuthed(BasePlayer p)=>Authed;
    public BuildingManager.Building GetBuilding()=>Building;
}
class RepairSettings { public bool enabled=true; }
class BaseCombatEntity {}
class DecayEntity : BaseCombatEntity {}
class BuildingBlock : DecayEntity {
    public object blockDefinition=new(); public bool IsDestroyed; public RepairSettings repair=new();
    public ulong OwnerID=1,skinID=10221; public uint customColour=7;
    public BuildingGrade.Enum grade=BuildingGrade.Enum.Metal;
    public Transform transform=new(); public BuildingManager.Building Building; public BuildingPrivlidge Tc;
    public float HP=75,Max=100,SecondsSinceAttacked=31,RequestedFraction; public bool ThrowHeal,ThrowNetwork;
    public List<ItemAmount> Recipe=new(){new ItemAmount()};
    public float health {get=>HP;set{if(ThrowHeal)throw new Exception("heal");HP=value;}}
    public float Health()=>HP;public float MaxHealth()=>Max; public float GetDamageRepairCooldown()=>30;
    public List<ItemAmount> RepairCost(float f){RequestedFraction=f;return Recipe;}
    public BuildingManager.Building GetBuilding()=>Building; public BuildingPrivlidge GetBuildingPrivilege()=>Tc;
    public void SendNetworkUpdateImmediate(){if(ThrowNetwork)throw new Exception("network");}
}
static class Mathf { public static int CeilToInt(float f)=>(int)Math.Ceiling(f); }
class Permission { public bool Allowed=true;public bool UserHasPermission(string a,string b)=>Allowed; }
class Team { public List<ulong> members=new(){1,2}; }
class RelationshipManager {
    public static RelationshipManager ServerInstance=new(); public Team Team=new();
    public Team FindTeam(ulong id)=>id==1?Team:null;
}
static class Interface {
    public static Func<object> Hook; public static object CallHook(string name,object a,object b)=>Hook?.Invoke();
}
class Harmony {}
static class Time { public static int frameCount; public static double realtimeSinceStartupAsDouble; }
static class World { public static uint Seed=1,Size=4000; }
static class SaveRestore { public static DateTime SaveCreatedTime=DateTime.UnixEpoch; public static string WipeId="w"; }
class Timer { public Queue<Action> Actions=new(); public void Once(float seconds,Action next)=>Actions.Enqueue(next); }
class Tests {
    class Settings { public bool AllowNativeTeamBlocks=true;public float MaxDistanceFromCupboard=5;public int MaxBlocksPerBuilding=500,BlocksPerBatch=10; }
    Settings settings=new(); Permission permission=new(); const string UsePermission="tcbatchupgrade.use";
    Timer timer=new(); int batchFrame=-1,blocksThisFrame,preparationsThisFrame; readonly System.Diagnostics.Stopwatch batchClock=new();
    const int NoContainerColour=-1;
    class Selection { public BuildingGrade.Enum Target; public ulong Skin; public int Colour; }
    Dictionary<ulong,Selection> selections=new(); Dictionary<ulong,string> notices=new();
    Dictionary<ulong,BuildingPrivlidge> openCupboards=new(); Dictionary<uint,Job> jobs=new();
    string Notice,EndReason; Job LastJob; int Errors;
    void Finish(Job j,string reason){jobs.Remove(j.Building.ID);EndReason=reason;}
    void ShowNotice(BasePlayer p,BuildingPrivlidge tc,string key,params object[] args){Notice=key;}
    string Message(string key,BasePlayer p,params object[] args)=>key;
    string Price(BasePlayer p,Dictionary<int,int> cost)=>"cost";
    void PrintError(string s){Errors++;}
    void Tick(Job job){LastJob=job;}
    bool AllowedSkin(BasePlayer p,BuildingGrade.Enum grade,ulong skin)=>true;
    bool ValidColour(BuildingGrade.Enum grade,ulong skin,int colour)=>true;
    bool IsContainerColour(BuildingGrade.Enum grade,ulong skin)=>false;
    string ColourName(BasePlayer p,int colour)=>"colour";
    void ShowUi(BasePlayer p,BuildingPrivlidge tc,int grade){}
    bool Eligible(BasePlayer p,BuildingPrivlidge tc,BuildingManager.Building building,BuildingBlock b,BuildingGrade.Enum target,ulong skin,int colour,bool reskin)=>
        !b.IsDestroyed&&b.Building==building&&b.Tc==tc&&OwnsBlock(p,b)&&(reskin?b.grade==target&&b.skinID!=skin:b.grade<target);
    Dictionary<int,int> Cost(BuildingBlock b,BuildingGrade.Enum target,ulong skin)=>new(){{1,10}};
    void Drain(){for(int i=0;timer.Actions.Count>0&&i<100000;i++){Time.frameCount++;Time.realtimeSinceStartupAsDouble+=0.01;timer.Actions.Dequeue()();}Check(timer.Actions.Count==0,"scheduler terminates");}
    void StartRepair(BasePlayer player,bool quote){StartRepairRaw(player,quote);Drain();}
''' + parts + r'''
    BasePlayer p; BuildingPrivlidge tc; BuildingBlock block; Job job;
    void Setup(){
        Item.Consumed=Item.Dropped=0;Interface.Hook=null;RelationshipManager.ServerInstance=new();
        p=new();tc=new();var building=new BuildingManager.Building{Tc=tc};tc.Building=building;
        block=new(){Building=building,Tc=tc};building.decayEntities.Add(block);
        tc.inventory.itemList.Add(new Item{amount=20});tc.inventory.itemList.Add(new Item{amount=80});
        p.inventory.loot.entitySource=tc;openCupboards[p.userID]=tc;cupboardPlayers[p.userID]=p;preparationInstance=this;preparationReady=true;runtimeSlot=new long[]{1};runtimeTicket=1;
        job=new(){Player=p,Cupboard=tc,Building=building,RepairOnly=true};jobs[building.ID]=job;
    }
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    void NoSpend(){Check(Item.Consumed==0&&block.HP==75,"no heal or consumption");}
    static void Run(string name,Action<Tests> action){var t=new Tests();t.Setup();action(t);Console.WriteLine("PASS: "+name);}
    static void Main(){
        Run("native quote, split stacks, exact payment and preserved skin",t=>{
            Check(t.RepairBlock(t.job,t.block),"continue");
            Check(t.block.HP==100&&t.tc.inventory.Count==70&&Item.Consumed==30,"paid once");
            Check(t.block.RequestedFraction==0.25f&&t.job.Spent[1]==30&&t.job.Upgraded==1,"quote and result");
            Check(t.block.grade==BuildingGrade.Enum.Metal&&t.block.skinID==10221&&t.block.customColour==7,"appearance");
            t.RepairBlock(t.job,t.block);Check(Item.Consumed==30&&t.job.Upgraded==1,"full block cannot charge twice");
        });
        Run("insufficient materials",t=>{t.tc.inventory.itemList.Clear();t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.job.MissingMaterials==1,"missing");});
        Run("partial extraction refunds",t=>{t.tc.inventory.Limit=10;t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.tc.inventory.Count==100,"refund partial");});
        Run("extraction exception refunds",t=>{t.tc.inventory.AfterTake=()=>throw new Exception("inventory hook");t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.tc.inventory.Count==100&&t.Errors==1,"refund after exception");});
        Run("exact cooldown boundary",t=>{t.block.SecondsSinceAttacked=30;t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.job.RecentlyDamaged==1,"cooldown");});
        Run("non-null repair hook veto",t=>{Interface.Hook=()=>false;t.RepairBlock(t.job,t.block);t.NoSpend();});
        Run("current teammate",t=>{t.block.OwnerID=2;t.RepairBlock(t.job,t.block);Check(t.block.HP==100,"team repair");});
        Run("neighbor sharing TC",t=>{t.block.OwnerID=3;t.RepairBlock(t.job,t.block);t.NoSpend();});
        Run("unowned block",t=>{t.block.OwnerID=0;t.RepairBlock(t.job,t.block);t.NoSpend();});
        Run("team change inside repair hook",t=>{t.block.OwnerID=2;Interface.Hook=()=>{RelationshipManager.ServerInstance.Team.members.Remove(2);return null;};t.RepairBlock(t.job,t.block);t.NoSpend();});
        Run("different building",t=>{t.block.Building=new();t.RepairBlock(t.job,t.block);t.NoSpend();});
        Run("wrong TC",t=>{t.block.Tc=new();t.RepairBlock(t.job,t.block);t.NoSpend();});
        Run("destroyed block",t=>{t.block.IsDestroyed=true;t.RepairBlock(t.job,t.block);t.NoSpend();});
        Run("missing repair recipe",t=>{t.block.Recipe=null;t.RepairBlock(t.job,t.block);t.NoSpend();});
        Run("close TC during extraction",t=>{t.tc.inventory.AfterTake=()=>t.p.inventory.loot.entitySource=null;t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.tc.inventory.Count==100&&t.EndReason=="AccessChanged","refund and stop");});
        Run("revoke permission during extraction",t=>{t.tc.inventory.AfterTake=()=>t.permission.Allowed=false;t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.tc.inventory.Count==100,"refund");});
        Run("TC full on refund",t=>{t.tc.inventory.AfterTake=()=>{t.tc.inventory.Full=true;t.tc.Authed=false;};t.RepairBlock(t.job,t.block);t.NoSpend();Check(Item.Dropped==30&&t.tc.inventory.Count==70,"drop exact escrow");});
        Run("TC destroyed during extraction",t=>{t.tc.inventory.AfterTake=()=>t.tc.IsDestroyed=true;t.RepairBlock(t.job,t.block);t.NoSpend();Check(Item.Dropped==30,"drop at saved location");});
        Run("new damage during extraction",t=>{t.tc.inventory.AfterTake=()=>{t.block.HP=60;t.block.SecondsSinceAttacked=0;};t.RepairBlock(t.job,t.block);Check(t.block.HP==60&&t.tc.inventory.Count==100&&Item.Consumed==0,"no free extra repair");});
        Run("grade change during extraction",t=>{t.tc.inventory.AfterTake=()=>t.block.grade=BuildingGrade.Enum.TopTier;t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.tc.inventory.Count==100,"reprice on next click");});
        Run("health assignment exception",t=>{t.block.ThrowHeal=true;t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.tc.inventory.Count==100,"refund");});
        Run("network failure after heal retains payment",t=>{t.block.ThrowNetwork=true;t.RepairBlock(t.job,t.block);Check(t.block.HP==100&&Item.Consumed==30&&t.tc.inventory.Count==70&&t.Errors==1,"no free heal");});
        Run("job cancelled during extraction",t=>{t.tc.inventory.AfterTake=()=>t.CancelPlayerJobs(t.p);t.RepairBlock(t.job,t.block);t.NoSpend();Check(t.tc.inventory.Count==100,"cancel refund");});
        Run("shared building job lock",t=>{t.StartRepair(t.p,false);Check(t.Notice=="Busy"&&t.LastJob==null,"reject concurrent job");});
        Run("quote does not consume or start a job",t=>{t.jobs.Clear();t.StartRepair(t.p,true);t.NoSpend();Check(t.Notice=="RepairPreview"&&t.jobs.Count==0,"read only");});
        Run("repair starts without a selected grade",t=>{t.jobs.Clear();t.StartRepair(t.p,false);Check(t.LastJob?.RepairOnly==true&&t.LastJob.Blocks.Count==1,"mixed grades supported");});
        Run("disconnected and distant players rejected",t=>{t.jobs.Clear();t.p.IsConnected=false;t.StartRepair(t.p,false);Check(t.LastJob==null,"disconnect");t.p.IsConnected=true;t.p.transform.position=new Vector3{x=6};t.StartRepair(t.p,false);Check(t.LastJob==null,"distance");});
        Run("missing authorization rejected",t=>{t.jobs.Clear();t.tc.Authed=false;t.StartRepair(t.p,false);Check(t.LastJob==null,"TC auth");});
        Run("per job limit",t=>{t.jobs.Clear();t.settings.MaxBlocksPerBuilding=0;t.StartRepair(t.p,false);Check(t.Notice=="TooMany"&&t.LastJob==null,"limit");});
    }
}
'''

with tempfile.TemporaryDirectory(prefix='tc-repair-check-') as directory:
    path = pathlib.Path(directory)
    (path / 'Program.cs').write_text(code)
    (path / 'Check.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn>
</PropertyGroup></Project>''')
    subprocess.run([sys.argv[1] if len(sys.argv) > 1 else 'dotnet', 'run', '--project', str(path / 'Check.csproj'), '--verbosity', 'quiet'], check=True)
