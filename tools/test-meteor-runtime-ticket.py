#!/usr/bin/env python3
"""Two compiled Meteor continuations, real files and actual Mono/Harmony ownership.

Production initialization, payment, queue and unload methods are extracted
unchanged. Game APIs are counted doubles. No server or live data is accessed.
The private Mono runner follows test-oil-rig-runtime-ticket.py in this repository.
"""
import argparse
import importlib.util
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('meteor_fixture', ROOT / 'tools/test-meteor-shower.py')
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)

PROBES = r'''
 static string ProbeRoot;static int ProbeMode;private BasePlayer probePlayer;private Actor probeActor;private Node probeNode;private HackableLockedCrate probeCrate;private int probeKillStart;public int CompletedPayments;
 public static object ProbeStart(string directory,int mode){ProbeRoot=directory;ProbeMode=mode;Directory.CreateDirectory(directory);if(mode==2)File.WriteAllText(Path.Combine(directory,"MeteorShower/settlements.json"),"broken");return Boot(true);}
 public static object ProbeStartEarly(string directory,int mode,Action callback){SaveRestore.ReadHook=callback;return ProbeStart(directory,mode);}
 public bool ProbeCurrent()=>MeteorWorkCurrent();public bool ProbeReady()=>ready;public bool ProbeStatic()=>ReferenceEquals(instance,this);
 public bool ProbeBind(){try{BindMeteorWork();}catch(OperationCanceledException){}return MeteorWorkCurrent();}
 public void ProbeQueue(bool receipt){probePlayer=new BasePlayer();probeNode=NewNode(this,"stone",10);probeCrate=new HackableLockedCrate();IndexCrate(probeCrate,1000f);var actor=probeActor=TrackActor(probePlayer);if(receipt){Settle(probeNode,actor,probeNode.Stock.Claim(2500,false));}else if(!QueuePayment("stones",2500,actor,r=>{CompletedPayments++;SaveAudit();}))throw new Exception("payment admission failed");}
 public void ProbeFactory(Action action){ItemManager.NativeCallback=action;}
 public void ProbeGive(Action action){probePlayer.inventory.Callback=action;}
 public void ProbePump(){if(meteorWork.Count>0)timer.Frame();}
 public void ProbeDrain(){for(int i=0;i<10000&&meteorWork.Count>0&&MeteorWorkCurrent();i++)timer.Frame();}
 public void ProbeFinancial(){DrainMeteorPayments();timer.Frame();}
 public void ProbeWorldRead(Action action){SaveRestore.ReadHook=action;}
 public int ProbeCreated()=>ItemManager.Created.Count;public int ProbeGiven()=>probePlayer?.inventory.Delivered.Count??0;
 public int ProbeRemoved()=>ItemManager.Created.Count(i=>i.Removed);public int ProbeKills()=>BaseNetworkable.NativeKills-probeKillStart;
 public int ProbeCompletions()=>CompletedPayments;public bool ProbeWrite()=>SaveAudit();
 public int ProbePending()=>probeActor?.PendingPayments??0;
 public void ProbeUnload()=>Unload();public void ProbeOldTimers(){timer.Frame();RunDeferred();}
 public static void ProbePostfix(ref int __result){if(instance!=null&&instance.MeteorWorkCurrent())__result=2;}
 public void ProbePatch(){var h=new Harmony(PatchId);h.Patch(typeof(SharedTarget).GetMethod("Value"),postfix:new HarmonyMethod(typeof(MeteorShower),nameof(ProbePostfix)));}
 public void ProbeKill(Action action){probeKillStart=BaseNetworkable.NativeKills;probeNode=NewNode(this,"stone",10);probePlayer=new BasePlayer();Attach(this,probeNode,probePlayer);BaseNetworkable.NativeKillCallback=action;Unload();}
 public bool ProbeOldPrefixes(){var n=probeNode;var c=C4(n);c.Creator(probePlayer);int count=charges.Count;StickPrefix(c,n.Ore);bool ore=OreAttackPrefix(n.Ore,Pick(probePlayer));return ore&&charges.Count==count&&c.damageTypes.Count==1&&c.enableSaving&&MarkerPrefix(probeCrate)&&LootRefreshPrefix(probeCrate);}
'''

