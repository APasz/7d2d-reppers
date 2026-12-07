using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Reppers;

internal static class RepairPatches
{
    private static IReadOnlyDictionary<MethodBase, RepairAdapter> adapters = new Dictionary<MethodBase, RepairAdapter>();
    private static readonly Func<ItemInventoryData, EntityAlive> ReadHoldingEntity = BindReader<ItemInventoryData, EntityAlive>(nameof(ItemInventoryData.holdingEntity));
    private static readonly Func<ItemInventoryData, World> ReadWorld = BindReader<ItemInventoryData, World>(nameof(ItemInventoryData.world));
    internal static readonly MethodInfo CanUpgradeMethod = RequirePatchMethod(typeof(RepairPatches), nameof(CanUpgrade));

    internal static UpgradeBinding Binding { get; set; } = ModSettings.LoadDefault();

    internal static void Configure(IReadOnlyList<RepairAdapter> targets)
    {
        if (targets.Count == 0) throw new ArgumentException("At least one supported repair target is required.", nameof(targets));
        var bindings = new Dictionary<MethodBase, RepairAdapter>();
        foreach (RepairAdapter adapter in targets)
        {
            bindings.Add(adapter.ExecuteAction, adapter);
            bindings.Add(adapter.OnHoldingUpdate, adapter);
        }

        adapters = bindings;
    }

    internal static void Apply(Harmony harmony, IReadOnlyList<RepairAdapter> targets)
    {
        Configure(targets);
        var transpiler = new HarmonyMethod(RequirePatchMethod(typeof(ExecuteActionPatch), nameof(ExecuteActionPatch.Transpiler)));
        var prefix = new HarmonyMethod(RequirePatchMethod(typeof(HoldingUpdatePatch), nameof(HoldingUpdatePatch.Prefix)));
        foreach (RepairAdapter adapter in targets)
        {
            harmony.Patch(adapter.ExecuteAction, transpiler: transpiler);
            harmony.Patch(adapter.OnHoldingUpdate, prefix: prefix);
        }
    }

    private static MethodInfo RequirePatchMethod(Type type, string name)
    {
        return type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(type.FullName, name);
    }

    internal static Func<TSource, TValue> BindReader<TSource, TValue>(string name) where TSource : class
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        MemberInfo[] matches = typeof(TSource).GetMember(name, MemberTypes.Field | MemberTypes.Property, members);
        if (matches.Length == 0) throw new MissingMemberException(typeof(TSource).FullName, name);
        if (matches.Length != 1) throw new InvalidOperationException($"Ambiguous member: {typeof(TSource).FullName}.{name}.");

        FieldInfo? field = matches[0] as FieldInfo;
        PropertyInfo? property = matches[0] as PropertyInfo;
        MethodInfo? getter = property?.GetGetMethod(nonPublic: true);
        bool validField = field != null && !field.IsStatic && field.FieldType == typeof(TValue);
        bool validProperty = property != null && property.PropertyType == typeof(TValue) && property.GetIndexParameters().Length == 0
            && getter != null && !getter.IsStatic && !getter.ContainsGenericParameters;
        if (!validField && !validProperty)
        {
            throw new InvalidOperationException($"Expected a readable instance field or property of type {typeof(TValue).FullName}: {typeof(TSource).FullName}.{name}.");
        }

