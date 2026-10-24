#!/usr/bin/env python3
"""Run the production per-aircraft flight tuning method against stand-in fields."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

SOURCE = (Path(__file__).resolve().parents[1] / 'src/plugins/PortableMini.cs').read_text()
match = re.search(r'        private void ApplyFlightTuning\(Minicopter mini\)\s*\{', SOURCE)
assert match
start = SOURCE.index('{', match.start())
end, depth = start + 1, 1
while depth:
    depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
    end += 1
METHOD = SOURCE[match.start():end]
assert 'ApplyFlightTuning(match);' in SOURCE and 'ApplyFlightTuning(mini);' in SOURCE
assert SOURCE.count('ApplyFlightTuning(') == 3

CODE = '''using System;
using System.Reflection;
class BaseHelicopter { protected float engineThrustMax; public float Thrust => engineThrustMax; public void SetThrust(float x) => engineThrustMax=x; }
class PlayerHelicopter : BaseHelicopter { protected VehicleEngineController<PlayerHelicopter> engineController; public void SetController(VehicleEngineController<PlayerHelicopter> c) => engineController=c; public VehicleEngineController<PlayerHelicopter> Controller => engineController; }
class Minicopter : PlayerHelicopter { public bool IsDestroyed; }
class VehicleEngineController<T> { private readonly float engineStartupTime=5f; public float Startup => engineStartupTime; }
class GameObject { public Minicopter mini; public T GetComponent<T>() where T:class => mini as T; }
class GameManager { public static GameManager server=new(); public GameObject Prefab; public int Lookups; public GameObject FindPrefab(string path) { Lookups++; return Prefab; } }
class Settings { public float ThrustMultiplier=1.25f, EngineStartupSeconds=1.5f; }
class Test {
    const string Prefab="mini";
    static readonly FieldInfo ThrustField=typeof(BaseHelicopter).GetField("engineThrustMax",BindingFlags.Instance|BindingFlags.NonPublic);
    static readonly FieldInfo ControllerField=typeof(PlayerHelicopter).GetField("engineController",BindingFlags.Instance|BindingFlags.NonPublic);
    static readonly FieldInfo StartupField=typeof(VehicleEngineController<PlayerHelicopter>).GetField("engineStartupTime",BindingFlags.Instance|BindingFlags.NonPublic);
    Settings settings=new(); bool flightTuningWarningLogged; int warnings; float vanillaThrust;
    void PrintWarning(string message) => warnings++;
''' + METHOD + '''
    static int checks;
    static void Check(bool ok,string name) { if(!ok) throw new Exception(name);checks++; }
    static void Main() {
        var test=new Test(); var prefab=new Minicopter();prefab.SetThrust(100f);
        GameManager.server.Prefab=new GameObject{mini=prefab};
        var a=new Minicopter();a.SetThrust(100f);a.SetController(new VehicleEngineController<PlayerHelicopter>());
        var b=new Minicopter();b.SetThrust(100f);b.SetController(new VehicleEngineController<PlayerHelicopter>());
        test.ApplyFlightTuning(a);
        Check(a.Thrust==125f,"personal thrust boosted");
        Check(a.Controller.Startup==1.5f,"readonly native startup delay shortened");
        Check(b.Thrust==100f&&b.Controller.Startup==5f,"other aircraft unchanged");
        test.ApplyFlightTuning(a);Check(a.Thrust==125f,"hot reload does not multiply twice");
        test.settings.ThrustMultiplier=1f;test.settings.EngineStartupSeconds=5f;
        test.ApplyFlightTuning(a);Check(a.Thrust==100f&&a.Controller.Startup==5f,"config reset returns to vanilla baseline");
        test.settings.ThrustMultiplier=1.5f;test.settings.EngineStartupSeconds=.5f;
        test.ApplyFlightTuning(a);Check(a.Thrust==150f&&a.Controller.Startup==.5f,"upper tuning bounds stick");
        var c=new Minicopter();c.SetThrust(100f);
        test.ApplyFlightTuning(c);Check(test.warnings==1&&c.Thrust==100f,"missing controller leaves vanilla flight");
        test.ApplyFlightTuning(c);Check(test.warnings==1,"failure logged only once");
        Check(prefab.Thrust==100f,"shared native prefab never modified");
        for(int i=0;i<1000;i++) { var added=new Minicopter();added.SetThrust(100f);added.SetController(new VehicleEngineController<PlayerHelicopter>());test.ApplyFlightTuning(added);Check(added.Thrust==150f,"batch tuning "+i); }
        Check(GameManager.server.Lookups==1,"prefab baseline looked up only once for 1000 aircraft");
        Console.WriteLine(checks+" production flight tuning checks passed.");
    }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='portable-mini-flight-') as folder:
        path = Path(folder)
        (path / 'Program.cs').write_text(CODE)
        (path / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (path / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(path / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
