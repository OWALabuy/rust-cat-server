// Local PVE adaptation: owner or native teammate pickup, shop provider API, and reload/save safety. See NOTICE.md.
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using Oxide.Core;
using Oxide.Core.Configuration;

namespace Oxide.Plugins
{
    [Info("Extended Recycler", "The Friendly Chap", "1.2.8")]
    [Description("Extend recyclers for personal use with per player limits")]

/* Version History : 
    1.2.4 : Added logic to create a VIP starting balance system.
	1.2.5 : Added Logo and MIT Licence
	1.2.6 : Removed Logo.
	1.2.7 : Parenting Logic adjusted.
*/
/*	MIT License

	©2024 The Friendly Chap

	Permission is hereby granted, free of charge, to any person obtaining a copy
	of this software and associated documentation files (the "Software"), to deal
	in the Software without restriction, including without limitation the rights
	to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
	copies of the Software, and to permit persons to whom the Software is
	furnished to do so, subject to the following conditions:

	The above copyright notice and this permission notice shall be included in all
	copies or substantial portions of the Software.

	THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
	IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
	FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
	AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
	LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
	OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
	SOFTWARE.
*/
    public class ExtendedRecycler : RustPlugin
    {
        #region Vars

        private const ulong skinID = 1594245394;
        private const string prefab = "assets/bundled/prefabs/static/recycler_static.prefab";
        private static ExtendedRecycler plugin;
        private const string permUse = "extendedrecycler.use";
        private const string permUnlimited = "extendedrecycler.unlimited";
        private const string permVIP = "extendedrecycler.vip";

        RecyclersData recData;
        private DynamicConfigFile data;
        private bool _dataLoadFailed;
        private bool _configLoadFailed;

        ProtectionProperties recyclerProtection;
        ProtectionProperties originalRecyclerProtection;

        #endregion

        #region Config

        private static ConfigData config;

        private class ConfigData
        {
            [JsonProperty(PropertyName = "1. Pickup settings:")]
            public OPickup pickup;

            [JsonProperty(PropertyName = "2. Craft settings:")]
            public OCraft craft;

            [JsonProperty(PropertyName = "3. Destroy settings:")]
            public ODestroy destroy;

            [JsonProperty(PropertyName = "4. Damage settings:")]
            public ODamage damage;

            public class OPickup
            {
                [JsonProperty(PropertyName = "1. Enabled for personal recyclers (placed by player)")]
                public bool personal;

                [JsonProperty(PropertyName = "2. Check ability to build for pickup")]
                public bool privilege;

                [JsonProperty(PropertyName = "3. Only owner can pickup")]
                public bool onlyOwner;

                [JsonProperty(PropertyName = "4. Allow owner teammates to pickup")]
                public bool allowOwnerTeam;
            }

            public class OCraft
            {
                [JsonProperty(PropertyName = "1. Enabled")]
                public bool enabled;

                [JsonProperty(PropertyName = "2. Cost (shortname - amount):")]
                public Dictionary<string, int> cost;

                
                [JsonProperty(PropertyName = "3. Default Balance per Player:")]
                public int defaultBalance = 2;

                [JsonProperty(PropertyName = "3. VIP Balance per Player:")]
                public int VIPBalance = 10;
            }

            public class ODestroy
            {
                [JsonProperty(PropertyName = "1. Check ground for recyclers (destroy on missing)")]
                public bool checkGround;

                [JsonProperty(PropertyName = "2. Give item on destroy recycler")]
                public bool destroyItem;

                [JsonProperty(PropertyName = "3. Effects on destroy recycler")]
                public List<string> effects;
            }

            public class ODamage
            {
                [JsonProperty(PropertyName = "1. Allow damage to recycler")]
                public bool allowDamage;

                [JsonProperty(PropertyName = "2. Reduce damage to recycler by %")]
                public float reduceDamagePercent;
            }
        }

