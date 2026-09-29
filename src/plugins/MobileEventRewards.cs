using System;
using System.Collections.Generic;
using System.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;

namespace Oxide.Plugins
{
    [Info("MobileEventRewards", "Rust PVE", "0.1.0")]
    [Description("At-most-once completion rewards for the independently implemented mobile PVE events.")]
    public class MobileEventRewards : RustPlugin
    {
        [PluginReference] private Plugin OilRigCards, HeliChallenge;
        private const string DataFile = "MobileEventRewards/ledger";
        private Ledger ledger;
        private bool ready, granting;
        private readonly Dictionary<Item, ItemContainer> insertion = new Dictionary<Item, ItemContainer>();
        private readonly HashSet<string> unresolvedReported = new HashSet<string>();

        // BEGIN MOBILE REWARD RULES
        private sealed class RewardRule
        {
            public string Output;
            public int MainBoxes;
            public double Card, Signal;
        }
        private static RewardRule Rule(string tier)
        {
            switch (tier)
            {
                case "normal": return new RewardRule { Output = "easy", MainBoxes = 2, Card = .20, Signal = .05 };
                case "elite": return new RewardRule { Output = "medium", MainBoxes = 3, Card = .25, Signal = .08 };
                case "heavy": return new RewardRule { Output = "hard", MainBoxes = 4, Card = .30, Signal = .10 };
                case "hell": return new RewardRule { Output = "elite", MainBoxes = 6, Card = .35, Signal = .12 };
                default: return null;
            }
        }
        private sealed class Receipt
        {
            public string Tier, State = "planned";
            public bool Card, Signal;
            public List<ulong> Boxes = new List<ulong>();
            public List<string> Items = new List<string>();
        }
        private static bool Same(Receipt receipt, string tier, IEnumerable<ulong> boxes)
            => receipt != null && receipt.Tier == tier && receipt.Boxes.SequenceEqual(boxes.OrderBy(x => x));
        private static Receipt Plan(string tier, IEnumerable<ulong> boxes, double cardRoll, double signalRoll)
        {
            var rule = Rule(tier);
            if (rule == null || double.IsNaN(cardRoll) || double.IsNaN(signalRoll) ||
                cardRoll < 0 || cardRoll >= 1 || signalRoll < 0 || signalRoll >= 1) return null;
            var ids = boxes.OrderBy(x => x).ToList();
            if (ids.Count != rule.MainBoxes || ids.Contains(0) || ids.Distinct().Count() != ids.Count) return null;
            return new Receipt { Tier = tier, Boxes = ids, Card = cardRoll < rule.Card, Signal = signalRoll < rule.Signal };
        }
        // END MOBILE REWARD RULES

        private sealed class Ledger
        {
            public int Version = 1;
            public string Map;
            public Dictionary<string, Receipt> Events = new Dictionary<string, Receipt>();
        }
        private void OnServerInitialized()
        {
            try
            {
                if (SaveRestore.SaveCreatedTime == default(DateTime)) throw new Exception("World identity unavailable");
                string map = SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o") + ":" + World.Seed + ":" + World.Size;
                ledger = Interface.Oxide.DataFileSystem.ExistsDatafile(DataFile)
                    ? Interface.Oxide.DataFileSystem.ReadObject<Ledger>(DataFile) : new Ledger { Map = map };
                if (ledger == null || ledger.Version != 1 || ledger.Events == null) throw new Exception("Invalid receipt ledger");
                if (ledger.Map != map)
                {
                    Interface.Oxide.DataFileSystem.WriteObject(DataFile + "-previous-map", ledger);
                    ledger = new Ledger { Map = map };
                }
                foreach (var pair in ledger.Events)
                {
                    var receipt = pair.Value;
                    var rule = receipt == null ? null : Rule(receipt.Tier);
                    if (string.IsNullOrWhiteSpace(pair.Key) || rule == null || receipt.Boxes == null || receipt.Items == null ||
                        receipt.Boxes.Count != rule.MainBoxes || receipt.Boxes.Contains(0) || receipt.Boxes.Distinct().Count() != receipt.Boxes.Count ||
                        !new[] { "planned", "committed", "delivered", "failed" }.Contains(receipt.State))
                        throw new Exception("Invalid completion receipt; preserve ledger for review");
                }
                ready = true;
                Persist();
            }
            catch (Exception ex) { ready = false; PrintError("Completion rewards locked: " + ex.Message); }
        }
        private bool Persist()
        {
            try { Interface.Oxide.DataFileSystem.WriteObject(DataFile, ledger); return true; }
            catch (Exception ex) { ready = false; PrintError("Receipt write failed; rewards locked: " + ex.Message); return false; }
        }
        private bool IsReady() => ready && OilRigCards != null && HeliChallenge != null &&
            OilRigCards.Call("IsReady") is bool cards && cards && HeliChallenge.Call("IsRewardReady") is bool signals && signals;

