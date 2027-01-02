// ZaoPills v2.0.0 - Clean single-file rewrite for Kitty PVE ("吃枣药丸")
// Preserves 100% of live config schema, custom item identities/skins/icons,
// gameplay systems, UI flows, and cross-plugin contracts (GUIShop, MeteorShower,
// HeliChallenge, TankChallenge, EventCore), with standard Carbon JSON persistence
// and minimal O(1) Harmony patches.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Carbon.Core;
using Facepunch;
using HarmonyLib;
using Network;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("ZaoPills", "OWALabuy", "2.5.0")]
    [Description("吃枣药丸：材料采集、化学极乐合成与多种特色药品玩法")]
    public class ZaoPills : RustPlugin
    {
        #region Constants & Plugin References

        private const string HarmonyId = "owalabuy.zaopills";
        private const string StateDataPath = "ZaoPills/State";
        private const string LastValidConfigPath = "ZaoPills/last-valid-config";

        private const string CatalystItemId = "neural_catalyst";
        private const string CatClawItemId = "cat_claw";
        private const string MineralPowderItemId = "mineral_powder";
        private const string SodiumItemId = "sodium_nitrite";
        private const string GlassItemId = "broken_glass";
        private const string WholeInhaleItemId = "whole_inhale";
        private const string SaucedButtItemId = "sauced_butt";
        private const string OvertimeBrewItemId = "overtime_brew";
        private const string HeartRescueEffectFx = "assets/bundled/prefabs/fx/gestures/take_pills.prefab";

        private const string CraftUi = "ZaoPills.Craft";
        private const string CraftEntryUi = "ZaoPills.CraftEntry";
        private const string BuffButtonUi = "ZaoPills.BuffButton";
        private const string BuffPanelUi = "ZaoPills.BuffPanel";
        private const string BuffConfirmUi = "ZaoPills.BuffConfirm";
        private const string BuffReminderUi = "ZaoPills.BuffReminder";
        private const string VisionFilterUi = "ZaoPills.VisionFilter";
        private const string SmokingStatusUi = "ZaoPills.Smoking.Status";
        private const string SmokingDizzyUi = "ZaoPills.Smoking.Dizziness";
        private const string HeartRescueInvulnUi = "ZaoPills.HeartRescue.Invuln";

        [PluginReference] private Plugin TruePVE, PreventLooting, BetterLoot, Economics;
        [PluginReference] private Plugin EventCore, HeliChallenge, TankChallenge, DomeEvent;

        private static ZaoPills instance;
        private Harmony harmony;

        #endregion

        #region Cached Reflection (Strictly Minimal, Resolved Once)

        private static readonly FieldInfo SleepBagUnlockField = AccessTools.Field(typeof(SleepingBag), "unlockTime");
        private static readonly FieldInfo SpawnPointUserField = AccessTools.Field(typeof(SpawnPointInstance), "parentSpawnPointUser");
        private static readonly FieldInfo SpawnPointBaseField = AccessTools.Field(typeof(SpawnPointInstance), "parentSpawnPoint");
        private static readonly FieldInfo SpawnPointEntityField = AccessTools.Field(typeof(SpawnPointInstance), "Entity");
        private static readonly FieldInfo SpawnHandlerGroupsField = AccessTools.Field(typeof(SpawnHandler), "SpawnGroups");
        private static readonly FieldInfo TerrainPathMonumentsField = AccessTools.Field(typeof(TerrainPath), "Monuments");
        private static readonly FieldInfo TerrainPathDungeonBaseLinksField = AccessTools.Field(typeof(TerrainPath), "DungeonBaseLinks");
        private static readonly FieldInfo TerrainPathDungeonBaseEntrancesField = AccessTools.Field(typeof(TerrainPath), "DungeonBaseEntrances");
        private static readonly FieldInfo TerrainPathDungeonGridCellsField = AccessTools.Field(typeof(TerrainPath), "DungeonGridCells");
        private static readonly Regex ValidIconKeyRegex = new Regex("^[a-zA-Z0-9_.-]+$", RegexOptions.Compiled);
        private static readonly Regex HalfStepLaughRegex = new Regex(
            @"(哈哈|嘻嘻|呵呵|嘿嘿|噗嗤?|笑|233+|😂|🤣|😆|😁|😄|😃|😹|(?<![a-zA-Z])(?:haha+|hehe+|hihi+|lol+|lmao+|rofl+|xd+|xswl)(?![a-zA-Z])|хах|ахах|хех|лол|ржу|смех|смеюс|смешн)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Dictionary<string, string> WildPlantCrops = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["assets/bundled/prefabs/autospawn/collectable/corn/corn-collectable.prefab"] = "corn",
            ["assets/bundled/prefabs/autospawn/collectable/potato/potato-collectable.prefab"] = "potato",
            ["assets/bundled/prefabs/autospawn/collectable/pumpkin/pumpkin-collectable.prefab"] = "pumpkin",
            ["assets/bundled/prefabs/autospawn/collectable/wheat/wheat-collectable.prefab"] = "wheat",
            ["assets/bundled/prefabs/autospawn/collectable/hemp/hemp-collectable.prefab"] = "cloth",
            ["assets/bundled/prefabs/autospawn/collectable/berry-red/berry-red-collectable.prefab"] = "red.berry",
            ["assets/bundled/prefabs/autospawn/collectable/berry-yellow/berry-yellow-collectable.prefab"] = "yellow.berry",
            ["assets/bundled/prefabs/autospawn/collectable/berry-white/berry-white-collectable.prefab"] = "white.berry",
            ["assets/bundled/prefabs/autospawn/collectable/berry-green/berry-green-collectable.prefab"] = "green.berry",
            ["assets/bundled/prefabs/autospawn/collectable/berry-blue/berry-blue-collectable.prefab"] = "blue.berry",
            ["assets/bundled/prefabs/autospawn/collectable/orchid/orchid-collectable.prefab"] = "orchid",
            ["assets/bundled/prefabs/autospawn/collectable/sunflower/sunflower-collectable.prefab"] = "sunflower",
            ["assets/bundled/prefabs/autospawn/collectable/rose/rose-collectable.prefab"] = "rose"
        };

        private static readonly Dictionary<string, string> CatalystPickupNativeShortnames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["assets/prefabs/tools/keycard/keycard_red_pickup.entity.prefab"] = "keycard_red",
            ["assets/prefabs/resource/blueprint fragment/blueprintfragment_singlepickup.entity.prefab"] = "blueprintfragment",
            ["assets/prefabs/resource/blueprint fragment/blueprintfragment_pickup.entity.prefab"] = "blueprintfragment",
            ["assets/prefabs/resource/blueprint fragment/blueprintpage_singlepickup.entity.prefab"] = "blueprintpage",
            ["assets/prefabs/resource/blueprint fragment/blueprintpage_pickup.entity.prefab"] = "blueprintpage",
            ["assets/prefabs/resource/blueprint fragment/blueprintbook_singlepickup.entity.prefab"] = "blueprintbook",
            ["assets/prefabs/resource/blueprint fragment/blueprintbook_pickup.entity.prefab"] = "blueprintbook"
        };

        private static readonly HashSet<string> KnownFamilies = new HashSet<string>(StringComparer.Ordinal)
        {
            "sleep_bag", "durability", "night_vision", "deep_breath",
            "blue_small", "blue_mid", "blue_large", "huazi",
            "heart_rescue", "prozac", "adrenaline", "half_step", "sodium_nitrite", "broken_glass", "tools"
        };

        private static readonly HashSet<string> KnownOrganTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chicken", "boar", "stag", "snake", "cow", "bull", "sheep", "rabbit",
            "squirrel", "frog", "seaturtle", "wolf2", "bear", "polarbear",
            "tiger", "crocodile", "panther", "simpleshark", "ridablehorse", "simplechicken"
        };

        private static readonly Dictionary<string, string> DefaultEn = new Dictionary<string, string>
        {
            // Families
            ["family.sleep_bag"] = "Knockout Drops",
            ["family.durability"] = "502 Superglue",
            ["family.night_vision"] = "LSD",
            ["family.deep_breath"] = "Liquid Oxygen",
            ["family.blue_small"] = "Small Blue Pill",
            ["family.blue_mid"] = "Mid Blue Pill",
            ["family.blue_large"] = "Large Blue Pill",
            ["family.huazi"] = "Huazi Cigs",
            ["family.heart_rescue"] = "Heart Rescue Pill",
            ["family.prozac"] = "Prozac",
            ["family.adrenaline"] = "Adrenaline",
            ["family.half_step"] = "Half-Step Smile",
            ["family.sodium_nitrite"] = "Sodium Nitrite",
            ["family.broken_glass"] = "Broken Glass",
            ["family.tools"] = "Harvest Tools",
            ["family.other"] = "Other Recipes",

            // Organ targets
            ["target.chicken"] = "Chicken",
            ["target.simplechicken"] = "Chicken",
            ["target.boar"] = "Boar",
            ["target.stag"] = "Stag",
            ["target.snake"] = "Snake",
            ["target.cow"] = "Cow",
            ["target.bull"] = "Bull",
            ["target.sheep"] = "Sheep",
            ["target.rabbit"] = "Rabbit",
            ["target.squirrel"] = "Squirrel",
            ["target.frog"] = "Frog",
            ["target.seaturtle"] = "Sea Turtle",
            ["target.wolf2"] = "Wolf",
            ["target.bear"] = "Bear",
            ["target.polarbear"] = "Polar Bear",
            ["target.tiger"] = "Tiger",
            ["target.crocodile"] = "Crocodile",
            ["target.panther"] = "Panther",
            ["target.simpleshark"] = "Shark",
            ["target.ridablehorse"] = "Horse",
            ["target.heavy_scientist"] = "Heavy Scientist",
            ["target.scientist"] = "Scientist (hostile)",
            ["target.tunneldweller"] = "Tunnel Dweller",
            ["target.underwaterdweller"] = "Underwater Dweller",
            ["target.other"] = "Other Target",

            // Quality & time
            ["quality.1"] = "Crude",
            ["quality.2"] = "Standard",
            ["quality.3"] = "Refined",
            ["quality.4"] = "Pure",
            ["quality.0"] = "Standard",
            ["time.hm"] = "{0}h {1}m",
            ["time.ms"] = "{0}m {1}s",
            ["time.hours"] = "{0}h",
            ["time.minutes"] = "{0}m",

            // Drug facts
            ["facts.smoke"] = "Instant +{0} HP/puff ({1} puffs/cig); right-click to smoke ({2}s CD, {3}s dizzy—can't attack). Nearby teammates get secondhand HP. Unused at full HP.",
            ["facts.whole_inhale"] = "Keep in hotbar · Slams Huazi ({0}+ puffs) for {1}% burst HP · Blocks secondhand smoke · {2}s dizzy · Drops Sauced Butt · {3} uses",
            ["facts.sauced_butt"] = "Eat for food & less smoking dizziness (random Ketchup / Garlic Chili / Wasabi; usable at full HP)",
            ["facts.heart_rescue"] = "Passive in hotbar/main bag (highest tier first; ignores suicide) | {0}% trigger | Heal {1}% max HP (min {2}) | {3} | {4}s invuln | {5}s CD{6}",
            ["facts.heart_rescue_clears_bleed"] = "Clears bleeding",
            ["facts.heart_rescue_clears_all"] = "Clears bleed, rads & temp",
            ["facts.heart_rescue_fail_note"] = " (consumed even on fail)",
            ["facts.sleep_bag"] = "No cooldown on your own bags & beds",
            ["facts.max_health"] = "Max HP {0} (does not heal)",
            ["facts.breath"] = "Breathe underwater without a diving tank",
            ["facts.durability"] = "-{0}% durability wear on use",
            ["facts.durability_repair"] = "Repairs {0}% max durability every 5s (held item; skips broken items)",
            ["facts.night_green"] = "Personal daylight + green filter",
            ["facts.night_clear"] = "Personal daylight",
            ["facts.prozac.1"] = "Immune to cold, heat & wetness; blocks standard Huazi dizziness & attack lock",
            ["facts.prozac.2"] = "Immune to cold, heat, wetness & bleeding; blocks standard Huazi dizziness & attack lock",
            ["facts.prozac.3"] = "Immune to cold, heat, wetness, bleeding & radiation; blocks Huazi & Whole-Inhale dizziness/attack lock",
            ["facts.prozac.4"] = "Immune to cold, heat, wetness, bleeding, radiation & food poisoning; blocks Huazi & Whole-Inhale dizziness/attack lock; permanent 100% comfort",
            ["facts.duration"] = "Duration {0} (online time)",
            ["facts.sep"] = "; ",

            // UI - Buffs & Guide
            ["ui.buff_btn"] = "Effects",
            ["ui.buff_title"] = "Chemical Bliss · Active Effects",
            ["ui.book_title"] = "Chemical Bliss · Pill Guide",
            ["ui.close"] = "Close",
            ["ui.book_btn"] = "Pill Guide",
            ["ui.lists_btn"] = "Gear & Targets",
            ["ui.active_btn"] = "Active Effects",
            ["ui.no_buffs"] = "No active effects.",
            ["ui.cancel_btn"] = "End (No Refund)",
            ["ui.confirm_end"] = "End Effect",
            ["ui.keep_effect"] = "Keep Effect",
            ["ui.footer_short"] = "Pauses offline · Kept on normal death",
            ["ui.footer_full"] = "Pauses offline · Kept on normal death · Same tier refreshes, stronger replaces (Blue Pills: size > quality)",
            ["ui.prev"] = "Prev",
            ["ui.next"] = "Next",
            ["ui.green_filter"] = ", green filter",
            ["ui.max_hp_row"] = "Max HP {0}",
            ["ui.durability_row"] = "Wear -{0}%{1}\nEligible held gear only (excludes Huazi Cig / Cat Claw)",
            ["ui.durability_repair_part"] = "; repairs {0}% max/5s",
            ["ui.row_fmt"] = "{0}\nLeft: {1}\n{2}",

            // UI - Lists
            ["ui.list_targets_title"] = "Cat Claw Targets",
            ["ui.list_gear_title"] = "502 Superglue Eligible Gear",
            ["ui.list_crops_title"] = "Herb Base · Crops by Biome",
            ["ui.tab_gear"] = "Glue Gear",
            ["ui.tab_targets"] = "Claw Targets",
            ["ui.tab_crops"] = "Crop Biomes",
            ["ui.crops_btn"] = "Crop Biomes",
            ["ui.col_crop"] = "Crop",
            ["ui.col_green"] = "Temperate",
            ["ui.col_desert"] = "Desert",
            ["ui.col_snow"] = "Snow",
            ["ui.col_jungle"] = "Jungle",
            ["ui.grade_1"] = "Crude",
            ["ui.grade_2"] = "Standard",
            ["ui.grade_3"] = "Refined",
            ["ui.grade_4"] = "Pure",
            ["ui.no_crops"] = "No crop biome table configured.",
            ["ui.crops_footer"] = "Farmed crops yield 2 + H-gene count (harvest or eat); wild pickups always give Crude x2.",
            ["crop.corn"] = "Corn",
            ["crop.potato"] = "Potato",
            ["crop.pumpkin"] = "Pumpkin",
            ["crop.wheat"] = "Wheat",
            ["crop.cloth"] = "Hemp",
            ["crop.red.berry"] = "Red Berry",
            ["crop.yellow.berry"] = "Yellow Berry",
            ["crop.white.berry"] = "White Berry",
            ["crop.green.berry"] = "Green Berry",
            ["crop.blue.berry"] = "Blue Berry",
            ["crop.orchid"] = "Orchid",
            ["crop.sunflower"] = "Sunflower",
            ["crop.rose"] = "Rose",
            ["ui.adult_only"] = " (Adult only)",
            ["ui.hits_fmt"] = "{0}{1} · {2} · {3} hits",
            ["ui.wear_reduce"] = "Less Wear",
            ["ui.wear_repair"] = " / Auto-Repair",
            ["ui.no_targets"] = "No harvest targets enabled.",
            ["ui.no_gear"] = "No eligible gear configured.",
            ["ui.targets_footer"] = "PVE- or ownership-protected targets cannot be harvested.",
            ["ui.gear_footer"] = "Applies to held item only; Pure auto-repair skips broken items and won't restore lost max durability.",

            // UI - Mixing Table Craft
            ["ui.craft_entry"] = "Chemical Bliss",
            ["ui.craft_header"] = "Chemical Bliss  <color=#9AAFA2>Alchemy</color>",
            ["ui.ingredients_hdr"] = "<color=#9AAFA2>Materials per Craft</color>\n{0}",
            ["ui.fill_hint"] = "Fill from Inventory",
            ["ui.fill_1"] = "Fill 1",
            ["ui.fill_max"] = "Fill Max",
            ["ui.craft_1"] = "Craft 1",
            ["ui.craft_max"] = "Craft Max",

            // Smoking HUD
            ["smoke.hud"] = "{0} · {1}/{2} puffs left · Right-click to puff",
            ["smoke.hud_whole"] = "{0} · {1}/{2} puffs · [Whole-Inhale 2.0 Ready]",
            ["smoke.cd"] = "Cooldown: {0}s",
            ["smoke.dizzy"] = " · Dizzy (no attack): {0}s",

            // Notices
            ["notice.drug_unavailable"] = "This pill is temporarily unavailable (not consumed). Please contact an admin.",
            ["notice.drug_rejected"] = "A stronger effect of the same type is already active. Pill not consumed.",
            ["notice.drug_used"] = "Consumed {0}. Duration: {1} (online time).",
            ["notice.drug_ended"] = "{0} has worn off.",
            ["notice.table_running"] = "Mixing table is currently running. Stop it first.",
            ["notice.craft_failed"] = "Action failed; materials restored.",
            ["notice.recipe_unavailable"] = "This recipe is temporarily unavailable (materials untouched). Contact an admin.",
            ["notice.no_materials"] = "Not enough materials in the mixing table.",
            ["notice.no_space_clear"] = "Not enough space in the mixing table for the output. Clear a slot first.",
            ["notice.no_space"] = "Not enough space in the mixing table for the output.",
            ["notice.crafted_partial"] = "Crafted {0}; mixing table full, leftover materials kept.",
            ["notice.fill_unavailable"] = "This recipe is temporarily unavailable (nothing moved). Contact an admin.",
            ["notice.fill_no_materials"] = "Not enough materials across your inventory and mixing table.",
            ["notice.fill_no_space"] = "Not enough space in the mixing table. Nothing moved.",
            ["notice.huazi_need_slot"] = "Need 1 free inventory slot for the remaining pack. Smoke not used.",
            ["notice.secondhand_teammate"] = "You took a deep free whiff of {0}'s secondhand smoke for +{1} HP!",
            ["notice.secondhand_smoker"] = "Your secondhand smoke drifted out — {0} nearby teammate(s) freeloaded free HP.",
            ["notice.whole_inhale_used"] = "Slammed the whole {0} ({1} puffs) through Whole-Inhale 2.0! +{2} burst HP—not a single wisp for freeloaders! (Dizzy {3}s; dropped 1 Sauced Butt)",
            ["notice.whole_inhale_blocked_team"] = "{0} slammed a whole Huazi through Whole-Inhale 2.0—not a single wisp leaked for secondhand freeloaders!",
            ["notice.whole_inhale_broke"] = "Your Whole-Inhale 2.0 clogged solid with tar and broke! Craft a fresh one at a Mixing Table.",
            ["notice.butt_cooldown"] = "Still chewing the last filter—wait {0}s.",
            ["notice.butt_ketchup"] = "You paid for the filter too—dipped it in ketchup and swallowed. Sweet, tangy, faintly tarry! (+{0} food, -{1}s dizziness)",
            ["notice.butt_chili"] = "Downed the butt with garlic chili sauce—instant internal furnace! Cold & wetness gone. (+{0} food, -{1}s dizziness)",
            ["notice.butt_wasabi"] = "STRAIGHT TO THE SINUSES! Wasabi-dunked butt brought tears to your eyes—and snapped you 100% sober! (Dizziness cleared, -{0} hydration)",
            ["notice.respawn_busy"] = "Respawn pill already pending. Finish respawning first.",
            ["notice.respawn_blocked"] = "Death was blocked; respawn pill refunded (or queued if inventory is full).",
            ["notice.respawn_refunded"] = "Delivered your previously refunded respawn pill.",
            ["notice.plant_no_genes"] = "Unable to read plant genetics; herb base not granted.",
            ["notice.plant_untracked"] = "Legacy crop—origin untracked. Newly planted crops will drop Herb Base normally.",
            ["notice.first_material_guide"] = "Picked up an alchemy ingredient ({0}). Use a Mixing Table or Cooking Workbench to brew, or open Effects -> Pill Guide (top-right of inventory) for all recipes.",
            ["organ.progress"] = "{0}: {1}/{2}",
            ["organ.low_durability"] = "Cat Claw durability is too low for live extraction (repair it first); dealt normal attack damage.",
            ["organ.need_adult"] = "Target is not an adult yet; cannot extract a heart.",
            ["organ.protected"] = "Target is protected or in a restricted area; cannot extract a heart.",
            ["heart_rescue.triggered"] = "[Heart Rescue] {0} kicked in! Healed and invulnerable for {1}s—get to cover!",
            ["heart_rescue.invuln_ended"] = "Heart Rescue invulnerability ended.",
            ["heart_rescue.invuln_hud"] = "HEART RESCUE INVULN  {0}s",
            ["heart_rescue.cooldown"] = "Heart Rescue on cooldown ({0}s left)—couldn't save you in time.",
            ["heart_rescue.failed"] = "Swallowed a {0}, but the dose didn't hold...",
            ["heart_rescue.failed_broadcast"] = "[ZaoPills] {0} popped a {1}, but the dose didn't hold—instant GG!",
            ["heart_rescue.passive_only"] = "Just keep Heart Rescue Pills in your hotbar or main inventory—they trigger automatically on lethal damage.",
            ["heart_rescue.hud_invuln"] = "Heart Rescue Invuln",
            ["heart_rescue.hud_cd"] = "Heart Rescue CD",
            ["heart_rescue.row_invuln"] = "Invulnerable — take cover!",
            ["heart_rescue.row_cd"] = "Cooling down before next trigger",

            // Admin
            ["admin.only"] = "Admin only.",
            ["admin.no_config"] = "No valid config loaded; admin grants disabled.",
            ["admin.give_usage"] = "Usage: /zaotest give <item_id> [1-2000]. See /zaotest list.",
            ["admin.kit_usage"] = "Usage: /zaotest kit materials | drugs.",
            ["admin.help"] = "/zaotest list\n/zaotest give <item_id> [amount]\n/zaotest kit materials (default)\n/zaotest kit drugs",
            ["admin.need_alive"] = "Must be alive with an accessible inventory.",
            ["admin.no_space"] = "Not enough free inventory slots; nothing granted.",
            ["admin.create_fail"] = "Failed to create item: {0}",
            ["admin.bag_reject"] = "Inventory rejected item; grant rolled back.",
            ["admin.granted"] = "Granted {0} item stacks.",

            // Localized equivalents of messages.csv keys
            ["msg.plant_base.q1.description"] = "Grade-specific herb base. Wild plants give Crude; farming yields higher grades.",
            ["msg.plant_base.q2.description"] = "Grade-specific herb base. Wild plants give Crude; farming yields higher grades.",
            ["msg.plant_base.q3.description"] = "Grade-specific herb base. Wild plants give Crude; farming yields higher grades.",
            ["msg.plant_base.q4.description"] = "Grade-specific herb base. Wild plants give Crude; farming yields higher grades.",
            ["msg.mineral_powder.description"] = "Alchemy reagent from mining nodes, ground ore pickups, or eligible crates.",
            ["msg.bio_concentrate.description"] = "Alchemy reagent from harvesting animal/NPC corpses, gutting fish, or eligible crates.",
            ["msg.blue_algae.description"] = "Chance drop when untying underwater buoy crates. Used for Liquid Oxygen.",
            ["msg.ordinary_heart.description"] = "Live-harvested with a Cat Claw Harvester. Used for Mid Blue Pills, Heart Rescue Pills, and more.",
            ["msg.strong_heart.description"] = "Live-harvested from tough targets with a Cat Claw Harvester. Used for Large Blue Pills and Pure Heart Rescue Pills.",
            ["msg.cat_claw.description"] = "Live extraction blade. Fresh/Tough Hearts need 3/6 hits (1 wear/hit; resets after 5m idle). Protected targets excluded (see Gear & Targets).",
            ["msg.whole_inhale.description"] = "Not a single wisp for secondhand freeloaders. Keep in your hotbar to slam a whole Huazi at once.",
            ["msg.sauced_butt.description"] = "You paid for the filter too—dip it in sauce, swallow it down, and shake off the dizziness.",
            ["msg.night_vision.q1.description"] = "Downed it. Daylight's back. Wait—why is everything neon green... Keeps weather.",
            ["msg.night_vision.q2.description"] = "Sun hasn't clocked in yet and I'm already smashing barrels. Still green though. Keeps weather.",
            ["msg.night_vision.q3.description"] = "Wasn't it midnight a second ago? Nice, back to work. Keeps weather.",
            ["msg.night_vision.q4.description"] = "Nighttime? Looks like high noon over here. Guess I'll smash a few more barrels. Keeps weather.",
            ["msg.deep_breath.q1.description"] = "Go back up already? The crates are right down here.",
            ["msg.deep_breath.q3.description"] = "Left the diving tank at home, remembered the backpack. Surprisingly comfy down here.",
            ["msg.deep_breath.q4.description"] = "Promised myself just one crate and back up. Now I live here.",
            ["msg.blue_small.q1.description"] = "Health bar got longer, still empty inside... guess I need a Huazi Cig.",
            ["msg.blue_small.q2.description"] = "I just came out to smack barrels, why am I getting shot again?",
            ["msg.blue_small.q3.description"] = "Barrels, nodes, then a quick hunt. Busy day being a cat.",
            ["msg.blue_small.q4.description"] = "Said I'd grab some scrap and head right home. That was six hours ago.",
            ["msg.blue_mid.q1.description"] = "Hold on bear, don't run—let's have a heart-to-heart (I'm taking yours).",
            ["msg.blue_mid.q2.description"] = "Cats are biological specimens too, so a longer health bar makes total sense.",
            ["msg.blue_mid.q3.description"] = "Taking hits while harvesting hearts. Honestly a pretty fair arrangement.",
            ["msg.blue_mid.q4.description"] = "Left home with a knife, came back with a heart. Solid outing.",
            ["msg.blue_large.q1.description"] = "Did that scientist just call me reckless? Cute. Keep shooting.",
            ["msg.blue_large.q2.description"] = "The scientist is still firing and I'm already studying his heart.",
            ["msg.blue_large.q3.description"] = "Swore I only came to Oil Rig for the crate. Why am I eyeing their hearts again?",
            ["msg.blue_large.q4.description"] = "Overprepared this time. Let's head up and see how it goes.",
            ["msg.blue_giant.description"] = "Peak feline intellect. Good luck dropping me now. (Uncraftable)",
            ["msg.night.summary"] = "Personal daylight vision",
            ["msg.breath.summary"] = "Underwater breathing",
            ["msg.life.summary"] = "Max HP boost",
            ["msg.life.cancel_title"] = "End Max HP Boost?",
            ["msg.life.cancel_body"] = "Max HP will drop from {max_health_before} to {max_health_after}; current HP {current_health} will become {health_after_cancel}. Pill and remaining time are not refunded.",
            ["msg.breath.warning60"] = "Liquid Oxygen expires in 60s. Surface or equip a diving tank.",
            ["msg.breath.warning15"] = "Liquid Oxygen expires in 15s!",
            ["msg.ui.craft_title"] = "Chemical Bliss",
            ["msg.ui.buff_title"] = "Effects",
            ["msg.ui.no_buffs"] = "No active effects",
            ["msg.drug.rejected"] = "A stronger effect of this type is already active.",
            ["msg.drug.used"] = "Consumed {drug_name}.",
            ["msg.drug.ended"] = "{drug_name} has worn off.",
            ["msg.craft.no_space"] = "Mixing table full. Free a slot first.",
            ["msg.craft.no_materials"] = "Not enough materials in the mixing table.",
            ["msg.craft.running"] = "Mixing table is running. Stop it first.",
            ["msg.craft.no_access"] = "Cannot use this mixing table.",
            ["msg.craft.success"] = "Craft complete. Output placed in the mixing table.",
            ["msg.source.denied"] = "This target is protected and cannot be harvested.",
            ["msg.huazi.q1.description"] = "Got my head bashed in again. Hold on, let me take a puff first.",
            ["msg.huazi.q2.description"] = "Too much gunfire out there. Let me finish this drag before getting shot again.",
            ["msg.huazi.q3.description"] = "Been fighting all day. Squatting behind a wall for a quick smoke.",
            ["msg.huazi.q4.description"] = "Even 10,000-HP Big Cat has to crouch in a corner for a cigarette. So busy. So busy.",
            ["msg.neural_catalyst.description"] = "Found in high-tier exploration. Used for Pure Huazi Cigs and high-tier Heart Rescue Pills.",
            ["msg.heart_rescue.q1.description"] = "Nearly stopped breathing there. Popped one under my tongue—whether it holds is between me and the RNG gods, meow.",
            ["msg.heart_rescue.q2.description"] = "Always keep a couple in my pocket. Even if I eat a stray bullet, I've still got five seconds to scramble.",
            ["msg.heart_rescue.q3.description"] = "GG---Boy's signature recipe. Slap one in mid-fight and even the scientists freeze in disbelief.",
            ["msg.heart_rescue.q4.description"] = "Bringing this to Oil Rig. Even the Grim Reaper has to wait till I'm safely behind cover.",
            ["msg.prozac.summary"] = "Emotionally unbothered",
            ["msg.prozac.warning60"] = "{drug_name} expires in 60s—watch out for hazards and smoking dizziness.",
            ["msg.prozac.warning15"] = "{drug_name} expires in 15s!",
            ["msg.prozac.q1.description"] = "Freezing in the snow, baking in the desert, dizzy from smoking—popping one to chill out, meow.",
            ["msg.prozac.q2.description"] = "Got mauled by a wolf and still bleeding? Whatever. Emotionally unbothered.",
            ["msg.prozac.q3.description"] = "Strolling into rad zones in full metal while slamming a Whole-Inhale without even blinking.",
            ["msg.prozac.q4.description"] = "Washing down raw bear meat with saltwater and somehow feeling cozy inside. True inner peace.",
            ["msg.sodium_nitrite.description"] = "Hungry, thirsty—might as well start fresh. Fatal on use; respawns with full food & water (bypasses suicide cooldown).",
            ["msg.sodium_nitrite.use"] = "So salty... so bitter... meow.",
            ["msg.sodium_nitrite.respawn"] = "Full stomach, fresh lease on cat life.",
            ["msg.broken_glass.description"] = "Just topped off my HP and now I have to refill on respawn? No thanks. Fatal on use; restores pre-death HP, food & water (capped at respawn max HP), keeps buffs.",
            ["msg.broken_glass.use"] = "Crunched down Broken Glass. Vitals recorded.",
            ["msg.broken_glass.respawn"] = "Broken Glass active: pre-death HP, food & water restored.",
            ["msg.durability.q1.description"] = "Meh glue. Gun still breaks, just takes a little longer. See Gear & Targets; ammo/fuel still consumed.",
            ["msg.durability.q2.description"] = "Drank glue and I still have to repair? Fine, at least it wears slower. See Gear & Targets; ammo/fuel still consumed.",
            ["msg.durability.q3.description"] = "Now we're talking. Finally don't have to babysit my gun durability. See Gear & Targets; ammo/fuel still consumed.",
            ["msg.durability.q4.description"] = "A miracle occurred: I drank glue and my gun started repairing itself. See Gear & Targets; ammo/fuel still consumed, does not restore lost max cap.",
            ["msg.durability.summary"] = "Eligible held gear only (excludes Huazi Cig / Cat Claw)",
            ["msg.durability.warning60"] = "{drug_name} expires in 1 min. Normal wear will resume.",
            ["msg.durability.warning15"] = "{drug_name} expires in 15s. Watch your gear durability.",
            ["msg.sleep_bag.summary"] = "No cooldown on your own bags & beds",
            ["msg.sleep_bag.warning60"] = "Knockout Drops expire in 1 min. Bag cooldowns will resume.",
            ["msg.sleep_bag.warning15"] = "Bag cooldowns resume in 15s.",
            ["msg.sleep_bag.q1.description"] = "Who drugged me? Oh, right—me. Death screen timer still applies.",
            ["msg.sleep_bag.q2.description"] = "Who drugged me? Oh, right—me. Death screen timer still applies.",
            ["msg.sleep_bag.q3.description"] = "Rough world out there. Heading home for a nap. Death screen timer still applies.",
            ["msg.sleep_bag.q4.description"] = "Rough world out there. Heading home for a nap. Death screen timer still applies.",

            // Item display names (all 49 items)
            ["item.plant_base.q1"] = "Crude Herb Base",
            ["item.plant_base.q2"] = "Standard Herb Base",
            ["item.plant_base.q3"] = "Refined Herb Base",
            ["item.plant_base.q4"] = "Pure Herb Base",
            ["item.mineral_powder"] = "Mineral Powder",
            ["item.bio_concentrate"] = "Bio Concentrate",
            ["item.blue_algae"] = "Blue Algae",
            ["item.ordinary_heart"] = "Fresh Heart",
            ["item.strong_heart"] = "Tough Heart",
            ["item.cat_claw"] = "Cat Claw Harvester",
            ["item.whole_inhale"] = "Whole-Inhale 2.0",
            ["item.sauced_butt"] = "Sauced Cigarette Butt",
            ["item.neural_catalyst"] = "Neural Catalyst",
            ["item.mushroom"] = "Mushroom",
            ["item.metal.fragments"] = "Metal Fragments",
            ["item.metal.refined"] = "High Quality Metal",
            ["item.cloth"] = "Cloth",
            ["item.night_vision.q1"] = "Crude LSD",
            ["item.night_vision.q2"] = "Standard LSD",
            ["item.night_vision.q3"] = "Refined LSD",
            ["item.night_vision.q4"] = "Pure LSD",
            ["item.deep_breath.q1"] = "Crude Liquid Oxygen",
            ["item.deep_breath.q3"] = "Refined Liquid Oxygen",
            ["item.deep_breath.q4"] = "Pure Liquid Oxygen",
            ["item.blue_small.q1"] = "Crude Small Blue Pill",
            ["item.blue_small.q2"] = "Standard Small Blue Pill",
            ["item.blue_small.q3"] = "Refined Small Blue Pill",
            ["item.blue_small.q4"] = "Pure Small Blue Pill",
            ["item.blue_mid.q1"] = "Crude Mid Blue Pill",
            ["item.blue_mid.q2"] = "Standard Mid Blue Pill",
            ["item.blue_mid.q3"] = "Refined Mid Blue Pill",
            ["item.blue_mid.q4"] = "Pure Mid Blue Pill",
            ["item.blue_large.q1"] = "Crude Large Blue Pill",
            ["item.blue_large.q2"] = "Standard Large Blue Pill",
            ["item.blue_large.q3"] = "Refined Large Blue Pill",
            ["item.blue_large.q4"] = "Pure Large Blue Pill",
            ["item.blue_giant"] = "Giant Blue Pill",
            ["item.huazi.q1"] = "Crude Huazi Cig",
            ["item.huazi.q2"] = "Standard Huazi Cig",
            ["item.huazi.q3"] = "Refined Huazi Cig",
            ["item.huazi.q4"] = "Pure Huazi Cig",
            ["item.sodium_nitrite"] = "Sodium Nitrite",
            ["item.broken_glass"] = "Broken Glass",
            ["item.durability.q1"] = "Crude 502 Superglue",
            ["item.durability.q2"] = "Standard 502 Superglue",
            ["item.durability.q3"] = "Refined 502 Superglue",
            ["item.durability.q4"] = "Pure 502 Superglue",
            ["item.sleep_bag.q1"] = "Crude Knockout Drops",
            ["item.sleep_bag.q2"] = "Standard Knockout Drops",
            ["item.sleep_bag.q3"] = "Refined Knockout Drops",
            ["item.sleep_bag.q4"] = "Pure Knockout Drops",
            ["item.syringe.medical"] = "Medical Syringe",
            ["item.largemedkit"] = "Large Medkit",
            ["item.heart_rescue.q1"] = "Crude Heart Rescue Pill",
            ["item.heart_rescue.q2"] = "Standard Heart Rescue Pill",
            ["item.heart_rescue.q3"] = "Refined Heart Rescue Pill",
            ["item.heart_rescue.q4"] = "Pure Heart Rescue Pill",
            ["item.prozac.q1"] = "Crude Prozac",
            ["item.prozac.q2"] = "Standard Prozac",
            ["item.prozac.q3"] = "Refined Prozac",
            ["item.prozac.q4"] = "Pure Prozac",
            ["family.overtime_brew"] = "Overtime Brew",
            ["item.overtime_brew"] = "Overtime Brew",
            ["facts.overtime_brew"] = "Day: zero gather tool wear + food/water regen · Night: adds {0}x gather speed, clear night vision, cold immunity & {1}% chance for +{2} Cat Coins on felled trees/nodes (loot-only)",
            ["overtime.drop_found"] = "Hidden shift stash: you scored 1x {0}!",
            ["overtime.used_day"] = "Drank Overtime Brew ({0} · Day Mode): zero gather tool wear + food/water regen. Full night-shift boost activates at dusk!",
            ["overtime.used_night"] = "Drank Overtime Brew ({0} · Night Rush): {1}x gather speed, zero tool wear, clear night vision, cold immunity & bonus coin drops!",
            ["overtime.shift_night"] = "Night-shift bell! Overtime Brew switched to Night Rush—go tear up that 5x night gather!",
            ["overtime.shift_day"] = "Dawn breaks. Overtime Brew shifted to Day Mode (zero tool wear + food/water regen continue).",
            ["overtime.coin_bonus"] = "Night-shift stipend: +{0} Cat Coins.",
            ["overtime.row_day"] = "Day Mode · zero tool wear + food/water regen",
            ["overtime.row_night"] = "Night Rush · {0}x gather speed + night vision + cold immunity + coin stipend",
            ["msg.overtime_brew.summary"] = "Overtime Shift",
            ["msg.overtime_brew.warning60"] = "{drug_name} expires in 60s—watch lighting and tool wear.",
            ["msg.overtime_brew.warning15"] = "{drug_name} expires in 15s!",
            ["msg.overtime_brew.description"] = "Ministry of Plenty night-shift ration: zero caffeine, 100% devotion to Big Cat. Legal in daylight, extreme sport after dark.",
            ["item.adrenaline.q1"] = "Crude Adrenaline",
            ["item.adrenaline.q2"] = "Standard Adrenaline",
            ["item.adrenaline.q3"] = "Refined Adrenaline",
            ["item.adrenaline.q4"] = "Pure Adrenaline",
            ["facts.adrenaline"] = "Lifesteals {0}% of actual gun/bow/melee damage against living hostile targets (cap {1} HP/s; excludes explosives, fire splash, Heli & Bradley); drains {2} food & {3} water every 5s",
            ["adrenaline.row"] = "Lifesteal {0}% (cap {1} HP/s) · Faster food & water drain",
            ["msg.adrenaline.summary"] = "Combat lifesteal (drains food & water)",
            ["msg.adrenaline.warning60"] = "{drug_name} wears off in 60s—find cover and top up HP and water.",
            ["msg.adrenaline.warning15"] = "{drug_name} expires in 15s!",
            ["msg.adrenaline.q1.description"] = "Heart pounding like I just stole a fish. Better keep shooting while the rush lasts—mouth's getting dry though.",
            ["msg.adrenaline.q2.description"] = "Every hit patches me right back up. Only downside is wanting two whole roast bears halfway through Oil Rig.",
            ["msg.adrenaline.q3.description"] = "Ministry of Peace combat special. As long as the barrel stays hot, the HP bar won't drop—just pack a water jug, meow.",
            ["msg.adrenaline.q4.description"] = "240 BPM and climbing. Trading gunfire somehow leaves me healthier than before—though my stomach is filing an urgent complaint.",
            ["item.half_step.q1"] = "Crude Half-Step Smile",
            ["item.half_step.q2"] = "Standard Half-Step Smile",
            ["item.half_step.q3"] = "Refined Half-Step Smile",
            ["item.half_step.q4"] = "Pure Half-Step Smile",
            ["facts.half_step"] = "Reduces combat damage by {0}% while standing still on foot; drops to {1}% while moving, jumping, swimming, or mounted (excludes fall, drowning, suicide & ambient hazards)",
            ["half_step.row"] = "Standing -{0}% dmg · Moving/Mounted -{1}% dmg",
            ["msg.half_step.summary"] = "Stand-still damage reduction",
            ["msg.half_step.warning60"] = "{drug_name} wears off in 60s—get ready to unglue your feet and find cover.",
            ["msg.half_step.warning15"] = "{drug_name} expires in 15s—about to get squishy!",
            ["msg.half_step.q1.description"] = "Essential gear for standing your ground. Keep both feet planted and bullets barely tickle.",
            ["msg.half_step.q2.description"] = "Squatting on Oil Rig stairs eating a full mag without flinching—just whatever you do, don't take a step, meow.",
            ["msg.half_step.q3.description"] = "Ministry of Love deadpan formula. Plant your feet and you're armored like HQM; start running and you're back to tissue paper.",
            ["msg.half_step.q4.description"] = "No stepping, no laughing, no hopping in a mini—and I can stone-face a Patrol Heli rocket barrage right to the whiskers.",
            ["half_step.laugh.1"] = "[Ministry of Love Notice] Laughter detected while under Half-Step Smile. Given your good behavior, the instant-detonation clause is suspended this once—please resume a deadpan expression.",
            ["half_step.laugh.2"] = "[Ministry of Truth Revision] You did not just laugh. That chat message has been filed as a \"routine facial twitch\" so the Half-Step Smile instant-detonation clause need not be enforced.",
            ["half_step.laugh.3"] = "[Ministry of Peace Dispatch] Stay serious! Laughing in chat while on Half-Step Smile has been logged by enemy scientists as battlefield taunting."
        };

        private static readonly Dictionary<string, string> DefaultZh = new Dictionary<string, string>
        {
            // Families
            ["family.sleep_bag"] = "蒙汗药",
            ["family.durability"] = "502胶水",
            ["family.night_vision"] = "LSD",
            ["family.deep_breath"] = "液态氧",
            ["family.blue_small"] = "蓝色小药丸",
            ["family.blue_mid"] = "蓝色中药丸",
            ["family.blue_large"] = "蓝色大药丸",
            ["family.huazi"] = "华子",
            ["family.heart_rescue"] = "速效救心丸",
            ["family.prozac"] = "百忧解",
            ["family.adrenaline"] = "肾上腺素",
            ["family.half_step"] = "含笑半步癫",
            ["family.sodium_nitrite"] = "亚硝酸钠",
            ["family.broken_glass"] = "碎玻璃",
            ["family.tools"] = "采集工具",
            ["family.other"] = "其他配方",

            // Organ targets
            ["target.chicken"] = "鸡",
            ["target.simplechicken"] = "鸡",
            ["target.boar"] = "野猪",
            ["target.stag"] = "鹿",
            ["target.snake"] = "蛇",
            ["target.cow"] = "奶牛",
            ["target.bull"] = "公牛",
            ["target.sheep"] = "羊",
            ["target.rabbit"] = "兔",
            ["target.squirrel"] = "松鼠",
            ["target.frog"] = "青蛙",
            ["target.seaturtle"] = "海龟",
            ["target.wolf2"] = "狼",
            ["target.bear"] = "熊",
            ["target.polarbear"] = "北极熊",
            ["target.tiger"] = "虎",
            ["target.crocodile"] = "鳄鱼",
            ["target.panther"] = "豹",
            ["target.simpleshark"] = "鲨鱼",
            ["target.ridablehorse"] = "马",
            ["target.heavy_scientist"] = "重装科学家（指定类型）",
            ["target.scientist"] = "普通科学家（指定类型）",
            ["target.tunneldweller"] = "隧道居民",
            ["target.underwaterdweller"] = "水下居民",
            ["target.other"] = "其他目标",

            // Quality & time
            ["quality.1"] = "粗制",
            ["quality.2"] = "标准",
            ["quality.3"] = "精制",
            ["quality.4"] = "至纯",
            ["quality.0"] = "无品质",
            ["time.hm"] = "{0}小时{1}分",
            ["time.ms"] = "{0}分{1}秒",
            ["time.hours"] = "{0} 小时",
            ["time.minutes"] = "{0} 分钟",

            // Drug facts
            ["facts.smoke"] = "每口立回 {0} 血，每根 {1} 口；右键抽一口（间隔 {2} 秒），眩晕 {3} 秒期间不能攻击。附近队友可蹭二手烟回血；满血不消耗。",
            ["facts.whole_inhale"] = "放快捷栏生效 · 抽华子（≥{0}口）一口闷 {1}% 爆发回血 · 封死二手烟 · 晕 {2} 秒 · 掉烟蒂 · 耐用 {3} 次",
            ["facts.sauced_butt"] = "食用补饱食度并缓解抽烟眩晕（随机番茄酱 / 蒜蓉辣酱 / 芥末，满血可吃）",
            ["facts.heart_rescue"] = "放快捷栏或主背包，受致命伤自动触发（优先最高档，不防自杀）| {0}% 触发 | 瞬回 {1}% 血（保底 {2}）| {3} | {4} 秒无敌 | 冷却 {5} 秒{6}",
            ["facts.heart_rescue_clears_bleed"] = "清流血",
            ["facts.heart_rescue_clears_all"] = "清流血、辐射与极端温度",
            ["facts.heart_rescue_fail_note"] = "（未触发也会消耗）",
            ["facts.sleep_bag"] = "自己的睡袋和床无冷却",
            ["facts.max_health"] = "生命上限 {0}（不补血）",
            ["facts.breath"] = "水下自由呼吸，不占氧气罐位",
            ["facts.durability"] = "耐久减耗 {0}%",
            ["facts.durability_repair"] = "每 5 秒修复手持装备可恢复上限的 {0}%（不修 0 耐久）",
            ["facts.night_green"] = "个人白天 + 绿色滤镜",
            ["facts.night_clear"] = "个人白天",
            ["facts.prozac.1"] = "免疫寒冷、炎热与潮湿；抵消普通华子眩晕与禁攻",
            ["facts.prozac.2"] = "免疫寒冷、炎热、潮湿与流血；抵消普通华子眩晕与禁攻",
            ["facts.prozac.3"] = "免疫寒冷、炎热、潮湿、流血与辐射；抵消华子与整根吸眩晕与禁攻",
            ["facts.prozac.4"] = "全免冷热潮湿、流血、辐射与食物中毒；抵消华子与整根吸眩晕禁攻；常驻满舒适度",
            ["facts.duration"] = "持续 {0}（在线计时）",
            ["facts.sep"] = "；",

            // UI - Buffs & Guide
            ["ui.buff_btn"] = "药效",
            ["ui.buff_title"] = "化学极乐 · 当前药效",
            ["ui.book_title"] = "化学极乐 · 药品说明",
            ["ui.close"] = "关闭",
            ["ui.book_btn"] = "药品说明",
            ["ui.lists_btn"] = "采集与装备",
            ["ui.active_btn"] = "当前药效",
            ["ui.no_buffs"] = "当前没有药效。",
            ["ui.cancel_btn"] = "结束（不退药）",
            ["ui.confirm_end"] = "确认结束",
            ["ui.keep_effect"] = "保留药效",
            ["ui.footer_short"] = "离线暂停 · 普通死亡保留",
            ["ui.footer_full"] = "离线暂停 · 普通死亡保留 · 同档刷新，更强替换，不叠加（蓝丸先比规格再比品质）",
            ["ui.prev"] = "上一页",
            ["ui.next"] = "下一页",
            ["ui.green_filter"] = "，绿色滤镜",
            ["ui.max_hp_row"] = "生命上限 {0}",
            ["ui.durability_row"] = "耐久减耗 {0}%{1}\n仅当前手持白名单装备（华子、猫爪除外）",
            ["ui.durability_repair_part"] = "；每 5 秒修可恢复上限 {0}%",
            ["ui.row_fmt"] = "{0}\n剩余 {1}\n{2}",

            // UI - Lists
            ["ui.list_targets_title"] = "猫爪采集目标",
            ["ui.list_gear_title"] = "502胶水适用装备",
            ["ui.list_crops_title"] = "植物药基 · 作物与群落表",
            ["ui.tab_gear"] = "胶水装备",
            ["ui.tab_targets"] = "猫爪目标",
            ["ui.tab_crops"] = "作物药基",
            ["ui.crops_btn"] = "作物药基",
            ["ui.col_crop"] = "作物",
            ["ui.col_green"] = "绿地",
            ["ui.col_desert"] = "沙漠",
            ["ui.col_snow"] = "雪地",
            ["ui.col_jungle"] = "雨林",
            ["ui.grade_1"] = "粗制",
            ["ui.grade_2"] = "标准",
            ["ui.grade_3"] = "精制",
            ["ui.grade_4"] = "至纯",
            ["ui.no_crops"] = "当前未配置作物群落表。",
            ["ui.crops_footer"] = "种植成熟收获/直接吃产 2 + H基因数 个；野外采集固定产粗制 x2。",
            ["crop.corn"] = "玉米",
            ["crop.potato"] = "土豆",
            ["crop.pumpkin"] = "南瓜",
            ["crop.wheat"] = "小麦",
            ["crop.cloth"] = "大麻",
            ["crop.red.berry"] = "红浆果",
            ["crop.yellow.berry"] = "黄浆果",
            ["crop.white.berry"] = "白浆果",
            ["crop.green.berry"] = "绿浆果",
            ["crop.blue.berry"] = "蓝浆果",
            ["crop.orchid"] = "兰花",
            ["crop.sunflower"] = "向日葵",
            ["crop.rose"] = "玫瑰",
            ["ui.adult_only"] = "（仅成年）",
            ["ui.hits_fmt"] = "{0}{1} · {2} · {3} 次命中",
            ["ui.wear_reduce"] = "减耗",
            ["ui.wear_repair"] = " / 修复",
            ["ui.no_targets"] = "当前没有开放的采集目标。",
            ["ui.no_gear"] = "当前没有适用装备。",
            ["ui.targets_footer"] = "受 PVE 或归属保护的目标不能采集。",
            ["ui.gear_footer"] = "仅作用于当前手持装备；修复仅限至纯，不修 0 耐久或受损耐久上限。",

            // UI - Mixing Table Craft
            ["ui.craft_entry"] = "化学极乐",
            ["ui.craft_header"] = "化学极乐  <color=#9AAFA2>吃枣药丸</color>",
            ["ui.ingredients_hdr"] = "<color=#9AAFA2>每份材料</color>\n{0}",
            ["ui.fill_hint"] = "从背包填料",
            ["ui.fill_1"] = "从背包填1份",
            ["ui.fill_max"] = "从背包填最大量",
            ["ui.craft_1"] = "合成1份",
            ["ui.craft_max"] = "合成最大量",

            // Smoking HUD
            ["smoke.hud"] = "{0} · 剩余 {1}/{2} 口 · 右键抽一口",
            ["smoke.hud_whole"] = "{0} · 剩余 {1}/{2} 口 · [整根吸 2.0 就绪]",
            ["smoke.cd"] = "再次使用：{0} 秒",
            ["smoke.dizzy"] = " · 眩晕（不能攻击）：{0} 秒",

            // Notices
            ["notice.drug_unavailable"] = "此药暂不能使用（未消耗），请联系管理员。",
            ["notice.drug_rejected"] = "已有更强同类药效，本次未服用。",
            ["notice.drug_used"] = "已服用 {0}，持续 {1}（累计在线）。",
            ["notice.drug_ended"] = "{0} 药效已结束。",
            ["notice.table_running"] = "调制台正在运行，请先停止。",
            ["notice.craft_failed"] = "操作失败，材料已恢复。",
            ["notice.recipe_unavailable"] = "此药暂不能制作（材料未消耗），请联系管理员。",
            ["notice.no_materials"] = "调制台材料不足，请按配方补齐。",
            ["notice.no_space_clear"] = "调制台空间不足，先腾出格子。",
            ["notice.no_space"] = "调制台空间不足。",
            ["notice.crafted_partial"] = "已合成 {0} 份；调制台已满，余料保留。",
            ["notice.fill_unavailable"] = "此配方暂不可用（材料未移动），请联系管理员。",
            ["notice.fill_no_materials"] = "背包和调制台材料不足，请按配方补齐。",
            ["notice.fill_no_space"] = "调制台空间不足，未移动材料。",
            ["notice.huazi_need_slot"] = "抽华子需要 1 个空格放剩余整根，本次未消耗。",
            ["notice.secondhand_teammate"] = "你在 {0} 旁边狠狠吸了一口免费二手烟，白嫖 +{1} 生命！",
            ["notice.secondhand_smoker"] = "你的二手烟飘了出去，周围 {0} 名队友免费白嫖了回血。",
            ["notice.whole_inhale_used"] = "套上「整根吸 2.0」一口闷干整根 {0}（{1} 口全收）！爆发回血 +{2}，绝不让二手烟免费仔白嫖一缕烟！（呛咳晕眩 {3}s，掉出 1 枚蘸酱烟蒂）",
            ["notice.whole_inhale_blocked_team"] = "{0} 套上「整根吸 2.0」一口闷干整根华子，一缕烟都没漏出来——绝不让二手烟免费仔白嫖！",
            ["notice.whole_inhale_broke"] = "你的「整根吸 2.0」焦油糊死了，光荣报废！去调制台再搓一个吧。",
            ["notice.butt_cooldown"] = "嘴里上一个烟蒂还没咽下去呢，等 {0} 秒。",
            ["notice.butt_ketchup"] = "过滤嘴也是花钱买的，蘸点番茄酱咽下去——酸甜带点焦油香！（饱食 +{0}，抽烟眩晕 -{1}s）",
            ["notice.butt_chili"] = "蘸口蒜蓉辣酱吞下烟蒂，胃里火辣辣的，身上寒气和湿气全逼散了！（饱食 +{0}，清寒去湿，抽烟眩晕 -{1}s）",
            ["notice.butt_wasabi"] = "冲天灵盖了喵！蘸满芥末吞下去呛得眼泪直流，但脑子瞬间彻底清醒了！（抽烟眩晕全清，水分 -{0}）",
            ["notice.respawn_busy"] = "重生药已生效，请先完成复活。",
            ["notice.respawn_blocked"] = "死亡被阻止，重生药已退回（背包满时腾出空格自动补发）。",
            ["notice.respawn_refunded"] = "已补发之前退回的重生药。",
            ["notice.plant_no_genes"] = "植物基因暂无法读取，本次未结算药基。",
            ["notice.plant_untracked"] = "该株种植来源未确认，重新种下的植株可正常产药基。",
            ["notice.first_material_guide"] = "你获得了吃枣药丸原料（{0}）。打开调制台或烹饪台即可炼药；打开背包点击右上角「药效 -> 图鉴」可查看全部配方。",
            ["organ.progress"] = "{0}：{1}/{2}",
            ["organ.low_durability"] = "猫爪采集器耐久不足，无法活体采心（请先修复），本次按普通攻击计算。",
            ["organ.need_adult"] = "目标尚未成年，无法用猫爪采集心脏。",
            ["organ.protected"] = "该目标受保护或处于禁止区域，无法用猫爪采集心脏。",
            ["heart_rescue.triggered"] = "【速效救心丸】{0} 生效！已回血并获得 {1} 秒无敌，快进掩体！",
            ["heart_rescue.invuln_ended"] = "速效救心丸无敌已结束。",
            ["heart_rescue.invuln_hud"] = "速效救心丸无敌  {0}s",
            ["heart_rescue.cooldown"] = "速效救心丸冷却中（剩 {0} 秒），这次没来得及救你。",
            ["heart_rescue.failed"] = "咽下了 {0}，但药效没顶住……",
            ["heart_rescue.failed_broadcast"] = "[吃枣药丸] {0} 含着 {1} 还是没扛住，药效没顶住直接 GG！",
            ["heart_rescue.passive_only"] = "速效救心丸放快捷栏或主背包即可，受致命伤时会自动触发。",
            ["heart_rescue.hud_invuln"] = "速效救心丸 无敌",
            ["heart_rescue.hud_cd"] = "速效救心丸 冷却",
            ["heart_rescue.row_invuln"] = "无敌保护中，快进掩体！",
            ["heart_rescue.row_cd"] = "冷却中，期间受致命伤不消耗",

            // Admin
            ["admin.only"] = "仅管理员可用。",
            ["admin.no_config"] = "无有效配置，管理员发放关闭。",
            ["admin.give_usage"] = "用法：/zaotest give <item_id> [数量1-2000]，ID 见 /zaotest list。",
            ["admin.kit_usage"] = "用法：/zaotest kit materials | drugs。",
            ["admin.help"] = "/zaotest list\n/zaotest give <item_id> [数量]\n/zaotest kit materials（默认）\n/zaotest kit drugs",
            ["admin.need_alive"] = "请在存活且背包可用时领取。",
            ["admin.no_space"] = "背包空格不足，未发放。",
            ["admin.create_fail"] = "物品创建失败：{0}",
            ["admin.bag_reject"] = "背包拒绝放入，已撤回。",
            ["admin.granted"] = "已发放 {0} 格物品。",

            // Item display names (all 49 items)
            ["item.plant_base.q1"] = "粗制植物药基",
            ["item.plant_base.q2"] = "标准植物药基",
            ["item.plant_base.q3"] = "精制植物药基",
            ["item.plant_base.q4"] = "至纯植物药基",
            ["item.mineral_powder"] = "矿物粉末",
            ["item.bio_concentrate"] = "生物浓缩物",
            ["item.blue_algae"] = "蓝藻",
            ["item.ordinary_heart"] = "普通鲜活心脏",
            ["item.strong_heart"] = "强韧心脏",
            ["item.cat_claw"] = "猫爪采集器",
            ["item.whole_inhale"] = "整根吸 2.0",
            ["item.sauced_butt"] = "蘸酱华子烟蒂",
            ["msg.whole_inhale.description"] = "绝不让二手烟免费仔白嫖一缕烟。放快捷栏抽华子时自动一口闷干。",
            ["msg.sauced_butt.description"] = "过滤嘴也是花钱买的，蘸点酱咽下去——顺便解解晕。",
            ["item.neural_catalyst"] = "神经催化剂",
            ["item.mushroom"] = "蘑菇",
            ["item.metal.fragments"] = "金属碎片",
            ["item.metal.refined"] = "高品质金属",
            ["item.cloth"] = "布",
            ["item.night_vision.q1"] = "粗制LSD",
            ["item.night_vision.q2"] = "标准LSD",
            ["item.night_vision.q3"] = "精制LSD",
            ["item.night_vision.q4"] = "至纯LSD",
            ["item.deep_breath.q1"] = "粗制液态氧",
            ["item.deep_breath.q3"] = "精制液态氧",
            ["item.deep_breath.q4"] = "至纯液态氧",
            ["item.blue_small.q1"] = "粗制蓝色小药丸",
            ["item.blue_small.q2"] = "标准蓝色小药丸",
            ["item.blue_small.q3"] = "精制蓝色小药丸",
            ["item.blue_small.q4"] = "至纯蓝色小药丸",
            ["item.blue_mid.q1"] = "粗制蓝色中药丸",
            ["item.blue_mid.q2"] = "标准蓝色中药丸",
            ["item.blue_mid.q3"] = "精制蓝色中药丸",
            ["item.blue_mid.q4"] = "至纯蓝色中药丸",
            ["item.blue_large.q1"] = "粗制蓝色大药丸",
            ["item.blue_large.q2"] = "标准蓝色大药丸",
            ["item.blue_large.q3"] = "精制蓝色大药丸",
            ["item.blue_large.q4"] = "至纯蓝色大药丸",
            ["item.blue_giant"] = "巨型蓝色药丸",
            ["item.huazi.q1"] = "粗制华子",
            ["item.huazi.q2"] = "标准华子",
            ["item.huazi.q3"] = "精制华子",
            ["item.huazi.q4"] = "至纯华子",
            ["item.sodium_nitrite"] = "亚硝酸钠",
            ["item.broken_glass"] = "碎玻璃",
            ["item.durability.q1"] = "粗制502胶水",
            ["item.durability.q2"] = "标准502胶水",
            ["item.durability.q3"] = "精制502胶水",
            ["item.durability.q4"] = "至纯502胶水",
            ["item.sleep_bag.q1"] = "粗制蒙汗药",
            ["item.sleep_bag.q2"] = "标准蒙汗药",
            ["item.sleep_bag.q3"] = "精制蒙汗药",
            ["item.sleep_bag.q4"] = "至纯蒙汗药",
            ["item.syringe.medical"] = "医疗针",
            ["item.largemedkit"] = "大医疗包",
            ["item.heart_rescue.q1"] = "粗制速效救心丸",
            ["item.heart_rescue.q2"] = "标准速效救心丸",
            ["item.heart_rescue.q3"] = "精制速效救心丸",
            ["item.heart_rescue.q4"] = "至纯速效救心丸",
            ["msg.heart_rescue.q1.description"] = "差点没喘上来气 赶紧含一颗 至于能不能顶住就看天意了喵",
            ["msg.heart_rescue.q2.description"] = "出门打架兜里揣两颗 万一挨了黑枪还能再扑腾五秒",
            ["msg.heart_rescue.q3.description"] = "GG---Boy 严选配方 关键时刻往嘴里一拍 科学家都愣住了",
            ["msg.heart_rescue.q4.description"] = "揣着这颗上油井 阎王爷来了都得先等本喵跑进掩体再说",
            ["item.prozac.q1"] = "粗制百忧解",
            ["item.prozac.q2"] = "标准百忧解",
            ["item.prozac.q3"] = "精制百忧解",
            ["item.prozac.q4"] = "至纯百忧解",
            ["msg.prozac.summary"] = "情绪稳定，负面免疫",
            ["msg.prozac.warning60"] = "{drug_name} 还有 60 秒结束，注意环境伤害与华子眩晕。",
            ["msg.prozac.warning15"] = "{drug_name} 还有 15 秒结束！",
            ["msg.prozac.q1.description"] = "雪山有点冷 沙漠有点晒 抽口华子还头晕 吃一颗先冷静一下喵",
            ["msg.prozac.q2.description"] = "被狼咬了一口还在飙血？没事 我现在情绪很稳定 不慌",
            ["msg.prozac.q3.description"] = "穿重甲直接踩进辐射区 顺手闷一根整根吸 眼睛都不带眨的",
            ["msg.prozac.q4.description"] = "生熊肉就着海水咽下去 心里还暖洋洋的 本喵已经看破红尘了",
            ["family.overtime_brew"] = "加班特饮",
            ["item.overtime_brew"] = "加班特饮",
            ["facts.overtime_brew"] = "白天：采集工具免耐久、持续回食水 · 入夜：额外触发极速伐木/碎矿（×{0}）、清晰夜视、免寒，并有 {1}% 概率领 +{2} 猫币夜班津贴（不可合成，砍树/挖矿概率掉落）",
            ["overtime.drop_found"] = "树林/矿脉里的隐秘补给：你顺手摸到 1 杯【{0}】！",
            ["overtime.used_day"] = "喝下加班特饮（{0} · 日班模式）：采集工具免耐久、持续回食水，入夜后自动切换极速夜班！",
            ["overtime.used_night"] = "喝下加班特饮（{0} · 夜班狂暴）：极速采集 ×{1}、免耐久、清晰夜视、免寒，砍树挖矿有概率领夜班津贴！",
            ["overtime.shift_night"] = "夜班铃响！加班特饮已自动切入【夜班狂暴】，趁 5 倍夜采开冲！",
            ["overtime.shift_day"] = "天亮下夜班，加班特饮切回日班模式（工具免耐久 + 回食水继续生效）。",
            ["overtime.coin_bonus"] = "夜班津贴到账：+{0} 猫币。",
            ["overtime.row_day"] = "日班模式 · 采集工具免耐久 + 回食水",
            ["overtime.row_night"] = "夜班狂暴 · 极速采集 ×{0} + 清晰夜视 + 免寒 + 夜班津贴",
            ["msg.overtime_brew.summary"] = "加班状态",
            ["msg.overtime_brew.warning60"] = "{drug_name} 将在 60 秒后消退，注意光线与工具耐久。",
            ["msg.overtime_brew.warning15"] = "{drug_name} 仅剩 15 秒！",
            ["msg.overtime_brew.description"] = "富裕部夜班专供：不含咖啡因，纯靠对大猫的爱发电。大白天喝不违法，但晚上喝才叫极限运动。",
            ["item.adrenaline.q1"] = "粗制肾上腺素",
            ["item.adrenaline.q2"] = "标准肾上腺素",
            ["item.adrenaline.q3"] = "精制肾上腺素",
            ["item.adrenaline.q4"] = "至纯肾上腺素",
            ["facts.adrenaline"] = "枪械/弓/近战命中合法活体敌人按实际伤害 {0}% 回血（上限 {1} HP/秒；排除爆炸物、火焰溅射及武直/坦克）；每 5 秒额外消耗 {2} 饱食 / {3} 水分",
            ["adrenaline.row"] = "攻击吸血 {0}%（上限 {1} HP/秒）· 饱食/水分消耗加快",
            ["msg.adrenaline.summary"] = "战斗吸血（加速消耗食水）",
            ["msg.adrenaline.warning60"] = "{drug_name} 还有 60 秒退劲，记得找掩体补血补水。",
            ["msg.adrenaline.warning15"] = "{drug_name} 仅剩 15 秒！",
            ["msg.adrenaline.q1.description"] = "心跳快得像刚偷完小鱼干 趁着上头赶紧多射两箭 就是嘴有点干",
            ["msg.adrenaline.q2.description"] = "打中一下回一口血 越打越精神 唯一的问题是打完半个油井想啃两头烤熊",
            ["msg.adrenaline.q3.description"] = "和平部特调狂暴针 只要枪口还在冒火 血条就掉不下去 记得兜里揣壶水喵",
            ["msg.adrenaline.q4.description"] = "心跳飙到每分钟两百四 站在火力网里对射反而越打越满血——就是胃和膀胱都在疯狂报警",
            ["item.half_step.q1"] = "粗制含笑半步癫",
            ["item.half_step.q2"] = "标准含笑半步癫",
            ["item.half_step.q3"] = "精制含笑半步癫",
            ["item.half_step.q4"] = "至纯含笑半步癫",
            ["facts.half_step"] = "双脚站稳时战斗减伤 {0}%；移动、跳跃、游泳或乘坐载具时破功降至 {1}%（不含摔落、溺水、自杀及环境负面状态）",
            ["half_step.row"] = "站桩减伤 {0}% · 移动/载具破功 {1}%",
            ["msg.half_step.summary"] = "站桩高额减伤（移动/载具破功）",
            ["msg.half_step.warning60"] = "{drug_name} 还有 60 秒消退，准备松开脚底板找掩体。",
            ["msg.half_step.warning15"] = "{drug_name} 仅剩 15 秒，马上变脆！",
            ["msg.half_step.q1.description"] = "居家旅行站桩必备 只要管住腿别乱跑 子弹打在身上只算挠痒痒",
            ["msg.half_step.q2.description"] = "唐伯虎看了都说离谱 蹲在油井楼梯口架枪硬吃一梭子——唯一要求是千万别挪步喵",
            ["msg.half_step.q3.description"] = "友爱部严选面瘫定身丸 双脚钉死在地上就硬如高金墙 跑起来就只剩一层薄脆糖衣",
            ["msg.half_step.q4.description"] = "只要我不迈步、不发笑、不上飞机 武装直升机的火箭弹砸脸上本喵也能板着脸接住",
            ["half_step.laugh.1"] = "【友爱部纪律提醒】监测到你在「含笑半步癫」药效期间发笑——鉴于你近期表现良好，本次暂缓执行当场暴毙条款，请立即恢复面瘫。",
            ["half_step.laugh.2"] = "【真理部修订公告】你刚才并未发笑。该条聊天记录已归档为“面部神经正常抽搐”，以避免触发「含笑半步癫」当场暴毙条款。",
            ["half_step.laugh.3"] = "【和平部战地通告】严肃点！服了含笑半步癫还在频道里乐出声，对面科学家已将此行为认定为战场挑衅。"
        };

        private static readonly Dictionary<string, string> DefaultRu = new Dictionary<string, string>
        {
            // Families
            ["family.sleep_bag"] = "Снотворное",
            ["family.durability"] = "Клей 502",
            ["family.night_vision"] = "ЛСД",
            ["family.deep_breath"] = "Жидкий кислород",
            ["family.blue_small"] = "Малая синяя пилюля",
            ["family.blue_mid"] = "Средняя синяя пилюля",
            ["family.blue_large"] = "Большая синяя пилюля",
            ["family.huazi"] = "Сигареты «Хуацзы»",
            ["family.heart_rescue"] = "Сердечная пилюля",
            ["family.prozac"] = "Прозак",
            ["family.adrenaline"] = "Адреналин",
            ["family.half_step"] = "Улыбка на полшага",
            ["family.sodium_nitrite"] = "Нитрит натрия",
            ["family.broken_glass"] = "Битое стекло",
            ["family.tools"] = "Инструменты",
            ["family.other"] = "Другие рецепты",

            // Organ targets
            ["target.chicken"] = "Курица",
            ["target.simplechicken"] = "Курица",
            ["target.boar"] = "Кабан",
            ["target.stag"] = "Олень",
            ["target.snake"] = "Змея",
            ["target.cow"] = "Корова",
            ["target.bull"] = "Бык",
            ["target.sheep"] = "Овца",
            ["target.rabbit"] = "Кролик",
            ["target.squirrel"] = "Белка",
            ["target.frog"] = "Лягушка",
            ["target.seaturtle"] = "Морская черепаха",
            ["target.wolf2"] = "Волк",
            ["target.bear"] = "Медведь",
            ["target.polarbear"] = "Белый медведь",
            ["target.tiger"] = "Тигр",
            ["target.crocodile"] = "Крокодил",
            ["target.panther"] = "Пантера",
            ["target.simpleshark"] = "Акула",
            ["target.ridablehorse"] = "Лошадь",
            ["target.heavy_scientist"] = "Тяжёлый учёный (не все виды)",
            ["target.scientist"] = "Учёный (не все виды)",
            ["target.tunneldweller"] = "Житель туннелей",
            ["target.underwaterdweller"] = "Подводный житель",
            ["target.other"] = "Другая цель",

            // Quality & time
            ["quality.1"] = "Q1 · низкое",
            ["quality.2"] = "Q2 · обычное",
            ["quality.3"] = "Q3 · высокое",
            ["quality.4"] = "Q4 · высшее",
            ["quality.0"] = "Без категории",
            ["time.hm"] = "{0} ч {1} мин",
            ["time.ms"] = "{0} мин {1} с",
            ["time.hours"] = "{0} ч",
            ["time.minutes"] = "{0} мин",

            // Drug facts
            ["facts.smoke"] = "ПКМ — затянуться и сразу получить {0} HP. Затяжек: {1}. Интервал: {2} с, головокружение: {3} с. Рядом тиммейты получают пассивное лечение дымом.",
            ["facts.whole_inhale"] = "На поясе · Вся Хуацзы (от {0} затяжек) = {1}% HP · Без чужого дыма · {2} с головокруж. · Окурок · {3} раз",
            ["facts.sauced_butt"] = "Даёт сытость и снимает головокружение (кетчуп / чесночный чили / васаби; можно при полном HP)",
            ["facts.heart_rescue"] = "В хотбаре или инвентаре (тратит лучший тир; не от суицида) | Шанс {0}% | Лечит {1}% макс. HP (мин. {2}) | {3} | {4}с неуязвимости | КД {5}с{6}",
            ["facts.heart_rescue_clears_bleed"] = "Снимает кровотечение",
            ["facts.heart_rescue_clears_all"] = "Снимает кровотечение, радиацию и темп.",
            ["facts.heart_rescue_fail_note"] = " (тратится и при провале)",
            ["facts.sleep_bag"] = "Свои спальники и кровати без КД",
            ["facts.max_health"] = "Максимум HP: {0} (без лечения)",
            ["facts.breath"] = "Дыхание под водой без акваланга",
            ["facts.durability"] = "Износ −{0}%",
            ["facts.durability_repair"] = "Каждые 5 с предмет в руках восстанавливает {0}% от текущего предела прочности. При нулевой прочности ремонт не работает",
            ["facts.night_green"] = "День только для вас, с зелёным фильтром",
            ["facts.night_clear"] = "День только для вас",
            ["facts.prozac.1"] = "Иммунитет к холоду, жаре и сырости · Без головокружения от обычных «Хуацзы»",
            ["facts.prozac.2"] = "Иммунитет к холоду, жаре, сырости и кровотечению · Без головокружения от обычных «Хуацзы»",
            ["facts.prozac.3"] = "Иммунитет к холоду, жаре, сырости, кровотечению и радиации · Без головокружения от «Хуацзы» и Затяжки-2.0",
            ["facts.prozac.4"] = "Полный иммунитет к погоде, кровотечению, радиации и отравлению · Без головокружения от «Хуацзы» и Затяжки-2.0 · Постоянный 100% комфорт",
            ["facts.duration"] = "Срок действия в игре: {0}",
            ["facts.sep"] = " · ",

            // UI - Buffs & Guide
            ["ui.buff_btn"] = "Эффекты",
            ["ui.buff_title"] = "Химический рай · Активные эффекты",
            ["ui.book_title"] = "Химический рай · Справочник",
            ["ui.close"] = "Закрыть",
            ["ui.book_btn"] = "Справочник",
            ["ui.lists_btn"] = "Вещи и цели",
            ["ui.active_btn"] = "Эффекты",
            ["ui.no_buffs"] = "Нет активных эффектов.",
            ["ui.cancel_btn"] = "Снять без возврата",
            ["ui.confirm_end"] = "Снять эффект",
            ["ui.keep_effect"] = "Оставить",
            ["ui.footer_short"] = "Вне игры таймер стоит. При обычной смерти эффекты сохраняются.",
            ["ui.footer_full"] = "Вне игры — пауза. При обычной смерти эффекты сохраняются. В каждой группе действует один эффект.\nРавный по силе обновляет срок, более сильный заменяет прежний. У синих пилюль размер важнее качества.",
            ["ui.prev"] = "Назад",
            ["ui.next"] = "Далее",
            ["ui.green_filter"] = ", зелёный фильтр",
            ["ui.max_hp_row"] = "Макс. HP {0}",
            ["ui.durability_row"] = "Износ −{0}%{1}\nТолько в руках и по списку. Без Когтя и сигарет.",
            ["ui.durability_repair_part"] = " · ремонт {0}% от предела каждые 5 с",
            ["ui.row_fmt"] = "{0}\nОсталось: {1}\n{2}",

            // UI - Lists
            ["ui.list_targets_title"] = "Цели для Когтя-экстрактора",
            ["ui.list_gear_title"] = "На что действует клей 502",
            ["ui.list_crops_title"] = "Основа · Культуры и биомы",
            ["ui.tab_gear"] = "Клей 502",
            ["ui.tab_targets"] = "Цели для Когтя",
            ["ui.tab_crops"] = "Культуры",
            ["ui.crops_btn"] = "Культуры",
            ["ui.col_crop"] = "Культура",
            ["ui.col_green"] = "Луга",
            ["ui.col_desert"] = "Пустыня",
            ["ui.col_snow"] = "Снег",
            ["ui.col_jungle"] = "Джунгли",
            ["ui.grade_1"] = "Сырой",
            ["ui.grade_2"] = "Обычн.",
            ["ui.grade_3"] = "Очищ.",
            ["ui.grade_4"] = "Чистый",
            ["ui.no_crops"] = "Таблица культур не настроена.",
            ["ui.crops_footer"] = "С грядки: 2 + генов H шт.; дикий сбор всегда даёт Сырой x2.",
            ["crop.corn"] = "Кукуруза",
            ["crop.potato"] = "Картофель",
            ["crop.pumpkin"] = "Тыква",
            ["crop.wheat"] = "Пшеница",
            ["crop.cloth"] = "Конопля",
            ["crop.red.berry"] = "Красн. ягода",
            ["crop.yellow.berry"] = "Жёлт. ягода",
            ["crop.white.berry"] = "Белая ягода",
            ["crop.green.berry"] = "Зел. ягода",
            ["crop.blue.berry"] = "Синяя ягода",
            ["crop.orchid"] = "Орхидея",
            ["crop.sunflower"] = "Подсолнух",
            ["crop.rose"] = "Роза",
            ["ui.adult_only"] = " (только взрослые)",
            ["ui.hits_fmt"] = "{0}{1} · {2} · попаданий: {3}",
            ["ui.wear_reduce"] = "Снижение износа",
            ["ui.wear_repair"] = " / ремонт",
            ["ui.no_targets"] = "Сейчас подходящих целей нет.",
            ["ui.no_gear"] = "Сейчас подходящих предметов нет.",
            ["ui.targets_footer"] = "Если цель защищена правилами PVE или закреплена за другим игроком, сердце получить нельзя.",
            ["ui.gear_footer"] = "Действует на предмет в руках. Только Q4 чинит. Сломанные вещи и утраченный предел прочности не восстановить.",

            // UI - Mixing Table Craft
            ["ui.craft_entry"] = "Химический рай",
            ["ui.craft_header"] = "Химический рай  <color=#9AAFA2>Дело — табак</color>",
            ["ui.ingredients_hdr"] = "<color=#9AAFA2>На порцию</color>\n{0}",
            ["ui.fill_hint"] = "Из инвентаря",
            ["ui.fill_1"] = "Вложить на 1",
            ["ui.fill_max"] = "Вложить макс.",
            ["ui.craft_1"] = "Создать 1",
            ["ui.craft_max"] = "Создать макс.",

            // Smoking HUD
            ["smoke.hud"] = "{0} · Затяжки: {1}/{2} · ПКМ — затянуться",
            ["smoke.hud_whole"] = "{0} · Затяжки: {1}/{2} · [Затяжка-2.0 готова]",
            ["smoke.cd"] = "До затяжки: {0} с",
            ["smoke.dizzy"] = " · Кружится голова. Нельзя атаковать ещё {0} с",

            // Notices
            ["notice.drug_unavailable"] = "Препарат временно недоступен и остался у вас. Сообщите администратору.",
            ["notice.drug_rejected"] = "Уже действует более сильный препарат того же типа. Новый не израсходован.",
            ["notice.drug_used"] = "Принято: {0}. Время действия в игре: {1}.",
            ["notice.drug_ended"] = "Действие препарата «{0}» закончилось.",
            ["notice.table_running"] = "Сначала остановите работающий стол.",
            ["notice.craft_failed"] = "Крафт не удался. Материалы возвращены.",
            ["notice.recipe_unavailable"] = "Рецепт временно недоступен. Материалы сохранены. Сообщите администратору.",
            ["notice.no_materials"] = "На столе не хватает материалов. Сверьтесь с рецептом.",
            ["notice.no_space_clear"] = "На столе нет места для готового предмета. Освободите ячейку.",
            ["notice.no_space"] = "На столе нет места для готового предмета.",
            ["notice.crafted_partial"] = "Готово порций: {0}. Стол заполнен, оставшиеся материалы сохранены.",
            ["notice.fill_unavailable"] = "Рецепт временно недоступен. Материалы остались на месте. Сообщите администратору.",
            ["notice.fill_no_materials"] = "Материалов на столе и в инвентаре не хватает. Сверьтесь с рецептом.",
            ["notice.fill_no_space"] = "На столе не хватает места. Материалы остались в инвентаре.",
            ["notice.huazi_need_slot"] = "Освободите одну ячейку для целых сигарет. Затяжка не потрачена.",
            ["notice.secondhand_teammate"] = "Вы жадно вдохнули бесплатный дым от {0}: +{1} HP!",
            ["notice.secondhand_smoker"] = "Ваш дым улетел в сторону — рядом на халяву подлечились тиммейты ({0}).",
            ["notice.whole_inhale_used"] = "Выкурена вся {0} ({1} затяжек) через Затяжку-2.0! Взрывное лечение +{2} HP — ни клубочка халявщикам! (Головокружение {3} с; получен окурок с соусом)",
            ["notice.whole_inhale_blocked_team"] = "{0} втянул всю Хуацзы через Затяжку-2.0 — ни грамма дыма для любителей халявы!",
            ["notice.whole_inhale_broke"] = "Ваша «Затяжка-2.0» намертво забилась смолой и развалилась! Скрафтите новую на столе смешивания.",
            ["notice.butt_cooldown"] = "Сначала проглотите прошлый фильтр — подождите {0} с.",
            ["notice.butt_ketchup"] = "За фильтр тоже уплочено — макнули в кетчуп и проглотили. Кисло-сладко и чуть отдаёт смолой! (+{0} сытости, -{1} с головокружения)",
            ["notice.butt_chili"] = "Проглотили окурок с чесночным чили — внутри аж запылало, холод и сырость как рукой сняло! (+{0} сытости, -{1} с головокружения)",
            ["notice.butt_wasabi"] = "ПРОБИЛО ДО МАКУШКИ! Окурок в васаби вышиб слёзы, зато голова прояснилась мгновенно! (Головокружение снято, -{0} жажды)",
            ["notice.respawn_busy"] = "Средство для возрождения уже подействовало. Сначала возродитесь.",
            ["notice.respawn_blocked"] = "Гибель персонажа отменена. Препарат вернётся в инвентарь. Если он полон, освободите ячейку.",
            ["notice.respawn_refunded"] = "Препарат для возрождения возвращён в инвентарь.",
            ["notice.plant_no_genes"] = "Не удалось прочитать гены растения. Растительная основа не получена.",
            ["notice.plant_untracked"] = "Происхождение растения неизвестно. Посадите его заново, чтобы получить основу.",
            ["notice.first_material_guide"] = "Вы получили сырьё для алхимии «Дело — табак» ({0}). Варите пилюли на столе смешивания или кухонном верстаке; все рецепты — в «Эффекты -> Справочник» (правый верх инвентаря).",
            ["organ.progress"] = "{0}: {1}/{2}",
            ["organ.low_durability"] = "Недостаточно прочности Когтя-экстрактора для добычи сердца (отремонтируйте его); нанесён обычный урон.",
            ["organ.need_adult"] = "Цель ещё не взрослая — сердце добыть нельзя.",
            ["organ.protected"] = "Цель защищена или находится в запретной зоне — сердце добыть нельзя.",

            // Admin
            ["admin.only"] = "Только для админов.",
            ["admin.no_config"] = "Нет действующей конфигурации. Выдача предметов отключена.",
            ["admin.give_usage"] = "Использование: /zaotest give <item_id> [1-2000]. См. /zaotest list.",
            ["admin.kit_usage"] = "Использование: /zaotest kit materials | drugs.",
            ["admin.help"] = "/zaotest list\n/zaotest give <item_id> [количество]\n/zaotest kit materials (по умолчанию)\n/zaotest kit drugs",
            ["admin.need_alive"] = "Для получения предметов персонаж должен быть жив, а инвентарь доступен.",
            ["admin.no_space"] = "Недостаточно свободных ячеек. Предметы не выданы.",
            ["admin.create_fail"] = "Не удалось создать предмет: {0}",
            ["admin.bag_reject"] = "Поместить предмет в инвентарь не удалось. Выдача отменена.",
            ["admin.granted"] = "Занято ячеек выданными предметами: {0}.",

            // Localized equivalents of messages.csv keys
            ["msg.plant_base.q1.description"] = "Рецепт требует основу именно этого качества. Дикие растения дают Q1. На грядке можно вырастить сырьё получше.",
            ["msg.plant_base.q2.description"] = "Рецепт требует основу именно этого качества. Дикие растения дают Q1. На грядке можно вырастить сырьё получше.",
            ["msg.plant_base.q3.description"] = "Рецепт требует основу именно этого качества. Дикие растения дают Q1. На грядке можно вырастить сырьё получше.",
            ["msg.plant_base.q4.description"] = "Рецепт требует основу именно этого качества. Дикие растения дают Q1. На грядке можно вырастить сырьё получше.",
            ["msg.mineral_powder.description"] = "Сырьё для препаратов. Добывается из рудных жил, россыпей руды на земле и ящиков.",
            ["msg.bio_concentrate.description"] = "Сырьё для препаратов. Можно найти в ящиках, получить при разделке туш, трупов NPC и рыбы.",
            ["msg.blue_algae.description"] = "Иногда попадаются, если отвязать подводный ящик под буем. Нужны для жидкого кислорода.",
            ["msg.ordinary_heart.description"] = "Коготь-экстрактор добывает его у живой цели. Нужно для средних синих и сердечных пилюль.",
            ["msg.strong_heart.description"] = "Коготь-экстрактор добывает его у сильной живой цели. Нужно для больших синих пилюль и сердечной пилюли Q4.",
            ["msg.cat_claw.description"] = "Сердце берут у живой цели. Для свежего нужно 3 попадания, для крепкого — 6. За каждое тратится 1 ед. прочности. После 5 мин без попаданий счёт обнулится. Защищённые цели не подходят. Список — «Вещи и цели».",
            ["msg.whole_inhale.description"] = "Ни клубочка любителям чужого дыма. Пока лежит на поясе, сигарета Хуацзы выкуривается целиком за раз.",
            ["msg.sauced_butt.description"] = "За фильтр тоже уплочено — макните в соус, проглотите и снимите головокружение.",
            ["msg.night_vision.q1.description"] = "Выпил. Рассвело. А почему всё такое зелёное?.. Погода не меняется.",
            ["msg.night_vision.q2.description"] = "Солнце ещё не вышло на смену, а я уже бью бочки. Всё ещё зелено. Погода сохраняется.",
            ["msg.night_vision.q3.description"] = "Секунду назад же была полночь? Отлично, обратно за работу. Погода сохраняется.",
            ["msg.night_vision.q4.description"] = "Ночь? У меня тут полдень. Пойду ещё бочек побью. Погода сохраняется.",
            ["msg.deep_breath.q1.description"] = "Уже домой? Там же на дне ящики! У кота лапа не поднимется их бросить.",
            ["msg.deep_breath.q3.description"] = "Акваланг забыл дома, рюкзак не забыл. Удивительно уютно под водой.",
            ["msg.deep_breath.q4.description"] = "Обещал себе один ящик и наверх. Теперь я тут живу.",
            ["msg.blue_small.q1.description"] = "Полоска здоровья стала длиннее. А внутри всё так же пусто… Где там мои «Хуацзы»?",
            ["msg.blue_small.q2.description"] = "Я же вышел всего пару бочек разбить. За что меня опять бьют?",
            ["msg.blue_small.q3.description"] = "Бочки, руда, потом охота. Тяжёлые будни кота.",
            ["msg.blue_small.q4.description"] = "Сказал, что сбегаю за скрапом и сразу домой. Вот и день прошёл.",
            ["msg.blue_mid.q1.description"] = "Погоди, медведь, не убегай — поговорим по душам. Сердце только отдай.",
            ["msg.blue_mid.q2.description"] = "Котёнок ведь тоже живой организм. Значит, и полоска жизни ему положена подлиннее. Правда?",
            ["msg.blue_mid.q3.description"] = "Меня бьют, я достаю сердце. По-моему, вполне разумный порядок действий.",
            ["msg.blue_mid.q4.description"] = "Вышел из дома с ножом, вернулся с сердцем. Хорошая прогулка.",
            ["msg.blue_large.q1.description"] = "Учёный сказал, что я переоценил свои силы? Ну-ну. Ты стреляй, стреляй.",
            ["msg.blue_large.q2.description"] = "Учёный всё ещё стреляет, а я уже изучаю его сердце.",
            ["msg.blue_large.q3.description"] = "Договорились же идти на нефтянку только за ящиком. И чего мне опять понадобилось сердце учёного?",
            ["msg.blue_large.q4.description"] = "Уж в этот раз я подгото-о-овился. Поднимусь, гляну. А там видно будет.",
            ["msg.blue_giant.description"] = "Какой же я умный кот! Теперь-то меня поди убей. Не крафтится.",
            ["msg.night.summary"] = "День только для вас",
            ["msg.breath.summary"] = "Дыхание под водой",
            ["msg.life.summary"] = "Усиление макс. HP",
            ["msg.life.cancel_title"] = "Снять усиление HP?",
            ["msg.life.cancel_body"] = "Максимум HP снизится с {max_health_before} до {max_health_after}. Текущее здоровье: {current_health} → {health_after_cancel}. Ни пилюлю, ни оставшееся время не вернут.",
            ["msg.breath.warning60"] = "Жидкого кислорода осталось на 60 с. Пора всплывать или надевать баллон.",
            ["msg.breath.warning15"] = "Жидкого кислорода осталось на 15 с!",
            ["msg.ui.craft_title"] = "Химический рай · Дело — табак",
            ["msg.ui.buff_title"] = "Эффекты",
            ["msg.ui.no_buffs"] = "Нет активных эффектов",
            ["msg.drug.rejected"] = "Уже действует более сильный препарат того же типа. Новый не израсходован.",
            ["msg.drug.used"] = "Принято: {drug_name}.",
            ["msg.drug.ended"] = "Действие препарата «{drug_name}» закончилось.",
            ["msg.craft.no_space"] = "На столе нет места. Освободите ячейку и повторите попытку.",
            ["msg.craft.no_materials"] = "На столе не хватает материалов. Сверьтесь с рецептом.",
            ["msg.craft.running"] = "Сначала остановите работающий стол.",
            ["msg.craft.no_access"] = "Нет доступа к этому столу.",
            ["msg.craft.success"] = "Готово. Заберите результат со стола.",
            ["msg.source.denied"] = "Цель защищена. Получить с неё материалы нельзя.",
            ["msg.huazi.q1.description"] = "Опять надавали по голове. Погоди, дай сначала затянуться.",
            ["msg.huazi.q2.description"] = "Как же грохочет! Сейчас затянусь и выйду за следующей порцией тумаков.",
            ["msg.huazi.q3.description"] = "Весь день в бою. Присел за стеной на быстрый перекур.",
            ["msg.huazi.q4.description"] = "Даже Большому Коту с 10 000 HP приходится курить в уголке. Дел невпроворот. Дел невпроворот.",
            ["msg.neural_catalyst.description"] = "Добывается в высокоуровневом луте. Нужен для сигарет «Хуацзы» Q4 и старших сердечных пилюль.",
            ["msg.heart_rescue.q1.description"] = "Чуть дух не испустил — кинул под язык. Вытянет или нет, тут уж как повезёт, мяу.",
            ["msg.heart_rescue.q2.description"] = "Пара штук в кармане на всякий пожарный. Даже если словил шальную пулю — ещё пять секунд потрепыхаюсь.",
            ["msg.heart_rescue.q3.description"] = "Фирменный рецепт от GG---Boy. Хлопнул в разгар боя — аж учёные опешили.",
            ["msg.heart_rescue.q4.description"] = "С такой хоть на нефтянку: даже сама Смерть подождёт, пока я не уползу за укрытие.",
            ["msg.prozac.summary"] = "Полный дзен и иммунитет",
            ["msg.prozac.warning60"] = "«{drug_name}» закончится через 60 с — берегитесь среды и головокружения от сигарет.",
            ["msg.prozac.warning15"] = "«{drug_name}» закончится через 15 с!",
            ["msg.prozac.q1.description"] = "В снегах зябко, в пустыне пекло, от сигарет кружится голова — закинусь одной, чтобы выдохнуть, мяу.",
            ["msg.prozac.q2.description"] = "Волк цапнул и кровь хлещет? Да и ладно, я сегодня на полном дзене.",
            ["msg.prozac.q3.description"] = "В тяжёлой броне прямо в радиацию, да ещё и целую «Хуацзы» в одну затяжку — даже глазом не моргну.",
            ["msg.prozac.q4.description"] = "Заел сырую медвежатину морской водой, а на душе тепло и уютно. Кот постиг нирвану.",
            ["heart_rescue.triggered"] = "[Сердечная пилюля] «{0}» вытащила с того света! ХП восстановлено, {1}с неуязвимости — в укрытие!",
            ["heart_rescue.invuln_ended"] = "Неуязвимость сердечной пилюли закончилась.",
            ["heart_rescue.invuln_hud"] = "НЕУЯЗВИМОСТЬ  {0}с",
            ["heart_rescue.cooldown"] = "Сердечная пилюля на перезарядке (осталось {0}с) — спасти не успела.",
            ["heart_rescue.failed"] = "Проглотил таблетку «{0}», но доза не вывезла…",
            ["heart_rescue.failed_broadcast"] = "[Дело — табак] {0} проглотил таблетку «{1}», но доза не вывезла — сразу GG!",
            ["heart_rescue.passive_only"] = "Просто держите сердечную пилюлю в хотбаре или инвентаре — она сама сработает при смертельном уроне.",
            ["heart_rescue.hud_invuln"] = "Пилюля: неуязв.",
            ["heart_rescue.hud_cd"] = "Пилюля: КД",
            ["heart_rescue.row_invuln"] = "Неуязвимость — в укрытие!",
            ["heart_rescue.row_cd"] = "Перезарядка (таблетка не тратится)",
            ["msg.sodium_nitrite.description"] = "Ни крошки, ни капли. Начну-ка я с чистого листа. Персонаж погибнет без ожидания КД команды kill. При возрождении сытость и запас воды будут полными.",
            ["msg.sodium_nitrite.use"] = "Как солёно... как горько... мяу.",
            ["msg.sodium_nitrite.respawn"] = "Полный желудок, новая кошачья жизнь.",
            ["msg.broken_glass.description"] = "Только отхилился — и после респавна всё сначала? Дудки. Персонаж погибнет. При возрождении вернутся прежние HP, сытость и запас воды в пределах текущих максимумов. Эффекты сохранятся.",
            ["msg.broken_glass.use"] = "Хрусть! HP, сытость и запас воды записаны.",
            ["msg.broken_glass.respawn"] = "Битое стекло сработало. HP, сытость и запас воды восстановлены до прежних значений в пределах текущих максимумов.",
            ["msg.durability.q1.description"] = "Клей так себе. Пушка всё ещё ломается, только помедленнее. Что подходит — в разделе «Вещи и цели». Расход патронов и топлива прежний.",
            ["msg.durability.q2.description"] = "Выпил клея, а пушку всё равно чинить? Ладно, хоть пореже. Список — «Вещи и цели». Расход патронов и топлива прежний.",
            ["msg.durability.q3.description"] = "Ха-ха-мяу! Можно больше не думать каждую минуту о ремонте. Список — «Вещи и цели». Расход патронов и топлива прежний.",
            ["msg.durability.q4.description"] = "Я выпил клей — и пушка чинит себя сама! Список — «Вещи и цели». Расход патронов и топлива прежний. Утраченный предел прочности не вернуть.",
            ["msg.durability.summary"] = "Только предметы из списка в руках, кроме сигарет и Когтя",
            ["msg.durability.warning60"] = "«{drug_name}»: через 1 мин износ вернётся к обычному.",
            ["msg.durability.warning15"] = "«{drug_name}»: осталось 15 с. Следите за прочностью снаряжения.",
            ["msg.sleep_bag.summary"] = "Свои спальники и кровати без КД",
            ["msg.sleep_bag.warning60"] = "Через 1 мин действие снотворного закончится. КД спальников и кроватей вернётся.",
            ["msg.sleep_bag.warning15"] = "Через 15 с у спальников и кроватей снова появится КД.",
            ["msg.sleep_bag.q1.description"] = "Кто меня усыпил? А, точно — я сам. Таймер экрана смерти остаётся.",
            ["msg.sleep_bag.q2.description"] = "Кто меня усыпил? А, точно — я сам. Таймер экрана смерти остаётся.",
            ["msg.sleep_bag.q3.description"] = "Суровый мир. Пойду домой вздремну. Таймер экрана смерти остаётся.",
            ["msg.sleep_bag.q4.description"] = "Суровый мир. Пойду домой вздремну. Таймер экрана смерти остаётся.",

            // Item display names (all 49 items)
            ["item.plant_base.q1"] = "Растительная основа Q1",
            ["item.plant_base.q2"] = "Растительная основа Q2",
            ["item.plant_base.q3"] = "Растительная основа Q3",
            ["item.plant_base.q4"] = "Растительная основа Q4",
            ["item.mineral_powder"] = "Минеральный порошок",
            ["item.bio_concentrate"] = "Биоконцентрат",
            ["item.blue_algae"] = "Синие водоросли",
            ["item.ordinary_heart"] = "Свежее сердце",
            ["item.strong_heart"] = "Крепкое сердце",
            ["item.cat_claw"] = "Коготь-экстрактор",
            ["item.whole_inhale"] = "Затяжка-2.0",
            ["item.sauced_butt"] = "Окурок с соусом",
            ["item.neural_catalyst"] = "Нейрокатализатор",
            ["item.mushroom"] = "Гриб",
            ["item.metal.fragments"] = "Фрагменты металла",
            ["item.metal.refined"] = "МВК",
            ["item.cloth"] = "Ткань",
            ["item.night_vision.q1"] = "ЛСД Q1",
            ["item.night_vision.q2"] = "ЛСД Q2",
            ["item.night_vision.q3"] = "ЛСД Q3",
            ["item.night_vision.q4"] = "ЛСД Q4",
            ["item.deep_breath.q1"] = "Жидкий кислород Q1",
            ["item.deep_breath.q3"] = "Жидкий кислород Q3",
            ["item.deep_breath.q4"] = "Жидкий кислород Q4",
            ["item.blue_small.q1"] = "Малая синяя пилюля Q1",
            ["item.blue_small.q2"] = "Малая синяя пилюля Q2",
            ["item.blue_small.q3"] = "Малая синяя пилюля Q3",
            ["item.blue_small.q4"] = "Малая синяя пилюля Q4",
            ["item.blue_mid.q1"] = "Средняя синяя пилюля Q1",
            ["item.blue_mid.q2"] = "Средняя синяя пилюля Q2",
            ["item.blue_mid.q3"] = "Средняя синяя пилюля Q3",
            ["item.blue_mid.q4"] = "Средняя синяя пилюля Q4",
            ["item.blue_large.q1"] = "Большая синяя пилюля Q1",
            ["item.blue_large.q2"] = "Большая синяя пилюля Q2",
            ["item.blue_large.q3"] = "Большая синяя пилюля Q3",
            ["item.blue_large.q4"] = "Большая синяя пилюля Q4",
            ["item.blue_giant"] = "Гигантская синяя пилюля",
            ["item.huazi.q1"] = "Сигарета «Хуацзы» Q1",
            ["item.huazi.q2"] = "Сигарета «Хуацзы» Q2",
            ["item.huazi.q3"] = "Сигарета «Хуацзы» Q3",
            ["item.huazi.q4"] = "Сигарета «Хуацзы» Q4",
            ["item.sodium_nitrite"] = "Нитрит натрия",
            ["item.broken_glass"] = "Битое стекло",
            ["item.durability.q1"] = "Клей 502 Q1",
            ["item.durability.q2"] = "Клей 502 Q2",
            ["item.durability.q3"] = "Клей 502 Q3",
            ["item.durability.q4"] = "Клей 502 Q4",
            ["item.sleep_bag.q1"] = "Снотворное Q1",
            ["item.sleep_bag.q2"] = "Снотворное Q2",
            ["item.sleep_bag.q3"] = "Снотворное Q3",
            ["item.sleep_bag.q4"] = "Снотворное Q4",
            ["item.syringe.medical"] = "Медицинский шприц",
            ["item.largemedkit"] = "Большая аптечка",
            ["item.heart_rescue.q1"] = "Сердечная пилюля Q1",
            ["item.heart_rescue.q2"] = "Сердечная пилюля Q2",
            ["item.heart_rescue.q3"] = "Сердечная пилюля Q3",
            ["item.heart_rescue.q4"] = "Сердечная пилюля Q4",
            ["item.prozac.q1"] = "Прозак Q1",
            ["item.prozac.q2"] = "Прозак Q2",
            ["item.prozac.q3"] = "Прозак Q3",
            ["item.prozac.q4"] = "Прозак Q4",
            ["family.overtime_brew"] = "Энергетик ночной смены",
            ["item.overtime_brew"] = "Энергетик ночной смены",
            ["facts.overtime_brew"] = "Днём: инструменты добычи без износа и реген еды/воды · Ночью: скорость добычи ×{0}, ясное ночное зрение, защита от холода и шанс {1}% на +{2} котокоинов за дерево/жилу (не крафтится)",
            ["overtime.drop_found"] = "Тайник смены: вы нашли 1x {0}!",
            ["overtime.used_day"] = "Выпит Энергетик ночной смены ({0} · день): инструменты не ломаются, еда и вода восполняются; ночью включится полный режим!",
            ["overtime.used_night"] = "Выпит Энергетик ночной смены ({0} · ночной рывок): добыча ×{1}, без износа, ясное зрение, защита от холода и шанс на премию!",
            ["overtime.shift_night"] = "Гудок на ночную смену! Энергетик перешёл в режим ночного рывка — вперёд на ×5 добычу!",
            ["overtime.shift_day"] = "Рассвет. Энергетик перешёл в дневной режим (инструменты без износа и реген еды/воды сохраняются).",
            ["overtime.coin_bonus"] = "Ночная премия: +{0} котокоинов.",
            ["overtime.row_day"] = "День · без износа инструментов + реген еды/воды",
            ["overtime.row_night"] = "Ночной рывок · добыча ×{0} + ночное зрение + защита от холода + премия",
            ["msg.overtime_brew.summary"] = "Сверхурочная смена",
            ["msg.overtime_brew.warning60"] = "{drug_name} закончится через 60 сек — следите за темнотой и инструментами.",
            ["msg.overtime_brew.warning15"] = "{drug_name} закончится через 15 сек!",
            ["msg.overtime_brew.description"] = "Паёк Министерства изобилия: без кофеина, чистая преданность Большому Коту. Днём пить не запрещено, но настоящий экстрим начинается после заката.",
            ["item.adrenaline.q1"] = "Сырой адреналин",
            ["item.adrenaline.q2"] = "Стандартный адреналин",
            ["item.adrenaline.q3"] = "Очищенный адреналин",
            ["item.adrenaline.q4"] = "Чистый адреналин",
            ["facts.adrenaline"] = "Вампиризм {0}% от фактического урона из оружия/лука/ближнего боя по живым врагам (лимит {1} ХП/с; без взрывчатки, огня, вертолёта и танка); расход еды -{2} и воды -{3} каждые 5 с",
            ["adrenaline.row"] = "Вампиризм {0}% (лимит {1} ХП/с) · Ускоренный расход еды и воды",
            ["msg.adrenaline.summary"] = "Боевой вампиризм (расход еды и воды)",
            ["msg.adrenaline.warning60"] = "«{drug_name}» закончится через 60 с — найдите укрытие и пополните ХП и воду.",
            ["msg.adrenaline.warning15"] = "«{drug_name}» закончится через 15 с!",
            ["msg.adrenaline.q1.description"] = "Сердце колотится, будто только что стащил рыбку. Надо стрелять, пока прёт — правда, во рту уже пересохло.",
            ["msg.adrenaline.q2.description"] = "Попал — подлечился, чем дольше бой, тем бодрее. Один минус: на полпути к Нефтянке хочется съесть двух жареных медведей.",
            ["msg.adrenaline.q3.description"] = "Боевой спецзаказ Министерства мира. Пока ствол горячий, полоска ХП не падает — только флягу не забудь, мяу.",
            ["msg.adrenaline.q4.description"] = "Пульс 240 и растёт. В перестрелке ХП только прибавляется — зато желудок уже бьёт во все колокола.",
            ["item.half_step.q1"] = "Сырая «Улыбка на полшага»",
            ["item.half_step.q2"] = "Стандартная «Улыбка на полшага»",
            ["item.half_step.q3"] = "Очищенная «Улыбка на полшага»",
            ["item.half_step.q4"] = "Чистая «Улыбка на полшага»",
            ["facts.half_step"] = "Снижает боевой урон на {0}% стоя на месте; при движении, прыжке, плавании или в транспорте падает до {1}% (без падения, утопления, суицида и среды)",
            ["half_step.row"] = "Стоя -{0}% урона · В движении/транспорте -{1}%",
            ["msg.half_step.summary"] = "Снижение урона стоя на месте",
            ["msg.half_step.warning60"] = "«{drug_name}» закончится через 60 с — пора отрывать ноги от земли и искать укрытие.",
            ["msg.half_step.warning15"] = "«{drug_name}» закончится через 15 с — броня скоро спадёт!",
            ["msg.half_step.q1.description"] = "Незаменимая штука для обороны. Не сходи с места — и пули будут лишь щекотать.",
            ["msg.half_step.q2.description"] = "Присел на лестнице Нефтянки и впитал целый магазин — главное, ни полшага в сторону, мяу.",
            ["msg.half_step.q3.description"] = "Каменный рецепт Министерства любви. Стоишь — крепок как МВК-стена; побежал — снова хрупкий как бумага.",
            ["msg.half_step.q4.description"] = "Ни шагу, ни смешка, ни миникоптера — и я с каменной мордой выдержу даже залп ракет с вертолёта.",
            ["half_step.laugh.1"] = "[Уведомление Министерства любви] Зафиксирован смех под действием «Улыбки на полшага». С учётом примерного поведения детонация отложена — немедленно верните каменное выражение лица.",
            ["half_step.laugh.2"] = "[Поправка Министерства правды] Вы только что не смеялись. Сообщение занесено в архив как «плановый лицевой тик», чтобы не приводить в исполнение пункт о мгновенной детонации.",
            ["half_step.laugh.3"] = "[Сводка Министерства мира] Серьёзнее! Смех в чате под «Улыбкой на полшага» уже зафиксирован учёными как боевая провокация."
        };

        // Exact names of previously issued shop items, scoped to the same item ID.
        private static readonly Dictionary<string, string> LegacyRussianNames = new Dictionary<string, string>
        {
            ["night_vision.q1"] = "Грубый LSD",
            ["night_vision.q2"] = "Станд. LSD",
            ["night_vision.q3"] = "Очищ. LSD",
            ["night_vision.q4"] = "Чистый LSD",
            ["deep_breath.q1"] = "Грубый жидкий O2",
            ["deep_breath.q3"] = "Очищ. жидкий O2",
            ["deep_breath.q4"] = "Чистый жидкий O2",
            ["blue_small.q1"] = "Мал. синяя Q1",
            ["blue_small.q2"] = "Мал. синяя Q2",
            ["blue_small.q3"] = "Мал. синяя Q3",
            ["blue_small.q4"] = "Мал. синяя Q4",
            ["blue_mid.q1"] = "Сред. синяя Q1",
            ["blue_mid.q2"] = "Сред. синяя Q2",
            ["blue_mid.q3"] = "Сред. синяя Q3",
            ["blue_mid.q4"] = "Сред. синяя Q4",
            ["blue_large.q1"] = "Бол. синяя Q1",
            ["blue_large.q2"] = "Бол. синяя Q2",
            ["blue_large.q3"] = "Бол. синяя Q3",
            ["blue_large.q4"] = "Бол. синяя Q4",
            ["huazi.q1"] = "Сигарета Q1",
            ["huazi.q2"] = "Сигарета Q2",
            ["huazi.q3"] = "Сигарета Q3",
            ["huazi.q4"] = "Сигарета Q4",
            ["durability.q1"] = "Грубый клей 502",
            ["durability.q2"] = "Станд. клей 502",
            ["durability.q3"] = "Очищ. клей 502",
            ["durability.q4"] = "Чистый клей 502"
        };

        private static readonly string[] KnownItemNameLanguages = { "en", "zh-CN", "zh", "ru" };

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(DefaultEn, this, "en");
            lang.RegisterMessages(DefaultZh, this, "zh-CN");
            lang.RegisterMessages(DefaultZh, this, "zh");
            lang.RegisterMessages(DefaultRu, this, "ru");
        }

        private string PlayerLanguage(string userId)
        {
            string code = lang.GetLanguage(userId) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return code == "zh" ? "zh" : "zh-CN";
            return "en";
        }

        private string ItemDisplayName(BasePlayer player, string itemId) =>
            ItemDisplayName(player?.UserIDString, itemId);

        private string ItemDisplayName(string userId, string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return "";
            if (itemsById.TryGetValue(itemId, out var itemDef) && !itemDef.IsCustom)
            {
                var nativeDef = ItemManager.FindItemDefinition(itemDef.NativeShortname);
                string token = nativeDef?.displayName?.token;
                if (!string.IsNullOrEmpty(token))
                {
                    string pLang = string.IsNullOrEmpty(userId) ? "en" : PlayerLanguage(userId);
                    string rustLang = pLang == "zh" || pLang == "zh-CN" ? "zh-CN" : (pLang == "ru" ? "ru" : Translate.ValidateServerLanguage(pLang));
                    string translated = Translate.GetServerTranslation(token, rustLang);
                    if (!string.IsNullOrEmpty(translated)) return translated;
                }
            }
            string key = "item." + itemId;
            if (!string.IsNullOrEmpty(userId))
            {
                string localized = lang.GetMessageByLanguage(key, this, PlayerLanguage(userId));
                if (!string.IsNullOrEmpty(localized) && localized != key)
                    return localized;
            }
            return itemsById.TryGetValue(itemId, out var def) && !string.IsNullOrEmpty(def.DisplayName)
                ? def.DisplayName
                : itemId;
        }

        private string NeutralItemDisplayName(ItemDef def)
        {
            if (def == null) return "";
            string key = "item." + def.ItemId;
            string en = lang.GetMessageByLanguage(key, this, "en");
            return string.IsNullOrEmpty(en) || en == key || en == def.DisplayName
                ? def.DisplayName
                : $"{en} / {def.DisplayName}";
        }

        private static BasePlayer ResolveItemOwner(Item item, ItemContainer container = null)
        {
            BasePlayer owner = item?.GetOwnerPlayer();
            if (owner == null && container != null)
                owner = container.GetOwnerPlayer() ?? (container.entityOwner as BasePlayer);
            if (owner != null && (owner.IsNpc || !owner.userID.IsSteamId()))
                return null;
            return owner;
        }

        private string ExpectedItemName(Item item, ItemDef def, BasePlayer owner)
        {
            string baseName = owner != null ? ItemDisplayName(owner, def.ItemId) : NeutralItemDisplayName(def);
            if (smokingByItemId.TryGetValue(def.ItemId, out var smoke))
                return SmokingDisplayName(item, baseName, smoke);
            if (def.ItemId == WholeInhaleItemId)
                return WholeInhaleDisplayName(item, baseName);
            return baseName;
        }

        private bool MatchesAllowedBaseName(Item actual, string candidateBase, SmokingProfileDef smoke)
        {
            if (string.IsNullOrEmpty(candidateBase)) return false;
            if (smoke == null)
                return string.Equals(actual.name, candidateBase, StringComparison.Ordinal);
            return string.Equals(actual.name, candidateBase, StringComparison.Ordinal) ||
                   string.Equals(actual.name, SmokingDisplayName(actual, candidateBase, smoke), StringComparison.Ordinal);
        }

        private bool IsAllowedCustomItemName(Item actual, ItemDef def, SmokingProfileDef smoke)
        {
            if (actual == null || def == null || string.IsNullOrEmpty(actual.name)) return false;
            if (MatchesAllowedBaseName(actual, def.DisplayName, smoke)) return true;
            if (MatchesAllowedBaseName(actual, NeutralItemDisplayName(def), smoke)) return true;
            if (LegacyRussianNames.TryGetValue(def.ItemId, out string legacy) && MatchesAllowedBaseName(actual, legacy, smoke))
                return true;

            BasePlayer owner = ResolveItemOwner(actual, actual.parent);
            if (owner != null && MatchesAllowedBaseName(actual, ItemDisplayName(owner, def.ItemId), smoke))
                return true;

            string key = "item." + def.ItemId;
            for (int i = 0; i < KnownItemNameLanguages.Length; i++)
            {
                string localized = lang.GetMessageByLanguage(key, this, KnownItemNameLanguages[i]);
                if (localized != key && MatchesAllowedBaseName(actual, localized, smoke))
                    return true;
            }
            return false;
        }

        private string L(BasePlayer player, string key, params object[] args)
        {
            string text = lang.GetMessageByLanguage(key, this, PlayerLanguage(player?.UserIDString));
            return args == null || args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
        }

        #endregion

        #region Config Models

        private sealed class PluginConfig
        {
            [JsonProperty("schema_version")] public int SchemaVersion = 1;
            [JsonProperty("settings")] public SettingsConfig Settings = new SettingsConfig();
            [JsonProperty("items", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<ItemDef> Items = new List<ItemDef>();
            [JsonProperty("drugs", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<DrugDef> Drugs = new List<DrugDef>();
            [JsonProperty("drug_effects", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<DrugEffectDef> DrugEffects = new List<DrugEffectDef>();
            [JsonProperty("recipes", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<RecipeDef> Recipes = new List<RecipeDef>();
            [JsonProperty("recipe_inputs", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<RecipeInputDef> RecipeInputs = new List<RecipeInputDef>();
            [JsonProperty("buff_ui_profiles", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<UiProfileDef> BuffUiProfiles = new List<UiProfileDef>();
            [JsonProperty("buff_reminders", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<ReminderDef> BuffReminders = new List<ReminderDef>();
            [JsonProperty("messages", ObjectCreationHandling = ObjectCreationHandling.Replace)] public Dictionary<string, string> Messages = new Dictionary<string, string>(StringComparer.Ordinal);
            [JsonProperty("material_sources", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<MaterialSourceDef> MaterialSources = new List<MaterialSourceDef>();
            [JsonProperty("crop_biomes", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<CropBiomeDef> CropBiomes = new List<CropBiomeDef>();
            [JsonProperty("organ_targets", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<OrganTargetDef> OrganTargets = new List<OrganTargetDef>();
            [JsonProperty("loot_container_rules", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<LootContainerRuleDef> LootContainerRules = new List<LootContainerRuleDef>();
            [JsonProperty("loot_pool_entries", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<LootPoolEntryDef> LootPoolEntries = new List<LootPoolEntryDef>();
            [JsonProperty("smoking_profiles", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<SmokingProfileDef> SmokingProfiles = new List<SmokingProfileDef>();
            [JsonProperty("pickup_reward_rules", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<PickupRuleDef> PickupRewardRules = new List<PickupRuleDef>();
            [JsonProperty("respawn_profiles", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<RespawnProfileDef> RespawnProfiles = new List<RespawnProfileDef>();
            [JsonProperty("durability_targets", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<DurabilityTargetDef> DurabilityTargets = new List<DurabilityTargetDef>();
            [JsonProperty("heart_rescue_profiles", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<HeartRescueProfileDef> HeartRescueProfiles = new List<HeartRescueProfileDef>();
        }

        private sealed class SettingsConfig
        {
            [JsonProperty("enabled")] public bool Enabled;
            [JsonProperty("require_pve_plugins")] public bool RequirePvePlugins = true;
            [JsonProperty("plant_base_amount")] public int PlantBaseAmount = 2;
            [JsonProperty("plant_h_gene_bonus")] public int PlantHGeneBonus = 1;
            [JsonProperty("tool_max_condition")] public float ToolMaxCondition = 100f;
            [JsonProperty("tool_hit_condition_cost")] public float ToolHitConditionCost = 1f;
            [JsonProperty("organ_progress_seconds")] public float OrganProgressSeconds = 300f;
            [JsonProperty("effect_tick_seconds")] public float EffectTickSeconds = 1f;
            [JsonProperty("effect_save_seconds")] public float EffectSaveSeconds = 30f;

            // Secondhand smoke, Whole-Inhale 2.0, and Sauced Cigarette Butt
            [JsonProperty("secondhand_smoke_enabled")] public bool SecondhandSmokeEnabled = true;
            [JsonProperty("secondhand_smoke_radius")] public float SecondhandSmokeRadius = 6f;
            [JsonProperty("secondhand_smoke_heal_ratio")] public float SecondhandSmokeHealRatio = 0.35f;
            [JsonProperty("whole_inhale_max_uses")] public int WholeInhaleMaxUses = 20;
            [JsonProperty("whole_inhale_min_puffs")] public int WholeInhaleMinPuffs = 2;
            [JsonProperty("whole_inhale_heal_multiplier")] public float WholeInhaleHealMultiplier = 1.2f;
            [JsonProperty("whole_inhale_dizziness_seconds")] public float WholeInhaleDizzinessSeconds = 8f;
            [JsonProperty("whole_inhale_cooldown_seconds")] public float WholeInhaleCooldownSeconds = 6f;
            [JsonProperty("butt_cooldown_seconds")] public float ButtCooldownSeconds = 3f;
            [JsonProperty("butt_ketchup_weight")] public float ButtKetchupWeight = 50f;
            [JsonProperty("butt_ketchup_calories")] public float ButtKetchupCalories = 80f;
            [JsonProperty("butt_ketchup_dizzy_reduce_seconds")] public float ButtKetchupDizzyReduceSeconds = 4f;
            [JsonProperty("butt_chili_weight")] public float ButtChiliWeight = 30f;
            [JsonProperty("butt_chili_calories")] public float ButtChiliCalories = 60f;
            [JsonProperty("butt_chili_dizzy_reduce_seconds")] public float ButtChiliDizzyReduceSeconds = 4f;
            [JsonProperty("butt_wasabi_weight")] public float ButtWasabiWeight = 20f;
            [JsonProperty("butt_wasabi_hydration_cost")] public float ButtWasabiHydrationCost = 15f;

            // Heart Rescue Pill (passive lethal interception)
            [JsonProperty("heart_rescue_broadcast_failure")] public bool HeartRescueBroadcastFailure = true;
            [JsonProperty("heart_rescue_scan_backpack")] public bool HeartRescueScanBackpack = false;
            [JsonProperty("heart_rescue_block_attack_during_invuln")] public bool HeartRescueBlockAttackDuringInvuln = false;

            // Overtime Brew (day/night loot-only gathering drink)
            [JsonProperty("overtime_enabled")] public bool OvertimeEnabled = true;
            [JsonProperty("overtime_tree_drop_chance")] public float OvertimeTreeDropChance = 0.04f;
            [JsonProperty("overtime_ore_drop_chance")] public float OvertimeOreDropChance = 0.05f;
            [JsonProperty("overtime_night_gather_speed_multiplier")] public float OvertimeNightGatherSpeedMultiplier = 1.8f;
            [JsonProperty("overtime_calories_per_5s")] public float OvertimeCaloriesPer5s = 3f;
            [JsonProperty("overtime_hydration_per_5s")] public float OvertimeHydrationPer5s = 4f;
            [JsonProperty("overtime_night_coin_chance")] public float OvertimeNightCoinChance = 0.25f;
            [JsonProperty("overtime_night_coin_amount")] public double OvertimeNightCoinAmount = 0.5;
            [JsonProperty("overtime_gather_tools", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> OvertimeGatherTools = new List<string>
            {
                "rock", "stonehatchet", "stone.pickaxe", "hatchet", "pickaxe",
                "axe.salvaged", "icepick.salvaged", "chainsaw", "jackhammer", "hammer.salvaged"
            };

            // Starter sample pills & contextual one-shot usage hints
            [JsonProperty("starter_sample_enabled")] public bool StarterSampleEnabled = true;
            [JsonProperty("starter_sample_lsd_id")] public string StarterSampleLsdId = "night_vision.q1";
            [JsonProperty("starter_sample_blue_id")] public string StarterSampleBlueId = "blue_small.q1";

            // Half-Step Smile (stand-still damage reduction + laugh easter egg)
            [JsonProperty("half_step_stand_max_speed")] public float HalfStepStandMaxSpeed = 0.35f;
            [JsonProperty("half_step_laugh_cooldown_seconds")] public float HalfStepLaughCooldownSeconds = 30f;
        }

        private sealed class ItemDef
        {
            [JsonProperty("item_id")] public string ItemId = "";
            [JsonProperty("display_name")] public string DisplayName = "";
            [JsonProperty("identity_kind")] public string IdentityKind = "custom";
            [JsonProperty("native_shortname")] public string NativeShortname = "";
            [JsonProperty("skin_id")] public ulong SkinId;
            [JsonProperty("stack_limit")] public int StackLimit = 1;
            [JsonProperty("material_grade")] public int MaterialGrade;
            [JsonProperty("icon_key")] public string IconKey = "";
            [JsonProperty("description_key")] public string DescriptionKey = "";
            [JsonProperty("menu_family")] public string MenuFamily = "";

            [JsonIgnore] public bool IsCustom => string.Equals(IdentityKind, "custom", StringComparison.Ordinal);
        }

        private sealed class DrugDef
        {
            [JsonProperty("drug_id")] public string DrugId = "";
            [JsonProperty("item_id")] public string ItemId = "";
            [JsonProperty("group_id")] public string GroupId = "";
            [JsonProperty("strength_rank")] public int StrengthRank;
            [JsonProperty("quality_rank")] public int QualityRank;
            [JsonProperty("duration_seconds")] public int DurationSeconds;
            [JsonProperty("ui_profile_id")] public string UiProfileId = "";
            [JsonProperty("source_policy")] public string SourcePolicy = "normal";

            [JsonIgnore] public List<DrugEffectDef> Effects = new List<DrugEffectDef>();
        }

        private sealed class DrugEffectDef
        {
            [JsonProperty("effect_id")] public string EffectId = "";
            [JsonProperty("drug_id")] public string DrugId = "";
            [JsonProperty("effect_kind")] public string EffectKind = "";
            [JsonProperty("numeric_value")] public float NumericValue;
            [JsonProperty("mode")] public string Mode = "";
        }

        private sealed class RecipeDef
        {
            [JsonProperty("recipe_id")] public string RecipeId = "";
            [JsonProperty("output_item_id")] public string OutputItemId = "";
            [JsonProperty("output_count")] public int OutputCount = 1;

            [JsonIgnore] public List<RecipeInputDef> Inputs = new List<RecipeInputDef>();
            [JsonIgnore] public string Family = "";
        }

        private sealed class RecipeInputDef
        {
            [JsonProperty("recipe_id")] public string RecipeId = "";
            [JsonProperty("input_item_id")] public string InputItemId = "";
            [JsonProperty("amount")] public int Amount = 1;
        }

        private sealed class UiProfileDef
        {
            [JsonProperty("profile_id")] public string ProfileId = "";
            [JsonProperty("allow_cancel")] public bool AllowCancel;
            [JsonProperty("confirm_cancel")] public bool ConfirmCancel;
            [JsonProperty("cancel_title_key")] public string CancelTitleKey = "";
            [JsonProperty("cancel_body_key")] public string CancelBodyKey = "";
            [JsonProperty("summary_key")] public string SummaryKey = "";

            [JsonIgnore] public List<ReminderDef> Reminders = new List<ReminderDef>();
        }

        private sealed class ReminderDef
        {
            [JsonProperty("reminder_id")] public string ReminderId = "";
            [JsonProperty("profile_id")] public string ProfileId = "";
            [JsonProperty("seconds_before_end")] public int SecondsBeforeEnd;
            [JsonProperty("message_key")] public string MessageKey = "";
        }

        private sealed class MaterialSourceDef
        {
            [JsonProperty("rule_id")] public string RuleId = "";
            [JsonProperty("event_kind")] public string EventKind = "";
            [JsonProperty("target_key")] public string TargetKey = "";
            [JsonProperty("monument_key")] public string MonumentKey = "";
            [JsonProperty("item_id")] public string ItemId = "";
            [JsonProperty("amount")] public int Amount = 1;
            [JsonProperty("chance")] public float Chance = 1f;
            [JsonProperty("progress_threshold")] public float? ProgressThreshold;
            [JsonProperty("adult_only")] public bool AdultOnly;
            [JsonProperty("enabled")] public bool Enabled = true;
        }

        private sealed class CropBiomeDef
        {
            [JsonProperty("crop_id")] public string CropId = "";
            [JsonProperty("green_grade")] public int GreenGrade = 1;
            [JsonProperty("jungle_grade")] public int JungleGrade = 1;
            [JsonProperty("desert_grade")] public int DesertGrade = 1;
            [JsonProperty("snow_grade")] public int SnowGrade = 1;

            public int GradeForBiome(string biome)
            {
                switch (biome)
                {
                    case "green": return GreenGrade;
                    case "jungle": return JungleGrade;
                    case "desert": return DesertGrade;
                    case "snow": return SnowGrade;
                    default: return 1;
                }
            }
        }

        private sealed class OrganTargetDef
        {
            [JsonProperty("target_prefab")] public string TargetPrefab = "";
            [JsonProperty("heart_item_id")] public string HeartItemId = "";
            [JsonProperty("required_hits")] public int RequiredHits = 3;
            [JsonProperty("adult_only")] public bool AdultOnly;
            [JsonProperty("enabled")] public bool Enabled = true;
        }

        private sealed class LootContainerRuleDef
        {
            [JsonProperty("rule_id")] public string RuleId = "";
            [JsonProperty("target_prefab")] public string TargetPrefab = "";
            [JsonProperty("location_kind")] public string LocationKind = "any";
            [JsonProperty("pool_id")] public string PoolId = "";
            [JsonProperty("chance")] public float Chance;
            [JsonProperty("selection_mode")] public string SelectionMode = "weighted_one";
            [JsonProperty("enabled")] public bool Enabled = true;
        }

        private sealed class LootPoolEntryDef
        {
            [JsonProperty("pool_id")] public string PoolId = "";
            [JsonProperty("entry_id")] public string EntryId = "";
            [JsonProperty("item_id")] public string ItemId = "";
            [JsonProperty("amount")] public int Amount = 1;
            [JsonProperty("weight")] public float Weight = 1f;
        }

        private sealed class SmokingProfileDef
        {
            [JsonProperty("item_id")] public string ItemId = "";
            [JsonProperty("heal_per_puff")] public float HealPerPuff;
            [JsonProperty("puffs_per_item")] public int PuffsPerItem = 8;
            [JsonProperty("max_condition")] public float MaxCondition = 100f;
            [JsonProperty("puff_interval_seconds")] public float PuffIntervalSeconds = 4f;
            [JsonProperty("dizziness_seconds")] public float DizzinessSeconds = 4f;
        }

        private sealed class PickupRuleDef
        {
            [JsonProperty("rule_id")] public string RuleId = "";
            [JsonProperty("target_prefab")] public string TargetPrefab = "";
            [JsonProperty("pool_id")] public string PoolId = "";
            [JsonProperty("enabled")] public bool Enabled = true;
        }

        private sealed class RespawnProfileDef
        {
            [JsonProperty("item_id")] public string ItemId = "";
            [JsonProperty("use_message_key")] public string UseMessageKey = "";
            [JsonProperty("respawn_message_key")] public string RespawnMessageKey = "";
        }

        private sealed class DurabilityTargetDef
        {
            [JsonProperty("native_shortname")] public string NativeShortname = "";
            [JsonProperty("reduce_wear")] public bool ReduceWear;
            [JsonProperty("allow_repair")] public bool AllowRepair;
        }

        private sealed class HeartRescueProfileDef
        {
            [JsonProperty("item_id")] public string ItemId = "";
            [JsonProperty("quality_rank")] public int QualityRank = 1;
            [JsonProperty("trigger_chance")] public float TriggerChance = 1f;
            [JsonProperty("heal_fraction")] public float HealFraction = 0.25f;
            [JsonProperty("min_heal_health")] public float MinHealHealth = 50f;
            [JsonProperty("invuln_seconds")] public float InvulnSeconds = 5f;
            [JsonProperty("cooldown_seconds")] public float CooldownSeconds = 180f;
            [JsonProperty("clear_hazards")] public bool ClearHazards;
        }

        #endregion

        #region Persistent State Models

        private sealed class ZaoPillsState
        {
            public int Version = 2;
            public string WipeId = "";
            public Dictionary<ulong, Dictionary<string, ActiveDrug>> Effects = new Dictionary<ulong, Dictionary<string, ActiveDrug>>();
            public Dictionary<ulong, PendingRespawn> PendingRespawns = new Dictionary<ulong, PendingRespawn>();
            public Dictionary<ulong, string> PendingRespawnRefunds = new Dictionary<ulong, string>();
            public Dictionary<ulong, int> PendingCatalystPickups = new Dictionary<ulong, int>();
            public HashSet<ulong> CultivatedPlants = new HashSet<ulong>();
            public HashSet<ulong> SettledPlants = new HashSet<ulong>();
            public HashSet<ulong> SettledCorpses = new HashSet<ulong>();
            public HashSet<ulong> SettledLoot = new HashSet<ulong>();
            public HashSet<ulong> SettledCatalystCrates = new HashSet<ulong>();
            public HashSet<ulong> GuidedPlayers = new HashSet<ulong>();
            public HashSet<ulong> StarterSamplesGranted = new HashSet<ulong>();
            public HashSet<ulong> NightLsdHinted = new HashSet<ulong>();
            public HashSet<ulong> CombatBlueHinted = new HashSet<ulong>();
            public Dictionary<ulong, CorpseSource> CorpseSources = new Dictionary<ulong, CorpseSource>();
            public long ReloadHealthSavedAtUnix;
            public Dictionary<ulong, float> ReloadSavedHealth = new Dictionary<ulong, float>();
        }

        private sealed class ActiveDrug
        {
            public string InstanceId;
            public string DrugId;
            public string ItemId;
            public string GroupId;
            public string DisplayName;
            public string DescriptionKey;
            public string UiProfile;
            public int Strength;
            public int Quality;
            public double Remaining;
            public float MaxHealth;
            public bool FreeBreathing;
            public bool FreeSleepBags;
            public int MoodCalmTier;
            public bool OvertimeShift;
            public string VisionMode;
            public float DurabilityReduction;
            public float DurabilityRepairFraction;
            public double DurabilityRepairPhase;
            public float LifestealRatio;
            public float LifestealCapPerSec;
            public float LifestealCaloriesPer5s;
            public float LifestealHydrationPer5s;
            public float DamageReductionStand;
            public float DamageReductionMove;
            [JsonIgnore] public double OvertimeRegenPhase;
            [JsonIgnore] public double LifestealDrainPhase;
            public HashSet<string> RemindersSent = new HashSet<string>();
        }

        private struct AdrenalineCache
        {
            public float Ratio;
            public float CapPerSec;
        }

        private struct HalfStepCache
        {
            public float StandReduction;
            public float MoveReduction;
        }

        private sealed class PendingLifestealTarget
        {
            public BaseCombatEntity Entity;
            public float StartHp;
            public float TotalExpected;
            public Dictionary<ulong, float> Attackers = new Dictionary<ulong, float>();
        }

        private sealed class PendingRespawn
        {
            public string ItemId;
            public string LifeId;
            public float? SavedHealth;
            public float? SavedCalories;
            public float? SavedHydration;
        }

        private sealed class CorpseSource
        {
            public string Prefab;
            public bool Adult;
            public ulong Owner;
        }

        #endregion

        #region Runtime Indexes & State

        private readonly struct ItemKey : IEquatable<ItemKey>
        {
            public readonly string Shortname;
            public readonly ulong Skin;

            public ItemKey(string shortname, ulong skin)
            {
                Shortname = shortname ?? "";
                Skin = skin;
            }

            public bool Equals(ItemKey other) => Skin == other.Skin && string.Equals(Shortname, other.Shortname, StringComparison.Ordinal);
            public override bool Equals(object obj) => obj is ItemKey other && Equals(other);
            public override int GetHashCode()
            {
                unchecked { return (StringComparer.Ordinal.GetHashCode(Shortname) * 397) ^ Skin.GetHashCode(); }
            }
        }

        private PluginConfig config = new PluginConfig();
        private JObject rawConfig = new JObject();
        private ZaoPillsState state = new ZaoPillsState();

        private bool configValid;
        private bool stateLoadFailed;
        private bool coreStarted;
        private bool ready;
        private bool stateDirty;
        private bool patchesReady;
        private bool sleepBagReady;
        private bool durabilityReady;
        private bool inputSubscribed;
        private float serverReadyTime;

        // Pre-indexed config lookup tables (O(1), zero runtime LINQ)
        private readonly Dictionary<string, ItemDef> itemsById = new Dictionary<string, ItemDef>(StringComparer.Ordinal);
        private readonly Dictionary<ItemKey, ItemDef> customByKey = new Dictionary<ItemKey, ItemDef>();
        private readonly HashSet<ulong> customSkins = new HashSet<ulong>();
        private readonly Dictionary<string, ItemDef> vanillaByShortname = new Dictionary<string, ItemDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, DrugDef> drugsById = new Dictionary<string, DrugDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, DrugDef> drugsByItemId = new Dictionary<string, DrugDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, RecipeDef> recipesById = new Dictionary<string, RecipeDef>(StringComparer.Ordinal);
        private readonly List<RecipeDef> orderedRecipes = new List<RecipeDef>();
        private readonly List<string> orderedFamilies = new List<string>();
        private readonly Dictionary<string, List<RecipeDef>> recipesByFamily = new Dictionary<string, List<RecipeDef>>(StringComparer.Ordinal);
        private readonly HashSet<string> stationVanillaShortnames = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, UiProfileDef> uiProfilesById = new Dictionary<string, UiProfileDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, SmokingProfileDef> smokingByItemId = new Dictionary<string, SmokingProfileDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, RespawnProfileDef> respawnByItemId = new Dictionary<string, RespawnProfileDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, HeartRescueProfileDef> heartRescueByItemId = new Dictionary<string, HeartRescueProfileDef>(StringComparer.Ordinal);
        private readonly List<HeartRescueProfileDef> orderedHeartRescueProfiles = new List<HeartRescueProfileDef>();
        private readonly Dictionary<string, DurabilityTargetDef> durabilityByShortname = new Dictionary<string, DurabilityTargetDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, CropBiomeDef> cropBiomesById = new Dictionary<string, CropBiomeDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, OrganTargetDef> organTargetsByPrefab = new Dictionary<string, OrganTargetDef>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<MaterialSourceDef>> nodeStageRules = new Dictionary<string, List<MaterialSourceDef>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<MaterialSourceDef>> groundCollectRules = new Dictionary<string, List<MaterialSourceDef>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<MaterialSourceDef>> corpseHarvestRules = new Dictionary<string, List<MaterialSourceDef>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MaterialSourceDef> fishGutRules = new Dictionary<string, MaterialSourceDef>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<MaterialSourceDef>> underwaterUntieRules = new Dictionary<string, List<MaterialSourceDef>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<LootPoolEntryDef>> lootPoolsById = new Dictionary<string, List<LootPoolEntryDef>>(StringComparer.Ordinal);
        private readonly HashSet<string> catalystPoolIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<LootContainerRuleDef>> normalLootRulesByPrefab = new Dictionary<string, List<LootContainerRuleDef>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<LootContainerRuleDef>> catalystLootRulesByPrefab = new Dictionary<string, List<LootContainerRuleDef>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PickupRuleDef> pickupRulesByPrefab = new Dictionary<string, PickupRuleDef>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, uint> iconCrcs = new Dictionary<string, uint>(StringComparer.Ordinal);

        // Flat O(1) hot-path caches for Harmony patches & hooks
        private readonly Dictionary<ulong, float> maxHealthOverrides = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> freeBreathingPlayers = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> visionPlayers = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> sleepBagPlayers = new HashSet<ulong>();
        private readonly HashSet<ulong> durabilityPlayers = new HashSet<ulong>();
        private readonly Dictionary<ulong, int> moodCalmPlayers = new Dictionary<ulong, int>();
        private readonly Dictionary<ulong, AdrenalineCache> adrenalinePlayers = new Dictionary<ulong, AdrenalineCache>();
        private readonly Dictionary<ulong, double> adrenalineWindowStart = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, float> adrenalineWindowHealed = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, PendingLifestealTarget> adrenalinePendingTargets = new Dictionary<ulong, PendingLifestealTarget>();
        private bool adrenalineFlushScheduled;
        private readonly Dictionary<ulong, HalfStepCache> halfStepPlayers = new Dictionary<ulong, HalfStepCache>();
        private readonly Dictionary<ulong, double> halfStepLaughCooldownUntil = new Dictionary<ulong, double>();
        private readonly List<string> advanceGroupKeysBuffer = new List<string>(8);
        private readonly HashSet<ulong> overtimePlayers = new HashSet<ulong>();
        private readonly HashSet<string> overtimeGatherTools = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<ulong> overtimeSettledNodes = new HashSet<ulong>();
        private bool? lastOvertimeNight;
        private readonly HashSet<ulong> dizzyPlayers = new HashSet<ulong>();
        private readonly HashSet<ulong> smokingWatchers = new HashSet<ulong>();
        private readonly HashSet<ulong> catClawHolders = new HashSet<ulong>();
        private readonly Dictionary<ulong, double> buttCooldowns = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, double> heartRescueInvulnUntil = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, double> heartRescueCooldownUntil = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, string> heartRescueLastItemId = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> heartRescueFailedWhileWounded = new HashSet<ulong>();
        private readonly Dictionary<ulong, int> heartRescueCooldownNotifiedFrame = new Dictionary<ulong, int>();
        private readonly HashSet<ulong> pendingNightHintPlayers = new HashSet<ulong>();
        private readonly HashSet<ulong> pendingCombatHintPlayers = new HashSet<ulong>();

        // Timers & environment reference
        private EnvSync envSync;
        private Timer effectTickTimer;
        private Timer saveTimer;
        private Timer smokingTimer;
        private Timer retryTimer;
        private Timer pruneTimer;
        private int nvgItemId = -1;

        private string CurrentWipeKey()
        {
            if (!string.IsNullOrEmpty(SaveRestore.WipeId)) return SaveRestore.WipeId;
            return SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + ":" + World.Seed + ":" + World.Size;
        }

        private bool ProtectionReady()
        {
            return !config.Settings.RequirePvePlugins ||
                (TruePVE != null && TruePVE.IsLoaded && PreventLooting != null && PreventLooting.IsLoaded);
        }

        #endregion

        #region Config Loading & Indexing

        protected override void LoadDefaultConfig()
        {
            var blank = new JObject
            {
                ["schema_version"] = 1,
                ["settings"] = new JObject { ["enabled"] = false }
            };
            Config.WriteObject(blank, true);
            PrintWarning("请从 config-templates/zao-pills 生成完整配置；默认配置不启用生产玩法。");
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                var candidate = Config.ReadObject<JObject>();
                ApplyConfig(candidate);
            }
            catch (Exception ex)
            {
                PrintError("配置校验失败：" + ex.Message);
                if (configValid) return;
                try
                {
                    if (Interface.Oxide.DataFileSystem.ExistsDatafile(LastValidConfigPath))
                    {
                        var fallback = Interface.Oxide.DataFileSystem.ReadObject<JObject>(LastValidConfigPath);
                        ApplyConfig(fallback);
                        PrintWarning("已恢复上一份有效配置。");
                    }
                }
                catch
                {
                    configValid = false;
                }
            }
        }

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        private void ApplyConfig(JObject candidate)
        {
            Require(candidate != null, "配置为空");
            var parsed = candidate.ToObject<PluginConfig>();
            Require(parsed != null && parsed.SchemaVersion == 1 && parsed.Settings != null, "不支持的配置结构或 schema_version");

            if (parsed.Items == null) parsed.Items = new List<ItemDef>();
            if (parsed.Drugs == null) parsed.Drugs = new List<DrugDef>();
            if (parsed.DrugEffects == null) parsed.DrugEffects = new List<DrugEffectDef>();
            if (parsed.Recipes == null) parsed.Recipes = new List<RecipeDef>();
            if (parsed.RecipeInputs == null) parsed.RecipeInputs = new List<RecipeInputDef>();
            if (parsed.BuffUiProfiles == null) parsed.BuffUiProfiles = new List<UiProfileDef>();
            if (parsed.BuffReminders == null) parsed.BuffReminders = new List<ReminderDef>();
            if (parsed.Messages == null) parsed.Messages = new Dictionary<string, string>(StringComparer.Ordinal);
            if (parsed.MaterialSources == null) parsed.MaterialSources = new List<MaterialSourceDef>();
            if (parsed.CropBiomes == null) parsed.CropBiomes = new List<CropBiomeDef>();
            if (parsed.OrganTargets == null) parsed.OrganTargets = new List<OrganTargetDef>();
            if (parsed.LootContainerRules == null) parsed.LootContainerRules = new List<LootContainerRuleDef>();
            if (parsed.LootPoolEntries == null) parsed.LootPoolEntries = new List<LootPoolEntryDef>();
            if (parsed.SmokingProfiles == null) parsed.SmokingProfiles = new List<SmokingProfileDef>();
            if (parsed.PickupRewardRules == null) parsed.PickupRewardRules = new List<PickupRuleDef>();
            if (parsed.RespawnProfiles == null) parsed.RespawnProfiles = new List<RespawnProfileDef>();
            if (parsed.DurabilityTargets == null) parsed.DurabilityTargets = new List<DurabilityTargetDef>();

            // Protect existing custom item identities across reloads
            JObject prior = configValid ? rawConfig : null;
            if (prior == null && Interface.Oxide.DataFileSystem.ExistsDatafile(LastValidConfigPath))
            {
                try { prior = Interface.Oxide.DataFileSystem.ReadObject<JObject>(LastValidConfigPath); }
                catch { prior = null; }
            }

            var nextItemsById = new Dictionary<string, ItemDef>(StringComparer.Ordinal);
            var nextCustomKeys = new HashSet<ItemKey>();
            foreach (var item in parsed.Items)
            {
                Require(item != null && !string.IsNullOrWhiteSpace(item.ItemId), "items 缺少 item_id");
                Require(!nextItemsById.ContainsKey(item.ItemId), "重复 item_id：" + item.ItemId);
                Require(item.IdentityKind == "custom" || item.IdentityKind == "vanilla", "未知 identity_kind：" + item.ItemId);
                Require(!string.IsNullOrWhiteSpace(item.NativeShortname) && !string.IsNullOrWhiteSpace(item.DisplayName), "物品缺少载体或名称：" + item.ItemId);
                Require(item.StackLimit > 0 && item.MaterialGrade >= 0 && item.MaterialGrade <= 4, "非法堆叠或品质：" + item.ItemId);
                Require(item.IsCustom ? item.SkinId > 0 : item.SkinId == 0, "原版/自定义皮肤标识冲突：" + item.ItemId);
                Require(nextCustomKeys.Add(new ItemKey(item.NativeShortname, item.SkinId)), "重复的载体与皮肤绑定：" + item.ItemId);
                nextItemsById.Add(item.ItemId, item);
            }

            if (prior != null && prior["items"] is JArray priorArr)
            {
                foreach (var row in priorArr.OfType<JObject>())
                {
                    if ((string)row["identity_kind"] != "custom") continue;
                    string prevId = (string)row["item_id"] ?? "";
                    string prevShort = (string)row["native_shortname"] ?? "";
                    ulong prevSkin = row["skin_id"]?.Value<ulong>() ?? 0UL;
                    if (!nextItemsById.TryGetValue(prevId, out var nextItem) || nextItem.SkinId != prevSkin || nextItem.NativeShortname != prevShort)
                        throw new InvalidOperationException("已存在的自定义物品身份不能删除或更换载体/皮肤：" + prevId);
                }
            }

            // Light structural reference validation (no hardcoded business rules)
            var uiProfileSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in parsed.BuffUiProfiles)
            {
                Require(p != null && !string.IsNullOrWhiteSpace(p.ProfileId), "buff_ui_profiles 缺少 profile_id");
                Require(uiProfileSet.Add(p.ProfileId), "重复 ui_profile_id：" + p.ProfileId);
            }

            var drugSet = new HashSet<string>(StringComparer.Ordinal);
            var drugItemSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in parsed.Drugs)
            {
                Require(d != null && !string.IsNullOrWhiteSpace(d.DrugId), "drugs 缺少 drug_id");
                Require(drugSet.Add(d.DrugId), "重复 drug_id：" + d.DrugId);
                Require(nextItemsById.TryGetValue(d.ItemId, out var item) && item.IsCustom && drugItemSet.Add(d.ItemId), "药品物品引用无效：" + d.DrugId);
                Require(d.DurationSeconds > 0 && uiProfileSet.Contains(d.UiProfileId), "药品时长或 UI 配置无效：" + d.DrugId);
            }

            foreach (var e in parsed.DrugEffects)
            {
                Require(e != null && drugSet.Contains(e.DrugId), "drug_effects 引用未知药品：" + e?.EffectId);
            }

            var recipeSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in parsed.Recipes)
            {
                Require(r != null && !string.IsNullOrWhiteSpace(r.RecipeId) && recipeSet.Add(r.RecipeId), "重复或空 recipe_id：" + r?.RecipeId);
                Require(nextItemsById.ContainsKey(r.OutputItemId) && r.OutputCount > 0, "非法配方输出：" + r.RecipeId);
            }

            foreach (var ri in parsed.RecipeInputs)
            {
                Require(ri != null && recipeSet.Contains(ri.RecipeId) && nextItemsById.ContainsKey(ri.InputItemId) && ri.Amount > 0, "非法配方原料：" + ri?.RecipeId);
            }

            // Publish validated config & build O(1) runtime indexes
            config = parsed;
            rawConfig = (JObject)candidate.DeepClone();
            RebuildConfigIndexes();
            configValid = true;
        }

        private void RebuildConfigIndexes()
        {
            itemsById.Clear();
            customByKey.Clear();
            customSkins.Clear();
            vanillaByShortname.Clear();
            drugsById.Clear();
            drugsByItemId.Clear();
            recipesById.Clear();
            orderedRecipes.Clear();
            orderedFamilies.Clear();
            recipesByFamily.Clear();
            stationVanillaShortnames.Clear();
            uiProfilesById.Clear();
            smokingByItemId.Clear();
            respawnByItemId.Clear();
            heartRescueByItemId.Clear();
            orderedHeartRescueProfiles.Clear();
            durabilityByShortname.Clear();
            overtimeGatherTools.Clear();
            if (config.Settings.OvertimeGatherTools != null)
            {
                for (int i = 0; i < config.Settings.OvertimeGatherTools.Count; i++)
                {
                    string sn = config.Settings.OvertimeGatherTools[i];
                    if (!string.IsNullOrWhiteSpace(sn))
                        overtimeGatherTools.Add(sn.Trim());
                }
            }
            cropBiomesById.Clear();
            organTargetsByPrefab.Clear();
            nodeStageRules.Clear();
            groundCollectRules.Clear();
            corpseHarvestRules.Clear();
            fishGutRules.Clear();
            underwaterUntieRules.Clear();
            lootPoolsById.Clear();
            catalystPoolIds.Clear();
            normalLootRulesByPrefab.Clear();
            catalystLootRulesByPrefab.Clear();
            pickupRulesByPrefab.Clear();

            foreach (var item in config.Items)
            {
                itemsById[item.ItemId] = item;
                if (item.IsCustom)
                {
                    customByKey[new ItemKey(item.NativeShortname, item.SkinId)] = item;
                    customSkins.Add(item.SkinId);
                }
                else
                {
                    vanillaByShortname[item.NativeShortname] = item;
                }
            }

            foreach (var p in config.BuffUiProfiles)
            {
                p.Reminders = new List<ReminderDef>();
                uiProfilesById[p.ProfileId] = p;
            }
            foreach (var rem in config.BuffReminders)
            {
                if (rem != null && uiProfilesById.TryGetValue(rem.ProfileId, out var prof))
                    prof.Reminders.Add(rem);
            }

            foreach (var d in config.Drugs)
            {
                d.Effects = new List<DrugEffectDef>();
                drugsById[d.DrugId] = d;
                drugsByItemId[d.ItemId] = d;
            }
            foreach (var e in config.DrugEffects)
            {
                if (e != null && drugsById.TryGetValue(e.DrugId, out var drug))
                    drug.Effects.Add(e);
            }

            foreach (var r in config.Recipes)
            {
                r.Inputs = new List<RecipeInputDef>();
                r.Family = ResolveRecipeFamily(r);
                recipesById[r.RecipeId] = r;
            }
            foreach (var ri in config.RecipeInputs)
            {
                if (ri != null && recipesById.TryGetValue(ri.RecipeId, out var recipe))
                {
                    recipe.Inputs.Add(ri);
                    if (itemsById.TryGetValue(ri.InputItemId, out var inputDef) && !inputDef.IsCustom)
                        stationVanillaShortnames.Add(inputDef.NativeShortname);
                }
            }

            orderedRecipes.AddRange(config.Recipes.OrderBy(r => r.RecipeId, StringComparer.Ordinal));
            foreach (var r in orderedRecipes)
            {
                if (!recipesByFamily.TryGetValue(r.Family, out var list))
                {
                    list = new List<RecipeDef>();
                    recipesByFamily[r.Family] = list;
                    orderedFamilies.Add(r.Family);
                }
                list.Add(r);
            }

            foreach (var sp in config.SmokingProfiles)
            {
                if (sp != null && !string.IsNullOrEmpty(sp.ItemId))
                    smokingByItemId[sp.ItemId] = sp;
            }

            foreach (var rp in config.RespawnProfiles)
            {
                if (rp != null && !string.IsNullOrEmpty(rp.ItemId))
                    respawnByItemId[rp.ItemId] = rp;
            }

            if (config.HeartRescueProfiles != null)
            {
                foreach (var hp in config.HeartRescueProfiles)
                {
                    if (hp == null || string.IsNullOrEmpty(hp.ItemId) || !itemsById.ContainsKey(hp.ItemId)) continue;
                    heartRescueByItemId[hp.ItemId] = hp;
                }
                orderedHeartRescueProfiles.AddRange(
                    heartRescueByItemId.Values.OrderBy(h => h.QualityRank).ThenBy(h => h.ItemId, StringComparer.Ordinal));
            }

            foreach (var dt in config.DurabilityTargets)
            {
                if (dt != null && !string.IsNullOrEmpty(dt.NativeShortname))
                    durabilityByShortname[dt.NativeShortname] = dt;
            }

            foreach (var cb in config.CropBiomes)
            {
                if (cb != null && !string.IsNullOrEmpty(cb.CropId))
                    cropBiomesById[cb.CropId] = cb;
            }

            foreach (var ot in config.OrganTargets)
            {
                if (ot != null && ot.Enabled && !string.IsNullOrEmpty(ot.TargetPrefab))
                    organTargetsByPrefab[ot.TargetPrefab] = ot;
            }

            foreach (var ms in config.MaterialSources)
            {
                if (ms == null || !ms.Enabled || !string.IsNullOrEmpty(ms.MonumentKey)) continue;
                switch (ms.EventKind)
                {
                    case "node_stage": AddToListMap(nodeStageRules, ms.TargetKey, ms); break;
                    case "ground_collect": AddToListMap(groundCollectRules, ms.TargetKey, ms); break;
                    case "corpse_harvest": AddToListMap(corpseHarvestRules, ms.TargetKey, ms); break;
                    case "fish_gut": fishGutRules[ms.TargetKey] = ms; break;
                    case "underwater_untie": AddToListMap(underwaterUntieRules, ms.TargetKey, ms); break;
                }
            }

            foreach (var entry in config.LootPoolEntries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.PoolId)) continue;
                AddToListMap(lootPoolsById, entry.PoolId, entry);
            }
            foreach (var pair in lootPoolsById)
            {
                if (pair.Value.Count > 0 && pair.Value.All(e => e.ItemId == CatalystItemId && e.Amount > 0 && e.Weight > 0f))
                    catalystPoolIds.Add(pair.Key);
            }

            foreach (var rule in config.LootContainerRules)
            {
                if (rule == null || !rule.Enabled || string.IsNullOrEmpty(rule.TargetPrefab)) continue;
                if (catalystPoolIds.Contains(rule.PoolId))
                    AddToListMap(catalystLootRulesByPrefab, rule.TargetPrefab, rule);
                else
                    AddToListMap(normalLootRulesByPrefab, rule.TargetPrefab, rule);
            }

            foreach (var pr in config.PickupRewardRules)
            {
                if (pr != null && pr.Enabled && !string.IsNullOrEmpty(pr.TargetPrefab))
                    pickupRulesByPrefab[pr.TargetPrefab] = pr;
            }
        }

        private static void AddToListMap<T>(Dictionary<string, List<T>> map, string key, T value)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<T>();
                map[key] = list;
            }
            list.Add(value);
        }

        private string ResolveRecipeFamily(RecipeDef recipe)
        {
            if (itemsById.TryGetValue(recipe.OutputItemId, out var def))
            {
                if (!string.IsNullOrEmpty(def.MenuFamily)) return def.MenuFamily;
            }
            int dot = recipe.OutputItemId.IndexOf('.');
            return dot > 0 ? recipe.OutputItemId.Substring(0, dot) : recipe.OutputItemId;
        }

        private string FamilyTitle(BasePlayer player, string family)
        {
            return KnownFamilies.Contains(family) ? L(player, "family." + family) : L(player, "family.other");
        }

        #endregion

        #region Lifecycle & Unified State Persistence

        private void Init()
        {
            instance = this;
            Unsubscribe(nameof(OnPlayerInput));
            LoadState();
            RebuildActiveEffectCaches();
            InstallHarmonyPatches();
        }

        private void OnServerInitialized()
        {
            coreStarted = false;
            serverReadyTime = Time.realtimeSinceStartup;
            if (stateLoadFailed)
            {
                ready = false;
                PrintError("ZaoPills/State.json 读取失败，写锁已激活，吃枣药丸保持关闭以保护磁盘存档。");
                return;
            }
            if (!configValid)
            {
                PrintError("没有可用的完整配置，吃枣药丸保持关闭。");
                return;
            }

            foreach (var item in itemsById.Values)
            {
                if (ItemManager.FindItemDefinition(item.NativeShortname) == null)
                {
                    PrintError("当前游戏不存在载体：" + item.NativeShortname);
                    return;
                }
            }

            var nvgDef = ItemManager.FindItemDefinition("nightvisiongoggles");
            nvgItemId = nvgDef != null ? nvgDef.itemid : -1;

            // Check wipe identity & reset state if new wipe
            string wipe = CurrentWipeKey();
            if (!string.Equals(state.WipeId, wipe, StringComparison.Ordinal))
            {
                ResetStateForNewWipe(wipe);
            }

            // Verify durability whitelist
            durabilityReady = durabilityByShortname.Count > 0;
            foreach (var shortname in durabilityByShortname.Keys)
            {
                var def = ItemManager.FindItemDefinition(shortname);
                if (def == null || !def.condition.enabled || !def.isHoldable)
                {
                    PrintWarning("502胶水白名单存在无效载体，已忽略：" + shortname);
                }
            }

            sleepBagReady = patchesReady && SleepBagUnlockField != null && SleepBagUnlockField.FieldType == typeof(float);
            envSync = BaseNetworkable.serverEntities.OfType<EnvSync>().FirstOrDefault();

            LoadLocalIcons();
            Interface.Oxide.DataFileSystem.WriteObject(LastValidConfigPath, rawConfig);

            ready = config.Settings.Enabled && ProtectionReady();
            RebuildActiveEffectCaches();
            RefreshAllPlayerItemIcons();
            RecoverExistingCorpses();

            foreach (var player in BasePlayer.activePlayerList)
            {
                OnPlayerActiveInit(player);
            }
            RestoreReloadSavedHealth();

            float tickSec = Mathf.Max(0.25f, config.Settings.EffectTickSeconds);
            float saveSec = Mathf.Max(5f, config.Settings.EffectSaveSeconds);
            effectTickTimer = timer.Every(tickSec, TickEffects);
            saveTimer = timer.Every(saveSec, PeriodicCheckpointSave);
            smokingTimer = timer.Every(0.25f, TickSmoking);
            retryTimer = timer.Every(5f, TickRetries);
            pruneTimer = timer.Every(60f, PruneStaleState);

            coreStarted = true;
            Puts(ready
                ? $"吃枣药丸 v{Version} 已启用（物品={itemsById.Count}, 图标={iconCrcs.Count}, 活跃药效玩家={state.Effects.Count}）。"
                : $"吃枣药丸 v{Version} 已加载，当前配置为关闭状态。");
        }

        private void Unload()
        {
            effectTickTimer?.Destroy();
            saveTimer?.Destroy();
            smokingTimer?.Destroy();
            retryTimer?.Destroy();
            pruneTimer?.Destroy();

            try
            {
                try
                {
                    SettleAllOnlineClocks();
                    SnapshotReloadSavedHealth();
                    SaveState();
                }
                catch (Exception ex)
                {
                    PrintError("卸载保存状态失败：" + ex.Message);
                }

                foreach (var player in BasePlayer.activePlayerList)
                {
                    if (player == null) continue;
                    try
                    {
                        CloseCraft(player);
                        DestroyEffectUi(player);
                        DestroySmokingUi(player, true);
                        SendPlayerEnvironment(player, false);
                        RefreshEffectAttire(player);
                        RefreshSleepBagOptions(player);
                    }
                    catch (Exception ex)
                    {
                        PrintWarning($"卸载清理玩家 {player.userID} 状态异常：{ex.Message}");
                    }
                }
            }
            finally
            {
                try
                {
                    harmony?.UnpatchAll(HarmonyId);
                }
                catch (Exception ex)
                {
                    PrintError("卸载 Harmony 补丁失败：" + ex.Message);
                }
                harmony = null;

                maxHealthOverrides.Clear();
                freeBreathingPlayers.Clear();
                visionPlayers.Clear();
                sleepBagPlayers.Clear();
                durabilityPlayers.Clear();
                moodCalmPlayers.Clear();
                adrenalinePlayers.Clear();
                adrenalineWindowStart.Clear();
                adrenalineWindowHealed.Clear();
                adrenalinePendingTargets.Clear();
                adrenalineFlushScheduled = false;
                halfStepPlayers.Clear();
                halfStepLaughCooldownUntil.Clear();
                overtimePlayers.Clear();
                overtimeSettledNodes.Clear();
                lastOvertimeNight = null;
                dizzyPlayers.Clear();
                smokingWatchers.Clear();
                catClawHolders.Clear();
                craftStations.Clear();
                craftSelections.Clear();
                craftLocks.Clear();
                smokingStates.Clear();
                smokingImmunePlayers.Clear();
                buttCooldowns.Clear();
                heartRescueInvulnUntil.Clear();
                heartRescueCooldownUntil.Clear();
                heartRescueLastItemId.Clear();
                heartRescueFailedWhileWounded.Clear();
                heartRescueCooldownNotifiedFrame.Clear();
                ClearAllOrganProgress();
                settledCollectibles.Clear();
                settledUnties.Clear();
                settledPickups.Clear();
                settledOrganEntities.Clear();
                pendingLootCrates.Clear();
                pendingHackableCatalysts.Clear();
                lastCatClawOrganHitFrame.Clear();
                organBlockNoticeUntil.Clear();
                oreNodeStages.Clear();
                pendingRespawnHits.Clear();

                patchesReady = false;
                sleepBagReady = false;
                durabilityReady = false;
                coreStarted = false;
                ready = false;
                if (ReferenceEquals(instance, this)) instance = null;
            }
        }

        private void OnServerSave()
        {
            if (stateLoadFailed) return;
            SettleAllOnlineClocks();
            if (state?.Effects != null && state.Effects.Count > 0)
            {
                for (int i = 0; i < BasePlayer.activePlayerList.Count; i++)
                {
                    BasePlayer p = BasePlayer.activePlayerList[i];
                    if (p != null && state.Effects.TryGetValue(p.userID, out var g) && g != null && g.Count > 0)
                    {
                        stateDirty = true;
                        break;
                    }
                }
            }
            SaveStateIfDirty();
        }

        private void OnNewSave(string filename)
        {
            if (stateLoadFailed) return;
            ResetStateForNewWipe(CurrentWipeKey());
            settledCollectibles.Clear();
            settledUnties.Clear();
            settledPickups.Clear();
            settledOrganEntities.Clear();
            pendingLootCrates.Clear();
            pendingHackableCatalysts.Clear();
            lastCatClawOrganHitFrame.Clear();
            organBlockNoticeUntil.Clear();
            buttCooldowns.Clear();
            heartRescueInvulnUntil.Clear();
            heartRescueCooldownUntil.Clear();
            heartRescueLastItemId.Clear();
            heartRescueFailedWhileWounded.Clear();
            heartRescueCooldownNotifiedFrame.Clear();
            foreach (var player in BasePlayer.activePlayerList)
            {
                DestroyEffectUi(player);
                DestroySmokingUi(player, true);
                SendPlayerEnvironment(player, false);
                RefreshEffectAttire(player);
                ClampPlayerHealth(player);
                RefreshSleepBagOptions(player);
            }
        }

        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin == null || (plugin != TruePVE && plugin != PreventLooting)) return;
            if (!config.Settings.RequirePvePlugins) return;
            SettleAllOnlineClocks();
            ready = false;
            SaveState();
            foreach (var player in BasePlayer.activePlayerList)
            {
                CloseCraft(player);
                DestroyEffectUi(player);
                DestroySmokingUi(player, true);
                SendPlayerEnvironment(player, false);
                RefreshEffectAttire(player);
                RefreshSleepBagOptions(player);
            }
            effectOnlineClocks.Clear();
            ClearAllOrganProgress();
            PrintWarning("PVE 保护依赖卸载，吃枣药丸玩法已暂停并保留药效剩余时间。");
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin == null || (plugin.Name != "TruePVE" && plugin.Name != "PreventLooting")) return;
            NextTick(() =>
            {
                if (!coreStarted || !configValid || stateLoadFailed || ready || !config.Settings.Enabled || !ProtectionReady()) return;
                ready = true;
                RebuildActiveEffectCaches();
                foreach (var player in BasePlayer.activePlayerList)
                    OnPlayerActiveInit(player);
                Puts("PVE 保护已恢复，吃枣药丸继续运行。");
            });
        }

        private void LoadState()
        {
            stateLoadFailed = false;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(StateDataPath))
            {
                try
                {
                    var loaded = Interface.Oxide.DataFileSystem.ReadObject<ZaoPillsState>(StateDataPath);
                    if (loaded == null)
                    {
                        stateLoadFailed = true;
                        state = new ZaoPillsState();
                        EnsureStateCollections();
                        PrintError("读取 ZaoPills/State.json 返回空对象，已启用硬写锁防止覆盖原存档。");
                        return;
                    }
                    state = loaded;
                    EnsureStateCollections();
                    return;
                }
                catch (Exception ex)
                {
                    stateLoadFailed = true;
                    state = new ZaoPillsState();
                    EnsureStateCollections();
                    PrintError("读取 ZaoPills/State.json 失败，已启用硬写锁防止覆盖原存档：" + ex.Message);
                    return;
                }
            }

            state = new ZaoPillsState { WipeId = CurrentWipeKey() };
            EnsureStateCollections();
            ImportLegacyStateIfPresent();
        }

        private void EnsureStateCollections()
        {
            if (state.Effects == null) state.Effects = new Dictionary<ulong, Dictionary<string, ActiveDrug>>();
            if (state.PendingRespawns == null) state.PendingRespawns = new Dictionary<ulong, PendingRespawn>();
            if (state.PendingRespawnRefunds == null) state.PendingRespawnRefunds = new Dictionary<ulong, string>();
            if (state.PendingCatalystPickups == null) state.PendingCatalystPickups = new Dictionary<ulong, int>();
            if (state.CultivatedPlants == null) state.CultivatedPlants = new HashSet<ulong>();
            if (state.SettledPlants == null) state.SettledPlants = new HashSet<ulong>();
            if (state.SettledCorpses == null) state.SettledCorpses = new HashSet<ulong>();
            if (state.SettledLoot == null) state.SettledLoot = new HashSet<ulong>();
            if (state.SettledCatalystCrates == null) state.SettledCatalystCrates = new HashSet<ulong>();
            if (state.GuidedPlayers == null) state.GuidedPlayers = new HashSet<ulong>();
            if (state.StarterSamplesGranted == null) state.StarterSamplesGranted = new HashSet<ulong>();
            if (state.NightLsdHinted == null) state.NightLsdHinted = new HashSet<ulong>();
            if (state.CombatBlueHinted == null) state.CombatBlueHinted = new HashSet<ulong>();
            if (state.CorpseSources == null) state.CorpseSources = new Dictionary<ulong, CorpseSource>();
            if (state.ReloadSavedHealth == null) state.ReloadSavedHealth = new Dictionary<ulong, float>();
        }

        private void SnapshotReloadSavedHealth()
        {
            if (state == null) return;
            EnsureStateCollections();
            state.ReloadSavedHealth.Clear();
            state.ReloadHealthSavedAtUnix = 0;
            if (maxHealthOverrides.Count == 0) return;

            for (int i = 0; i < BasePlayer.activePlayerList.Count; i++)
            {
                BasePlayer player = BasePlayer.activePlayerList[i];
                if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()) continue;
                if (!maxHealthOverrides.ContainsKey(player.userID)) continue;
                if (player.health > 100f)
                {
                    state.ReloadSavedHealth[player.userID] = player.health;
                }
            }

            if (state.ReloadSavedHealth.Count > 0)
            {
                state.ReloadHealthSavedAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                stateDirty = true;
            }
        }

        private void RestoreReloadSavedHealth()
        {
            if (!ready || !patchesReady || state?.ReloadSavedHealth == null || state.ReloadSavedHealth.Count == 0)
                return;

            long age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - state.ReloadHealthSavedAtUnix;
            if (age >= 0 && age <= 30)
            {
                foreach (var kv in state.ReloadSavedHealth)
                {
                    BasePlayer player = BasePlayer.FindByID(kv.Key);
                    if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()) continue;
                    if (!maxHealthOverrides.ContainsKey(kv.Key)) continue;
                    float restored = Mathf.Min(kv.Value, player.MaxHealth());
                    if (restored > player.health)
                    {
                        player.SetHealth(restored);
                        player.SendNetworkUpdate();
                    }
                }
            }

            state.ReloadSavedHealth.Clear();
            state.ReloadHealthSavedAtUnix = 0;
            stateDirty = true;
        }

        private void ImportLegacyStateIfPresent()
        {
            string dataDir = Path.Combine(Interface.Oxide.DataDirectory, "ZaoPills");
            if (!Directory.Exists(dataDir)) return;
            bool imported = false;

            try
            {
                string effectsFile = Path.Combine(dataDir, "Effects.json");
                if (File.Exists(effectsFile))
                {
                    var obj = JObject.Parse(File.ReadAllText(effectsFile));
                    string legacyWipe = (string)obj["WipeIdentity"];
                    if (string.Equals(legacyWipe, SaveRestore.WipeId, StringComparison.Ordinal) && obj["Players"] is JObject players)
                    {
                        foreach (var prop in players.Properties())
                        {
                            if (!ulong.TryParse(prop.Name, NumberStyles.None, CultureInfo.InvariantCulture, out ulong uid)) continue;
                            var groups = prop.Value.ToObject<Dictionary<string, ActiveDrug>>();
                            if (groups != null && groups.Count > 0)
                            {
                                foreach (var g in groups.Values)
                                    if (g.RemindersSent == null) g.RemindersSent = new HashSet<string>();
                                state.Effects[uid] = groups;
                                imported = true;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { PrintWarning("迁移旧 Effects.json 跳过：" + ex.Message); }

            try
            {
                string harvestFile = Path.Combine(dataDir, "harvesting.json");
                if (File.Exists(harvestFile))
                {
                    var obj = JObject.Parse(File.ReadAllText(harvestFile));
                    if (obj["Cultivated"] is JArray cultivated)
                    {
                        foreach (var tok in cultivated)
                            if (ulong.TryParse(tok.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) && id != 0)
                            { state.CultivatedPlants.Add(id); imported = true; }
                    }
                    if (obj["Settled"] is JArray settled)
                    {
                        foreach (var tok in settled)
                        {
                            string s = tok.ToString();
                            if (s.StartsWith("loot:", StringComparison.Ordinal) && ulong.TryParse(s.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out ulong lid))
                            { state.SettledLoot.Add(lid); imported = true; }
                            else if (s.StartsWith("plant:", StringComparison.Ordinal) && ulong.TryParse(s.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out ulong pid))
                            { state.SettledPlants.Add(pid); imported = true; }
                            else if (s.StartsWith("corpse:", StringComparison.Ordinal) && ulong.TryParse(s.Substring(7), NumberStyles.None, CultureInfo.InvariantCulture, out ulong cid))
                            { state.SettledCorpses.Add(cid); imported = true; }
                        }
                    }
                }
            }
            catch (Exception ex) { PrintWarning("迁移旧 harvesting.json 跳过：" + ex.Message); }

            try
            {
                string catalystFile = Path.Combine(dataDir, "catalyst.json");
                if (File.Exists(catalystFile))
                {
                    var obj = JObject.Parse(File.ReadAllText(catalystFile));
                    if (obj["Generations"] is JObject gens)
                    {
                        foreach (var prop in gens.Properties())
                            if (ulong.TryParse(prop.Name, NumberStyles.None, CultureInfo.InvariantCulture, out ulong cid) && cid != 0)
                            { state.SettledCatalystCrates.Add(cid); imported = true; }
                    }
                }
            }
            catch (Exception ex) { PrintWarning("迁移旧 catalyst.json 跳过：" + ex.Message); }

            if (imported)
            {
                stateDirty = true;
                SaveState();
                Puts($"已平滑导入旧档状态：药效玩家={state.Effects.Count}, 种植株={state.CultivatedPlants.Count}, 箱子={state.SettledLoot.Count + state.SettledCatalystCrates.Count}。");
            }
        }

        private void ResetStateForNewWipe(string wipe)
        {
            if (stateLoadFailed) return;
            state = new ZaoPillsState { WipeId = wipe };
            EnsureStateCollections();
            RebuildActiveEffectCaches();
            oreNodeStages.Clear();
            overtimeSettledNodes.Clear();
            ClearAllOrganProgress();
            settledCollectibles.Clear();
            settledUnties.Clear();
            settledPickups.Clear();
            settledOrganEntities.Clear();
            pendingLootCrates.Clear();
            pendingHackableCatalysts.Clear();
            lastCatClawOrganHitFrame.Clear();
            organBlockNoticeUntil.Clear();
            smokingStates.Clear();
            buttCooldowns.Clear();
            dizzyPlayers.Clear();
            SyncInputSubscription();
            stateDirty = true;
            SaveState();
        }

        private void PeriodicCheckpointSave()
        {
            if (stateLoadFailed) return;
            if (ready && state?.Effects != null && state.Effects.Count > 0)
            {
                for (int i = 0; i < BasePlayer.activePlayerList.Count; i++)
                {
                    BasePlayer p = BasePlayer.activePlayerList[i];
                    if (p != null && state.Effects.TryGetValue(p.userID, out var g) && g != null && g.Count > 0)
                    {
                        stateDirty = true;
                        break;
                    }
                }
            }
            SaveStateIfDirty();
        }

        private void SaveStateIfDirty()
        {
            if (stateLoadFailed || !stateDirty) return;
            SaveState();
        }

        private void SaveState()
        {
            if (stateLoadFailed || state == null) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(StateDataPath, state);
                stateDirty = false;
            }
            catch (Exception ex)
            {
                PrintError("保存 ZaoPills/State.json 失败：" + ex.Message);
            }
        }

        private void InstallHarmonyPatches()
        {
            patchesReady = false;
            try
            {
                harmony = new Harmony(HarmonyId);

                // 1. Custom item stacking (carriers with native stackable=1)
                PatchMethod(typeof(Item), nameof(Item.CanStack), new[] { typeof(Item) }, prefix: nameof(Patch_ItemCanStack_Prefix));

                // 2. MixingTable acceptance & native mix guard
                PatchMethod(typeof(MixingTable), "CanAcceptItem", null, prefix: nameof(Patch_MixingAccept_Prefix));
                PatchMethod(typeof(MixingTable), "StartMixing", null, prefix: nameof(Patch_MixingStart_Prefix));

                // 3. Safety net preventing custom tea carriers falling through to vanilla tea buffs
                PatchMethod(typeof(ItemModConsume), nameof(ItemModConsume.DoAction), new[] { typeof(Item), typeof(BasePlayer) }, prefix: nameof(Patch_ItemConsume_Prefix));

                // 4. MaxHealth + network-only ceiling display
                PatchMethod(typeof(BasePlayer), nameof(BasePlayer.MaxHealth), null, postfix: nameof(Patch_PlayerMaxHealth_Postfix));
                PatchMethod(typeof(BasePlayer), nameof(BasePlayer.Save), null, postfix: nameof(Patch_PlayerSave_Postfix));

                // 5. Underwater free breathing
                PatchMethod(typeof(BasePlayer), nameof(BasePlayer.AirFactor), null, prefix: nameof(Patch_PlayerAirFactor_Prefix));

                // 6. Personal daylight on single EnvSync (0.2 Hz; zero CanUseNetworkCache patch!)
                PatchMethod(typeof(EnvSync), "UpdateNetwork", null, prefix: nameof(Patch_EnvSyncUpdate_Prefix));
                PatchMethod(typeof(PlayerInventory), nameof(PlayerInventory.Save), null, postfix: nameof(Patch_InventorySave_Postfix));

                // 7. SleepingBag zero-cooldown buff (clean Prefix+Finalizer, zero IL Transpiler!)
                PatchMethod(typeof(SleepingBag), nameof(SleepingBag.GetUnlockSeconds), new[] { typeof(ulong) }, postfix: nameof(Patch_SleepBagUnlock_Postfix));
                PatchMethod(typeof(SleepingBag), nameof(SleepingBag.ValidForPlayer), new[] { typeof(ulong), typeof(bool) }, prefix: nameof(Patch_SleepBagValid_Prefix));
                PatchMethod(typeof(SleepingBag), nameof(SleepingBag.SpawnPlayer), new[] { typeof(BasePlayer), typeof(NetworkableId) },
                    prefix: nameof(Patch_SleepBagSpawn_Prefix), finalizer: nameof(Patch_SleepBagSpawn_Finalizer));

                // 8. Smoking dizziness attack block (single base method, zero AttackEntity assembly scan!)
                PatchMethod(typeof(AttackEntity), "VerifyClientAttack", new[] { typeof(BasePlayer) }, prefix: nameof(Patch_VerifyClientAttack_Prefix));

                // 9. Cat claw live organ harvest: zero melee damage & no sheep shearing
                PatchMethod(typeof(BaseMelee), nameof(BaseMelee.GetAttackStats), new[] { typeof(HitInfo) }, postfix: nameof(Patch_MeleeAttackStats_Postfix));
                PatchMethod(typeof(Rust.Ai.Gen2.Sheep), "WouldShear", null, prefix: nameof(Patch_SheepWouldShear_Prefix));

                // 10. Fish gutting confirmation (low-frequency item swap)
                PatchMethod(typeof(ItemModSwap), nameof(ItemModSwap.DoAction), new[] { typeof(Item), typeof(BasePlayer) },
                    prefix: nameof(Patch_FishSwap_Prefix), postfix: nameof(Patch_FishSwap_Postfix));

                // 11. Heart Rescue Pill: intercept lethal Die / BecomeWounded post-armor before OnPlayerDeath fires
                PatchMethod(typeof(BasePlayer), nameof(BasePlayer.Die), new[] { typeof(HitInfo) }, prefix: nameof(Patch_PlayerDie_Prefix));
                PatchMethod(typeof(BasePlayer), nameof(BasePlayer.BecomeWounded), new[] { typeof(HitInfo) }, prefix: nameof(Patch_PlayerWound_Prefix));

                // 12. Overtime Brew: night-shift tree/ore gather swing speed multiplier (O(1) fast exit when inactive)
                PatchMethod(typeof(ResourceDispenser), nameof(ResourceDispenser.DoGather), new[] { typeof(HitInfo), typeof(BaseCorpse) }, prefix: nameof(Patch_DispenserDoGather_Prefix));

                patchesReady = true;
            }
            catch (Exception ex)
            {
                harmony?.UnpatchAll(HarmonyId);
                patchesReady = false;
                PrintError("Harmony 补丁安装失败：" + ex.Message);
            }
        }

        private void PatchMethod(Type type, string name, Type[] argTypes, string prefix = null, string postfix = null, string finalizer = null)
        {
            MethodInfo target = argTypes == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, argTypes);
            if (target == null) throw new MissingMethodException(type.FullName, name);
            harmony.Patch(
                target,
                prefix: prefix == null ? null : new HarmonyMethod(typeof(ZaoPills), prefix),
                postfix: postfix == null ? null : new HarmonyMethod(typeof(ZaoPills), postfix),
                finalizer: finalizer == null ? null : new HarmonyMethod(typeof(ZaoPills), finalizer));
        }

        #endregion

        #region Item Identity, Icons, Protection & Cross-Plugin Hooks

        private ItemDef ResolveItemDef(Item item)
        {
            if (item?.info == null || !configValid) return null;
            if (item.skin != 0)
            {
                if (!customSkins.Contains(item.skin)) return null;
                return customByKey.TryGetValue(new ItemKey(item.info.shortname, item.skin), out var customDef) ? customDef : null;
            }
            return vanillaByShortname.TryGetValue(item.info.shortname, out var vanillaDef) ? vanillaDef : null;
        }

        private string ResolveItemId(Item item) => ResolveItemDef(item)?.ItemId;

        private bool IsCustomItem(Item item)
        {
            if (item?.info == null || item.skin == 0 || !customSkins.Contains(item.skin)) return false;
            return customByKey.ContainsKey(new ItemKey(item.info.shortname, item.skin));
        }

        private bool MatchesItem(Item item, string itemId) => string.Equals(ResolveItemId(item), itemId, StringComparison.Ordinal);

        private int GetStackLimit(string itemId)
        {
            if (itemId == null || !itemsById.TryGetValue(itemId, out var def)) return 1;
            if (!def.IsCustom)
            {
                var nativeDef = ItemManager.FindItemDefinition(def.NativeShortname);
                if (nativeDef != null && nativeDef.stackable > 0) return nativeDef.stackable;
            }
            return def.StackLimit;
        }

        private Item CreateCustomItem(string itemId, int amount, BasePlayer owner = null)
        {
            if (amount < 1 || string.IsNullOrEmpty(itemId) || !itemsById.TryGetValue(itemId, out var def)) return null;
            Item item = ItemManager.CreateByName(def.NativeShortname, amount, def.SkinId);
            if (item == null) return null;
            if (!string.IsNullOrEmpty(def.IconKey) && iconCrcs.TryGetValue(def.IconKey, out uint crc))
                item.iconImageId = crc;
            if (smokingByItemId.TryGetValue(itemId, out var smokeProf))
            {
                item.maxCondition = smokeProf.MaxCondition;
                item.condition = smokeProf.MaxCondition;
            }
            else if (def.IsCustom && item.hasCondition)
            {
                item.maxCondition = config.Settings.ToolMaxCondition;
                item.condition = item.maxCondition;
            }
            if (def.IsCustom) item.name = ExpectedItemName(item, def, owner);
            item.MarkDirty();
            return item;
        }

        private void LoadLocalIcons()
        {
            iconCrcs.Clear();
            if (CommunityEntity.ServerInstance?.net == null) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var def in itemsById.Values)
            {
                string key = def.IconKey;
                if (string.IsNullOrEmpty(key) || !seen.Add(key)) continue;
                if (!ValidIconKeyRegex.IsMatch(key))
                {
                    PrintWarning("非法图标键，跳过：" + key);
                    continue;
                }
                string path = Path.Combine(Interface.Oxide.DataDirectory, "ZaoPills", "icons", key + ".png");
                if (!File.Exists(path)) continue;
                try
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    if (bytes.Length < 24 || bytes.Length > 2 * 1024 * 1024 ||
                        bytes[0] != 137 || bytes[1] != 80 || bytes[2] != 78 || bytes[3] != 71)
                        throw new InvalidOperationException("PNG 格式或大小不合法");
                    uint width = (uint)bytes[16] << 24 | (uint)bytes[17] << 16 | (uint)bytes[18] << 8 | bytes[19];
                    uint height = (uint)bytes[20] << 24 | (uint)bytes[21] << 16 | (uint)bytes[22] << 8 | bytes[23];
                    if (width == 0 || height == 0 || width > 512 || height > 512)
                        throw new InvalidOperationException("图标尺寸须在 512x512 以内");
                    uint crc = FileStorage.server.StoreByCrc(CommunityEntity.ServerInstance.net.ID, FileStorage.Type.png, bytes);
                    if (crc != 0) iconCrcs[key] = crc;
                }
                catch (Exception ex)
                {
                    PrintWarning($"图标加载失败（{key}）：{ex.Message}");
                }
            }
        }

        private void RefreshPlayerItemIcons(BasePlayer player)
        {
            if (player?.inventory == null) return;
            RefreshContainerIcons(player.inventory.containerMain, player);
            RefreshContainerIcons(player.inventory.containerBelt, player);
            RefreshContainerIcons(player.inventory.containerWear, player);
            RefreshContainerIcons(player.inventory.GetBackpackWithInventory()?.contents, player);
        }

        private void RefreshAllPlayerItemIcons()
        {
            foreach (var player in BasePlayer.activePlayerList) RefreshPlayerItemIcons(player);
            foreach (var player in BasePlayer.sleepingPlayerList) RefreshPlayerItemIcons(player);
        }

        private void RefreshContainerIcons(ItemContainer container, BasePlayer ownerOverride = null)
        {
            if (container?.itemList == null) return;
            for (int i = 0; i < container.itemList.Count; i++)
                ApplyCustomItemVisual(container.itemList[i], ownerOverride);
        }

        private void ApplyCustomItemVisual(Item item, BasePlayer ownerOverride = null)
        {
            if (item?.info == null || item.skin == 0 || !customSkins.Contains(item.skin)) return;
            if (!customByKey.TryGetValue(new ItemKey(item.info.shortname, item.skin), out var def)) return;
            bool dirty = false;
            BasePlayer owner = ownerOverride ?? ResolveItemOwner(item, item.parent);
            string expectedName = ExpectedItemName(item, def, owner);
            if (item.name != expectedName)
            {
                item.name = expectedName;
                dirty = true;
            }
            if (!string.IsNullOrEmpty(def.IconKey) && iconCrcs.TryGetValue(def.IconKey, out uint crc) && item.iconImageId != crc)
            {
                item.iconImageId = crc;
                dirty = true;
            }
            if (dirty) item.MarkDirty();
        }

        private void AddItemIcon(CuiElementContainer ui, string parent, ItemDef def, CuiRectTransformComponent rect)
        {
            if (!string.IsNullOrEmpty(def.IconKey) && iconCrcs.TryGetValue(def.IconKey, out uint crc))
            {
                ui.Add(new CuiElement
                {
                    Parent = parent,
                    Components =
                    {
                        new CuiRawImageComponent { Png = crc.ToString(CultureInfo.InvariantCulture), Color = "1 1 1 1" },
                        rect
                    }
                });
                return;
            }
            ItemDefinition native = ItemManager.FindItemDefinition(def.NativeShortname);
            if (native != null)
            {
                ui.Add(new CuiElement
                {
                    Parent = parent,
                    Components =
                    {
                        new CuiImageComponent { ItemId = native.itemid, Color = "1 1 1 1" },
                        rect
                    }
                });
            }
        }

        // Carbon native stack limit hook (replaces Item.MaxStackable Harmony patch)
        private object OnMaxStackable(Item item)
        {
            if (item?.info == null) return null;
            if (item.skin == 0)
                return item.info.shortname == "horse.shoes.basic" ? (object)1 : null;
            if (!customSkins.Contains(item.skin)) return null;
            if (!customByKey.TryGetValue(new ItemKey(item.info.shortname, item.skin), out var def)) return null;
            if (smokingByItemId.TryGetValue(def.ItemId, out var smoke))
                return IsSmokingUnused(item, smoke) ? def.StackLimit : 1;
            return def.StackLimit;
        }

        private static bool Patch_ItemCanStack_Prefix(Item __instance, Item item, ref bool __result)
        {
            var p = instance;
            if (p == null || __instance == null || item == null) return true;
            bool firstCustom = __instance.skin != 0 && p.customSkins.Contains(__instance.skin);
            bool secondCustom = item.skin != 0 && p.customSkins.Contains(item.skin);
            if (!firstCustom && !secondCustom) return true;

            var def1 = p.ResolveItemDef(__instance);
            var def2 = p.ResolveItemDef(item);
            if (def1 == null || def2 == null || !def1.IsCustom || !def2.IsCustom || def1.ItemId != def2.ItemId ||
                __instance == item || !__instance.IsValid() || !item.IsValid() || def1.StackLimit <= 1)
            {
                __result = false;
                return false;
            }

            if (__instance.hasCondition || item.hasCondition)
            {
                if (!p.smokingByItemId.TryGetValue(def1.ItemId, out var smoke) ||
                    !IsSmokingUnused(__instance, smoke) || !IsSmokingUnused(item, smoke))
                {
                    __result = false;
                    return false;
                }
            }

            __result = true;
            try
            {
                if (Interface.CallHook("CanStackItem", __instance, item) is bool allowed && !allowed)
                    __result = false;
            }
            catch
            {
                __result = false;
            }
            return false;
        }

        private object CanBeRecycled(Item item, Recycler recycler) => IsCustomItem(item) ? (object)false : null;
        private object OnItemRecycle(Item item, Recycler recycler) => IsCustomItem(item) ? (object)false : null;
        private object CanResearchItem(BasePlayer player, Item item) => IsCustomItem(item) ? (object)false : null;
        private object OnItemSkinChange(int inventoryId, Item item, RepairBench bench, BasePlayer player) => IsCustomItem(item) ? (object)false : null;

        private void OnItemAddedToContainer(ItemContainer container, Item item)
        {
            if (item == null || item.skin == 0 || !customSkins.Contains(item.skin)) return;
            ApplyCustomItemVisual(item, ResolveItemOwner(item, container));
        }

        private void OnItemStacked(Item target, Item source, ItemContainer container, int amount)
        {
            if (target == null || target.skin == 0 || !customSkins.Contains(target.skin)) return;
            ApplyCustomItemVisual(target, ResolveItemOwner(target, container));
        }

        private void OnItemDropped(Item item, BaseEntity entity)
        {
            if (item == null || item.skin == 0 || !customSkins.Contains(item.skin)) return;
            ApplyCustomItemVisual(item, null);
        }

        private object OnItemAction(Item item, string action, BasePlayer player)
        {
            if (item == null || item.skin == 0 || !customSkins.Contains(item.skin)) return null;
            var def = ResolveItemDef(item);
            if (def == null || !def.IsCustom) return null;

            if (smokingByItemId.ContainsKey(def.ItemId) || def.ItemId == WholeInhaleItemId)
                return action == "drop" ? null : (object)false;

            if (action == "consume")
            {
                if (heartRescueByItemId.ContainsKey(def.ItemId))
                {
                    Notice(player, L(player, "heart_rescue.passive_only"));
                    return false;
                }
                if (def.ItemId == SaucedButtItemId)
                {
                    TryConsumeSaucedButt(item, player);
                    return false;
                }
                if (respawnByItemId.TryGetValue(def.ItemId, out var respProf))
                {
                    TryConsumeRespawn(item, player, respProf);
                    return false;
                }
                if (drugsByItemId.TryGetValue(def.ItemId, out var drugDef))
                {
                    TryConsumeEffect(item, player, drugDef);
                    return false;
                }
            }

            return (action == "drop" || action == "repair") ? null : (object)false;
        }

        private object CanAcceptItem(ItemContainer container, Item item, int targetPos)
        {
            if (item == null || item.skin == 0 || !customSkins.Contains(item.skin)) return null;
            if (container?.entityOwner is RidableHorse || container?.entityOwner is BaseAnimalNPC)
            {
                if (IsSmokingItem(item) || IsWholeInhaleItem(item)) return ItemContainer.CanAcceptResult.CannotAccept;
            }
            return null;
        }

        private object OnItemRepair(BasePlayer player, Item item)
        {
            if (item != null && item.skin != 0 && customSkins.Contains(item.skin) && (IsSmokingItem(item) || IsWholeInhaleItem(item)))
                return false;
            return null;
        }

        private Item OnItemSplit(Item item, int amount)
        {
            if (item == null || item.skin == 0 || !customSkins.Contains(item.skin)) return null;
            var def = ResolveItemDef(item);
            if (def == null || !smokingByItemId.TryGetValue(def.ItemId, out var smoke)) return null;
            // Partially smoked sticks have amount == 1; for unused stacks ensure split keeps full condition.
            if (!IsSmokingUnused(item, smoke)) return null;
            NextTick(() =>
            {
                if (item.IsValid()) ApplyCustomItemVisual(item);
                var owner = item.GetOwnerPlayer();
                if (owner != null) RefreshPlayerItemIcons(owner);
            });
            return null;
        }

        private void GiveReward(BasePlayer player, string itemId, int amount)
        {
            if (!ready || player?.inventory == null || amount <= 0) return;
            int limit = GetStackLimit(itemId);
            int givenTotal = 0;
            int bannerItemId = 0;
            string bannerName = string.Empty;
            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;

            while (amount > 0)
            {
                int chunk = Math.Min(amount, limit);
                Item item = CreateCustomItem(itemId, chunk, player);
                if (item == null) break;
                amount -= chunk;

                if (bannerItemId == 0 && item.info != null)
                {
                    bannerItemId = item.info.itemid;
                    bannerName = ItemDisplayName(player, itemId);
                }

                int before = item.amount;
                bool stored = MoveRewardToContainer(item, player.inventory.containerMain, player) ||
                    MoveRewardToContainer(item, player.inventory.containerBelt, player) ||
                    (wearBackpack != null && MoveRewardToContainer(item, wearBackpack, player));

                if (stored || !item.IsValid() || item.amount <= 0)
                {
                    givenTotal += before;
                    continue;
                }

                givenTotal += Math.Max(0, before - item.amount);
                if (item.amount > 0)
                    item.Drop(player.transform.position + Vector3.up * 0.25f, Vector3.zero);
            }

            if (givenTotal > 0 && bannerItemId != 0 && player.IsConnected && !player.IsDead())
            {
                player.Command("note.inv", bannerItemId, givenTotal, bannerName, (int)BaseEntity.GiveItemReason.ResourceHarvested);
                if (!drugsByItemId.ContainsKey(itemId) && itemId != CatClawItemId &&
                    itemsById.TryGetValue(itemId, out var mdef) && mdef.IsCustom &&
                    state.GuidedPlayers.Add(player.userID))
                {
                    stateDirty = true;
                    Notice(player, L(player, "notice.first_material_guide", bannerName));
                }
            }
        }

        private bool MoveRewardToContainer(Item item, ItemContainer container, BasePlayer player)
        {
            if (item == null || !item.IsValid() || item.amount <= 0) return true;
            if (container == null) return false;
            var def = ResolveItemDef(item);
            if (def != null && def.IsCustom && def.StackLimit > 1)
            {
                // Carriers with native stackable=1 skip auto-stacking unless targeting an occupied slot.
                var snapshot = container.itemList.ToArray();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    Item target = snapshot[i];
                    if (target == null || target == item || !target.IsValid() || target.parent != container) continue;
                    if (!MatchesItem(target, def.ItemId) || target.amount >= target.MaxStackable()) continue;
                    if (target.hasCondition && (!smokingByItemId.TryGetValue(def.ItemId, out var smoke) || !IsSmokingUnused(target, smoke))) continue;
                    item.MoveToContainer(container, target.position, allowStack: true, ignoreStackLimit: false, sourcePlayer: player, allowSwap: false);
                    if (!item.IsValid() || item.amount <= 0) return true;
                }
            }
            return item.MoveToContainer(container, -1, allowStack: true, ignoreStackLimit: false, sourcePlayer: player, allowSwap: false);
        }

        private string Msg(BasePlayer player, string key, Dictionary<string, string> values = null)
        {
            if (string.IsNullOrEmpty(key)) return "";
            string text;
            string language = PlayerLanguage(player?.UserIDString);
            if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                text = config.Messages.TryGetValue(key, out var found) ? found : key;
            }
            else
            {
                string langKey = "msg." + key;
                string localized = lang.GetMessageByLanguage(langKey, this, language);
                text = localized != langKey ? localized : (config.Messages.TryGetValue(key, out var found) ? found : key);
            }
            if (values != null)
            {
                foreach (var pair in values)
                    text = text.Replace("{" + pair.Key + "}", pair.Value ?? "");
            }
            return text;
        }

        private void Notice(BasePlayer player, string text)
        {
            if (player != null && player.IsConnected && !string.IsNullOrEmpty(text))
                player.ChatMessage(text);
        }

        private bool CanUseEntity(BasePlayer player, BaseEntity entity)
        {
            if (!ready || player == null || entity == null || entity.IsDestroyed || !player.IsConnected || player.IsDead() || !ProtectionReady())
                return false;
            try
            {
                if (Interface.CallHook("CanLootEntity", player, entity) != null) return false;
                if (PreventLooting != null && PreventLooting.IsLoaded)
                {
                    var corpse = entity as LootableCorpse;
                    object result = corpse != null
                        ? PreventLooting.Call("CanLootEntity", player, corpse)
                        : PreventLooting.Call("xCanLootEntity", player, entity);
                    return result == null;
                }
                return IsOwnerOrTeammate(player, entity.OwnerID);
            }
            catch
            {
                return false;
            }
        }

        private bool CanHarvestEntity(BasePlayer player, BaseEntity entity)
        {
            if (!CanUseEntity(player, entity) || player.InSafeZone()) return false;
            if (entity is BasePlayer targetPlayer)
            {
                if (!targetPlayer.IsNpc || targetPlayer.InSafeZone()) return false;
            }
            if (entity is BaseCombatEntity combat && combat.IsDead()) return true;
            if (!IsOwnerOrTeammate(player, entity.OwnerID)) return false;

            try
            {
                var probe = new HitInfo { Initiator = player, HitEntity = entity };
                probe.damageTypes.Set(Rust.DamageType.Slash, 1f);
                if (Interface.CallHook("CanEntityTakeDamage", entity, probe) is bool allowedHook && !allowedHook)
                    return false;
                if (TruePVE == null || !TruePVE.IsLoaded)
                    return !config.Settings.RequirePvePlugins;
                // TruePVE.OnEntityTakeDamage returns null when allowed, true when blocked (zero reflection!)
                object blocked = TruePVE.Call("OnEntityTakeDamage", entity, probe);
                return blocked == null;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsOwnerOrTeammate(BasePlayer player, ulong ownerId)
        {
            if (ownerId == 0 || ownerId == player.userID) return true;
            if (player.currentTeam == 0) return false;
            var team = RelationshipManager.ServerInstance?.FindTeam(player.currentTeam);
            return team != null && team.members.Contains(ownerId);
        }

        #endregion

        #region Cross-Plugin External APIs (MeteorShower & GUIShop)

        [HookMethod("ZaoPills_GetMeteorPowderStackLimit")]
        private int ZaoPills_GetMeteorPowderStackLimit()
        {
            return ready && configValid ? GetStackLimit(MineralPowderItemId) : 0;
        }

        [HookMethod("ZaoPills_CreateMeteorPowder")]
        private Item ZaoPills_CreateMeteorPowder(int amount)
        {
            int limit = ZaoPills_GetMeteorPowderStackLimit();
            return amount > 0 && amount <= limit ? CreateCustomItem(MineralPowderItemId, amount) : null;
        }

        [HookMethod("ZaoPills_CreateItem")]
        private Item ZaoPills_CreateItem(string itemId, int amount, BasePlayer owner = null)
        {
            if (!ready || !configValid || string.IsNullOrWhiteSpace(itemId) || amount <= 0) return null;
            int limit = GetStackLimit(itemId);
            if (limit <= 0 || amount > limit) return null;
            return CreateCustomItem(itemId, amount, owner);
        }

        [HookMethod("ZaoPills_GetDisplayName")]
        private string ZaoPills_GetDisplayName(string itemId, string playerId)
        {
            if (!ready || !configValid || string.IsNullOrWhiteSpace(itemId)) return null;
            return ItemDisplayName(playerId, itemId);
        }

        private string ShopMedicineId(string shortname, ulong skin)
        {
            if (!ready || !configValid || skin == 0 || !customSkins.Contains(skin)) return null;
            if (!customByKey.TryGetValue(new ItemKey(shortname, skin), out var def)) return null;
            bool isDrug = drugsByItemId.ContainsKey(def.ItemId);
            bool isSmoke = smokingByItemId.ContainsKey(def.ItemId);
            bool isRespawn = respawnByItemId.ContainsKey(def.ItemId);
            if (!isDrug && !isSmoke && !isRespawn) return null;
            if (def.MenuFamily == "durability" && !durabilityReady) return null;
            if (def.MenuFamily == "sleep_bag" && !sleepBagReady) return null;
            if ((isDrug || isSmoke || isRespawn) && !patchesReady) return null;
            return def.ItemId;
        }

        private string ShopSellableMaterialId(string shortname, ulong skin)
        {
            if (!ready || !configValid || skin == 0 || !customSkins.Contains(skin)) return null;
            if (!customByKey.TryGetValue(new ItemKey(shortname, skin), out var def)) return null;
            if (def.ItemId == CatClawItemId) return null;
            if (drugsByItemId.ContainsKey(def.ItemId) || smokingByItemId.ContainsKey(def.ItemId) || respawnByItemId.ContainsKey(def.ItemId))
                return null;
            return def.ItemId;
        }

        [HookMethod("CanShopBuy")]
        private bool CanShopBuy(string shortname, ulong skin) => ShopMedicineId(shortname, skin) != null;

        [HookMethod("GetShopDisplayName")]
        private string GetShopDisplayName(string shortname, ulong skin, string playerId)
        {
            string id = ShopMedicineId(shortname, skin) ?? ShopSellableMaterialId(shortname, skin);
            return id == null ? null : ItemDisplayName(playerId, id);
        }

        [HookMethod("CreateShopItem")]
        private Item CreateShopItem(string shortname, ulong skin)
        {
            string id = ShopMedicineId(shortname, skin) ?? ShopSellableMaterialId(shortname, skin);
            if (id == null) return null;
            Item item = CreateCustomItem(id, 1);
            if (IsShopItem(item, shortname, skin)) return item;
            item?.Remove();
            return null;
        }

        [HookMethod("IsShopItem")]
        private bool IsShopItem(Item actual, string shortname, ulong skin)
        {
            string id = ShopMedicineId(shortname, skin) ?? ShopSellableMaterialId(shortname, skin);
            if (id == null || actual == null || !actual.IsValid() || actual.info?.shortname != shortname || actual.skin != skin ||
                actual.blueprintTarget != 0 || actual.instanceData != null || actual.amount < 1 || actual.amount > GetStackLimit(id))
                return false;

            var def = itemsById[id];
            if (!smokingByItemId.TryGetValue(id, out var smoke))
                return !actual.hasCondition && IsAllowedCustomItemName(actual, def, null);

            if (!actual.hasCondition || float.IsNaN(actual.condition) || float.IsInfinity(actual.condition) ||
                actual.maxCondition != smoke.MaxCondition || actual.condition <= 0f || actual.condition > smoke.MaxCondition)
                return false;

            int remaining = SmokingPuffsLeft(actual, smoke);
            if (remaining <= 0 || Math.Abs(actual.condition - SmokingConditionForPuffs(remaining, smoke)) > smoke.MaxCondition * 0.000001f ||
                (!IsSmokingUnused(actual, smoke) && actual.amount != 1))
                return false;

            return IsAllowedCustomItemName(actual, def, smoke);
        }

        [HookMethod("GetShopConditionFactor")]
        private double GetShopConditionFactor(Item actual, string shortname, ulong skin)
        {
            if (!IsShopItem(actual, shortname, skin)) return -1d;
            string id = ResolveItemId(actual);
            if (id != null && smokingByItemId.TryGetValue(id, out var smoke))
                return (double)SmokingPuffsLeft(actual, smoke) / smoke.PuffsPerItem;
            return 1d;
        }

        #endregion

        #region Player Lifecycle & Active Item Tracking

        private void OnPlayerActiveInit(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            RefreshPlayerItemIcons(player);
            UpdateActiveItemTrackers(player, player.GetActiveItem());
            if (!ready) return;

            effectOnlineClocks[player.userID] = Time.realtimeSinceStartupAsDouble;
            AddEffectInventoryButton(player);
            ApplyEffectVisuals(player);
            if (moodCalmPlayers.TryGetValue(player.userID, out int initCalmTier) && initCalmTier > 0)
                ApplyMoodCalmMetabolism(player, initCalmTier);
            SendPlayerEnvironment(player, HasEffectiveClearVision(player.userID));
            RefreshEffectAttire(player);
            player.SendNetworkUpdate();
            RefreshSleepBagOptions(player);
            RenderSmokingUi(player);
            HandleRespawnOnConnect(player);
            TryDeliverPendingCatalyst(player);
            SyncStarterHintTrackers(player.userID);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (!configValid || player == null) return;
            OnPlayerActiveInit(player);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            ulong uid = player.userID;
            if (ready)
            {
                bool hadEffects = state?.Effects != null && state.Effects.TryGetValue(uid, out var g) && g != null && g.Count > 0;
                AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
                if (hadEffects) stateDirty = true;
            }
            effectOnlineClocks.Remove(uid);
            effectOpenPanels.Remove(uid);
            effectCancelRequests.Remove(uid);
            pendingNightHintPlayers.Remove(uid);
            pendingCombatHintPlayers.Remove(uid);
            effectRenderedRows.Remove(uid);
            effectVisionShown.Remove(uid);
            effectButtonShown.Remove(uid);
            DestroyEffectUi(player);
            CloseCraft(player);
            ClearPlayerOrganProgress(uid);
            DestroySmokingUi(player, true);
            smokingWatchers.Remove(uid);
            catClawHolders.Remove(uid);
            organBlockNoticeUntil.Remove(uid);
            heartRescueInvulnUntil.Remove(uid);
            heartRescueFailedWhileWounded.Remove(uid);
            heartRescueCooldownNotifiedFrame.Remove(uid);
            DestroyHeartRescueInvulnUi(player);
            SyncInputSubscription();
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player == null) return;
            ulong uid = player.userID;
            if (ready) AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            effectOpenPanels.Remove(uid);
            effectCancelRequests.Remove(uid);
            effectRenderedRows.Remove(uid);
            effectVisionShown.Remove(uid);
            effectButtonShown.Remove(uid);
            DestroyEffectUi(player);
            CloseCraft(player);
            ClearPlayerOrganProgress(uid);
            DestroySmokingUi(player, true);
            DestroyHeartRescueInvulnUi(player);
            heartRescueInvulnUntil.Remove(uid);
            heartRescueFailedWhileWounded.Remove(uid);
            heartRescueCooldownNotifiedFrame.Remove(uid);
            catClawHolders.Remove(uid);
            ConfirmRespawnDeath(player, info);
        }

        private void OnPlayerRespawned(BasePlayer player)
        {
            if (player == null) return;
            heartRescueFailedWhileWounded.Remove(player.userID);
            ApplyPendingRespawnRestore(player);
            NextTick(() =>
            {
                if (player == null || !player.IsConnected || player.IsDead()) return;
                AddEffectInventoryButton(player);
                ApplyEffectVisuals(player);
                if (HasEffectiveClearVision(player.userID))
                    SendPlayerEnvironment(player, true);
                UpdateActiveItemTrackers(player, player.GetActiveItem());
                TryGrantStarterSamples(player);
            });
        }

        private void SyncStarterHintTrackers(ulong uid)
        {
            if (!ready || config?.Settings == null || !config.Settings.StarterSampleEnabled || state == null)
            {
                pendingNightHintPlayers.Remove(uid);
                pendingCombatHintPlayers.Remove(uid);
                return;
            }

            if (state.StarterSamplesGranted.Contains(uid))
            {
                if (!state.NightLsdHinted.Contains(uid)) pendingNightHintPlayers.Add(uid);
                else pendingNightHintPlayers.Remove(uid);

                if (!state.CombatBlueHinted.Contains(uid)) pendingCombatHintPlayers.Add(uid);
                else pendingCombatHintPlayers.Remove(uid);
            }
            else
            {
                pendingNightHintPlayers.Remove(uid);
                pendingCombatHintPlayers.Remove(uid);
            }
        }

        private void TryGrantStarterSamples(BasePlayer player)
        {
            if (!ready || stateLoadFailed || config?.Settings == null || !config.Settings.StarterSampleEnabled) return;
            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead() || !player.userID.IsSteamId()) return;
            if (state.StarterSamplesGranted.Contains(player.userID))
            {
                SyncStarterHintTrackers(player.userID);
                return;
            }

            state.StarterSamplesGranted.Add(player.userID);
            stateDirty = true;

            if (!string.IsNullOrEmpty(config.Settings.StarterSampleLsdId) && itemsById.ContainsKey(config.Settings.StarterSampleLsdId))
            {
                Item lsd = CreateCustomItem(config.Settings.StarterSampleLsdId, 1, player);
                if (lsd != null && !player.inventory.GiveItem(lsd))
                    lsd.Drop(player.GetDropPosition(), player.GetDropVelocity());
            }

            if (!string.IsNullOrEmpty(config.Settings.StarterSampleBlueId) && itemsById.ContainsKey(config.Settings.StarterSampleBlueId))
            {
                Item blue = CreateCustomItem(config.Settings.StarterSampleBlueId, 1, player);
                if (blue != null && !player.inventory.GiveItem(blue))
                    blue.Drop(player.GetDropPosition(), player.GetDropVelocity());
            }

            SyncStarterHintTrackers(player.userID);
        }

        private bool PlayerCarriesCustomItem(BasePlayer player, string itemId)
        {
            if (player?.inventory == null || string.IsNullOrEmpty(itemId)) return false;
            var containers = new[] { player.inventory.containerMain, player.inventory.containerBelt };
            for (int c = 0; c < containers.Length; c++)
            {
                var list = containers[c]?.itemList;
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    if (MatchesItem(list[i], itemId)) return true;
                }
            }
            return false;
        }

        private void CheckPendingNightSampleHints()
        {
            if (pendingNightHintPlayers.Count == 0 || !IsServerNight()) return;
            string lsdId = config?.Settings?.StarterSampleLsdId;
            if (string.IsNullOrEmpty(lsdId)) return;

            foreach (ulong uid in pendingNightHintPlayers.ToArray())
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected || p.IsDead()) continue;

                if (visionPlayers.ContainsKey(uid))
                {
                    state.NightLsdHinted.Add(uid);
                    pendingNightHintPlayers.Remove(uid);
                    stateDirty = true;
                    continue;
                }

                if (!PlayerCarriesCustomItem(p, lsdId)) continue;

                state.NightLsdHinted.Add(uid);
                pendingNightHintPlayers.Remove(uid);
                stateDirty = true;

                string code = lang.GetLanguage(p.UserIDString) ?? "en";
                if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                    p.ChatMessage("<color=#7EC8E3>[吃枣药丸]</color> 天黑看不清？打开背包点击「粗制LSD」喝下即可夜视，夜晚采集还有 5 倍倍率。");
                else if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                    p.ChatMessage("<color=#7EC8E3>[ZaoPills]</color> Темно? Откройте инвентарь и выпейте «Грубый ЛСД» для ночного зрения — ночью сбор 5x.");
                else
                    p.ChatMessage("<color=#7EC8E3>[ZaoPills]</color> Too dark? Open inventory and drink your starter Crude LSD for instant night vision (night gather is 5x).");
            }
        }

        private void TrySendCombatBlueSampleHint(BasePlayer victim, HitInfo hit)
        {
            if (pendingCombatHintPlayers.Count == 0 || victim == null || hit == null) return;
            ulong uid = victim.userID;
            if (!pendingCombatHintPlayers.Contains(uid)) return;
            if (hit.Initiator == null || hit.Initiator == victim) return;
            if (hit.damageTypes == null || hit.damageTypes.Total() < 1f) return;

            if (maxHealthOverrides.ContainsKey(uid))
            {
                state.CombatBlueHinted.Add(uid);
                pendingCombatHintPlayers.Remove(uid);
                stateDirty = true;
                return;
            }

            string blueId = config?.Settings?.StarterSampleBlueId;
            if (string.IsNullOrEmpty(blueId) || !PlayerCarriesCustomItem(victim, blueId)) return;

            state.CombatBlueHinted.Add(uid);
            pendingCombatHintPlayers.Remove(uid);
            stateDirty = true;

            string code = lang.GetLanguage(victim.UserIDString) ?? "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                victim.ChatMessage("<color=#7EC8E3>[吃枣药丸]</color> 战斗前可打开背包点击「粗制蓝色小药丸」喝下临时加血上限；超市/加油站门口的巨型白羽鸡适合新手练手。");
            else if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                victim.ChatMessage("<color=#7EC8E3>[ZaoPills]</color> Выпейте «Грубую синюю пилюлю» из инвентаря для временного запаса HP; для разминки попробуйте гигантского бройлера у супермаркета.");
            else
                victim.ChatMessage("<color=#7EC8E3>[ZaoPills]</color> Tip: drink your starter Crude Small Blue Pill in inventory to boost Max HP before fights—try the giant Broiler at Supermarket/Gas Station.");
        }

        private void OnPlayerWound(BasePlayer player, HitInfo source)
        {
            if (player == null) return;
            NextTick(() =>
            {
                if (player == null || !player.IsWounded()) return;
                ClearPlayerOrganProgress(player.userID);
                CloseCraft(player);
            });
        }

        private void OnActiveItemChanged(BasePlayer player, Item oldItem, Item newItem)
        {
            if (player == null || !player.IsConnected) return;
            UpdateActiveItemTrackers(player, newItem);
            if (ready && patchesReady) RenderSmokingUi(player);
        }

        private void UpdateActiveItemTrackers(BasePlayer player, Item active)
        {
            if (player == null) return;
            ulong uid = player.userID;
            string itemId = ResolveItemId(active);

            if (itemId == CatClawItemId) catClawHolders.Add(uid);
            else catClawHolders.Remove(uid);

            bool shouldWatchInput = (itemId != null && smokingByItemId.ContainsKey(itemId)) || dizzyPlayers.Contains(uid);
            if (shouldWatchInput) smokingWatchers.Add(uid);
            else smokingWatchers.Remove(uid);
            SyncInputSubscription();
        }

        private void SyncInputSubscription()
        {
            bool need = smokingWatchers.Count > 0 || dizzyPlayers.Count > 0;
            if (need && !inputSubscribed)
            {
                Subscribe(nameof(OnPlayerInput));
                inputSubscribed = true;
            }
            else if (!need && inputSubscribed)
            {
                Unsubscribe(nameof(OnPlayerInput));
                inputSubscribed = false;
            }
        }

        #endregion

        #region Effects Engine, Personal Daylight, Durability & Sleeping Bags

        private readonly Dictionary<ulong, double> effectOnlineClocks = new Dictionary<ulong, double>();
        private readonly HashSet<ulong> effectOpenPanels = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> effectCancelRequests = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, string> effectRenderedRows = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> effectVisionShown = new HashSet<ulong>();
        private readonly HashSet<ulong> effectButtonShown = new HashSet<ulong>();

        private Dictionary<string, ActiveDrug> GetPlayerEffects(ulong playerId, bool create = false)
        {
            if (!state.Effects.TryGetValue(playerId, out var groups) && create)
            {
                groups = new Dictionary<string, ActiveDrug>(StringComparer.Ordinal);
                state.Effects[playerId] = groups;
            }
            return groups;
        }

        private bool IsServerNight()
        {
            return TOD_Sky.Instance != null && TOD_Sky.Instance.IsNight;
        }

        private bool HasEffectiveClearVision(ulong playerId)
        {
            if (visionPlayers.ContainsKey(playerId)) return true;
            return overtimePlayers.Count > 0 && overtimePlayers.Contains(playerId) && IsServerNight();
        }

        private void RebuildActiveEffectCaches()
        {
            maxHealthOverrides.Clear();
            freeBreathingPlayers.Clear();
            visionPlayers.Clear();
            sleepBagPlayers.Clear();
            durabilityPlayers.Clear();
            moodCalmPlayers.Clear();
            adrenalinePlayers.Clear();
            halfStepPlayers.Clear();
            overtimePlayers.Clear();

            if (state?.Effects == null) return;
            foreach (var pair in state.Effects)
                RebuildPlayerEffectCache(pair.Key, pair.Value);
        }

        private void RebuildPlayerEffectCache(ulong playerId, Dictionary<string, ActiveDrug> groups = null)
        {
            maxHealthOverrides.Remove(playerId);
            freeBreathingPlayers.Remove(playerId);
            visionPlayers.Remove(playerId);
            sleepBagPlayers.Remove(playerId);
            durabilityPlayers.Remove(playerId);
            moodCalmPlayers.Remove(playerId);
            adrenalinePlayers.Remove(playerId);
            halfStepPlayers.Remove(playerId);
            overtimePlayers.Remove(playerId);

            if (groups == null) state.Effects.TryGetValue(playerId, out groups);
            if (groups == null || groups.Count == 0) return;

            float bestHp = 0f;
            int bestCalmTier = 0;
            AdrenalineCache bestAdrenaline = default;
            HalfStepCache bestHalfStep = default;
            foreach (var active in groups.Values)
            {
                if (active == null || active.Remaining <= 0d) continue;
                if (active.MaxHealth > bestHp && !float.IsNaN(active.MaxHealth) && !float.IsInfinity(active.MaxHealth))
                    bestHp = active.MaxHealth;
                if (active.FreeBreathing)
                    freeBreathingPlayers.Add(playerId);
                if (!string.IsNullOrEmpty(active.VisionMode))
                    visionPlayers[playerId] = active.VisionMode;
                if (active.FreeSleepBags)
                    sleepBagPlayers.Add(playerId);
                if (active.GroupId == "durability" || active.DurabilityReduction > 0f || active.DurabilityRepairFraction > 0f)
                    durabilityPlayers.Add(playerId);
                if (active.MoodCalmTier > bestCalmTier)
                    bestCalmTier = active.MoodCalmTier;
                if (active.LifestealRatio > bestAdrenaline.Ratio && !float.IsNaN(active.LifestealRatio) && !float.IsInfinity(active.LifestealRatio))
                {
                    bestAdrenaline = new AdrenalineCache
                    {
                        Ratio = active.LifestealRatio,
                        CapPerSec = active.LifestealCapPerSec
                    };
                }
                if (active.DamageReductionStand > bestHalfStep.StandReduction && !float.IsNaN(active.DamageReductionStand) && !float.IsInfinity(active.DamageReductionStand))
                {
                    bestHalfStep = new HalfStepCache
                    {
                        StandReduction = active.DamageReductionStand,
                        MoveReduction = active.DamageReductionMove
                    };
                }
                if (active.OvertimeShift)
                    overtimePlayers.Add(playerId);
            }
            if (bestHp > 0f) maxHealthOverrides[playerId] = bestHp;
            if (bestCalmTier > 0) moodCalmPlayers[playerId] = bestCalmTier;
            if (bestAdrenaline.Ratio > 0f) adrenalinePlayers[playerId] = bestAdrenaline;
            if (bestHalfStep.StandReduction > 0f || bestHalfStep.MoveReduction > 0f) halfStepPlayers[playerId] = bestHalfStep;
        }

        private static int CompareEffectPriority(int strength, int quality, ActiveDrug current)
        {
            if (current == null) return 1;
            int cmp = strength.CompareTo(current.Strength);
            return cmp != 0 ? cmp : quality.CompareTo(current.Quality);
        }

        private ActiveDrug BuildActiveDrug(DrugDef drug)
        {
            if (drug == null || !itemsById.TryGetValue(drug.ItemId, out var itemDef) || drug.Effects.Count == 0)
                return null;
            var active = new ActiveDrug
            {
                InstanceId = Guid.NewGuid().ToString("N"),
                DrugId = drug.DrugId,
                ItemId = drug.ItemId,
                GroupId = drug.GroupId,
                DisplayName = itemDef.DisplayName,
                DescriptionKey = itemDef.DescriptionKey,
                UiProfile = drug.UiProfileId,
                Strength = drug.StrengthRank,
                Quality = drug.QualityRank,
                Remaining = drug.DurationSeconds
            };
            foreach (var ef in drug.Effects)
            {
                switch (ef.EffectKind)
                {
                    case "sleep_bag_cooldown": active.FreeSleepBags = ef.NumericValue == 1f; break;
                    case "durability": active.DurabilityReduction = ef.NumericValue; break;
                    case "durability_repair": active.DurabilityRepairFraction = ef.NumericValue; break;
                    case "max_health": active.MaxHealth = ef.NumericValue; break;
                    case "underwater_breathing": active.FreeBreathing = ef.NumericValue > 0f; break;
                    case "night_vision": active.VisionMode = ef.Mode; break;
                    case "mood_calm": active.MoodCalmTier = Mathf.Clamp(Mathf.RoundToInt(ef.NumericValue), 1, 4); break;
                    case "overtime_shift": active.OvertimeShift = ef.NumericValue > 0f; break;
                    case "lifesteal_ratio": active.LifestealRatio = ef.NumericValue; break;
                    case "lifesteal_cap_per_sec": active.LifestealCapPerSec = ef.NumericValue; break;
                    case "lifesteal_calories_per_5s": active.LifestealCaloriesPer5s = ef.NumericValue; break;
                    case "lifesteal_hydration_per_5s": active.LifestealHydrationPer5s = ef.NumericValue; break;
                    case "damage_reduction_stand": active.DamageReductionStand = ef.NumericValue; break;
                    case "damage_reduction_move": active.DamageReductionMove = ef.NumericValue; break;
                    default: return null;
                }
            }
            return active.Remaining > 0 && !string.IsNullOrEmpty(active.GroupId) ? active : null;
        }

        private bool IsEffectRendererAvailable(ActiveDrug active)
        {
            if (!patchesReady) return false;
            if (active.GroupId == "durability" && !durabilityReady) return false;
            if (active.GroupId == "sleep_bag" && !sleepBagReady) return false;
            if (string.IsNullOrEmpty(active.VisionMode)) return true;
            if (envSync == null || envSync.IsDestroyed) return false;
            return active.VisionMode == "daylight" || active.VisionMode == "green_daylight";
        }

        private static bool CanPlayerAccessConsumeItem(BasePlayer player, Item item)
        {
            if (player == null || item == null || item.parent == null) return false;
            if (item.IsLocked() || item.parent.IsLocked()) return false;
            if (item.GetOwnerPlayer() == player) return true;
            if (item.parent.playerOwner != null && item.parent.playerOwner != player) return false;
            var inv = player.inventory;
            return inv != null && inv.FindItemByUID(item.uid) == item;
        }

        private bool TryConsumeEffect(Item item, BasePlayer player, DrugDef drug)
        {
            if (!ready || !patchesReady || item == null || player == null || item.amount < 1 ||
                !player.IsConnected || player.IsDead() || player.IsSleeping() || player.IsWounded() ||
                player.IsRestrained || !player.CanInteract() || !CanPlayerAccessConsumeItem(player, item))
                return false;

            var consumable = item.info.GetComponent<ItemModConsume>();
            if (consumable == null || !consumable.CanDoAction(item, player)) return false;

            ActiveDrug next = BuildActiveDrug(drug);
            if (next == null || !IsEffectRendererAvailable(next))
            {
                Notice(player, L(player, "notice.drug_unavailable"));
                return false;
            }

            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            var groups = GetPlayerEffects(player.userID, true);
            groups.TryGetValue(next.GroupId, out var current);
            if (CompareEffectPriority(next.Strength, next.Quality, current) < 0)
            {
                Notice(player, L(player, "notice.drug_rejected"));
                return false;
            }

            groups[next.GroupId] = next;
            RebuildPlayerEffectCache(player.userID, groups);
            stateDirty = true;

            item.ReduceItemOwnership(1);
            item.amount -= 1;
            if (item.amount <= 0)
            {
                item.amount = 0;
                item.RemoveFromContainer();
                item.Remove();
            }
            else
            {
                item.MarkDirty();
            }

            effectOnlineClocks[player.userID] = Time.realtimeSinceStartupAsDouble;
            player.metabolism.MarkConsumption();
            GameObjectRef fx = consumable.GetConsumeEffect();
            if (fx != null && fx.isValid)
                Effect.server.Run(fx.resourcePath, player, 0u, new Vector3(0f, player.IsDucked() ? 1f : 2f, 0f), Vector3.zero);
            if (!string.IsNullOrEmpty(consumable.eatGesture))
                player.SignalBroadcast(BaseEntity.Signal.Gesture, consumable.eatGesture);

            ApplyEffectVisuals(player);
            if (next.MoodCalmTier > 0)
            {
                ApplyMoodCalmMetabolism(player, next.MoodCalmTier);
                ClearSmokingDizziness(player);
            }
            if (next.OvertimeShift && IsServerNight())
                ApplyOvertimeNightWarmth(player);
            SendPlayerEnvironment(player, HasEffectiveClearVision(player.userID));
            RefreshEffectAttire(player);
            player.SendNetworkUpdate();
            RefreshSleepBagOptions(player);
            if (effectOpenPanels.Contains(player.userID)) ShowEffectPanel(player);
            if (next.OvertimeShift)
            {
                string durText = FormatDuration(player, next.Remaining);
                if (IsServerNight())
                    Notice(player, L(player, "overtime.used_night", durText, config.Settings.OvertimeNightGatherSpeedMultiplier.ToString("0.#", DisplayCulture(player))));
                else
                    Notice(player, L(player, "overtime.used_day", durText));
            }
            else
            {
                Notice(player, L(player, "notice.drug_used", EffectDisplayName(player, next), FormatDuration(player, next.Remaining)));
            }
            return true;
        }

        private void SettleAllOnlineClocks()
        {
            if (!ready) return;
            double now = Time.realtimeSinceStartupAsDouble;
            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player != null && effectOnlineClocks.ContainsKey(player.userID))
                    AdvancePlayerEffects(player, now, false);
            }
        }

        private void TickEffects()
        {
            if (!ready || !patchesReady) return;
            double now = Time.realtimeSinceStartupAsDouble;
            AdvanceHeartRescueTimers(now);

            bool nightNow = IsServerNight();
            bool nightChanged = lastOvertimeNight.HasValue && lastOvertimeNight.Value != nightNow;
            lastOvertimeNight = nightNow;

            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected) continue;
                AdvancePlayerEffects(player, now, true);
                if (player.IsDead()) continue;

                AddEffectInventoryButton(player);
                ApplyEffectVisuals(player);
                if (moodCalmPlayers.Count > 0 && moodCalmPlayers.TryGetValue(player.userID, out int calmTier))
                    ApplyMoodCalmMetabolism(player, calmTier);
                if (overtimePlayers.Count > 0 && overtimePlayers.Contains(player.userID))
                {
                    if (nightNow)
                        ApplyOvertimeNightWarmth(player);
                    if (nightChanged)
                    {
                        SendPlayerEnvironment(player, HasEffectiveClearVision(player.userID));
                        RefreshEffectAttire(player);
                        Notice(player, L(player, nightNow ? "overtime.shift_night" : "overtime.shift_day"));
                    }
                }
                if (effectOpenPanels.Contains(player.userID)) ShowEffectPanel(player);

                if (effectCancelRequests.TryGetValue(player.userID, out string pendingId))
                {
                    var current = FindActiveDrugByInstance(player.userID, pendingId);
                    UiProfileDef prof = current != null && uiProfilesById.TryGetValue(current.UiProfile, out var p) ? p : null;
                    if (prof != null && prof.AllowCancel && prof.ConfirmCancel)
                        ShowEffectConfirmation(player, current, prof);
                    else
                    {
                        effectCancelRequests.Remove(player.userID);
                        CuiHelper.DestroyUi(player, BuffConfirmUi);
                    }
                }
            }
        }

        private void AdvancePlayerEffects(BasePlayer player, double now, bool allowNotify)
        {
            if (!ready || player == null) return;
            if (!effectOnlineClocks.TryGetValue(player.userID, out double prev))
            {
                effectOnlineClocks[player.userID] = now;
                return;
            }
            effectOnlineClocks[player.userID] = now;
            double elapsed = Math.Max(0d, now - prev);
            var groups = GetPlayerEffects(player.userID);
            if (groups == null || groups.Count == 0 || elapsed <= 0d) return;

            bool expired = false;
            advanceGroupKeysBuffer.Clear();
            foreach (string key in groups.Keys)
                advanceGroupKeysBuffer.Add(key);

            for (int i = 0; i < advanceGroupKeysBuffer.Count; i++)
            {
                string group = advanceGroupKeysBuffer[i];
                if (!groups.TryGetValue(group, out ActiveDrug active) || active == null) continue;
                double before = active.Remaining;
                active.Remaining = Math.Max(0d, before - elapsed);
                if (active.Remaining <= 0d)
                {
                    groups.Remove(group);
                    expired = true;
                    stateDirty = true;
                    if (allowNotify && player.IsConnected && !player.IsDead())
                        Notice(player, L(player, "notice.drug_ended", EffectDisplayName(player, active)));
                    continue;
                }

                if (group == "durability")
                    AdvanceDurabilityRepair(player, active, elapsed);
                else if (group == "overtime_shift")
                    AdvanceOvertimeRegen(player, active, elapsed);
                else if (group == "adrenaline")
                    AdvanceAdrenalineDrain(player, active, elapsed);

                if (uiProfilesById.TryGetValue(active.UiProfile, out var prof) && prof.Reminders.Count > 0)
                {
                    for (int r = 0; r < prof.Reminders.Count; r++)
                    {
                        var rem = prof.Reminders[r];
                        if (active.Remaining > rem.SecondsBeforeEnd || active.RemindersSent.Contains(rem.ReminderId))
                            continue;
                        active.RemindersSent.Add(rem.ReminderId);
                        stateDirty = true;
                        if (before > rem.SecondsBeforeEnd && player.IsConnected && !player.IsDead())
                            ShowEffectReminder(player, Msg(player, rem.MessageKey, BuildEffectTemplateValues(player, active)));
                    }
                }
            }

            if (groups.Count == 0) state.Effects.Remove(player.userID);

            if (expired)
            {
                RebuildPlayerEffectCache(player.userID, groups.Count > 0 ? groups : null);
                effectCancelRequests.Remove(player.userID);
                ClampPlayerHealth(player);
                ApplyEffectVisuals(player);
                SendPlayerEnvironment(player, HasEffectiveClearVision(player.userID));
                RefreshEffectAttire(player);
                player.SendNetworkUpdate();
                RefreshSleepBagOptions(player);
            }
        }

        private void EndEffect(BasePlayer player, ActiveDrug active)
        {
            var groups = GetPlayerEffects(player.userID);
            if (groups == null || !groups.TryGetValue(active.GroupId, out var current) || current.InstanceId != active.InstanceId)
                return;

            groups.Remove(active.GroupId);
            if (groups.Count == 0) state.Effects.Remove(player.userID);
            RebuildPlayerEffectCache(player.userID, groups.Count > 0 ? groups : null);
            stateDirty = true;

            effectCancelRequests.Remove(player.userID);
            CuiHelper.DestroyUi(player, BuffConfirmUi);
            ClampPlayerHealth(player);
            ApplyEffectVisuals(player);
            SendPlayerEnvironment(player, HasEffectiveClearVision(player.userID));
            RefreshEffectAttire(player);
            player.SendNetworkUpdate();
            RefreshSleepBagOptions(player);
            if (effectOpenPanels.Contains(player.userID)) ShowEffectPanel(player);
        }

        private ActiveDrug FindActiveDrugByInstance(ulong playerId, string instanceId)
        {
            var groups = GetPlayerEffects(playerId);
            if (groups == null) return null;
            foreach (var active in groups.Values)
                if (active.InstanceId == instanceId) return active;
            return null;
        }

        private void ClampPlayerHealth(BasePlayer player)
        {
            if (player == null || player.IsDead()) return;
            float maxHp = player.MaxHealth();
            if (player.health > maxHp) player.health = maxHp;
            player.metabolism?.SendChanges();
        }

        private float EvaluateMaxHealthWithout(BasePlayer player, ActiveDrug removed)
        {
            var groups = GetPlayerEffects(player.userID);
            if (groups == null || !groups.TryGetValue(removed.GroupId, out var current) || current.InstanceId != removed.InstanceId)
                return player.MaxHealth();
            groups.Remove(removed.GroupId);
            RebuildPlayerEffectCache(player.userID, groups);
            try { return player.MaxHealth(); }
            finally
            {
                groups[removed.GroupId] = current;
                RebuildPlayerEffectCache(player.userID, groups);
            }
        }

        private string EffectDisplayName(BasePlayer player, ActiveDrug active)
        {
            if (active == null) return "";
            return !string.IsNullOrEmpty(active.ItemId) && itemsById.ContainsKey(active.ItemId)
                ? ItemDisplayName(player, active.ItemId)
                : active.DisplayName;
        }

        private string QualityName(BasePlayer player, int quality)
        {
            switch (quality)
            {
                case 1: return L(player, "quality.1");
                case 2: return L(player, "quality.2");
                case 3: return L(player, "quality.3");
                case 4: return L(player, "quality.4");
                default: return L(player, "quality.0");
            }
        }

        private string FormatDuration(BasePlayer player, double seconds)
        {
            int total = Math.Max(0, (int)Math.Ceiling(seconds));
            if (total >= 3600) return L(player, "time.hm", total / 3600, (total % 3600) / 60);
            return L(player, "time.ms", total / 60, total % 60);
        }

        private CultureInfo DisplayCulture(BasePlayer player) =>
            PlayerLanguage(player?.UserIDString) == "ru"
                ? CultureInfo.GetCultureInfo("ru-RU")
                : CultureInfo.InvariantCulture;

        private Dictionary<string, string> BuildEffectTemplateValues(BasePlayer player, ActiveDrug active)
        {
            var numbers = DisplayCulture(player);
            float current = player?.health ?? 0f;
            float before = player?.MaxHealth() ?? 100f;
            float after = player == null ? 100f : EvaluateMaxHealthWithout(player, active);
            return new Dictionary<string, string>
            {
                ["drug_name"] = EffectDisplayName(player, active),
                ["quality_name"] = QualityName(player, active.Quality),
                ["remaining_time"] = FormatDuration(player, active.Remaining),
                ["remaining_seconds"] = Math.Ceiling(active.Remaining).ToString(numbers),
                ["max_health_before"] = before.ToString("0.##", numbers),
                ["max_health_after"] = after.ToString("0.##", numbers),
                ["current_health"] = current.ToString("0.##", numbers),
                ["health_after_cancel"] = Math.Min(current, after).ToString("0.##", numbers)
            };
        }

        private string DrugFacts(BasePlayer player, string itemId)
        {
            var numbers = DisplayCulture(player);
            if (smokingByItemId.TryGetValue(itemId, out var smoke))
            {
                return L(player, "facts.smoke",
                    smoke.HealPerPuff.ToString("0", numbers),
                    smoke.PuffsPerItem,
                    smoke.PuffIntervalSeconds.ToString("0.#", numbers),
                    smoke.DizzinessSeconds.ToString("0.#", numbers));
            }
            if (itemId == WholeInhaleItemId)
            {
                int minPuffs = Math.Max(1, config.Settings.WholeInhaleMinPuffs);
                int pct = Mathf.RoundToInt(Mathf.Max(0.5f, config.Settings.WholeInhaleHealMultiplier) * 100f);
                int maxUses = Math.Max(1, config.Settings.WholeInhaleMaxUses);
                return L(player, "facts.whole_inhale",
                    minPuffs,
                    pct,
                    config.Settings.WholeInhaleDizzinessSeconds.ToString("0.#", numbers),
                    maxUses);
            }
            if (itemId == SaucedButtItemId)
                return L(player, "facts.sauced_butt");
            if (heartRescueByItemId.TryGetValue(itemId, out var hr))
            {
                string clears = L(player, hr.ClearHazards ? "facts.heart_rescue_clears_all" : "facts.heart_rescue_clears_bleed");
                string failNote = hr.TriggerChance < 0.9999f ? L(player, "facts.heart_rescue_fail_note") : "";
                return L(player, "facts.heart_rescue",
                    Mathf.RoundToInt(Mathf.Clamp01(hr.TriggerChance) * 100f).ToString(numbers),
                    Mathf.RoundToInt(Mathf.Clamp01(hr.HealFraction) * 100f).ToString(numbers),
                    hr.MinHealHealth.ToString("0", numbers),
                    clears,
                    hr.InvulnSeconds.ToString("0.#", numbers),
                    hr.CooldownSeconds.ToString("0", numbers),
                    failNote);
            }
            if (!drugsByItemId.TryGetValue(itemId, out var drug)) return "";
            int sec = drug.DurationSeconds;
            string duration = sec % 3600 == 0
                ? L(player, "time.hours", (sec / 3600).ToString(numbers))
                : L(player, "time.minutes", (sec / 60f).ToString("0.#", numbers));
            var facts = new List<string>();
            float lsRatio = 0f, lsCap = 0f, lsCal = 0f, lsHyd = 0f;
            float hsStand = 0f, hsMove = 0f;
            foreach (var ef in drug.Effects)
            {
                switch (ef.EffectKind)
                {
                    case "sleep_bag_cooldown": facts.Add(L(player, "facts.sleep_bag")); break;
                    case "max_health": facts.Add(L(player, "facts.max_health", ef.NumericValue.ToString("0.##", numbers))); break;
                    case "underwater_breathing": facts.Add(L(player, "facts.breath")); break;
                    case "durability": facts.Add(L(player, "facts.durability", (ef.NumericValue * 100f).ToString("0.#", numbers))); break;
                    case "durability_repair": facts.Add(L(player, "facts.durability_repair", (ef.NumericValue * 100f).ToString("0.#", numbers))); break;
                    case "night_vision": facts.Add(L(player, ef.Mode == "green_daylight" ? "facts.night_green" : "facts.night_clear")); break;
                    case "mood_calm": facts.Add(L(player, "facts.prozac." + Mathf.Clamp(Mathf.RoundToInt(ef.NumericValue), 1, 4))); break;
                    case "lifesteal_ratio": lsRatio = ef.NumericValue; break;
                    case "lifesteal_cap_per_sec": lsCap = ef.NumericValue; break;
                    case "lifesteal_calories_per_5s": lsCal = ef.NumericValue; break;
                    case "lifesteal_hydration_per_5s": lsHyd = ef.NumericValue; break;
                    case "damage_reduction_stand": hsStand = ef.NumericValue; break;
                    case "damage_reduction_move": hsMove = ef.NumericValue; break;
                    case "overtime_shift":
                        facts.Add(L(player, "facts.overtime_brew",
                            config.Settings.OvertimeNightGatherSpeedMultiplier.ToString("0.#", numbers),
                            (config.Settings.OvertimeNightCoinChance * 100f).ToString("0.#", numbers),
                            config.Settings.OvertimeNightCoinAmount.ToString("0.##", numbers)));
                        break;
                }
            }
            if (lsRatio > 0f)
            {
                facts.Add(L(player, "facts.adrenaline",
                    (lsRatio * 100f).ToString("0.#", numbers),
                    lsCap.ToString("0.#", numbers),
                    lsCal.ToString("0.#", numbers),
                    lsHyd.ToString("0.#", numbers)));
            }
            if (hsStand > 0f || hsMove > 0f)
            {
                facts.Add(L(player, "facts.half_step",
                    (hsStand * 100f).ToString("0.#", numbers),
                    (hsMove * 100f).ToString("0.#", numbers)));
            }
            facts.Add(L(player, "facts.duration", duration));
            return string.Join(L(player, "facts.sep"), facts);
        }

        // --- Harmony Patches for Effects ---

        private static bool Patch_ItemConsume_Prefix(Item item, BasePlayer player)
        {
            var p = instance;
            if (p == null || item == null || item.skin == 0 || !p.customSkins.Contains(item.skin)) return true;
            var def = p.ResolveItemDef(item);
            if (def == null || !def.IsCustom) return true;
            if (def.ItemId == SaucedButtItemId)
            {
                p.TryConsumeSaucedButt(item, player);
                return false;
            }
            if (p.heartRescueByItemId.ContainsKey(def.ItemId))
            {
                p.Notice(player, p.L(player, "heart_rescue.passive_only"));
                return false;
            }
            if (p.respawnByItemId.TryGetValue(def.ItemId, out var respProf))
            {
                p.TryConsumeRespawn(item, player, respProf);
                return false;
            }
            if (p.drugsByItemId.TryGetValue(def.ItemId, out var drugDef))
            {
                p.TryConsumeEffect(item, player, drugDef);
                return false;
            }
            return true;
        }

        private static void Patch_PlayerMaxHealth_Postfix(BasePlayer __instance, ref float __result)
        {
            var p = instance;
            if (p == null || __instance == null || p.maxHealthOverrides.Count == 0) return;
            if (!p.ready && p.coreStarted) return;
            if (p.maxHealthOverrides.TryGetValue(__instance.userID, out float bonus) && bonus > __result)
                __result = bonus;
        }

        private static void Patch_PlayerSave_Postfix(BasePlayer __instance, BaseNetworkable.SaveInfo info)
        {
            var p = instance;
            if (p == null || info.forDisk || __instance == null || !p.ready ||
                p.maxHealthOverrides.Count == 0 || info.msg?.baseCombat == null) return;
            if (p.maxHealthOverrides.ContainsKey(__instance.userID))
                info.msg.baseCombat.maxHealthOverride = __instance.MaxHealth();
        }

        private static bool Patch_PlayerAirFactor_Prefix(BasePlayer __instance, ref float __result)
        {
            var p = instance;
            if (p == null || !p.ready || __instance == null || p.freeBreathingPlayers.Count == 0) return true;
            if (!p.freeBreathingPlayers.Contains(__instance.userID) || !__instance.IsConnected || __instance.IsDead())
                return true;
            __result = 1f;
            return false;
        }

        // 0.2 Hz single-entity EnvSync update: zero BaseNetworkable.CanUseNetworkCache patch!
        private static bool Patch_EnvSyncUpdate_Prefix(EnvSync __instance)
        {
            var p = instance;
            if (p == null || !p.ready || (p.visionPlayers.Count == 0 && (p.overtimePlayers.Count == 0 || !p.IsServerNight())) || __instance == null || __instance.net?.group == null)
                return true;

            var subscribers = __instance.net.group.subscribers;
            if (subscribers == null || subscribers.Count == 0) return true;

            // Send real environment via native per-connection SendAsSnapshot (preserves conn.validate.entityUpdates)
            // and noon snapshot to active vision players (zero flicker).
            __instance.InvalidateNetworkCache();
            for (int i = 0; i < subscribers.Count; i++)
            {
                Connection conn = subscribers[i];
                if (conn == null || !conn.active) continue;
                var bp = conn.player as BasePlayer;
                if (bp != null && bp.IsConnected && !bp.IsDead() && p.HasEffectiveClearVision(bp.userID))
                    p.SendEnvSyncPacket(__instance, conn, true);
                else
                    __instance.SendAsSnapshot(conn);
            }
            return false;
        }

        private void SendEnvSyncPacket(EnvSync sync, Connection conn, bool forceNoon)
        {
            if (sync == null || sync.IsDestroyed || conn == null || !conn.active || Net.sv == null) return;
            NetWrite write = Net.sv.StartWrite();
            if (write == null) return;
            conn.validate.entityUpdates++;
            write.PacketID(Message.Type.Entities);
            write.UInt32(conn.validate.entityUpdates);
            using (ProtoBuf.Entity entity = Facepunch.Pool.Get<ProtoBuf.Entity>())
            {
                var info = new BaseNetworkable.SaveInfo
                {
                    forConnection = conn,
                    forDisk = false,
                    msg = entity,
                    cachedTime = BaseNetworkable.ThreadSafeTime.TakeSnapshot()
                };
                sync.Save(info);
                if (forceNoon && entity.environment != null)
                    entity.environment.dateTime = DateTime.FromBinary(entity.environment.dateTime).Date.AddHours(12).ToBinary();
                entity.WriteToStream(write);
            }
            write.Send(new SendInfo(conn));
        }

        private void SendPlayerEnvironment(BasePlayer player, bool forceNoon)
        {
            if (envSync == null || envSync.IsDestroyed || player?.net?.connection == null || !player.IsConnected)
                return;
            if (forceNoon)
                SendEnvSyncPacket(envSync, player.net.connection, true);
            else
                envSync.SendAsSnapshot(player.net.connection);
        }

        private static void Patch_InventorySave_Postfix(PlayerInventory __instance, bool bForDisk, ProtoBuf.PlayerInventory __result)
        {
            var p = instance;
            if (p == null || bForDisk || __result?.invWear?.contents == null || (p.visionPlayers.Count == 0 && p.overtimePlayers.Count == 0) || p.nvgItemId < 0)
                return;
            var player = __instance?.GetBaseEntity() as BasePlayer;
            if (player == null || !p.HasEffectiveClearVision(player.userID)) return;
            var contents = __result.invWear.contents;
            for (int i = 0; i < contents.Count; i++)
            {
                if (contents[i].itemid == p.nvgItemId)
                    contents[i].flags &= ~(int)Item.Flag.IsOn;
            }
        }

        private void RefreshEffectAttire(BasePlayer player)
        {
            if (player?.inventory?.containerWear == null || !player.IsConnected) return;
            player.inventory.SendUpdatedInventoryInternal(
                PlayerInventory.Type.Wear,
                player.inventory.containerWear,
                PlayerInventory.NetworkInventoryMode.LocalPlayer);
        }

        // --- Durability (502 Glue) ---

        private bool IsDurabilityPlayerEligible(BasePlayer player)
        {
            return ready && durabilityReady && patchesReady && player != null &&
                player.IsConnected && !player.IsDead() && !player.IsSleeping() &&
                !player.IsWounded() && !player.IsRestrained && player.CanInteract();
        }

        private bool IsDurabilityTarget(Item item, BasePlayer player, bool requireRepair)
        {
            if (item?.info == null || !item.hasCondition || item.condition <= 0f || item.maxCondition <= 0f)
                return false;
            if (IsCustomItem(item) || item.GetOwnerPlayer() != player || player.GetActiveItem() != item)
                return false;
            if (!durabilityByShortname.TryGetValue(item.info.shortname, out var target))
                return false;
            return requireRepair ? target.AllowRepair : target.ReduceWear;
        }

        private void OnLoseCondition(Item item, ref float amount)
        {
            if (!ready || (durabilityPlayers.Count == 0 && overtimePlayers.Count == 0 && catClawHolders.Count == 0)) return;
            if (amount <= 0f || float.IsNaN(amount) || float.IsInfinity(amount) || item == null) return;

            // Suppress vanilla wear when cat_claw performs a live organ harvest hit
            if (catClawHolders.Count > 0 && item.skin != 0 && customSkins.Contains(item.skin) && MatchesItem(item, CatClawItemId))
            {
                var owner = item.GetOwnerPlayer();
                if (owner != null && !applyingCatClawWear &&
                    lastCatClawOrganHitFrame.TryGetValue(owner.userID, out int frame) && frame == Time.frameCount)
                {
                    amount = 0f;
                }
                return;
            }

            // Overtime Brew: zero wear on gathering tools (day & night)
            if (overtimePlayers.Count > 0 && item.info != null && !IsCustomItem(item) && overtimeGatherTools.Contains(item.info.shortname))
            {
                var otOwner = item.GetOwnerPlayer();
                if (otOwner != null && overtimePlayers.Contains(otOwner.userID) && otOwner.IsConnected && !otOwner.IsDead())
                {
                    amount = 0f;
                    return;
                }
            }

            if (durabilityPlayers.Count == 0) return;
            BasePlayer player = item.GetOwnerPlayer();
            if (player == null || !durabilityPlayers.Contains(player.userID)) return;
            if (!IsDurabilityPlayerEligible(player) || !IsDurabilityTarget(item, player, false)) return;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            var groups = GetPlayerEffects(player.userID);
            if (groups == null || !groups.TryGetValue("durability", out var active) || active.Remaining <= 0d) return;
            amount *= 1f - Mathf.Clamp01(active.DurabilityReduction);
        }

        private void AdvanceDurabilityRepair(BasePlayer player, ActiveDrug active, double elapsed)
        {
            Item held = player.GetActiveItem();
            bool eligible = IsDurabilityPlayerEligible(player) && IsDurabilityTarget(held, player, true);
            if (!eligible || active.DurabilityRepairFraction <= 0f || active.Remaining <= 0d)
            {
                active.DurabilityRepairPhase = 0d;
                return;
            }
            if (elapsed <= 0d || double.IsNaN(elapsed) || double.IsInfinity(elapsed)) return;
            double total = active.DurabilityRepairPhase + elapsed;
            active.DurabilityRepairPhase = total % 5d;
            if (total < 5d) return;
            float before = held.condition;
            held.RepairCondition(held.maxCondition * active.DurabilityRepairFraction);
            if (held.condition != before) held.MarkDirty();
        }

        // --- Overtime Brew (Day/Night Gather Shift Drink) ---

        private void AdvanceOvertimeRegen(BasePlayer player, ActiveDrug active, double elapsed)
        {
            if (player == null || !player.IsConnected || player.IsDead() || player.metabolism == null || active.Remaining <= 0d)
            {
                active.OvertimeRegenPhase = 0d;
                return;
            }
            if (elapsed <= 0d || double.IsNaN(elapsed) || double.IsInfinity(elapsed)) return;
            double total = active.OvertimeRegenPhase + elapsed;
            active.OvertimeRegenPhase = total % 5d;
            if (total < 5d) return;
            if (config.Settings.OvertimeCaloriesPer5s > 0f)
                player.metabolism.calories.Add(config.Settings.OvertimeCaloriesPer5s);
            if (config.Settings.OvertimeHydrationPer5s > 0f)
                player.metabolism.hydration.Add(config.Settings.OvertimeHydrationPer5s);
        }

        // --- Adrenaline (Combat Lifesteal + Accelerated Food/Water Drain) ---

        private void AdvanceAdrenalineDrain(BasePlayer player, ActiveDrug active, double elapsed)
        {
            if (player == null || !player.IsConnected || player.IsDead() || player.IsSleeping() || player.metabolism == null || active.Remaining <= 0d)
            {
                active.LifestealDrainPhase = 0d;
                return;
            }
            if (elapsed <= 0d || double.IsNaN(elapsed) || double.IsInfinity(elapsed)) return;
            double total = active.LifestealDrainPhase + elapsed;
            int ticks = (int)(total / 5d);
            active.LifestealDrainPhase = total % 5d;
            if (ticks <= 0) return;

            bool changed = false;
            if (active.LifestealCaloriesPer5s > 0f && player.metabolism.calories.value > 0f)
            {
                float nextCal = Mathf.Max(0f, player.metabolism.calories.value - active.LifestealCaloriesPer5s * ticks);
                if (nextCal != player.metabolism.calories.value)
                {
                    player.metabolism.calories.value = nextCal;
                    changed = true;
                }
            }
            if (active.LifestealHydrationPer5s > 0f && player.metabolism.hydration.value > 0f)
            {
                float nextHyd = Mathf.Max(0f, player.metabolism.hydration.value - active.LifestealHydrationPer5s * ticks);
                if (nextHyd != player.metabolism.hydration.value)
                {
                    player.metabolism.hydration.value = nextHyd;
                    changed = true;
                }
            }
            if (changed) player.metabolism.SendChanges();
        }

        private static bool IsValidAdrenalineTarget(BaseCombatEntity entity)
        {
            if (entity == null || entity.IsDestroyed || entity.IsDead()) return false;
            if (entity is BasePlayer bp)
            {
                if (!bp.IsNpc) return false;
                if (bp is NPCTalking || bp is NPCShopKeeper || bp is BanditGuard) return false;
                if (bp.InSafeZone()) return false;
                return true;
            }
            if (entity is FarmableAnimal || entity is RidableHorse) return false;
            if (entity is Rust.Ai.Gen2.LivestockAnimal livestock && (livestock.OwnerID != 0UL || !livestock.IsAdult()))
                return false;
            return entity is BaseAnimalNPC || entity is BaseNpc || entity is Rust.Ai.Gen2.BaseNPC2 || entity is SimpleShark;
        }

        private float GetAdrenalineDirectDamage(HitInfo hit)
        {
            if (hit == null || hit.damageTypes == null) return 0f;
            // Exclude explosives and fire/flame splash (including explosive/incendiary ammo, rockets, grenades, flamethrower)
            if (hit.damageTypes.Has(Rust.DamageType.Explosion) || hit.damageTypes.Has(Rust.DamageType.Heat))
                return 0f;
            // Exclude Cat Claw live organ harvester (always 0 real damage)
            if (hit.Weapon is BaseMelee melee && MatchesItem(melee.GetItem(), CatClawItemId))
                return 0f;

            float direct = hit.damageTypes.Get(Rust.DamageType.Bullet)
                + hit.damageTypes.Get(Rust.DamageType.Arrow)
                + hit.damageTypes.Get(Rust.DamageType.Slash)
                + hit.damageTypes.Get(Rust.DamageType.Blunt)
                + hit.damageTypes.Get(Rust.DamageType.Stab);
            return direct > 0.01f ? direct : 0f;
        }

        private void TryRecordAdrenalineHit(BaseCombatEntity entity, HitInfo hit)
        {
            if (adrenalinePlayers.Count == 0 || hit?.InitiatorPlayer == null) return;
            BasePlayer attacker = hit.InitiatorPlayer;
            if (attacker.IsNpc || !attacker.IsConnected || attacker.IsDead() || attacker.IsWounded()) return;
            if (!adrenalinePlayers.TryGetValue(attacker.userID, out var cache) || cache.Ratio <= 0f) return;
            if (attacker.health >= attacker.MaxHealth() - 0.01f) return;

            if (cache.CapPerSec > 0f && adrenalineWindowStart.TryGetValue(attacker.userID, out double winStart))
            {
                if (Time.realtimeSinceStartupAsDouble - winStart < 1.0d &&
                    adrenalineWindowHealed.TryGetValue(attacker.userID, out float used) &&
                    used >= cache.CapPerSec - 0.01f)
                {
                    return;
                }
            }

            if (entity == attacker || !IsValidAdrenalineTarget(entity)) return;
            ulong targetId = entity.net?.ID.Value ?? 0UL;
            if (targetId == 0UL || entity.health <= 0f) return;

            float directDmg = GetAdrenalineDirectDamage(hit);
            if (directDmg <= 0.01f) return;

            if (!adrenalinePendingTargets.TryGetValue(targetId, out var pending))
            {
                pending = new PendingLifestealTarget
                {
                    Entity = entity,
                    StartHp = entity.health
                };
                adrenalinePendingTargets[targetId] = pending;
            }
            pending.TotalExpected += directDmg;
            if (pending.Attackers.TryGetValue(attacker.userID, out float prev))
                pending.Attackers[attacker.userID] = prev + directDmg;
            else
                pending.Attackers[attacker.userID] = directDmg;

            if (!adrenalineFlushScheduled)
            {
                adrenalineFlushScheduled = true;
                NextTick(FlushAdrenalinePendingTargets);
            }
        }

        private void FlushAdrenalinePendingTargets()
        {
            adrenalineFlushScheduled = false;
            if (!ready || adrenalinePendingTargets.Count == 0)
            {
                adrenalinePendingTargets.Clear();
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            foreach (var entry in adrenalinePendingTargets.Values)
            {
                if (entry == null || entry.TotalExpected <= 0.01f || entry.Attackers.Count == 0) continue;
                float hpAfter = (entry.Entity == null || entry.Entity.IsDestroyed || entry.Entity.IsDead())
                    ? 0f
                    : entry.Entity.health;
                float actualLoss = Mathf.Max(0f, entry.StartHp - hpAfter);
                if (actualLoss <= 0.01f) continue;

                foreach (var kv in entry.Attackers)
                {
                    ulong attackerId = kv.Key;
                    float expected = kv.Value;
                    if (expected <= 0.01f) continue;
                    if (!adrenalinePlayers.TryGetValue(attackerId, out var cache) || cache.Ratio <= 0f) continue;

                    BasePlayer attacker = BasePlayer.FindByID(attackerId);
                    if (attacker == null || !attacker.IsConnected || attacker.IsDead() || attacker.IsWounded()) continue;
                    float missingHp = Mathf.Max(0f, attacker.MaxHealth() - attacker.health);
                    if (missingHp <= 0.01f) continue;

                    float share = entry.Attackers.Count == 1
                        ? actualLoss
                        : actualLoss * (expected / entry.TotalExpected);
                    float effectiveDmg = Mathf.Min(share, expected);
                    float wantHeal = effectiveDmg * cache.Ratio;
                    if (wantHeal <= 0.01f) continue;

                    if (!adrenalineWindowStart.TryGetValue(attackerId, out double winStart) || now - winStart >= 1.0d)
                    {
                        adrenalineWindowStart[attackerId] = now;
                        adrenalineWindowHealed[attackerId] = 0f;
                    }
                    float used = adrenalineWindowHealed.TryGetValue(attackerId, out float u) ? u : 0f;
                    float remainingCap = cache.CapPerSec > 0f ? Mathf.Max(0f, cache.CapPerSec - used) : wantHeal;
                    float grant = Mathf.Min(wantHeal, Mathf.Min(remainingCap, missingHp));
                    if (grant <= 0.01f) continue;

                    attacker.Heal(grant);
                    adrenalineWindowHealed[attackerId] = used + grant;
                }
            }
            adrenalinePendingTargets.Clear();
        }

        // --- Half-Step Smile (Stand-Still Damage Reduction + Laugh Easter Egg) ---

        private void ApplyHalfStepDamageReduction(BasePlayer victim, HitInfo hit)
        {
            if (halfStepPlayers.Count == 0 || victim == null || hit?.damageTypes == null) return;
            if (!halfStepPlayers.TryGetValue(victim.userID, out var cache)) return;

            bool isSuicide = hit.damageTypes.Has(Rust.DamageType.Suicide) ||
                respawnInProgress.Contains(victim.userID) || state.PendingRespawns.ContainsKey(victim.userID);
            if (isSuicide) return;

            float maxStandSpeed = Math.Max(0.05f, config.Settings.HalfStepStandMaxSpeed);
            bool broken = victim.isMounted || victim.IsSwimming() || !victim.IsOnGround() || victim.estimatedSpeed2D > maxStandSpeed;
            float reduction = Mathf.Clamp(broken ? cache.MoveReduction : cache.StandReduction, 0f, 0.90f);
            if (reduction <= 0.0001f) return;

            float mult = 1f - reduction;
            hit.damageTypes.Scale(Rust.DamageType.Bullet, mult);
            hit.damageTypes.Scale(Rust.DamageType.Arrow, mult);
            hit.damageTypes.Scale(Rust.DamageType.Slash, mult);
            hit.damageTypes.Scale(Rust.DamageType.Blunt, mult);
            hit.damageTypes.Scale(Rust.DamageType.Stab, mult);
            hit.damageTypes.Scale(Rust.DamageType.Bite, mult);
            hit.damageTypes.Scale(Rust.DamageType.Explosion, mult);
            if (hit.Initiator != null)
                hit.damageTypes.Scale(Rust.DamageType.Heat, mult);
        }

        private void OnPlayerChat(BasePlayer player, string message, ConVar.Chat.ChatChannel channel)
        {
            if (!ready || halfStepPlayers.Count == 0 || player == null || player.IsNpc || !player.IsConnected || string.IsNullOrEmpty(message))
                return;
            if (message[0] == '/' || !halfStepPlayers.ContainsKey(player.userID))
                return;

            double now = Time.realtimeSinceStartupAsDouble;
            if (halfStepLaughCooldownUntil.TryGetValue(player.userID, out double until) && now < until)
                return;
            if (!HalfStepLaughRegex.IsMatch(message))
                return;

            halfStepLaughCooldownUntil[player.userID] = now + Math.Max(1f, config.Settings.HalfStepLaughCooldownSeconds);
            int pick = UnityEngine.Random.Range(1, 4);
            string key = "half_step.laugh." + pick;
            ulong uid = player.userID;
            NextTick(() =>
            {
                if (!ready) return;
                BasePlayer target = BasePlayer.FindByID(uid);
                if (target != null && target.IsConnected)
                    Notice(target, L(target, key));
            });
        }

        private static void ApplyOvertimeNightWarmth(BasePlayer player)
        {
            if (player?.metabolism == null || player.IsDead()) return;
            if (player.metabolism.temperature.value < 18f)
                player.metabolism.temperature.value = 18f;
        }

        private static void Patch_DispenserDoGather_Prefix(ResourceDispenser __instance, HitInfo info)
        {
            var p = instance;
            if (p == null || !p.ready || p.overtimePlayers.Count == 0 || __instance == null || info == null || info.DidGather || info.gatherScale <= 0f)
                return;
            if (__instance.gatherType != ResourceDispenser.GatherType.Tree && __instance.gatherType != ResourceDispenser.GatherType.Ore)
                return;
            var player = info.InitiatorPlayer;
            if (player == null || !p.overtimePlayers.Contains(player.userID) || !p.IsServerNight())
                return;
            float mult = p.config.Settings.OvertimeNightGatherSpeedMultiplier;
            if (mult > 1f)
                info.gatherScale *= mult;
        }

        private void HandleOvertimeNodeFinished(ResourceDispenser dispenser, BasePlayer player)
        {
            if (!ready || !config.Settings.OvertimeEnabled || dispenser == null || player == null || player.IsNpc || !player.IsConnected)
                return;
            bool isTree = dispenser.gatherType == ResourceDispenser.GatherType.Tree;
            bool isOre = dispenser.gatherType == ResourceDispenser.GatherType.Ore;
            if (!isTree && !isOre) return;

            BaseEntity entity = dispenser.GetComponent<BaseEntity>();
            if (entity?.net == null || !IsNaturalEntity(entity)) return;
            ulong id = entity.net.ID.Value;
            if (!overtimeSettledNodes.Add(id)) return;
            if (overtimeSettledNodes.Count > 4096) overtimeSettledNodes.Clear();
            if (!CanHarvestEntity(player, entity)) return;

            // 1. Loot-only drop roll for Overtime Brew (once per felled tree / finished ore node)
            float dropChance = isTree ? config.Settings.OvertimeTreeDropChance : config.Settings.OvertimeOreDropChance;
            if (dropChance > 0f && itemsById.ContainsKey(OvertimeBrewItemId) && UnityEngine.Random.value < dropChance)
            {
                GiveReward(player, OvertimeBrewItemId, 1);
                Notice(player, L(player, "overtime.drop_found", ItemDisplayName(player, OvertimeBrewItemId)));
            }

            // 2. Night-shift Cat Coin stipend easter egg while Overtime Brew is active at night
            if (overtimePlayers.Count > 0 && overtimePlayers.Contains(player.userID) && IsServerNight() &&
                config.Settings.OvertimeNightCoinChance > 0f && config.Settings.OvertimeNightCoinAmount > 0d &&
                UnityEngine.Random.value < config.Settings.OvertimeNightCoinChance)
            {
                if (Economics != null && Economics.IsLoaded)
                {
                    Economics.Call("Deposit", player.userID, config.Settings.OvertimeNightCoinAmount);
                    Notice(player, L(player, "overtime.coin_bonus", config.Settings.OvertimeNightCoinAmount.ToString("0.##", DisplayCulture(player))));
                }
            }
        }

        // --- Sleeping Bags (Menghan Drug) - Clean Prefix+Finalizer, ZERO IL Transpiler ---

        private bool ShouldBypassSleepBag(SleepingBag bag, ulong playerId)
        {
            if (!ready || !sleepBagReady || bag == null || bag.IsDestroyed ||
                bag.GetType() != typeof(SleepingBag) || bag.isStatic ||
                playerId == 0 || bag.deployerUserID != playerId ||
                !sleepBagPlayers.Contains(playerId))
                return false;

            BasePlayer player = BasePlayer.FindByID(playerId);
            if (player == null || !player.IsConnected || player.IsNpc) return false;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            return sleepBagPlayers.Contains(playerId);
        }

        private void RefreshSleepBagOptions(BasePlayer player)
        {
            if (player != null && player.IsConnected && player.IsDead())
                player.SendRespawnOptions();
        }

        private static void Patch_SleepBagUnlock_Postfix(SleepingBag __instance, ulong playerID, bool __runOriginal, ref float __result)
        {
            var p = instance;
            if (__runOriginal && p != null && p.sleepBagPlayers.Count > 0 && p.ShouldBypassSleepBag(__instance, playerID))
                __result = 0f;
        }

        private static void Patch_SleepBagValid_Prefix(SleepingBag __instance, ulong playerID, bool __runOriginal, ref bool ignoreTimers)
        {
            var p = instance;
            if (__runOriginal && p != null && p.sleepBagPlayers.Count > 0 && p.ShouldBypassSleepBag(__instance, playerID))
                ignoreTimers = true;
        }

        private sealed class SleepBagSpawnState
        {
            public SleepingBag Bag;
            public float SavedUnlock;
        }

        private static void Patch_SleepBagSpawn_Prefix(BasePlayer player, NetworkableId sleepingBag, out SleepBagSpawnState __state)
        {
            __state = null;
            var p = instance;
            if (p == null || p.sleepBagPlayers.Count == 0 || player == null || !p.sleepBagPlayers.Contains(player.userID))
                return;
            var bag = BaseNetworkable.serverEntities.Find(sleepingBag) as SleepingBag;
            if (!p.ShouldBypassSleepBag(bag, player.userID)) return;
            float saved = (float)SleepBagUnlockField.GetValue(bag);
            SleepBagUnlockField.SetValue(bag, float.NegativeInfinity);
            __state = new SleepBagSpawnState { Bag = bag, SavedUnlock = saved };
        }

        private static Exception Patch_SleepBagSpawn_Finalizer(Exception __exception, SleepBagSpawnState __state)
        {
            if (__state?.Bag != null && !__state.Bag.IsDestroyed)
            {
                // If spawn succeeded, native SetBagTimer overwrote unlockTime; only restore on failed spawn.
                if (float.IsNegativeInfinity((float)SleepBagUnlockField.GetValue(__state.Bag)))
                    SleepBagUnlockField.SetValue(__state.Bag, __state.SavedUnlock);
            }
            return __exception;
        }

        #endregion

        #region Buff & Vision CUI

        private void ApplyEffectVisuals(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            bool showGreen = ready && !player.IsDead() &&
                visionPlayers.TryGetValue(player.userID, out string mode) && mode == "green_daylight";
            if (!showGreen)
            {
                if (effectVisionShown.Remove(player.userID))
                    CuiHelper.DestroyUi(player, VisionFilterUi);
                return;
            }
            if (effectVisionShown.Contains(player.userID)) return;
            if (CuiHelper.AddUi(player, BuildVisionFilterUi()))
                effectVisionShown.Add(player.userID);
        }

        private static CuiElementContainer BuildVisionFilterUi()
        {
            var ui = new CuiElementContainer();
            AddVisionLayer(ui, "Overlay", VisionFilterUi, "0 0", "1 1", "0.04 0.34 0.025 0.40");
            for (int band = 0; band < 6; band++)
            {
                float outer = band * 0.02f, inner = (band + 1) * 0.02f;
                string color = "0.005 0.035 0.005 " + (0.30f - band * 0.04f).ToString("0.00", CultureInfo.InvariantCulture);
                AddVisionLayer(ui, VisionFilterUi, $"{VisionFilterUi}.edge.{band}.b", AnchorPair(outer, outer), AnchorPair(1f - outer, inner), color);
                AddVisionLayer(ui, VisionFilterUi, $"{VisionFilterUi}.edge.{band}.t", AnchorPair(outer, 1f - inner), AnchorPair(1f - outer, 1f - outer), color);
                AddVisionLayer(ui, VisionFilterUi, $"{VisionFilterUi}.edge.{band}.l", AnchorPair(outer, inner), AnchorPair(inner, 1f - inner), color);
                AddVisionLayer(ui, VisionFilterUi, $"{VisionFilterUi}.edge.{band}.r", AnchorPair(1f - inner, inner), AnchorPair(1f - outer, 1f - inner), color);
            }
            return ui;
        }

        private static string AnchorPair(float x, float y) =>
            x.ToString("0.##", CultureInfo.InvariantCulture) + " " + y.ToString("0.##", CultureInfo.InvariantCulture);

        private static void AddVisionLayer(CuiElementContainer ui, string parent, string name, string min, string max, string color)
        {
            ui.Add(new CuiPanel
            {
                Image = { Color = color, Sprite = "assets/content/ui/ui.background.tile.psd", BlocksRaycast = false },
                RectTransform = { AnchorMin = min, AnchorMax = max },
                CursorEnabled = false,
                KeyboardEnabled = false
            }, parent, name);
        }

        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string UiBg = "0.114 0.125 0.129 0.99";
        private const string UiHeader = "0.090 0.094 0.098 1";
        private const string UiCard = "0.157 0.157 0.157 1";
        private const string UiRowA = "0.157 0.157 0.157 1";
        private const string UiRowB = "0.133 0.137 0.137 1";
        private const string UiSlot = "0.090 0.094 0.098 1";
        private const string UiWell = "0.090 0.094 0.098 1";
        private const string UiLine = "0.314 0.286 0.271 1";
        private const string UiGreen = "0.259 0.302 0.102 1";
        private const string UiGreenBar = "0.722 0.733 0.149 1";
        private const string UiGreenText = "0.722 0.733 0.149 1";
        private const string UiGold = "0.290 0.220 0.090 1";
        private const string UiGoldBar = "0.980 0.741 0.184 1";
        private const string UiGoldText = "0.980 0.741 0.184 1";
        private const string UiBtn = "0.196 0.188 0.184 1";
        private const string UiRed = "0.800 0.141 0.114 1";
        private const string UiRedSoft = "0.260 0.110 0.100 1";
        private const string UiRedText = "0.984 0.286 0.204 1";
        private const string UiTitle = "0.922 0.859 0.698 1";
        private const string UiText = "0.835 0.769 0.631 1";
        private const string UiMuted = "0.659 0.600 0.518 1";

        private void AddEffectInventoryButton(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsDead()) return;
            if (!effectButtonShown.Add(player.userID)) return;
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "255 -360", OffsetMax = "340 -326" }
            }, "Inventory", BuffButtonUi);
            string body = BuffButtonUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiHeader },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, BuffButtonUi, body);
            ui.Add(new CuiPanel { Image = { Color = UiGreenBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" } }, body);
            ui.Add(new CuiButton
            {
                Button = { Command = "zao.buff.open", Color = "0 0 0 0" },
                Text = { Text = L(player, "ui.buff_btn"), FontSize = 13, Align = TextAnchor.MiddleCenter, Color = UiGreenText },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" }
            }, body);
            CuiHelper.AddUi(player, ui);
        }

        private string FormatEffectRowText(BasePlayer player, ActiveDrug active)
        {
            var numbers = DisplayCulture(player);
            string summary = "";
            if (uiProfilesById.TryGetValue(active.UiProfile, out var prof) && !string.IsNullOrEmpty(prof.SummaryKey))
                summary = Msg(player, prof.SummaryKey, BuildEffectTemplateValues(player, active));
            if (active.GroupId == "night_vision" && active.VisionMode == "green_daylight")
                summary += L(player, "ui.green_filter");
            if (active.GroupId == "life_boost")
                summary = L(player, "ui.max_hp_row", player.MaxHealth().ToString("0.##", numbers));
            if (active.GroupId == "durability")
            {
                string repairPart = active.DurabilityRepairFraction > 0f
                    ? L(player, "ui.durability_repair_part", (active.DurabilityRepairFraction * 100f).ToString("0.#", numbers))
                    : "";
                summary = L(player, "ui.durability_row",
                    (active.DurabilityReduction * 100f).ToString("0.#", numbers),
                    repairPart);
            }
            if (active.GroupId == "mood_calm" && active.MoodCalmTier > 0)
            {
                summary = L(player, "facts.prozac." + Mathf.Clamp(active.MoodCalmTier, 1, 4));
            }
            if (active.GroupId == "adrenaline" && active.LifestealRatio > 0f)
            {
                summary = L(player, "adrenaline.row",
                    (active.LifestealRatio * 100f).ToString("0.#", numbers),
                    active.LifestealCapPerSec.ToString("0.#", numbers));
            }
            if (active.GroupId == "half_step" && (active.DamageReductionStand > 0f || active.DamageReductionMove > 0f))
            {
                summary = L(player, "half_step.row",
                    (active.DamageReductionStand * 100f).ToString("0.#", numbers),
                    (active.DamageReductionMove * 100f).ToString("0.#", numbers));
            }
            if (active.GroupId == "overtime_shift")
            {
                summary = IsServerNight()
                    ? L(player, "overtime.row_night", config.Settings.OvertimeNightGatherSpeedMultiplier.ToString("0.#", numbers))
                    : L(player, "overtime.row_day");
            }
            return L(player, "ui.row_fmt", EffectDisplayName(player, active), FormatDuration(player, active.Remaining), summary);
        }

        private void ShowEffectPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsDead()) return;
            var groups = GetPlayerEffects(player.userID);
            var ordered = (groups?.Values ?? Enumerable.Empty<ActiveDrug>()).OrderBy(a => a.Remaining).ToList();
            double hrNow = Time.realtimeSinceStartupAsDouble;
            double hrInvulnRem = GetHeartRescueInvulnRemaining(player.userID, hrNow);
            double hrCdRem = GetHeartRescueCooldownRemaining(player.userID, hrNow);
            int hrMode = hrInvulnRem > 0d ? 1 : (hrCdRem > 0d ? 2 : 0);
            string hrTag = hrMode == 1 ? "hr:inv" : (hrMode == 2 ? "hr:cd" : "");
            string signature = PlayerLanguage(player.UserIDString) + ":" + hrTag + ":" + string.Join("|", ordered.Select(a => a.InstanceId));

            if (effectRenderedRows.TryGetValue(player.userID, out string oldSig) && oldSig == signature)
            {
                if (ordered.Count == 0 && hrMode == 0) return;
                var refresh = new CuiElementContainer();
                int rowOffset = 0;
                if (hrMode > 0)
                {
                    refresh.Add(new CuiElement
                    {
                        Name = $"{BuffPanelUi}.hr.text",
                        Update = true,
                        Components =
                        {
                            new CuiTextComponent { Text = FormatHeartRescueRowText(player, hrMode == 1, hrMode == 1 ? hrInvulnRem : hrCdRem), FontSize = 13, Align = TextAnchor.MiddleLeft }
                        }
                    });
                    rowOffset = 1;
                }
                for (int i = 0; i < ordered.Count; i++)
                {
                    refresh.Add(new CuiElement
                    {
                        Name = $"{BuffPanelUi}.{i + rowOffset}.text",
                        Update = true,
                        Components =
                        {
                            new CuiTextComponent { Text = FormatEffectRowText(player, ordered[i]), FontSize = 13, Align = TextAnchor.MiddleLeft }
                        }
                    });
                }
                CuiHelper.AddUi(player, refresh);
                return;
            }

            CuiHelper.DestroyUi(player, BuffPanelUi);
            effectRenderedRows[player.userID] = signature;

            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-300 -245", OffsetMax = "300 245" },
                CursorEnabled = false
            }, "Inventory", BuffPanelUi);
            string body = BuffPanelUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, BuffPanelUi, body);

            // Header bar (50px)
            ui.Add(new CuiPanel { Image = { Color = UiHeader }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -50", OffsetMax = "0 0" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiGreenBar }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -2", OffsetMax = "0 0" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -51", OffsetMax = "0 -50" } }, body);

            ui.Add(new CuiLabel { Text = { Text = L(player, "ui.buff_title"), FontSize = 18, Align = TextAnchor.MiddleLeft, Color = UiTitle }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "18 -44", OffsetMax = "-200 -6" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.book 0", Color = UiBtn }, Text = { Text = L(player, "ui.book_btn"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-162 -39", OffsetMax = "-54 -11" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.close", Color = UiRedSoft }, Text = { Text = "×", FontSize = 16, Align = TextAnchor.MiddleCenter, Color = UiRedText }, RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-46 -39", OffsetMax = "-14 -11" } }, body);

            const int rowHeight = 92;
            int totalRows = ordered.Count + (hrMode > 0 ? 1 : 0);
            int contentHeight = Math.Max(386, totalRows * rowHeight);
            string scrollName = BuffPanelUi + ".scroll";
            ui.Add(new CuiElement
            {
                Name = scrollName,
                Parent = body,
                Components =
                {
                    new CuiImageComponent { Color = UiWell },
                    new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "16 -450", OffsetMax = "-16 -62" },
                    new CuiScrollViewComponent
                    {
                        Vertical = true, Horizontal = false,
                        MovementType = UnityEngine.UI.ScrollRect.MovementType.Clamped,
                        Elasticity = 0f, Inertia = true, DecelerationRate = 0.15f, ScrollSensitivity = 24f,
                        VerticalNormalizedPosition = 1f,
                        ContentTransform = new CuiRectTransform { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -" + contentHeight, OffsetMax = "-10 0", Pivot = "0.5 1" },
                        VerticalScrollbar = new CuiScrollbar { AutoHide = true, Size = 7, HandleColor = "0.722 0.733 0.149 0.85", HighlightColor = "0.722 0.733 0.149 1", PressedColor = "0.596 0.592 0.102 1", TrackColor = "0.090 0.094 0.098 1" }
                    }
                }
            });

            if (totalRows == 0)
            {
                ui.Add(new CuiLabel { Text = { Text = L(player, "ui.no_buffs"), FontSize = 16, Align = TextAnchor.MiddleCenter, Color = UiMuted }, RectTransform = { AnchorMin = "0.1 0.3", AnchorMax = "0.9 0.75" } }, body);
            }

            int startIndex = 0;
            if (hrMode > 0)
            {
                string hrRow = BuffPanelUi + ".hr";
                ui.Add(new CuiPanel
                {
                    Image = { Color = UiCard },
                    RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -86", OffsetMax = "0 -2" }
                }, scrollName, hrRow);
                ui.Add(new CuiPanel { Image = { Color = hrMode == 1 ? UiGoldBar : UiRed }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" } }, hrRow);
                ui.Add(new CuiPanel { Image = { Color = UiSlot }, RectTransform = { AnchorMin = "0.025 0.14", AnchorMax = "0.145 0.86" } }, hrRow);
                string hrItemId = heartRescueLastItemId.TryGetValue(player.userID, out string lastHrId) && itemsById.ContainsKey(lastHrId)
                    ? lastHrId
                    : (orderedHeartRescueProfiles.Count > 0 ? orderedHeartRescueProfiles[orderedHeartRescueProfiles.Count - 1].ItemId : null);
                if (!string.IsNullOrEmpty(hrItemId) && itemsById.TryGetValue(hrItemId, out var hrDef))
                    AddItemIcon(ui, hrRow, hrDef, new CuiRectTransformComponent { AnchorMin = "0.032 0.18", AnchorMax = "0.138 0.82" });
                ui.Add(new CuiLabel { Text = { Text = FormatHeartRescueRowText(player, hrMode == 1, hrMode == 1 ? hrInvulnRem : hrCdRem), FontSize = 13, Align = TextAnchor.MiddleLeft, Color = hrMode == 1 ? UiGoldText : UiTitle }, RectTransform = { AnchorMin = "0.17 0.05", AnchorMax = "0.95 0.95" } }, hrRow, hrRow + ".text");
                startIndex = 1;
            }

            for (int i = 0; i < ordered.Count; i++)
            {
                int rowIdx = i + startIndex;
                ActiveDrug active = ordered[i];
                uiProfilesById.TryGetValue(active.UiProfile, out var prof);
                string rowName = $"{BuffPanelUi}.{rowIdx}";
                ui.Add(new CuiPanel
                {
                    Image = { Color = UiCard },
                    RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = $"0 {-rowIdx * rowHeight - 86}", OffsetMax = $"0 {-rowIdx * rowHeight - 2}" }
                }, scrollName, rowName);
                ui.Add(new CuiPanel { Image = { Color = UiGreenBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" } }, rowName);
                ui.Add(new CuiPanel { Image = { Color = UiSlot }, RectTransform = { AnchorMin = "0.025 0.14", AnchorMax = "0.145 0.86" } }, rowName);
                if (itemsById.TryGetValue(active.ItemId, out var itemDef))
                    AddItemIcon(ui, rowName, itemDef, new CuiRectTransformComponent { AnchorMin = "0.032 0.18", AnchorMax = "0.138 0.82" });
                ui.Add(new CuiLabel { Text = { Text = FormatEffectRowText(player, active), FontSize = 13, Align = TextAnchor.MiddleLeft, Color = UiTitle }, RectTransform = { AnchorMin = "0.17 0.05", AnchorMax = "0.78 0.95" } }, rowName, rowName + ".text");
                if (prof != null && prof.AllowCancel)
                {
                    ui.Add(new CuiButton
                    {
                        Button = { Command = "zao.buff.cancel " + active.InstanceId, Color = UiRedSoft },
                        Text = { Text = L(player, "ui.cancel_btn"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = UiRedText },
                        RectTransform = { AnchorMin = "0.79 0.28", AnchorMax = "0.975 0.74" }
                    }, rowName);
                }
            }

            // Footer bar
            ui.Add(new CuiPanel { Image = { Color = UiWell }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 30" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 30", OffsetMax = "0 31" } }, body);
            ui.Add(new CuiLabel { Text = { Text = L(player, "ui.footer_short"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = UiMuted }, RectTransform = { AnchorMin = "0.04 0", AnchorMax = "0.96 0", OffsetMin = "0 3", OffsetMax = "0 27" } }, body);
            CuiHelper.AddUi(player, ui);
        }

        private void ShowEffectConfirmation(BasePlayer player, ActiveDrug active, UiProfileDef prof)
        {
            CuiHelper.DestroyUi(player, BuffConfirmUi);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-265 -110", OffsetMax = "265 110" },
                CursorEnabled = false
            }, "Inventory", BuffConfirmUi);
            string body = BuffConfirmUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, BuffConfirmUi, body);
            ui.Add(new CuiPanel { Image = { Color = UiRed }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -2", OffsetMax = "0 0" } }, body);
            var values = BuildEffectTemplateValues(player, active);
            ui.Add(new CuiLabel { Text = { Text = Msg(player, prof.CancelTitleKey, values), FontSize = 18, Align = TextAnchor.MiddleCenter, Color = UiGoldText }, RectTransform = { AnchorMin = "0.04 0.74", AnchorMax = "0.96 0.94" } }, body);
            ui.Add(new CuiLabel { Text = { Text = Msg(player, prof.CancelBodyKey, values), FontSize = 14, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "0.06 0.28", AnchorMax = "0.94 0.72" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.confirm " + active.InstanceId, Color = UiRed }, Text = { Text = L(player, "ui.confirm_end"), FontSize = 14, Align = TextAnchor.MiddleCenter, Color = UiTitle }, RectTransform = { AnchorMin = "0.14 0.08", AnchorMax = "0.47 0.25" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.dismiss", Color = UiGreen }, Text = { Text = L(player, "ui.keep_effect"), FontSize = 14, Align = TextAnchor.MiddleCenter, Color = UiGreenText }, RectTransform = { AnchorMin = "0.53 0.08", AnchorMax = "0.86 0.25" } }, body);
            CuiHelper.AddUi(player, ui);
        }

        private void ShowEffectBook(BasePlayer player, int requestedPage)
        {
            const int perPage = 2;
            var variants = drugsById.Values
                .OrderBy(d => d.GroupId, StringComparer.Ordinal)
                .ThenBy(d => d.StrengthRank)
                .ThenBy(d => d.QualityRank)
                .Select(d => d.ItemId)
                .Concat(orderedHeartRescueProfiles.Select(h => h.ItemId))
                .ToList();
            int maxPage = Math.Max(0, (variants.Count - 1) / perPage);
            int page = Math.Max(0, Math.Min(requestedPage, maxPage));

            CuiHelper.DestroyUi(player, BuffPanelUi);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-330 -265", OffsetMax = "330 265" },
                CursorEnabled = false
            }, "Inventory", BuffPanelUi);
            string body = BuffPanelUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, BuffPanelUi, body);

            // Header bar (50px)
            ui.Add(new CuiPanel { Image = { Color = UiHeader }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -50", OffsetMax = "0 0" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiGoldBar }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -2", OffsetMax = "0 0" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -51", OffsetMax = "0 -50" } }, body);

            ui.Add(new CuiLabel { Text = { Text = L(player, "ui.book_title"), FontSize = 18, Align = TextAnchor.MiddleLeft, Color = UiTitle }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "18 -44", OffsetMax = "-392 -6" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.lists crops", Color = UiBtn }, Text = { Text = L(player, "ui.crops_btn"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiGoldText }, RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-386 -39", OffsetMax = "-282 -11" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.lists equipment", Color = UiBtn }, Text = { Text = L(player, "ui.lists_btn"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-274 -39", OffsetMax = "-164 -11" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.open", Color = UiBtn }, Text = { Text = L(player, "ui.active_btn"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-156 -39", OffsetMax = "-54 -11" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.close", Color = UiRedSoft }, Text = { Text = "×", FontSize = 16, Align = TextAnchor.MiddleCenter, Color = UiRedText }, RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-46 -39", OffsetMax = "-14 -11" } }, body);

            for (int i = 0; i < Math.Min(perPage, variants.Count - page * perPage); i++)
            {
                string bookItemId = variants[page * perPage + i];
                if (!itemsById.TryGetValue(bookItemId, out var def)) continue;
                int y = 64 + i * 194;
                string rowName = $"{BuffPanelUi}.book.{i}";
                ui.Add(new CuiPanel
                {
                    Image = { Color = UiCard },
                    RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = $"18 -{y + 184}", OffsetMax = $"-18 -{y}" }
                }, body, rowName);
                ui.Add(new CuiPanel { Image = { Color = UiGoldBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" } }, rowName);
                ui.Add(new CuiPanel { Image = { Color = UiSlot }, RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "14 -58", OffsetMax = "62 -10" } }, rowName);
                AddItemIcon(ui, rowName, def, new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "18 -54", OffsetMax = "58 -14" });
                ui.Add(new CuiLabel { Text = { Text = ItemDisplayName(player, def.ItemId), FontSize = 15, Align = TextAnchor.MiddleLeft, Color = UiGoldText }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "74 -56", OffsetMax = "-14 -12" } }, rowName);
                ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "14 -64", OffsetMax = "-14 -63" } }, rowName);
                ui.Add(new CuiLabel { Text = { Text = $"{DrugFacts(player, bookItemId)}\n{Msg(player, def.DescriptionKey)}", FontSize = 13, Align = TextAnchor.UpperLeft, Color = UiText }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "16 10", OffsetMax = "-16 -72" } }, rowName);
            }

            // Footer & pager
            ui.Add(new CuiPanel { Image = { Color = UiWell }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 72" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 72", OffsetMax = "0 73" } }, body);
            ui.Add(new CuiLabel
            {
                Text = { Text = L(player, "ui.footer_full"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = UiMuted },
                RectTransform = { AnchorMin = "0.02 0", AnchorMax = "0.98 0", OffsetMin = "0 39", OffsetMax = "0 71" }
            }, body);
            ui.Add(new CuiLabel { Text = { Text = $"{page + 1} / {maxPage + 1}", FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "0.25 0", AnchorMax = "0.75 0", OffsetMin = "0 10", OffsetMax = "0 38" } }, body);
            if (page > 0)
                ui.Add(new CuiButton { Button = { Command = "zao.buff.book " + (page - 1), Color = UiBtn }, Text = { Text = L(player, "ui.prev"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = "18 10", OffsetMax = "118 38" } }, body);
            if (page < maxPage)
                ui.Add(new CuiButton { Button = { Command = "zao.buff.book " + (page + 1), Color = UiBtn }, Text = { Text = L(player, "ui.next"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "1 0", AnchorMax = "1 0", OffsetMin = "-118 10", OffsetMax = "-18 38" } }, body);
            CuiHelper.AddUi(player, ui);
        }

        private string OrganTargetDisplayName(BasePlayer player, string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return L(player, "target.other");
            if (prefab.IndexOf("scientist", StringComparison.OrdinalIgnoreCase) >= 0)
                return L(player, prefab.IndexOf("heavy", StringComparison.OrdinalIgnoreCase) >= 0 ? "target.heavy_scientist" : "target.scientist");
            if (prefab.IndexOf("tunneldweller", StringComparison.OrdinalIgnoreCase) >= 0)
                return L(player, "target.tunneldweller");
            if (prefab.IndexOf("underwaterdweller", StringComparison.OrdinalIgnoreCase) >= 0)
                return L(player, "target.underwaterdweller");
            int slash = prefab.LastIndexOf('/');
            string file = slash >= 0 ? prefab.Substring(slash + 1) : prefab;
            int dot = file.IndexOf('.');
            string key = (dot > 0 ? file.Substring(0, dot) : file).ToLowerInvariant();
            return KnownOrganTargets.Contains(key) ? L(player, "target." + key) : L(player, "target.other");
        }

        private string NativeRustItemName(BasePlayer player, ItemDefinition def)
        {
            if (def == null) return string.Empty;
            string code = PlayerLanguage(player?.UserIDString);
            string rustLang = code == "zh-CN" || code == "zh" ? "zh-CN" : (code == "ru" ? "ru" : Translate.ValidateServerLanguage(code));
            string token = def.displayName?.token;
            if (!string.IsNullOrEmpty(token))
            {
                string translated = Translate.GetServerTranslation(token, rustLang);
                if (!string.IsNullOrEmpty(translated)) return translated;
            }
            return !string.IsNullOrEmpty(def.displayName?.english) ? def.displayName.english : def.shortname;
        }

        private string CropDisplayName(BasePlayer player, string cropId)
        {
            if (string.IsNullOrEmpty(cropId)) return "";
            var def = ItemManager.FindItemDefinition(cropId);
            if (def != null)
            {
                string native = NativeRustItemName(player, def);
                if (!string.IsNullOrEmpty(native)) return native;
            }
            string key = "crop." + cropId;
            string localized = L(player, key);
            if (localized != key) return localized;
            return cropId;
        }

        private string FormatGradeBadge(BasePlayer player, int grade)
        {
            int g = Mathf.Clamp(grade, 1, 4);
            string label = L(player, "ui.grade_" + g);
            switch (g)
            {
                case 4: return $"<color=#fabd2f>{label}</color>";
                case 3: return $"<color=#83a598>{label}</color>";
                case 2: return $"<color=#b8bb26>{label}</color>";
                default: return $"<color=#a89984>{label}</color>";
            }
        }

        private void ShowEffectLists(BasePlayer player, string tab)
        {
            bool showTargets = tab == "targets";
            bool showCrops = tab == "crops";
            bool showGear = !showTargets && !showCrops;

            CuiHelper.DestroyUi(player, BuffPanelUi);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-330 -265", OffsetMax = "330 265" } }, "Inventory", BuffPanelUi);
            string body = BuffPanelUi + ".Body";
            ui.Add(new CuiPanel { Image = { Color = UiBg }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" } }, BuffPanelUi, body);
            ui.Add(new CuiPanel { Image = { Color = UiHeader }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -50", OffsetMax = "0 0" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiGoldBar }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -2", OffsetMax = "0 0" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -51", OffsetMax = "0 -50" } }, body);

            string titleKey = showCrops ? "ui.list_crops_title" : (showTargets ? "ui.list_targets_title" : "ui.list_gear_title");
            ui.Add(new CuiLabel { Text = { Text = L(player, titleKey), FontSize = 18, Align = TextAnchor.MiddleLeft, Color = UiTitle }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "18 -44", OffsetMax = "-180 -6" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.book 0", Color = UiBtn }, Text = { Text = L(player, "ui.book_btn"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-162 -39", OffsetMax = "-54 -11" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.close", Color = UiRedSoft }, Text = { Text = "×", FontSize = 16, Align = TextAnchor.MiddleCenter, Color = UiRedText }, RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-46 -39", OffsetMax = "-14 -11" } }, body);

            ui.Add(new CuiButton { Button = { Command = "zao.buff.lists equipment", Color = showGear ? UiGold : UiCard }, Text = { Text = L(player, "ui.tab_gear"), FontSize = 13, Align = TextAnchor.MiddleCenter, Color = showGear ? UiGoldText : UiText }, RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "18 -92", OffsetMax = "172 -60" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.lists targets", Color = showTargets ? UiGold : UiCard }, Text = { Text = L(player, "ui.tab_targets"), FontSize = 13, Align = TextAnchor.MiddleCenter, Color = showTargets ? UiGoldText : UiText }, RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "180 -92", OffsetMax = "334 -60" } }, body);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.lists crops", Color = showCrops ? UiGold : UiCard }, Text = { Text = L(player, "ui.tab_crops"), FontSize = 13, Align = TextAnchor.MiddleCenter, Color = showCrops ? UiGoldText : UiText }, RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "342 -92", OffsetMax = "496 -60" } }, body);
            string activeBarMin = showCrops ? "342 -92" : (showTargets ? "180 -92" : "18 -92");
            string activeBarMax = showCrops ? "496 -90" : (showTargets ? "334 -90" : "172 -90");
            ui.Add(new CuiPanel { Image = { Color = UiGoldBar }, RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = activeBarMin, OffsetMax = activeBarMax } }, body);

            const int listRowH = 28;
            string scroll = BuffPanelUi + ".lists";
            if (showCrops)
            {
                var crops = config?.CropBiomes ?? new List<CropBiomeDef>();
                // Sticky column header above scroll area
                string hdr = BuffPanelUi + ".crops.hdr";
                ui.Add(new CuiPanel { Image = { Color = UiHeader }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "18 -130", OffsetMax = "-18 -102" } }, body, hdr);
                ui.Add(new CuiLabel { Text = { Text = L(player, "ui.col_crop"), FontSize = 12, Align = TextAnchor.MiddleLeft, Color = UiGoldText }, RectTransform = { AnchorMin = "0.02 0", AnchorMax = "0.32 1" } }, hdr);
                ui.Add(new CuiLabel { Text = { Text = L(player, "ui.col_green"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiGoldText }, RectTransform = { AnchorMin = "0.32 0", AnchorMax = "0.49 1" } }, hdr);
                ui.Add(new CuiLabel { Text = { Text = L(player, "ui.col_desert"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiGoldText }, RectTransform = { AnchorMin = "0.49 0", AnchorMax = "0.66 1" } }, hdr);
                ui.Add(new CuiLabel { Text = { Text = L(player, "ui.col_snow"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiGoldText }, RectTransform = { AnchorMin = "0.66 0", AnchorMax = "0.83 1" } }, hdr);
                ui.Add(new CuiLabel { Text = { Text = L(player, "ui.col_jungle"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiGoldText }, RectTransform = { AnchorMin = "0.83 0", AnchorMax = "0.99 1" } }, hdr);

                int cropRowH = 26;
                int cropHeight = Math.Max(344, Math.Max(1, crops.Count) * cropRowH);
                ui.Add(new CuiElement
                {
                    Name = scroll,
                    Parent = body,
                    Components =
                    {
                        new CuiImageComponent { Color = UiWell },
                        new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "18 -476", OffsetMax = "-18 -132" },
                        new CuiScrollViewComponent
                        {
                            Vertical = true, Horizontal = false, Inertia = false, ScrollSensitivity = 24f,
                            MovementType = UnityEngine.UI.ScrollRect.MovementType.Clamped,
                            ContentTransform = new CuiRectTransform { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -" + cropHeight, OffsetMax = "-10 0", Pivot = "0.5 1" },
                            VerticalScrollbar = new CuiScrollbar { AutoHide = true, Size = 7, HandleColor = "0.980 0.741 0.184 0.85", TrackColor = "0.090 0.094 0.098 1" }
                        }
                    }
                });

                if (crops.Count == 0)
                {
                    ui.Add(new CuiLabel { Text = { Text = L(player, "ui.no_crops"), FontSize = 13, Align = TextAnchor.MiddleCenter, Color = UiMuted }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "10 -32", OffsetMax = "-10 0" } }, scroll);
                }
                else
                {
                    for (int i = 0; i < crops.Count; i++)
                    {
                        var cb = crops[i];
                        string row = $"{scroll}.c{i}";
                        ui.Add(new CuiPanel { Image = { Color = i % 2 == 0 ? UiRowA : UiRowB }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = $"0 {-cropRowH * (i + 1) + 2}", OffsetMax = $"0 {-cropRowH * i}" } }, scroll, row);
                        ui.Add(new CuiLabel { Text = { Text = CropDisplayName(player, cb.CropId), FontSize = 13, Align = TextAnchor.MiddleLeft, Color = UiText }, RectTransform = { AnchorMin = "0.02 0", AnchorMax = "0.32 1" } }, row);
                        ui.Add(new CuiLabel { Text = { Text = FormatGradeBadge(player, cb.GreenGrade), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "0.32 0", AnchorMax = "0.49 1" } }, row);
                        ui.Add(new CuiLabel { Text = { Text = FormatGradeBadge(player, cb.DesertGrade), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "0.49 0", AnchorMax = "0.66 1" } }, row);
                        ui.Add(new CuiLabel { Text = { Text = FormatGradeBadge(player, cb.SnowGrade), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "0.66 0", AnchorMax = "0.83 1" } }, row);
                        ui.Add(new CuiLabel { Text = { Text = FormatGradeBadge(player, cb.JungleGrade), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = UiText }, RectTransform = { AnchorMin = "0.83 0", AnchorMax = "0.99 1" } }, row);
                    }
                }
            }
            else
            {
                var lines = new List<string>();
                if (showTargets)
                {
                    foreach (var ot in organTargetsByPrefab.Values)
                    {
                        string heartName = itemsById.ContainsKey(ot.HeartItemId) ? ItemDisplayName(player, ot.HeartItemId) : ot.HeartItemId;
                        lines.Add(L(player, "ui.hits_fmt",
                            OrganTargetDisplayName(player, ot.TargetPrefab),
                            ot.AdultOnly ? L(player, "ui.adult_only") : "",
                            heartName,
                            ot.RequiredHits));
                    }
                }
                else
                {
                    foreach (var dt in durabilityByShortname.Values)
                    {
                        var def = ItemManager.FindItemDefinition(dt.NativeShortname);
                        if (def == null) continue;
                        string wear = dt.ReduceWear ? L(player, "ui.wear_reduce") : "";
                        string repair = dt.AllowRepair ? L(player, "ui.wear_repair") : "";
                        if (!dt.ReduceWear) repair = repair.TrimStart(' ', '/');
                        lines.Add($"{NativeRustItemName(player, def)} · {wear}{repair}");
                    }
                }
                lines = lines.Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList();
                if (lines.Count == 0) lines.Add(L(player, showTargets ? "ui.no_targets" : "ui.no_gear"));

                int height = Math.Max(372, lines.Count * listRowH);
                ui.Add(new CuiElement
                {
                    Name = scroll,
                    Parent = body,
                    Components =
                    {
                        new CuiImageComponent { Color = UiWell },
                        new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "18 -476", OffsetMax = "-18 -102" },
                        new CuiScrollViewComponent
                        {
                            Vertical = true, Horizontal = false, Inertia = false, ScrollSensitivity = 24f,
                            MovementType = UnityEngine.UI.ScrollRect.MovementType.Clamped,
                            ContentTransform = new CuiRectTransform { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -" + height, OffsetMax = "-10 0", Pivot = "0.5 1" },
                            VerticalScrollbar = new CuiScrollbar { AutoHide = true, Size = 7, HandleColor = "0.980 0.741 0.184 0.85", TrackColor = "0.090 0.094 0.098 1" }
                        }
                    }
                });
                for (int i = 0; i < lines.Count; i++)
                {
                    ui.Add(new CuiPanel { Image = { Color = i % 2 == 0 ? UiRowA : UiRowB }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = $"0 {-listRowH * (i + 1) + 2}", OffsetMax = $"0 {-listRowH * i}" } }, scroll);
                    ui.Add(new CuiLabel { Text = { Text = lines[i], FontSize = 13, Align = TextAnchor.MiddleLeft, Color = UiText }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = $"10 {-listRowH * (i + 1) + 2}", OffsetMax = $"-10 {-listRowH * i}" } }, scroll);
                }
            }

            string footerKey = showCrops ? "ui.crops_footer" : (showTargets ? "ui.targets_footer" : "ui.gear_footer");
            ui.Add(new CuiPanel { Image = { Color = UiWell }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 38" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 38", OffsetMax = "0 39" } }, body);
            ui.Add(new CuiLabel { Text = { Text = L(player, footerKey), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = UiMuted }, RectTransform = { AnchorMin = "0.03 0", AnchorMax = "0.97 0", OffsetMin = "0 4", OffsetMax = "0 34" } }, body);
            CuiHelper.AddUi(player, ui);
        }

        private void ShowEffectReminder(BasePlayer player, string message)
        {
            if (player == null || !player.IsConnected || string.IsNullOrEmpty(message)) return;
            CuiHelper.DestroyUi(player, BuffReminderUi);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0.5 1", AnchorMax = "0.5 1", OffsetMin = "-240 -106", OffsetMax = "240 -66" }, CursorEnabled = false }, "Hud", BuffReminderUi);
            string body = BuffReminderUi + ".Body";
            ui.Add(new CuiPanel { Image = { Color = UiHeader }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" } }, BuffReminderUi, body);
            ui.Add(new CuiPanel { Image = { Color = UiGoldBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" } }, body);
            ui.Add(new CuiLabel { Text = { Text = message, FontSize = 15, Align = TextAnchor.MiddleCenter, Color = UiGoldText }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "10 0", OffsetMax = "-10 0" } }, body);
            CuiHelper.AddUi(player, ui);
            timer.Once(5f, () => { if (player != null && player.IsConnected) CuiHelper.DestroyUi(player, BuffReminderUi); });
        }

        private void DestroyEffectUi(BasePlayer player)
        {
            if (player == null) return;
            effectRenderedRows.Remove(player.userID);
            CuiHelper.DestroyUi(player, BuffButtonUi);
            CuiHelper.DestroyUi(player, BuffPanelUi);
            CuiHelper.DestroyUi(player, BuffConfirmUi);
            CuiHelper.DestroyUi(player, BuffReminderUi);
            CuiHelper.DestroyUi(player, VisionFilterUi);
            CuiHelper.DestroyUi(player, HeartRescueInvulnUi);
        }

        [ConsoleCommand("zao.buff.open")]
        private void CmdBuffOpen(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            effectOpenPanels.Add(player.userID);
            effectRenderedRows.Remove(player.userID);
            ShowEffectPanel(player);
        }

        [ConsoleCommand("zao.buff.close")]
        private void CmdBuffClose(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            effectOpenPanels.Remove(player.userID);
            effectRenderedRows.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            CuiHelper.DestroyUi(player, BuffPanelUi);
            CuiHelper.DestroyUi(player, BuffConfirmUi);
        }

        [ConsoleCommand("zao.buff.cancel")]
        private void CmdBuffCancel(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            string requested = arg.GetString(0);
            var active = FindActiveDrugByInstance(player.userID, requested);
            if (active == null || !uiProfilesById.TryGetValue(active.UiProfile, out var prof) || !prof.AllowCancel)
                return;
            if (prof.ConfirmCancel)
            {
                effectCancelRequests[player.userID] = requested;
                ShowEffectConfirmation(player, active, prof);
            }
            else
            {
                EndEffect(player, active);
            }
        }

        [ConsoleCommand("zao.buff.dismiss")]
        private void CmdBuffDismiss(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            effectCancelRequests.Remove(player.userID);
            CuiHelper.DestroyUi(player, BuffConfirmUi);
        }

        [ConsoleCommand("zao.buff.confirm")]
        private void CmdBuffConfirm(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            string requested = arg.GetString(0);
            if (!effectCancelRequests.TryGetValue(player.userID, out string pending) || pending != requested) return;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            var active = FindActiveDrugByInstance(player.userID, requested);
            if (active == null || !uiProfilesById.TryGetValue(active.UiProfile, out var prof) || !prof.AllowCancel || !prof.ConfirmCancel)
                return;
            EndEffect(player, active);
        }

        [ConsoleCommand("zao.buff.book")]
        private void CmdBuffBook(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            effectOpenPanels.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            effectRenderedRows.Remove(player.userID);
            CuiHelper.DestroyUi(player, BuffConfirmUi);
            ShowEffectBook(player, arg.GetInt(0));
        }

        [ConsoleCommand("zao.buff.lists")]
        private void CmdBuffLists(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            effectOpenPanels.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            effectRenderedRows.Remove(player.userID);
            CuiHelper.DestroyUi(player, BuffConfirmUi);
            ShowEffectLists(player, arg.GetString(0, "equipment"));
        }

        #endregion

        #region MixingTable Crafting ("化学极乐")

        private readonly Dictionary<ulong, MixingTable> craftStations = new Dictionary<ulong, MixingTable>();
        private readonly Dictionary<ulong, string> craftSelections = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> craftLocks = new HashSet<ulong>();

        private sealed class CraftSlot
        {
            public string ItemId;
            public Item Existing;
            public int Position;
            public int Before;
            public int Amount;
            public int Limit;
            public bool CanStackWithNew;
        }

        private sealed class CraftHeld
        {
            public Item Item;
            public ItemContainer Container;
            public int Position;
            public int ReservedAmount;
        }

        private bool IsStationAllowedItem(Item item)
        {
            if (item?.info == null) return false;
            if (item.skin != 0) return IsCustomItem(item);
            return stationVanillaShortnames.Contains(item.info.shortname);
        }

        private static bool Patch_MixingAccept_Prefix(MixingTable __instance, BasePlayer player, Item item, ref bool __result)
        {
            var p = instance;
            if (p == null || !p.ready || __instance == null || !p.IsStationAllowedItem(item)) return true;
            __result = !__instance.IsOn() && (player == null || p.CanUseEntity(player, __instance));
            return false;
        }

        private static bool Patch_MixingStart_Prefix(MixingTable __instance)
        {
            var p = instance;
            if (p == null || __instance?.inventory?.itemList == null) return true;
            var list = __instance.inventory.itemList;
            for (int i = 0; i < list.Count; i++)
                if (p.IsCustomItem(list[i])) return false;
            return true;
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            var station = entity as MixingTable;
            if (!ready || station == null || !CanUseEntity(player, station)) return;
            craftStations[player.userID] = station;
            NextTick(() => { if (IsValidCraftSession(player, station)) ShowCraftEntry(player); });
        }

        private void OnLootEntityEnd(BasePlayer player, BaseCombatEntity entity)
        {
            CloseCraft(player);
        }

        private void CloseCraft(BasePlayer player)
        {
            if (player == null) return;
            CuiHelper.DestroyUi(player, CraftUi);
            CuiHelper.DestroyUi(player, CraftEntryUi);
            craftStations.Remove(player.userID);
            craftSelections.Remove(player.userID);
        }

        private bool IsValidCraftSession(BasePlayer player, MixingTable station)
        {
            return ready && player != null && player.IsConnected && !player.IsDead() && !player.IsWounded() &&
                station != null && !station.IsDestroyed &&
                player.inventory?.loot != null && player.inventory.loot.entitySource == station &&
                player.inventory.loot.containers.Contains(station.inventory) &&
                Vector3.Distance(player.eyes.position, station.transform.position) <= 3f &&
                station.IsVisible(player.eyes.position, 3f) &&
                CanUseEntity(player, station);
        }

        private void ShowCraftEntry(BasePlayer player)
        {
            CuiHelper.DestroyUi(player, CraftEntryUi);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.025 0.88", AnchorMax = "0.025 0.88", OffsetMin = "0 0", OffsetMax = "146 30" }
            }, "Overlay", CraftEntryUi);
            string body = CraftEntryUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiHeader },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, CraftEntryUi, body);
            ui.Add(new CuiPanel { Image = { Color = UiGreenBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" } }, body);
            ui.Add(new CuiButton
            {
                Button = { Command = "zao.craft open", Color = "0 0 0 0" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" },
                Text = { Text = L(player, "ui.craft_entry"), FontSize = 13, Align = TextAnchor.MiddleCenter, Color = UiGreenText }
            }, body);
            CuiHelper.AddUi(player, ui);
        }

        [ConsoleCommand("zao.craft")]
        private void CmdCraft(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !craftStations.TryGetValue(player.userID, out var station) || !IsValidCraftSession(player, station))
            {
                if (player != null) CloseCraft(player);
                return;
            }

            string action = arg.GetString(0, "open");
            string id = arg.GetString(1, "");
            if (action == "close")
            {
                CuiHelper.DestroyUi(player, CraftUi);
                ShowCraftEntry(player);
                return;
            }

            if (action == "select" && recipesById.ContainsKey(id))
            {
                craftSelections[player.userID] = id;
                ShowCraft(player);
                return;
            }

            if ((action == "fill" || action == "make") && recipesById.TryGetValue(id, out var recipe))
            {
                bool maximum = action == "fill"
                    ? arg.GetString(2, "") == "max" || player.serverInput.IsDown(BUTTON.SPRINT)
                    : arg.GetString(2, "1") == "max";
                ulong stationKey = station.net?.ID.Value ?? 0UL;
                if (stationKey == 0UL || !craftLocks.Add(stationKey)) return;
                try
                {
                    if (station.IsOn())
                    {
                        Notice(player, L(player, "notice.table_running"));
                        return;
                    }
                    if (action == "fill") CraftFill(player, station, recipe, maximum);
                    else CraftMake(player, station, recipe, maximum);
                }
                catch (Exception ex)
                {
                    PrintError("合成操作失败：" + ex.Message);
                    Notice(player, L(player, "notice.craft_failed"));
                }
                finally
                {
                    craftLocks.Remove(stationKey);
                }
            }

            ShowCraft(player);
        }

        private void ShowCraft(BasePlayer player)
        {
            RefreshPlayerItemIcons(player);
            CuiHelper.DestroyUi(player, CraftUi);
            CuiHelper.DestroyUi(player, CraftEntryUi);
            if (orderedRecipes.Count == 0)
            {
                ShowCraftEntry(player);
                return;
            }

            if (!craftSelections.TryGetValue(player.userID, out string selected) || !recipesById.ContainsKey(selected))
                selected = orderedRecipes[0].RecipeId;
            craftSelections[player.userID] = selected;

            RecipeDef chosen = recipesById[selected];
            string family = chosen.Family;

            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                CursorEnabled = true,
                RectTransform = { AnchorMin = "0.025 0.52", AnchorMax = "0.635 0.52", OffsetMin = "0 0", OffsetMax = "0 284" }
            }, "Overlay", CraftUi);
            string body = CraftUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, CraftUi, body);

            // Header bar (36px at top of 284px panel)
            ui.Add(new CuiPanel { Image = { Color = UiHeader }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 246", OffsetMax = "0 282" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiGreenBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 280", OffsetMax = "0 282" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 245", OffsetMax = "0 246" } }, body);

            AddCraftText(ui, body, L(player, "ui.craft_header"), MakeRect("0 0", "1 0", "14 251", "-66 276"), 15);
            ui.Add(new CuiButton
            {
                Button = { Command = "zao.craft close", Color = UiRedSoft },
                Text = { Text = "×", FontSize = 15, Align = TextAnchor.MiddleCenter, Color = UiRedText },
                RectTransform = { AnchorMin = "1 0", AnchorMax = "1 0", OffsetMin = "-42 252", OffsetMax = "-12 276" }
            }, body);

            string familyScroll = CraftUi + ".families";
            AddCraftScroll(ui, body, familyScroll, MakeRect("0 0", "0 0", "12 10", "150 238"), Math.Max(228, orderedFamilies.Count * 26));
            for (int n = 0; n < orderedFamilies.Count; n++)
            {
                string fam = orderedFamilies[n];
                RecipeDef first = recipesByFamily[fam][0];
                AddCraftButton(ui, familyScroll, FamilyTitle(player, fam), "zao.craft select " + first.RecipeId,
                    MakeRect("0 1", "1 1", $"0 {-n * 26 - 24}", $"-2 {-n * 26}"), fam == family, gold: true);
            }

            var variants = recipesByFamily[family];
            string variantsPanel = CraftUi + ".variants";
            ui.Add(new CuiElement
            {
                Name = variantsPanel,
                Parent = body,
                Components = { new CuiImageComponent { Color = "0 0 0 0" }, MakeRect("0 0", "1 0", "160 214", "-12 238") }
            });
            string langCode = PlayerLanguage(player.UserIDString);
            bool russian = langCode == "ru";
            bool nonChinese = !langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            for (int n = 0; n < variants.Count; n++)
            {
                var v = variants[n];
                string label = itemsById.ContainsKey(v.OutputItemId) ? ItemDisplayName(player, v.OutputItemId) : v.OutputItemId;
                // The family is already shown on the left. The tab has room for the grade.
                if (nonChinese && variants.Count > 1)
                {
                    int grade = v.OutputItemId.LastIndexOf(".q", StringComparison.Ordinal);
                    if (grade > 0 && int.TryParse(v.OutputItemId.Substring(grade + 2), out int quality) && quality >= 1 && quality <= 4)
                        label = QualityName(player, quality);
                }
                AddCraftButton(ui, variantsPanel, label, "zao.craft select " + v.RecipeId,
                    MakeRect((n / (float)variants.Count).ToString(CultureInfo.InvariantCulture) + " 0",
                             ((n + 1) / (float)variants.Count).ToString(CultureInfo.InvariantCulture) + " 1", "0 0", "-4 0"),
                    v.RecipeId == selected, gold: true);
            }

            ItemDef product = itemsById[chosen.OutputItemId];
            string desc = Msg(player, product.DescriptionKey);
            if (string.IsNullOrWhiteSpace(desc)) desc = ItemDisplayName(player, product.ItemId);
            string facts = DrugFacts(player, chosen.OutputItemId);
            if (!string.IsNullOrWhiteSpace(facts)) desc = facts + "\n" + desc;
            if (drugsByItemId.ContainsKey(chosen.OutputItemId))
                desc += "\n" + L(player, "ui.footer_full");

            int descHeight = Math.Max(82, desc.Split('\n').Sum(line => Math.Max(1, (line.Length + 27) / 28)) * 17 + 8);
            string descScroll = CraftUi + ".description";
            AddCraftScroll(ui, body, descScroll, MakeRect("0 0", "1 0", "160 122", "-12 206"), descHeight);
            AddCraftText(ui, descScroll, desc, MakeRect("0 1", "1 1", $"6 {-descHeight}", "-6 -4"), 12);

            ui.Add(new CuiPanel { Image = { Color = UiWell }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "160 40", OffsetMax = "-92 116" } }, body);
            string ingredients = string.Join("\n", chosen.Inputs.Select(r => $"{ItemDisplayName(player, r.InputItemId)} × {r.Amount}"));
            AddCraftText(ui, body, L(player, "ui.ingredients_hdr", ingredients),
                MakeRect("0 0", "1 0", "168 42", "-98 113"), russian && chosen.Inputs.Count >= 5 ? 10 : 11);

            ui.Add(new CuiPanel { Image = { Color = UiSlot }, RectTransform = { AnchorMin = "1 0", AnchorMax = "1 0", OffsetMin = "-84 54", OffsetMax = "-14 116" } }, body);
            AddItemIcon(ui, body, product, MakeRect("1 0", "1 0", "-80 56", "-18 114"));
            ui.Add(new CuiElement
            {
                Name = CraftUi + ".fillIcon",
                Parent = body,
                Components =
                {
                    new CuiButtonComponent { Command = "zao.craft fill " + selected, Color = "0 0 0 0" },
                    MakeRect("1 0", "1 0", "-84 54", "-14 116")
                }
            });
            AddCraftText(ui, body, L(player, "ui.fill_hint"), MakeRect("1 0", "1 0", "-84 39", "-12 53"), 10);

            string actions = CraftUi + ".actions";
            ui.Add(new CuiElement
            {
                Name = actions,
                Parent = body,
                Components = { new CuiImageComponent { Color = "0 0 0 0" }, MakeRect("0 0", "1 0", "160 8", "-12 34") }
            });
            AddCraftButton(ui, actions, L(player, "ui.fill_1"), "zao.craft fill " + selected, MakeRect("0 0", "0.28 1", "0 0", "-4 0"));
            AddCraftButton(ui, actions, L(player, "ui.fill_max"), "zao.craft fill " + selected + " max", MakeRect("0.28 0", "0.52 1", "0 0", "-4 0"));
            AddCraftButton(ui, actions, L(player, "ui.craft_1"), "zao.craft make " + selected + " 1", MakeRect("0.52 0", "0.74 1", "0 0", "-4 0"), true);
            AddCraftButton(ui, actions, L(player, "ui.craft_max"), "zao.craft make " + selected + " max", MakeRect("0.74 0", "1 1", "0 0", "0 0"), true);
            CuiHelper.AddUi(player, ui);
        }

        private static CuiRectTransformComponent MakeRect(string min, string max, string oMin, string oMax) =>
            new CuiRectTransformComponent { AnchorMin = min, AnchorMax = max, OffsetMin = oMin, OffsetMax = oMax };

        private static void AddCraftText(CuiElementContainer ui, string parent, string text, CuiRectTransformComponent rect, int size)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = TextAnchor.UpperLeft, Color = UiText },
                RectTransform = { AnchorMin = rect.AnchorMin, AnchorMax = rect.AnchorMax, OffsetMin = rect.OffsetMin, OffsetMax = rect.OffsetMax }
            }, parent);
        }

        private static void AddCraftButton(CuiElementContainer ui, string parent, string text, string command, CuiRectTransformComponent rect, bool active = false, bool gold = false)
        {
            string bg = active ? (gold ? UiGold : UiGreen) : UiBtn;
            string fg = active ? (gold ? UiGoldText : UiGreenText) : UiText;
            ui.Add(new CuiButton
            {
                Button = { Command = command, Color = bg },
                Text = { Text = text, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = fg },
                RectTransform = { AnchorMin = rect.AnchorMin, AnchorMax = rect.AnchorMax, OffsetMin = rect.OffsetMin, OffsetMax = rect.OffsetMax }
            }, parent);
        }

        private static void AddCraftScroll(CuiElementContainer ui, string parent, string name, CuiRectTransformComponent rect, int contentHeight)
        {
            ui.Add(new CuiElement
            {
                Name = name,
                Parent = parent,
                Components =
                {
                    new CuiImageComponent { Color = UiWell },
                    rect,
                    new CuiScrollViewComponent
                    {
                        Vertical = true, Horizontal = false,
                        MovementType = UnityEngine.UI.ScrollRect.MovementType.Clamped,
                        Inertia = false, ScrollSensitivity = 20f, VerticalNormalizedPosition = 1f,
                        ContentTransform = new CuiRectTransform { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -" + contentHeight, OffsetMax = "-8 0", Pivot = "0.5 1" },
                        VerticalScrollbar = new CuiScrollbar { AutoHide = true, Size = 5, HandleColor = "0.980 0.741 0.184 0.85", HighlightColor = "0.980 0.741 0.184 1", PressedColor = "0.843 0.600 0.129 1", TrackColor = "0.090 0.094 0.098 1" }
                    }
                }
            });
        }

        private int CountItemId(IEnumerable<Item> list, string itemId)
        {
            int total = 0;
            foreach (var item in list)
                if (MatchesItem(item, itemId)) total += item.amount;
            return total;
        }

        private int ComputeMaxCrafts(List<RecipeInputDef> inputs, IEnumerable<Item> list)
        {
            if (inputs.Count == 0) return 0;
            int min = int.MaxValue;
            foreach (var r in inputs)
            {
                int can = CountItemId(list, r.InputItemId) / r.Amount;
                if (can < min) min = can;
            }
            return min == int.MaxValue ? 0 : min;
        }

        private List<CraftSlot> SnapshotLayout(ItemContainer container)
        {
            var layout = new List<CraftSlot>(container.itemList.Count);
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                var def = ResolveItemDef(item);
                bool stackable = def != null && def.StackLimit > 1 &&
                    (!item.hasCondition || (smokingByItemId.TryGetValue(def.ItemId, out var sp) && IsSmokingUnused(item, sp)));
                layout.Add(new CraftSlot
                {
                    ItemId = def?.ItemId,
                    Existing = item,
                    Position = item.position,
                    Before = item.amount,
                    Amount = item.amount,
                    Limit = item.MaxStackable(),
                    CanStackWithNew = stackable
                });
            }
            return layout;
        }

        // Pure virtual slot simulation — zero dummy item creation/destruction!
        private bool PlanAddToLayout(List<CraftSlot> layout, int capacity, string itemId, int amount)
        {
            if (!itemsById.TryGetValue(itemId, out var def)) return false;
            int limit = Math.Max(1, def.StackLimit);
            if (limit > 1)
            {
                for (int i = 0; i < layout.Count && amount > 0; i++)
                {
                    var slot = layout[i];
                    if (slot.Amount <= 0 || slot.ItemId != itemId || !slot.CanStackWithNew) continue;
                    int room = Math.Max(0, slot.Limit - slot.Amount);
                    if (room <= 0) continue;
                    int take = Math.Min(amount, room);
                    slot.Amount += take;
                    amount -= take;
                }
            }
            while (amount > 0)
            {
                int free = -1;
                for (int pos = 0; pos < capacity; pos++)
                {
                    bool used = false;
                    for (int i = 0; i < layout.Count; i++)
                    {
                        if (layout[i].Amount > 0 && layout[i].Position == pos) { used = true; break; }
                    }
                    if (!used) { free = pos; break; }
                }
                if (free < 0) return false;
                int chunk = Math.Min(amount, limit);
                layout.Add(new CraftSlot { ItemId = itemId, Position = free, Amount = chunk, Limit = limit, CanStackWithNew = limit > 1 });
                amount -= chunk;
            }
            return true;
        }

        private List<CraftHeld> ReserveIngredients(IEnumerable<Item> candidates, Dictionary<string, int> requirements)
        {
            var held = new List<CraftHeld>();
            try
            {
                var snapshot = candidates.ToList();
                foreach (var req in requirements)
                {
                    int left = req.Value;
                    if (left <= 0) continue;
                    foreach (Item src in snapshot)
                    {
                        if (left <= 0 || !src.IsValid() || !MatchesItem(src, req.Key)) continue;
                        int take = Math.Min(left, src.amount);
                        if (take <= 0) continue;
                        ItemContainer parent = src.parent;
                        int pos = src.position;
                        Item frag = take == src.amount ? src : src.SplitItem(take);
                        if (frag == null) throw new InvalidOperationException("原料拆分失败");
                        if (frag == src) frag.RemoveFromContainer();
                        held.Add(new CraftHeld { Item = frag, Container = parent, Position = pos, ReservedAmount = frag.amount });
                        left -= take;
                    }
                    if (left != 0) throw new InvalidOperationException("原料不足或已变动");
                }
                return held;
            }
            catch
            {
                RestoreHeld(held);
                throw;
            }
        }

        private void RestoreHeld(List<CraftHeld> held)
        {
            foreach (var row in held)
            {
                Item existing = row.Container?.GetSlot(row.Position);
                if (existing != null && existing.CanStack(row.Item))
                {
                    existing.amount += row.Item.amount;
                    row.Item.MigrateItemOwnership(existing, row.Item.amount);
                    existing.MarkDirty();
                    row.Item.Remove();
                }
                else if (row.Container == null || !row.Item.MoveToContainer(row.Container, row.Position, false, false, null, false))
                {
                    row.Item.Drop(row.Container?.dropPosition ?? Vector3.zero, Vector3.zero);
                }
            }
        }

        private void CommitCraftLayout(ItemContainer container, List<CraftSlot> layout, List<CraftHeld> held)
        {
            var added = new List<Item>();
            var changed = new Dictionary<Item, int>();
            try
            {
                foreach (var slot in layout)
                {
                    if (slot.Amount <= 0) continue;
                    if (slot.Existing != null && slot.Existing.parent == container)
                    {
                        if (slot.Existing.amount == slot.Amount) continue;
                        changed[slot.Existing] = slot.Existing.amount;
                        slot.Existing.amount = slot.Amount;
                        slot.Existing.MarkDirty();
                        continue;
                    }
                    Item output = CreateCustomItem(slot.ItemId, slot.Amount);
                    if (output == null) throw new InvalidOperationException("成品创建失败");
                    added.Add(output);
                    if (!output.MoveToContainer(container, slot.Position, false, false, null, false))
                        throw new InvalidOperationException("调制台拒绝成品放入");
                }
                foreach (var row in held) row.Item.Remove();
                container.MarkDirty();
            }
            catch
            {
                foreach (var output in added) { output.RemoveFromContainer(); output.Remove(); }
                foreach (var kv in changed) { kv.Key.amount = kv.Value; kv.Key.MarkDirty(); }
                RestoreHeld(held);
                throw;
            }
        }

        private bool IsRecipeModuleReady(string outputItemId)
        {
            if (!patchesReady) return false;
            if (itemsById.TryGetValue(outputItemId, out var def))
            {
                if (def.MenuFamily == "sleep_bag" && !sleepBagReady) return false;
                if (def.MenuFamily == "durability" && !durabilityReady) return false;
            }
            return true;
        }

        private void CraftMake(BasePlayer player, MixingTable station, RecipeDef recipe, bool maximum)
        {
            if (!IsRecipeModuleReady(recipe.OutputItemId))
            {
                Notice(player, L(player, "notice.recipe_unavailable"));
                return;
            }
            int possible = ComputeMaxCrafts(recipe.Inputs, station.inventory.itemList);
            long capBound = (long)station.inventory.capacity * GetStackLimit(recipe.OutputItemId) / recipe.OutputCount;
            int count = maximum ? Math.Min(possible, (int)Math.Min(int.MaxValue, capBound)) : 1;
            if (possible < count || count == 0)
            {
                Notice(player, L(player, "notice.no_materials"));
                return;
            }

            List<CraftSlot> layout = null;
            for (; count > 0; count--)
            {
                layout = SnapshotLayout(station.inventory);
                foreach (var r in recipe.Inputs)
                {
                    int left = checked(r.Amount * count);
                    for (int i = 0; i < layout.Count && left > 0; i++)
                    {
                        if (layout[i].ItemId != r.InputItemId) continue;
                        int take = Math.Min(left, layout[i].Amount);
                        layout[i].Amount -= take;
                        left -= take;
                    }
                }
                if (PlanAddToLayout(layout, station.inventory.capacity, recipe.OutputItemId, checked(recipe.OutputCount * count)))
                    break;
                if (!maximum)
                {
                    Notice(player, L(player, "notice.no_space_clear"));
                    return;
                }
            }

            if (count == 0)
            {
                Notice(player, L(player, "notice.no_space"));
                return;
            }

            var needs = recipe.Inputs.ToDictionary(r => r.InputItemId, r => checked(r.Amount * count));
            var held = ReserveIngredients(station.inventory.itemList, needs);
            CommitCraftLayout(station.inventory, layout, held);
            if (maximum && count < possible)
                Notice(player, L(player, "notice.crafted_partial", count));
        }

        private bool PlanCraftFill(ItemContainer station, List<RecipeInputDef> inputs, int count, out Dictionary<string, int> needs, out List<CraftSlot> layout)
        {
            needs = new Dictionary<string, int>(StringComparer.Ordinal);
            layout = SnapshotLayout(station);
            foreach (var r in inputs)
            {
                int need = Math.Max(0, checked(r.Amount * count) - CountItemId(station.itemList, r.InputItemId));
                needs[r.InputItemId] = need;
                if (need > 0 && !PlanAddToLayout(layout, station.capacity, r.InputItemId, need))
                    return false;
            }
            return true;
        }

        private void CraftFill(BasePlayer player, MixingTable station, RecipeDef recipe, bool maximum)
        {
            if (!IsRecipeModuleReady(recipe.OutputItemId))
            {
                Notice(player, L(player, "notice.fill_unavailable"));
                return;
            }
            ItemContainer wornBackpack = player.inventory.GetBackpackWithInventory()?.contents;
            int totalCap = player.inventory.containerMain.itemList.Count +
                           player.inventory.containerBelt.itemList.Count +
                           (wornBackpack?.itemList?.Count ?? 0);
            var backpack = new List<Item>(totalCap);
            backpack.AddRange(player.inventory.containerMain.itemList);
            backpack.AddRange(player.inventory.containerBelt.itemList);
            if (wornBackpack?.itemList != null && wornBackpack.itemList.Count > 0)
                backpack.AddRange(wornBackpack.itemList);

            int possible = ComputeMaxCrafts(recipe.Inputs, backpack.Concat(station.inventory.itemList));
            int count = maximum ? possible : 1;
            if (possible < count || count == 0)
            {
                Notice(player, L(player, "notice.fill_no_materials"));
                return;
            }

            Dictionary<string, int> needs;
            List<CraftSlot> layout;
            if (maximum)
            {
                int low = 0, high = count;
                while (low < high)
                {
                    int mid = low + (high - low + 1) / 2;
                    if (PlanCraftFill(station.inventory, recipe.Inputs, mid, out needs, out layout)) low = mid;
                    else high = mid - 1;
                }
                count = low;
            }

            if (count == 0 || !PlanCraftFill(station.inventory, recipe.Inputs, count, out needs, out layout))
            {
                Notice(player, L(player, "notice.fill_no_space"));
                return;
            }

            var held = ReserveIngredients(backpack, needs);
            CommitCraftFill(station.inventory, layout, held);
        }

        private void CommitCraftFill(ItemContainer container, List<CraftSlot> layout, List<CraftHeld> held)
        {
            var changed = new Dictionary<Item, int>();
            var moved = new List<Item>();
            var ownership = new List<Tuple<Item, Item, int>>();
            try
            {
                foreach (var slot in layout)
                {
                    int left = slot.Amount - slot.Before;
                    if (left <= 0) continue;
                    Item target = slot.Existing;
                    if (target != null) changed[target] = target.amount;
                    foreach (var row in held.ToList())
                    {
                        if (left <= 0) break;
                        if (row.Item.parent == container || row.Item.amount <= 0 || !MatchesItem(row.Item, slot.ItemId)) continue;
                        int take = Math.Min(left, row.Item.amount);
                        if (target == null)
                        {
                            Item frag = row.Item;
                            if (take < frag.amount)
                            {
                                frag = row.Item.SplitItem(take);
                                if (frag == null) throw new InvalidOperationException("填料拆分失败");
                                row.ReservedAmount -= take;
                                held.Add(new CraftHeld { Item = frag, Container = row.Container, Position = row.Position, ReservedAmount = take });
                            }
                            moved.Add(frag);
                            if (!frag.MoveToContainer(container, slot.Position, false, false, null, false))
                                throw new InvalidOperationException("调制台拒绝填料");
                            target = frag;
                        }
                        else
                        {
                            if (!target.CanStack(row.Item)) throw new InvalidOperationException("原料堆叠不兼容");
                            if (!changed.ContainsKey(target) && !moved.Contains(target)) changed[target] = target.amount;
                            target.amount += take;
                            row.Item.amount -= take;
                            ownership.Add(Tuple.Create(row.Item, target, take));
                            target.MarkDirty();
                        }
                        left -= take;
                    }
                    if (left != 0) throw new InvalidOperationException("预留材料不足");
                }
                foreach (var t in ownership) t.Item1.MigrateItemOwnership(t.Item2, t.Item3);
                foreach (var row in held) if (row.Item.amount <= 0) row.Item.Remove();
                container.MarkDirty();
            }
            catch
            {
                foreach (var item in moved) item.RemoveFromContainer();
                foreach (var kv in changed) { kv.Key.amount = kv.Value; kv.Key.MarkDirty(); }
                foreach (var row in held) { row.Item.amount = row.ReservedAmount; row.Item.MarkDirty(); }
                RestoreHeld(held);
                throw;
            }
        }

        #endregion

        #region Smoking / Huazi ("华子")

        private sealed class SmokingState
        {
            public double CooldownUntil;
            public double DizzyUntil;
        }

        private readonly Dictionary<ulong, SmokingState> smokingStates = new Dictionary<ulong, SmokingState>();
        private readonly HashSet<ulong> smokingImmunePlayers = new HashSet<ulong>();
        private readonly HashSet<ulong> smokingDizzyShown = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> smokingUiKeys = new Dictionary<ulong, string>();

        private bool IsSmokingItem(Item item)
        {
            var def = ResolveItemDef(item);
            return def != null && def.IsCustom && smokingByItemId.ContainsKey(def.ItemId);
        }

        private bool IsWholeInhaleItem(Item item)
        {
            var def = ResolveItemDef(item);
            return def != null && def.IsCustom && def.ItemId == WholeInhaleItemId;
        }

        private int WholeInhaleMaxUses() => Math.Max(1, config?.Settings?.WholeInhaleMaxUses ?? 20);

        private int WholeInhaleUsesLeft(Item item)
        {
            int maxUses = WholeInhaleMaxUses();
            if (item == null || !item.hasCondition || item.maxCondition <= 0f ||
                float.IsNaN(item.condition) || float.IsInfinity(item.condition))
                return 0;
            return Math.Max(0, Math.Min(maxUses, (int)Math.Floor((double)item.condition * maxUses / item.maxCondition + 1e-6)));
        }

        private float WholeInhaleConditionForUses(int remaining, float maxCondition)
        {
            int maxUses = WholeInhaleMaxUses();
            if (remaining <= 0 || maxCondition <= 0f) return 0f;
            float value = (float)((double)maxCondition * remaining / maxUses);
            if (Math.Floor((double)value * maxUses / maxCondition + 1e-6) < remaining)
            {
                int bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
                value = BitConverter.ToSingle(BitConverter.GetBytes(bits + 1), 0);
            }
            return Math.Min(maxCondition, value);
        }

        private string WholeInhaleDisplayName(Item item, string baseName)
        {
            int maxUses = WholeInhaleMaxUses();
            int left = WholeInhaleUsesLeft(item);
            return left >= maxUses ? baseName : $"{baseName} [{left}/{maxUses}]";
        }

        private Item FindHotbarWholeInhale(BasePlayer player)
        {
            var belt = player?.inventory?.containerBelt?.itemList;
            if (belt == null || belt.Count == 0) return null;
            for (int i = 0; i < belt.Count; i++)
            {
                Item candidate = belt[i];
                if (candidate != null && candidate.skin != 0 && customSkins.Contains(candidate.skin) &&
                    MatchesItem(candidate, WholeInhaleItemId) && WholeInhaleUsesLeft(candidate) > 0)
                {
                    return candidate;
                }
            }
            return null;
        }

        private static int SmokingPuffsLeft(Item item, SmokingProfileDef prof)
        {
            if (item == null || !item.hasCondition || prof.MaxCondition <= 0f || prof.PuffsPerItem <= 0 ||
                float.IsNaN(item.condition) || float.IsInfinity(item.condition) || item.maxCondition != prof.MaxCondition)
                return 0;
            return Math.Max(0, Math.Min(prof.PuffsPerItem, (int)Math.Floor((double)item.condition * prof.PuffsPerItem / prof.MaxCondition)));
        }

        private static float SmokingConditionForPuffs(int remaining, SmokingProfileDef prof)
        {
            if (remaining <= 0) return 0f;
            float value = (float)((double)prof.MaxCondition * remaining / prof.PuffsPerItem);
            if (Math.Floor((double)value * prof.PuffsPerItem / prof.MaxCondition) < remaining)
            {
                int bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
                value = BitConverter.ToSingle(BitConverter.GetBytes(bits + 1), 0);
            }
            return Math.Min(prof.MaxCondition, value);
        }

        private static bool IsSmokingUnused(Item item, SmokingProfileDef prof)
        {
            return item != null && prof != null && item.hasCondition &&
                item.condition == prof.MaxCondition && item.maxCondition == prof.MaxCondition;
        }

        private static string SmokingDisplayName(Item item, string baseName, SmokingProfileDef prof)
        {
            return IsSmokingUnused(item, prof)
                ? baseName
                : $"{baseName} [{SmokingPuffsLeft(item, prof)}/{prof.PuffsPerItem}]";
        }

        [HookMethod("ZaoPills_SetSmokingImmunity")]
        private bool ZaoPills_SetSmokingImmunity(BasePlayer player, bool immune)
        {
            if (player == null || !ready || !patchesReady) return false;
            if (immune)
            {
                smokingImmunePlayers.Add(player.userID);
                if (smokingStates.TryGetValue(player.userID, out var st))
                    st.DizzyUntil = 0d;
                dizzyPlayers.Remove(player.userID);
                if (smokingDizzyShown.Remove(player.userID))
                    CuiHelper.DestroyUi(player, SmokingDizzyUi);
                UpdateActiveItemTrackers(player, player.GetActiveItem());
                RenderSmokingUi(player);
            }
            else
            {
                smokingImmunePlayers.Remove(player.userID);
            }
            return true;
        }

        // Single Harmony patch on AttackEntity.VerifyClientAttack replaces dynamic assembly-wide OnRpcMessage scan!
        private static bool Patch_VerifyClientAttack_Prefix(BasePlayer player, ref bool __result)
        {
            var p = instance;
            if (p == null || player == null) return true;
            if (p.heartRescueInvulnUntil.Count > 0 && p.config.Settings.HeartRescueBlockAttackDuringInvuln &&
                p.IsHeartRescueInvulnerable(player.userID))
            {
                __result = false;
                return false;
            }
            if (p.dizzyPlayers.Count == 0 || !p.dizzyPlayers.Contains(player.userID))
                return true;
            if (p.smokingStates.TryGetValue(player.userID, out var st) && Time.realtimeSinceStartupAsDouble < st.DizzyUntil)
            {
                __result = false;
                return false;
            }
            p.dizzyPlayers.Remove(player.userID);
            return true;
        }

        // Dynamically subscribed ONLY while at least one player holds a Huazi or is dizzy!
        private void OnPlayerInput(BasePlayer player, InputState input)
        {
            if (!ready || !patchesReady || player == null || input == null) return;
            ulong uid = player.userID;
            if (!smokingWatchers.Contains(uid) && !dizzyPlayers.Contains(uid)) return;

            if (input.WasJustPressed(BUTTON.FIRE_SECONDARY))
            {
                Item active = player.GetActiveItem();
                var def = ResolveItemDef(active);
                if (def != null && def.IsCustom && smokingByItemId.TryGetValue(def.ItemId, out var prof))
                    TrySmokingPuff(player, active, def, prof);
            }

            if (dizzyPlayers.Contains(uid))
            {
                if (smokingStates.TryGetValue(uid, out var st) && Time.realtimeSinceStartupAsDouble < st.DizzyUntil)
                {
                    input.SwallowButton(BUTTON.FIRE_PRIMARY);
                    input.SwallowButton(BUTTON.FIRE_SECONDARY);
                    input.SwallowButton(BUTTON.FIRE_THIRD);
                }
                else
                {
                    dizzyPlayers.Remove(uid);
                    UpdateActiveItemTrackers(player, player.GetActiveItem());
                }
            }
        }

        private bool TrySplitOneCigarette(BasePlayer player, Item original, SmokingProfileDef prof)
        {
            if (original.amount <= 1) return true;
            if (!IsSmokingUnused(original, prof)) return false;

            foreach (ItemContainer container in new[] { player.inventory.containerBelt, player.inventory.containerMain })
            {
                if (container == null) continue;
                for (int slot = 0; slot < container.capacity; slot++)
                {
                    if (container.GetSlot(slot) != null) continue;
                    int remainderCount = original.amount - 1;
                    Item split = original.SplitItem(remainderCount);
                    if (split == null) return false;
                    split.maxCondition = prof.MaxCondition;
                    split.condition = prof.MaxCondition;
                    split.MarkDirty();
                    if (split.MoveToContainer(container, slot, allowStack: false, allowSwap: false))
                        return true;
                    split.Remove();
                    original.amount += remainderCount;
                    original.MarkDirty();
                }
            }
            return false;
        }

        private void TrySmokingPuff(BasePlayer player, Item item, ItemDef def, SmokingProfileDef prof)
        {
            if (player.inventory == null || !player.IsConnected || player.IsDead() || player.IsSleeping() ||
                player.IsWounded() || player.IsRestrained || !player.CanInteract() ||
                player.GetActiveItem() != item || item.parent != player.inventory.containerBelt)
                return;

            int puffsLeft = SmokingPuffsLeft(item, prof);
            float maxHp = player.MaxHealth();
            if (puffsLeft <= 0 || maxHp <= 0f || float.IsNaN(maxHp) || float.IsInfinity(maxHp) || player.health >= maxHp)
                return;

            double now = Time.realtimeSinceStartupAsDouble;
            if (smokingStates.TryGetValue(player.userID, out var existing) && now < existing.CooldownUntil)
                return;

            // Check hotbar-only Whole-Inhale 2.0 device
            Item wholeDevice = FindHotbarWholeInhale(player);
            int minWholePuffs = Math.Max(1, config.Settings.WholeInhaleMinPuffs);
            bool useWholeInhale = wholeDevice != null && puffsLeft >= minWholePuffs;

            float healAmount = useWholeInhale
                ? puffsLeft * prof.HealPerPuff * Mathf.Max(0.5f, config.Settings.WholeInhaleHealMultiplier)
                : prof.HealPerPuff;

            float nextHp = Math.Min(maxHp, player.health + healAmount);
            if (nextHp <= player.health) return;

            if (!TrySplitOneCigarette(player, item, prof))
            {
                Notice(player, L(player, "notice.huazi_need_slot"));
                return;
            }

            float dizzyDuration = useWholeInhale
                ? Mathf.Max(0f, config.Settings.WholeInhaleDizzinessSeconds)
                : prof.DizzinessSeconds;
            float cdDuration = useWholeInhale
                ? Mathf.Max(prof.PuffIntervalSeconds, config.Settings.WholeInhaleCooldownSeconds)
                : prof.PuffIntervalSeconds;

            int prozacTier = moodCalmPlayers.TryGetValue(player.userID, out int pt) ? pt : 0;
            bool prozacBlocksDizzy = useWholeInhale ? prozacTier >= 3 : prozacTier >= 1;
            bool dizzy = !smokingImmunePlayers.Contains(player.userID) && !prozacBlocksDizzy && dizzyDuration > 0f;
            var st = new SmokingState
            {
                CooldownUntil = now + cdDuration,
                DizzyUntil = dizzy ? now + dizzyDuration : 0d
            };
            smokingStates[player.userID] = st;
            if (dizzy)
            {
                dizzyPlayers.Add(player.userID);
                smokingWatchers.Add(player.userID);
                SyncInputSubscription();
                ShowSmokingDizziness(player);
            }

            float actualHealed = nextHp - player.health;
            player.health = nextHp;
            player.SendNetworkUpdateImmediate();

            if (useWholeInhale)
            {
                // Consume entire remaining cigarette
                item.RemoveFromContainer();
                item.Remove();
                UpdateActiveItemTrackers(player, player.GetActiveItem());

                // Consume 1 use of Whole-Inhale 2.0
                int usesLeft = WholeInhaleUsesLeft(wholeDevice) - 1;
                if (usesLeft <= 0)
                {
                    wholeDevice.RemoveFromContainer();
                    wholeDevice.Remove();
                    Notice(player, L(player, "notice.whole_inhale_broke"));
                }
                else
                {
                    wholeDevice.condition = WholeInhaleConditionForUses(usesLeft, wholeDevice.maxCondition);
                    ApplyCustomItemVisual(wholeDevice, player);
                    wholeDevice.MarkDirty();
                }

                // Drop 1 Sauced Cigarette Butt
                if (itemsById.ContainsKey(SaucedButtItemId))
                    GiveReward(player, SaucedButtItemId, 1);

                var numbers = DisplayCulture(player);
                Notice(player, L(player, "notice.whole_inhale_used",
                    ItemDisplayName(player, def.ItemId),
                    puffsLeft,
                    Mathf.RoundToInt(actualHealed).ToString("0", numbers),
                    (dizzy ? dizzyDuration : 0f).ToString("0.#", numbers)));

                NotifyWholeInhaleBlockedTeam(player);
            }
            else
            {
                int nextPuffs = puffsLeft - 1;
                item.condition = SmokingConditionForPuffs(nextPuffs, prof);
                if (nextPuffs <= 0)
                {
                    item.RemoveFromContainer();
                    item.Remove();
                    UpdateActiveItemTrackers(player, player.GetActiveItem());
                }
                else
                {
                    ApplyCustomItemVisual(item);
                    item.MarkDirty();
                }

                ApplySecondhandSmoke(player, prof);
            }

            RenderSmokingUi(player);
        }

        private void ApplySecondhandSmoke(BasePlayer smoker, SmokingProfileDef prof)
        {
            if (smoker == null || prof == null || !config.Settings.SecondhandSmokeEnabled) return;
            if (smoker.currentTeam == 0UL) return;
            float radius = config.Settings.SecondhandSmokeRadius;
            float ratio = config.Settings.SecondhandSmokeHealRatio;
            if (radius <= 0f || ratio <= 0f) return;

            var team = RelationshipManager.ServerInstance?.FindTeam(smoker.currentTeam);
            if (team?.members == null || team.members.Count <= 1) return;

            float heal = prof.HealPerPuff * ratio;
            if (heal <= 0f) return;

            Vector3 origin = smoker.transform.position;
            float rSq = radius * radius;
            int helped = 0;

            for (int i = 0; i < team.members.Count; i++)
            {
                ulong memberId = team.members[i];
                if (memberId == smoker.userID) continue;
                BasePlayer mate = BasePlayer.FindByID(memberId);
                if (mate == null || !mate.IsConnected || mate.IsDead() || mate.IsSleeping() || mate.IsWounded())
                    continue;
                if ((mate.transform.position - origin).sqrMagnitude > rSq)
                    continue;

                float maxHp = mate.MaxHealth();
                if (maxHp <= 0f || float.IsNaN(maxHp) || float.IsInfinity(maxHp) || mate.health >= maxHp)
                    continue;

                float nextHp = Math.Min(maxHp, mate.health + heal);
                float gain = nextHp - mate.health;
                if (gain <= 0.1f) continue;

                mate.health = nextHp;
                mate.SendNetworkUpdateImmediate();
                helped++;

                var num = DisplayCulture(mate);
                Notice(mate, L(mate, "notice.secondhand_teammate", smoker.displayName, Mathf.RoundToInt(gain).ToString("0", num)));
            }

            if (helped > 0)
                Notice(smoker, L(smoker, "notice.secondhand_smoker", helped));
        }

        private void NotifyWholeInhaleBlockedTeam(BasePlayer smoker)
        {
            if (smoker == null || !config.Settings.SecondhandSmokeEnabled || smoker.currentTeam == 0UL) return;
            float radius = config.Settings.SecondhandSmokeRadius;
            if (radius <= 0f) return;

            var team = RelationshipManager.ServerInstance?.FindTeam(smoker.currentTeam);
            if (team?.members == null || team.members.Count <= 1) return;

            Vector3 origin = smoker.transform.position;
            float rSq = radius * radius;

            for (int i = 0; i < team.members.Count; i++)
            {
                ulong memberId = team.members[i];
                if (memberId == smoker.userID) continue;
                BasePlayer mate = BasePlayer.FindByID(memberId);
                if (mate == null || !mate.IsConnected || mate.IsDead() || mate.IsSleeping())
                    continue;
                if ((mate.transform.position - origin).sqrMagnitude > rSq)
                    continue;

                Notice(mate, L(mate, "notice.whole_inhale_blocked_team", smoker.displayName));
            }
        }

        private void ReduceSmokingDizziness(BasePlayer player, float seconds, bool clearAll)
        {
            if (player == null) return;
            ulong uid = player.userID;
            if (!smokingStates.TryGetValue(uid, out var st)) return;

            double now = Time.realtimeSinceStartupAsDouble;
            if (clearAll)
                st.DizzyUntil = 0d;
            else if (st.DizzyUntil > now && seconds > 0f)
                st.DizzyUntil = Math.Max(0d, st.DizzyUntil - seconds);

            if (st.DizzyUntil <= now)
            {
                dizzyPlayers.Remove(uid);
                if (smokingDizzyShown.Remove(uid))
                    CuiHelper.DestroyUi(player, SmokingDizzyUi);
                if (st.CooldownUntil <= now)
                    smokingStates.Remove(uid);
                UpdateActiveItemTrackers(player, player.GetActiveItem());
            }
            RenderSmokingUi(player);
        }

        private void TryConsumeSaucedButt(Item item, BasePlayer player)
        {
            if (!ready || !patchesReady || item == null || item.amount < 1 || player == null ||
                !player.IsConnected || player.IsDead() || player.IsSleeping() || player.IsWounded() ||
                player.IsRestrained || !player.CanInteract() || !CanPlayerAccessConsumeItem(player, item))
                return;

            double now = Time.realtimeSinceStartupAsDouble;
            float cdSec = Mathf.Max(0f, config.Settings.ButtCooldownSeconds);
            if (cdSec > 0f && buttCooldowns.TryGetValue(player.userID, out double until) && now < until)
            {
                Notice(player, L(player, "notice.butt_cooldown", Math.Ceiling(until - now).ToString("0", DisplayCulture(player))));
                return;
            }
            if (cdSec > 0f)
                buttCooldowns[player.userID] = now + cdSec;

            item.UseItem(1);
            Effect.server.Run("assets/bundled/prefabs/fx/gestures/eat_generic.prefab", player.transform.position + Vector3.up * 1.4f);

            float wKetchup = Mathf.Max(0f, config.Settings.ButtKetchupWeight);
            float wChili = Mathf.Max(0f, config.Settings.ButtChiliWeight);
            float wWasabi = Mathf.Max(0f, config.Settings.ButtWasabiWeight);
            float total = wKetchup + wChili + wWasabi;
            float roll = total > 0f ? UnityEngine.Random.Range(0f, total) : 0f;
            var num = DisplayCulture(player);

            if (roll < wKetchup || total <= 0f)
            {
                float cal = Mathf.Max(0f, config.Settings.ButtKetchupCalories);
                float red = Mathf.Max(0f, config.Settings.ButtKetchupDizzyReduceSeconds);
                if (cal > 0f) player.metabolism?.calories?.Add(cal);
                ReduceSmokingDizziness(player, red, clearAll: false);
                Notice(player, L(player, "notice.butt_ketchup", cal.ToString("0", num), red.ToString("0.#", num)));
            }
            else if (roll < wKetchup + wChili)
            {
                float cal = Mathf.Max(0f, config.Settings.ButtChiliCalories);
                float red = Mathf.Max(0f, config.Settings.ButtChiliDizzyReduceSeconds);
                if (cal > 0f) player.metabolism?.calories?.Add(cal);
                if (player.metabolism != null)
                {
                    if (player.metabolism.wetness != null) player.metabolism.wetness.value = 0f;
                    if (player.metabolism.temperature != null && player.metabolism.temperature.value < 25f)
                        player.metabolism.temperature.value = 25f;
                }
                ReduceSmokingDizziness(player, red, clearAll: false);
                Notice(player, L(player, "notice.butt_chili", cal.ToString("0", num), red.ToString("0.#", num)));
            }
            else
            {
                float hydCost = Mathf.Max(0f, config.Settings.ButtWasabiHydrationCost);
                if (hydCost > 0f && player.metabolism?.hydration != null)
                    player.metabolism.hydration.value = Mathf.Max(0f, player.metabolism.hydration.value - hydCost);
                ReduceSmokingDizziness(player, 0f, clearAll: true);
                Notice(player, L(player, "notice.butt_wasabi", hydCost.ToString("0", num)));
            }

            player.metabolism?.SendChangesToClient();
        }

        private void TickSmoking()
        {
            if (!ready || !patchesReady) return;
            if (smokingStates.Count == 0 && smokingWatchers.Count == 0 && smokingUiKeys.Count == 0) return;

            double now = Time.realtimeSinceStartupAsDouble;
            foreach (ulong uid in smokingStates.Keys.ToArray())
            {
                var st = smokingStates[uid];
                if (now >= st.DizzyUntil && dizzyPlayers.Remove(uid))
                {
                    var bp = BasePlayer.FindByID(uid);
                    if (bp != null) UpdateActiveItemTrackers(bp, bp.GetActiveItem());
                }
                if (now >= st.CooldownUntil && now >= st.DizzyUntil)
                    smokingStates.Remove(uid);
            }

            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected) continue;
                if (smokingWatchers.Contains(player.userID) || smokingStates.ContainsKey(player.userID) || smokingUiKeys.ContainsKey(player.userID))
                    RenderSmokingUi(player);
            }
        }

        private void ShowSmokingDizziness(BasePlayer player)
        {
            if (smokingDizzyShown.Contains(player.userID)) return;
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.23 0.17 0.07 0.38", Sprite = "assets/content/ui/ui.background.tile.psd", BlocksRaycast = false },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = false,
                KeyboardEnabled = false
            }, "Overlay", SmokingDizzyUi);
            ui.Add(new CuiPanel { Image = { Color = "0.05 0.025 0.01 0.5", BlocksRaycast = false }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0.12" } }, SmokingDizzyUi);
            ui.Add(new CuiPanel { Image = { Color = "0.05 0.025 0.01 0.5", BlocksRaycast = false }, RectTransform = { AnchorMin = "0 0.88", AnchorMax = "1 1" } }, SmokingDizzyUi);
            if (CuiHelper.AddUi(player, ui))
                smokingDizzyShown.Add(player.userID);
        }

        private void RenderSmokingUi(BasePlayer player)
        {
            if (!ready || !patchesReady || player == null || !player.IsConnected || player.IsDead() || player.IsSleeping())
            {
                DestroySmokingUi(player);
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            smokingStates.TryGetValue(player.userID, out var st);
            int cd = st != null ? Math.Max(0, (int)Math.Ceiling(st.CooldownUntil - now)) : 0;
            int dizzy = st != null ? Math.Max(0, (int)Math.Ceiling(st.DizzyUntil - now)) : 0;

            Item active = player.GetActiveItem();
            ItemDef def = ResolveItemDef(active);
            SmokingProfileDef prof = (def != null && def.IsCustom && smokingByItemId.TryGetValue(def.ItemId, out var sp)) ? sp : null;

            if (prof == null && cd <= 0 && dizzy <= 0)
            {
                DestroySmokingUi(player);
                return;
            }

            int activePuffs = prof != null ? SmokingPuffsLeft(active, prof) : 0;
            bool wholeReady = prof != null && activePuffs >= Math.Max(1, config.Settings.WholeInhaleMinPuffs) && FindHotbarWholeInhale(player) != null;
            string text = prof == null
                ? ""
                : L(player, wholeReady ? "smoke.hud_whole" : "smoke.hud", ItemDisplayName(player, def.ItemId), activePuffs, prof.PuffsPerItem);
            if (cd > 0) text += (text.Length > 0 ? "\n" : "") + L(player, "smoke.cd", cd);
            if (dizzy > 0) text += L(player, "smoke.dizzy", dizzy);

            string key = text + ":" + (dizzy > 0);
            if (smokingUiKeys.TryGetValue(player.userID, out string prior) && prior == key) return;

            if (dizzy <= 0)
            {
                if (smokingDizzyShown.Remove(player.userID))
                    CuiHelper.DestroyUi(player, SmokingDizzyUi);
            }
            else
            {
                ShowSmokingDizziness(player);
            }

            if (smokingUiKeys.Remove(player.userID))
                CuiHelper.DestroyUi(player, SmokingStatusUi);

            if (text.Length > 0)
            {
                var ui = new CuiElementContainer();
                ui.Add(new CuiPanel
                {
                    Image = { Color = UiLine, BlocksRaycast = false },
                    RectTransform = { AnchorMin = "0.5 0.20", AnchorMax = "0.5 0.20", OffsetMin = "-220 0", OffsetMax = "220 44" },
                    CursorEnabled = false,
                    KeyboardEnabled = false
                }, "Overlay", SmokingStatusUi);
                string body = SmokingStatusUi + ".Body";
                ui.Add(new CuiPanel
                {
                    Image = { Color = UiHeader, BlocksRaycast = false },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
                }, SmokingStatusUi, body);
                ui.Add(new CuiPanel
                {
                    Image = { Color = dizzy > 0 ? UiRed : UiGoldBar, BlocksRaycast = false },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
                }, body);
                ui.Add(new CuiLabel
                {
                    Text = { Text = text, Align = TextAnchor.MiddleCenter, FontSize = 13, Color = dizzy > 0 ? UiRedText : UiGoldText },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "8 0", OffsetMax = "-8 0" }
                }, body);
                if (!CuiHelper.AddUi(player, ui)) return;
            }
            smokingUiKeys[player.userID] = key;
        }

        private void DestroySmokingUi(BasePlayer player, bool force = false)
        {
            if (player == null) return;
            bool hadStatus = smokingUiKeys.Remove(player.userID);
            bool hadDizzy = smokingDizzyShown.Remove(player.userID);
            if (force || hadStatus) CuiHelper.DestroyUi(player, SmokingStatusUi);
            if (force || hadDizzy) CuiHelper.DestroyUi(player, SmokingDizzyUi);
        }

        #endregion

        #region Respawn Pills ("亚硝酸钠" & "碎玻璃")

        private readonly Dictionary<ulong, HitInfo> pendingRespawnHits = new Dictionary<ulong, HitInfo>();
        private readonly HashSet<ulong> respawnInProgress = new HashSet<ulong>();

        private void TryConsumeRespawn(Item item, BasePlayer player, RespawnProfileDef prof)
        {
            if (!ready || !patchesReady || item == null || item.amount < 1 || player == null ||
                !player.IsConnected || player.IsDead() || player.IsSleeping() || player.IsWounded() ||
                player.IsRestrained || !player.CanInteract() || !CanPlayerAccessConsumeItem(player, item) ||
                string.IsNullOrEmpty(player.respawnId))
                return;

            var consumable = item.info.GetComponent<ItemModConsume>();
            if (consumable == null || !consumable.CanDoAction(item, player)) return;

            if (state.PendingRespawns.ContainsKey(player.userID) || !respawnInProgress.Add(player.userID))
            {
                Notice(player, L(player, "notice.respawn_busy"));
                return;
            }

            string medicine = prof.ItemId;
            float? savedHp = null, savedCal = null, savedHyd = null;
            if (medicine == GlassItemId)
            {
                savedHp = player.health;
                savedCal = player.metabolism?.calories.value;
                savedHyd = player.metabolism?.hydration.value;
                if (!savedHp.HasValue || savedHp.Value <= 0f || !savedCal.HasValue || !savedHyd.HasValue)
                {
                    respawnInProgress.Remove(player.userID);
                    return;
                }
            }

            try
            {
                // Deduct 1 pill BEFORE player.Die so RestoreUponDeath cannot snapshot/refund it.
                // Detach from container immediately because Item.Remove() only queues end-of-frame DoRemove(),
                // otherwise RestoreUponDeath snapshots the amount=0 ghost item and restores Mathf.Max(1, 0) = 1.
                ItemContainer origin = item.parent;
                int originSlot = item.position;
                item.ReduceItemOwnership(1);
                item.amount -= 1;
                if (item.amount <= 0)
                {
                    item.amount = 0;
                    item.RemoveFromContainer();
                    item.Remove();
                }
                else
                {
                    item.MarkDirty();
                }

                var pending = new PendingRespawn
                {
                    ItemId = medicine,
                    LifeId = player.respawnId,
                    SavedHealth = savedHp,
                    SavedCalories = savedCal,
                    SavedHydration = savedHyd
                };
                state.PendingRespawns[player.userID] = pending;
                stateDirty = true;

                HitInfo suicideHit = new HitInfo(player, player, Rust.DamageType.Suicide, 1f);
                pendingRespawnHits[player.userID] = suicideHit;
                Notice(player, Msg(player, prof.UseMessageKey));

                try { player.Die(suicideHit); }
                catch (Exception ex) { PrintWarning("重生药触发死亡异常：" + ex.Message); }
                finally { pendingRespawnHits.Remove(player.userID); }

                if (!player.IsDead())
                {
                    // Death was blocked by another plugin — return 1 pill cleanly (or queue for refund).
                    state.PendingRespawns.Remove(player.userID);
                    Item refund = CreateCustomItem(medicine, 1);
                    ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                    int refundItemId = refund?.info?.itemid ?? 0;
                    string refundName = ItemDisplayName(player, medicine);
                    bool returned = refund != null &&
                        ((origin != null && refund.MoveToContainer(origin, originSlot)) ||
                         MoveRewardToContainer(refund, player.inventory.containerMain, player) ||
                         MoveRewardToContainer(refund, player.inventory.containerBelt, player) ||
                         (wearBackpack != null && MoveRewardToContainer(refund, wearBackpack, player)));
                    if (returned)
                    {
                        if (refundItemId != 0 && player.IsConnected)
                            player.Command("note.inv", refundItemId, 1, refundName, (int)BaseEntity.GiveItemReason.PickedUp);
                    }
                    else
                    {
                        refund?.Remove();
                        state.PendingRespawnRefunds[player.userID] = medicine;
                    }
                    stateDirty = true;
                    Notice(player, L(player, "notice.respawn_blocked"));
                }
            }
            finally
            {
                pendingRespawnHits.Remove(player.userID);
                respawnInProgress.Remove(player.userID);
            }
        }

        private void ConfirmRespawnDeath(BasePlayer player, HitInfo info)
        {
            if (player == null) return;
            // If player died from something other than our respawn pill, clear stale pending record
            if (state.PendingRespawns.TryGetValue(player.userID, out var pending))
            {
                if (pendingRespawnHits.TryGetValue(player.userID, out var expected) && ReferenceEquals(expected, info))
                    return;
                if (player.respawnId != pending.LifeId)
                {
                    state.PendingRespawns.Remove(player.userID);
                    stateDirty = true;
                }
            }
        }

        // Reserved hook for future XP plugin
        [HookMethod("IsZaoDrugDeathExperienceExempt")]
        private bool IsZaoDrugDeathExperienceExempt(BasePlayer player, HitInfo info)
        {
            return GetZaoRespawnDeathDrugId(player, info) == SodiumItemId;
        }

        // Read-only hook for death flavor / analytics plugins to identify ZaoPills respawn deaths
        [HookMethod("GetZaoRespawnDeathDrugId")]
        private string GetZaoRespawnDeathDrugId(BasePlayer player, HitInfo info)
        {
            if (!ready || player == null || info == null) return null;
            if (!pendingRespawnHits.TryGetValue(player.userID, out var expected) || !ReferenceEquals(expected, info))
                return null;
            if (state.PendingRespawns.TryGetValue(player.userID, out var pending) && pending.LifeId == player.respawnId)
                return pending.ItemId;
            return null;
        }

        private void ApplyPendingRespawnRestore(BasePlayer player)
        {
            if (!ready || player == null || player.IsDead() || !state.PendingRespawns.TryGetValue(player.userID, out var pending))
                return;
            if (string.IsNullOrEmpty(player.respawnId) || player.respawnId == pending.LifeId)
                return;

            state.PendingRespawns.Remove(player.userID);
            stateDirty = true;

            if (pending.ItemId == GlassItemId && pending.SavedHealth.HasValue && pending.SavedCalories.HasValue && pending.SavedHydration.HasValue)
            {
                AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
                float maxHp = player.MaxHealth();
                if (maxHp > 0f && !float.IsNaN(maxHp) && !float.IsInfinity(maxHp))
                    player.health = Math.Min(pending.SavedHealth.Value, maxHp);
                player.metabolism.calories.value = Math.Min(pending.SavedCalories.Value, player.metabolism.calories.max);
                player.metabolism.hydration.value = Math.Min(pending.SavedHydration.Value, player.metabolism.hydration.max);
            }
            else
            {
                player.metabolism.calories.value = player.metabolism.calories.max;
                player.metabolism.hydration.value = player.metabolism.hydration.max;
            }

            player.metabolism.MarkNeedsFullSnapshot();
            player.SendNetworkUpdate();
            if (respawnByItemId.TryGetValue(pending.ItemId, out var prof))
                Notice(player, Msg(player, prof.RespawnMessageKey));
        }

        private void HandleRespawnOnConnect(BasePlayer player)
        {
            if (player == null) return;
            if (state.PendingRespawns.TryGetValue(player.userID, out var pending) &&
                (!player.IsDead() || player.respawnId != pending.LifeId))
            {
                state.PendingRespawns.Remove(player.userID);
                stateDirty = true;
            }
            TryDeliverPendingRespawnRefund(player);
        }

        private void TryDeliverPendingRespawnRefund(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsDead() || player.inventory == null) return;
            if (!state.PendingRespawnRefunds.TryGetValue(player.userID, out string itemId)) return;
            Item refund = CreateCustomItem(itemId, 1);
            if (refund == null) return;
            if (MoveRewardToContainer(refund, player.inventory.containerMain, player) ||
                MoveRewardToContainer(refund, player.inventory.containerBelt, player))
            {
                state.PendingRespawnRefunds.Remove(player.userID);
                stateDirty = true;
                Notice(player, L(player, "notice.respawn_refunded"));
            }
            else
            {
                refund.Remove();
            }
        }

        #endregion

        #region Harvesting, Material Sources & Live Organ Extraction

        private readonly struct OrganKey : IEquatable<OrganKey>
        {
            public readonly ulong PlayerId;
            public readonly ulong EntityId;

            public OrganKey(ulong playerId, ulong entityId)
            {
                PlayerId = playerId;
                EntityId = entityId;
            }

            public bool Equals(OrganKey other) => PlayerId == other.PlayerId && EntityId == other.EntityId;
            public override bool Equals(object obj) => obj is OrganKey other && Equals(other);
            public override int GetHashCode()
            {
                unchecked { return (PlayerId.GetHashCode() * 397) ^ EntityId.GetHashCode(); }
            }
        }

        private sealed class OrganProgress
        {
            public int Hits;
            public float LastHit;
            public BasePlayer Player;
            public BaseCombatEntity Target;
        }

        private sealed class FishSwapState
        {
            public Item Fish;
            public BasePlayer Player;
            public MaterialSourceDef Rule;
            public int Before;
        }

        private readonly Dictionary<ulong, HashSet<string>> oreNodeStages = new Dictionary<ulong, HashSet<string>>();
        private readonly Dictionary<OrganKey, OrganProgress> organProgress = new Dictionary<OrganKey, OrganProgress>();
        private readonly Dictionary<ulong, HashSet<ulong>> organPlayersByEntity = new Dictionary<ulong, HashSet<ulong>>();
        private readonly Dictionary<ulong, HashSet<ulong>> organEntitiesByPlayer = new Dictionary<ulong, HashSet<ulong>>();
        private readonly List<OrganKey> staleOrganKeysBuffer = new List<OrganKey>();
        private readonly Dictionary<ulong, int> lastCatClawOrganHitFrame = new Dictionary<ulong, int>();
        private readonly HashSet<ulong> settledCollectibles = new HashSet<ulong>();
        private readonly HashSet<ulong> settledUnties = new HashSet<ulong>();
        private readonly HashSet<ulong> settledPickups = new HashSet<ulong>();
        private readonly HashSet<ulong> settledOrganEntities = new HashSet<ulong>();
        private readonly HashSet<ulong> pendingLootCrates = new HashSet<ulong>();
        private bool applyingCatClawWear;
        private readonly Dictionary<ulong, float> organBlockNoticeUntil = new Dictionary<ulong, float>();

        private bool IsNaturalEntity(BaseEntity entity)
        {
            if (entity == null || entity.OwnerID != 0) return false;
            var spawn = entity.GetComponent<Spawnable>();
            if (spawn != null && spawn.Population != null) return true;
            var point = entity.GetComponent<SpawnPointInstance>();
            return point != null && SpawnPointUserField != null && SpawnPointUserField.GetValue(point) != null;
        }

        private static List<MonumentInfo> GetMapMonuments()
        {
            return TerrainMeta.Path != null
                ? TerrainPathMonumentsField?.GetValue(TerrainMeta.Path) as List<MonumentInfo>
                : null;
        }

        private bool IsNaturalMonumentEntity(BaseEntity entity)
        {
            var monuments = GetMapMonuments();
            if (entity == null || entity.OwnerID != 0 || monuments == null) return false;
            var spInst = entity.GetComponent<SpawnPointInstance>();
            if (spInst == null || SpawnPointUserField == null || SpawnPointBaseField == null || SpawnPointEntityField == null)
                return false;
            var group = SpawnPointUserField.GetValue(spInst) as SpawnGroup;
            var point = SpawnPointBaseField.GetValue(spInst) as BaseSpawnPoint;
            if (group == null || point == null || group.temporary ||
                !ReferenceEquals(SpawnPointEntityField.GetValue(spInst), entity) ||
                !group.SpawnInstances.Contains(spInst) || !point.transform.IsChildOf(group.transform))
                return false;

            if (group.prefabs == null || !group.prefabs.Any(e => e.prefab != null && string.Equals(e.prefab.resourcePath, entity.PrefabName, StringComparison.OrdinalIgnoreCase)))
                return false;

            var handler = SingletonComponent<SpawnHandler>.Instance;
            if (handler != null && SpawnHandlerGroupsField != null && SpawnHandlerGroupsField.GetValue(handler) is IEnumerable registered)
            {
                bool foundGroup = false;
                foreach (var candidate in registered)
                {
                    if (ReferenceEquals(candidate, group)) { foundGroup = true; break; }
                }
                if (!foundGroup) return false;
            }

            for (int i = 0; i < monuments.Count; i++)
            {
                var monument = monuments[i];
                if (monument != null && group.transform.IsChildOf(monument.transform))
                    return true;
            }
            return IsChildOfAnyTerrainList(group.transform, TerrainPathDungeonBaseLinksField)
                || IsChildOfAnyTerrainList(group.transform, TerrainPathDungeonBaseEntrancesField)
                || IsChildOfAnyTerrainList(group.transform, TerrainPathDungeonGridCellsField);
        }

        private static bool IsChildOfAnyTerrainList(Transform child, FieldInfo listField)
        {
            if (child == null || TerrainMeta.Path == null || listField == null) return false;
            if (!(listField.GetValue(TerrainMeta.Path) is IList list)) return false;
            for (int i = 0; i < list.Count; i++)
            {
                var comp = list[i] as Component;
                if (comp != null && child.IsChildOf(comp.transform))
                    return true;
            }
            return false;
        }

        private bool MatchesLootLocation(LootContainer container, string locationKind)
        {
            if (locationKind == "any") return true;
            if (locationKind != "road") return false;
            var monuments = GetMapMonuments();
            if (container.SpawnType != LootContainer.spawnType.ROADSIDE || monuments == null)
                return false;
            for (int i = 0; i < monuments.Count; i++)
            {
                var monument = monuments[i];
                if (monument != null && monument.Bounds.Contains(monument.transform.InverseTransformPoint(container.transform.position)))
                    return false;
            }
            return true;
        }

        private static string ResolveBiomeName(Vector3 pos)
        {
            if (TerrainMeta.BiomeMap == null) return "";
            var biome = (TerrainBiome.Enum)TerrainMeta.BiomeMap.GetBiomeMaxType(pos);
            switch (biome)
            {
                case TerrainBiome.Enum.Arid: return "desert";
                case TerrainBiome.Enum.Arctic: return "snow";
                case TerrainBiome.Enum.Temperate:
                case TerrainBiome.Enum.Tundra: return "green";
                case TerrainBiome.Enum.Jungle: return "jungle";
                default: return "";
            }
        }

        private void GrantSourceRule(BasePlayer player, MaterialSourceDef rule)
        {
            if (player == null || player.IsNpc || !player.IsConnected || rule == null) return;
            if (rule.Chance <= 0f || (rule.Chance < 1f && UnityEngine.Random.value >= rule.Chance)) return;
            GiveReward(player, rule.ItemId, rule.Amount);
        }

        // 1. Planted Crops (OnEntityBuilt + OnGrowableGathered — compatible with PlantLink!)
        private void OnEntityBuilt(Planner plan, GameObject go)
        {
            if (!ready || go == null) return;
            var plant = go.ToBaseEntity() as GrowableEntity;
            if (plant?.net == null) return;
            BasePlayer owner = plan?.GetOwnerPlayer();
            if (owner != null && owner.IsNpc) return;
            if (owner == null && !plant.OwnerID.IsSteamId()) return;
            if (state.CultivatedPlants.Add(plant.net.ID.Value))
                stateDirty = true;
        }

        private void OnGrowableGathered(GrowableEntity plant, Item item, BasePlayer player)
        {
            if (!ready || plant?.net == null || player == null || player.IsNpc || !player.IsConnected) return;
            if (plant.Properties?.pickupItem == null) return;
            if (!cropBiomesById.TryGetValue(plant.Properties.pickupItem.shortname, out var crop)) return;
            ulong plantId = plant.net.ID.Value;
            if (state.SettledPlants.Contains(plantId)) return;
            if (!CanUseEntity(player, plant)) return;

            int grade = 1;
            int qty = config.Settings.PlantBaseAmount;
            if (state.CultivatedPlants.Contains(plantId))
            {
                if (plant.Genes == null)
                {
                    Notice(player, L(player, "notice.plant_no_genes"));
                    return;
                }
                int hCount = plant.Genes.GetGeneTypeCount(GrowableGenetics.GeneType.Hardiness);
                if (hCount < 0 || hCount > 6) return;
                qty += hCount * config.Settings.PlantHGeneBonus;
                grade = crop.GradeForBiome(ResolveBiomeName(plant.transform.position));
            }
            else if (!IsNaturalEntity(plant))
            {
                Notice(player, L(player, "notice.plant_untracked"));
                return;
            }

            state.SettledPlants.Add(plantId);
            stateDirty = true;
            GiveReward(player, "plant_base.q" + grade, qty);
        }

        // 2. Ground Ore Pickups & Wild Plants (native OnCollectiblePickup)
        private object OnCollectiblePickup(CollectibleEntity entity, BasePlayer player)
        {
            if (!ready || entity?.net == null || player == null || player.IsNpc || !player.IsConnected) return null;
            if (!IsNaturalEntity(entity) || entity.itemList == null || entity.itemList.Length == 0) return null;
            ulong id = entity.net.ID.Value;
            if (settledCollectibles.Contains(id)) return null;

            bool hasOreRule = groundCollectRules.TryGetValue(entity.PrefabName, out var rules) && rules.Count > 0;
            bool isWildPlant = WildPlantCrops.TryGetValue(entity.PrefabName, out string cropId) && cropBiomesById.ContainsKey(cropId);
            if (!hasOreRule && !isWildPlant) return null;
            if (!CanUseEntity(player, entity)) return null;

            string prefab = entity.PrefabName;
            NextTick(() =>
            {
                if (!ready || player == null || !player.IsConnected || player.IsNpc) return;
                // Confirm the native pickup actually succeeded (not cancelled by another plugin)
                if (entity != null && !entity.IsDestroyed && entity.itemList != null) return;
                if (!settledCollectibles.Add(id)) return;

                if (hasOreRule)
                {
                    for (int i = 0; i < rules.Count; i++)
                        GrantSourceRule(player, rules[i]);
                }
                if (isWildPlant)
                {
                    GiveReward(player, "plant_base.q1", config.Settings.PlantBaseAmount);
                }
            });
            return null;
        }

        // 3. Ore Stages & Corpse Harvest (native OnDispenserGathered / OnDispenserBonusReceived)
        private void OnDispenserGathered(ResourceDispenser dispenser, BasePlayer player, Item item)
        {
            HandleDispenserYield(dispenser, player, item);
        }

        private void OnDispenserBonusReceived(ResourceDispenser dispenser, BasePlayer player, Item item)
        {
            HandleDispenserYield(dispenser, player, item);
            HandleOvertimeNodeFinished(dispenser, player);
        }

        private void HandleDispenserYield(ResourceDispenser dispenser, BasePlayer player, Item item)
        {
            if (!ready || dispenser == null || player == null || player.IsNpc || !player.IsConnected || item == null || item.amount <= 0)
                return;
            if (IsCustomItem(item)) return;
            BaseEntity entity = dispenser.GetComponent<BaseEntity>();
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            if (dispenser.gatherType == ResourceDispenser.GatherType.Ore)
            {
                if (!IsNaturalEntity(entity) || !nodeStageRules.TryGetValue(entity.PrefabName, out var rules) || rules.Count == 0)
                    return;
                if (!CanHarvestEntity(player, entity)) return;

                float progress = 1f - dispenser.fractionRemaining;
                if (!oreNodeStages.TryGetValue(id, out var awarded))
                {
                    awarded = new HashSet<string>(StringComparer.Ordinal);
                    oreNodeStages[id] = awarded;
                }
                for (int i = 0; i < rules.Count; i++)
                {
                    var rule = rules[i];
                    if (rule.ProgressThreshold.HasValue && progress + 0.0001f >= rule.ProgressThreshold.Value && awarded.Add(rule.RuleId))
                        GrantSourceRule(player, rule);
                }
            }
            else if (dispenser.gatherType == ResourceDispenser.GatherType.Flesh)
            {
                if (state.SettledCorpses.Contains(id)) return;
                state.CorpseSources.TryGetValue(id, out var source);
                if (source != null && !IsOwnerOrTeammate(player, source.Owner)) return;
                if (!CanUseEntity(player, entity)) return;

                string prefab = entity.PrefabName;
                if (!corpseHarvestRules.TryGetValue(prefab, out var rules) || rules.Count == 0)
                {
                    if (source == null || string.IsNullOrEmpty(source.Prefab) ||
                        !corpseHarvestRules.TryGetValue(source.Prefab, out rules) || rules.Count == 0)
                        return;
                }

                for (int i = 0; i < rules.Count; i++)
                {
                    var rule = rules[i];
                    if (rule.AdultOnly && (source == null || !source.Adult)) continue;
                    state.SettledCorpses.Add(id);
                    stateDirty = true;
                    GrantSourceRule(player, rule);
                    break;
                }
            }
        }

        private void RecordCorpseSource(BaseCorpse corpse)
        {
            if (corpse?.net == null || corpse.parentEnt == null) return;
            string sourcePrefab = corpse.parentEnt.PrefabName;
            if ((string.IsNullOrEmpty(sourcePrefab) || !corpseHarvestRules.ContainsKey(sourcePrefab)) &&
                (string.IsNullOrEmpty(corpse.PrefabName) || !corpseHarvestRules.ContainsKey(corpse.PrefabName)))
                return;
            ulong id = corpse.net.ID.Value;
            if (state.CorpseSources.ContainsKey(id)) return;
            bool adult = !(corpse.parentEnt is Rust.Ai.Gen2.LivestockAnimal animal) || animal.IsAdult();
            state.CorpseSources[id] = new CorpseSource
            {
                Prefab = sourcePrefab,
                Adult = adult,
                Owner = corpse.parentEnt.OwnerID
            };
            stateDirty = true;
        }

        private void RecoverExistingCorpses()
        {
            foreach (var entity in BaseNetworkable.serverEntities)
            {
                if (entity is BaseCorpse corpse && corpse.parentEnt != null)
                    RecordCorpseSource(corpse);
            }
        }

        // 4. Fish Gutting (ItemModSwap.DoAction)
        private static void Patch_FishSwap_Prefix(Item item, BasePlayer player, out FishSwapState __state)
        {
            __state = null;
            var p = instance;
            if (p == null || !p.ready || item?.info == null || player == null || player.IsNpc || !player.IsConnected ||
                item.skin != 0 || item.GetOwnerPlayer() != player)
                return;
            if (p.fishGutRules.TryGetValue(item.info.shortname, out var rule))
                __state = new FishSwapState { Fish = item, Player = player, Rule = rule, Before = item.amount };
        }

        private static void Patch_FishSwap_Postfix(FishSwapState __state, bool __runOriginal)
        {
            var p = instance;
            if (!__runOriginal || p == null || __state == null) return;
            int consumed = __state.Before - Math.Max(0, __state.Fish.amount);
            if (consumed <= 0) return;
            int awarded = 0;
            float chance = __state.Rule.Chance;
            if (chance >= 1f) awarded = consumed;
            else if (chance > 0f)
            {
                for (int i = 0; i < consumed; i++)
                    if (UnityEngine.Random.value < chance) awarded++;
            }
            if (awarded > 0)
                p.GiveReward(__state.Player, __state.Rule.ItemId, checked(awarded * __state.Rule.Amount));
        }

        // 5. Underwater Crates (native Carbon hook OnFreeableContainerReleased!)
        private void OnFreeableContainerReleased(FreeableLootContainer container, BasePlayer player)
        {
            if (!ready || container?.net == null || player == null || player.IsNpc || !player.IsConnected) return;
            if (!IsNaturalEntity(container) || !CanUseEntity(player, container)) return;
            if (!underwaterUntieRules.TryGetValue(container.PrefabName, out var rules) || rules.Count == 0) return;
            if (!settledUnties.Add(container.net.ID.Value)) return;
            for (int i = 0; i < rules.Count; i++)
                GrantSourceRule(player, rules[i]);
        }

        // 6. Cat Claw Live Organ Extraction (includes ZAO-TD-001 EventCore Boss exclusion!)
        private OrganTargetDef GetOrganTargetRule(BaseCombatEntity target)
        {
            if (target == null || target.IsDestroyed || target.IsDead()) return null;
            if (target is BasePlayer bp && !bp.IsNpc) return null;
            if (!organTargetsByPrefab.TryGetValue(target.PrefabName, out var rule)) return null;
            // ZAO-TD-001: exclude event bosses/NPCs managed by EventCore
            if (EventCore != null && EventCore.IsLoaded && EventCore.Call("IsEventEntity", target) is bool isEvent && isEvent)
                return null;
            return rule;
        }

        private void SendThrottledOrganNotice(BasePlayer player, string langKey)
        {
            if (player == null || !player.IsConnected) return;
            float now = Time.realtimeSinceStartup;
            if (organBlockNoticeUntil.TryGetValue(player.userID, out float until) && now < until) return;
            organBlockNoticeUntil[player.userID] = now + 2.5f;
            Notice(player, L(player, langKey));
        }

        private static void Patch_MeleeAttackStats_Postfix(BaseMelee __instance, HitInfo info)
        {
            var p = instance;
            if (p == null || !p.ready || !p.patchesReady || p.catClawHolders.Count == 0 || info?.InitiatorPlayer == null) return;
            BasePlayer attacker = info.InitiatorPlayer;
            if (!p.catClawHolders.Contains(attacker.userID)) return;
            if (attacker.IsNpc || !attacker.IsConnected || attacker.IsDead() || attacker.IsWounded()) return;
            Item tool = __instance?.GetItem();
            if (tool == null || attacker.GetActiveItem() != tool || !p.MatchesItem(tool, CatClawItemId)) return;
            if (tool.condition < p.config.Settings.ToolHitConditionCost) return;
            var target = info.HitEntity as BaseCombatEntity;
            if (p.GetOrganTargetRule(target) != null)
            {
                info.damageTypes.Clear();
                // Rust.Ai.Gen2.Sheep.OnAttacked early-returns when damageTypes.Total() <= 0f,
                // skipping BaseCombatEntity.Hurt and OnEntityTakeDamage; keep a tiny epsilon
                // so the hit reaches OnEntityTakeDamage, where ZaoPills zeroes it back to 0.
                if (target is Rust.Ai.Gen2.Sheep)
                    info.damageTypes.Set(Rust.DamageType.Slash, 0.0001f);
                info.CanGather = false;
            }
        }

        private static bool Patch_SheepWouldShear_Prefix(HitInfo info, ref bool __result)
        {
            var p = instance;
            if (p == null || !p.ready || p.catClawHolders.Count == 0 || info?.InitiatorPlayer == null) return true;
            if (!p.catClawHolders.Contains(info.InitiatorPlayer.userID)) return true;
            if (info.Weapon is BaseMelee melee && p.MatchesItem(melee.GetItem(), CatClawItemId))
            {
                __result = false;
                return false;
            }
            return true;
        }

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo hit)
        {
            if (entity == null || hit == null || !ready || !patchesReady) return null;

            // Heart Rescue Pill: 5s post-trigger invulnerability (O(1) fast exit when inactive)
            if (heartRescueInvulnUntil.Count > 0 && entity is BasePlayer hrVictim && IsHeartRescueInvulnerable(hrVictim.userID))
            {
                bool isSuicide = (hit.damageTypes != null && hit.damageTypes.Has(Rust.DamageType.Suicide)) ||
                    respawnInProgress.Contains(hrVictim.userID) || state.PendingRespawns.ContainsKey(hrVictim.userID);
                if (!isSuicide)
                {
                    hit.damageTypes?.ScaleAll(0f);
                    return true;
                }
            }

            // Real player victim effects (NPC scientists/dwellers bypass this branch)
            if (entity is BasePlayer victim && !victim.IsNpc)
            {
                if (freeBreathingPlayers.Count > 0 && freeBreathingPlayers.Contains(victim.userID) &&
                    hit.damageTypes != null && hit.damageTypes.Has(Rust.DamageType.Drowned))
                {
                    hit.damageTypes.Scale(Rust.DamageType.Drowned, 0f);
                }

                // Prozac (mood_calm): negate ambient environmental hazards & status damage types
                // (keep Initiator != null fire/heat attacks like AnimalBoss flame skills intact so Asbestos inserts matter!)
                if (moodCalmPlayers.Count > 0 && moodCalmPlayers.TryGetValue(victim.userID, out int calmTier) &&
                    calmTier > 0 && hit.damageTypes != null)
                {
                    bool hadDamage = hit.damageTypes.Total() > 0f;
                    if (hit.Initiator == null)
                    {
                        hit.damageTypes.Scale(Rust.DamageType.Cold, 0f);
                        hit.damageTypes.Scale(Rust.DamageType.ColdExposure, 0f);
                        hit.damageTypes.Scale(Rust.DamageType.Heat, 0f);
                    }
                    if (calmTier >= 2)
                        hit.damageTypes.Scale(Rust.DamageType.Bleeding, 0f);
                    if (calmTier >= 3)
                    {
                        hit.damageTypes.Scale(Rust.DamageType.Radiation, 0f);
                        hit.damageTypes.Scale(Rust.DamageType.RadiationExposure, 0f);
                    }
                    if (calmTier >= 4)
                        hit.damageTypes.Scale(Rust.DamageType.Poison, 0f);
                    if (hadDamage && hit.damageTypes.Total() <= 0f)
                        return true;
                }

                // Overtime Brew (night): immune to ambient freezing cold
                if (overtimePlayers.Count > 0 && overtimePlayers.Contains(victim.userID) &&
                    hit.Initiator == null && hit.damageTypes != null && IsServerNight())
                {
                    bool hadDamage = hit.damageTypes.Total() > 0f;
                    hit.damageTypes.Scale(Rust.DamageType.Cold, 0f);
                    hit.damageTypes.Scale(Rust.DamageType.ColdExposure, 0f);
                    if (hadDamage && hit.damageTypes.Total() <= 0f)
                        return true;
                }

                // Half-Step Smile (stand-still combat damage reduction, reduced while moving/mounted)
                if (halfStepPlayers.Count > 0)
                    ApplyHalfStepDamageReduction(victim, hit);

                // Contextual one-shot starter blue pill hint on first real combat hit
                if (pendingCombatHintPlayers.Count > 0)
                    TrySendCombatBlueSampleHint(victim, hit);
                return null;
            }

            // Adrenaline combat lifesteal (O(1) fast exit when no player has active adrenaline)
            if (adrenalinePlayers.Count > 0)
                TryRecordAdrenalineHit(entity, hit);

            // Cat claw live organ harvest
            if (catClawHolders.Count == 0 || hit.InitiatorPlayer == null || !catClawHolders.Contains(hit.InitiatorPlayer.userID))
                return null;
            BasePlayer attacker = hit.InitiatorPlayer;
            if (attacker.IsNpc || !attacker.IsConnected || attacker.IsDead() || attacker.IsWounded()) return null;
            if (!(hit.Weapon is BaseMelee melee)) return null;
            Item tool = melee.GetItem();
            if (tool == null || attacker.GetActiveItem() != tool || !MatchesItem(tool, CatClawItemId)) return null;

            var rule = GetOrganTargetRule(entity);
            if (rule == null) return null;
            if (tool.condition < config.Settings.ToolHitConditionCost)
            {
                SendThrottledOrganNotice(attacker, "organ.low_durability");
                return null;
            }
            // Guarantee exact 0.0 damage (including the 0.0001f Sheep passthrough epsilon)
            hit.damageTypes?.Clear();
            if (rule.AdultOnly && (!(entity is Rust.Ai.Gen2.LivestockAnimal animal) || !animal.IsAdult()))
            {
                hit.DidHit = false;
                hit.DoHitEffects = false;
                SendThrottledOrganNotice(attacker, "organ.need_adult");
                return true;
            }

            ulong targetId = entity.net?.ID.Value ?? 0UL;
            if (targetId == 0UL || settledOrganEntities.Contains(targetId))
            {
                hit.DidHit = false;
                hit.DoHitEffects = false;
                return true;
            }
            var progressKey = new OrganKey(attacker.userID, targetId);
            if (!CanHarvestEntity(attacker, entity))
            {
                RemoveOrganProgress(attacker.userID, targetId);
                hit.DidHit = false;
                hit.DoHitEffects = false;
                SendThrottledOrganNotice(attacker, "organ.protected");
                return true;
            }

            // Suppress vanilla wear for this frame and charge exact configured tool cost
            lastCatClawOrganHitFrame[attacker.userID] = Time.frameCount;
            float now = Time.realtimeSinceStartup;
            if (!organProgress.TryGetValue(progressKey, out var prog) || now - prog.LastHit > config.Settings.OrganProgressSeconds)
            {
                prog = new OrganProgress { Player = attacker, Target = entity };
                SetOrganProgress(attacker.userID, targetId, prog);
            }
            prog.LastHit = now;
            prog.Hits++;

            applyingCatClawWear = true;
            try { tool.LoseCondition(config.Settings.ToolHitConditionCost); }
            finally { applyingCatClawWear = false; }

            string heartName = itemsById.ContainsKey(rule.HeartItemId) ? ItemDisplayName(attacker, rule.HeartItemId) : rule.HeartItemId;
            Notice(attacker, L(attacker, "organ.progress", heartName, prog.Hits, rule.RequiredHits));

            if (prog.Hits < rule.RequiredHits) return null;
            if (!settledOrganEntities.Add(targetId)) return true;
            ClearEntityOrganProgress(targetId);

            entity.Die(new HitInfo(attacker, entity, Rust.DamageType.Generic, 0f));
            GiveReward(attacker, rule.HeartItemId, 1);
            return true;
        }

        #region Heart Rescue Pill (Passive Lethal Interception & 5s Invulnerability)

        private bool IsHeartRescueInvulnerable(ulong userId)
        {
            if (heartRescueInvulnUntil.Count == 0 || !heartRescueInvulnUntil.TryGetValue(userId, out double until))
                return false;
            return Time.realtimeSinceStartupAsDouble < until;
        }

        private double GetHeartRescueInvulnRemaining(ulong userId, double now)
        {
            if (heartRescueInvulnUntil.Count == 0 || !heartRescueInvulnUntil.TryGetValue(userId, out double until))
                return 0d;
            return Math.Max(0d, until - now);
        }

        private double GetHeartRescueCooldownRemaining(ulong userId, double now)
        {
            if (heartRescueCooldownUntil.Count == 0 || !heartRescueCooldownUntil.TryGetValue(userId, out double until))
                return 0d;
            return Math.Max(0d, until - now);
        }

        private string FormatHeartRescueRowText(BasePlayer player, bool isInvuln, double remainingSeconds)
        {
            string title = L(player, isInvuln ? "heart_rescue.hud_invuln" : "heart_rescue.hud_cd");
            string summary = L(player, isInvuln ? "heart_rescue.row_invuln" : "heart_rescue.row_cd");
            return L(player, "ui.row_fmt", title, FormatDuration(player, remainingSeconds), summary);
        }

        private static bool Patch_PlayerDie_Prefix(BasePlayer __instance, HitInfo info)
        {
            var p = instance;
            return p == null || p.TryAllowLethal(__instance, info, fromWound: false);
        }

        private static bool Patch_PlayerWound_Prefix(BasePlayer __instance, HitInfo info)
        {
            var p = instance;
            return p == null || p.TryAllowLethal(__instance, info, fromWound: true);
        }

        // Returns true to allow normal Die/BecomeWounded; false to cancel it after Heart Rescue activates.
        private bool TryAllowLethal(BasePlayer player, HitInfo info, bool fromWound)
        {
            if (!ready || !patchesReady || heartRescueByItemId.Count == 0) return true;
            if (player == null || player.IsNpc || !player.IsConnected || !player.userID.IsSteamId() || player.IsDead())
                return true;

            ulong uid = player.userID;
            if ((info != null && info.damageTypes != null && info.damageTypes.Has(Rust.DamageType.Suicide)) ||
                respawnInProgress.Contains(uid) || state.PendingRespawns.ContainsKey(uid))
                return true;

            double now = Time.realtimeSinceStartupAsDouble;
            if (IsHeartRescueInvulnerable(uid))
            {
                if (player.health < 1f) player.SetHealth(1f);
                return false;
            }

            if (player.IsWounded() && heartRescueFailedWhileWounded.Contains(uid))
                return true;

            Item pillItem = FindBestHeartRescueItem(player, out HeartRescueProfileDef profile);
            if (pillItem == null || profile == null) return true;

            double cdRem = GetHeartRescueCooldownRemaining(uid, now);
            if (cdRem > 0d)
            {
                int frame = Time.frameCount;
                if (!heartRescueCooldownNotifiedFrame.TryGetValue(uid, out int lastFrame) || lastFrame != frame)
                {
                    heartRescueCooldownNotifiedFrame[uid] = frame;
                    Notice(player, L(player, "heart_rescue.cooldown", Math.Ceiling(cdRem).ToString("0", DisplayCulture(player))));
                }
                return true;
            }

            // Always consume 1 pill on trigger attempt (even if the roll fails)
            pillItem.UseItem(1);

            bool success = profile.TriggerChance >= 0.9999f || UnityEngine.Random.value <= profile.TriggerChance;
            if (!success)
            {
                if (fromWound) heartRescueFailedWhileWounded.Add(uid);
                string localName = ItemDisplayName(player, profile.ItemId);
                Notice(player, L(player, "heart_rescue.failed", localName));
                if (config.Settings.HeartRescueBroadcastFailure)
                {
                    for (int i = 0; i < BasePlayer.activePlayerList.Count; i++)
                    {
                        BasePlayer viewer = BasePlayer.activePlayerList[i];
                        if (viewer == null || !viewer.IsConnected) continue;
                        viewer.ChatMessage(L(viewer, "heart_rescue.failed_broadcast", player.displayName, ItemDisplayName(viewer, profile.ItemId)));
                    }
                }
                return true;
            }

            ApplyHeartRescueSuccess(player, profile, now);
            return false;
        }

        private Item FindBestHeartRescueItem(BasePlayer player, out HeartRescueProfileDef bestProfile)
        {
            bestProfile = null;
            if (player?.inventory == null) return null;

            Item bestItem = null;
            int bestRank = int.MinValue;
            ScanContainerForHeartRescue(player.inventory.containerBelt, ref bestItem, ref bestProfile, ref bestRank);
            ScanContainerForHeartRescue(player.inventory.containerMain, ref bestItem, ref bestProfile, ref bestRank);
            if (config.Settings.HeartRescueScanBackpack)
            {
                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                ScanContainerForHeartRescue(wearBackpack, ref bestItem, ref bestProfile, ref bestRank);
            }
            return bestItem;
        }

        private void ScanContainerForHeartRescue(
            ItemContainer container,
            ref Item bestItem,
            ref HeartRescueProfileDef bestProfile,
            ref int bestRank)
        {
            if (container?.itemList == null) return;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (item == null || item.amount <= 0 || item.skin == 0 || !customSkins.Contains(item.skin)) continue;
                var def = ResolveItemDef(item);
                if (def == null || !heartRescueByItemId.TryGetValue(def.ItemId, out var profile)) continue;
                if (profile.QualityRank > bestRank)
                {
                    bestRank = profile.QualityRank;
                    bestItem = item;
                    bestProfile = profile;
                }
            }
        }

        private void ApplyHeartRescueSuccess(BasePlayer player, HeartRescueProfileDef profile, double now)
        {
            ulong uid = player.userID;
            float maxHp = Math.Max(100f, player.MaxHealth());
            float targetHp = Mathf.Clamp(Math.Max(profile.MinHealHealth, maxHp * Mathf.Clamp01(profile.HealFraction)), 1f, maxHp);

            if (player.IsWounded())
            {
                player.StopWounded();
            }

            player.SetHealth(targetHp);

            if (player.metabolism != null)
            {
                player.metabolism.bleeding.value = 0f;
                if (profile.ClearHazards)
                {
                    player.metabolism.radiation_poison.value = 0f;
                    player.metabolism.radiation_level.value = 0f;
                    player.metabolism.temperature.value = 37f;
                    player.metabolism.wetness.value = 0f;
                }
                player.metabolism.SendChangesToClient();
            }

            player.SendNetworkUpdateImmediate();

            float invulnSec = Math.Max(0.5f, profile.InvulnSeconds);
            float cdSec = Math.Max(invulnSec, profile.CooldownSeconds);
            heartRescueInvulnUntil[uid] = now + invulnSec;
            heartRescueCooldownUntil[uid] = now + cdSec;
            heartRescueLastItemId[uid] = profile.ItemId;
            heartRescueFailedWhileWounded.Remove(uid);

            Effect.server.Run(HeartRescueEffectFx, player.transform.position);
            Notice(player, L(player, "heart_rescue.triggered",
                ItemDisplayName(player, profile.ItemId),
                invulnSec.ToString("0.#", DisplayCulture(player))));
            RenderHeartRescueInvulnUi(player, invulnSec);
        }

        private void AdvanceHeartRescueTimers(double now)
        {
            if (heartRescueInvulnUntil.Count > 0)
            {
                var ids = new List<ulong>(heartRescueInvulnUntil.Keys);
                for (int i = 0; i < ids.Count; i++)
                {
                    ulong uid = ids[i];
                    if (!heartRescueInvulnUntil.TryGetValue(uid, out double until)) continue;
                    BasePlayer player = BasePlayer.FindByID(uid);
                    double rem = until - now;
                    if (rem <= 0d || player == null || !player.IsConnected || player.IsDead())
                    {
                        heartRescueInvulnUntil.Remove(uid);
                        if (player != null && player.IsConnected)
                        {
                            DestroyHeartRescueInvulnUi(player);
                            if (rem <= 0d && !player.IsDead())
                                Notice(player, L(player, "heart_rescue.invuln_ended"));
                        }
                    }
                    else
                    {
                        RenderHeartRescueInvulnUi(player, rem);
                    }
                }
            }

            if (heartRescueCooldownUntil.Count > 0)
            {
                var cdIds = new List<ulong>(heartRescueCooldownUntil.Keys);
                for (int i = 0; i < cdIds.Count; i++)
                {
                    ulong uid = cdIds[i];
                    if (heartRescueCooldownUntil.TryGetValue(uid, out double until) && now >= until)
                    {
                        heartRescueCooldownUntil.Remove(uid);
                        heartRescueLastItemId.Remove(uid);
                    }
                }
            }
        }

        private void RenderHeartRescueInvulnUi(BasePlayer player, double remaining)
        {
            if (player == null || !player.IsConnected || player.IsDead()) return;
            CuiHelper.DestroyUi(player, HeartRescueInvulnUi);
            string secText = Math.Ceiling(Math.Max(0.1d, remaining)).ToString("0", DisplayCulture(player));
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiGoldBar },
                RectTransform = { AnchorMin = "0.5 0.18", AnchorMax = "0.5 0.18", OffsetMin = "-130 -18", OffsetMax = "130 18" },
                CursorEnabled = false
            }, "Hud", HeartRescueInvulnUi);
            string body = HeartRescueInvulnUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiGold },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, HeartRescueInvulnUi, body);
            ui.Add(new CuiPanel { Image = { Color = UiGoldBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 1" } }, body);
            ui.Add(new CuiPanel { Image = { Color = UiGoldBar }, RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -1", OffsetMax = "0 0" } }, body);
            ui.Add(new CuiLabel
            {
                Text = { Text = L(player, "heart_rescue.invuln_hud", secText), FontSize = 15, Align = TextAnchor.MiddleCenter, Color = UiGoldText },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, body);
            CuiHelper.AddUi(player, ui);
        }

        private void DestroyHeartRescueInvulnUi(BasePlayer player)
        {
            if (player == null) return;
            CuiHelper.DestroyUi(player, HeartRescueInvulnUi);
        }

        private void OnPlayerRecovered(BasePlayer player)
        {
            if (player == null) return;
            heartRescueFailedWhileWounded.Remove(player.userID);
        }

        private void ClearSmokingDizziness(BasePlayer player)
        {
            if (player == null) return;
            ulong uid = player.userID;
            if (smokingStates.TryGetValue(uid, out var st) && st.DizzyUntil > 0d)
                st.DizzyUntil = 0d;
            dizzyPlayers.Remove(uid);
            if (smokingDizzyShown.Remove(uid))
                CuiHelper.DestroyUi(player, SmokingDizzyUi);
            UpdateActiveItemTrackers(player, player.GetActiveItem());
            if (ready && patchesReady) RenderSmokingUi(player);
        }

        private static void ApplyMoodCalmMetabolism(BasePlayer player, int tier)
        {
            if (player == null || player.IsDead() || player.metabolism == null || tier <= 0) return;
            var meta = player.metabolism;
            bool changed = false;

            if (meta.temperature.value < 15f || meta.temperature.value > 35f)
            {
                meta.temperature.value = 25f;
                changed = true;
            }
            if (meta.wetness.value > 0f)
            {
                meta.wetness.value = 0f;
                changed = true;
            }
            if (tier >= 2 && meta.bleeding.value > 0f)
            {
                meta.bleeding.value = 0f;
                changed = true;
            }
            if (tier >= 3)
            {
                if (meta.radiation_poison.value > 0f)
                {
                    meta.radiation_poison.value = 0f;
                    changed = true;
                }
                if (meta.radiation_level.value > 0f)
                {
                    meta.radiation_level.value = 0f;
                    changed = true;
                }
            }
            if (tier >= 4)
            {
                if (meta.poison.value > 0f)
                {
                    meta.poison.value = 0f;
                    changed = true;
                }
                if (meta.comfort.value < 1f)
                {
                    meta.comfort.value = 1f;
                    changed = true;
                }
            }

            if (changed)
                meta.SendChangesToClient();
        }

        #endregion

        private void SetOrganProgress(ulong playerId, ulong entityId, OrganProgress prog)
        {
            organProgress[new OrganKey(playerId, entityId)] = prog;
            if (!organPlayersByEntity.TryGetValue(entityId, out var players))
            {
                players = new HashSet<ulong>();
                organPlayersByEntity[entityId] = players;
            }
            players.Add(playerId);

            if (!organEntitiesByPlayer.TryGetValue(playerId, out var entities))
            {
                entities = new HashSet<ulong>();
                organEntitiesByPlayer[playerId] = entities;
            }
            entities.Add(entityId);
        }

        private void RemoveOrganProgress(ulong playerId, ulong entityId)
        {
            if (!organProgress.Remove(new OrganKey(playerId, entityId))) return;
            if (organPlayersByEntity.TryGetValue(entityId, out var players))
            {
                players.Remove(playerId);
                if (players.Count == 0) organPlayersByEntity.Remove(entityId);
            }
            if (organEntitiesByPlayer.TryGetValue(playerId, out var entities))
            {
                entities.Remove(entityId);
                if (entities.Count == 0) organEntitiesByPlayer.Remove(playerId);
            }
        }

        private void ClearAllOrganProgress()
        {
            organProgress.Clear();
            organPlayersByEntity.Clear();
            organEntitiesByPlayer.Clear();
            staleOrganKeysBuffer.Clear();
        }

        private void ClearPlayerOrganProgress(ulong userId)
        {
            if (organEntitiesByPlayer.Count == 0 || !organEntitiesByPlayer.TryGetValue(userId, out var entities))
                return;
            organEntitiesByPlayer.Remove(userId);
            foreach (ulong eid in entities)
            {
                organProgress.Remove(new OrganKey(userId, eid));
                if (organPlayersByEntity.TryGetValue(eid, out var players))
                {
                    players.Remove(userId);
                    if (players.Count == 0) organPlayersByEntity.Remove(eid);
                }
            }
        }

        private void ClearEntityOrganProgress(ulong entityId)
        {
            if (organPlayersByEntity.Count == 0 || !organPlayersByEntity.TryGetValue(entityId, out var players))
                return;
            organPlayersByEntity.Remove(entityId);
            foreach (ulong uid in players)
            {
                organProgress.Remove(new OrganKey(uid, entityId));
                if (organEntitiesByPlayer.TryGetValue(uid, out var entities))
                {
                    entities.Remove(entityId);
                    if (entities.Count == 0) organEntitiesByPlayer.Remove(uid);
                }
            }
        }

        #endregion

        #region Loot Containers & Neural Catalyst System

        private float recentNativeHeliDeathTime;
        private float recentNativeBradleyDeathTime;
        private readonly HashSet<ulong> pendingHackableCatalysts = new HashSet<ulong>();

        private static string GetBossCrateSource(LootContainer crate)
        {
            switch (crate?.PrefabName)
            {
                case "assets/prefabs/npc/patrol helicopter/heli_crate.prefab": return "heli";
                case "assets/prefabs/npc/m2bradley/bradley_crate.prefab": return "tank";
                default: return null;
            }
        }

        private bool IsOtherEventSpawningRewards()
        {
            if (EventCore != null && EventCore.IsLoaded &&
                EventCore.Call("IsOtherEventSpawningRewards", "ZaoPills") is bool coreActive && coreActive)
                return true;
            if (HeliChallenge != null && HeliChallenge.IsLoaded &&
                HeliChallenge.Call("IsSpawningRewards") is bool hActive && hActive)
                return true;
            if (TankChallenge != null && TankChallenge.IsLoaded &&
                TankChallenge.Call("IsSpawningRewards") is bool tActive && tActive)
                return true;
            if (DomeEvent != null && DomeEvent.IsLoaded &&
                DomeEvent.Call("IsSpawningRewards") is bool dActive && dActive)
                return true;
            return false;
        }

        private bool IsBossCrateUnclaimed(LootContainer crate)
        {
            if (crate == null || crate.IsDestroyed || crate.OwnerID != 0) return false;
            if (EventCore != null && EventCore.IsLoaded)
            {
                if (EventCore.Call("IsEventEntity", crate) is bool ev && ev) return false;
                if (EventCore.Call("IsLootProtected", crate) is bool prot && prot) return false;
            }
            if (TankChallenge != null && TankChallenge.IsLoaded &&
                TankChallenge.Call("OwnsEntity", crate) is bool tankOwned && tankOwned)
                return false;
            if (HeliChallenge != null && HeliChallenge.IsLoaded &&
                HeliChallenge.Call("CatalystRewardSource", crate) != null)
                return false;
            return true;
        }

        private bool VerifyChallengeProof(LootContainer crate, string source, string eventId)
        {
            if (string.IsNullOrEmpty(eventId) || eventId.Length > 128 || GetBossCrateSource(crate) != source)
                return false;
            Plugin producer = source == "heli" ? HeliChallenge : source == "tank" ? TankChallenge : null;
            if (producer == null || !producer.IsLoaded) return false;
            return producer.Call("CatalystRewardSource", crate) is string registered && registered == eventId;
        }

        // Cross-plugin API called by HeliChallenge & TankChallenge
        [HookMethod("ApplyBossCatalyst")]
        private bool ApplyBossCatalyst(LootContainer crate, string source, string eventId)
        {
            if (!ready || crate?.net == null || crate.IsDestroyed || crate.inventory == null) return false;
            if (!VerifyChallengeProof(crate, source, eventId)) return false;
            return TryInjectCatalystIntoCrate(crate, isBoss: true);
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null) return;
            if (entity.net != null) ClearEntityOrganProgress(entity.net.ID.Value);
            if (!ready || entity.OwnerID != 0) return;

            if (entity is PatrolHelicopter || entity is BradleyAPC)
            {
                if (IsOtherEventSpawningRewards()) return;
                if (EventCore != null && EventCore.IsLoaded && EventCore.Call("IsEventEntity", entity) is bool isEv && isEv)
                    return;
                if (TankChallenge != null && TankChallenge.IsLoaded && TankChallenge.Call("OwnsEntity", entity) is bool isTk && isTk)
                    return;

                if (entity is PatrolHelicopter) recentNativeHeliDeathTime = Time.realtimeSinceStartup;
                else recentNativeBradleyDeathTime = Time.realtimeSinceStartup;
            }
        }

        private void OnEntitySpawned(BaseNetworkable entity)
        {
            if (!ready || entity == null) return;

            if (entity is BaseCorpse corpse)
            {
                if (corpse.parentEnt != null) RecordCorpseSource(corpse);
                return;
            }

            if (entity is LootContainer crate)
            {
                string bossSource = GetBossCrateSource(crate);
                if (bossSource != null)
                {
                    float recent = bossSource == "heli" ? recentNativeHeliDeathTime : recentNativeBradleyDeathTime;
                    if (Time.realtimeSinceStartup - recent <= 3f && !IsOtherEventSpawningRewards())
                    {
                        ScheduleAfterLootReady(() =>
                        {
                            if (!ready || crate == null || crate.IsDestroyed || !IsBossCrateUnclaimed(crate)) return;
                            TryInjectCatalystIntoCrate(crate, isBoss: true);
                        });
                    }
                    return;
                }

                if (IsNaturalEntity(crate))
                    ScheduleNormalLootAddition(crate);
            }
        }

        private void OnLootSpawn(LootContainer container)
        {
            if (!ready || container?.net == null || container.IsDestroyed) return;
            if (GetBossCrateSource(container) != null) return;

            ulong id = container.net.ID.Value;
            state?.SettledLoot?.Remove(id);

            if (IsNaturalEntity(container))
                ScheduleNormalLootAddition(container);

            if (catalystLootRulesByPrefab.ContainsKey(container.PrefabName) && IsNaturalMonumentEntity(container))
            {
                // Container refilled — allow fresh catalyst roll for new generation
                state?.SettledCatalystCrates?.Remove(id);
                if (container is HackableLockedCrate locked && !locked.IsFullyHacked())
                {
                    pendingHackableCatalysts.Add(id);
                    return;
                }
                ScheduleAfterLootReady(() =>
                {
                    if (!ready || container == null || container.IsDestroyed) return;
                    TryInjectCatalystIntoCrate(container, isBoss: false);
                });
            }
        }

        private void OnCrateHackEnd(HackableLockedCrate crate)
        {
            if (!ready || crate?.net == null || crate.IsDestroyed) return;
            ulong id = crate.net.ID.Value;
            if (!pendingHackableCatalysts.Remove(id))
            {
                if (!IsNaturalMonumentEntity(crate)) return;
            }
            ScheduleAfterLootReady(() =>
            {
                if (!ready || crate == null || crate.IsDestroyed || !crate.IsFullyHacked()) return;
                TryInjectCatalystIntoCrate(crate, isBoss: false);
            });
        }

        // Monument Red Keycard & Blueprint Fragment Pickups (native Carbon hook OnItemPickup)
        private object OnItemPickup(Item item, BasePlayer player)
        {
            if (!ready || item == null || player == null || player.IsNpc || !player.IsConnected || item.skin != 0 || IsCustomItem(item))
                return null;
            var worldEnt = item.GetWorldEntity() as ItemPickup;
            if (worldEnt?.net == null || worldEnt.skinOverride != 0) return null;
            if (!pickupRulesByPrefab.TryGetValue(worldEnt.PrefabName, out var rule)) return null;
            if (!CatalystPickupNativeShortnames.TryGetValue(worldEnt.PrefabName, out string expectedShort) ||
                worldEnt.itemDef == null || worldEnt.itemDef.shortname != expectedShort ||
                item.info != worldEnt.itemDef || item.amount != worldEnt.amount)
                return null;
            if (!IsNaturalMonumentEntity(worldEnt) || !CanUseEntity(player, worldEnt)) return null;

            ulong pickupId = worldEnt.net.ID.Value;
            if (settledPickups.Contains(pickupId)) return null;

            NextTick(() =>
            {
                if (!ready || player == null) return;
                // Confirm the world pickup was actually consumed by this pickup
                if (worldEnt != null && !worldEnt.IsDestroyed && worldEnt.item != null) return;
                if (!settledPickups.Add(pickupId)) return;

                var chosen = DrawWeightedPool(rule.PoolId);
                if (chosen == null || chosen.Amount <= 0) return;

                if (player.IsConnected && !player.IsDead() && player.inventory != null)
                {
                    GiveReward(player, chosen.ItemId, chosen.Amount);
                }
                else
                {
                    state.PendingCatalystPickups.TryGetValue(player.userID, out int cur);
                    state.PendingCatalystPickups[player.userID] = cur + chosen.Amount;
                    stateDirty = true;
                }
            });
            return null;
        }

        private void ScheduleAfterLootReady(Action callback)
        {
            // During the first 10s after boot, give BetterLoot a brief moment to finish populating crates.
            bool bootWindow = BetterLoot != null && BetterLoot.IsLoaded && (Time.realtimeSinceStartup - serverReadyTime < 10f);
            if (bootWindow) timer.Once(1.5f, callback);
            else NextTick(callback);
        }

        private void ScheduleNormalLootAddition(LootContainer container)
        {
            if (container?.net == null || container.IsDestroyed) return;
            if (!normalLootRulesByPrefab.ContainsKey(container.PrefabName)) return;
            ulong id = container.net.ID.Value;
            if (state.SettledLoot.Contains(id) || !pendingLootCrates.Add(id)) return;
            ScheduleAfterLootReady(() =>
            {
                pendingLootCrates.Remove(id);
                if (!ready || container == null || container.IsDestroyed || container.inventory == null) return;
                TryAddNormalLoot(container, id);
            });
        }

        private void TryAddNormalLoot(LootContainer container, ulong id)
        {
            if (state.SettledLoot.Contains(id)) return;
            if (!normalLootRulesByPrefab.TryGetValue(container.PrefabName, out var candidates)) return;

            LootContainerRuleDef matched = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (!MatchesLootLocation(container, candidates[i].LocationKind)) continue;
                if (matched != null) return; // Overlapping rules disabled
                matched = candidates[i];
            }
            if (matched == null) return;

            state.SettledLoot.Add(id);
            stateDirty = true;
            if (matched.Chance <= 0f || (matched.Chance < 1f && UnityEngine.Random.value >= matched.Chance))
                return;
            if (!lootPoolsById.TryGetValue(matched.PoolId, out var pool) || pool.Count == 0)
                return;

            List<LootPoolEntryDef> toGrant;
            if (matched.SelectionMode == "weighted_one")
            {
                var pick = DrawWeightedPool(matched.PoolId);
                if (pick == null) return;
                toGrant = new List<LootPoolEntryDef> { pick };
            }
            else
            {
                toGrant = pool;
            }

            var layout = SnapshotLayout(container.inventory);
            for (int i = 0; i < toGrant.Count; i++)
            {
                if (!PlanAddToLayout(layout, container.inventory.capacity, toGrant[i].ItemId, toGrant[i].Amount))
                    return; // Skip whole bundle if container has no space; preserve vanilla loot
            }
            CommitLootLayout(container.inventory, layout);
        }

        private bool TryInjectCatalystIntoCrate(LootContainer container, bool isBoss)
        {
            if (container?.net == null || container.IsDestroyed || container.inventory == null) return false;
            ulong id = container.net.ID.Value;
            if (state.SettledCatalystCrates.Contains(id)) return true;
            if (!catalystLootRulesByPrefab.TryGetValue(container.PrefabName, out var rules) || rules.Count == 0)
                return true;

            state.SettledCatalystCrates.Add(id);
            stateDirty = true;

            for (int i = 0; i < rules.Count; i++)
            {
                var rule = rules[i];
                if (!isBoss && !MatchesLootLocation(container, rule.LocationKind)) continue;
                if (rule.Chance <= 0f || (rule.Chance < 1f && UnityEngine.Random.value >= rule.Chance))
                    continue;
                var chosen = DrawWeightedPool(rule.PoolId);
                if (chosen == null || chosen.Amount <= 0) continue;

                var layout = SnapshotLayout(container.inventory);
                if (!PlanAddToLayout(layout, container.inventory.capacity, chosen.ItemId, chosen.Amount))
                    continue;
                CommitLootLayout(container.inventory, layout);
            }
            return true;
        }

        private void CommitLootLayout(ItemContainer container, List<CraftSlot> layout)
        {
            foreach (var slot in layout)
            {
                if (slot.Amount <= 0) continue;
                if (slot.Existing != null && slot.Existing.parent == container)
                {
                    if (slot.Existing.amount == slot.Amount) continue;
                    slot.Existing.amount = slot.Amount;
                    slot.Existing.MarkDirty();
                    continue;
                }
                Item item = CreateCustomItem(slot.ItemId, slot.Amount);
                if (item != null && !item.MoveToContainer(container, slot.Position, false, false, null, false))
                    item.Remove();
            }
            container.MarkDirty();
        }

        private LootPoolEntryDef DrawWeightedPool(string poolId)
        {
            if (!lootPoolsById.TryGetValue(poolId, out var pool) || pool.Count == 0) return null;
            float total = 0f;
            for (int i = 0; i < pool.Count; i++) total += Math.Max(0f, pool[i].Weight);
            if (total <= 0f) return null;
            float roll = UnityEngine.Random.value * total;
            for (int i = 0; i < pool.Count; i++)
            {
                roll -= Math.Max(0f, pool[i].Weight);
                if (roll <= 0f) return pool[i];
            }
            return pool[pool.Count - 1];
        }

        private void TryDeliverPendingCatalyst(BasePlayer player)
        {
            if (!ready || player == null || !player.IsConnected || player.IsDead() || player.inventory == null) return;
            if (!state.PendingCatalystPickups.TryGetValue(player.userID, out int amount) || amount <= 0) return;
            state.PendingCatalystPickups.Remove(player.userID);
            stateDirty = true;
            GiveReward(player, CatalystItemId, amount);
        }

        private void TickRetries()
        {
            if (!ready) return;
            CheckPendingNightSampleHints();
            if (state.PendingRespawnRefunds.Count > 0)
            {
                foreach (ulong uid in state.PendingRespawnRefunds.Keys.ToArray())
                {
                    var p = BasePlayer.FindByID(uid);
                    if (p != null) TryDeliverPendingRespawnRefund(p);
                }
            }
            if (state.PendingCatalystPickups.Count > 0)
            {
                foreach (ulong uid in state.PendingCatalystPickups.Keys.ToArray())
                {
                    var p = BasePlayer.FindByID(uid);
                    if (p != null) TryDeliverPendingCatalyst(p);
                }
            }
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            oreNodeStages.Remove(id);
            overtimeSettledNodes.Remove(id);
            pendingLootCrates.Remove(id);
            pendingHackableCatalysts.Remove(id);
            settledCollectibles.Remove(id);
            settledUnties.Remove(id);
            settledPickups.Remove(id);
            settledOrganEntities.Remove(id);
            ClearEntityOrganProgress(id);

            bool changed = state.CultivatedPlants.Remove(id) |
                           state.SettledPlants.Remove(id) |
                           state.SettledCorpses.Remove(id) |
                           state.SettledLoot.Remove(id) |
                           state.SettledCatalystCrates.Remove(id) |
                           state.CorpseSources.Remove(id);
            if (changed) stateDirty = true;
        }

        private void PruneStaleState()
        {
            float now = Time.realtimeSinceStartup;
            float keepSec = config.Settings.OrganProgressSeconds;
            if (organProgress.Count > 0)
            {
                staleOrganKeysBuffer.Clear();
                foreach (var kv in organProgress)
                {
                    var prog = kv.Value;
                    if (now - prog.LastHit > keepSec || prog.Player == null || prog.Target == null ||
                        prog.Target.IsDestroyed || prog.Target.IsDead() || prog.Player.IsWounded())
                    {
                        staleOrganKeysBuffer.Add(kv.Key);
                    }
                }
                for (int i = 0; i < staleOrganKeysBuffer.Count; i++)
                {
                    OrganKey k = staleOrganKeysBuffer[i];
                    RemoveOrganProgress(k.PlayerId, k.EntityId);
                }
                staleOrganKeysBuffer.Clear();
            }

            PruneDeadIds(state.CultivatedPlants);
            PruneDeadIds(state.SettledPlants);
            PruneDeadIds(state.SettledCorpses);
            PruneDeadIds(state.SettledLoot);
            PruneDeadIds(state.SettledCatalystCrates);
            foreach (ulong cid in state.CorpseSources.Keys.ToArray())
            {
                if (BaseNetworkable.serverEntities.Find(new NetworkableId(cid)) == null)
                {
                    state.CorpseSources.Remove(cid);
                    stateDirty = true;
                }
            }
            if (adrenalineWindowStart.Count > 0)
            {
                double nowDouble = Time.realtimeSinceStartupAsDouble;
                foreach (ulong uid in adrenalineWindowStart.Keys.ToArray())
                {
                    if (!adrenalinePlayers.ContainsKey(uid) && nowDouble - adrenalineWindowStart[uid] >= 5d)
                    {
                        adrenalineWindowStart.Remove(uid);
                        adrenalineWindowHealed.Remove(uid);
                    }
                }
            }
            if (halfStepLaughCooldownUntil.Count > 0)
            {
                double nowDouble = Time.realtimeSinceStartupAsDouble;
                foreach (ulong uid in halfStepLaughCooldownUntil.Keys.ToArray())
                {
                    if (!halfStepPlayers.ContainsKey(uid) && nowDouble >= halfStepLaughCooldownUntil[uid])
                        halfStepLaughCooldownUntil.Remove(uid);
                }
            }
        }

        private void PruneDeadIds(HashSet<ulong> set)
        {
            if (set.Count == 0) return;
            var toRemove = new List<ulong>();
            foreach (ulong id in set)
            {
                if (BaseNetworkable.serverEntities.Find(new NetworkableId(id)) == null)
                    toRemove.Add(id);
            }
            if (toRemove.Count == 0) return;
            for (int i = 0; i < toRemove.Count; i++) set.Remove(toRemove[i]);
            stateDirty = true;
        }

        #endregion

        #region Admin Commands (Clean — No Unrelated Utility Commands)

        [ChatCommand("zaotest")]
        private void CmdAdminChat(BasePlayer player, string command, string[] args)
        {
            HandleAdminCommand(player, args ?? Array.Empty<string>());
        }

        [ConsoleCommand("zao.test")]
        private void CmdAdminConsole(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null)
            {
                arg.ReplyWith("zao.test is in-game admin only; use zao.status for server status.");
                return;
            }
            string[] args = arg.Args == null ? Array.Empty<string>() : arg.Args.Select(v => v.ToString()).ToArray();
            HandleAdminCommand(player, args);
        }

        [ConsoleCommand("zao.status")]
        private void CmdAdminStatus(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player != null && !player.IsAdmin) return;
            arg.ReplyWith(
                $"ZaoPills v{Version} ready={ready} configValid={configValid} patchesReady={patchesReady} " +
                $"enabled={config.Settings.Enabled} items={itemsById.Count} recipes={recipesById.Count} " +
                $"icons={iconCrcs.Count} activeEffectPlayers={state.Effects.Count} " +
                $"durabilityReady={durabilityReady}({durabilityByShortname.Count}) sleepBagReady={sleepBagReady} " +
                $"heartRescueProfiles={heartRescueByItemId.Count} " +
                $"cultivatedPlants={state.CultivatedPlants.Count} pendingRespawns={state.PendingRespawns.Count} " +
                $"pendingRefunds={state.PendingRespawnRefunds.Count} pendingCatalystPickups={state.PendingCatalystPickups.Count} " +
                $"inputHooked={inputSubscribed}");
        }

        [ConsoleCommand("zao.icons")]
        private void CmdAdminIcons(ConsoleSystem.Arg arg)
        {
            BasePlayer caller = arg.Player();
            if (caller != null && !caller.IsAdmin) return;
            if (caller == null && arg.Connection != null && arg.Connection.authLevel < 2) return;
            if (!configValid || !coreStarted)
            {
                arg.ReplyWith("ZaoPills is not initialized yet.");
                return;
            }
            if (arg.GetString(0, "") == "reload")
            {
                LoadLocalIcons();
                RefreshAllPlayerItemIcons();
            }

            int customStacks = 0, matched = 0;
            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player?.inventory == null) continue;
                foreach (var c in new[] { player.inventory.containerMain, player.inventory.containerBelt, player.inventory.containerWear })
                {
                    if (c == null) continue;
                    for (int i = 0; i < c.itemList.Count; i++)
                    {
                        var def = ResolveItemDef(c.itemList[i]);
                        if (def == null || !def.IsCustom) continue;
                        customStacks++;
                        if (!string.IsNullOrEmpty(def.IconKey) && iconCrcs.TryGetValue(def.IconKey, out uint crc) && c.itemList[i].iconImageId == crc)
                            matched++;
                    }
                }
            }

            int expectedIcons = itemsById.Values.Select(i => i.IconKey).Where(k => !string.IsNullOrEmpty(k)).Distinct().Count();
            arg.ReplyWith($"ZaoPills icons={iconCrcs.Count}/{expectedIcons} activePlayers={BasePlayer.activePlayerList.Count} customStacks={customStacks} matchingIcons={matched}");
        }

        private void HandleAdminCommand(BasePlayer player, string[] args)
        {
            if (player == null || !player.IsAdmin)
            {
                if (player != null) Notice(player, L(player, "admin.only"));
                return;
            }
            if (!configValid)
            {
                Notice(player, L(player, "admin.no_config"));
                return;
            }

            string action = args.Length == 0 ? "help" : args[0].ToLowerInvariant();
            if (action == "list")
            {
                var lines = itemsById.Values
                    .OrderBy(i => i.ItemId, StringComparer.Ordinal)
                    .Select(i => $"{i.ItemId}: {ItemDisplayName(player, i.ItemId)}")
                    .ToList();
                for (int i = 0; i < lines.Count; i += 9)
                    Notice(player, string.Join("\n", lines.Skip(i).Take(9)));
                return;
            }

            var grants = new Dictionary<string, int>(StringComparer.Ordinal);
            if (action == "give")
            {
                int amount = 1;
                if (args.Length < 2 || args.Length > 3 || !itemsById.ContainsKey(args[1]) ||
                    (args.Length == 3 && (!int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out amount) || amount < 1 || amount > 2000)))
                {
                    Notice(player, L(player, "admin.give_usage"));
                    return;
                }
                grants[args[1]] = amount;
            }
            else if (action == "kit")
            {
                string kind = args.Length > 1 ? args[1].ToLowerInvariant() : "materials";
                if (args.Length > 2 || (kind != "materials" && kind != "drugs"))
                {
                    Notice(player, L(player, "admin.kit_usage"));
                    return;
                }
                if (kind == "drugs")
                {
                    foreach (var d in drugsById.Values) grants[d.ItemId] = 1;
                    foreach (var s in smokingByItemId.Keys) grants[s] = 1;
                    foreach (var r in respawnByItemId.Keys) grants[r] = 1;
                    foreach (var hr in heartRescueByItemId.Keys) grants[hr] = 1;
                }
                else
                {
                    foreach (string id in new[] { "plant_base.q1", "plant_base.q2", "plant_base.q3", "plant_base.q4" })
                        if (itemsById.ContainsKey(id)) grants[id] = 64;
                    if (itemsById.ContainsKey(MineralPowderItemId)) grants[MineralPowderItemId] = 256;
                    if (itemsById.ContainsKey("bio_concentrate")) grants["bio_concentrate"] = 64;
                    if (itemsById.ContainsKey("blue_algae")) grants["blue_algae"] = 16;
                    if (itemsById.ContainsKey("ordinary_heart")) grants["ordinary_heart"] = 8;
                    if (itemsById.ContainsKey("strong_heart")) grants["strong_heart"] = 8;
                    if (itemsById.ContainsKey(CatClawItemId)) grants[CatClawItemId] = 1;
                    if (itemsById.ContainsKey("mushroom")) grants["mushroom"] = 16;
                    if (itemsById.ContainsKey("metal.fragments")) grants["metal.fragments"] = 100;
                    if (itemsById.ContainsKey("metal.refined")) grants["metal.refined"] = 10;
                    if (itemsById.ContainsKey(CatalystItemId)) grants[CatalystItemId] = 8;
                    if (itemsById.ContainsKey("cloth") && smokingByItemId.Count > 0) grants["cloth"] = 5000;
                }
            }
            else
            {
                Notice(player, L(player, "admin.help"));
                return;
            }

            AdminGrantItems(player, grants);
        }

        private void AdminGrantItems(BasePlayer player, Dictionary<string, int> grants)
        {
            if (!player.IsConnected || player.IsDead() || player.IsWounded() || player.inventory == null)
            {
                Notice(player, L(player, "admin.need_alive"));
                return;
            }

            var freeSlots = new Queue<Tuple<ItemContainer, int>>();
            foreach (var c in new[] { player.inventory.containerMain, player.inventory.containerBelt })
            {
                if (c == null) continue;
                for (int slot = 0; slot < c.capacity; slot++)
                    if (c.GetSlot(slot) == null) freeSlots.Enqueue(Tuple.Create(c, slot));
            }

            var planned = new List<Tuple<Item, ItemContainer, int>>();
            try
            {
                foreach (var kv in grants)
                {
                    int limit = Math.Max(1, GetStackLimit(kv.Key));
                    int left = kv.Value;
                    while (left > 0)
                    {
                        if (freeSlots.Count == 0)
                        {
                            Notice(player, L(player, "admin.no_space"));
                            return;
                        }
                        int chunk = Math.Min(left, limit);
                        Item item = CreateCustomItem(kv.Key, chunk, player);
                        if (item == null) throw new InvalidOperationException(L(player, "admin.create_fail", kv.Key));
                        var slot = freeSlots.Dequeue();
                        planned.Add(Tuple.Create(item, slot.Item1, slot.Item2));
                        left -= chunk;
                    }
                }

                foreach (var entry in planned)
                {
                    if (!entry.Item1.MoveToContainer(entry.Item2, entry.Item3, false, false, player, false))
                        throw new InvalidOperationException(L(player, "admin.bag_reject"));
                }
                Notice(player, L(player, "admin.granted", planned.Count));
                planned.Clear();
            }
            catch (Exception ex)
            {
                Notice(player, ex.Message);
                PrintWarning("管理员发放失败：" + ex.Message);
            }
            finally
            {
                foreach (var entry in planned) entry.Item1.Remove();
            }
        }

        #endregion
    }
}
