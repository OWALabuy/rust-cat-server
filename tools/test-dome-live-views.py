#!/usr/bin/env python3
"""Production Dome event views, marker updates and CUI previews; no server/client load."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def module(name, file):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(file))
    result = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(result)
    return result


dome = module('dome_files', 'test-dome-persistence.py')
ui = module('smoking_ui', 'test-zao-smoking-ui.py')
EXTRA = r'''
 private const string UiName="DomeEvent.Status";private HashSet<ulong> uiPlayers=new();private Dictionary<ulong,string> uiTexts=new();
 private sealed class Settings{public string MarkerPrefab="vending",MarkerName="大铁球活动";public class LayoutType{public float Radius=150;}public LayoutType Layout=new();}private Settings settings=new();private Vector3 center;private ulong nextMarker=900000;
 bool Save(){dirtyClaims.Clear();return true;}
 BaseEntity Spawn(string prefab,Vector3 position,Kind kind){BaseEntity e=prefab=="vending"?new VendingMachineMapMarker():new MapMarkerGenericRadius();e.net.ID.Value=++nextMarker;e.OwnerID=7;e.PrefabName=prefab;var c=new Claim{Id=e.net.ID.Value,Token=7,Prefab=prefab,Kind=kind,EventId=Current.Id};TrackDomeClaim(c);live[c.Id]=e;e.AfterKill=()=>OnEntityKill(e);return e;}
 static int checks;static void Check(bool yes,string name){if(!yes)throw new Exception(name);checks++;}
 Claim C(ulong id,string ev="scene",Kind kind=Kind.Corpse)=>new Claim{Id=id,Token=7,EventId=ev,Kind=kind,Prefab="crate"};
 public static void Main(){var p=new DomeEvent{ledger=new Ledger{Current=new Session{Id="scene",Phase=Phase.Helicopter,Members=new(){1,2}}}};
 for(ulong id=1000;id<101000;id++)p.TrackDomeClaim(p.C(id,"history"));var local=p.C(1);p.TrackDomeClaim(local);p.TrackDomeClaim(p.C(2,"scene",Kind.Marker));GuardedDictionary<ulong,Claim>.AllowHistory=false;
 for(int i=0;i<10000;i++)if(p.DomeClaims("scene").Count()!=2||p.DomeClaims("scene",true).Single().Id!=2||p.DomeClaims("absent").Any())throw new Exception("exact scope");Check(true,"10000 event/marker queries succeed with full entity-history enumeration forbidden beside 100000 records");
 var previous=p.ledger.Entities[2];var replacement=p.C(2,"other",Kind.Npc);p.TrackDomeClaim(replacement);p.RemoveClaim(2,previous);Check(p.DomeClaims("scene").Single()==local&&!p.DomeClaims("scene",true).Any()&&p.DomeClaims("other").Single()==replacement,"replacement changes both event/kind buckets and stale removal cannot erase it");p.RemoveClaim(2,replacement);Check(!p.eventClaimIds.ContainsKey("other")&&!p.eventMarkerIds.ContainsKey("scene"),"last record removal retires empty index buckets");
 GuardedDictionary<ulong,Claim>.AllowHistory=true;p.ledger=JsonConvert.DeserializeObject<Ledger>(JsonConvert.SerializeObject(p.ledger));p.RebuildDomeIndexes();GuardedDictionary<ulong,Claim>.AllowHistory=false;Check(p.DomeClaims("scene").Single().Id==1&&p.DomeClaims("history").Count()==100000,"cold reconstruction uses restored current records and retains historical ownership");
 p.RefreshMarkers();var vending=p.DomeClaims("scene",true).Select(c=>p.Entity(c.Id)).OfType<VendingMachineMapMarker>().Single();var radius=p.DomeClaims("scene",true).Select(c=>p.Entity(c.Id)).OfType<MapMarkerGenericRadius>().Single();Check(vending.Updates==1&&radius.Updates==1&&radius.radius==1&&radius.alpha==.35f,"first marker refresh creates original name and radius appearance");
 for(int i=0;i<100;i++)p.RefreshMarkers();Check(vending.Updates==1&&radius.Updates==1,"unchanged map status does not repeat native network updates");p.Current.Phase=Phase.Scientists;p.RefreshMarkers();Check(vending.Updates==2&&vending.markerShopName.Contains("剩余4"),"phase change updates marker name once with original text");
 for(ulong id=1;id<=1002;id++)BasePlayer.activePlayerList.Add(new BasePlayer{userID=id});p.RefreshUi();Check(CuiHelper.Adds==2&&p.uiPlayers.Count==2,"only fixed members receive event HUD beside 1000 ordinary players");var preview=CuiHelper.Active[(1,UiName)];Check(((CuiPanel)preview.Rows[0].Element).RectTransform.AnchorMin=="0.35 0.93"&&((CuiLabel)preview.Rows[1].Element).Text.FontSize==13&&((CuiLabel)preview.Rows[1].Element).Text.Text=="大铁球 | 科学家阶段 · 剩余4 · 无人计时暂停","existing HUD text, type size and geometry remain intact in CUI preview");
 CuiHelper.Counters();for(int i=0;i<100;i++)p.RefreshUi();Check(CuiHelper.Adds==0&&CuiHelper.Destroys==0,"100 unchanged HUD polls perform no CUI RPCs");p.Current.DefeatedNpcs.Add(42);p.RefreshUi();Check(CuiHelper.Adds==2&&CuiHelper.Destroys==2,"changed combat progress updates each member exactly once");
 p.Current.Members.Remove(2);CuiHelper.Counters();p.RefreshUi();Check(CuiHelper.Destroys==1&&!p.uiTexts.ContainsKey(2)&&!CuiHelper.Active.ContainsKey((2,UiName)),"membership removal clears old HUD and cache once");
 p.Current.Phase=Phase.Helicopter;CuiHelper.Fail=true;CuiHelper.Counters();p.RefreshUi();Check(!p.uiTexts.ContainsKey(1)&&!p.uiPlayers.Contains(1),"failed redraw cannot leave successful-display cache");CuiHelper.Fail=false;p.Current.Phase=Phase.Scientists;CuiHelper.Counters();p.RefreshUi();Check(CuiHelper.Adds==1&&p.uiTexts.ContainsKey(1),"status reverting after rejected redraw still retries instead of hiding HUD indefinitely");
 p.HideUi(BasePlayer.FindByID(1));Check(!p.uiPlayers.Contains(1)&&!p.uiTexts.ContainsKey(1),"disconnect/hide retires HUD state");p.KillMarkers();Check(!p.DomeClaims("scene",true).Any()&&vending.IsDestroyed&&radius.IsDestroyed&&p.DomeClaims("history").Count()==100000,"marker cleanup uses only indexed IDs and preserves retained non-marker records");
 Console.WriteLine("PASS: "+checks+" production Dome event-view/marker/CUI-preview/lifecycle checks; real client rendering pending");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/DomeEvent.cs').read_text()
    prefix = dome.CODE.split(' static int checks;')[0]
    prefix = prefix.replace('class BaseEntity:BaseNetworkable{', 'struct Vector3{}\nstruct Color{public static Color yellow,black;}\nclass VendingMachineMapMarker:BaseEntity{public string markerShopName;public int Updates;public void SendNetworkUpdate(){Updates++;}}\nclass MapMarkerGenericRadius:BaseEntity{public float radius,alpha;public Color color1,color2;public int Updates;public void SendUpdate(){Updates++;}}\nclass GuardedDictionary<K,V>:Dictionary<K,V>{public static bool AllowHistory=true;public new ValueCollection Values{get{if(!AllowHistory)throw new Exception("full history access");return base.Values;}}}\nclass BaseEntity:BaseNetworkable{public Action AfterKill;public void Kill(){AfterKill?.Invoke();IsDestroyed=true;}')
    prefix = prefix.replace('class BasePlayer{public ulong userID=123;}', 'class BasePlayer{public ulong userID=123;public static List<BasePlayer> activePlayerList=new();public static BasePlayer FindByID(ulong id)=>activePlayerList.FirstOrDefault(p=>p.userID==id);}')
    prefix = prefix.replace('class DomeEvent{', ui.UI + '\nclass DomeEvent{', 1)
    pieces = [source.split('// BEGIN DOME PURE RULES')[1].split('\n', 1)[1].split('// END DOME PURE RULES')[0]]
    pieces += [dome.helper.member(source, 'private sealed class ' + n) for n in ('Claim', 'Ledger')]
    pieces.append('private enum Kind' + source.split('private enum Kind', 1)[1].split('\n', 1)[0])
    pieces.append(source.split('// BEGIN DOME SOURCE DEADLINES')[1].split('// END DOME SOURCE DEADLINES')[0])
    pieces.append(source.split('// BEGIN DOME EVENT INDEXES')[1].split('\n', 1)[1].split('// END DOME EVENT INDEXES')[0])
    for name in ('MarkClaim', 'RemoveClaim', 'Find', 'Entity', 'OnEntityKill', 'Member', 'RefreshMarkers', 'Status', 'AbsenceText', 'TimeText', 'RefreshUi', 'HideUi', 'KillMarkers'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(dome.helper.member(source, source[match.start():source.index('(', match.start()) + 1].strip()))
    pieces.append('private sealed class RecordJournal{}')
    program = (prefix + EXTRA).replace(' MEMBERS', '\n'.join(pieces)).replace('public Dictionary<ulong, Claim> Entities = new Dictionary<ulong, Claim>();', 'public GuardedDictionary<ulong, Claim> Entities = new GuardedDictionary<ulong, Claim>();')
    with tempfile.TemporaryDirectory(prefix='dome-live-view-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(program)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
