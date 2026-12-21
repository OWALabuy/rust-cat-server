// Local PVE adaptation, 2026-09-22. Upstream: Clearshot, Farm Tools 1.2.3 (MIT).
// Changes: owner/team and building access checks; held seed/clone validation. See NOTICE.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Farm Tools", "Clearshot", "1.2.3")]
    [Description("Farming made easy. Take control of farming with binds.")]
    class FarmTools : CovalencePlugin
    {
        private PluginConfig _config;
        private Game.Rust.Libraries.Player _rustPlayer = Interface.Oxide.GetLibrary<Game.Rust.Libraries.Player>("Player");
        private List<ulong> _usedCommand = new List<ulong>();
        private Dictionary<ulong, float> _cooldown = new Dictionary<ulong, float>();
        private int _debrisLayerMask = LayerMask.GetMask("Debris");
        private int _deployedLayerMask = LayerMask.GetMask("Deployed");

        private const string PERM_CLONE = "farmtools.clone";
        private const string PERM_CLONE_ALL = "farmtools.clone.all";
        private const string PERM_HARVEST_ALL = "farmtools.harvest.all";
        private const string PERM_PLANT_ALL = "farmtools.plant.all";
        private const string PERM_GENES = "farmtools.genes";

        private string PlayerLanguage(BasePlayer player)
        {
            string code = lang.GetLanguage(player.UserIDString) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return code == "zh" ? "zh" : "zh-CN";
            return code;
        }

        private string Localized(BasePlayer player, string key) =>
            lang.GetMessageByLanguage(key, this, PlayerLanguage(player));

        private void SendChatMsg(BasePlayer pl, string msg, string prefix = null) =>
            _rustPlayer.Message(pl, msg, prefix != null ? prefix : Localized(pl, "ChatPrefix"), Convert.ToUInt64(_config.chatIconID), Array.Empty<object>());

        private void Init()
        {
            permission.RegisterPermission(PERM_CLONE, this);
            permission.RegisterPermission(PERM_CLONE_ALL, this);
            permission.RegisterPermission(PERM_HARVEST_ALL, this);
            permission.RegisterPermission(PERM_PLANT_ALL, this);
            permission.RegisterPermission(PERM_GENES, this);
        }

        private void ShowHelp(BasePlayer pl, bool bindings = false)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Localized(pl, "HelpTitle"));
            sb.AppendLine(Localized(pl, bindings ? "HelpBindings" : "Help"));
            sb.AppendLine(Localized(pl, bindings ? "HelpCloneBind" : "HelpClone"));

            if (permission.UserHasPermission(pl.UserIDString, PERM_CLONE_ALL))
                sb.AppendLine(Localized(pl, bindings ? "HelpCloneAllBind" : "HelpCloneAll"));

            if (permission.UserHasPermission(pl.UserIDString, PERM_HARVEST_ALL))
                sb.AppendLine(Localized(pl, bindings ? "HelpHarvestAllBind" : "HelpHarvestAll"));

            if (permission.UserHasPermission(pl.UserIDString, PERM_PLANT_ALL))
                sb.AppendLine(Localized(pl, bindings ? "HelpPlantAllBind" : "HelpPlantAll"));

            if (permission.UserHasPermission(pl.UserIDString, PERM_GENES))
                sb.AppendLine(Localized(pl, bindings ? "HelpGenesBind" : "HelpGenes"));

            SendChatMsg(pl, sb.ToString(), "");
        }

        #region Commands
        [Command("farmtools")]
        private void FarmToolsCommand(IPlayer player, string command, string[] args)
        {
            if (player.IsServer) return;
            BasePlayer pl = player.Object as BasePlayer;
            if (pl == null) return;

            ShowHelp(pl, args.Length > 0 && args[0] == "bind");
        }

        [Command("farmtools.clone", "clone")]
        private void CloneCommand(IPlayer player, string command, string[] args)
        {
            if (player.IsServer) return;
            BasePlayer pl = player.Object as BasePlayer;
            if (pl == null) return;

            if (!player.HasPermission(PERM_CLONE))
            {
                SendChatMsg(pl, string.Format(Localized(pl, "NoPerms"), command));
                return;
            }

            if (!_usedCommand.Contains(pl.userID)) _usedCommand.Add(pl.userID);

            RaycastHit hit;
            if (Physics.Raycast(pl.eyes.HeadRay(), out hit, 4f))
            {
                Collider[] hitColliders = new Collider[5];
                int numColliders = Physics.OverlapSphereNonAlloc(hit.point, 0.65f, hitColliders, _debrisLayerMask);
                for (int i = 0; i < numColliders; i++)
                {
                    GrowableEntity growableEntity = hitColliders[i]?.gameObject?.GetComponent<GrowableEntity>();
                    if (growableEntity != null && CanUseFarmEntity(pl, growableEntity.GetParentEntity() ?? growableEntity))
                    {
                        growableEntity.TakeClones(pl);
                        break;
                    }
                }
            }
        }

        [Command("farmtools.cloneall", "cloneall")]
        private void CloneAllCommand(IPlayer player, string command, string[] args)
        {
            if (player.IsServer) return;
            BasePlayer pl = player.Object as BasePlayer;
            if (pl == null) return;

            if (!player.HasPermission(PERM_CLONE_ALL))
            {
                SendChatMsg(pl, string.Format(Localized(pl, "NoPerms"), command));
                return;
            }

            if (!_usedCommand.Contains(pl.userID)) _usedCommand.Add(pl.userID);

            PlanterBox planter = EyeTraceToEntity(pl, 4f, _deployedLayerMask) as PlanterBox;
            if (planter == null) return;

            foreach (BaseEntity baseEntity in planter.children.ToList())
            {
                if (baseEntity == null) continue;
                GrowableEntity growableEntity = baseEntity as GrowableEntity;
                if (growableEntity == null) continue;
                growableEntity.TakeClones(pl);
            }
        }

        [Command("farmtools.harvestall", "harvestall")]
        private void HarvestAllCommand(IPlayer player, string command, string[] args)
        {
            if (player.IsServer) return;
            BasePlayer pl = player.Object as BasePlayer;
            if (pl == null) return;

            if (!player.HasPermission(PERM_HARVEST_ALL))
            {
                SendChatMsg(pl, string.Format(Localized(pl, "NoPerms"), command));
                return;
            }

            if (!_usedCommand.Contains(pl.userID)) _usedCommand.Add(pl.userID);

            PlanterBox planter = EyeTraceToEntity(pl, 4f, _deployedLayerMask) as PlanterBox;
            if (planter == null) return;

            foreach (BaseEntity baseEntity in planter.children.ToList())
            {
                if (baseEntity == null) continue;
                GrowableEntity growableEntity = baseEntity as GrowableEntity;
                if (growableEntity == null) continue;

                if (growableEntity.State == PlantProperties.State.Dying)
                    growableEntity.RemoveDying(pl);
                else
                    growableEntity.PickFruit(pl);
            }
        }

        [Command("farmtools.plantall", "plantall")]
        private void PlantAllCommand(IPlayer player, string command, string[] args)
        {
            if (player.IsServer) return;
            BasePlayer pl = player.Object as BasePlayer;
            if (pl == null) return;

            if (!player.HasPermission(PERM_PLANT_ALL))
            {
                SendChatMsg(pl, string.Format(Localized(pl, "NoPerms"), command));
                return;
            }

            if (!_usedCommand.Contains(pl.userID)) _usedCommand.Add(pl.userID);

            Planner planner = pl.GetHeldEntity() as Planner;
            if (planner == null) return;
            var heldItem = planner.GetItem();
            if (heldItem == null || !(heldItem.info.shortname.StartsWith("seed.") || heldItem.info.shortname.StartsWith("clone."))) return;
            if (planner.GetDeployable() == null) return;

            PlanterBox planter = EyeTraceToEntity(pl, 4f, _deployedLayerMask) as PlanterBox;
            if (planter == null) return;

            /****************************************************************************
            *                                                                           *
            * Credits to: Auto Plant by rostov114 (https://umod.org/plugins/auto-plant) *
            *                                                                           *
            ****************************************************************************/

            Construction construction = PrefabAttribute.server.Find<Construction>(planner.GetDeployable().prefabID);
            List<Construction.Target> targets = Facepunch.Pool.Get<List<Construction.Target>>();
            foreach (Socket_Base socket in PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID).Where(x => x.female))
            {
                Vector3 pos = planter.transform.TransformPoint(socket.worldPosition);
                Construction.Target target = new Construction.Target();

                target.entity = planter;
                target.ray = new Ray(pos + Vector3.up * 1.0f, Vector3.down);
                target.onTerrain = false;
                target.position = pos;
                target.normal = Vector3.up;
                target.rotation = new Vector3();
                target.player = pl;
                target.valid = true;
                target.socket = socket;
                target.buildingBlocked = true;

                Socket_Base maleSocket = construction.allSockets.Where(x => x.male).FirstOrDefault();
                if (maleSocket == null) continue;
                var placement = maleSocket.DoPlacement(target);
                if (!maleSocket.CheckSocketMods(ref placement))
                    continue;

                targets.Add(target);
            }

            foreach (Construction.Target target in targets)
            {
                planner.DoBuild(target, construction);
            }

            Facepunch.Pool.FreeUnmanaged(ref targets);
            // end credits
        }

        [Command("farmtools.genes", "genes")]
        private void GenesCommand(IPlayer player, string command, string[] args)
        {
            if (player.IsServer) return;
            BasePlayer pl = player.Object as BasePlayer;
            if (pl == null) return;

            if (!player.HasPermission(PERM_GENES))
            {
                SendChatMsg(pl, string.Format(Localized(pl, "NoPerms"), command));
                return;
            }

            if (IsPlayerOnCooldown(pl)) return;
            if (!_usedCommand.Contains(pl.userID)) _usedCommand.Add(pl.userID);

            BaseEntity entity = EyeTraceToEntity(pl, 4f, _deployedLayerMask);
            PlanterBox planter = entity as PlanterBox;
            if (planter != null)
            {
                Dictionary<string, List<string>> genes = new Dictionary<string, List<string>>();
                foreach (BaseEntity baseEntity in planter.children.ToList())
                {
                    if (baseEntity == null) continue;
                    GrowableEntity growableEntity = baseEntity as GrowableEntity;
                    if (growableEntity == null || growableEntity.State == PlantProperties.State.Dying) continue;

                    string g = "";
                    string itemName = growableEntity.SourceItemDef.displayName.english;
                    if (!genes.ContainsKey(itemName))
                    {
                        genes.Add(itemName, new List<string>());
                    }

                    foreach (GrowableGene gene in growableEntity.Genes.Genes)
                    {
                        g += gene.GetDisplayCharacter();
                    }

                    if (!genes[itemName].Contains(g))
                    {
                        genes[itemName].Add(g);
                    }
                }

                GiveGenesNote(pl, genes, Localized(pl, "PlanterGenes"));
                return;
            }

            StorageContainer container = entity as StorageContainer;
            if (container != null)
            {
                Dictionary<string, List<string>> genes = new Dictionary<string, List<string>>();
                foreach (Item i in container.inventory.itemList)
                {
                    if (i.info.amountType != ItemDefinition.AmountType.Genetics || i?.instanceData?.dataInt == null) continue;

                    string g = "";
                    string itemName = i.info.displayName.english;
                    if (!genes.ContainsKey(itemName))
                    {
                        genes.Add(itemName, new List<string>());
                    }

                    GrowableGenes growGenes = new GrowableGenes();
                    GrowableGeneEncoding.DecodeIntToGenes(i.instanceData.dataInt, growGenes);
                    foreach (GrowableGene gene in growGenes.Genes)
                    {
                        g += gene.GetDisplayCharacter();
                    }

                    if (!genes[itemName].Contains(g))
                    {
                        genes[itemName].Add(g);
                    }
                }

                GiveGenesNote(pl, genes, Localized(pl, "ContainerGenes"));
                return;
            }

            SendChatMsg(pl, Localized(pl, "InvalidGeneEntity"));
        }
        #endregion

        #region Hooks
        private void OnUserDisconnected(IPlayer player)
        {
            BasePlayer pl = player.Object as BasePlayer;
            if (pl == null) return;

            _usedCommand.Remove(pl.userID);
            _cooldown.Remove(pl.userID);
        }

        private void CanTakeCutting(BasePlayer pl, GrowableEntity plant)
        {
            if (permission.UserHasPermission(pl.UserIDString, PERM_CLONE) || permission.UserHasPermission(pl.UserIDString, PERM_CLONE_ALL))
            {
                if (!_usedCommand.Contains(pl.userID))
                {
                    ShowHelp(pl);
                    _usedCommand.Add(pl.userID);
                }
            }
        }
        #endregion

        #region Helpers
        public bool IsPlayerOnCooldown(BasePlayer pl)
        {
            if (_cooldown.ContainsKey(pl.userID) && Time.realtimeSinceStartup < _cooldown[pl.userID])
            {
                SendChatMsg(pl, string.Format(Localized(pl, "CommandCooldown"), Math.Ceiling(_cooldown[pl.userID] - Time.realtimeSinceStartup)));
                return true;
            }
            return false;
        }

        private void GiveGenesNote(BasePlayer pl, Dictionary<string, List<string>> genes, string title)
        {
            if (genes.Count < 1)
            {
                SendChatMsg(pl, Localized(pl, "InvalidGeneEntity"));
                return;
            }

            Item item = ItemManager.CreateByName("note");
            item.text = $"{title}\n\n";
            foreach (KeyValuePair<string, List<string>> i in genes)
            {
                item.text += i.Key + "\n";
                foreach (string gene in i.Value)
                {
                    item.text += gene + "\n";
                }
                item.text += "\n";
            }

            if (_config.printGenesToConsole)
                pl.ConsoleMessage(item.text);

            pl.GiveItem(item, BaseEntity.GiveItemReason.PickedUp);
            SendChatMsg(pl, Localized(pl, "GeneNote"));
            _cooldown[pl.userID] = Time.realtimeSinceStartup + _config.geneCooldown;
        }

        private bool CanUseFarmEntity(BasePlayer player, BaseEntity entity)
        {
            if (player == null || entity == null || entity.OwnerID == 0 || !player.CanBuild()) return false;
            if (entity.OwnerID == player.userID) return true;
            var team = RelationshipManager.ServerInstance.FindTeam(player.currentTeam);
            return team != null && team.members.Contains(entity.OwnerID);
        }

        private BaseEntity EyeTraceToEntity(BasePlayer pl, float distance, int mask = ~0)
        {
            RaycastHit hit;
            var entity = Physics.Raycast(pl.eyes.HeadRay(), out hit, distance, mask) ? hit.GetEntity() : null;
            return entity != null && CanUseFarmEntity(pl, entity) ? entity : null;
        }
        #endregion

        #region Config
        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["ChatPrefix"] = $"<color=#00a7fe>[{Title}]</color>",
                ["NoPerms"] = "<size=12>You do not have permission to use <color=#00a7fe>{0}</color>!</size>",
                ["HelpTitle"] = $"<size=16><color=#00a7fe>{Title}</color> Help</size>\n",
                ["Help"] = "Aim at your or a teammate's planter; building privilege is required. /farmtools bind shows key bindings.",
                ["HelpClone"] = "/clone: take one clone.",
                ["HelpCloneAll"] = "/cloneall: clone the planter.",
                ["HelpHarvestAll"] = "/harvestall: harvest the planter and clear dying crops.",
                ["HelpPlantAll"] = "/plantall: fill empty slots with held seeds/clones.",
                ["HelpGenes"] = "/genes: make a gene note.",
                ["HelpBindings"] = "F1: bind <key> <command>",
                ["HelpCloneBind"] = "farmtools.clone",
                ["HelpCloneAllBind"] = "farmtools.cloneall",
                ["HelpHarvestAllBind"] = "farmtools.harvestall",
                ["HelpPlantAllBind"] = "farmtools.plantall",
                ["HelpGenesBind"] = "farmtools.genes",
                ["PlanterGenes"] = "][ Planter Genes ][",
                ["ContainerGenes"] = "][ Container Genes ][",
                ["GeneNote"] = "A note with genes has been added to your inventory.\n\nGenes can also be copied from the F1 console with <color=#00a7fe>console.copy</color>.",
                ["InvalidGeneEntity"] = "Unable to find genes! Look at a <color=#00a7fe>Planter Box</color> or <color=#00a7fe>Storage Container</color> and try again.",
                ["CommandCooldown"] = "Please wait <color=#00a7fe>{0}s</color>!"
            }, this);
        }

        protected override void LoadDefaultConfig()
        {
            Config.WriteObject(GetDefaultConfig(), true);
        }

        private PluginConfig GetDefaultConfig()
        {
            return new PluginConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            _config = Config.ReadObject<PluginConfig>();
            Config.WriteObject(_config, true);
        }

        private class PluginConfig
        {
            public string chatIconID = "0";
            public bool printGenesToConsole = true;
            public float geneCooldown = 10;
        }
        #endregion
    }
}