        // These inventory fields became properties in 3.x; bind their runtime shape before installing either hook.
        var method = new DynamicMethod($"Reppers_Read_{typeof(TSource).Name}_{name}", typeof(TValue),
            new[] { typeof(TSource) }, typeof(RepairPatches).Module, skipVisibility: true);
        ILGenerator code = method.GetILGenerator();
        code.Emit(OpCodes.Ldarg_0);
        if (field != null) code.Emit(OpCodes.Ldfld, field);
        else code.Emit(OpCodes.Callvirt, getter!);
        code.Emit(OpCodes.Ret);
        return (Func<TSource, TValue>)method.CreateDelegate(typeof(Func<TSource, TValue>));
    }

    internal static class ExecuteActionPatch
    {
        private static readonly FieldInfo LabelsField = typeof(CodeInstruction).GetField("labels", BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingFieldException(typeof(CodeInstruction).FullName, "labels");

        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            RepairAdapter adapter = adapters[__originalMethod];
            var code = new List<CodeInstruction>(instructions);
            int upgradeGateIndex = -1;
            int upgradeGateCount = 0;
            for (int index = 0; index < code.Count; index++)
            {
                if (code[index].opcode != OpCodes.Ldfld || !Equals(code[index].operand, adapter.UpgradeEnabledField))
                {
                    continue;
                }

                upgradeGateIndex = index;
                upgradeGateCount++;
            }

            if (upgradeGateCount != 1 || !IsUpgradeCondition(code, upgradeGateIndex))
            {
                throw new InvalidOperationException(
                    $"Reppers expected exactly one native upgrade condition in {__originalMethod.DeclaringType?.FullName}.{__originalMethod.Name}. Check game/mod compatibility.");
            }

            // Preserve the native repair-first flow and the tool's own upgrade restriction.
            code.InsertRange(upgradeGateIndex + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, CanUpgradeMethod),
            });
            return code;
        }

        private static bool IsUpgradeCondition(List<CodeInstruction> code, int fieldIndex)
        {
            int branchIndex = fieldIndex + 1;
            if (branchIndex < code.Count && IsStoreLocal(code[branchIndex].opcode))
            {
                int loadIndex = branchIndex + 1;
                if (loadIndex >= code.Count || !IsLoadLocal(code[loadIndex].opcode)
                    || LocalIndex(code[branchIndex]) != LocalIndex(code[loadIndex]))
                {
                    return false;
                }

                branchIndex = loadIndex + 1;
            }

            if (branchIndex >= code.Count
                || (code[branchIndex].opcode != OpCodes.Brfalse && code[branchIndex].opcode != OpCodes.Brfalse_S))
            {
                return false;
            }

            // A jump or exception boundary inside the condition could bypass the inserted check or change its stack.
            for (int index = fieldIndex + 1; index <= branchIndex; index++)
            {
                if (HasLabels(code[index]) || code[index].blocks.Count != 0) return false;
            }

            return true;
        }

        private static bool HasLabels(CodeInstruction instruction)
        {
            // UL's older Harmony exposes List<mscorlib.Label>, which cannot be referenced by a netstandard build.
            // Reflection here runs only while installing patches, never in a gameplay callback.
            return LabelsField.GetValue(instruction) is ICollection labels
                ? labels.Count != 0
                : throw new InvalidOperationException("Reppers encountered an invalid Harmony instruction label list.");
        }

        private static int LocalIndex(CodeInstruction instruction)
        {
            OpCode opCode = instruction.opcode;
            if (opCode == OpCodes.Stloc_0 || opCode == OpCodes.Ldloc_0) return 0;
            if (opCode == OpCodes.Stloc_1 || opCode == OpCodes.Ldloc_1) return 1;
            if (opCode == OpCodes.Stloc_2 || opCode == OpCodes.Ldloc_2) return 2;
            if (opCode == OpCodes.Stloc_3 || opCode == OpCodes.Ldloc_3) return 3;

            return instruction.operand switch
            {
                LocalVariableInfo local => local.LocalIndex,
                byte index => index,
                ushort index => index,
                int index when index >= 0 => index,
                _ => throw new InvalidOperationException("Reppers encountered an invalid local-variable operand in the upgrade condition."),
            };
        }

        private static bool IsStoreLocal(OpCode opCode)
        {
            return opCode == OpCodes.Stloc || opCode == OpCodes.Stloc_S
                || opCode == OpCodes.Stloc_0 || opCode == OpCodes.Stloc_1
                || opCode == OpCodes.Stloc_2 || opCode == OpCodes.Stloc_3;
        }

        private static bool IsLoadLocal(OpCode opCode)
        {
            return opCode == OpCodes.Ldloc || opCode == OpCodes.Ldloc_S
                || opCode == OpCodes.Ldloc_0 || opCode == OpCodes.Ldloc_1
                || opCode == OpCodes.Ldloc_2 || opCode == OpCodes.Ldloc_3;
        }
    }

    internal static class HoldingUpdatePatch
    {
        // Harmony resolves patch factories at installation/rebuild time, not during gameplay.
        internal static MethodInfo Prefix(MethodBase original)
        {
            return adapters[original].HoldingUpdatePrefix;
        }
    }

    internal static bool CanUpgrade(bool toolAllowsUpgrade, ItemActionData actionData)
    {
        return toolAllowsUpgrade
            && (!IsPrimaryLocalPlayer(actionData) || Binding.IsHeld);
    }

    private static bool IsPrimaryLocalPlayer(ItemActionData actionData)
    {
        return ReadHoldingEntity(actionData.invData) is EntityPlayerLocal player
            && ReferenceEquals(player, ReadWorld(actionData.invData).GetPrimaryPlayer());
    }
}
