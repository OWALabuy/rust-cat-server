#!/usr/bin/env python3
"""Validate the complete authoring package and atomically export ZaoPills JSON.

No runtime directory or player data is read or changed. CSV is the source of
truth; the generated example is deterministic and must not be edited by hand.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import os
from pathlib import Path
import re
import string
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_DIRECTORY = ROOT / "config-templates/zao-pills"
IDENTIFIER = re.compile(r"[a-z][a-z0-9_.-]*\Z")
INTEGER = re.compile(r"(?:0|[1-9][0-9]*)\Z")
SIGNED_INTEGER = re.compile(r"-?(?:0|[1-9][0-9]*)\Z")
KINDS = {"node_stage", "ground_collect", "corpse_harvest", "fish_gut", "underwater_untie"}
SOURCE_OUTPUTS = {"node_stage": "mineral_powder", "ground_collect": "mineral_powder", "corpse_harvest": "bio_concentrate", "fish_gut": "bio_concentrate", "underwater_untie": "blue_algae"}
PLACEHOLDERS = {"drug_name", "quality_name", "remaining_time", "remaining_seconds", "max_health_before", "max_health_after", "current_health", "health_after_cancel"}
# Header order is intentional; unknown fields fail instead of being discarded.
SCHEMAS = {
    "items": "item_id display_name identity_kind native_shortname skin_id stack_limit material_grade icon_key description_key menu_family",
    "drugs": "drug_id item_id group_id strength_rank quality_rank duration_seconds ui_profile_id source_policy",
    "drug_effects": "effect_id drug_id effect_kind numeric_value mode",
    "recipes": "recipe_id output_item_id output_count",
    "recipe_inputs": "recipe_id input_item_id amount",
    "buff_ui_profiles": "profile_id allow_cancel confirm_cancel cancel_title_key cancel_body_key summary_key",
    "buff_reminders": "reminder_id profile_id seconds_before_end message_key",
    "messages": "message_key text",
    "material_sources": "rule_id event_kind target_key monument_key item_id amount chance progress_threshold adult_only enabled",
    "crop_biomes": "crop_id green_grade jungle_grade desert_grade snow_grade",
    "organ_targets": "target_prefab heart_item_id required_hits adult_only enabled",
    "loot_container_rules": "rule_id target_prefab location_kind pool_id chance selection_mode enabled",
    "loot_pool_entries": "pool_id entry_id item_id amount weight",
    "cardroom_bounds": "room_id x y z size_x size_y size_z world_seed world_size",
    "smoking_profiles": "item_id heal_per_puff puffs_per_item max_condition puff_interval_seconds dizziness_seconds",
    "pickup_reward_rules": "rule_id target_prefab pool_id enabled",
    "respawn_profiles": "item_id use_message_key respawn_message_key",
    "durability_targets": "native_shortname reduce_wear allow_repair",
}
OPTIONAL_TABLES = {"smoking_profiles", "pickup_reward_rules", "respawn_profiles", "durability_targets"}
PICKUP_PREFABS = {
    "assets/prefabs/tools/keycard/keycard_red_pickup.entity.prefab",
    "assets/prefabs/resource/blueprint fragment/basicblueprintfragment_singlepickup.entity.prefab",
    "assets/prefabs/resource/blueprint fragment/basicblueprintfragment_pickup.entity.prefab",
    "assets/prefabs/resource/blueprint fragment/advancedblueprintfragment_pickup.entity.prefab",
}
CATALYST_CRATE_PREFABS = {
    'assets/bundled/prefabs/radtown/crate_elite.prefab',
    'assets/bundled/prefabs/radtown/crate_normal.prefab',
    'assets/bundled/prefabs/radtown/underwater_labs/crate_elite.prefab',
    'assets/bundled/prefabs/radtown/underwater_labs/crate_normal.prefab',
    'assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab',
    'assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_oilrig.prefab',
    'assets/prefabs/npc/m2bradley/bradley_crate.prefab',
    'assets/prefabs/npc/patrol helicopter/heli_crate.prefab',
}
INT_FIELDS = {"skin_id", "stack_limit", "material_grade", "strength_rank", "quality_rank", "duration_seconds", "output_count", "amount", "seconds_before_end", "green_grade", "jungle_grade", "desert_grade", "snow_grade", "required_hits", "weight", "world_seed", "world_size", "puffs_per_item"}
BOOL_FIELDS = {"allow_cancel", "confirm_cancel", "adult_only", "enabled", "reduce_wear", "allow_repair"}
FLOAT_FIELDS = {"numeric_value", "chance", "progress_threshold", "x", "y", "z", "size_x", "size_y", "size_z", "heal_per_puff", "max_condition", "puff_interval_seconds", "dizziness_seconds"}
OPTIONAL = {"icon_key", "description_key", "menu_family", "cancel_title_key", "cancel_body_key", "monument_key", "progress_threshold"}
SETTINGS = {
    "enabled": bool, "require_pve_plugins": bool,
    "plant_base_amount": int, "plant_h_gene_bonus": int,
    "tool_max_condition": int, "tool_hit_condition_cost": int,
    "organ_progress_seconds": int,
    "effect_tick_seconds": int, "effect_save_seconds": int,
}


class ConfigError(ValueError):
    pass


def fail(table: str, row: int | str, field: str, message: str):
    raise ConfigError(f"{table}.csv:{row}: {field}: {message}")


def load_csv(directory: Path, table: str) -> list[dict]:
    path = directory / "tables" / f"{table}.csv"
    try:
        stream = path.open(encoding="utf-8-sig", newline="")
    except OSError as error:
        raise ConfigError(f"{path}: {error}") from error
    with stream:
        reader = csv.DictReader(stream, strict=True)
        expected = SCHEMAS[table].split()
        if reader.fieldnames != expected:
            fail(table, 1, "header", f"expected {','.join(expected)}; got {reader.fieldnames}")
        result = []
        try:
            for source in reader:
                line = reader.line_num
                if None in source or any(value is None for value in source.values()):
                    fail(table, line, "row", "column count does not match header")
                row = {}
                for key, value in source.items():
                    if value != value.strip():
                        fail(table, line, key, "leading/trailing whitespace is not allowed")
                    if not value:
                        if key not in OPTIONAL:
                            fail(table, line, key, "required value is empty")
                        row[key] = None if key == "progress_threshold" else ""
                    elif key in INT_FIELDS:
                        if not (SIGNED_INTEGER if key == "world_seed" else INTEGER).fullmatch(value):
                            fail(table, line, key, "expected exact decimal integer; no exponent or float")
                        row[key] = int(value)
                        if key == "skin_id" and row[key] > 2**64 - 1:
                            fail(table, line, key, "outside UInt64 range")
                    elif key in BOOL_FIELDS:
                        if value not in {"0", "1"}:
                            fail(table, line, key, "boolean must be 0 or 1")
                        row[key] = value == "1"
                    elif key in FLOAT_FIELDS:
                        try:
                            number = float(value)
                        except ValueError:
                            fail(table, line, key, "expected finite number")
                        if not math.isfinite(number):
                            fail(table, line, key, "expected finite number")
                        row[key] = number
                    else:
                        row[key] = value
                result.append(row)
        except csv.Error as error:
            fail(table, reader.line_num, "row", str(error))
    return result


def validate(package: dict, manifest: set[str] | None = None,
             native_items: set[str] | None = None) -> None:
    """Validate references and economic boundaries, including disabled bindings."""
    if package.get("schema_version") != 1:
        raise ConfigError("schema_version: expected 1")
    settings = package.get("settings")
    if not isinstance(settings, dict) or set(settings) != set(SETTINGS):
        raise ConfigError(f"settings: expected exactly {sorted(SETTINGS)}")
    for key, kind in SETTINGS.items():
        if type(settings[key]) is not kind or (kind is int and not 0 < settings[key] <= 2**31 - 1):
            raise ConfigError(f"settings.{key}: expected {'positive integer' if kind is int else 'boolean'}")
    if settings["tool_hit_condition_cost"] > settings["tool_max_condition"]:
        raise ConfigError("settings.tool_hit_condition_cost: exceeds maximum condition")
    if type(package.get("messages")) is not dict:
        raise ConfigError("messages: expected object")
    expected_package = {"schema_version", "settings"} | set(SCHEMAS)
    required_package = expected_package - OPTIONAL_TABLES
    if not required_package <= set(package) or not set(package) <= expected_package:
        raise ConfigError(f"package: missing/unknown tables {set(package) ^ expected_package}")
    package = dict(package)
    for table in OPTIONAL_TABLES:
        package.setdefault(table, [])
    for table in SCHEMAS:
        if table == "messages":
            continue
        if not isinstance(package[table], list):
            raise ConfigError(f"{table}: expected array")
        for n, row in enumerate(package[table], 2):
            if not isinstance(row, dict) or set(row) != set(SCHEMAS[table].split()):
                fail(table, n, "row", "missing/unknown fields")
            for key, value in row.items():
                if key in INT_FIELDS and type(value) is not int:
                    fail(table, n, key, "expected exact integer")
                if key in INT_FIELDS and key != "skin_id" and not -(2**31) <= value <= 2**31 - 1:
                    fail(table, n, key, "must fit the native signed Int32 range")
                if key in BOOL_FIELDS and type(value) is not bool:
                    fail(table, n, key, "expected boolean")
                if key in FLOAT_FIELDS and value is not None and (type(value) not in (int, float) or not math.isfinite(value)):
                    fail(table, n, key, "expected finite number")
                if key not in INT_FIELDS | BOOL_FIELDS | FLOAT_FIELDS and not isinstance(value, str):
                    fail(table, n, key, "expected string")
                if value == "" and key not in OPTIONAL:
                    fail(table, n, key, "required value is empty")
                if value is None and key != "progress_threshold":
                    fail(table, n, key, "unexpected null")
    for key, template in package["messages"].items():
        if not IDENTIFIER.fullmatch(key) or not isinstance(template, str) or not template:
            fail("messages", key, "text", "invalid key or empty template")
        try:
            fields = list(string.Formatter().parse(template))
        except ValueError as error:
            fail("messages", key, "text", str(error))
        for _, field, spec, conversion in fields:
            if field is not None and (field not in PLACEHOLDERS or spec or conversion):
                fail("messages", key, "text", f"unsupported placeholder/format {field!r}")

    def indexed(table, key):
        rows = package.get(table)
        if not isinstance(rows, list):
            raise ConfigError(f"{table}: expected array")
        seen = {}
        for n, row in enumerate(rows, 2):
            if set(row) != set(SCHEMAS[table].split()):
                fail(table, n, "row", "missing/unknown fields")
            value = row[key]
            if not value or value in seen:
                fail(table, n, key, f"empty or duplicate key {value!r}")
            if key not in {"target_prefab"} and not IDENTIFIER.fullmatch(value):
                fail(table, n, key, f"invalid stable ID {value!r}")
            seen[value] = row
        return seen

    def reference(table, n, row, field, target, optional=False):
        value = row[field]
        if optional and not value:
            return
        if value not in target:
            fail(table, n, field, f"unknown reference {value!r}")

    def positive(table, n, row, field):
        if type(row[field]) is not int or row[field] <= 0:
            fail(table, n, field, "expected positive integer")

    def message_context(table, n, key, allowed):
        if not key:
            return
        template = package["messages"][key]
        used = {field for _, field, _, _ in string.Formatter().parse(template) if field is not None}
        unsupported = used - allowed
        if unsupported:
            fail(table, n, key, f"placeholder unavailable in this context: {sorted(unsupported)}")

    def prefab(table, n, value, field):
        if not isinstance(value, str) or not value.startswith("assets/") or not value.endswith(".prefab") or value != value.lower():
            fail(table, n, field, "expected complete lowercase prefab path")
        if manifest is not None and value not in manifest:
            fail(table, n, field, f"not present in local manifest: {value}")

    items = indexed("items", "item_id")
    bindings = set()
    for n, row in enumerate(items.values(), 2):
        if row["identity_kind"] not in {"vanilla", "custom"}:
            fail("items", n, "identity_kind", "expected vanilla/custom")
        positive("items", n, row, "stack_limit")
        if row["material_grade"] not in range(5):
            fail("items", n, "material_grade", "expected 0..4")
        if native_items is not None and row["native_shortname"] not in native_items:
            fail("items", n, "native_shortname", f"not present in local item definitions: {row['native_shortname']}")
        if row["identity_kind"] == "vanilla" and row["skin_id"] != 0:
            fail("items", n, "skin_id", "vanilla recipe input must use skin 0")
        if row["identity_kind"] == "custom":
            if type(row["skin_id"]) is not int or not 0 < row["skin_id"] <= 2**64 - 1:
                fail("items", n, "skin_id", "dedicated exact UInt64 identity is required")
            binding = row["native_shortname"], row["skin_id"]
            if binding in bindings:
                fail("items", n, "skin_id", f"duplicate carrier/skin binding {binding}")
            bindings.add(binding)
            reference("items", n, row, "description_key", package["messages"])
            message_context("items", n, row["description_key"], set())

    profiles = indexed("buff_ui_profiles", "profile_id")
    for n, row in enumerate(profiles.values(), 2):
        for field in ("summary_key", "cancel_title_key", "cancel_body_key"):
            reference("buff_ui_profiles", n, row, field, package["messages"], field != "summary_key")
        if row["confirm_cancel"] and (not row["allow_cancel"] or not row["cancel_title_key"] or not row["cancel_body_key"]):
            fail("buff_ui_profiles", n, "confirm_cancel", "confirmation requires cancellation and both text keys")
        common = {"drug_name", "quality_name", "remaining_time", "remaining_seconds"}
        message_context("buff_ui_profiles", n, row["summary_key"], common)
        for field in ("cancel_title_key", "cancel_body_key"):
            message_context("buff_ui_profiles", n, row[field], PLACEHOLDERS)

    drugs = indexed("drugs", "drug_id")
    drug_items = set()
    drug_priorities = set()
    for n, row in enumerate(drugs.values(), 2):
        reference("drugs", n, row, "item_id", items)
        reference("drugs", n, row, "ui_profile_id", profiles)
        positive("drugs", n, row, "duration_seconds")
        positive("drugs", n, row, "strength_rank")
        if row["group_id"] not in {"night_vision", "deep_breath", "life_boost", "durability", "sleep_bag"}:
            fail("drugs", n, "group_id", "unsupported effect group")
        if row["quality_rank"] not in range(5):
            fail("drugs", n, "quality_rank", "expected 0..4")
        if row["source_policy"] not in {"normal", "boss_only"}:
            fail("drugs", n, "source_policy", "expected normal/boss_only")
        if row["item_id"] in drug_items or items[row["item_id"]]["identity_kind"] != "custom":
            fail("drugs", n, "item_id", "each drug requires a unique custom item")
        drug_items.add(row["item_id"])
        priority = row["group_id"], row["strength_rank"], row["quality_rank"]
        if priority in drug_priorities:
            fail("drugs", n, "quality_rank", "ambiguous strength/quality priority within group")
        drug_priorities.add(priority)
        if not items[row["item_id"]]["menu_family"]:
            fail("items", row["item_id"], "menu_family", "drug needs a crafting menu family")

    smokers = indexed("smoking_profiles", "item_id")
    for n, row in enumerate(smokers.values(), 2):
        reference("smoking_profiles", n, row, "item_id", items)
        item = items[row["item_id"]]
        if row["item_id"] not in {f"huazi.q{q}" for q in range(1, 5)}:
            fail("smoking_profiles", n, "item_id", "only confirmed huazi qualities are supported")
        if row["item_id"] in drug_items or item["identity_kind"] != "custom" or item["native_shortname"] != "horse.shoes.basic" or item["menu_family"] != "huazi":
            fail("smoking_profiles", n, "item_id", "requires independent custom basic-horseshoe in huazi menu")
        positive("smoking_profiles", n, row, "puffs_per_item")
        if row["puffs_per_item"] > 10000:
            fail("smoking_profiles", n, "puffs_per_item", "native condition precision protection: maximum 10000 puffs")
        for field in ("heal_per_puff", "max_condition", "puff_interval_seconds", "dizziness_seconds"):
            if not 0 < row[field] <= 3.4028234663852886e38:
                fail("smoking_profiles", n, field, "expected positive native finite float")
        if row["max_condition"] > 100:
            fail("smoking_profiles", n, "max_condition", "exceeds the basic horseshoe native maximum 100")
        if row["max_condition"] / row["puffs_per_item"] < 0.01:
            fail("smoking_profiles", n, "max_condition", "native condition precision protection: per-puff cost must be at least 0.01")

    if set(smokers) != {item_id for item_id, row in items.items() if row["menu_family"] == "huazi"}:
        raise ConfigError("smoking_profiles: every huazi menu item requires exactly one smoking profile")

    respawns = indexed("respawn_profiles", "item_id")
    for n, row in enumerate(respawns.values(), 2):
        item = row["item_id"]
        reference("respawn_profiles", n, row, "item_id", items)
        if item not in {"sodium_nitrite", "broken_glass"} or items[item]["identity_kind"] != "custom" or items[item]["native_shortname"] != "radiationresisttea" or items[item]["menu_family"] != item or items[item]["material_grade"] != 0 or item in drug_items:
            fail("respawn_profiles", n, "item_id", "requires independent single-grade respawn medicine tea")
        for field in ("use_message_key", "respawn_message_key"):
            reference("respawn_profiles", n, row, field, package["messages"])
            message_context("respawn_profiles", n, row[field], set())
    if set(respawns) != {item for item, row in items.items() if row["menu_family"] in {"sodium_nitrite", "broken_glass"}}:
        raise ConfigError("respawn_profiles: every respawn medicine item requires exactly one profile")

    effects = indexed("drug_effects", "effect_id")
    effect_pairs = set()
    supported = {("night_vision", "green_daylight"), ("night_vision", "daylight"), ("underwater_breathing", "free"), ("max_health", "total"), ("durability", "reduce_wear"), ("durability_repair", "current_max_fraction_per_5s"), ("sleep_bag_cooldown", "own_bags_and_beds")}
    for n, row in enumerate(effects.values(), 2):
        reference("drug_effects", n, row, "drug_id", drugs)
        if (row["effect_kind"], row["mode"]) not in supported:
            fail("drug_effects", n, "effect_kind", "unsupported effect/mode")
        expected_group = {"night_vision":"night_vision", "underwater_breathing":"deep_breath", "max_health":"life_boost", "durability":"durability", "durability_repair":"durability", "sleep_bag_cooldown":"sleep_bag"}[row["effect_kind"]]
        if drugs[row["drug_id"]]["group_id"] != expected_group:
            fail("drug_effects", n, "effect_kind", "effect kind does not match drug group")
        if not isinstance(row["numeric_value"], (int, float)) or not math.isfinite(row["numeric_value"]) or row["numeric_value"] <= 0:
            fail("drug_effects", n, "numeric_value", "expected positive finite number")
        if row["effect_kind"] == "sleep_bag_cooldown" and row["numeric_value"] != 1:
            fail("drug_effects", n, "numeric_value", "sleep bag effect requires full cooldown removal")
        pair = row["drug_id"], row["effect_kind"]
        if pair in effect_pairs:
            fail("drug_effects", n, "effect_kind", "duplicate effect for drug")
        effect_pairs.add(pair)
    if {row["drug_id"] for row in effects.values()} != set(drugs):
        raise ConfigError("drug_effects: every drug must have an effect")
    for drug in drugs.values():
        if drug["group_id"] != "sleep_bag":
            continue
        item = items[drug["item_id"]]
        quality = drug["quality_rank"]
        if quality not in range(1, 5) or drug["strength_rank"] != 1 or drug["item_id"] != f"sleep_bag.q{quality}" or item["native_shortname"] != "radiationresisttea" or item["menu_family"] != "sleep_bag":
            fail("drugs", drug["drug_id"], "sleep_bag", "requires independent quality 1..4 menghan tea")
    if {key for key, item in items.items() if item["menu_family"] == "sleep_bag"} != {drug["item_id"] for drug in drugs.values() if drug["group_id"] == "sleep_bag"}:
        raise ConfigError("drugs: every menghan item requires a matching sleep_bag effect")
    group_effects = {}
    for effect in effects.values():
        group = drugs[effect["drug_id"]]["group_id"]
        group_effects.setdefault(group, set()).add(effect["effect_kind"])
    if any(len(kinds) != 1 for group, kinds in group_effects.items() if group != "durability"):
        raise ConfigError("drug_effects: one effect group cannot mix different current effect kinds")
    targets = indexed("durability_targets", "native_shortname")
    for n, row in enumerate(targets.values(), 2):
        if native_items is not None and row["native_shortname"] not in native_items:
            fail("durability_targets", n, "native_shortname", "unknown native shortname")
        if not row["reduce_wear"] and not row["allow_repair"]:
            fail("durability_targets", n, "flags", "at least one capability required")
    for n, drug in enumerate(drugs.values(), 2):
        if drug["group_id"] != "durability":
            continue
        item = items[drug["item_id"]]
        quality = drug["quality_rank"]
        if not targets or quality not in range(1, 5) or drug["strength_rank"] != 1 or drug["item_id"] != f"durability.q{quality}" or item["native_shortname"] != "radiationresisttea" or item["menu_family"] != "durability":
            fail("drugs", n, "durability", "requires four-grade custom tea and nonempty whitelist")
        linked = {e["effect_kind"]: e for e in effects.values() if e["drug_id"] == drug["drug_id"]}
        reduction = linked.get("durability")
        repair = linked.get("durability_repair")
        if reduction is None or reduction["numeric_value"] > 1:
            fail("drug_effects", n, "durability", "wear reduction fraction must be (0,1]")
        if repair and (quality != 4 or repair["numeric_value"] > 1 or reduction["numeric_value"] != 1):
            fail("drug_effects", n, "repair", "only pure zero-wear drug may repair with fraction (0,1]")
    for n, profile in enumerate(profiles.values(), 2):
        linked = {d["drug_id"] for d in drugs.values() if d["ui_profile_id"] == profile["profile_id"]}
        has_health = all(any(e["drug_id"] == drug and e["effect_kind"] == "max_health" for e in effects.values()) for drug in linked)
        allowed = PLACEHOLDERS if has_health and linked else {"drug_name", "quality_name", "remaining_time", "remaining_seconds"}
        for field in ("cancel_title_key", "cancel_body_key"):
            message_context("buff_ui_profiles", n, profile[field], allowed)

    recipes = indexed("recipes", "recipe_id")
    outputs = set()
    boss_items = {row["item_id"] for row in drugs.values() if row["source_policy"] == "boss_only"}
    for n, row in enumerate(recipes.values(), 2):
        reference("recipes", n, row, "output_item_id", items)
        positive("recipes", n, row, "output_count")
        if row["output_item_id"] in boss_items:
            fail("recipes", n, "output_item_id", "boss_only items cannot be crafted")
        if row["output_item_id"] in outputs:
            fail("recipes", n, "output_item_id", "duplicate output recipe")
        outputs.add(row["output_item_id"])
    seen = set()
    for n, row in enumerate(package["recipe_inputs"], 2):
        reference("recipe_inputs", n, row, "recipe_id", recipes)
        reference("recipe_inputs", n, row, "input_item_id", items)
        positive("recipe_inputs", n, row, "amount")
        pair = row["recipe_id"], row["input_item_id"]
        if pair in seen:
            fail("recipe_inputs", n, "input_item_id", "duplicate ingredient in recipe")
        seen.add(pair)
        output = recipes[row["recipe_id"]]["output_item_id"]
        drug = next((d for d in drugs.values() if d["item_id"] == output), None)
        grade = items[row["input_item_id"]]["material_grade"]
        if drug and grade and grade != drug["quality_rank"]:
            fail("recipe_inputs", n, "input_item_id", "plant-base grade must exactly match drug quality")
    if {row["recipe_id"] for row in package["recipe_inputs"]} != set(recipes):
        raise ConfigError("recipe_inputs: every recipe requires ingredients")
    missing = {d["item_id"] for d in drugs.values() if d["source_policy"] == "normal"} - outputs
    if missing:
        raise ConfigError(f"recipes: normal drugs missing recipes {sorted(missing)}")
    for drug in drugs.values():
        if drug["source_policy"] == "normal":
            rid = next(r["recipe_id"] for r in recipes.values() if r["output_item_id"] == drug["item_id"])
            base = [items[r["input_item_id"]]["material_grade"] for r in package["recipe_inputs"] if r["recipe_id"] == rid and items[r["input_item_id"]]["material_grade"]]
            if base != [drug["quality_rank"]]:
                raise ConfigError(f"recipe_inputs: {rid}: requires exactly one matching plant-base grade")

    for item_id in smokers:
        recipe = next((r for r in recipes.values() if r["output_item_id"] == item_id), None)
        if recipe is None:
            fail("smoking_profiles", item_id, "item_id", "smoking item requires a recipe")
        if recipe["output_count"] != 1:
            fail("recipes", recipe["recipe_id"], "output_count", "smoking recipe must produce one full cigarette")
        base_grades = [items[r["input_item_id"]]["material_grade"] for r in package["recipe_inputs"] if r["recipe_id"] == recipe["recipe_id"] and items[r["input_item_id"]]["material_grade"]]
        if base_grades != [int(item_id[-1])]:
            fail("recipe_inputs", recipe["recipe_id"], "input_item_id", "requires exactly one matching plant-base grade for smoking quality")

    for item_id in respawns:
        recipe = next((r for r in recipes.values() if r["output_item_id"] == item_id), None)
        if recipe is None or recipe["output_count"] != 1:
            fail("respawn_profiles", item_id, "recipe", "requires a recipe producing one pill")
        inputs = {r["input_item_id"] for r in package["recipe_inputs"] if r["recipe_id"] == recipe["recipe_id"]}
        if inputs != {"plant_base.q1", "mineral_powder"}:
            fail("respawn_profiles", item_id, "recipe", "requires only coarse plant base and mineral powder")

    reminders = indexed("buff_reminders", "reminder_id")
    thresholds = set()
    for n, row in enumerate(reminders.values(), 2):
        reference("buff_reminders", n, row, "profile_id", profiles)
        reference("buff_reminders", n, row, "message_key", package["messages"])
        message_context("buff_reminders", n, row["message_key"], {"drug_name", "quality_name", "remaining_time", "remaining_seconds"})
        positive("buff_reminders", n, row, "seconds_before_end")
        pair = row["profile_id"], row["seconds_before_end"]
        if pair in thresholds:
            fail("buff_reminders", n, "seconds_before_end", "duplicate reminder threshold")
        thresholds.add(pair)
        durations = [d["duration_seconds"] for d in drugs.values() if d["ui_profile_id"] == row["profile_id"]]
        if not durations or row["seconds_before_end"] >= min(durations):
            fail("buff_reminders", n, "seconds_before_end", "must be earlier than every associated duration")

    crops = indexed("crop_biomes", "crop_id")
    for n, row in enumerate(crops.values(), 2):
        for field in ("green_grade", "jungle_grade", "desert_grade", "snow_grade"):
            if row[field] not in range(1, 5):
                fail("crop_biomes", n, field, "expected grade 1..4")
        if native_items is not None and row["crop_id"] not in native_items:
            fail("crop_biomes", n, "crop_id", "must be native harvest product shortname")

    sources = indexed("material_sources", "rule_id")
    source_bindings = set()
    for n, row in enumerate(sources.values(), 2):
        if row["event_kind"] not in KINDS:
            fail("material_sources", n, "event_kind", "unsupported handler")
        reference("material_sources", n, row, "item_id", items)
        if row["item_id"] != SOURCE_OUTPUTS[row["event_kind"]]:
            fail("material_sources", n, "item_id", "not the approved material for this behavior")
        positive("material_sources", n, row, "amount")
        if not 0 <= row["chance"] <= 1:
            fail("material_sources", n, "chance", "expected 0..1")
        if row["event_kind"] == "fish_gut":
            if row["target_key"] not in {"fish.anchovy", "fish.herring", "fish.sardine", "fish.troutsmall", "fish.yellowperch", "fish.salmon", "fish.catfish", "fish.orangeroughy", "fish.smallshark"}:
                fail("material_sources", n, "target_key", "unsupported guttable whole fish")
            if native_items is not None and row["target_key"] not in native_items:
                fail("material_sources", n, "target_key", "unknown fish shortname")
        else:
            prefab("material_sources", n, row["target_key"], "target_key")
        threshold = row["progress_threshold"]
        if row["event_kind"] == "node_stage":
            if threshold not in (0.25, 0.5, 0.75, 1.0):
                fail("material_sources", n, "progress_threshold", "expected one of 0.25,0.5,0.75,1")
        elif threshold is not None:
            fail("material_sources", n, "progress_threshold", "must be empty outside node_stage")
        pair = row["event_kind"], row["target_key"], row["monument_key"], threshold
        if pair in source_bindings:
            fail("material_sources", n, "target_key", "overlapping reward binding")
        source_bindings.add(pair)
        if items[row["item_id"]]["material_grade"]:
            fail("material_sources", n, "item_id", "plant base is exclusively plant harvest output")
        if row["item_id"] in boss_items or row["item_id"] in {"ordinary_heart", "strong_heart"}:
            fail("material_sources", n, "item_id", "boss drug/hearts cannot be generic rewards")
    for event, target, monument, threshold in source_bindings:
        if monument and any(e == event and t == target and not m and h == threshold for e, t, m, h in source_bindings):
            raise ConfigError(f"material_sources: overlapping global/monument binding for {target}")

    targets = indexed("organ_targets", "target_prefab")
    for n, row in enumerate(targets.values(), 2):
        prefab("organ_targets", n, row["target_prefab"], "target_prefab")
        reference("organ_targets", n, row, "heart_item_id", items)
        if row["heart_item_id"] not in {"ordinary_heart", "strong_heart"}:
            fail("organ_targets", n, "heart_item_id", "expected confirmed heart class")
        expected = 3 if row["heart_item_id"] == "ordinary_heart" else 6
        if row["required_hits"] != expected:
            fail("organ_targets", n, "required_hits", f"expected {expected} for this heart class")
        if any(x in row["target_prefab"] for x in ("/calf/", "/lamb", "/crabs/", "/jellyfish/", "peacekeeper", "bandit_guard", "corpse", "ragdoll")):
            fail("organ_targets", n, "target_prefab", "excluded target")
        if any(x in row["target_prefab"] for x in ("/cow/", "/bull/", "/sheep/")) and not row["adult_only"]:
            fail("organ_targets", n, "adult_only", "livestock requires adult guard")

    pools = {}
    entry_ids = set()
    for n, row in enumerate(package["loot_pool_entries"], 2):
        reference("loot_pool_entries", n, row, "item_id", items)
        positive("loot_pool_entries", n, row, "amount")
        positive("loot_pool_entries", n, row, "weight")
        if not IDENTIFIER.fullmatch(row["pool_id"]) or not IDENTIFIER.fullmatch(row["entry_id"]):
            fail("loot_pool_entries", n, "entry_id", "invalid ID")
        if row["entry_id"] in entry_ids:
            fail("loot_pool_entries", n, "entry_id", "duplicate pool entry")
        entry_ids.add(row["entry_id"])
        if row["item_id"] in boss_items or items[row["item_id"]]["material_grade"] or row["item_id"] in {"ordinary_heart", "strong_heart", "blue_algae"}:
            fail("loot_pool_entries", n, "item_id", "not a confirmed loot-container reward")
        pools.setdefault(row["pool_id"], []).append(row)
    rules = indexed("loot_container_rules", "rule_id")
    loot_bindings = []
    for n, row in enumerate(rules.values(), 2):
        prefab("loot_container_rules", n, row["target_prefab"], "target_prefab")
        reference("loot_container_rules", n, row, "pool_id", pools)
        if not 0 <= row["chance"] <= 1:
            fail("loot_container_rules", n, "chance", "expected 0..1")
        if row["location_kind"] not in {"road", "cardroom", "any"}:
            fail("loot_container_rules", n, "location_kind", "expected road/cardroom/any")
        if row["selection_mode"] not in {"weighted_one", "bundle"}:
            fail("loot_container_rules", n, "selection_mode", "expected weighted_one/bundle")
        entries = pools[row["pool_id"]]
        reward_items = {e["item_id"] for e in entries}
        for other in loot_bindings:
            locations_overlap = row["location_kind"] == other["location_kind"] or "any" in {row["location_kind"], other["location_kind"]}
            other_items = {e["item_id"] for e in pools[other["pool_id"]]}
            if row["target_prefab"] == other["target_prefab"] and locations_overlap and reward_items & other_items:
                fail("loot_container_rules", n, "target_prefab", "overlapping loot binding for the same reward channel")
        loot_bindings.append(row)
        finished = [p for p in entries if p["item_id"] in drug_items]
        if finished and (row["location_kind"] != "road" or row["selection_mode"] != "weighted_one"):
            fail("loot_container_rules", n, "pool_id", "finished drugs only in roadside weighted pool")
        if finished and any(next(d for d in drugs.values() if d["item_id"] == p["item_id"])["quality_rank"] != 1 for p in finished):
            fail("loot_container_rules", n, "pool_id", "roadside finished drugs must be crude")
        if row["selection_mode"] == "bundle" and finished:
            fail("loot_container_rules", n, "selection_mode", "raw bundle cannot contain finished drugs")
        if row["selection_mode"] == "bundle" and any(e["item_id"] not in {"bio_concentrate", "mineral_powder"} for e in entries):
            fail("loot_container_rules", n, "pool_id", "first-version raw bundle only includes bio and powder")
        if row["selection_mode"] == "weighted_one":
            roadside = row["location_kind"] == "road" and reward_items <= {"night_vision.q1", "blue_small.q1", "deep_breath.q1"}
            catalyst = row["location_kind"] == "any" and row["target_prefab"] in CATALYST_CRATE_PREFABS and reward_items == {"neural_catalyst"}
            if not roadside and not catalyst:
                fail("loot_container_rules", n, "pool_id", "weighted pool requires roadside entry drugs or an independent catalyst channel")

    pickups = indexed("pickup_reward_rules", "rule_id")
    pickup_bindings = set()
    for n, row in enumerate(pickups.values(), 2):
        prefab("pickup_reward_rules", n, row["target_prefab"], "target_prefab")
        if row["target_prefab"] not in PICKUP_PREFABS:
            fail("pickup_reward_rules", n, "target_prefab", "not an approved natural redcard/fragment pickup")
        if row["target_prefab"] in pickup_bindings:
            fail("pickup_reward_rules", n, "target_prefab", "duplicate pickup reward binding")
        pickup_bindings.add(row["target_prefab"])
        reference("pickup_reward_rules", n, row, "pool_id", pools)
        if any(e["item_id"] != "neural_catalyst" for e in pools[row["pool_id"]]):
            fail("pickup_reward_rules", n, "pool_id", "pickup rewards must only contain neural catalyst")

    rooms = indexed("cardroom_bounds", "room_id")
    room_bindings = set()
    for n, row in enumerate(rooms.values(), 2):
        if not -(2**31) <= row["world_seed"] <= 2**31 - 1:
            fail("cardroom_bounds", n, "world_seed", "must fit the native signed Int32 seed")
        if not 0 < row["world_size"] <= 2**31 - 1:
            fail("cardroom_bounds", n, "world_size", "expected positive Int32 world size")
        for axis in ("x", "y", "z"):
            size = row[f"size_{axis}"]
            if size <= 0:
                fail("cardroom_bounds", n, f"size_{axis}", "expected positive finite size")
            if abs(row[axis]) + size/2 > 3.4028234663852886e38:
                fail("cardroom_bounds", n, axis, "bounds exceed native float coordinate range")
        binding = tuple(row[k] for k in ("world_seed", "world_size", "x", "y", "z", "size_x", "size_y", "size_z"))
        if binding in room_bindings:
            fail("cardroom_bounds", n, "room_id", "duplicate bounds for the same map")
        room_bindings.add(binding)


def load_package(directory: Path, verify_local: bool = True) -> dict:
    def unique_settings(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ConfigError(f"settings.json: duplicate setting {key!r}")
            result[key] = value
        return result
    try:
        settings = json.loads((directory / "settings.json").read_text(encoding="utf-8"), object_pairs_hook=unique_settings)
    except (OSError, ValueError) as error:
        raise ConfigError(f"settings.json: {error}") from error
    package = {"schema_version": 1, "settings": settings}
    for table in SCHEMAS:
        if table in OPTIONAL_TABLES and not (directory / "tables" / f"{table}.csv").exists():
            continue  # Preserve old packages' deterministic shape, not just their validity.
        rows = load_csv(directory, table)
        if table == "messages":
            messages = {}
            for n, row in enumerate(rows, 2):
                if row["message_key"] in messages:
                    fail(table, n, "message_key", "duplicate message")
                messages[row["message_key"]] = row["text"]
            package[table] = messages
        else:
            package[table] = rows
    manifest_path = ROOT / "Bundles/AssetSceneManifest.json"
    manifest = None
    natives = None
    if verify_local and manifest_path.exists():
        data = json.loads(manifest_path.read_text(encoding="utf-8"))
        manifest = {p.lower() for scene in data["Scenes"] for p in scene.get("IncludedAssets", [])}
    if verify_local and (ROOT / "Bundles/items").is_dir():
        natives = {p.stem for p in (ROOT / "Bundles/items").glob("*.json")}
    validate(package, manifest, natives)
    return package


def encode(package: dict) -> str:
    return json.dumps(package, ensure_ascii=False, indent=2, allow_nan=False) + "\n"


def atomic_write(path: Path, text: str):
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, temporary = tempfile.mkstemp(prefix=path.name + ".", dir=path.parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as stream:
            stream.write(text)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=("validate", "export", "check"))
    parser.add_argument("--directory", type=Path, default=DEFAULT_DIRECTORY)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--no-local-verification", action="store_true", help="offline authoring: skip local item/prefab existence checks only")
    args = parser.parse_args(argv)
    output = args.output or args.directory / "ZaoPills.json"
    try:
        package = load_package(args.directory, not args.no_local_verification)
        expected = encode(package)
        if args.command == "export":
            if output.resolve().is_relative_to((ROOT / "carbon").resolve()):
                raise ConfigError("output: runtime carbon directory is not an authoring destination")
            atomic_write(output, expected)
        elif args.command == "check":
            if output.read_text(encoding="utf-8") != expected:
                raise ConfigError(f"{output}: stale generated JSON; run export")
        disabled = sum(not r["enabled"] for t in ("material_sources", "organ_targets", "loot_container_rules", "pickup_reward_rules") for r in package.get(t, []))
        print(f"PASS: {len(package['items'])} items, {len(package['drugs'])} drugs, {len(package['recipes'])} recipes; {disabled} disabled source bindings; globally enabled={package['settings']['enabled']}")
        return 0
    except (ConfigError, OSError) as error:
        print(f"ERROR: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