DRIVER = r'''
using System;using System.IO;using System.Linq;using System.Reflection;using System.Collections.Generic;
class Driver{
 static int checks;static void A(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static object Call(object value,string name,params object[]args)=>value.GetType().GetMethod(name).Invoke(value,args);
 static object Start(Type type,string root,int mode=0)=>type.GetMethod("ProbeStart").Invoke(null,new object[]{root,mode});
 static object Early(Type type,string root,int mode,object old)=>type.GetMethod("ProbeStartEarly").Invoke(null,new object[]{root,mode,(Action)(()=>{A(!(bool)Call(old,"ProbeCurrent"),"old ticket is already retired during successor world read, before new Init returns");A((bool)Call(old,"ProbeOldPrefixes"),"old production prefixes are inert during successor initialization");})});
 static Dictionary<string,byte[]> Files(string root)=>Directory.GetFiles(root,"*",SearchOption.AllDirectories).ToDictionary(p=>p.Substring(root.Length),File.ReadAllBytes);
 static bool Same(Dictionary<string,byte[]> before,string root){var after=Files(root);return before.Count==after.Count&&before.All(p=>after.TryGetValue(p.Key,out var bytes)&&bytes.SequenceEqual(p.Value));}
 static void Main(string[]args){var oldType=Assembly.LoadFile(args[0]).GetType("MeteorShower");var newType=Assembly.LoadFile(args[1]).GetType("MeteorShower");A(oldType.Assembly!=newType.Assembly,"independently compiled wrappers have distinct singleton statics");
 foreach(string where in new[]{"factory","give"}){
  string root=Path.Combine(args[2],where);var old=Start(oldType,root);A((bool)Call(old,"ProbeReady"),"original production initialization succeeds");Call(old,"ProbePatch");A(SharedTarget.Value()==2,"actual original Harmony owner active");Call(old,"ProbeQueue",false);object next=null;Dictionary<string,byte[]> frozen=null;
  Action replace=()=>{if(where=="factory")Call(old,"ProbeQueue",false);next=Early(newType,root,0,old);Call(next,"ProbePatch");frozen=Files(root);};
  if(where=="factory")Call(old,"ProbeFactory",replace);else Call(old,"ProbeGive",replace);
  Call(old,"ProbeDrain");A(next!=null&&!(bool)Call(old,"ProbeCurrent")&&(bool)Call(old,"ProbeStatic")&&(bool)Call(next,"ProbeCurrent"),"native "+where+" callback retires old compiled ticket despite its old static=this");
  A((int)Call(old,"ProbeCompletions")==0,"retired payment never commits its completion");A((int)Call(old,"ProbeCreated")== (where=="factory"?1:3),"retired native return cannot allocate subsequent stacks");
  A((int)Call(old,"ProbeGiven")== (where=="factory"?0:1),"only the already-entered native give may finish during replacement");
  A((bool)Call(old,"ProbeOldPrefixes"),"retired actual ore/C4/marker/loot prefixes become inert");A(!(bool)Call(old,"ProbeBind")&&(bool)Call(next,"ProbeCurrent"),"late old Bind cannot reclaim the successor primitive ticket");A(!(bool)Call(old,"ProbeWrite"),"retired direct Save refuses durable writes");Call(old,"ProbeOldTimers");Call(old,"ProbeUnload");
  A(Same(frozen,root),"retired payment/timer/unload cannot overwrite new snapshot or journal");A((int)Call(old,"ProbePending")==0,"retired started and never-started payments retire their local pending counts exactly once");A((int)Call(old,"ProbeRemoved")==0&&SharedTarget.Value()==2,"retired cleanup does not delete carried items or unpatch successor");A((bool)Call(next,"ProbeWrite"),"successor durable sequence remains writable");Call(next,"ProbeUnload");A(SharedTarget.Value()==1,"current normal unload removes its own actual Harmony patch");
 }
 foreach(int mode in new[]{1,2,3}){
  string root=Path.Combine(args[2],"rejected-"+mode);var old=Start(oldType,root);Call(old,"ProbePatch");Call(old,"ProbeQueue",mode==3);object next=null;Dictionary<string,byte[]> frozen=null;
  Call(old,"ProbeFactory",(Action)(()=>{if(mode==2)Directory.CreateDirectory(Path.Combine(root,"MeteorShower"));next=Start(newType,root,mode==3?0:mode);frozen=Files(root);}));Call(old,"ProbeDrain");
  A(next!=null&&!(bool)Call(old,"ProbeCurrent")&&!(bool)Call(next,"ProbeReady"),"disabled/corrupt/Started initialization retires old runtime before rejecting new gameplay");
  A(SharedTarget.Value()==1,"old actual Harmony callback is inert even when successor initialization is rejected");
  A((bool)Call(old,"ProbeOldPrefixes"),"rejected successor still retires old production protection prefixes");A(!(bool)Call(old,"ProbeWrite"),"rejected successor cannot leave old persistence enabled");Call(old,"ProbeUnload");Call(old,"ProbeOldTimers");A(Same(frozen,root),"old native return after rejected Init leaves newly-read evidence untouched");
 }
 {
  string root=Path.Combine(args[2],"drained-timer");var current=Start(oldType,root);Call(current,"ProbeQueue",false);Call(current,"ProbeFinancial");A((int)Call(current,"ProbeCreated")==3&&(int)Call(current,"ProbeGiven")==3&&(int)Call(current,"ProbeCompletions")==1,"current financial drain and already-scheduled empty timer do not duplicate or dequeue an empty queue");Call(current,"ProbeUnload");
 }
 foreach(string check in new[]{"ProbeCurrent","ProbeBind"}){
  string root=Path.Combine(args[2],"world-read-"+check);var old=Start(oldType,root);Call(old,"ProbePatch");object next=null;Dictionary<string,byte[]> frozen=null;
  Call(old,"ProbeWorldRead",(Action)(()=>{next=Start(newType,root);Call(next,"ProbePatch");frozen=Files(root);}));
  A(!(bool)Call(old,check)&&next!=null&&(bool)Call(next,"ProbeCurrent"),"world getter reentry cannot confirm or bind a retired runtime");Call(old,"ProbeUnload");A(Same(frozen,root)&&SharedTarget.Value()==2,"world getter replacement keeps successor files and patch intact");Call(next,"ProbeUnload");
 }
 {
  string root=Path.Combine(args[2],"inside-init");object next=null;Dictionary<string,byte[]> frozen=null;
  var old=oldType.GetMethod("ProbeStartEarly").Invoke(null,new object[]{root,0,(Action)(()=>{next=Start(newType,root);Call(next,"ProbePatch");frozen=Files(root);})});
  A(next!=null&&!(bool)Call(old,"ProbeCurrent")&&(bool)Call(next,"ProbeCurrent"),"old Init continuation cannot regain ownership after nested successor Init");
  A(!(bool)Call(old,"ProbeReady")&&Same(frozen,root),"retired Init stops before late recovery persistence and gameplay activation");
  A(SharedTarget.Value()==2,"old Init tail/catch cannot unpatch the nested successor");Call(old,"ProbeUnload");A(SharedTarget.Value()==2,"old failed initialization unload still preserves successor patch");Call(next,"ProbeUnload");
 }
 {
  string root=Path.Combine(args[2],"inside-unload");var old=Start(oldType,root);Call(old,"ProbePatch");object next=null;Dictionary<string,byte[]> frozen=null;
  Call(old,"ProbeKill",(Action)(()=>{next=Start(newType,root);Call(next,"ProbePatch");frozen=Files(root);}));
  A(next!=null&&(int)Call(old,"ProbeKills")==1,"new initialization inside C4 native Kill prevents subsequent ore Kill");A(Same(frozen,root),"old unload tail does not checkpoint replacement files");A(SharedTarget.Value()==2&&(bool)Call(next,"ProbeCurrent"),"old unload finally leaves successor patch and ticket intact");Call(next,"ProbeUnload");
 }
 Console.WriteLine("PASS: "+checks+" two-assembly production meteor/native-return/rejected-init/real-file/actual Mono-Harmony checks; game calls are doubles.");}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    code = fixture.production_program(PROBES, real_files=True, geometry_adapter=True)
    start = code.index('namespace HarmonyLib {')
    opening = code.index('{', start)
    end, depth = opening + 1, 1
    while depth:
        depth += (code[end] == '{') - (code[end] == '}')
        end += 1
    code = code[:start] + code[end:]
    code = code.replace('Interface.Oxide.DataDirectory=Path.Combine(FixtureRoot,Guid.NewGuid().ToString());', 'Interface.Oxide.DataDirectory=ProbeRoot;')
    code = code.replace('t.settings.Enabled=true;', 't.settings.Enabled=ProbeMode!=1;')
    code = code.replace('public static DateTime SaveCreatedTime=new DateTime(2026,10,3,0,0,0,DateTimeKind.Utc);',
                        'public static Action ReadHook;private static DateTime created=new DateTime(2026,10,3,0,0,0,DateTimeKind.Utc);public static DateTime SaveCreatedTime{get{var callback=ReadHook;ReadHook=null;callback?.Invoke();return created;}set{created=value;}}')
    code = code.replace('public static Item CreateByName(string n,int amount){', 'public static Action NativeCallback;public static Item CreateByName(string n,int amount){')
    code = code.replace('Created.Add(i);return i;', 'Created.Add(i);var callback=NativeCallback;NativeCallback=null;callback?.Invoke();return i;')
    code = code.replace('public virtual void Kill() {', 'public static int NativeKills;public static Action NativeKillCallback;public virtual void Kill() {NativeKills++;var callback=NativeKillCallback;NativeKillCallback=null;callback?.Invoke();')
    managed = ROOT / 'RustDedicated_Data/Managed'
    mono = ROOT / 'RustDedicated_Data/MonoBleedingEdge/x86_64'
    version, base = subprocess.check_output([args.dotnet, '--list-sdks'], text=True).splitlines()[-1].split(' [')
    csc = Path(base.rstrip(']')) / version / 'Roslyn/bincore/csc.dll'
    refs = [managed / n for n in ('mscorlib.dll', 'System.dll', 'System.Core.dll', 'netstandard.dll', 'Newtonsoft.Json.dll')]
    refs.append(ROOT / 'carbon/managed/lib/0Harmony.dll')
    with tempfile.TemporaryDirectory(prefix='meteor-runtime-compiled-') as directory:
        work = Path(directory)
        (work / 'Target.cs').write_text('using System.Runtime.CompilerServices;public static class SharedTarget{[MethodImpl(MethodImplOptions.NoInlining)]public static int Value(){return 1;}}')
        (work / 'Meteor.cs').write_text(code)
        (work / 'Driver.cs').write_text(DRIVER)

        def build(name, kind, source, extra=()):
            command = [args.dotnet, str(csc), '-nologo', '-noconfig', '-nostdlib', '-nowarn:0649,0414,0169,0108,0660,0661',
                       '-optimize+', '-target:' + kind, '-out:' + str(work / name)]
            command += ['-r:' + str(r) for r in refs + list(extra)] + [str(source)]
            subprocess.run(command, cwd=ROOT, check=True)

        build('Target.dll', 'library', work / 'Target.cs')
        for name in ('Old.dll', 'New.dll'):
            build(name, 'library', work / 'Meteor.cs', [work / 'Target.dll'])
        build('Driver.exe', 'exe', work / 'Driver.cs', [work / 'Target.dll'])
        (work / 'runner.c').write_text(r'''#include <stdio.h>
