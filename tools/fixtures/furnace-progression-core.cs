    static int passed;
    static void Check(bool condition, string name) { if (!condition) throw new Exception(name); passed++; }
    static void Reject(Action action, string name) { bool rejected=false; try { action(); } catch { rejected=true; } Check(rejected,name); }
    static State Facility(string status="world") => new State { Id=Guid.NewGuid().ToString("N"), Kind="furnace", Status=status, Entity=10, Owner=42, ItemUid=status=="packed"?20UL:0UL };
    static string WorldId(int day=24) => MapIdentity.Current(new DateTime(2026,10,day,0,0,0,DateTimeKind.Utc),123,4000,"test-wipe");
    static void WaitCheckpoint(Store s)
    {
        var timeout=DateTime.UtcNow.AddSeconds(15);
        while(s.Checkpoint!=null) { if(DateTime.UtcNow>timeout)throw new Exception("checkpoint timeout"); System.Threading.Thread.Sleep(5); s.PollCheckpoint(); }
    }
    static Settings Configuration()
    {
        var settings=new Settings{Enabled=true};
        foreach(var kind in new[]{"furnace","furnace.large","small.oil.refinery"}) {
            var f=new FacilitySettings(); settings.Facilities[kind]=f;
            foreach(var route in Routes) f.Tracks[route]=new List<Level>{new Level{Id="trial-a",Multiplier=1.2m,Coins=12.34m,Materials=new List<Material>{new Material{Shortname="stones",Amount=7}}},new Level{Id="trial-b",Multiplier=1.37m,Coins=42.01m}};
        }
        return settings;
    }
    static CookPlan Cook(State s,List<Slot> slots,List<RecipeInput> recipes,int fuel=1,double fuelAmount=100,double elapsed=1,int outputSlots=2) => PlanCook(s,slots,recipes,fuel,fuelAmount,1,4,1000000,1,0,1,2,outputSlots,elapsed,1);
    static void Main(string[] args)
    {
        var recovery = Facility(); recovery.Levels["Speed"]="speed-3"; recovery.Fractions["metal.ore"]=.5m; recovery.Progress["item:old"]=3;
        var resumed = RecoverInventory(recovery,"changed",new Dictionary<string,double>{{"item:current",7}});
        Check(resumed.Status=="world" && resumed.Levels["Speed"]=="speed-3" && resumed.Fractions["metal.ore"]==.5m,"unmatched inventory resumes with upgrades and fractions retained");
        Check(!resumed.Progress.ContainsKey("item:old") && resumed.Progress["item:current"]==7 && recovery.Progress.ContainsKey("item:old"),"unmatched inventory uses current clocks without replaying stale timers or mutating original");
        recovery.Banks.Add(new Bank{Hash="matched",FuelOrdinal=8,Progress=new Dictionary<string,double>{{"item:saved",2}}});
        resumed=RecoverInventory(recovery,"matched",new Dictionary<string,double>());
        Check(resumed.FuelOrdinal==8 && resumed.Progress["item:saved"]==2,"unique matching bank still restores saved progress");
        recovery.Banks.Add(new Bank{Hash="matched",FuelOrdinal=9});
        resumed=RecoverInventory(recovery,"matched",new Dictionary<string,double>{{"item:current",7}});
        Check(resumed.Status=="world" && resumed.Progress["item:current"]==7,"ambiguous banks use current inventory without locking ignition");
        Directory.CreateDirectory(args[0]);
        var proposal=JsonConvert.DeserializeObject<Settings>(File.ReadAllText(args[1]),JsonSettings);
        Check(!proposal.Enabled,"populated import template remains disabled on disk");
        proposal.Enabled=true;ValidateSettings(proposal);Check(true,"actual import template passes production enabled-configuration validation in memory");
        ValidateSettings(new Settings()); Check(true,"empty disabled configuration accepted");
        var c=Configuration();ValidateSettings(c);Check(true,"arbitrary configured levels/coins/materials accepted");
        var bad=Copy(c);bad.Facilities["furnace"].Tracks["Speed"][0].Coins=-1;Reject(()=>ValidateSettings(bad),"negative coin cost rejected");
        bad=Copy(c);bad.Facilities["furnace"].Tracks["Speed"][0].Coins=1.001m;Reject(()=>ValidateSettings(bad),"sub-cent costs rejected");
        bad=Copy(c);bad.Facilities["furnace"].Tracks["Speed"][1].Id="trial-a";Reject(()=>ValidateSettings(bad),"duplicate level id rejected");
        bad=Copy(c);bad.Facilities["furnace"].Tracks["Speed"][0].Materials[0].Amount=0;Reject(()=>ValidateSettings(bad),"invalid material rejected");
        bad=Copy(c);bad.Facilities["furnace"].Tracks["Speed"].Clear();Reject(()=>ValidateSettings(bad),"empty enabled track rejected");
        bad=Copy(c);bad.Facilities["furnace"].Tracks["Speed"][0].Multiplier=2;Reject(()=>ValidateSettings(bad),"decreasing multiplier rejected");
        bad=Copy(c);bad.Facilities["furnace"].Tracks["Speed"][1].Coins=0;Reject(()=>ValidateSettings(bad),"accidental free tier rejected");
        var s=Facility();s.Multipliers["Output"]=1.25m;
        var recipe=new List<RecipeInput>{new RecipeInput{Input=2,Output=3,Key="metal.ore",Seconds=1,Amount=1,MaxStack=1000000}};
        var slots=new List<Slot>{new Slot{Uid=1,Id=1,Amount=100,Position=0,Fuel=100},new Slot{Uid=2,Id=2,Amount=1000,Position=1}};
        string untouched=JsonConvert.SerializeObject(slots);int initial=1000;
        for(int i=0;i<8;i++) {var plan=Cook(s,slots,recipe);Check(plan!=null,"normal cooking plan");s=plan.State;slots=plan.Slots;}
        Check(slots.First(x=>x.Id==2).Amount==initial-8,"input conservation");
        Check(slots.First(x=>x.Id==3).Amount==10,"fractional yield exact over multiple ticks");
        Check(s.Fractions["metal.ore"]==0,"no fractional residue after exact batch");
        Check(untouched.Contains("1000"),"caller snapshot retained");
        var full=new List<Slot>{new Slot{Uid=1,Id=1,Amount=100,Position=0,Fuel=100},new Slot{Uid=2,Id=2,Amount=10,Position=1},new Slot{Uid=3,Id=3,Amount=1000000,Position=2},new Slot{Uid=4,Id=999,Amount=1,Position=3}};
        string fullBefore=JsonConvert.SerializeObject(full),stateBefore=JsonConvert.SerializeObject(s);
        Check(Cook(s,full,recipe)==null,"full output pauses entire step");
        Check(JsonConvert.SerializeObject(full)==fullBefore&&JsonConvert.SerializeObject(s)==stateBefore,"full output consumes no input/fuel/fraction");
        var speed=Facility();speed.Multipliers["Speed"]=5;speed.Multipliers["Output"]=1.5m;speed.Multipliers["Charcoal"]=1.5m;
        var fastSlots=new List<Slot>{new Slot{Uid=1,Id=1,Amount=100,Position=0,Fuel=1},new Slot{Uid=2,Id=2,Amount=100,Position=1}};
        var fast=Cook(speed,fastSlots,recipe,fuelAmount:1,elapsed:2);
        Check(fast.State.FuelOrdinal==10,"speed proportionally consumes fuel");
        Check(fast.Slots.First(x=>x.Id==3).Amount==15,"speed and material yield multiply once");
        Check(fast.Slots.First(x=>x.Id==4).Amount==15,"charcoal not multiplied by material track");
        Check(fastSlots.First().Amount==100&&speed.FuelOrdinal==0,"simulation does not mutate production input");
        var high=Facility();high.Multipliers["Speed"]=1000;var capped=Cook(high,fastSlots,recipe,fuelAmount:1,elapsed:2);
        Check(capped.State.FuelOrdinal<=MaximumUnits,"bounded fuel work");
        Check(100-capped.Slots.First(x=>x.Id==2).Amount<=MaximumUnits,"bounded recipe work");
        Check(capped.State.FuelOrdinal==100-capped.Slots.First(x=>x.Id==2).Amount,"batch cap preserves fuel/recipe ratio");
        var empty=Cook(Facility(),new List<Slot>(),recipe);Check(empty.Exhausted,"no fuel stops cleanly");
        var noInput=Cook(Facility(),new List<Slot>{new Slot{Uid=1,Id=1,Amount=10,Position=0,Fuel=1}},new List<RecipeInput>(),fuelAmount:1);
        Check(noInput.State.FuelOrdinal==1&&noInput.Slots.First(x=>x.Id==4).Amount==1,"idle wood burning remains fuel-backed");
        var hashState=Facility();Check(Draw(hashState.Id,123)==Draw(hashState.Id,123),"fuel outcome deterministic through retry");
        var protectedInput=new List<Slot>{new Slot{Uid=1,Id=1,Amount=10,Position=0,Fuel=100},new Slot{Uid=2,Id=2,Amount=100,Position=1,Eligible=false}};
        var protectedPlan=Cook(Facility(),protectedInput,recipe);Check(protectedPlan.Slots.First(x=>x.Id==2).Amount==100,"custom metadata input never smelted");
        var wrongSlot=new List<Slot>{new Slot{Uid=1,Id=1,Amount=10,Position=0,Fuel=100},new Slot{Uid=2,Id=2,Amount=100,Position=2}};
        var wrongPlan=Cook(Facility(),wrongSlot,recipe);Check(wrongPlan.Slots.First(x=>x.Id==2).Amount==100,"output-slot input never processed");
        var refinery=Facility();refinery.Kind="small.oil.refinery";refinery.Multipliers["Output"]=1.25m;
        var oilRecipe=new List<RecipeInput>{new RecipeInput{Input=20,Output=21,Key="crude.oil",Seconds=1,Amount=3,MaxStack=10000}};
        var oil=Cook(refinery,new List<Slot>{new Slot{Uid=1,Id=1,Amount=10,Position=0,Fuel=100},new Slot{Uid=2,Id=20,Amount=10,Position=1}},oilRecipe);
        Check(oil.Slots.First(x=>x.Id==21).Amount==3&&oil.State.Fractions["crude.oil"]==.75m,"refinery applies native recipe output and fractional yield");
        var data=Path.Combine(args[0],"ledger.json");var store=new Store(data,WorldId());
        Check(!NeedsDiscovery(store),"brand-new empty real ledger skips world discovery");
        Check(!NeedsDiscovery(new Store(data,WorldId())),"reopened empty ledger also skips world discovery");
        s=Facility("packed");s.Levels["Output"]="2026-10-24";s.Fractions["metal.ore"]=0.1234567890123456789012345678m;
        Check(store.Write(new Dictionary<string,object>{{"facility:"+s.Id,s}}),"durable facility append");
        Check(NeedsDiscovery(store),"existing facility requires bounded world recovery");
        var clockState=Copy(s);clockState.Progress[InputClockKey(2)]=3.25;clockState.Progress[InputClockKey(3)]=7.5;
        Check(store.Write(new Dictionary<string,object>{{"facility:"+s.Id,clockState}}),"per-item clock backup enters actual durable journal");
        var clockReload=new Store(data,WorldId());WaitCheckpoint(clockReload);
        Check(clockReload.Facilities[s.Id].Progress[InputClockKey(2)]==3.25&&clockReload.Facilities[s.Id].Progress[InputClockKey(3)]==7.5,"per-item clocks survive actual cold file replay and checkpoint");
        var op=new Operation{Id=Guid.NewGuid().ToString("N"),Facility=s.Id,Kind="upgrade",Phase="prepared",Fee=123456789.12m,Before=987654321.99m,Target=Copy(s)};
        Check(store.Write(new Dictionary<string,object>{{"operation:"+op.Id,op}}),"durable operation append");
        Check(NeedsDiscovery(store),"facility and payment receipts retain bounded recovery");
        var token=store.Token(s);Check(store.Identify(token,out var identified)&&identified.Id==s.Id,"portable signed identity");
        Check(!store.Identify(token+"x",out _),"tamper rejected");
        var reload=new Store(data,WorldId());WaitCheckpoint(reload);
        Check(reload.Facilities[s.Id].Levels["Output"]=="2026-10-24","date-shaped business string exact");
        Check(reload.Facilities[s.Id].Fractions["metal.ore"]==s.Fractions["metal.ore"],"decimal remainder exact through real disk/checkpoint");
        Check(reload.Operations[op.Id].Fee==123456789.12m,"large cents exact");
        var later=Copy(s);later.Revision++;Check(reload.Write(new Dictionary<string,object>{{"facility:"+s.Id,later}}),"carrier revision persisted");
        Check(!reload.Identify(token,out _),"old death snapshot token invalid after revision");
        reload.StartCheckpoint();var concurrent=Copy(later);concurrent.Fractions["metal.ore"]=.25m;
        Check(reload.Write(new Dictionary<string,object>{{"facility:"+s.Id,concurrent}}),"append while frozen checkpoint running");WaitCheckpoint(reload);
        var reopened=new Store(data,WorldId());WaitCheckpoint(reopened);Check(reopened.Facilities[s.Id].Fractions["metal.ore"]==.25m,"concurrent append survives checkpoint publication");
        Reject(()=>new Store(data,WorldId(25)),"same seed new save isolated before binding");
        var io=new Store(Path.Combine(args[0],"io.json"),WorldId());Directory.CreateDirectory(io.Path+".journal");
        Check(!io.Write(new Dictionary<string,object>{{"facility:"+s.Id,s}})&&io.Failed&&io.Facilities.Count==0,"real append failure publishes no state");
        Check(!io.Write(new Dictionary<string,object>{{"facility:"+s.Id,s}}),"write failure remains latched");
        ParallelChecks();
        PaymentChecks(args[0]);
        BulkPaymentChecks(args[0]);
        TeamChecks(args[0]);
        LanguageChecks();
        IndustrialChecks(args[0]);
        TransferChecks(args[0]);
        Console.WriteLine("PASS: "+passed+" production configuration/cooking/identity/real-file persistence checks; not a live Unity or disk-latency test.");
    }

    struct Vector3 { public float x,y,z;public static float Distance(Vector3 a,Vector3 b)=>MathF.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z)); }
    sealed class Transform { public Vector3 position; }
    sealed class Net { public NetworkId ID=new NetworkId{Value=10}; }
    struct NetworkId { public ulong Value; }
    class BaseEntity { }
    sealed class BaseOven:BaseEntity { public Net net=new Net(); public ulong skinID=77,OwnerID=42; public bool IsDestroyed;public bool IsOn()=>false;public Transform transform=new Transform();public ItemContainer inventory=new ItemContainer();public string ShortPrefabName="furnace";public void StopCooking(){} }
    sealed class PlayerInventory { public ItemContainer containerMain=new ItemContainer(); public Loot loot=new Loot(); }
    sealed class Loot { public BaseEntity entitySource; }
    sealed class BasePlayer { public ulong userID=42;public string UserIDString=>userID.ToString();public bool IsNpc,Dead,Build=true,IsConnected=true;public bool IsDead()=>Dead;public bool CanBuild()=>Build;public Transform transform=new Transform();public PlayerInventory inventory=new PlayerInventory();public object GetDropPosition()=>null;public object GetDropVelocity()=>null; }
    sealed class NativeCookable {public float cookTime=10;}
    sealed class ItemInfo { public string shortname="furnace";public int itemid=10;public NativeCookable ItemModCookable=new NativeCookable(); }
    sealed class ItemContainer { public List<Item> itemList=new List<Item>();public NetworkId uid=new NetworkId{Value=999};public bool Full; }
    sealed class Item { public ItemInfo info=new ItemInfo(); public NetworkId uid; public string text,name; public ulong skin; public int amount=1,position,blueprintTarget;public float fuel,cookTimeLeft;public enum Flag{Cooking=1,OnFire=2}private Flag flags;public void SetFlag(Flag flag,bool value){if(value)flags|=flag;else flags&=~flag;}public bool HasFlag(Flag flag)=>(flags&flag)!=0;public object instanceData,contents;public bool hasCondition,Removed,Dropped;public ItemContainer parent;public void MarkDirty(){} public bool IsValid()=>true; public bool IsRemoved()=>Removed;public void RemoveFromContainer(){parent?.itemList.Remove(this);parent=null;}public void Remove(){RemoveFromContainer();Removed=true;}public bool MoveToContainer(ItemContainer target,int pos,bool stack){if(target.Full)return false;RemoveFromContainer();parent=target;position=pos;target.itemList.Add(this);return true;}public void Drop(object p,object v){Dropped=true;} }
    static class ItemManager {
        public static ulong Next=1000;
        public static ItemInfo FindItemDefinition(string s)=>new ItemInfo{shortname=s,itemid=s=="stones"?1:s=="metal.ore"?2:s=="wood"?3:s=="metal.fragments"?4:s=="metal.refined"?5:10};
        public static Item CreateByItemID(int id,int amount,ulong skin=0)=>new Item{info=new ItemInfo{itemid=id,shortname=id==1?"stones":id==2?"metal.ore":id==3?"wood":id==4?"metal.fragments":id==5?"metal.refined":"furnace"},amount=amount,skin=skin,uid=new NetworkId{Value=++Next}};
    }
    sealed class NativeTeam { public List<ulong> members=new List<ulong>(); }
    sealed class TeamManager {
        public Dictionary<ulong,NativeTeam> ByPlayer=new Dictionary<ulong,NativeTeam>();
        public int Lookups;
        public NativeTeam FindPlayersTeam(ulong id){Lookups++;return ByPlayer.TryGetValue(id,out var team)?team:null;}
    }
    static class RelationshipManager { public static TeamManager ServerInstance=new TeamManager(); }
    sealed class FakeLang {
        public Dictionary<string,string> UserLanguages=new Dictionary<string,string>();
        public string GetMessage(string key,object plugin,string user)=>UserLanguages.TryGetValue(user,out var language)&&language.StartsWith("zh")?ChineseMessages()[key]:EnglishMessages()[key];
    }
    readonly FakeLang lang=new FakeLang();
    static class Time { public static float realtimeSinceStartup=1; }
    static class Interface { public static Runtime Oxide=new Runtime();public static bool DenyLoot,DenyToggle;public static object CallHook(string name,params object[] args)=>name=="CanLootEntity"&&DenyLoot||name=="OnOvenToggle"&&DenyToggle?(object)false:null; }
    sealed class Runtime { public string DataDirectory; }
    sealed class FakePlugin {
        public bool IsLoaded=true,SaveFailure,FalseAfterCharge;public decimal Amount=100;public string Account="42",DebitedAccount;public int WithdrawCalls;public Dictionary<string,decimal> OtherBalances=new Dictionary<string,decimal>();
        public object Call(string method,params object[] args) {
            if(method=="Balance")return args[0].ToString()==Account?(double)Amount:(double)(OtherBalances.TryGetValue(args[0].ToString(),out var balance)?balance:0);
            if(method=="Withdraw"){WithdrawCalls++;DebitedAccount=args[0].ToString();if(DebitedAccount!=Account)return false;decimal value=Math.Round(Convert.ToDecimal(args[1]),2);if(Amount<value)return false;Amount-=value;return!FalseAfterCharge;}
            if(method=="OnServerSave"){if(SaveFailure)throw new IOException("bank failure");File.WriteAllText(Path.Combine(Interface.Oxide.DataDirectory,"Economics.json"),JsonConvert.SerializeObject(new{Balances=new Dictionary<string,decimal>(OtherBalances){{Account,Amount}}}));return null;}
            return false;
        }
    }
    sealed class RestoreData { public string text; public int amount=1; }
    sealed class BackpackData { private string Text; public int Amount {get;set;}=1; public BackpackData(string text){Text=text;} public Item ToItem(float spoiling,int amount=-1)=>new Item{text=Text}; }
    static Item FakeRestore(RestoreData data)=>new Item{text=data.text};
    static Tests host;
    Store store;
    Settings settings=Configuration();
    FakePlugin Economics=new FakePlugin(),RaidableBases;
    bool mutating,ready=true;
    Transfer transfer;
    readonly Dictionary<ulong,Live> ovens=new Dictionary<ulong,Live>();
    readonly Dictionary<string,Item> carriers=new Dictionary<string,Item>();
    readonly Dictionary<ulong,Operation> sourceItems=new Dictionary<ulong,Operation>();
    readonly HashSet<ulong> heldPlayers=new HashSet<ulong>();
    readonly Queue<ulong> cooking=new Queue<ulong>();
    readonly Dictionary<System.Reflection.MethodBase,RestoreContract> restores=new Dictionary<System.Reflection.MethodBase,RestoreContract>();
    long lookups,commits,accountBytes;
    bool Current()=>store!=null&&!store.Failed;
    bool Available()=>Current()&&settings.Enabled;
    void PrintWarning(string s){}
    void PrintError(string s){}
    void SendReply(BasePlayer p,string s){}
    bool Put(State s)=>store.Write(new Dictionary<string,object>{{"facility:"+s.Id,s}});
    void Hold(State s,string reason) {var copy=Copy(s);copy.Status="review";Put(copy);}
    static List<Slot> TwoInputs(float left=10,float right=10,int second=2) => new List<Slot>{
        new Slot{Uid=1,Id=1,Amount=100,Fuel=1000,Position=0},
        new Slot{Uid=2,Id=2,Amount=100,CookLeft=left,Position=1},
        new Slot{Uid=3,Id=second,Amount=100,CookLeft=right,Position=2}};
    static List<RecipeInput> OreRecipes() => new List<RecipeInput>{new RecipeInput{Input=2,Output=3,Key="metal.ore",Seconds=10,Amount=1,MaxStack=1000000}};
    static CookPlan Parallel(State state,List<Slot> slots,List<RecipeInput> recipes,double elapsed=2,double nativeSpeed=3,int firstInput=1,int firstOutput=3,int outputSlots=3) => PlanCook(state,slots,recipes,1,1000,1,0,0,0,0,firstInput,firstOutput,outputSlots,elapsed,nativeSpeed);
    static void ParallelChecks()
    {
        var recipes=OreRecipes();var state=Facility();var slots=TwoInputs();CookPlan plan=null;
        for(int i=0;i<3;i++){plan=Parallel(state,slots,recipes);state=plan.State;slots=plan.Slots;}
        Check(slots.Where(x=>x.Id==2).All(x=>x.Amount==100&&Math.Abs(x.CookLeft-1)<1e-5),"native small furnace shares 18 paid cooking seconds equally: neither stack completes by six seconds");
        plan=Parallel(state,slots,recipes,elapsed:1);state=plan.State;slots=plan.Slots;
        Check(slots.Where(x=>x.Id==2).All(x=>x.Amount==99)&&slots.Single(x=>x.Id==3).Amount==2,"both equal ore stacks finish together after seven seconds instead of draining left first");
        for(int i=0;i<16;i++){plan=Parallel(state,slots,recipes);state=plan.State;slots=plan.Slots;}
        plan=Parallel(state,slots,recipes,elapsed:1);state=plan.State;slots=plan.Slots;
        Check(slots.Where(x=>x.Id==2).All(x=>x.Amount==94)&&slots.Single(x=>x.Id==3).Amount==12,"two stacks preserve native total throughput over forty seconds");
        var single=TwoInputs();single.RemoveAt(2);var once=Parallel(Facility(),single,recipes,elapsed:1);var twice=Parallel(Facility(),TwoInputs(),recipes,elapsed:1);
        Check(once.Slots.Single(x=>x.Id==2).CookLeft==7&&twice.Slots.Where(x=>x.Id==2).All(x=>x.CookLeft==8.5f),"two inputs each advance at half a single input's rate");
        var phases=Parallel(Facility(),TwoInputs(2,8),recipes,elapsed:1);phases=Parallel(phases.State,phases.Slots,recipes,elapsed:1);
        Check(phases.Slots.Single(x=>x.Uid==2).Amount==99&&phases.Slots.Single(x=>x.Uid==3).Amount==100&&phases.Slots.Single(x=>x.Uid==3).CookLeft==5,"different native item phases advance independently without being synchronized or reset");
        var mixedRecipes=OreRecipes();mixedRecipes.Add(new RecipeInput{Input=5,Output=6,Key="sulfur.ore",Seconds=5,Amount=1,MaxStack=1000000});
        var mixedState=Facility();var mixed=TwoInputs(10,5,5);
        for(int i=0;i<5;i++){plan=Parallel(mixedState,mixed,mixedRecipes);mixedState=plan.State;mixed=plan.Slots;}
        Check(mixed.Single(x=>x.Id==2).Amount==99&&mixed.Single(x=>x.Id==5).Amount==97,"metal and sulfur share time while respecting distinct native recipe durations");
        var five=new List<Slot>{new Slot{Uid=1,Id=1,Amount=100,Fuel=1000,Position=0}};
        for(int i=0;i<5;i++)five.Add(new Slot{Uid=(ulong)(i+2),Id=2,Amount=100,CookLeft=10,Position=i+2});
        var large=Facility();large.Kind="furnace.large";
        for(int i=0;i<5;i++){plan=Parallel(large,five,recipes,nativeSpeed:15,firstInput:2,firstOutput:7,outputSlots:10);large=plan.State;five=plan.Slots;}
        Check(five.Where(x=>x.Id==2).All(x=>x.Amount==97)&&five.Single(x=>x.Id==3).Amount==15,"large and industrial large furnace process all five stacks with native aggregate rate");
        var uneven=TwoInputs();uneven[1].Amount=1;var unevenState=Facility();
        for(int i=0;i<3;i++){plan=Parallel(unevenState,uneven,recipes);unevenState=plan.State;uneven=plan.Slots;}
        plan=Parallel(unevenState,uneven,recipes,elapsed:1);plan=Parallel(plan.State,plan.Slots,recipes);plan=Parallel(plan.State,plan.Slots,recipes);
        Check(plan.Slots.Count(x=>x.Id==2)==1&&plan.Slots.Single(x=>x.Id==2).Amount==98,"after one stack empties the remaining stack receives the full rate");
        var legacy=Facility();legacy.Progress["metal.ore"]=6;var oldSlots=TwoInputs(2,2);
        plan=Parallel(legacy,oldSlots,recipes,elapsed:.2);
        Check(plan.Slots.Where(x=>x.Id==2).All(x=>x.Amount==100&&Math.Abs(x.CookLeft-6.7f)<1e-5)&&!plan.State.Progress.ContainsKey("metal.ore"),"legacy aggregate credit is split once without cloning stale native timers");
        plan=Parallel(plan.State,plan.Slots,recipes,elapsed:.2);
        Check(plan.Slots.Where(x=>x.Id==2).All(x=>Math.Abs(x.CookLeft-6.4f)<1e-5),"subsequent steps use native per-item time without replaying migrated credit");
        var full=TwoInputs(1,1);full.Add(new Slot{Uid=4,Id=3,Amount=1000000,Position=3});full.Add(new Slot{Uid=5,Id=999,Amount=1,Position=4});full.Add(new Slot{Uid=6,Id=998,Amount=1,Position=5});
        Check(Parallel(Facility(),full,recipes,elapsed:1)==null&&full[1].CookLeft==1&&full[2].CookLeft==1&&full[0].Fuel==1000,"full output leaves both original timers and fuel untouched");
        var limited=TwoInputs();limited[0].Amount=1;limited[0].Fuel=.5f;plan=Parallel(Facility(),limited,recipes);
        Check(plan.Exhausted&&plan.Slots.Where(x=>x.Id==2).All(x=>x.Amount==100&&x.CookLeft==9.25f),"fuel exhaustion limits both stacks to the same actually funded time");
        var fast=Facility();fast.Multipliers["Speed"]=1000;var fastSlots=new List<Slot>{new Slot{Uid=1,Id=1,Amount=100,Fuel=1000,Position=0}};
        for(int i=0;i<5;i++)fastSlots.Add(new Slot{Uid=(ulong)(i+2),Id=2,Amount=100,CookLeft=0,Position=i+2});
        plan=Parallel(fast,fastSlots,recipes,nativeSpeed:15,firstInput:2,firstOutput:7,outputSlots:10);
        Check(plan!=null&&plan.Slots.Where(x=>x.Id==2).Select(x=>x.Amount).Distinct().Count()==1&&500-plan.Slots.Where(x=>x.Id==2).Sum(x=>x.Amount)<=MaximumUnits,"high speed bounds all-stack work without starving the rightmost input");
        var inventory=new ItemContainer();var fuel=ItemManager.CreateByItemID(1,100);fuel.fuel=1000;fuel.MoveToContainer(inventory,0,false);
        var a=ItemManager.CreateByItemID(2,100);a.cookTimeLeft=10;a.MoveToContainer(inventory,1,false);
        var b=ItemManager.CreateByItemID(2,100);b.cookTimeLeft=8;b.MoveToContainer(inventory,2,false);
        var oven=new BaseOven{inventory=inventory};string before=InventoryHash(oven);a.cookTimeLeft=9;Check(InventoryHash(oven)==before,"native timers do not change the existing persisted inventory-hash schema");a.cookTimeLeft=10;
        plan=Parallel(Facility(),Capture(inventory),recipes);ApplySlots(inventory,plan.Slots);
        Check(a.cookTimeLeft==7&&b.cookTimeLeft==5&&a.HasFlag(Item.Flag.Cooking)&&b.HasFlag(Item.Flag.Cooking)&&fuel.HasFlag(Item.Flag.OnFire),"production application updates native timers and cooking flags on both input objects");
        var other=new ItemContainer();var otherFuel=ItemManager.CreateByItemID(1,100);otherFuel.fuel=1000;otherFuel.MoveToContainer(other,0,false);b.MoveToContainer(other,1,false);
        var moved=Parallel(Facility(),Capture(other),recipes,elapsed:1);ApplySlots(other,moved.Slots);
        Check(b.cookTimeLeft==2,"moving an input to another oven retains its native partial progress");
        b.MoveToContainer(inventory,2,false);var returned=Parallel(plan.State,Capture(inventory),recipes,elapsed:.5);
        Check(Math.Abs(returned.Slots.Single(x=>x.Uid==b.uid.Value).CookLeft-1.25f)<1e-5,"moving back to an older facility cannot replay a stale per-entity input timer");
        ApplySlots(inventory,returned.Slots);
        a.cookTimeLeft=10;b.cookTimeLeft=10;RestoreCookTimes(inventory,returned.State,1,3);
        Check(a.cookTimeLeft==6.25f&&b.cookTimeLeft==1.25f,"matched save-bank timers restore after native Item.Load reinitializes cookable items");
        var invalid=Copy(returned.State);invalid.Progress[InputClockKey(a.uid.Value)]=11;
        Reject(()=>RestoreCookTimes(inventory,invalid,1,3),"invalid restored time outside the item's recipe is rejected");
        b.MoveToContainer(other,1,false);var pruned=Parallel(returned.State,Capture(inventory),recipes,elapsed:.1);
        Check(!pruned.State.Progress.ContainsKey(InputClockKey(b.uid.Value))&&pruned.State.Progress.Count==1,"active item-clock backup is pruned to current inputs instead of retaining history");
        a.cookTimeLeft=4;b.cookTimeLeft=1;
        var captured=CaptureCookTimes(inventory,returned.State.Progress,1,3);
        Check(captured[InputClockKey(a.uid.Value)]==4&&!captured.ContainsKey(InputClockKey(b.uid.Value)),"native save capture reads current item clocks after external moves instead of stale facility backups");
        var capacity=Facility();for(int i=0;i<5;i++)capacity.Progress[InputClockKey((ulong)i+1)]=1;capacity.Progress["metal.ore"]=1;capacity.Progress["sulfur.ore"]=1;capacity.Progress["hq.metal.ore"]=1;
        ValidateState(capacity);Check(true,"five item clocks plus three pending legacy recipe credits fit bounded schema");
        capacity.Progress["extra"]=1;Reject(()=>ValidateState(capacity),"unbounded clock history rejected");
    }
    static void PaymentChecks(string root)
    {
        string dir=Path.Combine(root,"payments");Directory.CreateDirectory(dir);Interface.Oxide.DataDirectory=dir;
        var t=new Tests{store=new Store(Path.Combine(dir,"store.json"),WorldId())};host=t;
        var oven=new BaseOven();var p=new BasePlayer();p.inventory.loot.entitySource=oven;
        var input=ItemManager.CreateByItemID(1,100);input.MoveToContainer(p.inventory.containerMain,0,false);
        Check(t.Access(p,oven),"ordinary owner access");p.userID=43;Check(!t.Access(p,oven),"stranger denied");p.userID=42;p.Build=false;Check(!t.Access(p,oven),"building authorization required");p.Build=true;
        Interface.DenyLoot=true;Check(!t.Access(p,oven),"loot protection respected");Interface.DenyLoot=false;
        Interface.DenyToggle=true;Check(!t.Access(p,oven),"oven/zone protection respected");Interface.DenyToggle=false;
        var first=t.NextLevel(null,"furnace","Speed");string quote=Quote(first);
        t.Upgrade(p,oven,"Speed",quote);
        var state=t.store.Facilities.Values.Single();
        Check(t.Economics.Amount==87.66m,"configured exact coin fee withdrawn");
        Check(p.inventory.containerMain.itemList.Sum(i=>i.amount)==93,"configured exact material fee consumed");
        Check(input.Removed&&p.inventory.containerMain.itemList.All(i=>i.uid.Value!=input.uid.Value),"source UID retired while material change gets fresh UID");
        Check(state.Levels["Speed"]=="trial-a"&&state.Multipliers["Speed"]==1.2m,"configured effect granted after durable payment");
        Check(!t.heldPlayers.Contains(42)&&t.store.Operations.Values.Single().Phase=="done","successful payment unlocks player");
        t.Upgrade(p,oven,"Speed",quote);Check(t.Economics.Amount==87.66m,"duplicate stale quote charges once");
        var next=t.NextLevel(state,"furnace","Speed");string old=Quote(next);next.Coins+=1;t.Upgrade(p,oven,"Speed",old);Check(t.Economics.Amount==87.66m,"changed configuration rejects old quote");
        var failure=new Tests{store=new Store(Path.Combine(dir,"failure.json"),WorldId())};host=failure;
        var q=new BasePlayer();q.inventory.loot.entitySource=oven;var material=ItemManager.CreateByItemID(1,100);material.MoveToContainer(q.inventory.containerMain,0,false);
        failure.Economics.SaveFailure=true;failure.Upgrade(q,oven,"Speed",Quote(failure.NextLevel(null,"furnace","Speed")));
        Check(material.amount==100&&!material.Removed,"bank persistence failure retains original materials");
        Check(failure.store.Facilities.Values.Single().Status=="review"&&failure.heldPlayers.Contains(42),"uncertain payment withheld from economy");
        Check(failure.store.Operations.Values.Single().Phase=="review","bank failure leaves durable reconciliation receipt");
        var poor=new Tests{store=new Store(Path.Combine(dir,"poor.json"),WorldId())};host=poor;poor.Economics.Amount=1;poor.Upgrade(q,oven,"Speed",Quote(poor.NextLevel(null,"furnace","Speed")));
        Check(poor.store.Operations.Count==0&&material.amount==100,"insufficient funds make no reservation or mutation");
        var missing=new Tests{store=new Store(Path.Combine(dir,"missing.json"),WorldId())};host=missing;var emptyPlayer=new BasePlayer();emptyPlayer.inventory.loot.entitySource=oven;
        missing.Upgrade(emptyPlayer,oven,"Speed",Quote(missing.NextLevel(null,"furnace","Speed")));Check(missing.Economics.Amount==100&&missing.store.Operations.Count==0,"missing materials never debit bank");
        var ambiguous=new Tests{store=new Store(Path.Combine(dir,"ambiguous.json"),WorldId())};host=ambiguous;ambiguous.Economics.FalseAfterCharge=true;
        ambiguous.Upgrade(q,oven,"Speed",Quote(ambiguous.NextLevel(null,"furnace","Speed")));
        Check(ambiguous.store.Operations.Values.Single().Phase=="review"&&material.amount==100,"unknown withdrawal cannot trigger automatic refund or duplicate upgrade");
        host=null;
    }
    static void FillBulk(BasePlayer player)
    {
        int position=0;
        foreach(var row in new[]{(Id:3,Stacks:16),(Id:1,Stacks:4),(Id:4,Stacks:3)})
            for(int i=0;i<row.Stacks;i++) ItemManager.CreateByItemID(row.Id,10000).MoveToContainer(player.inventory.containerMain,position++,false);
        ItemManager.CreateByItemID(2,7).MoveToContainer(player.inventory.containerMain,23,false);
    }
    static Tests BulkHandler(string path)
    {
        var result=new Tests{store=new Store(path,WorldId())};result.Economics.Amount=1000;
        result.settings.Facilities["furnace"].Tracks["Speed"]=new List<Level>{new Level{Id="bulk",Multiplier=2,Coins=100.25m,Materials=new List<Material>{new Material{Shortname="wood",Amount=160000},new Material{Shortname="stones",Amount=40000},new Material{Shortname="metal.fragments",Amount=30000}}}};
        return result;
    }
    static void BulkPaymentChecks(string root)
    {
        string path=Path.Combine(root,"bulk");Directory.CreateDirectory(path);Interface.Oxide.DataDirectory=path;
        var t=BulkHandler(Path.Combine(path,"paid.json"));host=t;var oven=new BaseOven();var p=new BasePlayer();p.inventory.loot.entitySource=oven;FillBulk(p);
        Check(p.inventory.containerMain.itemList.Count==24,"bulk scenario fills ordinary backpack");
        t.Upgrade(p,oven,"Speed",Quote(t.NextLevel(null,"furnace","Speed")));
        Check(t.Economics.Amount==899.75m,"23-stack upgrade charges configured fee once");
        Check(p.inventory.containerMain.itemList.Count==1&&p.inventory.containerMain.itemList[0].info.itemid==2&&p.inventory.containerMain.itemList[0].amount==7,"large payment consumes exactly three configured resources and preserves unrelated item");
        Check(t.store.Operations.Values.Single().Sources.Count==23&&t.store.Operations.Values.Single().Phase=="done","all 23 source stacks covered by durable completed receipt");
        var failure=BulkHandler(Path.Combine(path,"failed.json"));host=failure;failure.Economics.SaveFailure=true;var q=new BasePlayer();q.inventory.loot.entitySource=oven;FillBulk(q);
        failure.Upgrade(q,oven,"Speed",Quote(failure.NextLevel(null,"furnace","Speed")));
        Check(q.inventory.containerMain.itemList.Count==24&&q.inventory.containerMain.itemList.Where(i=>i.info.itemid!=2).Sum(i=>i.amount)==230000,"large payment persistence failure keeps all resource stacks");
        Check(failure.store.Facilities.Values.Single().Status=="review"&&failure.store.Operations.Values.Single().Phase=="review","uncertain large payment withholds effect for reconciliation");host=null;
    }
    static void TeamChecks(string root)
    {
        string dir=Path.Combine(root,"teams");Directory.CreateDirectory(dir);Interface.Oxide.DataDirectory=dir;
        RelationshipManager.ServerInstance=new TeamManager();
        var t=new Tests{store=new Store(Path.Combine(dir,"store.json"),WorldId())};host=t;
        var oven=new BaseOven();var payer=new BasePlayer{userID=43};payer.inventory.loot.entitySource=oven;
        var owner=new BasePlayer();owner.inventory.loot.entitySource=oven;
        var ownerMaterial=ItemManager.CreateByItemID(1,100);ownerMaterial.MoveToContainer(owner.inventory.containerMain,0,false);
        var material=ItemManager.CreateByItemID(1,100);material.MoveToContainer(payer.inventory.containerMain,0,false);
        Check(!t.Access(payer,oven),"authorized non-team stranger cannot upgrade");
        var team=new NativeTeam{members=new List<ulong>{42,43}};RelationshipManager.ServerInstance.ByPlayer[43]=team;
        RelationshipManager.ServerInstance.Lookups=0;
        Check(OwnerOrTeammate(payer,42)&&RelationshipManager.ServerInstance.Lookups==1,"native team authorization uses one indexed lookup and supports offline owner");
        Check(t.Access(payer,oven),"current native teammate may upgrade");
        payer.Build=false;Check(!t.Access(payer,oven),"teammate still needs building authorization");payer.Build=true;
        Interface.DenyLoot=true;Check(!t.Access(payer,oven),"team access retains loot protection");Interface.DenyLoot=false;
        Interface.DenyToggle=true;Check(!t.Access(payer,oven),"team access retains oven and zone protection");Interface.DenyToggle=false;
        oven.OwnerID=0;Check(!t.Access(payer,oven),"team does not authorize ownerless world ovens");oven.OwnerID=42;
        team.members.Remove(43);Check(!t.Access(payer,oven),"stale team lookup cannot authorize departed payer");team.members.Add(43);
        t.Economics.Account="43";t.Economics.OtherBalances["42"]=500;
        string quote=Quote(t.NextLevel(null,"furnace","Speed"));var view=new View{Oven=oven};view.LevelQuotes["Speed"]=quote;
        Check(t.VisibleLevel(view,"furnace","Speed")!=null,"visible next-level quote accepted before any payment");
        Action queued=()=>t.Upgrade(payer,oven,"Speed",quote);
        team.members.Remove(42);queued();
        Check(t.Economics.WithdrawCalls==0&&t.store.Operations.Count==0&&!material.Removed,"owner leaving team before queued execution prevents all payment and material mutation");
        team.members.Add(42);queued();
        Check(t.Economics.DebitedAccount=="43"&&t.Economics.Amount==87.66m,"teammate pays own configured fee");
        Check(t.store.Facilities.Values.Single().Owner==42&&t.store.Operations.Values.Single().Player==43,"facility ownership remains placer while durable receipt names payer");
        Check(ownerMaterial.amount==100&&!ownerMaterial.Removed&&payer.inventory.containerMain.itemList.Sum(i=>i.amount)==93,"only payer inventory supplies upgrade materials");
        Check(AccountSnapshot.Matches(Path.Combine(dir,"Economics.json"),new Dictionary<string,decimal>{{"42",500},{"43",87.66m}},out _),"real persisted payer and owner accounts conserve balances");
        Check(t.VisibleLevel(view,"furnace","Speed")==null,"teammate's old UI cannot silently buy the next tier after another payer upgrades");
        t.Upgrade(owner,oven,"Speed",quote);Check(t.Economics.WithdrawCalls==1,"owner cannot reuse teammate's completed level quote");
        team.members.Remove(43);Check(!t.Access(payer,oven),"departed teammate loses subsequent upgrade access");
        RelationshipManager.ServerInstance=new TeamManager();host=null;
    }
    static void LanguageChecks()
    {
        var en=EnglishMessages();var zh=ChineseMessages();
        Check(en.Keys.OrderBy(x=>x).SequenceEqual(zh.Keys.OrderBy(x=>x)),"English and Chinese contain the same player message keys");
        foreach(var key in en.Keys)
        {
            string.Format(CultureInfo.InvariantCulture,en[key],"5","10");string.Format(CultureInfo.InvariantCulture,zh[key],"5","10");
            var pattern=@"\{[0-9]+\}";
            Check(System.Text.RegularExpressions.Regex.Matches(en[key],pattern).Cast<System.Text.RegularExpressions.Match>().Select(x=>x.Value).SequenceEqual(System.Text.RegularExpressions.Regex.Matches(zh[key],pattern).Cast<System.Text.RegularExpressions.Match>().Select(x=>x.Value)),"translation placeholders agree: "+key);
        }
        var t=new Tests();var p=new BasePlayer();t.lang.UserLanguages[p.UserIDString]="zh-CN";
        Check(t.Message(p,"Coins","1,000")=="1,000 猫币"&&t.Message(p,"Upgrade")=="升级","player Chinese locale formats price and button");
        t.lang.UserLanguages[p.UserIDString]="en";
        Check(t.Message(p,"Coins","1,000")=="1,000 Cat Coins"&&t.Message(p,"MaterialsMissing")==en["MaterialsMissing"],"player English locale covers currency and payment failure");
    }
    static void IndustrialChecks(string root)
    {
        Check(Kind("industrial.furnace.large")=="furnace.large","industrial large furnace uses canonical large-furnace profile");
        Check(Kind("electricfurnace.deployed")==null,"industrial skin does not enable electric or unrelated ovens");
        string dir=Path.Combine(root,"industrial");Directory.CreateDirectory(dir);Interface.Oxide.DataDirectory=dir;
        var t=new Tests{store=new Store(Path.Combine(dir,"store.json"),WorldId())};host=t;
        var oven=new BaseOven{ShortPrefabName="industrial.furnace.large",skinID=98765};var player=new BasePlayer();player.inventory.loot.entitySource=oven;
        ItemManager.CreateByItemID(1,100).MoveToContainer(player.inventory.containerMain,0,false);
        var level=t.NextLevel(null,"furnace.large","Speed");t.Upgrade(player,oven,"Speed",Quote(level));
        var state=t.store.Facilities.Values.Single();
        Check(state.Kind=="furnace.large"&&state.Levels["Speed"]==level.Id&&state.Skin==98765,"industrial placement upgrades with large-furnace price and preserves skin");
        var move=t.BeginTransfer(player,oven,"remove");var packed=new Item{info=new ItemInfo{shortname="industrial.furnace.large"},uid=new NetworkId{Value=888}};
        Check(CarrierShortname(oven)=="industrial.furnace.large"&&!t.Stamp(move,new Item{info=new ItemInfo{shortname="furnace.large"}}),"industrial fallback keeps native variant and rejects ordinary-furnace downgrade");
        Check(t.Stamp(move,packed)&&packed.skin==98765,"industrial removal stamps canonical item while retaining skin");
        t.CompleteTransfer(move);t.transfer=null;
        Check(t.store.Identify(packed.text,out var restored)&&restored.Multipliers["Speed"]==level.Multiplier&&restored.Skin==98765,"industrial carrier retains signed level and skin after completed removal");host=null;
    }
    static void TransferChecks(string root)
    {
        var t=new Tests{store=new Store(Path.Combine(root,"transfer.json"),WorldId())};host=t;
        var s=Facility();s.Fractions["metal.ore"]=.37m;s.Levels["Speed"]="trial-a";s.Multipliers["Speed"]=1.2m;
        Check(t.store.Write(new Dictionary<string,object>{{"facility:"+s.Id,s}}),"transfer source durable");
        var oven=new BaseOven();t.ovens[10]=new Live{Oven=oven,Id=s.Id};
        Reject(()=>t.BeginTransfer(null,oven,"pickup"),"move requires a valid actor; native/remover permissions remain responsible for access");
        Check(t.store.Operations.Count==0,"denied move creates no receipt");
        var move=t.BeginTransfer(new BasePlayer(),oven,"pickup");
        Check(t.store.Facilities[s.Id].Status=="review","move prepared before item delivery");
        var item=new Item{uid=new NetworkId{Value=123}};
        Check(t.Stamp(move,item)&&item.text!=null&&item.skin==77,"actual transfer stamps carrier before delivery");
        Check(t.store.Facilities[s.Id].Status=="packed"&&t.store.Facilities[s.Id].Entity==0,"world identity retired when packed");
        Check(!t.Stamp(move,new Item{uid=new NetworkId{Value=124}}),"second refund cannot acquire same identity");
        t.CompleteTransfer(move);t.transfer=null;
        Check(t.store.Operations[move.Operation.Id].Phase=="done"&&t.store.Facilities[s.Id].Fractions["metal.ore"]==.37m,"move preserves grade and fraction");
        string oldToken=item.text;item.Removed=true;
        var method=typeof(Tests).GetMethod("FakeRestore",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
        t.restores[method]=new RestoreContract{Text=typeof(RestoreData).GetField("text"),CountField=typeof(RestoreData).GetField("amount"),Argument=true};
        Item result=null;
        Check(RestorePrefix(method,null,new object[]{new RestoreData{text=oldToken}},ref result,out var restored)&&restored!=null,"recognized death restore prepared");
        result=new Item{uid=new NetworkId{Value=456},text=oldToken};RestorePostfix(restored,result);
        Check(t.store.Facilities[s.Id].ItemUid==456&&t.store.Identify(result.text,out _),"actual restore bridge binds new UID");
        Check(!t.store.Identify(oldToken,out _),"death reconstruction retires old carrier token");
        Check(t.store.Facilities[s.Id].Fractions["metal.ore"]==.37m,"death restoration preserves fraction");
        Item stale=null;Check(RestorePrefix(method,null,new object[]{new RestoreData{text=oldToken}},ref stale,out var replay)&&replay==null,"stale restore retains physical item without authorizing upgrade");
        result.Removed=true;var backpack=new BackpackData(result.text);var backpackMethod=typeof(BackpackData).GetMethod("ToItem");
        t.restores[backpackMethod]=new RestoreContract{Text=typeof(BackpackData).GetField("Text",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance),CountProperty=typeof(BackpackData).GetProperty("Amount"),Argument=false};
        Item partial=null;Check(RestorePrefix(backpackMethod,backpack,new object[]{1f,0},ref partial,out var zero)&&zero==null&&t.store.Facilities[s.Id].Status=="packed","zero-quantity backpack operation cannot reserve identity");
        Check(RestorePrefix(backpackMethod,backpack,new object[]{1f,-1},ref partial,out var bp)&&bp!=null,"backpack ToItem property/amount contract supported");
        result=new Item{uid=new NetworkId{Value=789},text=backpack.ToItem(1).text};RestorePostfix(bp,result);
        Check(t.store.Facilities[s.Id].ItemUid==789&&t.store.Identify(result.text,out _),"backpack reconstruction migrates carrier once");
        Check(t.store.Operations.Count==1,"repeated transport/restoration keeps bounded current transition record");
        var failure=new Tests{store=new Store(Path.Combine(root,"transfer-fail.json"),WorldId())};host=failure;
        var original=Facility();failure.store.Write(new Dictionary<string,object>{{"facility:"+original.Id,original}});failure.ovens[10]=new Live{Oven=oven,Id=original.Id};
        var refused=failure.BeginTransfer(new BasePlayer(),oven,"remove");
        RemoveFinalizer(null,false,refused);
        Check(failure.store.Facilities[original.Id].Status=="world"&&failure.store.Facilities[original.Id].Revision==original.Revision,"failed remover permissions/payment preserve original entity and revision");
        var fault=failure.BeginTransfer(new BasePlayer(),oven,"pickup");failure.store.Failed=true;
        var unmarked=new Item{uid=new NetworkId{Value=999}};
        Check(!failure.Stamp(fault,unmarked)&&unmarked.text==null,"storage failure grants no portable entitlement");
        host=t;t.Observe(new Item{uid=new NetworkId{Value=9999},text=result.text});
        Check(t.store.Facilities[s.Id].Status=="review","duplicate live carrier quarantines facility");
        host=null;
    }
