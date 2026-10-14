#!/usr/bin/env python3
"""Execute actual C# package validation/priority methods without a game server.

Extracts the methods from the authored fragments; this is not a second Python
implementation of their behavior. Does not prove Harmony hooks or client UI.
"""
import argparse
import copy
import json
from pathlib import Path
import re
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


def block(source, name, is_class=False):
    pattern = (r'^\s*private sealed class ' + name + r'\b' if is_class else
               r'^\s*private (?:static )?[^\n(]*\b' + name + r'\(')
    match = re.search(pattern, source, re.M)
    if not match:
        raise ValueError(f'Actual C# declaration missing: {name}')
    start = match.start()
    line_end = source.index('\n', match.end())
    if '=>' in source[match.start():line_end]:
        return source[start:line_end] + '\n'
    opening = source.index('{', match.end())
    depth = 0
    quoted = False
    escaped = False
    for index in range(opening, len(source)):
        char = source[index]
        if quoted:
            if escaped:
                escaped = False
            elif char == '\\':
                escaped = True
            elif char == '"':
                quoted = False
            continue
        if char == '"':
            quoted = True
        elif char == '{':
            depth += 1
        elif char == '}':
            depth -= 1
            if depth == 0:
                return source[start:index + 1] + '\n'
    raise ValueError(f'Unterminated C# declaration: {name}')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    core = (ROOT / 'src/zao-pills/ZaoPills.Core.cs').read_text()
    effects = (ROOT / 'src/zao-pills/ZaoPills.Effects.cs').read_text()
    base = json.loads((ROOT / 'config-templates/zao-pills/ZaoPills.json').read_text())
    cases = [('complete template', base, True)]

    def reject(name, mutate):
        config = copy.deepcopy(base)
        mutate(config)
        cases.append((name, config, False))

    reject('durability missing whitelist',lambda c:c.pop('durability_targets'))
    reject('menghan partial cooldown unsupported',lambda c:next(r for r in c['drug_effects'] if r['drug_id']=='sleep_bag.q1').update(numeric_value=.5))
    reject('menghan wrong tea carrier',lambda c:next(r for r in c['items'] if r['item_id']=='sleep_bag.q1').update(native_shortname='blood'))
    reject('menghan zero quality',lambda c:next(r for r in c['drugs'] if r['drug_id']=='sleep_bag.q1').update(quality_rank=0))
    reject('menghan mismatched menu',lambda c:next(r for r in c['items'] if r['item_id']=='sleep_bag.q1').update(menu_family='night_vision'))
    reject('menghan incorrect plant base',lambda c:next(r for r in c['recipe_inputs'] if r['recipe_id']=='sleep_bag.q1' and r['input_item_id']=='plant_base.q1').update(input_item_id='plant_base.q4'))
    reject('menghan incorrect effect mode',lambda c:next(r for r in c['drug_effects'] if r['drug_id']=='sleep_bag.q1').update(mode='instant_respawn'))
    old=copy.deepcopy(base)
    for table,field in (('items','item_id'),('drugs','drug_id'),('drug_effects','drug_id'),('recipes','recipe_id'),('recipe_inputs','recipe_id'),('buff_ui_profiles','profile_id'),('buff_reminders','profile_id')):
        old[table]=[r for r in old[table] if not r[field].startswith('sleep_bag')]
    cases.append(('0.4.1 package without menghan remains valid',old,True))
    reject('durability duplicate whitelist',lambda c:c['durability_targets'].append(dict(c['durability_targets'][0])))
    reject('durability inert whitelist',lambda c:c['durability_targets'][0].update(reduce_wear=False,allow_repair=False))
    reject('durability string capability',lambda c:c['durability_targets'][0].update(allow_repair='true'))
    reject('durability invalid ratio',lambda c:next(r for r in c['drug_effects'] if r['effect_id']=='durability.q1.effect').update(numeric_value=1.1))
    reject('durability low-tier repair',lambda c:next(r for r in c['drug_effects'] if r['effect_id']=='durability.q4.repair').update(drug_id='durability.q1'))
    reject('durability no reduction',lambda c:c['drug_effects'].remove(next(r for r in c['drug_effects'] if r['effect_id']=='durability.q3.effect')))
    reject('durability repair without zero wear',lambda c:next(r for r in c['drug_effects'] if r['effect_id']=='durability.q4.effect').update(numeric_value=.9))
    reject('durability wrong tea carrier',lambda c:next(r for r in c['items'] if r['item_id']=='durability.q1').update(native_shortname='cloth'))
    reject('durability wrong quality base',lambda c:next(r for r in c['recipe_inputs'] if r['recipe_id']=='durability.q1' and r['input_item_id']=='plant_base.q1').update(input_item_id='plant_base.q4'))
    reject('duplicate identity', lambda c: c['items'][1].update(skin_id=c['items'][0]['skin_id']))
    reject('UInt64 overflow', lambda c: c['items'][0].update(skin_id=2**64))
    reject('fractional skin identity', lambda c: c['items'][0].update(skin_id='9100000000000000001.5'))
    reject('negative ingredient debit', lambda c: c['recipe_inputs'][0].update(amount=-1))
    reject('duplicated ingredient', lambda c: c['recipe_inputs'].append(copy.deepcopy(c['recipe_inputs'][0])))
    reject('unknown output', lambda c: c['recipes'][0].update(output_item_id='missing'))
    reject('Boss drug cannot be crafted', lambda c: c['recipes'][0].update(output_item_id='blue_giant'))
    reject('unknown effect handler', lambda c: c['drug_effects'][0].update(effect_kind='execute_script'))
    reject('sodium missing instant profile', lambda c: c.pop('respawn_profiles'))
    reject('sodium wrong base grade', lambda c: next(r for r in c['recipe_inputs'] if r['recipe_id']=='sodium_nitrite' and r['input_item_id']=='plant_base.q1').update(input_item_id='plant_base.q4'))
    reject('sodium duplicate profile', lambda c: c['respawn_profiles'].append(dict(c['respawn_profiles'][0])))
    reject('sodium nonexistent message', lambda c: c['respawn_profiles'][0].update(respawn_message_key='unknown'))
    reject('sodium wrong carrier', lambda c: next(r for r in c['items'] if r['item_id']=='sodium_nitrite').update(native_shortname='cloth'))
    reject('sodium multiple pill output', lambda c: next(r for r in c['recipes'] if r['recipe_id']=='sodium_nitrite').update(output_count=2))
    reject('glass missing profile', lambda c: c['respawn_profiles'].pop())
    reject('glass wrong base grade', lambda c: next(r for r in c['recipe_inputs'] if r['recipe_id']=='broken_glass' and r['input_item_id']=='plant_base.q1').update(input_item_id='plant_base.q4'))
    reject('glass wrong carrier', lambda c: next(r for r in c['items'] if r['item_id']=='broken_glass').update(native_shortname='cloth'))
    reject('glass wrong menu family', lambda c: next(r for r in c['items'] if r['item_id']=='broken_glass').update(menu_family='sodium_nitrite'))
    reject('glass nonexistent message', lambda c: c['respawn_profiles'][-1].update(respawn_message_key='unknown'))
    reject('glass multiple output', lambda c: next(r for r in c['recipes'] if r['recipe_id']=='broken_glass').update(output_count=2))
    reject('reminder at expiry', lambda c: c['buff_reminders'][0].update(seconds_before_end=600))
    reject('missing reminder message', lambda c: c['buff_reminders'][0].update(message_key='missing'))
    reject('invalid loot chance', lambda c: c['loot_container_rules'][0].update(chance=1.1))
    reject('Boss drug cannot enter roadside pool', lambda c: c['loot_pool_entries'][0].update(item_id='blue_giant'))
    reject('invalid plant biome grade', lambda c: c['crop_biomes'][0].update(green_grade=5))

    reject('source enabled must be an explicit boolean', lambda c: c['material_sources'][0].pop('enabled'))
    reject('enabled string cannot activate gameplay', lambda c: c['settings'].update(enabled='false'))
    reject('wrong plant base grade', lambda c: next(r for r in c['recipe_inputs'] if r['input_item_id'] == 'plant_base.q1').update(input_item_id='plant_base.q4'))
    reject('normal drug cannot lose its recipe', lambda c: c['recipes'].pop())
    reject('source cannot mint hearts', lambda c: c['material_sources'][0].update(item_id='strong_heart'))
    reject('zero organ hit cost not allowed', lambda c: c['organ_targets'][0].update(required_hits=0))
    reject('ambiguous drug priority', lambda c: c['drugs'][1].update(quality_rank=c['drugs'][0]['quality_rank']))
    reject('unknown message placeholder', lambda c: c['messages'].update({c['buff_reminders'][0]['message_key']: '{execute_code}'}))
    reject('non-health reminder cannot use health placeholders', lambda c: c['messages'].update({c['buff_reminders'][0]['message_key']: '{max_health_after}'}))
    reject('unknown loot location', lambda c: c['loot_container_rules'][0].update(location_kind='everywhere'))
    reject('adult cow guard required', lambda c: next(r for r in c['organ_targets'] if '/cow/' in r['target_prefab']).update(adult_only=False))
    reject('breathing effect cannot be empty', lambda c: next(r for r in c['drug_effects'] if r['effect_kind'] == 'underwater_breathing').update(numeric_value=0))
    reject('effect number cannot be a string', lambda c: c['drug_effects'][0].update(numeric_value='1'))
    reject('effect number must be finite', lambda c: c['drug_effects'][0].update(numeric_value=float('nan')))
    reject('effect must match its group', lambda c: next(r for r in c['drug_effects'] if r['effect_kind'] == 'underwater_breathing').update(effect_kind='max_health', mode='total'))
    reject('same effect cannot be repeated', lambda c: c['drug_effects'].append(dict(c['drug_effects'][0], effect_id='duplicate.effect')))

    reject('zero smoking healing', lambda c: c['smoking_profiles'][0].update(heal_per_puff=0))
    reject('smoking native maximum exceeded', lambda c: c['smoking_profiles'][0].update(max_condition=101))
    reject('smoking condition cost too small', lambda c: c['smoking_profiles'][0].update(max_condition=.0799))
    reject('smoking puff count exceeds native precision boundary', lambda c: c['smoking_profiles'][0].update(puffs_per_item=10001))
    reject('fractional puff count', lambda c: c['smoking_profiles'][0].update(puffs_per_item=1.5))
    reject('missing smoking profile', lambda c: c['smoking_profiles'].pop())
    reject('missing smoking table for existing huazi items', lambda c: c.pop('smoking_profiles'))
    reject('null smoking table', lambda c: c.update(smoking_profiles=None))
    reject('incorrect smoking carrier', lambda c: next(r for r in c['items'] if r['item_id']=='huazi.q1').update(native_shortname='blood'))
    reject('wrong smoking plant base', lambda c: next(r for r in c['recipe_inputs'] if r['recipe_id']=='huazi.q1' and r['input_item_id']=='plant_base.q1').update(input_item_id='plant_base.q4'))
    reject('pickup unknown pool', lambda c: c['pickup_reward_rules'][0].update(pool_id='missing'))
    reject('pickup raw powder pool not allowed', lambda c: c['pickup_reward_rules'][0].update(pool_id='raw_elite'))
    reject('pickup blue card not allowed', lambda c: c['pickup_reward_rules'][0].update(target_prefab='assets/prefabs/tools/keycard/keycard_blue_pickup.entity.prefab'))
    reject('duplicate pickup source', lambda c: c['pickup_reward_rules'].append(dict(c['pickup_reward_rules'][0],rule_id='duplicate.pickup')))
    reject('pickup enabled string cannot activate source', lambda c: c['pickup_reward_rules'][0].update(enabled='true'))
    reject('null pickup table', lambda c: c.update(pickup_reward_rules=None))
    reject('duplicate catalyst crate channel', lambda c: c['loot_container_rules'].append(dict(next(r for r in c['loot_container_rules'] if r['rule_id']=='catalyst.crate.military'),rule_id='duplicate.catalyst')))
    precision=copy.deepcopy(base)
    precision['smoking_profiles'][0].update(max_condition=100,puffs_per_item=10000)
    cases.append(('smoking native precision upper boundary',precision,True))
    precision_min=copy.deepcopy(base)
    precision_min['smoking_profiles'][0].update(max_condition=.08,puffs_per_item=8)
    cases.append(('smoking condition cost minimum boundary',precision_min,True))
    legacy=copy.deepcopy(base)
    legacy.pop('smoking_profiles'); legacy.pop('pickup_reward_rules'); legacy.pop('respawn_profiles'); legacy.pop('durability_targets')
    legacy['items']=[r for r in legacy['items'] if r['menu_family'] not in {'huazi','sodium_nitrite','broken_glass','durability'}]
    legacy['recipes']=[r for r in legacy['recipes'] if not r['output_item_id'].startswith(('huazi.','durability.')) and r['output_item_id'] not in {'sodium_nitrite','broken_glass'}]
    legacy['recipe_inputs']=[r for r in legacy['recipe_inputs'] if not r['recipe_id'].startswith(('huazi.','durability.')) and r['recipe_id'] not in {'sodium_nitrite','broken_glass'}]
    legacy['drugs']=[r for r in legacy['drugs'] if r['group_id']!='durability']
    legacy['drug_effects']=[r for r in legacy['drug_effects'] if not r['drug_id'].startswith('durability.')]
    legacy['buff_ui_profiles']=[r for r in legacy['buff_ui_profiles'] if r['profile_id']!='durability']
    legacy['buff_reminders']=[r for r in legacy['buff_reminders'] if r['profile_id']!='durability']
    cases.append(('legacy package without optional new tables',legacy,True))
    previous=copy.deepcopy(base)
    previous.pop('durability_targets')
    previous['items']=[r for r in previous['items'] if r['menu_family']!='durability']
    previous['drugs']=[r for r in previous['drugs'] if r['group_id']!='durability']
    previous['drug_effects']=[r for r in previous['drug_effects'] if not r['drug_id'].startswith('durability.')]
    previous['recipes']=[r for r in previous['recipes'] if not r['output_item_id'].startswith('durability.')]
    previous['recipe_inputs']=[r for r in previous['recipe_inputs'] if not r['recipe_id'].startswith('durability.')]
    previous['buff_ui_profiles']=[r for r in previous['buff_ui_profiles'] if r['profile_id']!='durability']
    previous['buff_reminders']=[r for r in previous['buff_reminders'] if r['profile_id']!='durability']
    cases.append(('0.3.4 complete package without durability remains valid',previous,True))
    sodium_only=copy.deepcopy(previous)
    sodium_only['items']=[r for r in sodium_only['items'] if r['item_id']!='broken_glass']
    sodium_only['recipes']=[r for r in sodium_only['recipes'] if r['recipe_id']!='broken_glass']
    sodium_only['recipe_inputs']=[r for r in sodium_only['recipe_inputs'] if r['recipe_id']!='broken_glass']
    sodium_only['respawn_profiles']=[r for r in sodium_only['respawn_profiles'] if r['item_id']!='broken_glass']
    cases.append(('0.3.0 sodium-only configuration remains valid',sodium_only,True))

    methods = ''.join(block(core, name) for name in ('S', 'I', 'F', 'B', 'Skin', 'Binding', 'Require', 'IndexPackage', 'ValidatePackage'))
    methods += (ROOT / 'src/zao-pills/ZaoPills.Validation.cs').read_text()
    methods += block(effects, 'ActiveDrug', is_class=True) + block(effects, 'EffectPriority')
    main_body = '''
public static int Main(string[] args) {
    var manifest = JArray.Parse(System.IO.File.ReadAllText(args[0]));
    int count = 0;
    foreach (string culture in new[] { "en-US", "fr-FR", "zh-CN" }) {
    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
    foreach (JObject fixture in manifest) {
        bool accepted = true;
        try { ValidatePackage(JObject.Parse(System.IO.File.ReadAllText((string)fixture["path"]))); }
        catch (InvalidOperationException) { accepted = false; }
        if (accepted != (bool)fixture["accepted"]) throw new Exception("Unexpected acceptance: " + fixture["name"]);
        count++;
    }
    }
    Require(F(new JObject { ["chance"] = 0.25 }, "chance") == 0.25f, "JSON decimal parsing must be culture invariant");
    var current = new ActiveDrug { Strength = 2, Quality = 3, Remaining = 1234 };
    Require(EffectPriority(1, 4, current) < 0, "Pure small cannot replace medium");
    Require(EffectPriority(2, 2, current) < 0, "Lower quality must be rejected");
    Require(EffectPriority(2, 3, current) == 0, "Same quality refreshes");
    Require(EffectPriority(2, 4, current) > 0, "Higher quality replaces");
    Require(EffectPriority(4, 0, new ActiveDrug { Strength = 3, Quality = 4 }) > 0, "Giant takes priority over pure large");
    Require(current.Remaining == 1234, "Priority checks must not reset the remaining duration");
    Console.WriteLine("PASS: actual C# validator " + count + " cases + 7 numeric/priority/state invariants; no runtime load.");
    return 0;
}
'''
    code = 'using System; using System.Collections.Generic; using System.Globalization; using System.Linq; using Newtonsoft.Json; using Newtonsoft.Json.Linq;\npublic static class ZaoRuntimeChecks {\n' + methods + main_body + '}\n'
    with tempfile.TemporaryDirectory(prefix='zao-runtime-checks-') as directory:
        work = Path(directory)
        (work / 'Checks.cs').write_text(code)
        fixtures = []
        for index, (name, candidate, accepted) in enumerate(cases):
            path = work / f'case-{index}.json'
            path.write_text(json.dumps(candidate, ensure_ascii=False), encoding='utf-8')
            fixtures.append({'name': name, 'path': str(path), 'accepted': accepted})
        manifest = work / 'cases.json'
        manifest.write_text(json.dumps(fixtures))
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
        props = ET.SubElement(project, 'PropertyGroup')
        for key, value in {'TargetFramework': 'net8.0', 'OutputType': 'Exe', 'NoWarn': '0649', 'Nullable': 'disable', 'ImplicitUsings': 'disable'}.items():
            ET.SubElement(props, key).text = value
        item_group = ET.SubElement(project, 'ItemGroup')
        ref = ET.SubElement(item_group, 'Reference', Include='Newtonsoft.Json')
        ET.SubElement(ref, 'HintPath').text = str(ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll')
        target = work / 'Checks.csproj'
        ET.ElementTree(project).write(target, encoding='unicode')
        subprocess.run([args.dotnet, 'build', str(target), '--verbosity', 'quiet', '/clp:ErrorsOnly;Summary'], check=True)
        subprocess.run([args.dotnet, str(work / 'bin/Debug/net8.0/Checks.dll'), str(manifest)], check=True)


if __name__ == '__main__':
    main()