        // Called by the owning event's container protection patch. This is NOT a general server deposit bypass.
        private bool CanInsertReward(Item item, ItemContainer container)
            => granting && item != null && container != null && insertion.TryGetValue(item, out var target) && ReferenceEquals(target, container);

        private bool GrantCompletion(string eventId, string tier, LootContainer[] mainCrates)
        {
            if (!IsReady() || granting || string.IsNullOrWhiteSpace(eventId) || eventId.Length > 128 || Rule(tier) == null ||
                mainCrates == null || mainCrates.Length != Rule(tier).MainBoxes ||
                mainCrates.Any(c => c == null || c.IsDestroyed || c.net == null || c.inventory == null || !(c is HackableLockedCrate))) return false;
            var boxes = mainCrates.Select(c => c.net.ID.Value).OrderBy(x => x).ToList();
            if (boxes.Contains(0) || boxes.Distinct().Count() != boxes.Count) return false;
            Receipt receipt;
            if (ledger.Events.TryGetValue(eventId, out receipt))
            {
                if (!Same(receipt, tier, boxes)) return false;
                if (receipt.State == "delivered") return true;
                if (receipt.State != "planned")
                {
                    if (unresolvedReported.Add(eventId)) PrintError("Uncertain completion receipt " + eventId + "; locked for review, no reroll or redelivery.");
                    return false;
                }
            }
            else
            {
                // A caller must not turn a takeover or repeated unlock into a new reward opportunity
                // merely by supplying another event ID for an already bound main crate.
                if (ledger.Events.Values.Any(existing => existing != null && existing.Boxes != null && existing.Boxes.Any(boxes.Contains))) return false;
                // Random.value may return 1; System.Random.NextDouble's half-open range matches Plan.
                var rng = new System.Random(Guid.NewGuid().GetHashCode());
                receipt = Plan(tier, boxes, rng.NextDouble(), rng.NextDouble());
                if (receipt == null) return false;
                ledger.Events.Add(eventId, receipt);
                if (!Persist()) return false;
            }

            var items = new List<Item>();
            var placements = new List<KeyValuePair<Item, ItemContainer>>();
            bool committed = false;
            try
            {
                var rule = Rule(tier);
                if (receipt.Card)
                {
                    var card = OilRigCards.Call("CreateCard", rule.Output) as Item;
                    if (card == null) return false;
                    items.Add(card);
                }
                if (receipt.Signal)
                {
                    var signal = HeliChallenge.Call("CreateSignal", rule.Output) as Item;
                    if (signal == null) return false;
                    items.Add(signal);
                }
                // Slots must have been reserved by the event before unlocking. Never replace ordinary loot,
                // resize a player's container, or drop a rare item publicly when an inventory is full.
                foreach (var item in items)
                {
                    var destination = mainCrates.Select(c => c.inventory).FirstOrDefault(c =>
                        c.capacity - c.itemList.Count - placements.Count(p => ReferenceEquals(p.Value, c)) > 0);
                    if (destination == null) return false;
                    placements.Add(new KeyValuePair<Item, ItemContainer>(item, destination));
                }
                receipt.Items = items.Select(i => i.uid.ToString()).ToList();
                receipt.State = "committed";
                if (!Persist()) return false;
                committed = true;
                granting = true;
                foreach (var pair in placements)
                {
                    insertion[pair.Key] = pair.Value;
                    if (!pair.Key.MoveToContainer(pair.Value, -1, false)) throw new Exception("Rare item insertion was rejected");
                    insertion.Remove(pair.Key);
                }
                receipt.State = "delivered";
                if (!Persist())
                {
                    // Keep the durable committed tombstone. The owner must not unlock ambiguous rewards.
                    receipt.State = "committed";
                    return false;
                }
                items.Clear(); // Ownership transferred to the locked event crates.
                return true;
            }
            catch (Exception ex)
            {
                if (committed) { receipt.State = "failed"; Persist(); }
                PrintError("Completion grant failed for " + eventId + ": " + ex.Message);
                return false;
            }
            finally
            {
                granting = false;
                insertion.Clear();
                foreach (var item in items) item?.Remove();
            }
        }
        private void Unload() { ready = false; insertion.Clear(); }
    }
}
