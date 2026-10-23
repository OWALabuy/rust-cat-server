#!/usr/bin/env python3
"""Read installed spatial-query IL; do not load or execute game/Unity assemblies.

These contracts explain why a center-grid or collider query cannot replace
MeteorShower's final fresh protection check for arbitrary large/no-collider
entities. This does not measure Unity frames or validate a later server update.
"""
import argparse
import hashlib
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
CODE = r'''
using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
class Test
{
    static int checks;
    static void Check(bool value, string message)
    { checks++; if (!value) throw new Exception(message); }
    static bool Calls(Instruction i, string type, string name)
        => i.Operand is MethodReference m && m.DeclaringType.FullName.StartsWith(type, StringComparison.Ordinal) && m.Name == name;
    static bool Field(MethodDefinition m, string type, string name)
        => m.Body.Instructions.Any(i => i.Operand is FieldReference f && f.DeclaringType.FullName == type && f.Name == name);
    static int Index(MethodDefinition m, string type, string name)
        => m.Body.Instructions.ToList().FindIndex(i => Calls(i, type, name));
    static MethodDefinition Method(TypeDefinition t, string name, int parameters)
        => t.Methods.Single(m => m.Name == name && m.Parameters.Count == parameters && m.HasBody);
    static void Main(string[] args)
    {
        using var module = ModuleDefinition.ReadModule(args[0]);
        var tree = module.GetTypes().Single(t => t.FullName == "BaseEntity/Query/EntityTree");
        foreach (string name in new[] { "Add", "Move", "AddPlayer", "MovePlayer" })
        {
            var m = Method(tree, name, 1);
            string grid = name.EndsWith("Player", StringComparison.Ordinal) ? "PlayerGrid" : "Grid";
            Check(Field(m, tree.FullName, grid), name + " uses the expected center grid");
            Check(Index(m, "UnityEngine.Transform", "get_position") >= 0 &&
                  Field(m, "UnityEngine.Vector3", "x") && Field(m, "UnityEngine.Vector3", "z"),
                  name + " indexes transform x/z");
            Check(Index(m, "Spatial.Grid`1", name.StartsWith("Add", StringComparison.Ordinal) ? "Add" : "Move") >= 0 &&
                  Index(m, "BaseEntity", "WorldSpaceBounds") < 0,
                  name + " does not index arbitrary entity extents");
        }
        foreach (string name in new[] { "GetInSphere", "GetPlayersInSphere" })
        {
            var m = tree.Methods.Single(m => m.Name == name && m.HasBody &&
                m.Parameters[2].ParameterType.FullName.StartsWith("System.Collections.Generic.List`1", StringComparison.Ordinal));
            int broad = Index(m, "Spatial.Grid`1", "Query"), narrow = Index(m, tree.FullName, "NarrowPhaseReduce");
            Check(broad >= 0 && narrow > broad, name + " applies bounds only after center-grid candidates");
            Check(Field(m, "UnityEngine.Vector3", "x") && Field(m, "UnityEngine.Vector3", "z"), name + " queries center x/z");
        }
        var narrowList = tree.Methods.Single(m => m.Name == "NarrowPhaseReduce" && m.HasBody &&
            m.Parameters[2].ParameterType.FullName.StartsWith("System.Collections.Generic.List`1", StringComparison.Ordinal));
        Check(Index(narrowList, "BaseEntity", "WorldSpaceBounds") >= 0, "narrow-phase can check world bounds for candidates only");
        var mode = module.GetTypes().Single(t => t.FullName == "BaseEntity/Query/DistanceCheckType");
        Check(Convert.ToInt32(mode.Fields.Single(f => f.Name == "Bounds").Constant) == 2 &&
              Convert.ToInt32(mode.Fields.Single(f => f.Name == "OnlyCenter").Constant) == 1,
              "native center and bounds distance modes remain distinct");
        var vis = module.GetTypes().Single(t => t.FullName == "Vis");
        var sphere = vis.Methods.Single(m => m.Name == "Entities" && m.HasBody && m.Parameters.Count == 5 &&
            m.Parameters[0].ParameterType.FullName == "UnityEngine.Vector3" && m.Parameters[1].ParameterType.FullName == "System.Single");
        int buffer = Index(sphere, "Vis", "Buffer"), enabled = Index(sphere, "UnityEngine.Collider", "get_enabled");
        int entity = Index(sphere, "UnityEngine.GameObjectEx", "ToBaseEntity");
        Check(buffer >= 0 && enabled > buffer && entity > enabled && Field(sphere, "Vis", "colBuffer"),
            "Vis.Entities enumerates buffered enabled colliders rather than all native entities");
        Check(sphere.Body.Instructions.Skip(enabled + 1).Take(entity - enabled - 1)
            .Any(i => i.OpCode.FlowControl == FlowControl.Cond_Branch), "disabled colliders branch away before entity conversion");
        var player = module.GetTypes().Single(t => t.FullName == "BasePlayer");
        var spectate = Method(player, "StartSpectating", 0);
        Check(Index(spectate, tree.FullName, "RemovePlayer") >= 0,
            "spectating removes a player from the spatial player grid");
        Check(!Field(spectate, "BasePlayer", "activePlayerLookup") && !Field(spectate, "BasePlayer", "activePlayerList"),
            "spectating grid removal does not remove the active-player dictionary/list here");
        var lookup = player.Methods.Single(m => m.Name == "FindByID" && m.Parameters.Count == 1 &&
            m.Parameters[0].ParameterType.FullName == "System.UInt64");
        Check(Field(lookup, "BasePlayer", "activePlayerLookup") && Index(lookup, "System.Collections.Generic.Dictionary`2", "TryGetValue") >= 0,
            "active ID lookup is separate from the spatial grid");
        // Analytical example, not execution of native physics: a large body's
        // edge can enter a protected circle while its center is far outside.
        double center = 1000, extent = 995, radius = 10;
        Check(center > radius && center - extent <= radius,
            "center-only radius queries cannot conservatively cover arbitrary giant bounds");
        Console.WriteLine("Assembly MVID=" + module.Mvid);
        Console.WriteLine("PASS: " + checks + " installed spatial-query IL/geometry contracts; no game or Unity calls.");
    }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    assembly = ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll'
    with tempfile.TemporaryDirectory(prefix='meteor-scene-native-') as directory:
        work = Path(directory)
        # The server update can replace the installed path while we inspect it.
        # Hash and parse the same private bytes, leaving the update untouched.
        frozen = work / 'Assembly-CSharp.dll'
        digest = hashlib.sha256()
        with assembly.open('rb') as stream, frozen.open('wb') as target:
            for block in iter(lambda: stream.read(1024 * 1024), b''):
                digest.update(block)
                target.write(block)
        print('Installed Assembly-CSharp SHA256=' + digest.hexdigest(), flush=True)
        (work / 'Program.cs').write_text(CODE)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        cecil = escape(str(ROOT / 'RustDedicated_Data/Managed/Mono.Cecil.dll'))
        (work / 'Test.csproj').write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup>'
            f'<Reference Include="Mono.Cecil"><HintPath>{cecil}</HintPath></Reference>'
            '</ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet',
                        '--', str(frozen)], check=True)


if __name__ == '__main__':
    main()
