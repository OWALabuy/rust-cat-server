#!/usr/bin/env python3
"""Authoring integrity and approved-economy checks; no server is started."""
from copy import deepcopy
import contextlib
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
        self.assertTrue(all(not r["enabled"] for t in ("material_sources", "organ_targets", "loot_container_rules") for r in self.sample[t]))

    def test_all_twenty_variants_and_tool_complete(self):
        drugs = {d["drug_id"] for d in self.sample["drugs"]}
        expected = {f"night_vision.q{q}" for q in range(1, 5)} | {f"deep_breath.q{q}" for q in (1, 3, 4)} | {f"blue_{size}.q{q}" for size in ("small", "mid", "large") for q in range(1, 5)} | {"blue_giant"}
        self.assertEqual(drugs, expected)
        outputs = {r["output_item_id"] for r in self.sample["recipes"]}
        self.assertEqual(outputs, (drugs - {"blue_giant"}) | {"cat_claw"})
        self.assertTrue(all(r["output_count"] == 1 for r in self.sample["recipes"]))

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
