#!/usr/bin/env python3
"""Run production Draw with actual Carbon CUI serialization; game/player lookups are doubles."""
from pathlib import Path
import runpy
import subprocess
import tempfile
ROOT = Path(__file__).resolve().parents[1]
h = runpy.run_path(str(ROOT / 'tools/test-furnace-progression.py'))
s = (ROOT / 'src/plugins/FurnaceProgression.cs').read_text()
classes = ['Settings', 'FacilitySettings', 'Level', 'Material', 'View', 'State', 'Bank']
parts = [h['member'](s, 'private sealed class ' + name) for name in classes]
markers = ['private static Dictionary<string, string> EnglishMessages(', 'private static Dictionary<string, string> ChineseMessages(', 'private string Message(', 'private static string Point(', 'private static CuiRectTransformComponent Rect(', 'private static void UiLabel(', 'private static void UiBlock(', 'private static void UiButton(', 'private static void MaterialIcon(', 'private Level NextLevel(', 'private static string Quote(', 'private void Draw(', 'private static decimal Gain(', 'private static string Kind(']
parts += [h['member'](s, marker) for marker in markers]
preamble = '''using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Globalization;using Newtonsoft.Json;using Newtonsoft.Json.Linq;using Oxide.Game.Rust.Cui;using UnityEngine;
class Tests {
const string Panel="FurnaceProgression.Panel",Entry="FurnaceProgression.Entry";
const int UiWidth=760,UiHeight=500,UiRowHeight=124,UiRowGap=12;
static readonly string[] Routes={"Speed","Output","Charcoal"};
'''
fixture = r'''
Settings settings;State current;readonly Lang lang=new Lang();
bool Access(BasePlayer p,BaseOven oven)=>true;void Close(BasePlayer p){}void Say(BasePlayer p,string key){}State StateOf(BaseOven oven)=>current;
sealed class Lang {public string Locale="en";public string GetMessage(string key,object plugin,string user)=>(Locale=="en"?EnglishMessages():ChineseMessages())[key];}
static int checks;
static void Check(bool condition,string name){if(!condition)throw new Exception(name);checks++;}
static void Validate(JArray tree)
{
    var names=new HashSet<string>{"Overlay"};var buttons=new List<string>();
    foreach(JObject element in tree)
    {
        var parent=(string)element["parent"];if(string.IsNullOrEmpty(parent)||!names.Contains(parent))throw new Exception("UI parent missing or created after child");
        string name=(string)element["name"];if(!string.IsNullOrEmpty(name)&&!names.Add(name))throw new Exception("duplicate UI name");
        var types=((JArray)element["components"]).Select(c=>(string)c["type"]).ToArray();
        if(types.Count(t=>t=="UnityEngine.UI.Button"||t=="UnityEngine.UI.Text"||t=="UnityEngine.UI.Image"||t=="UnityEngine.UI.RawImage")>1)throw new Exception("multiple graphic components on one client GameObject");
        if(types.Contains("UnityEngine.UI.Button")){if(string.IsNullOrEmpty(name))throw new Exception("button lacks named parent for its text");buttons.Add(name);}
    }
    foreach(var button in buttons)if(!tree.OfType<JObject>().Any(e=>(string)e["parent"]==button&&((JArray)e["components"]).Any(c=>(string)c["type"]=="UnityEngine.UI.Text")))throw new Exception("button text must be a separate child element");
}
static void Main(string[] args)
{
    ItemManager.Root=args[1];var t=new Tests{settings=JsonConvert.DeserializeObject<Settings>(File.ReadAllText(args[0]))};int cases=0;
    foreach(string kind in new[]{"furnace","furnace.large","small.oil.refinery","industrial.furnace.large"})
    foreach(string locale in new[]{"en","zh-CN"})
    for(int stage=0;stage<=3;stage++)
    {
        var oven=new BaseOven{ShortPrefabName=kind};t.current=new State();t.lang.Locale=locale;
        if(stage>0)foreach(string route in Routes){var level=t.settings.Facilities[Kind(kind)].Tracks[route][stage-1];t.current.Levels[route]=level.Id;t.current.Multipliers[route]=level.Multiplier;}
        t.Draw(new BasePlayer(),new View{Oven=oven});
        var json=Oxide.Game.Rust.Cui.CuiHelper.ToJson(CuiHelper.Captured);var tree=JArray.Parse(json);Validate(tree);Check(true,"production Draw payload graph and graphic contracts");
        var components=tree.OfType<JObject>().SelectMany(e=>(JArray)e["components"]).ToArray();
        var icons=components.Where(c=>(string)c["type"]=="UnityEngine.UI.Image"&&c["itemid"]!=null).ToArray();
        Check(icons.Length==(stage==3?0:9),"every configured material becomes an item icon");
        Check(icons.All(c=>(int)c["itemid"]!=0),"native item IDs resolved");
        Check(components.Any(c=>(string)c["text"]==(locale=="en"?"Facility Upgrades":"设施升级")),"localized production title");
        Check(components.Count(c=>(string)c["text"]==(stage==3?(locale=="en"?"Max":"满级"):(locale=="en"?"Upgrade":"升级")))==3,"localized buttons including maximum level");
        if(stage<3)Check(components.Count(c=>((string)c["text"])?.EndsWith(locale=="en"?" Cat Coins":" 猫币",StringComparison.Ordinal)==true)==3,"currency text retained beside icon costs");
        cases++;
    }
    var bad=new CuiElementContainer();bad.Add(new CuiElement{Parent="Overlay",Components={new CuiButtonComponent{Command="test"},new CuiTextComponent{Text="Upgrade"},new CuiRectTransformComponent()}});
    bool rejected=false;try{Validate(JArray.Parse(Oxide.Game.Rust.Cui.CuiHelper.ToJson(bad)));}catch{rejected=true;}
    Check(rejected,"regression detector rejects the client-crashing 0.2.0 flat button/text payload");
    Console.WriteLine("PASS: "+cases+" production UI cases / "+checks+" native-CUI payload checks; not a Rust client render test.");
}
}
sealed class BasePlayer {public string UserIDString=>"42";}
sealed class BaseOven {public string ShortPrefabName;}
sealed class ItemInfo {public int itemid;}
static class ItemManager {public static string Root;public static ItemInfo FindItemDefinition(string name)=>new ItemInfo{itemid=(int)JObject.Parse(File.ReadAllText(Path.Combine(Root,name+".json")))["itemid"]};}
static class CuiHelper {
public static CuiElementContainer Captured;
public static string GetGuid()=>Oxide.Game.Rust.Cui.CuiHelper.GetGuid();
public static void DestroyUi(BasePlayer p,string panel){}
public static void AddUi(BasePlayer p,CuiElementContainer ui){Captured=ui;}
}
'''
with tempfile.TemporaryDirectory(prefix='furnace-ui-') as temp:
    work=Path(temp)
    target=h['build'](work,preamble+'\n'.join(parts)+fixture,True,True)
    dotnet='/tmp/meteor-dotnet/dotnet'
    subprocess.run([dotnet,'build',str(target),'--verbosity','quiet','/clp:ErrorsOnly;Summary'],check=True)
    subprocess.run([dotnet,str(work/'bin/Debug/net8.0/Test.dll'),str(ROOT/'config-templates/furnace-progression/FurnaceProgression.json'),str(ROOT/'Bundles/items')],check=True)
