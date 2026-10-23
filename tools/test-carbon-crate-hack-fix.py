#!/usr/bin/env python3
"""Run production shim/lifecycle with installed Harmony in an isolated server Mono process.

Reads (never changes) native DLLs. Real RPC IL and installed Carbon iterator prove the
stack/branch fix. Real Harmony registration/rebuild/unpatch is exercised on the real
RPC without invoking Unity, then a pure target proves dispatch/native-side ordering.
Hook-manager/status/log/admin integration is a double; no server or game entities run.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]

SUPPORT = r'''
using System;using System.Collections.Generic;using System.Linq;using System.Reflection;using System.Reflection.Emit;using System.Runtime.CompilerServices;using HarmonyLib;
public class InfoAttribute:Attribute{public InfoAttribute(string a,string b,string c){}}
public class DescriptionAttribute:Attribute{public DescriptionAttribute(string a){}}
public class ConsoleCommandAttribute:Attribute{public ConsoleCommandAttribute(string a){}}
namespace Oxide.Plugins{public class RustPlugin{public void Puts(string s){TestEnv.Log.Add(s);}public void PrintError(string s){TestEnv.Log.Add(s);}public void PrintWarning(string s){TestEnv.Log.Add(s);}}}
public static class FixtureConsole{public class Arg{public object Connection;public bool IsAdmin;public string Reply;public List<string> Replies=new List<string>();public void ReplyWith(string s){Reply=s;Replies.Add(s);}}}
namespace API.Hooks{public enum HookState{Inactive,Warning,Failure,Success}}
namespace Carbon{public static class Community{public static RuntimeData Runtime=new RuntimeData();}public class RuntimeData{public Manager HookManager=new Manager();}public class Manager{public List<object> LoadedDynamicHooks=new List<object>();}}
namespace Carbon.Hooks{public class HookEx{
 private TypeInfo _patchMethod;public string HookName="CanHackCrate",Identifier=TestEnv.BadOwner,TargetMethod="RPC_Hack";public Type TargetType=typeof(HackableLockedCrate);
 public API.Hooks.HookState Status=API.Hooks.HookState.Failure;public bool IsInstalled=>Status==API.Hooks.HookState.Success||Status==API.Hooks.HookState.Warning;public string LastError;public int Applications;public bool Fail;
 public HookEx(Type type){_patchMethod=type.GetTypeInfo();}public void Definition(Type t){_patchMethod=t.GetTypeInfo();}
 public void SetStatus(API.Hooks.HookState s,string e){Status=s;LastError=e;}
 public bool ApplyPatch(){if(IsInstalled)return true;Applications++;if(Fail){LastError="fixture failure";return false;}try{new Harmony(Identifier).Patch(TestEnv.Target,transpiler:new HarmonyMethod(_patchMethod.GetMethod("Transpiler")){priority=700});SetStatus(API.Hooks.HookState.Success,null);return true;}catch(Exception e){SetStatus(API.Hooks.HookState.Failure,e.Message);return false;}}
}}
public static class TestEnv{
 public const string Owner="rustpve.compat.crate-hack-stack.v1",BadOwner="d5fb6bc124da4ddb83891c9560f521f1";
 public static List<string> Log=new List<string>();public static bool FixtureMode,Native=true;public static MethodInfo Bad,Target;
 public static MethodInfo Shim=>AccessTools.Method(typeof(Oxide.Plugins.CarbonCrateHackFix),"EntryShim");
 public static T Call<T>(string name,params object[] args){return (T)AccessTools.Method(typeof(Oxide.Plugins.CarbonCrateHackFix),name).Invoke(null,args);}
 public static void Invoke(object plugin,string name,params object[] args){AccessTools.Method(plugin.GetType(),name).Invoke(plugin,args);}
 public static void A(bool value,string name){if(!value)throw new Exception("FAIL: "+name);Checks++;}public static int Checks;
 public static Carbon.Hooks.HookEx Hook(Type type){var h=new Carbon.Hooks.HookEx(type);Carbon.Community.Runtime.HookManager.LoadedDynamicHooks.Clear();Carbon.Community.Runtime.HookManager.LoadedDynamicHooks.Add(h);return h;}
 public static HarmonyLib.Patch[] P()=>Harmony.GetPatchInfo(Target)?.Transpilers.ToArray()??new HarmonyLib.Patch[0];
 public static void Clear(){new Harmony(BadOwner).UnpatchAll(BadOwner);new Harmony(Owner).UnpatchAll(Owner);new Harmony("unknown").UnpatchAll("unknown");}
}
// This pure target deliberately has the installed RPC's exact first eight opcodes.
public class Player{}
public struct Message{public Player player;}
public class PureCrate{
 public bool Being;public int Analytics,Started,HackingStarted;public Player Original;
 [MethodImpl(MethodImplOptions.NoInlining)]public bool IsBeingHacked(){return Being;}
 [MethodImpl(MethodImplOptions.NoInlining)]public static void OnLockedCrateStarted(Player player,PureCrate crate){crate.Analytics++;}
 [MethodImpl(MethodImplOptions.NoInlining)]public void StartHacking(){Started++;HackingStarted++;}
 [MethodImpl(MethodImplOptions.NoInlining)]public void RPC_Hack(Message msg){if(IsBeingHacked())return;OnLockedCrateStarted(msg.player,this);Original=msg.player;StartHacking();}
}
namespace Carbon{public static class HookCaller{public static int Calls;public static object Result;public static object Player,Crate;[MethodImpl(MethodImplOptions.NoInlining)]public static object CallStaticHook(uint id,object player,object crate){Calls++;Player=player;Crate=crate;return Result;}}}
public static class BadFixture{
 public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> Instructions,ILGenerator Generator,MethodBase Method){return Inject(Instructions,Generator,7);}
 public static IEnumerable<CodeInstruction> Inject(IEnumerable<CodeInstruction> input,ILGenerator gen,int index){int x=0;foreach(var old in input){if(x++==index){var continuation=gen.DefineLabel();var first=new CodeInstruction(OpCodes.Ldc_I4,1229062350);first.labels.AddRange(old.labels);old.labels.Clear();yield return first;yield return new CodeInstruction(OpCodes.Ldarg_1);yield return new CodeInstruction(OpCodes.Ldfld,typeof(Message).GetField("player"));yield return new CodeInstruction(OpCodes.Ldarg_0);yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(Carbon.HookCaller),"CallStaticHook"));yield return new CodeInstruction(OpCodes.Ldnull);yield return new CodeInstruction(OpCodes.Beq_S,continuation);yield return new CodeInstruction(OpCodes.Ret);old.labels.Add(continuation);}yield return old;}}
}
public static class GoodFixture{public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> Instructions,ILGenerator Generator){return BadFixture.Inject(Instructions,Generator,4);}}
public static class Unknown{public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions){return instructions;}}
public class Program{
 static void A(bool b,string s){TestEnv.A(b,s);}
 static object Plugin()=>new Oxide.Plugins.CarbonCrateHackFix();
 static void Recover(object p)=>TestEnv.Invoke(p,"Recover");static void Unload(object p)=>TestEnv.Invoke(p,"Unload");
 static void Rebuild()=>new Harmony(TestEnv.Owner).CreateProcessor(TestEnv.Target).Patch();
 static List<CodeInstruction> CarbonIL(MethodInfo bad,List<CodeInstruction> input,MethodBase rpc){var gen=new DynamicMethod("proof",typeof(void),new Type[0]).GetILGenerator();var labels=new Dictionary<Label,Label>();foreach(var c in input)foreach(var l in c.labels)if(!labels.ContainsKey(l))labels[l]=gen.DefineLabel();var copy=input.Select(c=>{var n=new CodeInstruction(c);n.labels=c.labels.Select(l=>labels[l]).ToList();if(c.operand is Label branch)n.operand=labels[branch];else if(c.operand is Label[] ls)n.operand=ls.Select(x=>labels[x]).ToArray();return n;}).ToList();return ((IEnumerable<CodeInstruction>)bad.Invoke(null,new object[]{copy,gen,rpc})).ToList();}
 // Control-flow stack proof follows every branch (including null/non-null hook results).
 static List<int> RetDepths(List<CodeInstruction> code){var labels=new Dictionary<Label,int>();for(int i=0;i<code.Count;i++)foreach(var l in code[i].labels)labels[l]=i;var seen=new HashSet<string>();var q=new Queue<Tuple<int,int>>();var rets=new List<int>();q.Enqueue(Tuple.Create(0,0));while(q.Count>0){var at=q.Dequeue();int i=at.Item1,depth=at.Item2;if(!seen.Add(i+":"+depth))continue;A(depth>=0&&depth<16,"bounded valid stack");var c=code[i];if(c.opcode==OpCodes.Ret){rets.Add(depth);continue;}if(c.opcode==OpCodes.Call||c.opcode==OpCodes.Callvirt){var m=(MethodInfo)c.operand;depth-=m.GetParameters().Length+(m.IsStatic?0:1);if(m.ReturnType!=typeof(void))depth++;}else{depth-=Pop(c.opcode.StackBehaviourPop);depth+=Push(c.opcode.StackBehaviourPush);}A(depth>=0,"no stack underflow at "+i+" "+c);if(c.opcode.FlowControl==FlowControl.Branch){q.Enqueue(Tuple.Create(labels[(Label)c.operand],depth));continue;}if(c.opcode.FlowControl==FlowControl.Cond_Branch)q.Enqueue(Tuple.Create(labels[(Label)c.operand],depth));if(i+1<code.Count)q.Enqueue(Tuple.Create(i+1,depth));}return rets;}
 static int Pop(StackBehaviour s){switch(s){case StackBehaviour.Pop0:return 0;case StackBehaviour.Pop1:case StackBehaviour.Popi:case StackBehaviour.Popref:return 1;case StackBehaviour.Pop1_pop1:case StackBehaviour.Popi_pop1:case StackBehaviour.Popi_popi:case StackBehaviour.Popref_pop1:case StackBehaviour.Popref_popi:return 2;default:throw new Exception("unhandled pop "+s);}}
 static int Push(StackBehaviour s){switch(s){case StackBehaviour.Push0:return 0;case StackBehaviour.Push1:case StackBehaviour.Pushi:case StackBehaviour.Pushref:return 1;case StackBehaviour.Push1_push1:return 2;default:throw new Exception("unhandled push "+s);}}
 static int HookCalls(List<CodeInstruction> c)=>c.Count(i=>i.opcode==OpCodes.Call&&i.operand is MethodInfo m&&m.DeclaringType.FullName=="Carbon.HookCaller"&&m.Name=="CallStaticHook");
 static void NativeProof(){
 var real=AccessTools.Method(typeof(HackableLockedCrate),"RPC_Hack",new[]{typeof(BaseEntity.RPCMessage)});TestEnv.Target=real;
 var assembly=Assembly.LoadFrom("carbon/managed/hooks/Carbon.Hooks.Oxide.dll");var type=assembly.GetType("Carbon.Hooks.Category_Player+Player_HackableLockedCrate+Player_HackableLockedCrate_d5fb6bc124da4ddb83891c9560f521f1");var bad=type.GetMethod("Transpiler");TestEnv.Bad=bad;var h=TestEnv.Hook(type);
 var nativeText=TestEnv.Call<string>("InstructionText",PatchProcessor.GetOriginalInstructions(real));A(TestEnv.Call<string>("TextHash",nativeText)=="451f5b4f52e72ba338e586b75e18fbad85bee4720363d623537db0b25a25c202","real original instruction digest frozen");var nativeArg=new FixtureConsole.Arg{IsAdmin=true,Connection=new object()};TestEnv.Invoke(Plugin(),"NativeStatus",nativeArg);A(nativeArg.Replies.Any(x=>x.Contains("Instructions=32")&&x.Contains("InstructionsHash=451f5b4f52e72ba338e586b75e18fbad85bee4720363d623537db0b25a25c202")),"admin native diagnostics execute production text");A(nativeArg.Replies.Count==1,"admin native diagnostics use one complete RCON reply");A(nativeArg.Reply.Split('\n').Any(x=>x.StartsWith("RawIL=")&&x.Length==182),"admin exact88bytes hex diagnostics");A(nativeArg.Reply.Contains("0:ldarg.0")&&nativeArg.Reply.Contains("31:ret"),"admin reply includes first and last native instruction");A(nativeArg.Replies.Any(x=>x.Contains("Assembly=Assembly-CSharp"))&&nativeArg.Replies.Any(x=>x.Contains("ExpectedMVID=616082a0-36f4-4680-a1ab-efc5766796cc")),"admin source and expected identity diagnostics");
 // Carbon.Startup Publicizer.AssemblyCSharp.Execute -> InjectIPlayer adds
 // BasePlayer.IPlayer (installed InjectIPlayer IL0092-00b8). Later field RIDs move +1;
 // BasePlayer.userID precedes the new field and stays unchanged. No generic call changes.
 // The live variant is captured diagnostics, not executed as a loaded game assembly here.
 var offlineRaw=(byte[])real.GetMethodBody().GetILAsByteArray().Clone();var liveHex="02282B2800062C012A037B2905000402283C92000602037B290500047BB308000428A201000A7DC3120004027BC2120004285300000A2D19037B29050004252D03262B0D027BC21200041628F71A00062602283C2800062A";var liveRaw=Enumerable.Range(0,liveHex.Length/2).Select(i=>Convert.ToByte(liveHex.Substring(i*2,2),16)).ToArray();
 var delta=offlineRaw.Select((b,i)=>i).Where(i=>offlineRaw[i]!=liveRaw[i]).ToArray();A(delta.SequenceEqual(new[]{39,45,70}),"captured live raw IL differs only at three field token bytes");A(delta.All(i=>liveRaw[i]==offlineRaw[i]+1),"captured live field token shift exactly plus one");
 string runtimeText=nativeText.Replace("/040012c2 HackableLockedCrate System.UInt64 originalHackerPlayerId","/040012c3 HackableLockedCrate System.UInt64 originalHackerPlayerId").Replace("/040012c1 HackableLockedCrate System.String achievementStartHacking","/040012c2 HackableLockedCrate System.String achievementStartHacking");
 string runtimeHash;using(var sha=System.Security.Cryptography.SHA256.Create())runtimeHash=BitConverter.ToString(sha.ComputeHash(liveRaw)).Replace("-", "").ToLowerInvariant();string runtimeInstructions=TestEnv.Call<string>("TextHash",runtimeText);A(runtimeHash=="7c7c9554ec35d1725f43f29573302c22b46689d331b820a115ae2dda6386b5a6"&&runtimeInstructions=="cd34aecc74c58e07d4483ffc80136c464a66019715f4b53d824bfc0cd7723493","all32 captured live instructions match offline operations/member signatures/branches with only three resolved field tokens changed");
 string module=real.Module.ModuleVersionId.ToString(),offlineHash=TestEnv.Call<string>("Fingerprint",real),offlineInstructions=TestEnv.Call<string>("TextHash",nativeText);A(TestEnv.Call<bool>("NativeTuple",module,offlineHash,offlineInstructions),"production tuple accepts complete offline evidence");A(TestEnv.Call<bool>("NativeTuple",module,runtimeHash,runtimeInstructions),"production tuple accepts complete captured live evidence");A(!TestEnv.Call<bool>("NativeTuple",module,offlineHash,runtimeInstructions)&&!TestEnv.Call<bool>("NativeTuple",module,runtimeHash,offlineInstructions),"production tuple rejects cross-mixed evidence");A(!TestEnv.Call<bool>("NativeTuple",Guid.NewGuid().ToString(),runtimeHash,runtimeInstructions),"production tuple rejects changed module");A(!TestEnv.Call<bool>("NativeTuple",module,runtimeHash,TestEnv.Call<string>("TextHash",runtimeText.Replace("originalHackerPlayerId","differentField"))),"production tuple rejects one changed resolved operand");var changed=(byte[])liveRaw.Clone();changed[39]++;string changedHash;using(var sha=System.Security.Cryptography.SHA256.Create())changedHash=BitConverter.ToString(sha.ComputeHash(changed)).Replace("-", "").ToLowerInvariant();A(!TestEnv.Call<bool>("NativeTuple",module,changedHash,runtimeInstructions),"production tuple rejects one changed raw token");
 A(TestEnv.Call<bool>("NativeMatches"),"real native hash + MVID match");A(TestEnv.Call<bool>("IsBadDefinition",bad),"real Carbon iterator hash + MVID match");
 var state=(Type)bad.GetCustomAttributesData().Single(a=>a.AttributeType.FullName=="System.Runtime.CompilerServices.IteratorStateMachineAttribute").ConstructorArguments[0].Value;string definitionHash=TestEnv.Call<string>("Fingerprint",AccessTools.Method(state,"MoveNext")),definitionModule=bad.Module.ModuleVersionId.ToString(),definitionType=bad.DeclaringType.FullName;
 A(TestEnv.Call<bool>("DefinitionTuple",definitionModule,definitionType,definitionHash),"updated Carbon exact definition tuple accepted");
 A(!TestEnv.Call<bool>("DefinitionTuple","2272330c-8142-40dd-8a56-3a1c8bfec0d9",definitionType,definitionHash),"old module cannot authorize new definition");
 A(!TestEnv.Call<bool>("DefinitionTuple",definitionModule,definitionType,"d6c28f856d30a87fb7d19cb09d0313963916ad2d1607e36db45bcb6c9cabc16c"),"old iterator hash cannot authorize new definition");
 A(!TestEnv.Call<bool>("DefinitionTuple",definitionModule,definitionType.Replace(TestEnv.BadOwner,"unknown-owner"),definitionHash),"unknown definition type rejected");
 A(!TestEnv.Call<bool>("DefinitionTuple",Guid.NewGuid().ToString(),definitionType,definitionHash),"unreviewed regenerated hook module rejected");
 A(nativeArg.Reply.Contains("DefinitionOwner="+TestEnv.BadOwner)&&nativeArg.Reply.Contains("DefinitionMVID="+definitionModule)&&nativeArg.Reply.Contains("IteratorHash="+definitionHash),"single native diagnostic includes current exact framework definition");

 var broken=CarbonIL(bad,PatchProcessor.GetOriginalInstructions(real),real);A(RetDepths(broken).Contains(2),"installed Carbon return leaks two stack operands");
 var original=PatchProcessor.GetOriginalInstructions(real);var padded=((IEnumerable<CodeInstruction>)TestEnv.Shim.Invoke(null,new object[]{original,real})).ToList();A(padded.Count==original.Count+3&&padded.Take(3).All(x=>x.opcode==OpCodes.Nop),"production EntryShim adds exactly three NOPs to real RPC");
 var fixedIL=CarbonIL(bad,padded,real);A(RetDepths(fixedIL).All(d=>d==0),"all real RPC return paths empty after real Carbon iterator");A(HookCalls(fixedIL)==1,"actual Carbon emits single dispatch");
 A(fixedIL.Count==40+3,"no hidden native work added");A(original[3].opcode==OpCodes.Ret&&padded[6].opcode==OpCodes.Ret,"early IsBeingHacked return preserved");
 var plugin=Plugin();Recover(plugin);A(h.IsInstalled&&h.Applications==1&&TestEnv.P().Length==2,"real RPC real Harmony real Carbon recovery");Recover(Plugin());A(h.Applications==1&&TestEnv.P().Length==2,"real RPC repeat recovery reuses single owner");Unload(plugin);Rebuild();A(TestEnv.P().Length==2,"real RPC retained shim rebuild succeeds");
 var resident=TestEnv.P().Single(p=>p.owner==TestEnv.Owner).PatchMethod;
 var twin=Assembly.Load(System.IO.File.ReadAllBytes(Assembly.GetExecutingAssembly().Location));A(!ReferenceEquals(twin,Assembly.GetExecutingAssembly())&&twin.GetType("Oxide.Plugins.CarbonCrateHackFix")!=typeof(Oxide.Plugins.CarbonCrateHackFix),"reload uses a distinct assembly and plugin Type");var env=twin.GetType("TestEnv");env.GetField("Target").SetValue(null,real);env.GetMethod("Hook").Invoke(null,new object[]{type});var next=Activator.CreateInstance(twin.GetType("Oxide.Plugins.CarbonCrateHackFix"));AccessTools.Method(next.GetType(),"Recover").Invoke(next,null);
 A(TestEnv.P().Length==2&&TestEnv.P().Single(p=>p.owner==TestEnv.Owner).PatchMethod==resident,"cross-assembly same-source reload reuses resident shim without extra registration");
 var twinLog=(System.Collections.IEnumerable)env.GetField("Log").GetValue(null);A(twinLog.Cast<string>().Any(x=>x.StartsWith("recovered;")),"cross-assembly same-source reload actually recovered");AccessTools.Method(next.GetType(),"Unload").Invoke(next,null);Rebuild();A(TestEnv.P().Length==2,"cross-assembly unload retains original static registration");
 // Remove the actual Carbon owner first; removing shim first would regenerate bad IL.
 new Harmony(TestEnv.BadOwner).UnpatchAll(TestEnv.BadOwner);Carbon.Community.Runtime.HookManager.LoadedDynamicHooks.Clear();Unload(plugin);A(TestEnv.P().Length==0,"real RPC safe clean removal after bad definition absent");
 Console.WriteLine("PASS: installed RPC32 + Carbon iterator40 -> fixed43; original bad ret stack2; all fixed ret stacks0; real Harmony recover/rebuild/remove");
 }
 static void Dispatch(object result,bool being){var crate=new PureCrate{Being=being};var player=new Player();Carbon.HookCaller.Calls=0;Carbon.HookCaller.Result=result;crate.RPC_Hack(new Message{player=player});A(Carbon.HookCaller.Calls==(being?0:1),"dispatch count with early-return/result");bool run=!being&&result==null;A(crate.Analytics==(run?1:0)&&crate.Started==(run?1:0)&&crate.HackingStarted==(run?1:0),"native side effects exactly preserved");A(crate.Original==(run?player:null),"original player identity/denied unchanged");if(!being)A(ReferenceEquals(Carbon.HookCaller.Player,player)&&ReferenceEquals(Carbon.HookCaller.Crate,crate),"hook arguments preserve references");}
 static void Lifecycle(){
 TestEnv.FixtureMode=true;TestEnv.Target=AccessTools.Method(typeof(PureCrate),"RPC_Hack");AccessTools.Field(typeof(Oxide.Plugins.CarbonCrateHackFix),"Rpc").SetValue(null,TestEnv.Target);TestEnv.Bad=AccessTools.Method(typeof(BadFixture),"Transpiler");
 var first=PatchProcessor.GetOriginalInstructions(TestEnv.Target);A(first[3].opcode==OpCodes.Ret&&first[7].opcode==OpCodes.Call,"pure target matches bad insertion geometry");
 foreach(var state in new[]{API.Hooks.HookState.Inactive,API.Hooks.HookState.Success,API.Hooks.HookState.Warning}){var inactive=TestEnv.Hook(typeof(BadFixture));inactive.Status=state;Recover(Plugin());A(TestEnv.P().Length==0&&inactive.Applications==0,"missing nonFailure never forced installed");}
 var h=TestEnv.Hook(typeof(BadFixture));var p=Plugin();var arg=new FixtureConsole.Arg{Connection=new object()};TestEnv.Invoke(p,"Retry",arg);A(TestEnv.P().Length==0&&h.Applications==0,"ordinary connection cannot recover");TestEnv.Invoke(p,"Status",arg);A(arg.Reply==null,"ordinary connection cannot diagnose");TestEnv.Invoke(p,"NativeStatus",arg);A(arg.Reply==null,"ordinary connection cannot read native diagnostics");
 Recover(p);A(h.Applications==1&&h.IsInstalled&&TestEnv.P().Length==2,"missing failed installs exact one bad and shim");Dispatch(null,false);Dispatch(false,false);Dispatch(true,false);Dispatch(1,false);Dispatch(null,true);
 h.Status=API.Hooks.HookState.Failure;Recover(p);A(h.Applications==1&&h.IsInstalled&&TestEnv.P().Length==2,"registered failed rebuilds without double registration");
 Unload(p);A(TestEnv.P().Length==2,"unload retains static process repair");Recover(Plugin());A(h.Applications==1&&TestEnv.P().Length==2,"reload reuses owner");Rebuild();Dispatch(null,false);
 new Harmony(TestEnv.BadOwner).UnpatchAll(TestEnv.BadOwner);A(TestEnv.P().Length==1,"Carbon unsubscribe leaves shim");h.Status=API.Hooks.HookState.Inactive;A(h.ApplyPatch(),"later Carbon subscription applies without plugin instance");Dispatch(false,false);A(TestEnv.P().Length==2,"later Carbon subscription exact one");
 // Definition changes before the old registered patch has been removed.
 h.Definition(typeof(GoodFixture));Unload(p);Rebuild();Dispatch(null,false);A(PatchProcessor.GetCurrentInstructions(TestEnv.Target).Take(3).All(i=>i.opcode==OpCodes.Nop),"registered old bad retains padding through definition transition");
 new Harmony(TestEnv.BadOwner).UnpatchAll(TestEnv.BadOwner);new Harmony(TestEnv.BadOwner).Patch(TestEnv.Target,transpiler:new HarmonyMethod(AccessTools.Method(typeof(GoodFixture),"Transpiler")){priority=700});A(PatchProcessor.GetCurrentInstructions(TestEnv.Target)[0].opcode!=OpCodes.Nop,"corrected platform no NOPs");Unload(p);A(TestEnv.P().Length==1&&TestEnv.P()[0].owner==TestEnv.BadOwner,"corrected platform removes own shim safely");Dispatch(null,false);TestEnv.Clear();
 h=TestEnv.Hook(typeof(GoodFixture));Recover(p);A(TestEnv.P().Length==0&&h.Applications==0,"corrected definition never installed by compat");
 h=TestEnv.Hook(typeof(BadFixture));TestEnv.Native=false;Recover(p);A(TestEnv.P().Length==0&&h.Applications==0,"native mismatch does not install");TestEnv.Native=true;
 new Harmony("unknown").Patch(TestEnv.Target,transpiler:new HarmonyMethod(AccessTools.Method(typeof(Unknown),"Transpiler")));Recover(p);A(TestEnv.P().Length==1&&h.Applications==0,"unknown upstream transpiler refused");TestEnv.Clear();
 new Harmony(TestEnv.Owner).Patch(TestEnv.Target,transpiler:new HarmonyMethod(AccessTools.Method(typeof(Unknown),"Transpiler")));Recover(p);Unload(p);A(TestEnv.P().Length==1&&h.Applications==0,"unknown owner not replaced or unpatched");TestEnv.Clear();
 h=TestEnv.Hook(typeof(BadFixture));h.Fail=true;Recover(p);A(TestEnv.P().Length==1&&h.Status==API.Hooks.HookState.Failure,"apply failure not marked healthy");Unload(p);h.Fail=false;Recover(Plugin());A(TestEnv.P().Length==2&&h.Applications==2,"failed recovery safely retried once");
 var admin=new FixtureConsole.Arg{Connection=new object(),IsAdmin=true};TestEnv.Invoke(p,"Status",admin);A(admin.Reply.Contains("Shim=1")&&admin.Reply.Contains("CarbonTranspiler=1")&&admin.Reply.Contains("ProcessRetained=True"),"admin real diagnostics");
 new Harmony(TestEnv.BadOwner).UnpatchAll(TestEnv.BadOwner);Carbon.Community.Runtime.HookManager.LoadedDynamicHooks.Clear();Unload(p);
 // Canonical implementation hash sees changed helpers despite identical entry bytes.
 var hashA=HashType(1);var hashB=HashType(2);A(TestEnv.Call<string>("Fingerprint",hashA.GetMethod("Entry"))==TestEnv.Call<string>("Fingerprint",hashB.GetMethod("Entry")),"helper fixture identical raw entry tokens");A(TestEnv.Call<string>("Implementation",hashA)!=TestEnv.Call<string>("Implementation",hashB),"same fullname and same entry bytes with changed helper rejects old implementation");A(TestEnv.Call<string>("Implementation",hashA)==TestEnv.Call<string>("Implementation",HashType(3)),"same helper in separate assembly canonical hash equal");
 var input=PatchProcessor.GetOriginalInstructions(TestEnv.Target);A(!TestEnv.Call<bool>("SameInput",new List<CodeInstruction>{new CodeInstruction(OpCodes.Nop)},input),"changed input refused");
 Console.WriteLine("PASS: production lifecycle actual Harmony retain/reload/rebuild/transition/failure/admin; pure dispatch null/non-null/already-hacked");
 }
 static Type HashType(int value)=>Assembly.LoadFrom(System.IO.Path.Combine(Environment.GetEnvironmentVariable("CRATE_FIXTURE_WORK"),"Hash"+value+".dll")).GetType("Identical.Name");
 public static int Main(){try{NativeProof();Lifecycle();Console.WriteLine("PASS: "+TestEnv.Checks+" assertions; isolated installed Mono/Harmony, no runtime server load or Unity execution");return 0;}catch(Exception e){Console.WriteLine(e);Console.WriteLine(string.Join("\n",TestEnv.Log));return 1;}}
}

'''


def run(dotnet):
    source = (ROOT / 'src/plugins/CarbonCrateHackFix.cs').read_text()
    # Production native/definition fingerprint checks run untouched in NativeProof.
    # Only pure-target metadata gates become explicit integration doubles afterwards.
    # Rpc readonly is relaxed solely so one process can switch to the pure target.
    source = 'using ConsoleSystem = FixtureConsole;\n' + source
    source = source.replace('private static readonly MethodInfo Rpc', 'private static MethodInfo Rpc', 1)
    source = source.replace('if (method?.DeclaringType?.FullName != BadType', 'if (TestEnv.FixtureMode) return method == TestEnv.Bad;\n            if (method?.DeclaringType?.FullName != BadType', 1)
    source = source.replace('private static bool NativeMatches()\n        {', 'private static bool NativeMatches()\n        {\n            if (TestEnv.FixtureMode) return TestEnv.Native;', 1)
    root = str(ROOT)
    mono = ROOT / 'RustDedicated_Data/MonoBleedingEdge/x86_64'
    managed = ROOT / 'RustDedicated_Data/Managed'
    sdk = subprocess.check_output([dotnet, '--list-sdks'], text=True).splitlines()[-1]
    version, base = sdk.split(' [')
    csc = Path(base.rstrip(']')) / version / 'Roslyn/bincore/csc.dll'
    with tempfile.TemporaryDirectory(prefix='cratehack-native-') as directory:
        work = Path(directory)
        (work / 'Production.cs').write_text(source)
        (work / 'Fixture.cs').write_text(SUPPORT)
        # Embed only installed Mono into a new process. System.Native dllmap fixes
        # the standalone embedder's library directory; no server file is changed.
        (work / 'runner.c').write_text(r'''#include <stdio.h>
#include <dlfcn.h>
int main(int n,char**v){void*h=dlopen("MONO/libmonobdwgc-2.0.so",RTLD_NOW|RTLD_GLOBAL);if(!h){puts(dlerror());return 2;}
void(*set)(const char*,const char*)=dlsym(h,"mono_set_dirs");void(*parse)(const char*)=dlsym(h,"mono_config_parse");void(*map)(void*,const char*,const char*,const char*,const char*)=dlsym(h,"mono_dllmap_insert");void*(*init)(const char*,const char*)=dlsym(h,"mono_jit_init_version");void*(*open)(void*,const char*)=dlsym(h,"mono_domain_assembly_open");int(*run)(void*,void*,int,char**)=dlsym(h,"mono_jit_exec");set("MANAGED","ROOT/RustDedicated_Data/MonoBleedingEdge/etc");parse(NULL);map(NULL,"System.Native",NULL,"MONO/libmono-native.so",NULL);void*d=init("offline-cratehack","v4.0.30319");void*a=open(d,v[1]);if(!a)return 3;return run(d,a,n-1,v+1);}
'''.replace('MANAGED', str(managed)).replace('MONO', str(mono)).replace('ROOT', root))
        subprocess.run(['gcc', '-o', str(work / 'runner'), str(work / 'runner.c'), '-ldl'], check=True)
        refs = [managed / n for n in ('mscorlib.dll', 'System.dll', 'System.Core.dll', 'Assembly-CSharp.dll', 'UnityEngine.CoreModule.dll')]
        refs += [ROOT / 'carbon/managed/lib/0Harmony.dll']
        command = [dotnet, str(csc), '-nologo', '-noconfig', '-nostdlib', '-optimize+', '-langversion:7.3', '-target:exe', '-out:' + str(work / 'Fixture.exe')]
        command += ['-r:' + str(p) for p in refs]
        command += [str(work / 'Production.cs'), str(work / 'Fixture.cs')]
        for number, value in ((1, 1), (2, 2), (3, 1)):
            helper = work / f'Hash{number}.cs'
            helper.write_text('namespace Identical {public static class Name {public static int Helper()=>'
                              + str(value) + ';public static int Entry()=>Helper();}}')
            helper_command = [dotnet, str(csc), '-nologo', '-noconfig', '-nostdlib', '-optimize+',
                              '-target:library', '-out:' + str(work / f'Hash{number}.dll'),
                              '-r:' + str(managed / 'mscorlib.dll'), str(helper)]
            subprocess.run(helper_command, check=True, cwd=ROOT)
        result = subprocess.run(command, cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if result.returncode:
            raise RuntimeError(result.stdout)
        env = os.environ.copy()
        env['CRATE_FIXTURE_WORK'] = str(work)
        env['MONO_PATH'] = ':'.join(map(str, (managed, ROOT / 'carbon/managed/lib', ROOT / 'carbon/managed', ROOT / 'carbon/managed/hooks')))
        result = subprocess.run([str(work / 'runner'), str(work / 'Fixture.exe')], cwd=ROOT, env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=90)
        print(result.stdout, end='')
        if result.returncode:
            raise RuntimeError(f'Installed Mono fixture exited {result.returncode}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    run(parser.parse_args().dotnet)