        private ConfigData GetDefaultConfig()
        {
            return new ConfigData
            {
                pickup = new ConfigData.OPickup
                {
                    personal = false,
                    privilege = true,
                    onlyOwner = false
                },
                craft = new ConfigData.OCraft
                {
                    enabled = true,
                    cost = new Dictionary<string, int>
                    {
                        {"scrap", 500},
                        {"metal.fragments", 5000},
                        {"metal.refined", 50},
                        {"gears", 10}
                    },
                    defaultBalance = 2,
                    VIPBalance = 10
                },
                destroy = new ConfigData.ODestroy
                {
                    checkGround = true,
                    destroyItem = true,
                    effects = new List<string>
                    {
                        "assets/bundled/prefabs/fx/item_break.prefab",
                        "assets/bundled/prefabs/fx/impacts/stab/rock/stab_rock_01.prefab"
                    }
                },
                damage = new ConfigData.ODamage
                {
                    allowDamage = true,
                    reduceDamagePercent = 50f
                }
            };
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            _configLoadFailed = false;

            try
            {
                config = Config.ReadObject<ConfigData>();
                if (config == null)
                {
                    _configLoadFailed = true;
                    PrintError("ExtendedRecycler configuration deserialized to null; keeping file untouched and using in-memory defaults.");
                    config = GetDefaultConfig();
                }
            }
            catch (System.Exception ex)
            {
                _configLoadFailed = true;
                PrintError("ExtendedRecycler configuration parse failed; keeping file untouched and using in-memory defaults: " + ex.Message);
                config = GetDefaultConfig();
            }

            if (config.pickup == null)
            {
                config.pickup = GetDefaultConfig().pickup;
            }

            if (config.craft == null)
            {
                config.craft = GetDefaultConfig().craft;
            }

            if (config.destroy == null)
            {
                config.destroy = GetDefaultConfig().destroy;
            }

            if (config.damage == null)
            {
                config.damage = new ConfigData.ODamage
                {
                    allowDamage = true,
                    reduceDamagePercent = 50f
                };
            }

            if (!_configLoadFailed)
            {
                SaveConfig();
            }
        }

        protected override void LoadDefaultConfig()
        {
            PrintWarning("Creating default ExtendedRecycler configuration file.");
            config = GetDefaultConfig();
            Config.WriteObject(config);
        }

        protected override void SaveConfig()
        {
            if (_configLoadFailed)
            {
                return;
            }

            Config.WriteObject(config);
        }

        #endregion

