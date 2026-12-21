#!/usr/bin/env python3
"""Apply the reviewed Kitty V1 overlay to the live GUIShop config.

The complete runtime config remains ignored by Git. This script preserves
unrelated GUIShop settings and refuses to overwrite a changed active catalog.
"""

import argparse
import copy
import datetime as dt
import json
import os
import shutil
import tempfile
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
OVERLAY = ROOT / "config-templates/gui-shop/shop-v1-overlay.json"
TARGET = ROOT / "carbon/configs/GUIShop.json"


def load(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8"))


def prepare(config: dict, overlay: dict) -> dict:
    result = copy.deepcopy(config)
    categories = result["Shop - Shop Categories"]
    catalog = result["Shop - Shop List"]
    preserved = set(overlay.get("preserve_live_items", [])) & set(catalog)
    initial = {key for key, data in categories.items() if data["EnabledCategory"]}
    planned = {row["key"] for row in overlay["categories"]}
    legacy_keys = ["AgricultureBuyback", "CombatBuyback", "BasicTopups", "FarmSupplies", "ChallengeSupplies"]
    legacy = set(legacy_keys)
    if initial not in ({"Resources"}, planned, legacy):
        raise RuntimeError(f"Active category baseline changed: {sorted(initial)}")
    for row in overlay["categories"]:
        if row["key"] != row["name"]:
            raise RuntimeError(f"GUIShop requires category key = DisplayName: {row['key']}")
    if initial == planned:
        for row in overlay["categories"]:
            existing_items = categories[row["key"]]["Items"]
            extra = [key for key in existing_items if key in preserved]
            expected = row["items"] + extra
            legacy_expected = [key for key in row["items"] if key not in {signal["key"] for signal in overlay.get("heli_signals", [])}] + extra
            if existing_items != expected and existing_items != legacy_expected:
                raise RuntimeError(f"Active category changed: {row['key']}")
    if initial == legacy:
        for old_key, row in zip(legacy_keys, overlay["categories"]):
            if categories[old_key]["DisplayName"] != row["name"] or categories[old_key]["Items"] != row["items"]:
                raise RuntimeError(f"Legacy category changed: {old_key}")
            del categories[old_key]
    if set(categories["Resources"]["Items"]) != {
        "Wood", "Stones", "Metal Ore", "Sulfur Ore", "High Quality Metal Ore",
        "Cloth", "Leather", "Animal Fat",
    }:
        raise RuntimeError("Active Resources catalog changed; review before deploy")

    for row in overlay.get("heli_signals", []):
        item = catalog.get(row["key"])
        if item is None:
            item = copy.deepcopy(catalog["Supply Signal"])
            catalog[row["key"]] = item
        if item["Shortname"] != "supply.signal" or item["SkinId"] not in (0, row["skin"]):
            raise RuntimeError(f"Signal baseline changed: {row['key']}")
        item.update({"DisplayName": row["key"], "Shortname": "supply.signal", "SkinId": row["skin"],
                     "Command": [], "RunCommandAndCustomShopItem": False, "CraftAsDisplayName": False})

    buys = {row["key"]: row for row in overlay["buy"]}
    sells = {row["key"]: row for row in overlay["sell"]}
    deferred = {row["key"]: row for row in overlay["deferred_sell"]}
    if set(buys) & set(sells):
        raise RuntimeError("An item cannot be bought and sold in V1")
    all_rows = [*buys.values(), *sells.values(), *deferred.values()]
    for row in all_rows:
        item = catalog.get(row["key"])
        if item is None or item["Shortname"] != row["shortname"]:
            raise RuntimeError(f"Item baseline changed: {row['key']}")

    for key, item in catalog.items():
        if key in preserved:
            item["SellLimit"] = 0
            item["SellLimitResetCoolDown"] = 0
            continue
        item["EnableBuy"] = False
        item["EnableSell"] = False
        item["SellLimit"] = 0
        item["SellLimitResetCoolDown"] = 0
        item["Image"] = ""  # One legacy Imgur URL is unreachable and blocks image imports.
    for key, row in buys.items():
        item = catalog[key]
        item["EnableBuy"] = True
        item["BuyPrice"] = row["price"]
        item["BuyLimit"] = row["quota"]
        item["BuyLimitResetCoolDown"] = overlay["quota_refill_seconds"]
        item["SwapLimitToQuantityBuyLimit"] = True
        item["BuyQuantity"] = [1, 10, 100] if row["quota"] >= 100 else [1, 5, 10]
    for key, row in sells.items():
        item = catalog[key]
        item["EnableSell"] = True
        item["SellPrice"] = row["price"]
        item["SellQuantity"] = row["quantity_buttons"]
        item["AllowSellOfUsedItems"] = False
    for key, row in deferred.items():
        item = catalog[key]
        item["SellPrice"] = row["price"]
        item["AllowSellOfUsedItems"] = False

    for row in overlay.get("heli_signals", []):
        item = catalog[row["key"]]
        item.update({"EnableBuy": True, "EnableSell": True,
                     "BuyPrice": row["buy_price"], "SellPrice": row["sell_price"],
                     "BuyQuantity": [1], "SellQuantity": [1],
                     "BuyLimit": row["buy_quota"], "SellLimit": 0,
                     "BuyLimitResetCoolDown": overlay["quota_refill_seconds"],
                     "SellLimitResetCoolDown": 0,
                     "SwapLimitToQuantityBuyLimit": True,
                     "AllowSellOfUsedItems": False})

    for category in categories.values():
        category["EnabledCategory"] = False
    template = categories["Resources"]
    for row in overlay["categories"]:
        if row["key"] in categories and initial != planned:
            raise RuntimeError(f"Category already exists: {row['key']}")
        if any(key not in catalog for key in row["items"]):
            raise RuntimeError(f"Unknown item in category {row['key']}")
        category = copy.deepcopy(template)
        extra = [key for key in categories[row["key"]]["Items"] if key in preserved] if row["key"] in categories and initial == planned else []
        category.update({
            "DisplayName": row["name"], "Description": row["description"],
            "Permission": "", "Currency": "", "EnabledCategory": True,
            "EnableNPC": False, "NPCId": "", "NpcIds": [], "Items": row["items"] + extra,
        })
        categories[row["key"]] = category
        # Keep the V1 display names for compatibility. GUIShop now sends catalog
        # keys in transactions and localizes player-facing captions separately.
        for key in row["items"]:
            item = catalog[key]
            if item["DisplayName"] != key and item.get("CraftAsDisplayName"):
                raise RuntimeError(f"Custom item name needs manual review: {key}")
            item["DisplayName"] = key
    result["Set Default Global Shop to open"] = overlay["default_category"]
    result["Enable Shop Buy All Button"] = False
    result["Enable Shop Sell All Button"] = False
    return result


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--apply", action="store_true", help="backup and replace live GUIShop config")
    args = parser.parse_args()
    overlay = load(OVERLAY)
    current = load(TARGET)
    result = prepare(current, overlay)
    active = [key for key, value in result["Shop - Shop Categories"].items() if value["EnabledCategory"]]
    print(f"V1 catalog: {len(active)} categories, {len(overlay['sell'])} sell, {len(overlay['buy'])} buy, {len(overlay['deferred_sell'])} deferred")
    if not args.apply:
        print("Dry run passed; no files changed")
        return
    stamp = dt.datetime.now(dt.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    backup = ROOT / "backups" / f"shop-v1-{stamp}" / "GUIShop.json"
    backup.parent.mkdir(parents=True, exist_ok=False)
    shutil.copy2(TARGET, backup)
    fd, temporary = tempfile.mkstemp(prefix=".GUIShop-v1-", suffix=".json", dir=TARGET.parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            json.dump(result, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, TARGET)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)
    print(f"Applied V1 config; backup: {backup.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
