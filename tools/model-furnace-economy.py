#!/usr/bin/env python3
"""Offline B17 curve model. Reads frozen evidence/config, never a live account or server."""
import argparse
from collections import defaultdict
from decimal import Decimal as D
import json
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]
BASE = ROOT / 'config-templates/furnace-progression'

def read(path):
    return json.loads(path.read_text(), parse_float=D)

def describe(config, evidence):
    if config['Enabled']:
        raise ValueError('Use a disabled offline template; never pass a live deployment config')
    prices = evidence['SellPrices']
    hour = D(3600)
    charcoal_per_wood = (1 - evidence['WoodByproductDiscardChance']) * evidence['WoodByproductAmount']
    result = {}
    for kind, profile in config['Facilities'].items():
        native = evidence['NativeOvens'][kind]
        wood = hour * native['TemperatureC'] / D(200) / evidence['WoodFuelAmount']
        char = wood * charcoal_per_wood
        speed = profile['Tracks']['Speed'][-1]['Multiplier']
        material_total = defaultdict(int)
        routes = {}
        stage_slots = []
        for route, levels in profile['Tracks'].items():
            prior = D(1)
            coins = D(0)
            mats = defaultdict(int)
            for level in levels:
                assert level['Multiplier'] > prior and level['Coins'] >= 0
                assert level['Coins'] == D(level['Coins']).quantize(D('.01'))
                assert 1 <= len(level['Materials']) <= 3
                names = set()
                slots = 0
                for m in level['Materials']:
                    assert m['Shortname'] not in names and m['Amount'] > 0
                    assert m['Shortname'] in {'wood', 'stones', 'metal.fragments', 'metal.refined'}
                    names.add(m['Shortname'])
                    stack = evidence['PaymentCapacity']['StackSizes'][m['Shortname']]
                    slots += (m['Amount'] + stack - 1) // stack
                    mats[m['Shortname']] += m['Amount']
                    material_total[m['Shortname']] += m['Amount']
                assert slots <= evidence['PaymentCapacity']['ProposalMaximumSlots'] < evidence['PaymentCapacity']['MainSlots']
                stage_slots.append({'route': route, 'level': level['Id'], 'slots': slots})
                coins += level['Coins']
                prior = level['Multiplier']
            opportunity = sum((prices[sn] * amount for sn, amount in mats.items()), D(0))
            routes[route] = {'coins': coins, 'materials': dict(mats), 'material_sale_forgone': opportunity,
                             'total_opportunity_cost': coins + opportunity, 'multiplier': prior}
        outputs = {}
        recipes = ['crude.oil'] if kind == 'small.oil.refinery' else ['metal.ore', 'sulfur.ore', 'hq.metal.ore']
        for sn in recipes:
            recipe = evidence['Recipes'][sn]
            raw = hour * native['SmeltSpeed'] / recipe['Seconds']
            product = raw * recipe['BaseOutput']
            extra = product * speed * (routes['Output']['multiplier'] - 1)
            coins = extra * prices[recipe['Output']]
            fixed_gain = recipe['BaseOutput'] * (routes['Output']['multiplier'] - 1) * prices[recipe['Output']]
            outputs[sn] = {'baseline_input_per_hour': raw, 'baseline_output_per_hour': product,
                           'maximum_input_per_hour': raw * speed, 'maximum_output_per_hour': product * speed * routes['Output']['multiplier'],
                           'incremental_sale_per_input': fixed_gain, 'incremental_sale_per_hour_at_max_speed': coins,
                           'output_track_payback_processing_hours_at_max_speed': routes['Output']['total_opportunity_cost'] / coins,
                           'output_track_payback_raw_input': routes['Output']['total_opportunity_cost'] / fixed_gain}
        char_gain = char * speed * (routes['Charcoal']['multiplier'] - 1) * prices['charcoal']
        pure_wood_profit = wood * speed * (charcoal_per_wood * routes['Charcoal']['multiplier'] * prices['charcoal'] - prices['wood'])
        burn_investment = routes['Speed']['total_opportunity_cost'] + routes['Charcoal']['total_opportunity_cost']
        result[kind] = {'native': native, 'routes': routes,
                        'stage_slots': stage_slots, 'wood_feedback_evenings': D(material_total['wood']) / evidence['OwnerFeedback']['WoodInOneEvening'],
                        'wood_supply_evenings': {str(q): D(material_total['wood']) / q for q in evidence['OwnerFeedback']['WoodSupplySensitivity']},
                        'total_coins': sum((r['coins'] for r in routes.values()), D(0)), 'total_materials': dict(material_total),
                        'total_material_sale_forgone': sum((r['material_sale_forgone'] for r in routes.values()), D(0)),
                        'baseline_wood_per_hour': wood, 'baseline_charcoal_per_hour': char,
                        'maximum_charcoal_per_hour': char * speed * routes['Charcoal']['multiplier'],
                        'charcoal_upgrade_extra_sale_per_hour_at_max_speed': char_gain,
                        'charcoal_track_payback_processing_hours_at_max_speed': routes['Charcoal']['total_opportunity_cost'] / char_gain,
                        'pure_wood_sale_margin_per_hour_at_max_speed': pure_wood_profit,
                        'speed_and_charcoal_payback_hours_from_pure_wood_margin': burn_investment / pure_wood_profit,
                        'outputs': outputs}
    # Native facts remain invariant; proposal price ratios and resale payback are diagnostics.
    small, large = result['furnace'], result['furnace.large']
    assert large['native']['SmeltSpeed'] == 5 * small['native']['SmeltSpeed']
    assert large['baseline_charcoal_per_hour'] == small['baseline_charcoal_per_hour']
    assert charcoal_per_wood == D('.75')
    assert charcoal_per_wood * evidence['SellPrices']['charcoal'] < evidence['SellPrices']['wood']
    assert charcoal_per_wood * small['routes']['Charcoal']['multiplier'] * evidence['SellPrices']['charcoal'] < evidence['WoodBuyPrice']
    for row in result.values():
        assert row['total_coins'] == sum((r['coins'] for r in row['routes'].values()), D(0))
    # Small-oven charcoal banks buy only speed and charcoal, leaving ore yield at baseline.
    banks = {}
    for count in (1, 4, 8):
        stages = {}
        for level_index in range(len(config['Facilities']['furnace']['Tracks']['Speed'])):
            materials = defaultdict(int)
            coins = D(0)
            for route in ('Speed', 'Charcoal'):
                for level in config['Facilities']['furnace']['Tracks'][route][:level_index + 1]:
                    coins += level['Coins'] * count
                    for m in level['Materials']:
                        materials[m['Shortname']] += m['Amount'] * count
            stages[str(level_index + 1)] = {'coins': coins, 'materials': dict(materials)}
        banks[str(count)] = stages
    small['charcoal_bank_investment_scenarios'] = banks
    large['total_coin_ratio_to_small'] = large['total_coins'] / small['total_coins']
    large['total_wood_ratio_to_small'] = D(large['total_materials']['wood']) / small['total_materials']['wood']
    recipe = evidence['GunpowderHandcraft']['Ingredients']
    sulfur = large['outputs']['sulfur.ore']['maximum_output_per_hour']
    charcoal_demand = sulfur * recipe['charcoal'] / recipe['sulfur']
    large['handcraft_charcoal_demand_if_all_sulfur_used'] = charcoal_demand
    large['own_charcoal_share_of_handcraft_demand'] = large['maximum_charcoal_per_hour'] / charcoal_demand
    return result

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--config', type=Path, default=BASE / 'FurnaceProgression.json')
    parser.add_argument('--evidence', type=Path, default=BASE / 'economy-evidence-2026-10-24.json')
    parser.add_argument('--output', type=Path)
    parser.add_argument('--cash-reference', action='store_true', help='Also print auxiliary sale-value payback comparisons')
    args = parser.parse_args()
    config, evidence = read(args.config), read(args.evidence)
    result = describe(config, evidence)
    report = {'status': 'offline curve arithmetic, minimum consolidated payment slots and supply scenarios; theoretical capacity, not measured player income', 'approval': evidence.get('Approval'), 'facilities': result}
    if args.output:
        args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2, default=str) + '\n')
    for kind, row in result.items():
        print(kind, 'coins=', row['total_coins'], 'materials=', row['total_materials'],
              'wood_feedback_evenings=', round(row['wood_feedback_evenings'], 2),
              'largest_consolidated_payment_slots=', max(p['slots'] for p in row['stage_slots']))
        if args.cash_reference:
            print('  auxiliary material_sale_forgone=', row['total_material_sale_forgone'],
                  'charcoal_payback_hours=', round(row['charcoal_track_payback_processing_hours_at_max_speed'], 2))
            for sn, data in row['outputs'].items():
                print(' ', sn, 'baseline_input/hour=', data['baseline_input_per_hour'],
                      'max_input/hour=', data['maximum_input_per_hour'], 'yield_upgrade_payback_raw=', round(data['output_track_payback_raw_input'], 2))
    print('PASS: resource-only costs, cumulative arithmetic, minimum ordinary-backpack slots, charcoal and auxiliary cash checks; not a live income measurement.')

if __name__ == '__main__':
    main()
