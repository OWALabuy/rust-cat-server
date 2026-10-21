#!/usr/bin/env python3
"""Exercise actual PortableMini timing/commands with entity and storage stand-ins.
Does not load or deploy a plugin; game lifecycle still needs in-game verification.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SOURCE = (ROOT / 'src/plugins/PortableMini.cs').read_text()


def method(name):
    match = re.search(r'        private [^\n]+ ' + name + r'\(', SOURCE)
    start = match.start()
    opening = SOURCE.index('{', start)
    arrow = SOURCE.find('=>', start, opening)
    if arrow != -1:
        return SOURCE[start:SOURCE.index(';', arrow) + 1]
    end, depth = opening + 1, 1
    while depth:
        depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
        end += 1
    return SOURCE[start:end]


CODE = '''using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
class BasePlayer { public ulong userID; public bool IsConnected = true, IsNpc; }
class Minicopter { public bool IsDestroyed, Mounted; public bool AnyMounted() => Mounted; }
static class Time { public static float realtimeSinceStartup; public static int frameCount; }
static class SaveRestore { public static string WipeId = "new"; }
class MiniState { public bool InWorld = true; }
class SaveData {
    public string WipeId, Epoch;
    public Dictionary<ulong,int> StowPreferences = new Dictionary<ulong,int>();
    public Dictionary<ulong,MiniState> Players = new Dictionary<ulong,MiniState>();
}
class Settings { public float StowSeconds = 30f; public bool Enabled = true; }
class Timer { readonly Queue<Action> work=new Queue<Action>();public void Once(float delay,Action callback){work.Enqueue(callback);}public void Frame(){Time.frameCount++;int n=work.Count;for(int i=0;i<n;i++)work.Dequeue()();}public void Drain(){for(int i=0;work.Count>0&&i<10000;i++)Frame();if(work.Count>0)throw new Exception("poll did not drain");}}
class Test { Timer timer=new Timer();void PrintError(string s){}
    SaveData data = new SaveData();
    Settings settings = new Settings();
    bool serverReady = true;
    HashSet<ulong> ambiguousOwners = new HashSet<ulong>();
    Dictionary<ulong,Minicopter> live = new Dictionary<ulong,Minicopter>();
    Dictionary<ulong,float> emptySince = new Dictionary<ulong,float>();
    bool saveOk = true;
    int saves, captures, kills;
    string message, persisted;
    static JsonSerializerOptions json = new JsonSerializerOptions { IncludeFields = true };
    bool SaveDataNow(ulong owner=0,bool force=false) { saves++; if(saveOk) persisted = JsonSerializer.Serialize(data,json); return saveOk; }
    void Say(BasePlayer player,string key,params object[] args) { message=key; }
    void Capture(Minicopter mini,MiniState state) { captures++; }
    void KillIntentionally(Minicopter mini) { kills++; mini.IsDestroyed=true; }
''' + SOURCE.split('// BEGIN MINI POLL STATE')[1].split('// END MINI POLL STATE')[0] + (ROOT/'src/shared/RewardFrameBudget.cs').read_text() + '\n'.join(method(n) for n in ['ValidStowSeconds', 'StowSecondsFor', 'GetServerMenuState', 'SetServerMenuStowTime', 'StowTimeCommand', 'SetStowPreference', 'TrackMini', 'UntrackMini', 'ClearMinis', 'PollAircraft', 'SchedulePoll', 'ContinuePoll', 'OnNewSave']) + '''
    static int checks;
    static void Check(bool value,string label) { if(!value) throw new Exception(label); checks++; }
    static void Main() {
        var t=new Test(); var a=new BasePlayer{userID=1}; var b=new BasePlayer{userID=2};
        Check(t.StowSecondsFor(1)==30,"legacy/default fallback");
        t.StowTimeCommand(a,new[]{"time"}); Check(t.saves==0 && t.message=="StowTime","query read only");
        foreach(var input in new[]{"0","-1","3601","1.5","NaN","Infinity","999999999999","+30"," 30"}) {
            t.StowTimeCommand(a,new[]{"time",input});
            Check(t.saves==0 && t.message=="TimeUsage","invalid input "+input);
        }
        t.StowTimeCommand(a,new[]{"time","10","extra"});
        t.StowTimeCommand(a,new[]{"other"}); Check(t.saves==0,"invalid syntax read only");
        t.StowTimeCommand(a,new[]{"time","1"}); Check(t.StowSecondsFor(1)==1,"lower boundary");
        t.StowTimeCommand(a,new[]{"time","3600"}); Check(t.StowSecondsFor(1)==3600 && t.StowSecondsFor(2)==30,"upper boundary and owner isolation");
        var mini=new Minicopter(); t.TrackMini(1,mini); t.data.Players[1]=new MiniState();
        t.emptySince[1]=10; Time.realtimeSinceStartup=100;
        t.StowTimeCommand(a,new[]{"time","60"}); Check(t.emptySince[1]==100,"unoccupied change restarts countdown");
        t.data=JsonSerializer.Deserialize<SaveData>(t.persisted,json); Check(t.StowSecondsFor(1)==60,"saved preference roundtrip");
        t.saveOk=false; Time.realtimeSinceStartup=110;
        t.StowTimeCommand(a,new[]{"time","1"}); Check(t.StowSecondsFor(1)==60 && t.emptySince[1]==100 && t.message=="TimeSaveFailed","failed update rolls back without resetting timer");
        t.StowTimeCommand(a,new[]{"time","reset"}); Check(t.StowSecondsFor(1)==60,"failed reset rolls back");
        t.StowTimeCommand(b,new[]{"time","15"}); Check(!t.data.StowPreferences.ContainsKey(2),"failed initial preference removed");
        t.saveOk=true; t.StowTimeCommand(a,new[]{"time","reset"}); t.settings.StowSeconds=45;
        Check(t.StowSecondsFor(1)==45 && !t.data.StowPreferences.ContainsKey(1),"reset follows future config default");
        t.StowTimeCommand(a,new[]{"time","60"});
        mini.Mounted=true; t.StowTimeCommand(a,new[]{"time","90"});
        Check(!t.emptySince.ContainsKey(1),"occupied setting does not start countdown");
        t.emptySince[1]=0; t.PollAircraft();t.timer.Drain(); Check(!t.emptySince.ContainsKey(1) && t.kills==0,"rider cancels timer");
        mini.Mounted=false; Time.realtimeSinceStartup=200; t.PollAircraft();t.timer.Drain();
        Time.realtimeSinceStartup=289; t.PollAircraft();t.timer.Drain(); Check(t.kills==0,"owner delay overrides shorter default");
        t.saveOk=false; Time.realtimeSinceStartup=290; t.PollAircraft();t.timer.Drain(); Check(t.kills==0 && t.live.ContainsKey(1),"stow save failure keeps aircraft");
        t.saveOk=true; t.PollAircraft();t.timer.Drain(); Check(t.kills==1 && !t.live.ContainsKey(1),"stow only after persistence");
        t.data.Players[1]=new MiniState(); t.OnNewSave("unused");
        Check(t.StowSecondsFor(1)==90 && t.data.Players.Count==0,"wipe retains preferences but clears aircraft");
        t.data.StowPreferences[2]=0; Check(t.StowSecondsFor(2)==45,"invalid stored preference falls back");
        Check(!ValidStowSeconds(float.NaN) && !ValidStowSeconds(float.PositiveInfinity),"nonfinite config rejected");
        int before=t.saves;
        var menu=(Dictionary<string,object>)t.GetServerMenuState(a);
        Check((float)menu["Seconds"]==90 && !(bool)menu["UsesDefault"] && t.saves==before,"menu read only state");
        Check(!t.SetServerMenuStowTime(a,"3601") && !t.SetServerMenuStowTime(a,"reset other") && t.saves==before,"menu rejects malformed values");
        t.saveOk=false; Check(!t.SetServerMenuStowTime(a,"12") && t.StowSecondsFor(1)==90,"menu returns failed persistence and rollback");
        t.saveOk=true;Check(t.SetServerMenuStowTime(b,"12") && t.StowSecondsFor(2)==12 && t.StowSecondsFor(1)==90,"menu owner isolation");
        Check(t.SetServerMenuStowTime(b,"reset") && (bool)((Dictionary<string,object>)t.GetServerMenuState(b))["UsesDefault"],"menu reset uses existing persistence");
        t.settings.Enabled=false;Check(t.GetServerMenuState(a)==null&&!t.SetServerMenuStowTime(a,"12"),"menu disabled feature");
        t.settings.Enabled=true;t.serverReady=false;Check(t.GetServerMenuState(a)==null,"menu not ready");
        t.serverReady=true;t.ambiguousOwners.Add(1);Check(t.GetServerMenuState(a)==null,"menu ambiguous owner");
        b.IsConnected=false;Check(t.GetServerMenuState(b)==null&&!t.SetServerMenuStowTime(b,"12"),"menu disconnected player");
        var many=new Test();Time.realtimeSinceStartup=500;for(ulong id=1;id<=1000;id++){many.TrackMini(id,new Minicopter());many.data.Players[id]=new MiniState();many.emptySince[id]=0;}many.PollAircraft();Check(many.kills==0,"poll setup does not copy or reclaim the active fleet");for(int i=0;i<1000;i++){int beforeKills=many.kills;many.timer.Frame();Check(many.kills-beforeKills<=1,"one persisted reclaim per shared frame");}many.timer.Drain();Check(many.kills==1000&&many.live.Count==0&&many.pollOwners.Count==0,"large fleet is eventually persisted and retired without lost owners");
        var hold=new Test();hold.TrackMini(1,new Minicopter());hold.data.Players[1]=new MiniState();hold.emptySince[1]=0;hold.PollAircraft();RewardFrameBudget.TryTake(Time.frameCount+1);hold.timer.Frame();Check(hold.kills==0,"another plugin shared slot defers aircraft reclaim");hold.timer.Drain();Check(hold.kills==1,"deferred reclaim survives");
        var removed=new Test();removed.TrackMini(1,new Minicopter());removed.PollAircraft();removed.UntrackMini(1);removed.timer.Drain();Check(removed.pollRemaining==0,"externally removed final owner cannot leave a rescheduling loop");
        var stop=new Test();stop.TrackMini(1,new Minicopter());stop.PollAircraft();stop.stopping=true;stop.timer.Drain();Check(stop.captures==0&&stop.kills==0,"delayed callback stops after unload");
        Console.WriteLine(checks+" PortableMini behavior checks passed (stand-in entities/storage).");
    }
}
'''


def main():
    command = method('MiniCommand')
    assert 'GetPlacement(player, out position, out rotation);' in command
    assert 'TryPlacement' not in SOURCE and 'Physics.OverlapBox' not in SOURCE
    assert 'NoSpace' not in SOURCE
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='portable-mini-tests-') as folder:
        work = Path(folder)
        (work / 'Program.cs').write_text(CODE)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = work / 'Test.csproj'
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(project), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
