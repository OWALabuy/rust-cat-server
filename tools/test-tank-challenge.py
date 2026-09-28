#!/usr/bin/env python3
"""Run the actual tank route planner in .NET; optionally compile the full plugin.

No server load, deployment, network download or Unity simulation. Geometry/physics,
Harmony interception and game protection require the separate in-game acceptance.
"""
import argparse
import importlib.util
import re
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def route_source():
    text = (ROOT / 'src/plugins/TankChallenge.cs').read_text()
    start = text.index('        public static class Routes')
    body = text.index('{', start)
    depth = 0
    for end in range(body, len(text)):
        depth += (text[end] == '{') - (text[end] == '}')
        if depth == 0:
            return text[start:end + 1]
    raise AssertionError('Routes body not found')


HARNESS = r'''
class Program
{
    static int cases;
    static void Check(bool value, string why) { if (!value) throw new Exception(why); }
    static List<int> Run(int width, int start, int goal, HashSet<int> walls, Func<int,int,bool> edge = null)
    {
        int calls = 0;
        var route = Routes.Find(width, start, goal,
            n => { Check(n >= 0 && n < width * width, "out-of-grid probe"); return !walls.Contains(n); },
            (a,b) => { calls++; return edge == null || edge(a,b); });
        Check(calls <= width * width * 4, "unbounded search");
        if (route != null)
        {
            Check(route[0] == start && route[route.Count - 1] == goal, "endpoints");
            Check(route.Distinct().Count() == route.Count, "cycle in route");
            for (int i = 0; i < route.Count; i++)
            {
                Check(!walls.Contains(route[i]), "route enters wall");
                if (i == 0) continue;
                int a = route[i-1], b = route[i];
                Check(Math.Abs(a%width-b%width)+Math.Abs(a/width-b/width)==1, "diagonal or row wrap");
                Check(edge == null || edge(a,b), "blocked corridor crossed");
            }
        }
        cases++; return route;
    }
    static void Main()
    {
        Check(Run(5,0,24,new()).Count==9,"open-grid shortest route");
        Check(Run(5,12,12,new()).Count==1,"already arrived");
        Check(Run(5,0,24,new(){0})==null,"blocked spawn");
        Check(Run(5,0,24,new(){24})==null,"blocked destination");
        var wall = new HashSet<int>{2,7,12,17,22};
        Check(Run(5,0,4,wall)==null,"separated regions");
        wall.Remove(22);
        Check(Run(5,0,4,wall).Count==13,"detour through distant opening");
        Check(Run(2,0,3,new(){1,2})==null,"no diagonal corner cutting");
        Check(Run(4,3,4,new(),(a,b)=>Math.Abs(a-b)!=4)==null,"no wrapping at row boundary");
        Check(Run(5,0,24,new(),(a,b)=>a%5!=2 && b%5!=2)==null,"clear nodes but blocked edges");
        Check(Routes.Find(100000,0,1,_=>throw new Exception(),(_,_)=>true)==null,"bound grid allocation");
        Check(Routes.Find(5,-1,1,_=>throw new Exception(),(_,_)=>true)==null,"reject invalid index");
        // Independent fixed-point reachability oracle on seeded random worlds.
        var random = new Random(36100);
        for (int test = 0; test < 200; test++)
        {
            const int w=9; var blocked=new HashSet<int>();
            for(int n=1;n<w*w-1;n++) if(random.NextDouble()<0.32) blocked.Add(n);
            var reachable=new HashSet<int>{0}; bool changed=true;
            while(changed)
            {
                changed=false;
                for(int n=0;n<w*w;n++)
                {
                    if(blocked.Contains(n)||reachable.Contains(n)) continue;
                    for(int p=0;p<w*w;p++)
                        if(reachable.Contains(p) && Math.Abs(n%w-p%w)+Math.Abs(n/w-p/w)==1)
                        {reachable.Add(n);changed=true;break;}
                }
            }
            var route=Run(w,0,w*w-1,blocked);
            Check((route!=null)==reachable.Contains(w*w-1),"random-world reachability mismatch");
        }
        Console.WriteLine($"PASS: {cases} route scenarios plus invalid-input guards; no Unity physics exercised.");
    }
}
'''



