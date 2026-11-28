#!/usr/bin/env python3
"""Execute the canonical budget in distinct plugin-like types, including a reload."""
import argparse
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();helper=(ROOT/'src/shared/RewardFrameBudget.cs').read_text()
    code='using System;\n'+'\n'.join('class '+name+'{'+helper+'''
public static bool Take(int frame) => RewardFrameBudget.TryTake(frame);
public static bool Reward(int frame) => RewardFrameBudget.TryTakeHeliReward(frame);
public static void CancelReward() => RewardFrameBudget.CancelHeliRewardWait();
}''' for name in ('Tank','Heli','NpcInit','Daily','Kitty','Mini','MobileExpiry','Reloaded'))
    code+=r'''
class Test
{
    static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    static void Main()
    {
        Func<int,bool>[] stages = { Tank.Take, Heli.Take, NpcInit.Take, Daily.Take, Kitty.Take, Mini.Take, MobileExpiry.Take };
        for (int frame = 0; frame < 10000; frame++)
        {
            int count = 0;
            for (int i = 0; i < stages.Length; i++) if (stages[(frame+i)%stages.Length](frame)) count++;
            Check(count == 1, "one ordinary grant with no reward demand");
        }
        Check(!Reloaded.Take(9999), "reload keeps the occupied frame");
        int ordinary = 0, heli = 0;
        for (int frame = 10000; frame < 12500; frame++)
        {
            bool normal = Tank.Take(frame);
            bool reward = Heli.Reward(frame);
            Check(normal != reward && !Daily.Take(frame), "one shared grant when ordinary always calls first");
            if (normal) ordinary++; else heli++;
        }
        Check(ordinary == 1250 && heli == 1250, "both lanes progress under fixed callback order");
        for (int frame = 12500; frame < 15000; frame++)
        {
            bool reward = Heli.Reward(frame);
            bool normal = Tank.Take(frame);
            Check(normal != reward, "one shared grant when reward always calls first");
            if (normal) ordinary++; else heli++;
        }
        Check(ordinary == 2500 && heli == 2500, "neither lane starves with reversed callback order");
        Check(Tank.Take(15000) && !Heli.Reward(15000), "register denied reward demand");
        Check(!Daily.Take(15001) && !Daily.Take(15002) && Reloaded.Reward(15002), "reservation survives skipped callbacks and a new caller type");
        Check(Tank.Take(15003) && !Heli.Reward(15003), "register abandoned reward demand");
        Check(!Tank.Take(15011) && Tank.Take(15012), "abandoned reservation expires");
        Check(!Heli.Reward(15012) && !Tank.Take(15013), "reward turn reserved before cancellation");
        Heli.CancelReward();
        Check(Tank.Take(15013), "queue stop releases its reservation immediately");
        // Simulate an old embedded copy winning a frame during staged rollout.
        var legacySlot = (int[])AppDomain.CurrentDomain.GetData("owalabuy.rustserver.reward-frame-budget.v1");
        legacySlot[0] = 15014;
        Check(!Tank.Take(15014) && !Heli.Reward(15014), "legacy copy and new lanes still share one ceiling");
        Console.WriteLine("PASS: 15000 frames, both callback orders, reload, lease expiry, cancellation and mixed-version ceiling");
    }
}
'''
    source=(ROOT/'src/plugins/TankChallenge.cs').read_text();at=source.index('private void InitializeScientist(');end=source.index('private void Tick()',at)
    assert 'RewardFrameBudget.TryTake' in source[at:end]
    with tempfile.TemporaryDirectory(prefix='shared-reward-budget-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(code);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)


if __name__=='__main__':main()
