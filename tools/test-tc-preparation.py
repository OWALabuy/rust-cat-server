#!/usr/bin/env python3
"""Run TC production preparation/entry/escrow methods against deterministic game doubles.
No server load, objects, inventory or files are created in the live world.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]

def fixture():
    repair = ROOT / 'tools/test-tc-repair.py'
    namespace = {'__file__': str(repair)}
    # Reuse only fixture construction; the standalone repair runner is not executed.
    exec(compile(repair.read_text().split("with tempfile.TemporaryDirectory(prefix='tc-repair-check-')")[0], str(repair), 'exec'), namespace)
    code = namespace['code']
    extract = namespace['extract']
    code = code[:code.index('    static void Main(){')]
    code = code.replace('public BuildingPrivlidge GetDominatingBuildingPrivilege()=>Tc;', 'public int DominanceQueries,PrivilegeReads; public bool ThrowDominance; public int PrivilegeCount=128; public BuildingPrivlidge GetDominatingBuildingPrivilege(){DominanceQueries++;if(ThrowDominance)throw new Exception("native dominance getter");PrivilegeReads+=PrivilegeCount;return Tc;}')
    code = code.replace('class BuildingGrade {', '''class GradeBase { public BuildingGrade.Enum type; public ulong skin; }
class Grade { public GradeBase gradeBase=new(); public List<ItemAmount> CostToBuild()=>new(){new ItemAmount{amount=10}}; }
class BlockDefinition { public Grade GetGrade(BuildingGrade.Enum target,ulong skin)=>new(){gradeBase=new(){type=target,skin=skin}}; }
class BuildingGrade {''')
    code = code.replace('public object blockDefinition=new();', 'public BlockDefinition blockDefinition=new();')
    code = code.replace('public bool IsDestroyed,Authed=true;', 'public bool IsDestroyed,Authed=true,ThrowBuilding;')
    code = code.replace('public BuildingManager.Building GetBuilding()=>Building;', 'public BuildingManager.Building GetBuilding(){if(ThrowBuilding)throw new Exception("native building getter");return Building;} ', 1)
    code = code.replace('class Permission { public bool Allowed=true;public bool UserHasPermission(string a,string b)=>Allowed; }', 'class Permission { public bool Allowed=true; public HashSet<string> ThrowUsers=new(); public bool UserHasPermission(string a,string b){if(ThrowUsers.Contains(a))throw new Exception("permission integration");return Allowed;} }')
    code = code.replace('class Harmony {}', 'class Harmony { public static int Unpatches; public void UnpatchAll(string id){Unpatches++;} }\nstatic class CuiHelper { public static int Destroyed; public static void DestroyUi(BasePlayer p,string panel){Destroyed++;} }\nnamespace UnityEngine { static class Random { public static int Range(int a,int b)=>a; } }')
    code = code.replace('public static object CallHook(string name,object a,object b)', 'public static object CallHook(string name,params object[] args)')
    code = code.replace('public int MaxBlocksPerBuilding=500,BlocksPerBatch=10;', 'public int MaxBlocksPerBuilding=500,BlocksPerBatch=10; public float BatchDelaySeconds=0.1f;')
    code = code.replace('Dictionary<ulong,Selection> selections=new();', 'Dictionary<ulong,int> selectedGrades=new(); Dictionary<ulong,Selection> selections=new();')
    code = code.replace('const int NoContainerColour=-1;', 'const int NoContainerColour=-1,RandomContainerColour=0; const ulong ShippingContainerSkin=10221; static string[] ColourSwatches=new string[16];')
    code = code.replace('public void SendNetworkUpdateImmediate()', '''public void ChangeGradeAndSkin(BuildingGrade.Enum target,ulong skin,bool a,bool b){grade=target;skinID=skin;}
    public void SetCustomColour(uint colour){customColour=colour;} public void SetHealthToMax(){HP=Max;} public void ResetUpkeepTime(){}
    public void SendNetworkUpdateImmediate()''')
    old = code.index('    bool Eligible(')
    end = code.index('    void Drain()', old)
    code = code[:old] + '\n'.join(extract(x) for x in ('private bool Eligible(', 'private static bool SupportsSkin(', 'private static Dictionary<int, int> Cost(')) + '\n' + code[end:]
    code += '\n'.join(extract(x) for x in ('private void SelectOption(', 'private void StartJob(', 'private bool TrySpendBatchBudget(', 'private void Tick(', 'private void OnPlayerDisconnected(', 'private void Unload(', 'private void ShowNotice(', 'private void Finish(')).replace('private void Tick(', 'private void ExecuteTick(')
    code = code.replace('void Finish(Job j,string reason){jobs.Remove(j.Building.ID);EndReason=reason;}', '')
    code = code.replace('void Tick(Job job){LastJob=job;}', 'bool ThrowStart; void Tick(Job job){LastJob=job;if(ThrowStart&&job.Player.userID==1)throw new InvalidOperationException("start execution");}')
    code = code.replace('void ShowNotice(BasePlayer p,BuildingPrivlidge tc,string key,params object[] args){Notice=key;}', '')
    code = code.replace('void ShowUi(BasePlayer p,BuildingPrivlidge tc,int grade){}', 'bool ThrowUi; void ShowUi(BasePlayer p,BuildingPrivlidge tc,int grade){if(ThrowUi&&p.userID==1)throw new Exception("UI integration");Notice=notices[p.userID];}')
    code = code.replace('public ulong userID=1,currentTeam=1;', 'public static List<BasePlayer> activePlayerList=new(); public ulong userID=1,currentTeam=1;')
    code = code.replace('const int NoContainerColour=-1,RandomContainerColour=0;', 'const string Panel="tc"; const int NoContainerColour=-1,RandomContainerColour=0;')
    code = code.replace('Dictionary<ulong,int> selectedGrades=new();', 'HashSet<ulong> collapsedPanels=new(); Dictionary<ulong,int> selectedGrades=new();')
    return code

TESTS = r'''
    int Step(){Time.frameCount++;Time.realtimeSinceStartupAsDouble+=.01;timer.Actions.Dequeue()();Check(preparationsThisFrame<=128,"global preparation cap");return preparationsThisFrame;}
    void StartPreview(){jobs.Clear();SelectOption(p,tc,4,0);}
    void AddBlocks(int count,bool eligible=true){for(int i=0;i<count;i++)tc.Building.decayEntities.Add(new BuildingBlock{Building=tc.Building,Tc=tc,OwnerID=eligible?1UL:3UL,transform=new(){position=new(){x=count-i,z=i%7}}});}
    static int Assertions;
    static void Assert(bool ok,string why){Assertions++;Check(ok,why);}
    static void Main(){
        Run("previews one bounded scan including both grades",t=>{
            t.jobs.Clear();t.AddBlocks(10000,false);t.StartPreview();var w=t.preparations[t.p.userID];
            Assert(w.Scanned==0&&Item.Consumed==0,"entry performs no discovery or payment");t.Step();
            Assert(w.Scanned<=128&&w.Phase==0,"first slice remains partial");t.Drain();
            Assert(w.Scanned==10001&&w.Count==1&&w.Total[1]==10&&t.preparations.Count==0&&t.tc.Building.DominanceQueries==2&&t.tc.Building.PrivilegeReads==256,"single visit and quote");
        });
        Run("eligible limit stops before the rest of the building",t=>{
            t.settings.MaxBlocksPerBuilding=5;t.AddBlocks(10000);t.StartPreview();var w=t.preparations[t.p.userID];t.Drain();
            Assert(w.Scanned==6&&t.Notice=="TooMany"&&t.jobs.Count==0,"only max+1 visited");
        });
        Run("total scan limit enforced before opening enumerator",t=>{
            t.AddBlocks(CandidateLimit,false);t.StartPreview();Assert(t.preparations.Count==0&&t.Notice=="BuildingTooLarge","oversized rejected at admission");
        });
        Run("start upgrade builds native coordinate order incrementally",t=>{
            t.jobs.Clear();t.settings.MaxBlocksPerBuilding=5000;t.AddBlocks(1000);t.StartPreview();t.Drain();
            t.StartJob(t.p,false);var w=t.preparations[t.p.userID];Assert(t.LastJob==null&&w.Scanned==0,"start deferred");t.Drain();
            float previous=float.NegativeInfinity;foreach(var b in t.LastJob.Blocks){Assert(b.transform.position.x>=previous,"native x then z order");previous=b.transform.position.x;}
            Assert(t.LastJob.Blocks.Count==1001&&Item.Consumed==0,"prepared only; no resources touched");
        });
        Run("maximum configured block job keeps both preparation phases bounded",t=>{
            t.jobs.Clear();t.settings.MaxBlocksPerBuilding=5000;t.AddBlocks(4999);t.selections[t.p.userID]=new(){Target=BuildingGrade.Enum.TopTier,Colour=-1};t.StartJob(t.p,false);var w=t.preparations[t.p.userID];int frames=0,max=0;
            while(t.timer.Actions.Count>0){max=Math.Max(max,t.Step());frames++;}
            Assert(t.LastJob.Blocks.Count==5000&&w.Scanned==5000&&max<=128&&frames>=79,"5000 candidates and 5000 ordered transfers budgeted");
            Console.WriteLine($"METRIC: 5000 blocks / {frames} work frames / max {max} prep units per frame");
        });
        Run("same count swap-back membership replacement restarts",t=>{
            t.AddBlocks(600,false);t.StartPreview();var w=t.preparations[t.p.userID];t.Step();
            var replacement=new BuildingBlock{Building=t.tc.Building,Tc=t.tc,OwnerID=3};t.tc.Building.decayEntities.RemoveAt(0);t.tc.Building.decayEntities.Add(replacement);BuildingChanged(t.tc.Building);t.Drain();
            Assert(w.Retries==1&&w.Count==0&&w.Scanned==601&&t.tc.Building.DominanceQueries==3,"changed count-independent revision");
        });
        Run("native grade health colour revision restarts quote",t=>{
            t.AddBlocks(600,false);t.jobs.Clear();t.StartRepairRaw(t.p,true);var w=t.preparations[t.p.userID];t.Step();
            t.block.HP=50;BlockChanged(t.block);t.Drain();Assert(w.Retries==1&&w.Total[1]==30,"native repair cost recalculated");
        });
        Run("building changes during sorted queue transfer restart",t=>{
            t.jobs.Clear();t.settings.MaxBlocksPerBuilding=5000;t.AddBlocks(400);t.selections[t.p.userID]=new(){Target=BuildingGrade.Enum.TopTier,Colour=-1};t.StartJob(t.p,false);var w=t.preparations[t.p.userID];
            while(w.Phase==0)t.Step();t.Step();Assert(w.Job.Blocks.Count>0,"partial queue exists");
            t.tc.Building.decayEntities.RemoveAt(0);BuildingChanged(t.tc.Building);t.Drain();Assert(w.Retries==1&&t.LastJob.Blocks.Count==400&&!t.LastJob.Blocks.Contains(t.block),"old queue discarded");
        });
        Run("fresh final dominance check rejects changed TC without charging",t=>{
            t.jobs.Clear();t.AddBlocks(600,false);t.StartRepairRaw(t.p,false);var work=t.preparations[t.p.userID];t.Step();t.tc.Building.Tc=new BuildingPrivlidge();t.Drain();Assert(work.Cancelled&&t.LastJob==null&&t.Notice=="AccessChanged"&&t.tc.Building.DominanceQueries==2,"final native TC authority rechecked");
        });
        Run("changed permissions exact body choice building and world reject",t=>{
            Action<Tests>[] changes={q=>q.tc.Authed=false,q=>q.permission.Allowed=false,q=>q.p.Build=false,q=>q.p.transform.position=new(){x=50},q=>q.cupboardPlayers[q.p.userID]=new(),q=>q.selections[q.p.userID]=new(),q=>q.tc.Building=new(){Tc=q.tc},q=>SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(1),q=>World.Seed++,q=>World.Size++,q=>SaveRestore.WipeId+="x",q=>q.runtimeSlot[0]++};
            foreach(var change in changes){var q=new Tests();q.Setup();q.AddBlocks(600,false);q.StartPreview();q.Step();change(q);q.Drain();Assert(q.LastJob==null&&q.preparations.Count==0&&q.preparationRevisions.Count==0&&Item.Consumed==0,"stale context retired");}
        });
        Run("selection replacement coalesces without queue tombstones",t=>{
            t.jobs.Clear();for(int i=0;i<10000;i++)t.SelectOption(t.p,t.tc,4,(ulong)(i%2));Assert(t.preparations.Count==1&&t.preparationQueue.Count==1&&t.timer.Actions.Count==1,"bounded latest only");t.Drain();
        });
        Run("disconnect cancellation releases reader lock and ignores replacement",t=>{
            t.jobs.Clear();t.StartRepairRaw(t.p,false);var w=t.preparations[t.p.userID];var old=t.p;t.CancelPlayerJobs(new BasePlayer());Assert(!w.Cancelled,"same id new object cannot cancel");t.CancelPlayerJobs(old);t.Drain();Assert(w.Cancelled&&t.preparingBuildings.Count==0&&t.preparationRevisions.Count==0,"cancel exact and bounded");
        });
        Run("actual disconnect entry protects replacement body and cancels exact body",t=>{
            t.jobs.Clear();t.StartRepairRaw(t.p,false);var pending=t.preparations[t.p.userID];t.notices[t.p.userID]="keep";t.selectedGrades[t.p.userID]=4;
            t.OnPlayerDisconnected(new BasePlayer{userID=t.p.userID},"old");Assert(!pending.Cancelled&&t.notices[t.p.userID]=="keep"&&t.selectedGrades[t.p.userID]==4,"old body cannot erase current state");
            t.OnPlayerDisconnected(t.p,"current");t.Drain();Assert(pending.Cancelled&&!t.openCupboards.ContainsKey(t.p.userID)&&!t.notices.ContainsKey(t.p.userID),"exact entry cancels and clears");
        });
        Run("64 concurrent buildings share 128 preparation units",t=>{
            t.jobs.Clear();for(int i=0;i<64;i++){var p=new BasePlayer{userID=(ulong)(i+1)};var tc=new BuildingPrivlidge();var b=new BuildingManager.Building{ID=(uint)(i+1),Tc=tc};tc.Building=b;p.inventory.loot.entitySource=tc;t.openCupboards[p.userID]=tc;t.cupboardPlayers[p.userID]=p;for(int k=0;k<1000;k++)b.decayEntities.Add(new BuildingBlock{Building=b,Tc=tc,OwnerID=p.userID});t.QueuePreparation(new Job{Player=p,Cupboard=tc,Building=b,RepairOnly=true},null,false,false);}
            Assert(t.preparations.Count==64,"queue full");t.Step();int scanned=t.preparations.Values.Sum(w=>w.Scanned);Assert(scanned<=128&&scanned>0,"all buildings share units");
            t.QueuePreparation(new Job{Player=new(){userID=65},Cupboard=t.tc,Building=new(){ID=65,Tc=t.tc}},null,true,false);Assert(t.preparations.Count==64&&t.notices[65]=="PreparationBusy","admission bounded");
            foreach(var w in t.preparations.Values.ToArray())t.ReleasePreparation(w);t.Drain();
        });
        Run("same frame duplicate scheduler and execution share elapsed time",t=>{
            t.jobs.Clear();t.AddBlocks(600,false);t.StartPreview();t.Step();int n=t.preparationsThisFrame;t.ContinuePreparation();Assert(t.preparationsThisFrame==n,"same frame duplicate no units");
            System.Threading.Thread.Sleep(4);Assert(!t.TrySpendBatchBudget(),"prep time blocks execution");t.Drain();
        });
        Run("expired preparation tells current player and releases reservation",t=>{
            t.jobs.Clear();t.StartRepairRaw(t.p,false);var w=t.preparations[t.p.userID];Time.realtimeSinceStartupAsDouble=w.Deadline+1;t.Drain();Assert(t.Notice=="PreparationExpired"&&t.LastJob==null&&t.preparingBuildings.Count==0,"expiry is safe and visible");
        });
        Run("continuous changes restart at most three times",t=>{
            t.AddBlocks(1000,false);t.StartPreview();var w=t.preparations[t.p.userID];for(int i=0;i<5&&!w.Cancelled;i++){BuildingChanged(t.tc.Building);t.Step();}t.Drain();Assert(w.Retries==4&&t.Notice=="BuildingChanged"&&t.preparationRevisions.Count==0,"bounded retries");
        });
        Run("permission and native getter exceptions release locks and keep other jobs progressing",t=>{
            foreach(int failure in new[]{0,1,2,3}){
                var q=new Tests();q.Setup();q.jobs.Clear();q.AddBlocks(600,false);q.StartRepairRaw(q.p,false);var failed=q.preparations[q.p.userID];
                var goodPlayer=new BasePlayer{userID=2};var goodTc=new BuildingPrivlidge();var goodBuilding=new BuildingManager.Building{ID=2,Tc=goodTc};goodTc.Building=goodBuilding;goodBuilding.decayEntities.Add(new BuildingBlock{Building=goodBuilding,Tc=goodTc,OwnerID=2});
                goodPlayer.inventory.loot.entitySource=goodTc;q.openCupboards[2]=goodTc;q.cupboardPlayers[2]=goodPlayer;
                q.QueuePreparation(new Job{Player=goodPlayer,Cupboard=goodTc,Building=goodBuilding,RepairOnly=true},null,false,false);
                if(failure==0)q.permission.ThrowUsers.Add("1");else if(failure==1)q.tc.ThrowBuilding=true;else if(failure==2)q.ThrowUi=true;else q.tc.Building.ThrowDominance=true;
                if(failure==2)failed.Count=q.settings.MaxBlocksPerBuilding; // force the ordinary failure-result UI path
                q.Drain();Assert(failed.Cancelled&&q.preparationRevisions.Count==0&&q.preparingBuildings.Count==0,"failed work and reader released before notification");
                Assert(q.timer.Actions.Count==0&&q.LastJob?.Player==goodPlayer,"remaining queue continues despite repeated permission/UI throw");
            }
        });
        Run("preparing notice exception at admission leaves no reader or stranded timer",t=>{
            t.jobs.Clear();t.ThrowUi=true;t.StartRepairRaw(t.p,false);Assert(t.preparations.Count==0&&t.preparingBuildings.Count==0&&t.preparationRevisions.Count==0,"entry failure releases all indices");t.Drain();
        });
        Run("execution start exception cannot restart a released preparation",t=>{
            t.jobs.Clear();t.ThrowStart=true;t.StartRepairRaw(t.p,false);var work=t.preparations[t.p.userID];t.Drain();Assert(work.Cancelled&&t.preparations.Count==0&&t.preparationRevisions.Count==0&&t.jobs.Count==0,"no released work resurrected by exception branch");
        });
        Run("old scheduled callback cannot advance replacement instance",t=>{
            t.StartPreview();int count=t.preparations[t.p.userID].Scanned;preparationInstance=new Tests();t.timer.Actions.Dequeue()();Assert(t.preparations[t.p.userID].Scanned==count,"old instance ignored");
        });
        Run("actual unload releases preparation and rejects delayed callbacks",t=>{
            t.jobs.Clear();t.StartRepairRaw(t.p,false);CuiHelper.Destroyed=0;BasePlayer.activePlayerList=new(){t.p};t.preparationHarmony=new Harmony();int unpatches=Harmony.Unpatches;t.Unload();t.Drain();
            Assert(t.preparations.Count==0&&t.preparationRevisions.Count==0&&t.jobs.Count==0&&t.LastJob==null&&CuiHelper.Destroyed==1&&Harmony.Unpatches==unpatches+1,"current unload bounded cleanup and UI");
        });
        Run("old compiled unload preserves replacement runtime UI and patches",t=>{
            t.StartPreview();CuiHelper.Destroyed=0;t.preparationHarmony=new Harmony();int unpatches=Harmony.Unpatches;t.runtimeSlot[0]++;t.Unload();t.Drain();
            Assert(CuiHelper.Destroyed==0&&Harmony.Unpatches==unpatches&&t.preparations.Count==0,"old runtime cannot touch new UI or unpatch");
        });
        Run("actual finish from old world or compiled ticket cannot overwrite current UI",t=>{
            t.notices[t.p.userID]="replacement";t.runtimeSlot[0]++;t.Finish(t.job,"Cancelled");Assert(t.notices[t.p.userID]=="replacement"&&t.jobs.Count==0,"old ticket only removes own job");
        });
        Run("upgrade inventory hook loses access refunds exact escrow",t=>{
            t.job.RepairOnly=false;t.job.Target=BuildingGrade.Enum.TopTier;t.job.Colour=-1;t.job.Blocks=new(new[]{t.block});t.tc.inventory.AfterTake=()=>t.tc.Authed=false;t.ExecuteTick(t.job);
            Assert(t.tc.inventory.Count==100&&Item.Consumed==0&&t.block.grade==BuildingGrade.Enum.Metal,"no charge after revocation");
        });
        Run("upgrade hook and inventory replacement cannot change original quote",t=>{
            t.job.RepairOnly=false;t.job.Target=BuildingGrade.Enum.TopTier;t.job.Colour=-1;t.job.Blocks=new(new[]{t.block});t.tc.inventory.AfterTake=()=>t.block.skinID=42;t.ExecuteTick(t.job);
            Assert(t.tc.inventory.Count==100&&Item.Consumed==0&&t.job.Skipped==1,"native state changed before mutation");
        });
        Run("upgrade extraction exception refunds and stops",t=>{
            t.job.RepairOnly=false;t.job.Target=BuildingGrade.Enum.TopTier;t.job.Colour=-1;t.job.Blocks=new(new[]{t.block});t.tc.inventory.AfterTake=()=>throw new Exception("inventory");t.ExecuteTick(t.job);
            Assert(t.tc.inventory.Count==100&&Item.Consumed==0&&t.Errors==1,"exception-safe escrow");
        });
        Console.WriteLine($"PASS: {Assertions} preparation/entry/escrow assertions; native physics and server frame latency not measured");
    }
}
'''

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
    code=fixture()+TESTS
    with tempfile.TemporaryDirectory(prefix='tc-preparation-') as directory:
        path=Path(directory);(path/'Program.cs').write_text(code);(path/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (path/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169</NoWarn></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(path/'Test.csproj'),'--verbosity','quiet'],check=True)

if __name__=='__main__':main()
