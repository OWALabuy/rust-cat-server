#!/usr/bin/env python3
"""Execute production raid damage boundaries with the installed Carbon Steam ID helper.

The Unity/hit/permission objects are stateful doubles. This tests the extension's
policy and mutation, not live hook ordering, actual NPC combat or account login.
IsSteamId is the installed numeric predicate; it is not account authentication.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('members', ROOT/'tools/test-zao-pills-rewards.py')
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)

CODE = r'''
using System;using System.Collections.Generic;using Newtonsoft.Json;
namespace Fixture {
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}}
class Transform{public Vector3 position;}
class BaseEntity{public ulong OwnerID;public Transform transform=new();}
class BaseCombatEntity:BaseEntity{}
class BasePlayer:BaseCombatEntity{public ulong userID;public bool IsNpc;}
class DamageList{public float Amount=20;public int Clears;public void Clear(){Clears++;Amount=0;}}
class HitInfo{public BaseEntity Initiator;public BasePlayer InitiatorPlayer=>Initiator as BasePlayer;public DamageList damageTypes=new();public bool DidHit=true,DoHitEffects=true;}
class Permissions{public int Calls;public HashSet<string> Bypass=new();public bool UserHasPermission(string user,string permission){Calls++;return Bypass.Contains(user);}}
static class Time{public static float realtimeSinceStartup=100;}
class Test{
 const string BypassPermission="kittyraidextensions.bypass";
 const ulong Floor=76561197960265728UL,Owner=Floor+101,Member=Floor+102,Outside=Floor+103;
 readonly Permissions permission=new();readonly Dictionary<string,Zone> zones=new();readonly Dictionary<ulong,float> messages=new();int notices;
 void Tell(BasePlayer player,string message){notices++;}
 MEMBERS
 static int checks;static void Check(bool yes,string why){checks++;if(!yes)throw new Exception(why);}
 static BasePlayer Player(ulong id,float x=0,bool npc=false)=>new BasePlayer{userID=id,IsNpc=npc,transform=new Transform{position=new Vector3(x,0,0)}};
 static BaseEntity Facility(ulong owner,float x=0)=>new BaseEntity{OwnerID=owner,transform=new Transform{position=new Vector3(x,0,0)}};
 static BaseCombatEntity Target(float x=0)=>new BaseCombatEntity{transform=new Transform{position=new Vector3(x,0,0)}};
 static Test Case(bool pub=false,ulong owner=Owner){var t=new Test();t.zones["live"]=new Zone{Center=new Vector3(0,0,0),Radius=50,Purchase=new Purchase{Public=pub,Owner=owner,Members=new List<ulong>{Owner,Member}}};return t;}
 static HitInfo Hit(BaseEntity source)=>new HitInfo{Initiator=source};
 static void Allowed(Test t,BaseEntity actor,BaseCombatEntity target,string why){var hit=Hit(actor);int notices=t.notices;Check(t.BlockDamage(target,hit)==null&&hit.damageTypes.Amount==20&&hit.damageTypes.Clears==0&&hit.DidHit&&hit.DoHitEffects&&t.notices==notices,why);}
 static void Blocked(Test t,BaseEntity actor,BaseCombatEntity target,string why){var hit=Hit(actor);Check(Equals(t.BlockDamage(target,hit),false)&&hit.damageTypes.Amount==0&&hit.damageTypes.Clears==1&&!hit.DidHit&&!hit.DoHitEffects,why);}
 static void Main(){
 Check(!GlobalEx.IsSteamId(0UL)&&!GlobalEx.IsSteamId(534922525UL),"installed helper excludes zero and the raid core's nonzero NPC virtual-ID range");
 Check(!GlobalEx.IsSteamId(Floor-1)&&!GlobalEx.IsSteamId(Floor)&&GlobalEx.IsSteamId(Floor+1),"installed helper uses a strict greater-than boundary");
 Check(GlobalEx.IsSteamId(ulong.MaxValue),"installed helper has no upper account-validity bound; this is not authentication");
 Check(!Oxide.Plugins.ExtensionMethods.IsSteamId(Floor)&&Oxide.Plugins.ExtensionMethods.IsSteamId(Floor+1)&&Oxide.Plugins.ExtensionMethods.IsSteamId(ulong.MaxValue),"plugin namespace helper has the same installed strict numeric boundary");
 var t=Case();Allowed(t,Player(534922525,npc:true),Target(),"raid scientist with actual virtual-ID shape retains native damage");
 Allowed(t,Player(Outside,npc:true),Target(),"NPC remains exempt even when an integration assigns a Steam-shaped user ID");
 Allowed(t,Player(534922525),Target(),"non-Steam actor is not treated as a human owner even if its NPC flag is absent");
 Allowed(t,Facility(534922525),Target(),"non-Steam-owned native source retains core damage policy");
 Allowed(t,Facility(0),Target(),"unowned environment damage is untouched");Allowed(t,null,Target(),"missing initiator is untouched");
 foreach(ulong id in new[]{Floor-1,Floor}){int before=t.permission.Calls;Allowed(t,Player(id),Target(),"numeric boundary IDs are excluded");Check(t.permission.Calls==before,"non-Steam source performs no permission lookup");}
 int queries=t.permission.Calls;Allowed(t,Player(Outside,npc:true),Target(),"NPC exclusion precedes permission or membership work");Check(t.permission.Calls==queries,"Steam-shaped NPC performs no permission lookup");
 Allowed(t,Player(Owner),Target(),"owner's direct damage reaches original PVE/core policy");Allowed(t,Player(Member),Target(),"frozen purchase-time member retains direct access");
 Blocked(t,Player(Outside),Target(),"outsider inside the private zone is blocked");Blocked(t,Player(Outside,100),Target(),"outside human shooting a protected target inside is blocked");
 Blocked(t,Player(Outside),Target(100),"human shooting outward from inside a protected zone is blocked");Allowed(t,Player(Outside,100),Target(150),"neither endpoint in a zone leaves unrelated combat untouched");
 Blocked(t,Player(Outside,100),Target(50),"target at exact circular boundary is protected");Allowed(t,Player(Outside,100),Target(50.01f),"target beyond boundary is left to normal PVE policy");
 Allowed(t,Facility(Owner,100),Target(),"owner's remote facility retains existing permission");Allowed(t,Facility(Member,100),Target(),"member's facility retains existing permission");
 Blocked(t,Facility(Outside,100),Target(),"outside player's facility cannot damage protected targets");
 // Preserve existing facility boundary semantics: without InitiatorPlayer only the victim endpoint is checked.
 Allowed(t,Facility(Outside),Target(100),"this fix does not extend existing facility-origin boundary rules");
 t.permission.Bypass.Add(Outside.ToString());Allowed(t,Player(Outside,100),Target(),"explicit human bypass remains effective");Allowed(t,Facility(Outside,100),Target(),"explicit owner bypass remains effective for owned facilities");
 t=Case(pub:true,owner:0);Allowed(t,Player(Outside),Target(),"unclaimed public raid remains available to the core's claim hook");Allowed(t,Player(534922525,npc:true),Target(),"unclaimed public NPC damage remains native");
 t=Case(pub:true);Blocked(t,Player(Outside,100),Target(),"claimed public territory enforces frozen members");Allowed(t,Player(Member),Target(),"claimed public members retain access");
 var victim=Player(534922525,npc:true);Blocked(t,Player(Outside,100),victim,"NPC victims do not exempt unauthorized human attacks");Allowed(t,Player(Member,100),victim,"members may attack raid NPCs through existing core policy");
 t=Case();t.zones["other"]=new Zone{Center=new Vector3(200,0,0),Radius=50,Purchase=new Purchase{Owner=Outside,Members=new List<ulong>{Outside}}};
 Blocked(t,Player(Outside,200),Target(),"owning a second zone does not authorize attacks into another zone");Blocked(t,Player(Owner),Target(200),"cross-zone damage checks both player and victim positions");
 var none=new Test();for(int i=0;i<1000;i++){var hit=Hit(Player(Outside));if(none.BlockDamage(Target(),hit)!=null||hit.damageTypes.Amount!=20||hit.damageTypes.Clears!=0||!hit.DidHit||!hit.DoHitEffects)throw new Exception("empty zone fast path changed damage metadata");}Check(none.permission.Calls==0,"1000 ordinary hits with no live zone preserve damage and perform zero permission queries");
 t=Case();var outsider=Player(Outside);var repeat=Hit(outsider);Check(Equals(t.OnEntityTakeDamage(Target(),repeat),false)&&Equals(t.CanEntityTakeDamage(Target(),repeat),false)&&repeat.damageTypes.Amount==0&&!repeat.DidHit&&!repeat.DoHitEffects&&t.notices==1,"both production hook entry points remain idempotent and share notice cooldown");
 Check(t.BlockDamage(null,Hit(outsider))==null&&t.BlockDamage(Target(),null)==null,"null hook arguments are ignored");
 var npcHit=Hit(Player(Outside,npc:true));Check(t.OnEntityTakeDamage(Target(),npcHit)==null&&t.CanEntityTakeDamage(Target(),npcHit)==null&&npcHit.damageTypes.Amount==20&&npcHit.DidHit&&npcHit.DoHitEffects,"both production hooks preserve Steam-shaped NPC damage");
 Console.WriteLine("PASS: "+checks+" production raid damage/NPC/member/facility/cross-zone checks; actual installed IsSteamId used; live combat pending");
 }
}}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT/'src/plugins/KittyRaidExtensions.cs').read_text()
    markers = ('public class Purchase', 'private class Zone', 'public static class Policy',
               'private static bool Contains(', 'private object OnEntityTakeDamage(',
               'private object CanEntityTakeDamage(', 'private object BlockDamage(', 'private void DeniedMessage(')
    program = CODE.replace(' MEMBERS', '\n'.join(helper.member(source, marker) for marker in markers))
    references = [ROOT/'carbon/managed/Carbon.Common.dll', ROOT/'RustDedicated_Data/Managed/Assembly-CSharp.dll',
                  ROOT/'RustDedicated_Data/Managed/Rust.Global.dll', ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll']
    with tempfile.TemporaryDirectory(prefix='kitty-damage-') as folder:
        work = Path(folder)
        (work/'Program.cs').write_text(program)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        refs = ''.join(f'<Reference Include="{escape(path.stem)}"><HintPath>{escape(str(path))}</HintPath></Reference>' for path in references)
        (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0436;1701;1702</NoWarn></PropertyGroup><ItemGroup>'+refs+'</ItemGroup></Project>')
        subprocess.run([args.dotnet, 'build', str(work/'Test.csproj'), '--verbosity', 'quiet', '/clp:ErrorsOnly;Summary'], check=True)
        subprocess.run([args.dotnet, str(work/'bin/Debug/net8.0/Test.dll')], check=True)


if __name__ == '__main__':
    main()