        #region Language

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Name"] = "Recycler",
                ["Pickup"] = "Recycler picked up.",
                ["Receive"] = "Recycler issued.",
                ["Disabled"] = "Recycler pickup is disabled.",
                ["Build"] = "You need building privilege here.",
                ["Damaged"] = "Recently damaged. Wait 30s before picking up.",
                ["NoCraft"] = "Recycler crafting is off. Buy one in /shop.",
                ["Owner"] = "Only the owner or teammates can pick this up.",
                ["Craft"] = "Not enough materials. Required for crafting:\n{0}",
                ["Permission"] = "No permission.",
                ["Claimed"] = "Recycler claimed. Remaining allowance: {0}.",
                ["LimitExceeded"] = "Crafting limit reached.",
                ["Balance"] = "Remaining allowance: {0}.",
                ["Unlimited"] = "Unlimited",
                ["OwnerOnly"] = "Only the owner can pick this up."
            }, this, "en");
        }

        private string PlayerLanguage(BasePlayer player)
        {
            var code = lang.GetLanguage(player.UserIDString) ?? "en";
            if (code.StartsWith("ru", System.StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", System.StringComparison.OrdinalIgnoreCase)) return code == "zh" ? "zh" : "zh-CN";
            return code;
        }

        private void message(BasePlayer player, string key, params object[] args)
        {
            if (player == null)
            {
                return;
            }
            
            var message = string.Format(lang.GetMessageByLanguage(key, this, PlayerLanguage(player)), args);
            player.ChatMessage(message);
        }

        #endregion

        #region Oxide Hooks

        private void OnEntityBuilt(Planner plan, GameObject go)
        {
            CheckDeploy(go.ToBaseEntity());
        }

        private void OnServerInitialized()
        {
            plugin = this;
            permission.RegisterPermission(permUse, this);
            permission.RegisterPermission(permUnlimited, this);
            permission.RegisterPermission(permVIP, this);
            CheckRecyclers();            
            LoadData();
			// ShowLogo();
        }

        private void OnHammerHit(BasePlayer player, HitInfo info)
        {
            CheckHit(player, info?.HitEntity);
        }

        private void Unload()
        {
            try
            {
                foreach (var comp in UnityEngine.Object.FindObjectsOfType<ExtendedRecyclerComponent>())
                {
                    comp?.DoDestroy();
                }

                if (config?.damage != null && config.damage.allowDamage)
                {
                    if (originalRecyclerProtection != null)
                    {
                        foreach (var recycler in UnityEngine.Object.FindObjectsOfType<Recycler>())
                        {
                            if (recycler != null && (IsRecycler(recycler.skinID) || recycler.baseProtection == recyclerProtection))
                            {
                                recycler.baseProtection = originalRecyclerProtection;
                            }
                        }
                    }

                    if (recyclerProtection != null)
                    {
                        UnityEngine.Object.Destroy(recyclerProtection);
                        recyclerProtection = null;
                    }
                }
            }
            finally
            {
                try
                {
                    SaveData();
                }
                finally
                {
                    plugin = null;
                }
            }
        }

        private void OnServerSave() => SaveData();

        #endregion

        #region Core

        private BaseEntity SpawnRecycler(Vector3 position, Quaternion rotation = default(Quaternion), ulong ownerID = 0)
        {
            var recycler = GameManager.server.CreateEntity(prefab, position, rotation);
            if (recycler == null)
            {
                return null;
            }

            recycler.skinID = skinID;
            recycler.OwnerID = ownerID;
            recycler.gameObject.AddComponent<ExtendedRecyclerComponent>();
            recycler.Spawn();

            return recycler;
        }

        private void CheckRecyclers()
        {
            if(config.damage.allowDamage)
            {
                recyclerProtection = ScriptableObject.CreateInstance<ProtectionProperties>();
                recyclerProtection.name = "ExtendedRecyclerProtection";
                recyclerProtection.Add(config.damage.reduceDamagePercent/100f); // Reduce damage from all types
            }

            foreach (var recycler in UnityEngine.Object.FindObjectsOfType<Recycler>())
            {
                if (IsRecycler(recycler.skinID) && recycler.GetComponent<ExtendedRecyclerComponent>() == null)
                {
                    if (config.damage.allowDamage && originalRecyclerProtection == null)
                        originalRecyclerProtection = recycler.baseProtection;

                    recycler.gameObject.AddComponent<ExtendedRecyclerComponent>();
                }
            }
        }

        private void GiveRecycler(BasePlayer player, bool pickup = false, bool free = false)
        {
            var item = CreateItem();
            if (item != null && player != null)
            {
                player.GiveItem(item);
                
                if(pickup)
                {
                    message(player, "Pickup");
                }
                else
                {
                    if(permission.UserHasPermission(player.UserIDString, permUnlimited) || free)
                    {
                        message(player, "Receive");
                    }
                    else
                    {
                        int remainingBalance = SpendFromBalance(player);
                        message(player, "Claimed", remainingBalance);
                    }
                }
            }
        }

        private void GiveRecycler(Vector3 position)
        {
            var item = CreateItem();
            item?.Drop(position, Vector3.down);
        }

        private Item CreateItem()
        {
            var item = ItemManager.CreateByName("box.repair.bench", 1, skinID);
            if (item != null)
            {
                item.name = plugin?.GetRecyclerName();
            }
           
            return item;
        }

        // Shop APIs create an unowned inventory item; they never spend crafting balance or give free items to a player.
        private Item CreateShopItem(string shortname, ulong skin)
        {
            return shortname == "box.repair.bench" && skin == skinID ? CreateItem() : null;
        }

        private bool IsShopItem(Item item, string shortname, ulong skin)
        {
            return item != null && shortname == "box.repair.bench" && skin == skinID
                && item.info?.shortname == shortname && item.skin == skin && item.blueprintTarget == 0 && item.instanceData == null
                && (item.name == GetRecyclerName() || item.name == "Recycler" || item.name == "分解机 / Recycler");
        }

        private string GetShopDisplayName(string shortname, ulong skinId, string userId)
        {
            if (shortname != "box.repair.bench" || skinId != skinID)
            {
                return null;
            }

            string code = string.IsNullOrEmpty(userId) ? "en" : (lang.GetLanguage(userId) ?? "en");
            if (code.StartsWith("zh", System.StringComparison.OrdinalIgnoreCase)) return "分解机";
            if (code.StartsWith("ru", System.StringComparison.OrdinalIgnoreCase)) return "Персональный переработчик";
            return "Personal Recycler";
        }

        private void CheckDeploy(BaseEntity entity)
        {
            if (entity == null)
            {
                return;
            }

            if (!IsRecycler(entity.skinID))
            {
                return;
            }

            var transform = entity.transform;
            BaseEntity recycler = SpawnRecycler(transform.position, transform.rotation, entity.OwnerID);
            entity.transform.position -= new Vector3(0, 3, 0);
            entity.SendNetworkUpdate();
            NextFrame(() =>
            {
                if (entity.IsValid() == true && entity.IsDestroyed == false)
                {
                    if (recycler.IsValid() && entity.HasParent())
						{
							recycler.SetParent(entity.GetParentEntity(), true, true);
						}
                    
                    entity.Kill();
                }
            });
        }

        private void CheckHit(BasePlayer player, BaseEntity entity)
        {
            if (entity == null)
            {
                return;
            }

            if (!IsRecycler(entity.skinID))
            {
                return;
            }

            NextFrame(() =>
            {
                if (entity.IsValid() == true)
                {
                    entity.GetComponent<ExtendedRecyclerComponent>()?.TryPickup(player);
                }
            });
        }

        [ChatCommand("recycler.craft")]
        private void Craft(BasePlayer player)
        {
            if (CanCraft(player))
            {
                GiveRecycler(player);
            }
        }
        
        [ChatCommand("recycler.balance")]
        private void Balance(BasePlayer player)
        {
            if (!permission.UserHasPermission(player.UserIDString, permUse))
            {
                message(player, "Permission");
                return;
            }

            string balance = GetBalance(player).ToString();

            if (permission.UserHasPermission(player.UserIDString, permUnlimited))
            {
                balance = lang.GetMessageByLanguage("Unlimited", this, PlayerLanguage(player));
            }

            message(player, "Balance", balance);
        }

        private bool CanCraft(BasePlayer player)
        {
            if (!config.craft.enabled)
            {
                message(player, "NoCraft");
                return false;
            }

            if (!permission.UserHasPermission(player.UserIDString, permUse))
            {
                message(player, "Permission");
                return false;
            }

            CheckEntry(player);

            if(!permission.UserHasPermission(player.UserIDString, permUnlimited) 
            && recData.Players[player.userID].Balance <= 0)
            {
                message(player, "LimitExceeded");
                return false;
            }

            var recipe = config.craft.cost;
            if (recipe == null)
            {
                return false;
            }

            var more = new Dictionary<string, int>();

            foreach (var component in recipe)
            {
                var name = component.Key;
                ItemDefinition def = ItemManager.FindItemDefinition(name);
                if (def == null)
                {
                    PrintError($"ExtendedRecycler craft recipe references unknown item shortname: '{name}'");
                    return false;
                }

                var has = player.inventory.GetAmount(def.itemid);
                var need = component.Value;
                if (has < component.Value)
                {
                    if (!more.ContainsKey(name))
                    {
                        more.Add(name, 0);
                    }

                    more[name] += need;
                }
            }

            if (more.Count == 0)
            {
                foreach (var item in recipe)
                {
                    ItemDefinition def = ItemManager.FindItemDefinition(item.Key);
                    if (def == null)
                    {
                        return false;
                    }

                    player.inventory.Take(null, def.itemid, item.Value);
                }

                return true;
            }
            else
            {
                var text = "";

                foreach (var item in more)
                {
                    text += $" * {item.Key} x{item.Value}\n";
                }

                message(player, "Craft", text);
                return false;
            }
        }

        #endregion

        #region Helpers

        private string GetRecyclerName()
        {
            return lang.GetMessage("Name", this);
        }

        private bool IsRecycler(ulong skin)
        {
            return skin != 0 && skin == skinID;
        }

        private void CheckEntry(BasePlayer player)
        {
            if (!recData.Players.ContainsKey(player.userID))
            {
                recData.Players.Add(player.userID, new PlayerData
                {
                    DisplayName = player.displayName,
                    Balance = config.craft.defaultBalance
                });
                if (permission.UserHasPermission(player.UserIDString, permVIP)) 
                {
                    recData.Players[player.userID].Balance = config.craft.VIPBalance;
                }
            }
        }

        private void CheckEntry(ulong playerId)
        {
            if (!recData.Players.ContainsKey(playerId))
            {
                recData.Players.Add(playerId, new PlayerData
                {
                    DisplayName = covalence.Players.FindPlayerById(playerId.ToString())?.Name ?? "NoName",
                    Balance = config.craft.defaultBalance
                });
                if (permission.UserHasPermission(playerId.ToString(), permVIP))
                {
                    recData.Players[playerId].Balance = config.craft.VIPBalance;
                }
            }
        }

        public int SpendFromBalance(BasePlayer player){
            CheckEntry(player);
            if(permission.UserHasPermission(player.UserIDString, permUnlimited)){ return 999; }

            recData.Players[player.userID].Balance -= 1;
            if(recData.Players[player.userID].Balance < 0){
                recData.Players[player.userID].Balance = 0;
            }

            return recData.Players[player.userID].Balance;
        }

        private void SetBalance(BasePlayer player, int newBalance)
        {
            CheckEntry(player);
            
            recData.Players[player.userID].Balance = newBalance;
        }

        private int AddBalance(BasePlayer player, int deposit)
        {
            CheckEntry(player);
            
            recData.Players[player.userID].Balance += deposit;

            return recData.Players[player.userID].Balance;
        }

        private int GetBalance(BasePlayer player)
        {
            CheckEntry(player);
            
            return recData.Players[player.userID].Balance;
        }
		
		private void ShowLogo()
        {
			Puts(" _______ __               _______        __                 __ __             ______ __           ©2024");
			Puts("|_     _|  |--.-----.    |    ___|.----.|__|.-----.-----.--|  |  |.--.--.    |      |  |--.---.-.-----.");
			Puts("  |   | |     |  -__|    |    ___||   _||  ||  -__|     |  _  |  ||  |  |    |   ---|     |  _  |  _  |");
			Puts("  |___| |__|__|_____|    |___|    |__|  |__||_____|__|__|_____|__||___  |    |______|__|__|___._|   __|");
			Puts("                         Extended Recycler v1.2.5                 |_____| thefriendlychap.co.za |__|");      
        }
        #endregion

        #region Command

        [ConsoleCommand("recycler.status")]
        private void ShopStatus(ConsoleSystem.Arg arg)
        {
            if (!arg.IsAdmin) return;
            arg.ReplyWith("craft_enabled=" + config.craft.enabled + " personal=" + config.pickup.personal
                + " owner_only=" + config.pickup.onlyOwner + " teammates=" + config.pickup.allowOwnerTeam + " item_skin=" + skinID);
        }

        [ConsoleCommand("recycler.give")]
        private void Cmd(ConsoleSystem.Arg arg)
        {
            if (arg.IsAdmin && arg.Args?.Length > 0)
            {
                var player = BasePlayer.Find(arg.GetString(0)) ?? BasePlayer.FindSleeping(arg.GetString(0));
                if (player == null)
                {
                    PrintWarning($"We can't find player with that name/ID! {arg.GetString(0)}");
                    return;
                }

                GiveRecycler(player, false, true);
            }
        }

        [ConsoleCommand("recycler.setbalance")]
        private void SetBalanceCMD(ConsoleSystem.Arg arg)
        {
            if (arg.IsAdmin && arg.Args?.Length > 1)
            {
                var player = BasePlayer.Find(arg.GetString(0)) ?? BasePlayer.FindSleeping(arg.GetString(0));
                if (player == null)
                {
                    PrintWarning($"We can't find player with that name/ID! {arg.GetString(0)}");
                    return;
                }

                int newBalance = 0;

                if (!int.TryParse(arg.GetString(1), out newBalance))
                {
                    PrintWarning($"{arg.GetString(1)} is not a valid number!");
                    return;
                }

                SetBalance(player, newBalance);
                Puts($"{arg.GetString(0)} current balance is " + newBalance + ".");
                //player.ChatMessage($"Your current recycler craft balance is " + newBalance + ".");
            }
        }

        [ConsoleCommand("rec_wipe")]
        private void ccmdPCWipe(ConsoleSystem.Arg arg)
        {
            if (arg.IsAdmin)
            {
                if (_dataLoadFailed)
                {
                    PrintError("ExtendedRecycler data is write-locked due to a load error; fix or remove the broken data file first.");
                    return;
                }

                recData = new RecyclersData();
                Puts("Extended Recycler wiped successfully.");
                SaveData();
            }
        }

        #endregion

        #region Data
        private void SaveData()
        {
            if (_dataLoadFailed || recData == null || data == null)
            {
                return;
            }

            try
            {
                data.WriteObject(recData);
            }
            catch (System.Exception ex)
            {
                PrintError("Failed saving ExtendedRecycler data: " + ex.Message);
            }
        }

        private void LoadData()
        {
            _dataLoadFailed = false;
            data = Interface.Oxide.DataFileSystem.GetFile("ExtendedRecycler");
            if (!Interface.Oxide.DataFileSystem.ExistsDatafile("ExtendedRecycler"))
            {
                recData = new RecyclersData();
                return;
            }

            try
            {
                recData = data.ReadObject<RecyclersData>();
                if (recData == null || recData.Players == null)
                {
                    _dataLoadFailed = true;
                    PrintError("ExtendedRecycler data file exists but deserialized to null; write-back locked to protect original save.");
                    recData = new RecyclersData();
                }
            }
            catch (System.Exception ex)
            {
                _dataLoadFailed = true;
                PrintError("Failed reading ExtendedRecycler data file; write-back locked to protect original save: " + ex.Message);
                recData = new RecyclersData();
            }
        }

        private class RecyclersData
        {
            public Dictionary<ulong, PlayerData> Players = new Dictionary<ulong, PlayerData>();
        }

        private class PlayerData
        {
            public string DisplayName = string.Empty;
            public int Balance = config.craft.defaultBalance;
        }

        #endregion

        #region Scripts

        private class ExtendedRecyclerComponent : MonoBehaviour
        {
            private Recycler recycler;

            private void Awake()
            {
                recycler = GetComponent<Recycler>();
                
                if(config.damage.allowDamage)
                {
                    recycler.baseProtection = plugin.recyclerProtection;
                }

                if (config.destroy.checkGround)
                {
                    InvokeRepeating("CheckGround", 5f, 5f);
                }
            }

            private void CheckGround()
            {
				if (recycler.HasParent())
					{
					CancelInvoke("CheckGround");
					return;
					}
                
                RaycastHit rhit;
                var cast = Physics.Raycast(recycler.transform.position + new Vector3(0, 0.1f, 0), Vector3.down,
                    out rhit, 4f, LayerMask.GetMask("Terrain", "Construction"));
                var distance = cast ? rhit.distance : 3f;

                if (distance > 0.2f)
                {
                    GroundMissing();
                }
            }

            private void GroundMissing()
            {
                recycler.Kill();

                if (config.destroy.destroyItem)
                {
                    plugin.GiveRecycler(recycler.transform.position);
                }

                foreach (var effect in config.destroy.effects)
                {
                    Effect.server.Run(effect, recycler.transform.position);
                }
            }

            public void TryPickup(BasePlayer player)
            {
                if (config.pickup.personal == false)
                {
                    plugin.message(player, "Disabled");
                    return;
                }

                if (config.pickup.privilege && !player.CanBuild())
                {
                    plugin.message(player, "Build");
                    return;
                }

                var ownerTeam = RelationshipManager.ServerInstance.FindTeam(player.currentTeam);
                bool isOwnerTeammate = config.pickup.allowOwnerTeam && player.currentTeam != 0 && ownerTeam != null && ownerTeam.members.Contains(recycler.OwnerID);
                if (config.pickup.onlyOwner && recycler.OwnerID != player.userID && !isOwnerTeammate)
                {
                    plugin.message(player, config.pickup.allowOwnerTeam ? "Owner" : "OwnerOnly");
                    return;
                }

                if (recycler.SecondsSinceDealtDamage < 30f)
                {
                    plugin.message(player, "Damaged");
                    return;
                }
                
                recycler.DropItems();
                recycler.Kill();
                plugin.GiveRecycler(player, true);
            }

            private void OnDestroy()
            {
                CancelInvoke("CheckGround");
            }

            public void DoDestroy()
            {
                CancelInvoke("CheckGround");
                Destroy(this);
            }
        }

        #endregion
    }
}
