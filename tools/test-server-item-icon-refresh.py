#!/usr/bin/env python3
"""Run production icon refresh cursors and budgets without game/runtime access."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('icons',ROOT/'tools/test-server-item-icons.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.Linq;using System.Collections.Generic;
namespace UnityEngine{static class Time{public static int frameCount;}}
class Definition{public string shortname="signal";}
class Item{public Definition info=new();public ulong skin=1;public uint iconImageId;public int dirty,amount=7,SlowMs;public ItemContainer contents;public void MarkDirty(){dirty++;TotalDirty++;if(SlowMs>0)System.Threading.Thread.Sleep(SlowMs);}public static int TotalDirty;}
class ItemContainer{public List<Item> itemList=new();}
interface IInventoryProvider{void GetAllInventories(List<ItemContainer> destination);}
class Scene:List<BaseNetworkable>{public static int Visits;public new IEnumerator<BaseNetworkable> GetEnumerator(){foreach(var item in (List<BaseNetworkable>)this){Visits++;yield return item;}}}
class BaseNetworkable{public static Scene serverEntities=new();}
class Inventory{public ItemContainer containerMain=new(),containerBelt=new(),containerWear=new();}
class BasePlayer:BaseNetworkable,IInventoryProvider{public Inventory inventory=new();public void GetAllInventories(List<ItemContainer> destination){destination.Add(inventory.containerMain);destination.Add(inventory.containerBelt);destination.Add(inventory.containerWear);}}
class Storage:BaseNetworkable,IInventoryProvider{public ItemContainer container=new();public void GetAllInventories(List<ItemContainer> destination){destination.Add(container);}}
class DroppedItem:BaseNetworkable{public Item item;}
class Timer{readonly Queue<Action> work=new();public void Once(float delay,Action action){work.Enqueue(action);}public void Frame(){UnityEngine.Time.frameCount++;int n=work.Count;for(int i=0;i<n;i++)work.Dequeue()();}public void Drain(){for(int i=0;work.Count>0&&i<10000;i++)Frame();if(work.Count>0)throw new Exception("queue failed to finish");}}
class Test{
 bool initialized=true,stopped;Timer timer=new();Dictionary<string,Dictionary<ulong,uint>> icons=new(){{"signal",new(){{1,123}}}};void Puts(string s){}void PrintWarning(string s){}
 int budgetFrame=int.MinValue;double frameSpentMs;
 MEMBERS
 static int checks;static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static Test Fresh(){BaseNetworkable.serverEntities.Clear();return new Test();}
 static void Main(){var p=Fresh();for(int i=0;i<100000;i++)BaseNetworkable.serverEntities.Add(new());var box=new Storage();for(int i=0;i<1000;i++)box.container.itemList.Add(new());var nested=new Item{contents=new()};nested.contents.itemList.Add(new());box.container.itemList.Add(nested);BaseNetworkable.serverEntities.Add(box);var sleeper=new BasePlayer();var carried=new Item();sleeper.inventory.containerMain.itemList.Add(carried);BaseNetworkable.serverEntities.Add(sleeper);var drop=new Item();BaseNetworkable.serverEntities.Add(new DroppedItem{item=drop});p.BeginWorldRefresh();Check(Scene.Visits==0&&Item.TotalDirty==0,"beginning refresh does not scan the scene or build a global snapshot");int frames=0;while(p.worldScan!=null){int visited=Scene.Visits,dirty=Item.TotalDirty;p.timer.Frame();frames++;Check(Scene.Visits-visited<=128&&Item.TotalDirty-dirty<=128,"entity and item steps share a 128-slot frame ceiling");}Check(frames>=782&&box.container.itemList.All(x=>x.iconImageId==123)&&nested.contents.itemList[0].iconImageId==123&&carried.iconImageId==123&&drop.iconImageId==123,"sparse scene, dense container, nested, player and dropped items finish across frames");Check(box.container.itemList.All(x=>x.amount==7),"refresh never changes stack quantities");
 p=Fresh();var slow=new Item{SlowMs=4};var local=new ItemContainer();local.itemList.Add(slow);local.itemList.Add(new());p.RefreshContainer(local);p.timer.Frame();Check(slow.dirty==1&&local.itemList[1].dirty==0&&p.maximumRefreshMs>=4,"slow native dirty update yields before next item");p.timer.Drain();Check(local.itemList[1].dirty==1,"slow local cursor completes later");
 p=Fresh();var mutable=new ItemContainer();for(int i=0;i<1000;i++)mutable.itemList.Add(new());p.RefreshContainer(mutable);p.timer.Frame();mutable.itemList.RemoveRange(0,900);p.timer.Drain();Check(mutable.itemList.All(x=>x.dirty==1),"container shrink between slices revisits shifted unprocessed items without double updates");
 p=Fresh();var cycle=new ItemContainer();cycle.itemList.Add(new Item{contents=cycle});p.RefreshContainer(cycle);p.timer.Drain();Check(cycle.itemList[0].dirty==1&&p.requestedSet.Count==0,"container cycles cannot recurse indefinitely or retain a queued identity");
 p=Fresh();for(int i=0;i<300;i++)p.RefreshContainer(new ItemContainer());Check(p.requestedSet.Count==256&&p.skippedContainers==44,"local requests are deduplicated and bounded to 256 containers");p.timer.Drain();Check(p.requestedSet.Count==0,"completed local jobs release capacity");
 p=Fresh();var budgeted=new ItemContainer();budgeted.itemList.Add(new());p.RefreshContainer(budgeted);p.budgetFrame=UnityEngine.Time.frameCount+1;p.frameSpentMs=2;p.timer.Frame();Check(budgeted.itemList[0].dirty==0,"PNG preparation that spent the shared plugin frame defers item refresh");p.timer.Drain();Check(budgeted.itemList[0].dirty==1,"deferred refresh resumes with next frame budget");
 p=Fresh();var root=new Item{contents=new()};root.contents.itemList.Add(new());for(int i=0;i<10000;i++)p.OnItemAddedToContainer(new(),root);Check(root.dirty==1&&root.contents.itemList[0].dirty==0&&p.requestedSet.Count==0,"global add hook only updates exact item and never walks a moved bag");
 p=Fresh();for(int i=0;i<1000;i++)BaseNetworkable.serverEntities.Add(new());p.BeginWorldRefresh();p.timer.Frame();int prior=Scene.Visits;p.ContinueRefresh();Check(Scene.Visits==prior,"same-frame callbacks cannot reset work budget");p.stopped=true;p.initialized=false;p.CancelRefresh();p.timer.Drain();Check(p.worldScan==null&&p.requestedScan==null&&p.requestedSet.Count==0,"unload disposes world and local cursors and leaves delayed callback inert");
 Console.WriteLine("PASS: "+checks+" production icon scene/container/hot-hook/frame/lifecycle checks");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
    source=(ROOT/'src/plugins/ServerItemIcons.cs').read_text();names=('Lookup','ApplyIcon','OnItemAddedToContainer','CancelRefresh','BeginWorldRefresh','RefreshContainer','RefreshPlayer','ScanContainer','ScanKnownItems','FrameBudgetAvailable','ScheduleRefresh','ContinueRefresh')
    fields=source[source.index('        private readonly Queue<ItemContainer> requestedContainers'):source.index('        private void CancelRefresh')]
    program=CODE.replace(' MEMBERS',fields+'\n'+''.join(helper.method(source,n) for n in names))
    with tempfile.TemporaryDirectory(prefix='icon-refresh-tests-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(program);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
