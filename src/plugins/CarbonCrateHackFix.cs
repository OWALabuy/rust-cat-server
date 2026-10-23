using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using API.Hooks;
using Patch = HarmonyLib.Patch;
using Carbon.Hooks;
using HarmonyLib;

namespace Oxide.Plugins
{
    [Info("CarbonCrateHackFix", "OWALabuy", "0.1.4")]
    [Description("Fingerprint-scoped process fix for Carbon's outdated CanHackCrate insertion point.")]
    public sealed class CarbonCrateHackFix : RustPlugin
    {
        // Independent implementation for the installed Carbon/Rust pair. No upstream code copied.
        // This owner deliberately differs from Carbon's plugin AutoPatch/default Harmony owners.
        private const string Owner = "rustpve.compat.crate-hack-stack.v1";
        private const string BadOwner = "d5fb6bc124da4ddb83891c9560f521f1";
        private const string RpcModule = "616082a0-36f4-4680-a1ab-efc5766796cc";
        private const string BadModule = "23b2ae89-2eab-45a9-b58e-c0254b0a2e7f";
        private const string RpcHash = "46b5486e7e1e6c615da7f6c8917c17847d3454ace3c1cd8189540bbbfd610902";
        private const string RpcInstructionsHash = "451f5b4f52e72ba338e586b75e18fbad85bee4720363d623537db0b25a25c202";
        // Carbon.Startup's Publicizer.AssemblyCSharp.InjectIPlayer appends BasePlayer.IPlayer
        // before loading the module. Later field RIDs shift by one while its MVID stays;
        // live diagnostics confirm only these three RPC operands differ from the PE file.
        private const string RuntimeRpcHash = "7c7c9554ec35d1725f43f29573302c22b46689d331b820a115ae2dda6386b5a6";
        private const string RuntimeRpcInstructionsHash = "cd34aecc74c58e07d4483ffc80136c464a66019715f4b53d824bfc0cd7723493";
        // Revalidated after Carbon regenerated its hook assembly on 2026-10-23.
        // Its new identifier/module still emits the same unsafe insertion at index 7.
        private const string BadHash = "53c3629269e3ef6f2a93f34d57f82caa329bef2e8a9bb5e770f709de4fefdea1";
        private const string BadType = "Carbon.Hooks.Category_Player+Player_HackableLockedCrate+Player_HackableLockedCrate_d5fb6bc124da4ddb83891c9560f521f1";
        private static readonly MethodInfo Rpc = AccessTools.Method(typeof(HackableLockedCrate), "RPC_Hack", new[] { typeof(BaseEntity.RPCMessage) });
        // Read-only lookup of the exact current definition; scanning old loaded assemblies
        // could mistake an obsolete definition for the replacement selected by Carbon.
        private static readonly FieldInfo DefinitionField = AccessTools.Field(typeof(HookEx), "_patchMethod");
        private string outcome = "not checked";

