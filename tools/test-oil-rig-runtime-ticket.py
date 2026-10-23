#!/usr/bin/env python3
"""Two independently compiled Oil adapters: actual Mono/Harmony and temporary durable files.

Production Init/Save/Unload/CompleteUnload/checkpoint/runtime guards execute unchanged.
Game/native calls are counted doubles; neither assembly is loaded into the server.
"""
import argparse
import importlib.util
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('adapter', ROOT / 'tools/test-oil-rig-frozen-checkpoint.py')
adapter = importlib.util.module_from_spec(spec)
spec.loader.exec_module(adapter)

PROBES = r'''
 public static object ProbeStart(string directory){root=directory;var p=Fresh();p.patches=new Patches();return p;}
 public void ProbeAdd(){var r=Add();r.Progress.Phase=Phase.Prepared;Save(r);}
 public void ProbeRetain(){var r=data.Runs.Last();r.Progress.Phase=Phase.Looting;r.Progress.TimedSurvival=true;r.RewardsApplied=true;Save(r);}
 public void ProbeFill(){var r=data.Runs.Last();Fill(r);OnServerSave();timer.Run();JobReady();}
 public void ProbeDefer(){sceneExecuting=new object();Unload();sceneExecuting=null;if(!unloadDeferred)throw new Exception("real Unload did not defer");}
 public void ProbeReturn(){unloadDeferred=false;CompleteUnload();}
 public bool ProbeWrite(string reason){var r=data.Runs.Last();r.Reason=reason;return Save(r);}
 public void ProbeSaveBoundary(){OnServerSave();}
 public void ProbePump(){Pump();}
 public string ProbePath()=>statePath;
 public string ProbeOutput()=>runCheckpoint?.Job?.OutputPath;
 public bool ProbeCurrent()=>RuntimeCurrent;
 public bool ProbeStaticStillThis()=>ReferenceEquals(instance,this);
 class Cards{public int Calls;public object Call(string name){Calls++;return new Dictionary<string,ulong>{{"easy",1},{"normal",2},{"hard",3},{"expert",4}};}}Cards OilRigCards=new Cards();public void ProbeCache(){CacheCardSkins();}public int ProbeCardCalls()=>OilRigCards.Calls;
 public void ProbeDisconnect(){OnPlayerDisconnected(new BasePlayer{userID=9},"offline");OnPlayerDisconnected(null,"null");}
 public int ProbeUiCalls()=>CuiHelper.Calls;
 public void ProbeConnections(){OnPlayerConnected(new BasePlayer{userID=9});}
 public void ProbePlugins(){OnPluginLoaded(new Plugin{Name="PreventLooting"});OnPluginLoaded(new Plugin{Name="OilRigCards"});OnPluginUnloaded(new Plugin{Name="ZoneManager"});}
 Dictionary<ulong,string> displayedText=new Dictionary<ulong,string>();HashSet<ulong> displayed=new HashSet<ulong>();Dictionary<ulong,double> noticeAt=new Dictionary<ulong,double>();bool initialized=true;
 class Plugin{public string Name;}void InstallAdapters(){if(RuntimeCurrent)NativeActions++;}void ReconcileNativeReservations(){if(RuntimeCurrent)NativeActions++;}bool QueueRefunds(ulong id){NativeActions++;return true;}
 public static int NativeActions;
 public static Action EraseHook;
 public static void ProbePrefix(ref int __result){if(instance!=null&&instance.RuntimeCurrent)__result=2;}
 public void ProbePatch(){var h=new HarmonyLib.Harmony(PatchId);h.UnpatchAll(PatchId);h.Patch(typeof(SharedTarget).GetMethod("Value"),postfix:new HarmonyLib.HarmonyMethod(typeof(Test),"ProbePrefix"));}
}
'''
DRIVER = r'''
using System;using System.IO;using System.Linq;using System.Reflection;
class Driver{
 static int checks;static void A(bool yes,string text){if(!yes)throw new Exception(text);checks++;}
 static object Call(object value,string name,params object[]args)=>value.GetType().GetMethod(name).Invoke(value,args);
 static object Start(Type type,string root)=>type.GetMethod("ProbeStart").Invoke(null,new object[]{root});
 static void Main(string[]args){var oldType=Assembly.LoadFile(args[0]).GetType("Test");var nextType=Assembly.LoadFile(args[1]).GetType("Test");A(oldType.Assembly!=nextType.Assembly,"separately compiled assemblies retain distinct static singleton fields");
 var old=Start(oldType,args[2]);Call(old,"ProbeAdd");Call(old,"ProbePatch");A(SharedTarget.Value()==2,"actual installed Harmony patch is active for original runtime");Call(old,"ProbeFill");string output=(string)Call(old,"ProbeOutput");A(File.Exists(output),"old background worker has only its completed nonce output");Call(old,"ProbeConnections");Call(old,"ProbeDefer");
 var next=Start(nextType,args[2]);A((bool)Call(old,"ProbeStaticStillThis")&&!(bool)Call(old,"ProbeCurrent")&&(bool)Call(next,"ProbeCurrent"),"primitive ticket invalidates old compiled instance although its old static still equals this");A(SharedTarget.Value()==1,"old Harmony callback becomes inert immediately at new Init");Call(next,"ProbePatch");A(SharedTarget.Value()==2,"new compiled runtime installs actual replacement Harmony patch");A((bool)Call(next,"ProbeWrite","new-runtime-confirmed"),"new runtime durable append succeeds");string file=(string)Call(next,"ProbePath");string journal=Path.ChangeExtension(file,".journal");var snap=File.ReadAllBytes(file);var bytes=File.ReadAllBytes(journal);
 A(!(bool)Call(old,"ProbeWrite","old-must-not-append"),"old compiled economic Save refuses before journal append");Call(old,"ProbeDisconnect");A((int)Call(old,"ProbeUiCalls")==0,"old compiled disconnect/null hook cannot destroy replacement UI");Call(old,"ProbeConnections");Call(old,"ProbePlugins");Call(old,"ProbeCache");A((int)Call(old,"ProbeCardCalls")==0,"retired metadata callback does not call card plugin or append unguarded card history");Call(old,"ProbeSaveBoundary");Call(old,"ProbePump");Call(old,"ProbeReturn");A(File.ReadAllBytes(file).SequenceEqual(snap)&&File.ReadAllBytes(journal).SequenceEqual(bytes),"old delayed callback/server.save/worker cannot publish, rotate or overwrite new files");A((int)oldType.GetField("NativeActions").GetValue(null)==0,"old delayed CompleteUnload performs no entity/zone/native cleanup");A(!File.Exists(output),"old cancellation deletes its own nonce output only");A(SharedTarget.Value()==2&&(bool)Call(next,"ProbeCurrent"),"old delayed UnpatchAll does not remove the new actual Harmony patch or runtime");A((bool)Call(next,"ProbeWrite","new-after-old-return"),"new durable sequence remains appendable after retired callback returns");
 // A synchronous native maintenance call can initialize a replacement before
 // CompleteUnload itself returns. Recheck before the next native operation/tail.
 var second=Start(oldType,Path.Combine(args[2],"inside"));Call(second,"ProbeAdd");Call(second,"ProbeRetain");object third=null;oldType.GetField("EraseHook").SetValue(null,(Action)(()=>{third=Start(nextType,Path.Combine(args[2],"inside"));Call(third,"ProbePatch");}));Call(second,"ProbeReturn");A(third!=null&&(int)oldType.GetField("NativeActions").GetValue(null)==1&&SharedTarget.Value()==2,"new Init inside original zone cleanup stops later native work and stale final unpatch");
 Call(next,"ProbeReturn");A(SharedTarget.Value()==2,"unrelated retired runtime cannot unpatch currently owned replacement");
 var current=Start(nextType,Path.Combine(args[2],"current"));Call(current,"ProbePatch");Call(current,"ProbeReturn");A(SharedTarget.Value()==1,"current runtime normal unload still removes its own actual Harmony patch");
 Console.WriteLine("PASS: "+checks+" two-assembly production runtime-ticket/delayed-unload/real-file/actual Mono-Harmony checks; native calls are doubles");}
}
'''


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    a = p.parse_args()
    source = (ROOT / 'src/plugins/OilRigWaves.cs').read_text()
    code = adapter.harness(source) + adapter.BODY.split(' static void Main(string[]args)')[0] + ''.join(adapter.member(source,n) for n in ('CacheCardSkins','OnPlayerDisconnected','OnPlayerConnected','OnPluginLoaded','OnPluginUnloaded')) + PROBES
    code = code.replace('class BasePlayer:BaseEntity{public static', 'class BasePlayer:BaseEntity{public ulong userID;public bool IsConnected=true;public static').replace('static class CuiHelper{public static void DestroyUi(BasePlayer p,string name){}}','static class CuiHelper{public static int Calls;public static void DestroyUi(BasePlayer p,string name){Calls++;}}')
    code = code.replace('class Patches{public void UnpatchAll(string id){}}', 'class Patches{public void UnpatchAll(string id){new HarmonyLib.Harmony(id).UnpatchAll(id);}}')
    code = code.replace('void EraseZone(Run r){}', 'void EraseZone(Run r){NativeActions++;EraseHook?.Invoke();}')
    code = code.replace('void LockCrate(HackableLockedCrate c){}', 'void LockCrate(HackableLockedCrate c){NativeActions++;}')
    code = code.replace('void Cancel(Run r,bool fault,string text){throw', 'void Cancel(Run r,bool fault,string text){NativeActions++;throw')
    managed = ROOT / 'RustDedicated_Data/Managed'
    mono = ROOT / 'RustDedicated_Data/MonoBleedingEdge/x86_64'
    sdk = subprocess.check_output([a.dotnet, '--list-sdks'], text=True).splitlines()[-1]
    version, base = sdk.split(' [')
    csc = Path(base.rstrip(']')) / version / 'Roslyn/bincore/csc.dll'
    refs = [managed / n for n in ('mscorlib.dll', 'System.dll', 'System.Core.dll', 'netstandard.dll', 'Newtonsoft.Json.dll')]
    refs.append(ROOT / 'carbon/managed/lib/0Harmony.dll')
    with tempfile.TemporaryDirectory(prefix='oil-runtime-compiled-') as directory:
        w = Path(directory)
        (w / 'Target.cs').write_text('using System.Runtime.CompilerServices; public static class SharedTarget{[MethodImpl(MethodImplOptions.NoInlining)]public static int Value(){return 1;}}')
        (w / 'Adapter.cs').write_text(code)
        (w / 'Driver.cs').write_text(DRIVER)
        def build(name, kind, source_path, extra=()):
            command = [a.dotnet, str(csc), '-nologo', '-noconfig', '-nostdlib', '-nowarn:0649,0414,0169', '-optimize+', '-target:' + kind, '-out:' + str(w / name)]
            command += ['-r:' + str(r) for r in refs + list(extra)] + [str(source_path)]
            subprocess.run(command, cwd=ROOT, check=True)
        build('Target.dll', 'library', w / 'Target.cs')
        for name in ('Old.dll', 'New.dll'):
            build(name, 'library', w / 'Adapter.cs', [w / 'Target.dll'])
        build('Driver.exe', 'exe', w / 'Driver.cs', [w / 'Target.dll'])
        (w / 'runner.c').write_text(r'''#include <stdio.h>
#include <dlfcn.h>
int main(int n,char**v){void*h=dlopen("MONO/libmonobdwgc-2.0.so",RTLD_NOW|RTLD_GLOBAL);if(!h){puts(dlerror());return 2;}
void(*set)(const char*,const char*)=dlsym(h,"mono_set_dirs");void(*parse)(const char*)=dlsym(h,"mono_config_parse");void(*map)(void*,const char*,const char*,const char*,const char*)=dlsym(h,"mono_dllmap_insert");void*(*init)(const char*,const char*)=dlsym(h,"mono_jit_init_version");void*(*open)(void*,const char*)=dlsym(h,"mono_domain_assembly_open");int(*run)(void*,void*,int,char**)=dlsym(h,"mono_jit_exec");set("MANAGED","ROOT/RustDedicated_Data/MonoBleedingEdge/etc");parse(NULL);map(NULL,"System.Native",NULL,"MONO/libmono-native.so",NULL);void*d=init("offline-oil-runtime","v4.0.30319");void*a=open(d,v[1]);if(!a)return 3;return run(d,a,n-1,v+1);}
'''.replace('MANAGED', str(managed)).replace('MONO', str(mono)).replace('ROOT', str(ROOT)))
        subprocess.run(['gcc', '-o', str(w / 'runner'), str(w / 'runner.c'), '-ldl'], check=True)
        env = os.environ.copy()
        env['MONO_PATH'] = ':'.join(map(str, (w, managed, ROOT / 'carbon/managed/lib', ROOT / 'carbon/managed')))
        subprocess.run([str(w / 'runner'), str(w / 'Driver.exe'), str(w / 'Old.dll'), str(w / 'New.dll'), str(w / 'data')], cwd=ROOT, env=env, check=True, timeout=60)


if __name__ == '__main__':
    main()
