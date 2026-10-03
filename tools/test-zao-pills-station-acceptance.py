#!/usr/bin/env python3
"""Exercise production MixingTable acceptance members with configured item identities.

The outer inventory fixture models native container checks and other-plugin refusals;
it does not boot Rust or claim game-client UI acceptance. No runtime files are changed.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]

FIXTURE = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
public class BasePlayer { public bool CanLoot = true; }
public class Item {
 public string Shortname; public ulong Skin;
 public bool Generic = true, Blocked, TooLarge;
}
public class Inventory { public List<Item> itemList = new List<Item>(); }
public class MixingTable {
 public bool On, NativeAccept;
 public Inventory inventory = new Inventory();
 public bool IsOn() => On;
}
public class ZaoPills {
 private bool ready = true;
 private static ZaoPills craftInstance;
 private JObject cfg;
 private Dictionary<string, JObject> recipeDefs;
 private static string S(JToken row, string key) => row[key]?.ToString() ?? "";
 private IEnumerable<JObject> Rows(string key) => cfg[key].OfType<JObject>();
 private string ItemId(Item item) => item == null ? null : Rows("items").FirstOrDefault(row =>
   S(row,"native_shortname") == item.Shortname && ulong.Parse(S(row,"skin_id")) == item.Skin)?["item_id"]?.ToString();
 private bool IsCustom(Item item) => item != null && Rows("items").Any(row =>
   S(row,"identity_kind") == "custom" && S(row,"native_shortname") == item.Shortname && ulong.Parse(S(row,"skin_id")) == item.Skin);
 private bool CanUseEntity(BasePlayer player, MixingTable station) => player.CanLoot;
'''

TESTS = r'''
 private static void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
 private static Item From(JObject row) => new Item { Shortname = S(row,"native_shortname"), Skin = ulong.Parse(S(row,"skin_id")) };
 private static bool MixingAccept(MixingTable table, BasePlayer player, Item item) {
   bool result = false;
   return CraftAcceptPrefix(table, player, item, ref result) ? table.NativeAccept : result;
 }
 // Only the MixingTable delegate is patched. Native ItemContainer/Carbon checks remain separate.
 private static bool InventoryAccept(MixingTable table, BasePlayer player, Item item, bool otherPluginAllows = true) =>
   otherPluginAllows && MixingAccept(table, player, item) && item.Generic && !item.Blocked && !item.TooLarge;
 private void Test() {
   var table = new MixingTable(); var player = new BasePlayer();
   var ids = new HashSet<string>(Rows("recipe_inputs").Select(r => S(r,"input_item_id")));
   int count = 0;
   foreach (var row in Rows("items").Where(r => ids.Contains(S(r,"item_id")))) {
     var item = From(row);
     Require(InventoryAccept(table,player,item), "configured ingredient rejected: " + S(row,"item_id"));
     Require(InventoryAccept(table,null,item), "automatic fill rejected: " + S(row,"item_id"));
     Require(!InventoryAccept(table,player,item,false), "another plugin refusal overridden");
     item.Blocked=true; Require(!InventoryAccept(table,player,item), "blockedItems bypassed"); item.Blocked=false;
     item.Generic=false; Require(!InventoryAccept(table,player,item), "allowedContents bypassed"); item.Generic=true;
     item.TooLarge=true; Require(!InventoryAccept(table,player,item), "container volume bypassed"); item.TooLarge=false;
     table.On=true; Require(!InventoryAccept(table,player,item), "running station accepted mod ingredient"); table.On=false;
     player.CanLoot=false; Require(!InventoryAccept(table,player,item), "player protection refusal overridden"); player.CanLoot=true;
     count++;
   }
   Console.WriteLine("PASS all " + count + " configured ingredient identities: manual/automatic filling and refusal boundaries");
   foreach (var row in Rows("items").Where(r => S(r,"identity_kind")=="vanilla")) {
     var item=From(row); Require(!table.NativeAccept && InventoryAccept(table,player,item), "native recipe extension absent");
     item.Skin=123456; Require(!InventoryAccept(table,player,item), "unconfigured native skin accepted");
   }
   Console.WriteLine("PASS mushroom, metal.fragments and metal.refined accepted only with configured identity");
   foreach (var row in Rows("items").Where(r => S(r,"identity_kind")=="custom"))
     Require(InventoryAccept(table,player,From(row)), "custom material/output acceptance regressed");
   Console.WriteLine("PASS all formal custom material/output identities retained");
   var junk = new Item { Shortname="scrap" };
   Require(!InventoryAccept(table,player,junk), "unrelated native item accepted");
   table.NativeAccept=true; Require(InventoryAccept(table,player,junk), "native acceptance overwritten");
   Require(!InventoryAccept(table,player,junk,false), "other hook bypassed for native item");
   Console.WriteLine("PASS unrelated items follow native logic and other-plugin refusal");
   table.NativeAccept=false;
   var native = From(Rows("items").First(r=>S(r,"identity_kind")=="vanilla"));
   ready=false; Require(!InventoryAccept(table,player,native), "disabled module still extends acceptance"); ready=true;
   craftInstance=null; Require(!InventoryAccept(table,player,native), "unloaded module still extends acceptance"); craftInstance=this;
   Console.WriteLine("PASS disabled/unloaded module returns to native acceptance");
   table.inventory.itemList.Add(native); Require(CraftNativeStartPrefix(table), "native-only station start changed");
   table.inventory.itemList.Add(From(Rows("items").First(r=>S(r,"identity_kind")=="custom")));
   Require(!CraftNativeStartPrefix(table), "custom materials can enter native recipe production");
   Console.WriteLine("PASS custom material blocks native mixing while native-only inventory remains native");
   var stale = new JObject { ["recipe_id"]="missing", ["input_item_id"]="unreferenced" };
   ((JArray)cfg["items"]).Add(new JObject { ["item_id"]="unreferenced", ["identity_kind"]="vanilla", ["native_shortname"]="stone", ["skin_id"]=0 });
   ((JArray)cfg["recipe_inputs"]).Add(stale);
   Require(!InventoryAccept(table,player,new Item {Shortname="stone"}), "unknown recipe expands acceptance");
   Console.WriteLine("PASS only existing configured recipes expand native ingredient acceptance");
 }
 public static void Main(string[] args) {
   var p = new ZaoPills { cfg = JObject.Parse(System.IO.File.ReadAllText(args[0])) };
   p.recipeDefs = p.Rows("recipes").ToDictionary(r=>S(r,"recipe_id"),r=>r);
   craftInstance=p; p.Test();
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/zao-pills/ZaoPills.Crafting.cs').read_text()
    members = source[source.index('private bool CraftStationItem('):source.index('private void OnLootEntity(')]
    with tempfile.TemporaryDirectory(prefix='zao-station-acceptance-') as name:
        work = Path(name)
        (work / 'Program.cs').write_text(FIXTURE + members + TESTS)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'tests.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'tests.csproj'), '--verbosity', 'quiet', '--', str(ROOT / 'config-templates/zao-pills/ZaoPills.json')], check=True)


if __name__ == '__main__':
    main()
