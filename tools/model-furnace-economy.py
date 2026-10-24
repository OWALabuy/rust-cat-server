#!/usr/bin/env python3
"""Offline B17 proposal model. Reads frozen evidence/config, never a live account or server."""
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
        raise ValueError('This is a disabled design proposal, not a deployment config')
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
        for route, levels in profile['Tracks'].items():
            prior = D(1)
            coins = D(0)
            mats = defaultdict(int)
            for level in levels:
                assert level['Multiplier'] > prior and level['Coins'] >= 0
                assert level['Coins'] == D(level['Coins']).quantize(D('.01'))
                names = set()
                for m in level['Materials']:
                    assert m['Shortname'] not in names and m['Amount'] > 0
                    names.add(m['Shortname'])
                    mats[m['Shortname']] += m['Amount']
                    material_total[m['Shortname']] += m['Amount']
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
                        'total_coins': sum((r['coins'] for r in routes.values()), D(0)), 'total_materials': dict(material_total),
                        'total_material_sale_forgone': sum((r['material_sale_forgone'] for r in routes.values()), D(0)),
                        'baseline_wood_per_hour': wood, 'baseline_charcoal_per_hour': char,
                        'maximum_charcoal_per_hour': char * speed * routes['Charcoal']['multiplier'],
                        'charcoal_upgrade_extra_sale_per_hour_at_max_speed': char_gain,
                        'charcoal_track_payback_processing_hours_at_max_speed': routes['Charcoal']['total_opportunity_cost'] / char_gain,
                        'pure_wood_sale_margin_per_hour_at_max_speed': pure_wood_profit,
                        'speed_and_charcoal_payback_hours_from_pure_wood_margin': burn_investment / pure_wood_profit,
                        'outputs': outputs}
    # Stable balance invariants: large ore processing is faster, not inherently more charcoal.
    small, large = result['furnace'], result['furnace.large']
    assert large['native']['SmeltSpeed'] == 5 * small['native']['SmeltSpeed']
    assert large['baseline_charcoal_per_hour'] == small['baseline_charcoal_per_hour']
    assert large['routes']['Speed']['coins'] < 5 * small['routes']['Speed']['coins']
    assert large['routes']['Output']['total_opportunity_cost'] < 5 * small['routes']['Output']['total_opportunity_cost']
    assert config['Facilities']['furnace']['Tracks']['Charcoal'] == config['Facilities']['furnace.large']['Tracks']['Charcoal']
    assert charcoal_per_wood == D('.75')
    assert charcoal_per_wood * evidence['SellPrices']['charcoal'] < evidence['SellPrices']['wood']
    assert charcoal_per_wood * small['routes']['Charcoal']['multiplier'] * evidence['SellPrices']['charcoal'] < evidence['WoodBuyPrice']
    for row in result.values():
        assert row['total_coins'] == sum((r['coins'] for r in row['routes'].values()), D(0))
        assert row['speed_and_charcoal_payback_hours_from_pure_wood_margin'] > 14 * 24
    return result

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--config', type=Path, default=BASE / 'FurnaceProgression.proposal.json')
    parser.add_argument('--evidence', type=Path, default=BASE / 'economy-evidence-2026-10-24.json')
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    config, evidence = read(args.config), read(args.evidence)
    result = describe(config, evidence)
    report = {'status': 'unapproved proposal, theoretical continuous capacity and marginal benefit only', 'facilities': result}
    if args.output:
        args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2, default=str) + '\n')
    for kind, row in result.items():
        print(kind, 'coins=', row['total_coins'], 'material_sale_forgone=', row['total_material_sale_forgone'],
              'charcoal_payback_hours=', round(row['charcoal_track_payback_processing_hours_at_max_speed'], 2),
              'pure_wood_full_investment_payback_hours=', round(row['speed_and_charcoal_payback_hours_from_pure_wood_margin'], 2))
        for sn, data in row['outputs'].items():
            print(' ', sn, 'baseline_input/hour=', data['baseline_input_per_hour'],
                  'max_input/hour=', data['maximum_input_per_hour'], 'yield_upgrade_payback_raw=', round(data['output_track_payback_raw_input'], 2))
    print('PASS: draft arithmetic, independent charcoal rates, same-capacity comparison and bounded pure-wood margin checks; not a live income measurement.')

if __name__ == '__main__':
    main()