def check_patch_signatures(dotnet):
    """Read actual method metadata without loading Unity or executing game code."""
    source = (ROOT / 'src/plugins/TankChallenge.cs').read_text()
    calls = re.findall(r'Patch\(AccessTools.Method\(typeof\((\w+)\),\s*"([^"\n]+)"(.*?)\),nameof', source)
    getters = re.findall(r'Patch\(AccessTools.PropertyGetter\(typeof\((\w+)\),"([^"\n]+)"', source)
    checks = []
    for owner, name, parameters in calls:
        types = [{'float':'Single','bool':'Boolean','int':'Int32'}.get(t,t) for t in re.findall(r'typeof\((\w+)\)', parameters)]
        # Explicit signatures are checked exactly; named unique methods are checked for ambiguity.
        args = 'new string[]{' + ','.join('"' + t + '"' for t in types) + '}' if 'new[' in parameters else 'null'
        checks.append('Check("' + owner + '","' + name + '",' + args + ');')
    for owner, name in getters:
        checks.append('Check("' + owner + '","get_' + name + '",new string[]{});')
    assert len(checks) >= 14, 'Review missing patches'
    with tempfile.TemporaryDirectory(prefix='tank-patch-api-') as folder:
        work = Path(folder)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'API.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="System.Reflection.MetadataLoadContext"><HintPath>$(MSBuildToolsPath)/System.Reflection.MetadataLoadContext.dll</HintPath></Reference></ItemGroup></Project>')
        program = r'''using System;using System.IO;using System.Linq;using System.Reflection;
class Program { static void Main(string[] args) {
var paths = Directory.GetFiles(Path.Combine(args[0],"RustDedicated_Data/Managed"),"*.dll")
.Concat(Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location),"*.dll"))
.GroupBy(p=>Path.GetFileName(p)).Select(g=>g.First()).ToArray();
using var context=new MetadataLoadContext(new PathAssemblyResolver(paths),"mscorlib");
var assembly=context.LoadFromAssemblyPath(Path.Combine(args[0],"RustDedicated_Data/Managed/Assembly-CSharp.dll"));
var tank=assembly.GetType("BradleyAPC",true);
void Check(string owner,string name,string[] types) {
 var target=assembly.GetType(owner,true);
 var matches=target.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.DeclaredOnly)
 .Where(m=>m.Name==name && (types==null || m.GetParameters().Select(p=>p.ParameterType.Name).SequenceEqual(types))).ToArray();
 if(matches.Length!=1) throw new Exception("Missing or ambiguous BradleyAPC patch: "+name);
}
CHECKS
if(tank.GetField("finalDestination",BindingFlags.Instance|BindingFlags.NonPublic)?.FieldType.FullName!="UnityEngine.Vector3") throw new Exception("Final destination field changed");
Console.WriteLine("PASS: combat Harmony target signatures and destination field match installed assembly metadata; no game code executed.");
}}'''
        (work / 'Program.cs').write_text(program.replace('CHECKS', '\n'.join(checks)))
        subprocess.run([dotnet, 'run', '--project', str(work / 'API.csproj'), '--verbosity', 'quiet', '--', str(ROOT)], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--compile', action='store_true', help='Also check installed Rust/Carbon API compatibility')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='tank-routes-') as folder:
        work = Path(folder)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        (work / 'Program.cs').write_text('using System;using System.Collections.Generic;using System.Linq;\n' + route_source() + HARNESS)
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Tests.csproj'), '--verbosity', 'quiet'], check=True)
    if args.compile:
        check_patch_signatures(args.dotnet)
        # Reuse the repository's existing local-assembly compiler without changing its other tasks.
        spec = importlib.util.spec_from_file_location('event_compiler', ROOT / 'tools/compile-monument-events.py')
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        module.PLUGINS += ('TankChallenge','TankChallengeLoot')
        sys.argv = ['compile', '--dotnet', args.dotnet, 'TankChallenge','TankChallengeLoot']
        module.main()


if __name__ == '__main__':
    main()
