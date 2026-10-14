#!/usr/bin/env python3
"""Authoring integrity and approved-economy checks; no server is started."""
from copy import deepcopy
import contextlib
import csv
import io
import json
from pathlib import Path
import shutil
import tempfile
import unittest

import zao_pills_config as config


class ConfigurationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.sample = config.load_package(config.DEFAULT_DIRECTORY)

    def bad(self, mutate, expected):
        package = deepcopy(self.sample)
        mutate(package)
        with self.assertRaisesRegex(config.ConfigError, expected):
            config.validate(package)

    def test_sodium_single_grade_recipe_and_profiles(self):
        item = next(r for r in self.sample['items'] if r['item_id'] == 'sodium_nitrite')
        self.assertEqual(item['skin_id'], 9100000000000000036)
        self.assertEqual((item['native_shortname'], item['stack_limit']), ('radiationresisttea', 2000))
        self.assertNotIn('sodium_nitrite', {r['item_id'] for r in self.sample['drugs']})
        self.assertEqual({r['input_item_id']:r['amount'] for r in self.sample['recipe_inputs'] if r['recipe_id'] == 'sodium_nitrite'}, {'plant_base.q1':1,'mineral_powder':2})
        self.assertEqual({r['item_id'] for r in self.sample['respawn_profiles']}, {'sodium_nitrite', 'broken_glass'})
        self.bad(lambda p:p.pop('respawn_profiles'), 'requires exactly one profile')
        self.bad(lambda p:p['respawn_profiles'].append(dict(p['respawn_profiles'][0])), 'duplicate')
        self.bad(lambda p:p['respawn_profiles'][0].update(use_message_key='unknown'), 'unknown')
        self.bad(lambda p:next(r for r in p['recipe_inputs'] if r['recipe_id']=='sodium_nitrite' and r['input_item_id']=='plant_base.q1').update(input_item_id='plant_base.q4'), 'coarse plant base')
        self.bad(lambda p:next(r for r in p['recipes'] if r['recipe_id']=='sodium_nitrite').update(output_count=2), 'one pill')

    def test_glass_single_grade_cost_and_carrier(self):
        item = next(r for r in self.sample['items'] if r['item_id'] == 'broken_glass')
        self.assertEqual((item['display_name'], item['skin_id'], item['stack_limit']), ('碎玻璃', 9100000000000000037, 2000))
        self.assertEqual({r['input_item_id']:r['amount'] for r in self.sample['recipe_inputs'] if r['recipe_id']=='broken_glass'}, {'plant_base.q1':2,'mineral_powder':2})
        self.bad(lambda p:p['respawn_profiles'].pop(), 'requires exactly one profile')
        self.bad(lambda p:next(r for r in p['items'] if r['item_id']=='broken_glass').update(material_grade=1), 'single-grade')
        self.bad(lambda p:next(r for r in p['recipe_inputs'] if r['recipe_id']=='broken_glass' and r['input_item_id']=='plant_base.q1').update(input_item_id='plant_base.q4'), 'coarse plant base')

    def test_deterministic_export_and_exact_large_skin_identity(self):
        expected = config.encode(self.sample)
        self.assertEqual((config.DEFAULT_DIRECTORY / "ZaoPills.json").read_text(encoding="utf-8"), expected)
        self.assertEqual(config.encode(json.loads(expected)), expected)
        custom = [i for i in self.sample["items"] if i["identity_kind"] == "custom"]
        self.assertEqual(custom[0]["skin_id"], 9100000000000000001)
        self.assertEqual(len({(i["native_shortname"], i["skin_id"]) for i in custom}), len(custom))
        self.assertTrue(all(type(i["skin_id"]) is int for i in custom))

    def test_safe_authoring_defaults(self):
        self.assertFalse(self.sample["settings"]["enabled"])
        self.assertTrue(self.sample["settings"]["require_pve_plugins"])
        self.assertTrue(all(not r["enabled"] for t in ("material_sources", "organ_targets", "loot_container_rules", "pickup_reward_rules") for r in self.sample[t]))

    def test_all_twenty_eight_variants_and_tool_complete(self):
        drugs = {d["drug_id"] for d in self.sample["drugs"]}
        expected = {f"night_vision.q{q}" for q in range(1, 5)} | {f"deep_breath.q{q}" for q in (1, 3, 4)} | {f"blue_{size}.q{q}" for size in ("small", "mid", "large") for q in range(1, 5)} | {"blue_giant"} | {f"durability.q{q}" for q in range(1, 5)} | {f"sleep_bag.q{q}" for q in range(1, 5)}
        self.assertEqual(drugs, expected)
        outputs = {r["output_item_id"] for r in self.sample["recipes"]}
        self.assertEqual(outputs, (drugs - {"blue_giant"}) | {"cat_claw", "sodium_nitrite", "broken_glass"} | {f"huazi.q{q}" for q in range(1, 5)})
        self.assertTrue(all(r["output_count"] == 1 for r in self.sample["recipes"]))

    def test_menghan_approved_costs_and_full_cooldown_effect(self):
        drugs = {r['drug_id']:r for r in self.sample['drugs']}
        effects = {r['drug_id']:r for r in self.sample['drug_effects'] if r['effect_kind']=='sleep_bag_cooldown'}
        for q, duration, base, bio in ((1,3600,2,1),(2,7200,2,1),(3,14400,4,1),(4,43200,6,2)):
            item=f'sleep_bag.q{q}'
            self.assertEqual(drugs[item]['duration_seconds'],duration)
            self.assertEqual((effects[item]['numeric_value'],effects[item]['mode']),(1,'own_bags_and_beds'))
            self.assertEqual({r['input_item_id']:r['amount'] for r in self.sample['recipe_inputs'] if r['recipe_id']==item}, {f'plant_base.q{q}':base,'bio_concentrate':bio})
        self.bad(lambda c:next(r for r in c['drug_effects'] if r['drug_id']=='sleep_bag.q1').update(numeric_value=.5), 'full cooldown')
        self.bad(lambda c:next(r for r in c['items'] if r['item_id']=='sleep_bag.q1').update(native_shortname='blood'), 'menghan tea')
        self.bad(lambda c:next(r for r in c['drugs'] if r['drug_id']=='sleep_bag.q1').update(quality_rank=0), 'menghan tea')

    def test_durability_confirmed_costs_and_effects(self):
        drugs = {r['drug_id']: r for r in self.sample['drugs']}
        effects = {(r['drug_id'],r['effect_kind']): r for r in self.sample['drug_effects']}
        for q, reduction, duration, hqm in ((1,.5,3600,20),(2,.8,7200,50),(3,1,10800,100),(4,1,21600,200)):
            item=f'durability.q{q}'
            self.assertEqual(drugs[item]['duration_seconds'],duration)
            self.assertEqual(effects[item,'durability']['numeric_value'],reduction)
            costs={r['input_item_id']:r['amount'] for r in self.sample['recipe_inputs'] if r['recipe_id']==item}
            expected={f'plant_base.q{q}':2**q,'mineral_powder':2**q,'metal.refined':hqm}
            if q==4: expected['neural_catalyst']=1
            self.assertEqual(costs,expected)
        self.assertEqual(effects['durability.q4','durability_repair']['numeric_value'],.01)
        targets={r['native_shortname'] for r in self.sample['durability_targets']}
        self.assertTrue({'lmg.m249','hatchet','jackhammer','knife.combat','chainsaw','bow.hunting'} <= targets)
        self.assertTrue({'horse.shoes.basic','rocket.launcher','fishingrod.handmade'} .isdisjoint(targets))

    def test_durability_invalid_configuration_rejected(self):
        mutations=[
            lambda c:c.pop('durability_targets'),
            lambda c:c['durability_targets'].append(dict(c['durability_targets'][0])),
            lambda c:c['durability_targets'][0].update(reduce_wear=False,allow_repair=False),
            lambda c:c['durability_targets'][0].update(reduce_wear='true'),
            lambda c:next(r for r in c['drug_effects'] if r['effect_id']=='durability.q1.effect').update(numeric_value=1.1),
            lambda c:next(r for r in c['drug_effects'] if r['effect_id']=='durability.q4.repair').update(drug_id='durability.q1'),
            lambda c:next(r for r in c['drug_effects'] if r['effect_id']=='durability.q4.repair').update(numeric_value=0),
            lambda c:next(r for r in c['drug_effects'] if r['effect_id']=='durability.q4.effect').update(numeric_value=.9),
            lambda c:next(r for r in c['recipe_inputs'] if r['recipe_id']=='durability.q1' and r['input_item_id']=='plant_base.q1').update(input_item_id='plant_base.q4'),
        ]
        for mutate in mutations:
            package=deepcopy(self.sample); mutate(package)
            with self.assertRaises(config.ConfigError): config.validate(package)

    def test_huazi_values_recipes_and_formal_identity(self):
        profiles = {r["item_id"]: r for r in self.sample["smoking_profiles"]}
        items = {r["item_id"]: r for r in self.sample["items"]}
        ingredients = {}
        for r in self.sample["recipe_inputs"]:
            ingredients.setdefault(r["recipe_id"], {})[r["input_item_id"]] = r["amount"]
        for q, heal, cloth, base, bio in ((1,50,100,2,0),(2,200,500,4,2),(3,800,2000,6,4),(4,2500,5000,12,8)):
            item = f"huazi.q{q}"
            self.assertEqual(profiles[item], {"item_id":item,"heal_per_puff":heal,"puffs_per_item":8,"max_condition":100,"puff_interval_seconds":4,"dizziness_seconds":4})
            expected = {"cloth":cloth,f"plant_base.q{q}":base}
            if bio:
                expected["bio_concentrate"] = bio
            if q == 3:
                expected["ordinary_heart"] = 1
            if q == 4:
                expected.update(strong_heart=1,neural_catalyst=1)
            self.assertEqual(ingredients[item],expected)
            self.assertEqual(len(expected),q+1)
            self.assertEqual(items[item]["native_shortname"],"horse.shoes.basic")
            self.assertEqual(items[item]["stack_limit"],2000)
            self.assertEqual(items[item]["icon_key"],"")
            self.assertNotIn(item, {d["item_id"] for d in self.sample["drugs"]})
        self.assertEqual(items["neural_catalyst"]["stack_limit"],2000)
        self.assertEqual(items["neural_catalyst"]["material_grade"],0)
        self.assertEqual(items["cloth"]["identity_kind"],"vanilla")

    def test_invalid_smoking_profiles_and_grade_substitution_rejected(self):
        for field, value, expected in (("heal_per_puff",0,"positive native"),("max_condition",0,"positive native"),("puff_interval_seconds",-1,"positive native"),("dizziness_seconds",float("nan"),"finite number"),("max_condition",1e100,"native finite"),("max_condition",101,"native maximum 100"),("puffs_per_item",0,"positive integer"),("puffs_per_item",10001,"precision protection"),("max_condition",0.079,"per-puff cost"),("puffs_per_item",1.5,"exact integer"),("puffs_per_item",True,"exact integer")):
            with self.subTest(field=field,value=value):
                self.bad(lambda p:p["smoking_profiles"][0].update(**{field:value}),expected)
        self.bad(lambda p:p["smoking_profiles"].append(dict(p["smoking_profiles"][0])),"duplicate key")
        self.bad(lambda p:p["smoking_profiles"].pop(),"every huazi menu item")
        self.bad(lambda p:p.pop("smoking_profiles"),"every huazi menu item")
        self.bad(lambda p:p["smoking_profiles"][0].update(item_id="night_vision.q1"),"only confirmed huazi")
        row = next(n for n,r in enumerate(self.sample["recipe_inputs"]) if r["recipe_id"] == "huazi.q1" and r["input_item_id"] == "plant_base.q1")
        self.bad(lambda p:p["recipe_inputs"][row].update(input_item_id="plant_base.q4"),"matching plant-base grade")
        item = next(n for n,r in enumerate(self.sample["items"]) if r["item_id"] == "huazi.q1")
        self.bad(lambda p:p["items"][item].update(native_shortname="blood"),"basic-horseshoe")
        recipe = next(n for n,r in enumerate(self.sample["recipes"]) if r["recipe_id"] == "huazi.q1")
        self.bad(lambda p:p["recipes"][recipe].update(output_count=2),"one full cigarette")

    def test_smoking_native_condition_precision_boundaries(self):
        package = deepcopy(self.sample)
        package["smoking_profiles"][0].update(max_condition=100,puffs_per_item=10000)
        config.validate(package)
        package["smoking_profiles"][0].update(max_condition=.08,puffs_per_item=8)
        config.validate(package)
        package["smoking_profiles"][0].update(max_condition=.0799)
        with self.assertRaisesRegex(config.ConfigError,"precision protection"):
            config.validate(package)

    def test_pickup_guarantees_and_weights(self):
        rules = self.sample["pickup_reward_rules"]
        self.assertEqual(len(rules),4)
        self.assertEqual({r["target_prefab"] for r in rules},config.PICKUP_PREFABS)
        for pool, distribution, mean in (("catalyst.pickup.basic",{1:80,2:20},1.2),("catalyst.pickup.red",{1:50,2:40,3:10},1.6),("catalyst.pickup.advanced",{2:50,3:40,4:10},2.6)):
            entries=[r for r in self.sample["loot_pool_entries"] if r["pool_id"]==pool]
            self.assertEqual({r["amount"]:r["weight"] for r in entries},distribution)
            self.assertTrue(all(r["item_id"]=="neural_catalyst" for r in entries))
            self.assertAlmostEqual(sum(r["amount"]*r["weight"] for r in entries)/sum(r["weight"] for r in entries),mean)

    def test_invalid_pickup_bindings_rejected(self):
        self.bad(lambda p:p["pickup_reward_rules"][0].update(pool_id="missing"),"unknown reference")
        self.bad(lambda p:p["pickup_reward_rules"][0].update(pool_id="raw_elite"),"only contain neural")
        self.bad(lambda p:p["pickup_reward_rules"][0].update(target_prefab="assets/prefabs/tools/keycard/keycard_blue_pickup.entity.prefab"),"not an approved natural")
        self.bad(lambda p:p["pickup_reward_rules"].append(dict(p["pickup_reward_rules"][0],rule_id="duplicate")),"duplicate pickup")
        self.bad(lambda p:p["pickup_reward_rules"][0].update(enabled=1),"expected boolean")
        self.bad(lambda p:p.update(pickup_reward_rules=None),"expected array")
        self.bad(lambda p:p.update(smoking_profiles=None),"expected array")

    def test_independent_catalyst_crate_channel_preserves_old_rewards(self):
        package=deepcopy(self.sample)
        package["loot_container_rules"] = [r for r in package["loot_container_rules"] if not r["rule_id"].startswith("catalyst.")]
        old = next(r for r in package["loot_container_rules"] if r["rule_id"]=="military.crate")
        catalyst=dict(old,rule_id="catalyst.extra_test",pool_id="catalyst.crate",chance=.1,selection_mode="weighted_one")
        package["loot_container_rules"].append(catalyst)
        config.validate(package)
        package["loot_container_rules"].append(dict(catalyst,rule_id="duplicate.catalyst"))
        with self.assertRaisesRegex(config.ConfigError,"same reward channel"):
            config.validate(package)
        self.bad(lambda p:p["loot_container_rules"].append(dict(catalyst,location_kind="road")),"same reward channel")
        index = next(n for n,r in enumerate(self.sample["loot_container_rules"]) if r["rule_id"] == "catalyst.crate.military")
        self.bad(lambda p:p["loot_container_rules"][index].update(target_prefab="assets/bundled/prefabs/radtown/crate_normal_2.prefab"),"weighted pool")

    def test_confirmed_catalyst_crate_variants_and_chances(self):
        rules=[r for r in self.sample["loot_container_rules"] if r["rule_id"].startswith("catalyst.crate.")]
        self.assertEqual(len(rules),8)
        self.assertEqual({r["target_prefab"] for r in rules},config.CATALYST_CRATE_PREFABS)
        for rule in rules:
            expected=.1 if "military" in rule["rule_id"] else .25 if "elite" in rule["rule_id"] else .5
            self.assertEqual(rule["chance"],expected)
            self.assertEqual(rule["pool_id"],"catalyst.crate")
            self.assertFalse(rule["enabled"])

    def test_optional_new_tables_keep_legacy_schema_and_export_shape(self):
        package=deepcopy(self.sample)
        for table in config.OPTIONAL_TABLES:
            package.pop(table)
        package["items"]=[r for r in package["items"] if r["menu_family"] not in {"huazi", "sodium_nitrite", "broken_glass", "durability"}]
        package["recipes"]=[r for r in package["recipes"] if not r["output_item_id"].startswith(("huazi.", "durability.")) and r["output_item_id"] not in {"sodium_nitrite", "broken_glass"}]
        package["recipe_inputs"]=[r for r in package["recipe_inputs"] if not r["recipe_id"].startswith(("huazi.", "durability.")) and r["recipe_id"] not in {"sodium_nitrite", "broken_glass"}]
        package["drugs"]=[r for r in package["drugs"] if r["group_id"] != "durability"]
        package["drug_effects"]=[r for r in package["drug_effects"] if not r["drug_id"].startswith("durability.")]
        package["buff_ui_profiles"]=[r for r in package["buff_ui_profiles"] if r["profile_id"] != "durability"]
        package["buff_reminders"]=[r for r in package["buff_reminders"] if r["profile_id"] != "durability"]
        original=config.encode(package)
        config.validate(package)
        self.assertEqual(config.encode(package),original)
        with tempfile.TemporaryDirectory() as temp:
            directory=Path(temp)/"package"
            shutil.copytree(config.DEFAULT_DIRECTORY,directory)
            for table in config.OPTIONAL_TABLES:
                (directory/"tables"/f"{table}.csv").unlink()
            for table in ("items", "recipes", "recipe_inputs", "drugs", "drug_effects", "buff_ui_profiles", "buff_reminders"):
                path=directory/"tables"/f"{table}.csv"
                with path.open(encoding="utf-8",newline="") as stream:
                    fields=csv.DictReader(stream).fieldnames
                with path.open("w",encoding="utf-8",newline="") as stream:
                    writer=csv.DictWriter(stream,fields,lineterminator="\n")
                    writer.writeheader()
                    writer.writerows({k: int(v) if k in config.BOOL_FIELDS else v for k,v in row.items()} for row in package[table])
            loaded=config.load_package(directory)
            self.assertEqual(config.encode(loaded),original)
            self.assertTrue(config.OPTIONAL_TABLES.isdisjoint(loaded))

    def test_blue_cost_duration_and_health_are_approved(self):
        effects = {e["drug_id"]: e for e in self.sample["drug_effects"]}
        drugs = {d["drug_id"]: d for d in self.sample["drugs"]}
        inputs = {}
        for row in self.sample["recipe_inputs"]:
            inputs.setdefault(row["recipe_id"], {})[row["input_item_id"]] = row["amount"]
        for size, factor, hp, bio, heart in (("small", 1, 200, 1, None), ("mid", 2, 500, 2, "ordinary_heart"), ("large", 4, 1000, 4, "strong_heart")):
            for quality in range(1, 5):
                drug = f"blue_{size}.q{quality}"
                count = 2 * quality * factor
                expected = {f"plant_base.q{quality}": count, "mineral_powder": count, "bio_concentrate": bio}
                if heart:
                    expected[heart] = 1
                self.assertEqual(inputs[drug], expected)
                self.assertEqual(drugs[drug]["duration_seconds"], quality * 14400)
                self.assertEqual(effects[drug]["numeric_value"], hp)
                self.assertEqual(effects[drug]["mode"], "total")
        self.assertEqual(inputs["cat_claw"], {"metal.fragments": 25, "metal.refined": 1, "mineral_powder": 4})
        self.assertEqual(drugs["blue_giant"]["duration_seconds"], 86400)
        self.assertEqual(drugs["blue_giant"]["quality_rank"], 0)
        self.assertEqual(effects["blue_giant"]["numeric_value"], 10000)

    def test_night_and_breath_recipe_economy(self):
        drugs = {d["drug_id"]: d for d in self.sample["drugs"]}
        effects = {e["drug_id"]: e for e in self.sample["drug_effects"]}
        inputs = {}
        for r in self.sample["recipe_inputs"]:
            inputs.setdefault(r["recipe_id"], {})[r["input_item_id"]] = r["amount"]
        for q, duration in ((1, 600), (2, 1200), (3, 1800), (4, 3600)):
            expected = {f"plant_base.q{q}": 2*q, "mushroom": q}
            if q > 2:
                expected["bio_concentrate"] = q - 2
            self.assertEqual(inputs[f"night_vision.q{q}"], expected)
            self.assertEqual(drugs[f"night_vision.q{q}"]["duration_seconds"], duration)
            self.assertEqual(effects[f"night_vision.q{q}"]["mode"], "green_daylight" if q <= 2 else "daylight")
        for q, base, algae, duration in ((1, 2, 1, 600), (3, 4, 1, 1200), (4, 6, 2, 2400)):
            self.assertEqual(inputs[f"deep_breath.q{q}"], {f"plant_base.q{q}": base, "blue_algae": algae})
            self.assertEqual(drugs[f"deep_breath.q{q}"]["duration_seconds"], duration)
        self.assertEqual(1200/1, 2400/2)

    def test_source_quotas_preserve_material_economy(self):
        sources = self.sample["material_sources"]
        nodes = {}
        for r in sources:
            if r["event_kind"] == "node_stage":
                nodes.setdefault(r["target_key"], []).append(r)
        self.assertEqual(len(nodes), 10)
        for prefab, rows in nodes.items():
            self.assertEqual({r["progress_threshold"] for r in rows}, {.25, .5, .75, 1})
            self.assertEqual(sum(r["amount"] for r in rows), 8 if "/ore_hqm/" in prefab else 4)
        fish = {r["target_key"]: r["amount"] for r in sources if r["event_kind"] == "fish_gut"}
        self.assertEqual(fish, {"fish.anchovy":1,"fish.herring":1,"fish.sardine":1,"fish.troutsmall":2,"fish.yellowperch":2,"fish.salmon":3,"fish.catfish":3,"fish.orangeroughy":4,"fish.smallshark":4})
        algae = [r for r in sources if r["event_kind"] == "underwater_untie"]
        self.assertEqual(len(algae), 2)
        self.assertTrue(all(r["amount"] == 1 and r["chance"] == .5 for r in algae))

    def test_crops_quality_is_independent_of_gene_quantity(self):
        crops = self.sample["crop_biomes"]
        self.assertEqual(len(crops), 13)
        self.assertEqual([self.sample["settings"]["plant_base_amount"] + self.sample["settings"]["plant_h_gene_bonus"] * h for h in range(7)], list(range(2, 9)))
        for biome in ("green", "jungle", "desert", "snow"):
            self.assertTrue(any(c[f"{biome}_grade"] == 4 for c in crops))
        hemp = next(c for c in crops if c["crop_id"] == "cloth")
        self.assertEqual([hemp[f"{b}_grade"] for b in ("green", "desert", "snow", "jungle")], [3, 2, 1, 4])

    def test_loot_one_roll_and_fixed_raw_bundles(self):
        rules = {r["rule_id"]: r for r in self.sample["loot_container_rules"]}
        pools = {}
        for r in self.sample["loot_pool_entries"]:
            pools.setdefault(r["pool_id"], {})[r["item_id"]] = r
        crude = pools["crude_road"]
        self.assertEqual({k:r["weight"] for k,r in crude.items()}, {"night_vision.q1":50,"blue_small.q1":30,"deep_breath.q1":20})
        barrel = rules["road.barrel1"]
        self.assertEqual(barrel["selection_mode"], "weighted_one")
        self.assertAlmostEqual(barrel["chance"] * crude["night_vision.q1"]["weight"] / sum(r["weight"] for r in crude.values()), .01)
        self.assertEqual(rules["road.crate"]["chance"], .1)
        for key, chance, bio, powder in (("cardroom.crate", .5, 2, 4), ("military.crate", .75, 4, 8), ("elite.crate", 1, 8, 16)):
            r = rules[key]
            self.assertEqual((r["chance"], r["selection_mode"]), (chance, "bundle"))
            self.assertEqual({k:e["amount"] for k,e in pools[r["pool_id"]].items()}, {"bio_concentrate":bio,"mineral_powder":powder})

    def test_boss_drug_cannot_be_recipe_or_loot_output(self):
        self.bad(lambda p: p["recipes"].append({"recipe_id":"forbidden", "output_item_id":"blue_giant", "output_count":1}), "boss_only")
        self.bad(lambda p: p["loot_pool_entries"][0].update(item_id="blue_giant"), "not a confirmed")

    def test_duplicate_identifiers_bindings_and_ingredients_rejected(self):
        self.bad(lambda p: p["items"].append(deepcopy(p["items"][0])), "duplicate key")
        self.bad(lambda p: p["items"][1].update(skin_id=p["items"][0]["skin_id"]), "duplicate carrier")
        self.bad(lambda p: p["recipe_inputs"].append(deepcopy(p["recipe_inputs"][0])), "duplicate ingredient")

    def test_grade_substitution_or_missing_grade_rejected(self):
        self.bad(lambda p: p["recipe_inputs"][0].update(input_item_id="plant_base.q4"), "exactly match")
        self.bad(lambda p: p["recipe_inputs"].pop(0), "requires exactly one")

    def test_unknown_handler_mode_or_reference_rejected(self):
        self.bad(lambda p: p["material_sources"][0].update(event_kind="execute_code"), "unsupported handler")
        self.bad(lambda p: p["drug_effects"][0].update(mode="nvg"), "unsupported effect")
        self.bad(lambda p: p["recipe_inputs"][0].update(input_item_id="missing"), "unknown reference")

    def test_probability_and_nonfinite_values_rejected(self):
        self.bad(lambda p: p["material_sources"][0].update(chance=1.1), "expected 0..1")
        self.bad(lambda p: p["drug_effects"][0].update(numeric_value=float("nan")), "finite number")

    def test_reminders_and_context_placeholders_rejected(self):
        self.bad(lambda p: p["buff_reminders"][0].update(seconds_before_end=600), "earlier than")
        self.bad(lambda p: p["buff_reminders"][1].update(seconds_before_end=60), "duplicate reminder")
        self.bad(lambda p: p["messages"].update({"breath.warning60":"{max_health_after}"}), "unavailable in this context")
        self.bad(lambda p: p["messages"].update({"night.summary":"{remaining_seconds.__class__}"}), "unsupported placeholder")
        self.bad(lambda p: p["messages"].update({"life.cancel_body":"{current_health:.2f}"}), "unsupported placeholder")

    def test_unconfirmed_organ_target_and_livestock_guard_rejected(self):
        self.bad(lambda p: p["organ_targets"][0].update(target_prefab="assets/rust.ai/agents/crabs/crabs.prefab"), "excluded target")
        idx = next(i for i,r in enumerate(self.sample["organ_targets"]) if "/cow/" in r["target_prefab"])
        self.bad(lambda p: p["organ_targets"][idx].update(adult_only=False), "adult guard")
        self.bad(lambda p: p["organ_targets"][0].update(required_hits=6), "expected 3")

    def test_reward_overlaps_and_unapproved_material_routes_rejected(self):
        self.bad(lambda p: p["material_sources"].append(dict(p["material_sources"][0],rule_id="duplicate")), "overlapping reward")
        self.bad(lambda p: p["material_sources"].append(dict(p["material_sources"][0],rule_id="monument",monument_key="radtown")), "global/monument")
        self.bad(lambda p: p["loot_pool_entries"][0].update(item_id="plant_base.q4"), "not a confirmed")
        self.bad(lambda p: p["material_sources"][0].update(item_id="ordinary_heart"), "not the approved material")
        self.bad(lambda p: p["material_sources"][0].update(item_id="bio_concentrate"), "not the approved material")

    def test_ambiguous_effect_group_priority_rejected(self):
        self.bad(lambda p: p["drugs"][1].update(quality_rank=1), "ambiguous strength/quality")
        self.bad(lambda p: p["drug_effects"][0].update(effect_kind="max_health",mode="total"), "does not match drug group")

    def test_native_prefab_verification_does_not_accept_guess(self):
        with self.assertRaisesRegex(config.ConfigError, "not present in local manifest"):
            config.validate(self.sample, set())

    def test_json_boolean_and_empty_are_not_zero(self):
        self.bad(lambda p: p["items"][0].update(stack_limit=True), "exact integer")
        self.bad(lambda p: p["settings"].update(enabled=0), "expected boolean")
        self.bad(lambda p: p["material_sources"][0].update(enabled=1), "expected boolean")
        self.bad(lambda p: p["drugs"][0].update(duration_seconds=0), "positive integer")
        self.bad(lambda p: p["items"][0].update(skin_id=2**64), "UInt64")

    def test_csv_quotes_unicode_and_multiline_roundtrip(self):
        with tempfile.TemporaryDirectory() as temp:
            directory=Path(temp)
            (directory/"tables").mkdir()
            (directory/"tables/messages.csv").write_text('message_key,text\nexample,"中文,逗号与""引号""\n下一行"\n',encoding="utf-8")
            self.assertEqual(config.load_csv(directory,"messages"),[{"message_key":"example","text":'中文,逗号与"引号"\n下一行'}])

    def test_csv_scientific_skin_invalid_headers_and_boolean_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            directory=Path(temp)
            (directory/"tables").mkdir()
            path=directory/"tables/items.csv"
            header=",".join(config.SCHEMAS["items"].split())
            path.write_text(header+'\nid,中文,custom,blood,9.1e18,2000,0,,desc,\n',encoding="utf-8")
            with self.assertRaisesRegex(config.ConfigError,"items.csv:2: skin_id"):
                config.load_csv(directory,"items")
            path.write_text('unknown\nvalue\n',encoding="utf-8")
            with self.assertRaisesRegex(config.ConfigError,"header"):
                config.load_csv(directory,"items")

    def test_failed_export_preserves_previous_valid_file(self):
        with tempfile.TemporaryDirectory() as temp:
            directory=Path(temp)/"package"
            shutil.copytree(config.DEFAULT_DIRECTORY,directory)
            output=directory/"ZaoPills.json"
            original=output.read_bytes()
            settings=json.loads((directory/"settings.json").read_text())
            settings["plant_base_amount"]=0
            (directory/"settings.json").write_text(json.dumps(settings))
            with contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(config.main(["export","--directory",str(directory)]),1)
            self.assertEqual(output.read_bytes(),original)

    def test_cli_check_detects_stale_json(self):
        with tempfile.TemporaryDirectory() as temp:
            output=Path(temp)/"ZaoPills.json"
            output.write_text("{}")
            with contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(config.main(["check","--output",str(output)]),1)
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(config.main(["export","--output",str(output)]),0)
                self.assertEqual(config.main(["check","--output",str(output)]),0)

    def test_empty_cardroom_bounds_is_explicit_and_exports(self):
        self.assertEqual(self.sample["cardroom_bounds"], [])
        self.assertEqual(json.loads(config.encode(self.sample))["cardroom_bounds"], [])

    def test_cardroom_bounds_accept_signed_coordinates_and_seed(self):
        package = deepcopy(self.sample)
        package["cardroom_bounds"] = [{"room_id":"test_room","x":-100.5,"y":0.0,"z":200.5,"size_x":10.0,"size_y":5.0,"size_z":12.0,"world_seed":-(2**31),"world_size":4500}]
        config.validate(package)
        with tempfile.TemporaryDirectory() as temp:
            directory=Path(temp)
            (directory/"tables").mkdir()
            (directory/"tables/cardroom_bounds.csv").write_text('room_id,x,y,z,size_x,size_y,size_z,world_seed,world_size\ntest_room,-100.5,0,200.5,10,5,12,-2147483648,4500\n',encoding="utf-8")
            self.assertEqual(config.load_csv(directory,"cardroom_bounds"),package["cardroom_bounds"])

    def test_invalid_cardroom_bounds_are_rejected(self):
        base={"room_id":"test_room","x":0.0,"y":0.0,"z":0.0,"size_x":10.0,"size_y":5.0,"size_z":12.0,"world_seed":1,"world_size":4500}
        for key,value,expected in (("size_x",0.0,"positive finite size"),("size_y",-1.0,"positive finite size"),("x",float("inf"),"finite number"),("x",1e300,"native float"),("world_seed",2**31,"signed Int32"),("world_size",0,"positive Int32"),("world_size",1.5,"exact integer")):
            with self.subTest(key=key,value=value):
                self.bad(lambda p:p.update(cardroom_bounds=[dict(base,**{key:value})]),expected)
        self.bad(lambda p:p.update(cardroom_bounds=[base,dict(base,room_id="duplicate")]),"duplicate bounds")


if __name__ == "__main__":
    unittest.main(verbosity=2)
