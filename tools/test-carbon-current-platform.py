#!/usr/bin/env python3
"""Verify the updated RPC needs no shim using actual Carbon IL and private Mono.

Reuse the existing production lifecycle runner. Native RPC is never invoked;
the native patch/rebuild is confined to this separate offline process.
"""
import argparse
import importlib.util
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('crate_legacy_fixture', ROOT / 'tools/test-carbon-crate-hack-fix.py')
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)

PROOF = r'''
 static void NativeProof(){
 var real=AccessTools.Method(typeof(HackableLockedCrate),"RPC_Hack",new[]{typeof(BaseEntity.RPCMessage)});TestEnv.Target=real;
 var assembly=Assembly.LoadFrom("carbon/managed/hooks/Carbon.Hooks.Oxide.dll");
 var type=assembly.GetType("Carbon.Hooks.Category_Player+Player_HackableLockedCrate+Player_HackableLockedCrate_d5fb6bc124da4ddb83891c9560f521f1");
 var bad=type.GetMethod("Transpiler");TestEnv.Bad=bad;var hook=TestEnv.Hook(type);
 var original=PatchProcessor.GetOriginalInstructions(real);
 string raw=TestEnv.Call<string>("Fingerprint",real),text=TestEnv.Call<string>("InstructionText",original),hash=TestEnv.Call<string>("TextHash",text);
 Console.WriteLine("Updated RPC MVID="+real.Module.ModuleVersionId+" RawHash="+raw+" InstructionsHash="+hash+" Instructions="+original.Count);
 A(real.Module.ModuleVersionId.ToString()=="ee42652c-a91d-4d5d-b107-b9e8ee60adc3","reviewed updated native module");
 A(raw=="46b9eadbc26b9f8db9ebe4360b7b813d2d1e785099ed8b7e738e5014fbe57ba1"&&hash=="98f76c1a82f44a7435ca2a9d1b10591d43fe46ffff6b0bfd4c8fc28dfb460c06","complete updated disk RPC identity");
 // Carbon's reviewed IPlayer publicizer shifts these three later field RIDs.
 // Compare the complete captured runtime tuple, without authorizing a new shim.
 var disk=real.GetMethodBody().GetILAsByteArray();
 var liveHex="0228312800062D080228322800062C012A037B2905000402286192000602037B290500047BB308000428A201000A7DC3120004027BC2120004285300000A2D19037B29050004252D03262B0D027BC21200041628FB1A0006260228422800062A";
 var live=Enumerable.Range(0,liveHex.Length/2).Select(i=>Convert.ToByte(liveHex.Substring(i*2,2),16)).ToArray();
 var delta=disk.Select((b,i)=>i).Where(i=>disk[i]!=live[i]).ToArray();Console.WriteLine("Publicizer field-token offsets="+string.Join(",",delta));
 A(delta.SequenceEqual(new[]{47,53,78})&&delta.All(i=>live[i]==disk[i]+1),"captured runtime differs only at the three reviewed plus-one field tokens");
 string liveText=text.Replace("/040012c2 HackableLockedCrate System.UInt64 originalHackerPlayerId","/040012c3 HackableLockedCrate System.UInt64 originalHackerPlayerId").Replace("/040012c1 HackableLockedCrate System.String achievementStartHacking","/040012c2 HackableLockedCrate System.String achievementStartHacking");
 string liveHash;using(var sha=System.Security.Cryptography.SHA256.Create())liveHash=BitConverter.ToString(sha.ComputeHash(live)).Replace("-","").ToLowerInvariant();
 A(liveHash=="d2493522ba83560d20f599052cf8949c04d961ace742462ceaf2c69b2e4a2a5e"&&TestEnv.Call<string>("TextHash",liveText)=="1abb50970cb19f71e4d163abd13ddc9cfd29b6e5f99b8a61a2d719b52daf1931","complete runtime raw/resolved operands match the reviewed disk operations and branches");
 A(original.Count==35&&original[6].opcode==OpCodes.Ret&&original[7].opcode==OpCodes.Ldarg_1,"new fully-hacked guard leaves empty stack at Carbon index seven");
 A(original.Count(c=>c.operand is MethodInfo m&&m.Name=="IsBeingHacked")==1&&original.Count(c=>c.operand is MethodInfo m&&m.Name=="IsFullyHacked")==1,"both original early-return checks retained");
 A(!TestEnv.Call<bool>("NativeMatches"),"production compatibility plugin correctly declines its old native profile");
 A(TestEnv.Call<bool>("IsBadDefinition",bad),"installed exact Carbon iterator remains the reviewed index-seven implementation");
 var current=CarbonIL(bad,original,real);var depths=RetDepths(current);
 A(depths.Count>=3&&depths.All(d=>d==0)&&HookCalls(current)==1,"every branch of actual native-plus-Carbon IL returns with empty stack and one hook dispatch");
 var padded=Enumerable.Range(0,3).Select(i=>new CodeInstruction(OpCodes.Nop)).Concat(original).ToList();
 A(RetDepths(CarbonIL(bad,padded,real)).Any(d=>d!=0),"forcing the old padding onto the updated RPC would be incorrect");
 var plugin=Plugin();Recover(plugin);A(TestEnv.P().Length==0&&hook.Applications==0,"production recovery does not install an obsolete shim or touch the hook on a native mismatch");
 new Harmony(TestEnv.BadOwner).Patch(real,transpiler:new HarmonyMethod(bad){priority=700});
 A(TestEnv.P().Length==1&&TestEnv.P()[0].owner==TestEnv.BadOwner,"actual updated native method accepts its lone original Carbon transpiler");
 new Harmony(TestEnv.BadOwner).CreateProcessor(real).Patch();
 A(RetDepths(PatchProcessor.GetCurrentInstructions(real)).All(d=>d==0),"actual Harmony native rebuild retains safe return stacks");
 Recover(plugin);Unload(plugin);A(TestEnv.P().Length==1&&TestEnv.P()[0].owner==TestEnv.BadOwner,"compat lifecycle preserves the corrected platform hook with zero shim");
 TestEnv.Clear();
 Console.WriteLine("PASS: current platform uses original Carbon hook with no shim; no native RPC or Unity execution.");
 }
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    start = fixture.SUPPORT.index(' static void NativeProof(){')
    end = fixture.SUPPORT.index(' static void Dispatch(', start)
    fixture.SUPPORT = fixture.SUPPORT[:start] + PROOF + fixture.SUPPORT[end:]
    fixture.run(args.dotnet)


if __name__ == '__main__':
    main()
