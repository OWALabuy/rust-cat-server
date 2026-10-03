#!/usr/bin/env python3
"""Execute the actual C# reminder decision in an isolated SDK process; no server load."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def extract_block(source, marker):
    start = source.index(marker)
    opening = source.index('{', start)
    depth = 1
    end = opening + 1
    while depth:
        if source[end] == '{':
            depth += 1
        elif source[end] == '}':
            depth -= 1
        end += 1
    return source[start:end]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/zao-pills/ZaoPills.Effects.cs').read_text(encoding='utf-8')
    enum = extract_block(source, 'private enum EffectReminderDecision')
    decision = extract_block(source, 'private static EffectReminderDecision DecideEffectReminder')
    harness = r'''
    private static int passed;
    private static void Check(string name, bool recorded, double before, double after,
        int threshold, bool connected, bool alive, EffectReminderDecision expected)
    {
        var actual = DecideEffectReminder(recorded, before, after, threshold, connected, alive);
        if (actual != expected) throw new Exception(name + ": " + actual + " instead of " + expected);
        passed++;
    }
    public static void Main()
    {
        Check("Save-only settlement across 60s must notify", false, 61, 59, 60, true, true, EffectReminderDecision.Notify);
        Check("Inventory UI settlement across 15s must notify", false, 16, 14, 15, true, true, EffectReminderDecision.Notify);
        Check("Uncrossed threshold must wait", false, 80, 70, 60, true, true, EffectReminderDecision.Ignore);
        Check("Exact threshold must notify", false, 61, 60, 60, true, true, EffectReminderDecision.Notify);
        Check("Same threshold once per instance", true, 60, 59, 60, true, true, EffectReminderDecision.Ignore);
        Check("Death screen must not notify", false, 61, 59, 60, true, false, EffectReminderDecision.RecordSilently);
        Check("Disconnect must not notify", false, 61, 59, 60, false, true, EffectReminderDecision.RecordSilently);
        Check("Restored passed threshold must not replay", false, 59, 58, 60, true, true, EffectReminderDecision.RecordSilently);
        Check("Reconnected acknowledged threshold stays silent", true, 59, 58, 60, true, true, EffectReminderDecision.Ignore);
        Check("Restarted sent reminder must not repeat", true, 61, 59, 60, true, true, EffectReminderDecision.Ignore);
        Check("Independent later threshold may notify", false, 16, 14, 15, true, true, EffectReminderDecision.Notify);
        Check("Refreshed drug is a new instance", false, 61, 59, 60, true, true, EffectReminderDecision.Notify);
        Console.WriteLine("PASS: actual C# reminder decisions, " + passed + " behavioral cases; no runtime load.");
    }
'''
    with tempfile.TemporaryDirectory(prefix='zao-reminders-test-') as directory:
        work = Path(directory)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'ReminderTests.csproj').write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework>'
            '<OutputType>Exe</OutputType><Nullable>disable</Nullable>'
            '<ImplicitUsings>disable</ImplicitUsings></PropertyGroup></Project>')
        (work / 'Program.cs').write_text('using System;\npublic static class ReminderTests\n{\n' + enum + '\n' + decision + '\n' + harness + '\n}\n', encoding='utf-8')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'ReminderTests.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