#include <dlfcn.h>
int main(int n,char**v){void*h=dlopen("MONO/libmonobdwgc-2.0.so",RTLD_NOW|RTLD_GLOBAL);if(!h){puts(dlerror());return 2;}
void(*set)(const char*,const char*)=dlsym(h,"mono_set_dirs");void(*parse)(const char*)=dlsym(h,"mono_config_parse");void(*map)(void*,const char*,const char*,const char*,const char*)=dlsym(h,"mono_dllmap_insert");void*(*init)(const char*,const char*)=dlsym(h,"mono_jit_init_version");void*(*open)(void*,const char*)=dlsym(h,"mono_domain_assembly_open");int(*run)(void*,void*,int,char**)=dlsym(h,"mono_jit_exec");set("MANAGED","ROOT/RustDedicated_Data/MonoBleedingEdge/etc");parse(NULL);map(NULL,"System.Native",NULL,"MONO/libmono-native.so",NULL);void*d=init("offline-meteor-runtime","v4.0.30319");void*a=open(d,v[1]);if(!a)return 3;return run(d,a,n-1,v+1);}
'''.replace('MANAGED', str(managed)).replace('MONO', str(mono)).replace('ROOT', str(ROOT)))
        subprocess.run(['gcc', '-o', str(work / 'runner'), str(work / 'runner.c'), '-ldl'], check=True)
        env = os.environ.copy()
        env['MONO_PATH'] = ':'.join(map(str, (work, managed, ROOT / 'carbon/managed/lib', ROOT / 'carbon/managed')))
        subprocess.run([str(work / 'runner'), str(work / 'Driver.exe'), str(work / 'Old.dll'), str(work / 'New.dll'), str(work / 'data')],
                       cwd=ROOT, env=env, check=True, timeout=60)


if __name__ == '__main__':
    main()