        private static string Fingerprint(MethodBase method)
        {
            byte[] bytes = method?.GetMethodBody()?.GetILAsByteArray();
            if (bytes == null) return "missing";
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
        private static string InstructionText(IList<CodeInstruction> code)
        {
            var labels = new Dictionary<Label, int>();
            for (int i = 0; i < code.Count; i++) foreach (var label in code[i].labels) labels[label] = i;
            var text = new StringBuilder();
            for (int i = 0; i < code.Count; i++)
            {
                var instruction = code[i]; var operand = instruction.operand;
                text.Append(i).Append(':').Append(instruction.opcode.Name).Append(' ');
                if (operand is Label branch) text.Append('@').Append(labels[branch]);
                else if (operand is Label[] targets) foreach (var target in targets) text.Append('@').Append(labels[target]).Append(',');
                else if (operand is MemberInfo member) text.Append(member.Module.ModuleVersionId).Append('/').Append(member.MetadataToken.ToString("x8")).Append(' ').Append(member.DeclaringType?.FullName).Append(' ').Append(member);
                else if (operand is LocalVariableInfo local) text.Append(local.LocalIndex).Append(' ').Append(local.LocalType.FullName);
                else text.Append(operand);
                foreach (var block in instruction.blocks) text.Append(' ').Append(block.blockType).Append(' ').Append(block.catchType?.FullName);
                text.Append('\n');
            }
            return text.ToString();
        }
        private static string TextHash(string text)
        {
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }
        private static HookEx CurrentHook()
        {
            var manager = Carbon.Community.Runtime?.HookManager;
            if (manager == null) return null;
            var hooks = manager.LoadedDynamicHooks.OfType<HookEx>().Where(h => h.HookName == "CanHackCrate" && h.TargetType == typeof(HackableLockedCrate) && h.TargetMethod == "RPC_Hack").ToArray();
            if (hooks.Length > 1) throw new InvalidOperationException("Ambiguous Carbon CanHackCrate definitions");
            return hooks.SingleOrDefault();
        }
        private static MethodInfo DefinitionMethod(HookEx hook)
            => hook == null ? null : (DefinitionField?.GetValue(hook) as TypeInfo)?.GetMethod("Transpiler", BindingFlags.Public | BindingFlags.Static);
        private static bool IsBadDefinition(MethodInfo method)
        {
            if (method?.DeclaringType?.FullName != BadType || method.Name != "Transpiler" || method.Module.ModuleVersionId.ToString() != BadModule) return false;
            var attribute = method.GetCustomAttributesData().SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.IteratorStateMachineAttribute");
            var state = attribute?.ConstructorArguments[0].Value as Type;
            return DefinitionTuple(method.Module.ModuleVersionId.ToString(), method.DeclaringType.FullName,
                Fingerprint(state?.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)));
        }
        private static bool DefinitionTuple(string module, string type, string hash)
            => module == BadModule && type == BadType && hash == BadHash;
        private static bool NativeTuple(string module, string raw, string instructions)
            => module == RpcModule && ((raw == RpcHash && instructions == RpcInstructionsHash) ||
                (raw == RuntimeRpcHash && instructions == RuntimeRpcInstructionsHash));
        private static bool NativeMatches()
        {
            if (Rpc == null || Rpc.Module.ModuleVersionId.ToString() != RpcModule) return false;
            string raw = Fingerprint(Rpc);
            if (raw != RpcHash && raw != RuntimeRpcHash) return false;
            return NativeTuple(Rpc.Module.ModuleVersionId.ToString(), raw, TextHash(InstructionText(PatchProcessor.GetOriginalInstructions(Rpc))));
        }
        private static string Implementation(Type type)
        {
            // Resolve operands instead of hashing metadata tokens: changed helper code,
            // lambda bodies and same-length string constants must reject old owners.
            var text = new StringBuilder();
            foreach (var t in new[] { type }.Concat(type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)).OrderBy(t => t.FullName))
            foreach (var method in t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(t.GetConstructors(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)).OrderBy(m => m.ToString()))
            {
                text.Append(t.FullName).Append(method.ToString());
                var code = PatchProcessor.GetOriginalInstructions(method); var labels = new Dictionary<Label, int>();
                for (int i = 0; i < code.Count; i++) foreach (var label in code[i].labels) labels[label] = i;
                foreach (var instruction in code)
                {
                    text.Append('|').Append(instruction.opcode.Value).Append(':');
                    var operand = instruction.operand;
                    if (operand is Label label) text.Append(labels[label]);
                    else if (operand is Label[] targets) foreach (var target in targets) text.Append(labels[target]).Append(',');
                    else if (operand is MemberInfo member) text.Append(member.DeclaringType?.FullName).Append(member.ToString());
                    else if (operand is LocalVariableInfo local) text.Append(local.LocalIndex).Append(local.LocalType.FullName);
                    else text.Append(operand);
                    foreach (var block in instruction.blocks) text.Append(block.blockType).Append(block.catchType?.FullName);
                }
            }
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())));
        }
        private static Patch[] Transpilers() => Harmony.GetPatchInfo(Rpc)?.Transpilers.ToArray() ?? new Patch[0];
        private static bool SameShim(Patch patch)
        {
            var method = AccessTools.Method(typeof(CarbonCrateHackFix), nameof(EntryShim));
            return patch.owner == Owner && patch.priority == Priority.First && patch.before.Contains(BadOwner) &&
                patch.PatchMethod.IsStatic && patch.PatchMethod.DeclaringType.FullName == method.DeclaringType.FullName &&
                patch.PatchMethod.Name == method.Name && Fingerprint(patch.PatchMethod) == Fingerprint(method) && Implementation(patch.PatchMethod.DeclaringType) == Implementation(method.DeclaringType);
        }
        private static bool BadCurrent(HookEx hook) => hook != null && hook.Identifier == BadOwner && IsBadDefinition(DefinitionMethod(hook));
        private static void CheckChain(Patch[] patches)
        {
            var shims = patches.Where(p => p.owner == Owner).ToArray();
            var bad = patches.Where(p => p.owner == BadOwner).ToArray();
            if (shims.Length > 1 || shims.Any(p => !SameShim(p)) || bad.Length > 1 || bad.Any(p => !IsBadDefinition(p.PatchMethod)) ||
                patches.Any(p => p.owner != Owner && p.owner != BadOwner))
                throw new InvalidOperationException("Unknown or duplicate RPC_Hack transpiler; no patch ownership changed");
        }
        private static bool SameInput(IList<CodeInstruction> actual, IList<CodeInstruction> original)
        {
            if (actual.Count != original.Count) return false;
            var aLabels = new Dictionary<Label, int>(); var bLabels = new Dictionary<Label, int>();
            for (int i = 0; i < actual.Count; i++)
            {
                foreach (var label in actual[i].labels) aLabels[label] = i;
                foreach (var label in original[i].labels) bLabels[label] = i;
            }
            for (int i = 0; i < actual.Count; i++)
            {
                var a = actual[i]; var b = original[i];
                if (a.opcode != b.opcode || a.blocks.Count != b.blocks.Count) return false;
                if (a.operand is Label al && b.operand is Label bl)
                { if (!aLabels.TryGetValue(al, out int ai) || !bLabels.TryGetValue(bl, out int bi) || ai != bi) return false; }
                else if (!Equals(a.operand, b.operand)) return false;
            }
            return true;
        }
        private static IEnumerable<CodeInstruction> EntryShim(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = instructions.ToList();
            if (__originalMethod != Rpc || !NativeMatches()) return code;
            var hook = CurrentHook(); var patches = Transpilers();
            // Keep old registered bad IL valid during a platform definition transition;
            // once the bad registration is gone, a corrected definition gets no NOPs.
            bool registeredBad = patches.Any(p => p.owner == BadOwner && IsBadDefinition(p.PatchMethod));
            if (!registeredBad && !BadCurrent(hook)) return code;
            CheckChain(patches);
            if (!SameInput(code, PatchProcessor.GetOriginalInstructions(Rpc)))
                throw new InvalidOperationException("RPC_Hack input changed before compatibility shim");
            // Original instruction 4 is the empty-stack branch target AFTER the
            // IsBeingHacked early return. Carbon's x++ == 7 now lands there. Its own
            // MoveLabelsFrom preserves the branch; no hook or native operation is added.
            return new[] { new CodeInstruction(OpCodes.Nop), new CodeInstruction(OpCodes.Nop), new CodeInstruction(OpCodes.Nop) }.Concat(code);
        }
        private static void VerifyRecovered(HookEx hook)
        {
            if (!ReferenceEquals(CurrentHook(), hook) || !BadCurrent(hook) || !NativeMatches()) throw new InvalidOperationException("Platform changed during hook recovery");
            var patches = Transpilers(); CheckChain(patches);
            if (patches.Count(p => p.owner == Owner) != 1 || patches.Count(p => p.owner == BadOwner) != 1) throw new InvalidOperationException("Expected exactly one shim and one Carbon hook");
            var code = PatchProcessor.GetCurrentInstructions(Rpc);
            if (code.Take(3).Any(i => i.opcode != OpCodes.Nop) || code.Count(i => i.opcode == OpCodes.Call && i.operand is MethodInfo m && m.DeclaringType?.FullName == "Carbon.HookCaller" && m.Name == "CallStaticHook") != 1)
                throw new InvalidOperationException("Recovered hook emission is not single-call");
        }
        private void OnServerInitialized() => Recover();
        private void Recover()
        {
            try
            {
                var hook = CurrentHook();
                if (!NativeMatches() || !BadCurrent(hook)) { outcome = "fingerprint mismatch or platform corrected; no installation"; Puts(outcome); return; }
                var patches = Transpilers(); CheckChain(patches);
                if (patches.All(p => p.owner != BadOwner) && hook.Status != HookState.Failure)
                { outcome = "not recovering an inactive or healthy unsubscribed hook"; Puts(outcome); return; }
                if (patches.All(p => p.owner != Owner))
                {
                    var shim = new HarmonyMethod(AccessTools.Method(typeof(CarbonCrateHackFix), nameof(EntryShim))) { priority = Priority.First, before = new[] { BadOwner } };
                    new Harmony(Owner).Patch(Rpc, transpiler: shim);
                }
                patches = Transpilers(); CheckChain(patches);
                if (patches.All(p => p.owner != BadOwner))
                {
                    if (hook.IsInstalled) throw new InvalidOperationException("Carbon reports installed but exact transpiler is absent");
                    if (!hook.ApplyPatch()) throw new InvalidOperationException("Carbon hook recovery failed: " + hook.LastError);
                }
                else
                {
                    // Rebuild the exact existing registration without adding another
                    // transpiler; only then repair Carbon's stale FAILURE bookkeeping.
                    new Harmony(Owner).CreateProcessor(Rpc).Patch();
                }
                VerifyRecovered(hook);
                hook.SetStatus(HookState.Success, null);
                outcome = "recovered; one process-level shim retained while required"; Puts(outcome);
            }
            catch (Exception ex) { outcome = "not recovered: " + ex.Message; PrintError(outcome); }
        }
        private void Unload()
        {
            try
            {
                var patches = Transpilers();
                if (!patches.Any(p => p.owner == Owner)) return;
                if (patches.Where(p => p.owner == Owner).Any(p => !SameShim(p))) { PrintWarning("Unknown shim owner retained; manual review required"); return; }
                // Removing our owner while the bad definition can be subscribed again
                // would rebuild invalid IL. Retain ONLY static method/metadata: no plugin
                // instance, timer, delegate closure or game object crosses reload.
                if (BadCurrent(CurrentHook()) || patches.Any(p => p.owner == BadOwner && IsBadDefinition(p.PatchMethod)))
                { Puts("Process-level CanHackCrate shim retained; plugin unload does not remove the still-required fix"); return; }
                new Harmony(Owner).UnpatchAll(Owner);
                Puts("Platform no longer requires compatibility shim; owner removed");
            }
            catch (Exception ex) { PrintError("Compatibility shim retained after unload check: " + ex.Message); }
        }
        [ConsoleCommand("cratehackfix.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            try
            {
                var hook = CurrentHook(); var patches = Transpilers();
                arg.ReplyWith("NativeMatch=" + NativeMatches() + " BadDefinitionMatch=" + BadCurrent(hook) +
                    " Shim=" + patches.Count(p => p.owner == Owner) + " CarbonTranspiler=" + patches.Count(p => p.owner == BadOwner) +
                    " CarbonState=" + hook?.Status + " Installed=" + hook?.IsInstalled + " ProcessRetained=" + patches.Any(p => p.owner == Owner) + " Result=" + outcome);
            }
            catch (Exception ex) { arg.ReplyWith("Compatibility diagnostics failed: " + ex.Message); }
        }
        [ConsoleCommand("cratehackfix.native")]
        private void NativeStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            try
            {
                if (Rpc == null)
                {
                    arg.ReplyWith("RPC=missing Expected=HackableLockedCrate.RPC_Hack(BaseEntity.RPCMessage) TypeSource=" + typeof(HackableLockedCrate).Assembly.Location + " ExpectedMVID=" + RpcModule + " ExpectedRawHash=" + RpcHash);
                    return;
                }
                var bytes = Rpc.GetMethodBody()?.GetILAsByteArray();
                var code = PatchProcessor.GetOriginalInstructions(Rpc);
                var text = InstructionText(code);
                var reply = new StringBuilder();
                reply.AppendLine("RPC=" + Rpc?.DeclaringType?.FullName + "." + Rpc?.Name + " Token=" + Rpc?.MetadataToken.ToString("x8") +
                    " Assembly=" + Rpc?.Module.Assembly.FullName + " Module=" + Rpc?.Module.Name + " Source=" + Rpc?.Module.Assembly.Location);
                reply.AppendLine("MVID=" + Rpc?.Module.ModuleVersionId + " ExpectedMVID=" + RpcModule + " RawHash=" + Fingerprint(Rpc) + " ExpectedRawHash=" + RpcHash +
                    " Bytes=" + bytes?.Length + " ExpectedBytes=88 Instructions=" + code.Count + " ExpectedInstructions=32 InstructionsHash=" + TextHash(text) + " ExpectedInstructionsHash=" + RpcInstructionsHash +
                    " RuntimeRawHash=" + RuntimeRpcHash + " RuntimeInstructionsHash=" + RuntimeRpcInstructionsHash);
                reply.AppendLine("RawIL=" + (bytes == null ? "missing" : BitConverter.ToString(bytes).Replace("-", "")));
                reply.AppendLine(text);
                var hook = CurrentHook();
                var definition = DefinitionMethod(hook);
                var iterator = definition?.GetCustomAttributesData().SingleOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.IteratorStateMachineAttribute")?.ConstructorArguments[0].Value as Type;
                reply.AppendLine("DefinitionOwner=" + hook?.Identifier + " ExpectedOwner=" + BadOwner + " DefinitionType=" + definition?.DeclaringType?.FullName +
                    " DefinitionMVID=" + definition?.Module.ModuleVersionId + " ExpectedDefinitionMVID=" + BadModule +
                    " IteratorHash=" + Fingerprint(iterator?.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) + " ExpectedIteratorHash=" + BadHash);
                arg.ReplyWith(reply.ToString());
            }
            catch (Exception ex) { arg.ReplyWith("Native diagnostics failed: " + ex.Message); }
        }
        [ConsoleCommand("cratehackfix.retry")]
        private void Retry(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            Recover(); Status(arg);
        }
    }
}
