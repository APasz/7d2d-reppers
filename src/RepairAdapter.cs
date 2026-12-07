using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace Reppers;

/// <summary>Binds one supported repair action at startup, without a hard dependency on its assembly.</summary>
internal sealed class RepairAdapter
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    internal MethodInfo ExecuteAction { get; }
    internal MethodInfo OnHoldingUpdate { get; }
    internal FieldInfo UpgradeEnabledField { get; }
    internal DynamicMethod HoldingUpdatePrefix { get; }

    private RepairAdapter(Type actionType)
    {
        if (!typeof(ItemAction).IsAssignableFrom(actionType) || actionType.IsAbstract || actionType.ContainsGenericParameters)
        {
            throw new InvalidOperationException($"Unsupported repair action type: {actionType.FullName}.");
        }

        ExecuteAction = RequireMethod(actionType, nameof(ItemAction.ExecuteAction), typeof(ItemActionData), typeof(bool));
        OnHoldingUpdate = RequireMethod(actionType, nameof(ItemAction.OnHoldingUpdate), typeof(ItemActionData));
        UpgradeEnabledField = RequireField(actionType, "isUpgradeItem", typeof(bool));
        Type dataType = actionType.GetNestedType("InventoryDataRepair", BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(actionType.FullName, "InventoryDataRepair");
        if (!typeof(ItemActionData).IsAssignableFrom(dataType) || !dataType.IsClass || dataType.ContainsGenericParameters)
        {
            throw new InvalidOperationException($"Unsupported repair data type: {dataType.FullName}.");
        }

        FieldInfo queued = RequireField(actionType, "bUpgradeCountChanged", typeof(bool));
        FieldInfo count = RequireField(actionType, "blockUpgradeCount", typeof(int));
        FieldInfo progress = RequireField(dataType, "upgradePerc", typeof(float));
        FieldInfo repairType = dataType.GetField("repairType", InstanceMembers)
            ?? throw new MissingFieldException(dataType.FullName, "repairType");
        if (!repairType.FieldType.IsEnum || Enum.GetUnderlyingType(repairType.FieldType) != typeof(int)
            || repairType.IsInitOnly || repairType.IsLiteral)
        {
            throw new InvalidOperationException($"Unsupported repair state field: {repairType}.");
        }

        int none = Convert.ToInt32(Enum.Parse(repairType.FieldType, "None"));
        int upgrade = Convert.ToInt32(Enum.Parse(repairType.FieldType, "Upgrade"));
        if (none == upgrade)
        {
            throw new InvalidOperationException($"Repair states None and Upgrade are indistinguishable in {dataType.FullName}.");
        }

        HoldingUpdatePrefix = CreateHoldingUpdatePrefix(actionType, dataType, queued, count, progress, repairType, none, upgrade);
    }

    internal static RepairAdapter Create(Type actionType) => new(actionType);

    internal static IReadOnlyList<RepairAdapter> Discover(Assembly gameAssembly, IEnumerable<Assembly> loadedAssemblies)
    {
        var adapters = new List<RepairAdapter>
        {
            Create(gameAssembly.GetType("ItemActionRepair", throwOnError: true)!),
        };
        bool foundLegacy = false;
        foreach (Assembly assembly in loadedAssemblies)
        {
            if (assembly.GetName().Name != "UndeadLegacy") continue;
            if (foundLegacy) throw new InvalidOperationException("Multiple UndeadLegacy assemblies are loaded; repair targets are ambiguous.");
            foundLegacy = true;
            adapters.Add(Create(assembly.GetType("ItemActionULM_Repair", throwOnError: true)!));
        }

        return adapters;
    }

    private static MethodInfo RequireMethod(Type type, string name, params Type[] parameters)
    {
        MethodInfo method = type.GetMethod(name, InstanceMembers, null, parameters, null)
            ?? throw new MissingMethodException(type.FullName, name);
        if (method.ReturnType != typeof(void) || method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() == null)
        {
            throw new InvalidOperationException($"Unsupported repair method: {method}.");
        }

        return method;
    }

    private static FieldInfo RequireField(Type type, string name, Type fieldType)
    {
        FieldInfo field = type.GetField(name, InstanceMembers) ?? throw new MissingFieldException(type.FullName, name);
        if (field.FieldType != fieldType || field.IsInitOnly || field.IsLiteral)
        {
            throw new InvalidOperationException($"Unsupported repair field: {field} (expected writable {fieldType.Name}).");
        }

        return field;
    }

    private static DynamicMethod CreateHoldingUpdatePrefix(Type actionType, Type dataType,
        FieldInfo queued, FieldInfo count, FieldInfo progress, FieldInfo repairType, int none, int upgrade)
    {
        // Bind private fields to the target once; Harmony invokes this prefix without per-frame method metadata.
        var method = new DynamicMethod($"Reppers_HoldingUpdate_{actionType.Name}", typeof(void),
            new[] { typeof(object), typeof(ItemActionData) }, typeof(RepairAdapter).Module, skipVisibility: true);
        method.DefineParameter(1, ParameterAttributes.None, "__instance");
        method.DefineParameter(2, ParameterAttributes.None, "__0");
        ILGenerator code = method.GetILGenerator();
        Label done = code.DefineLabel();
        code.Emit(OpCodes.Ldc_I4_1);
        code.Emit(OpCodes.Ldarg_1);
        code.Emit(OpCodes.Call, RepairPatches.CanUpgradeMethod);
        code.Emit(OpCodes.Brtrue, done);
        LocalBuilder action = code.DeclareLocal(actionType);
        LocalBuilder data = code.DeclareLocal(dataType);
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Castclass, actionType);
        code.Emit(OpCodes.Stloc, action);
        code.Emit(OpCodes.Ldarg_1);
        code.Emit(OpCodes.Castclass, dataType);
        code.Emit(OpCodes.Stloc, data);

        // Read the data before touching shared action fields, so invalid/null data cannot partially cancel a hit.
        code.Emit(OpCodes.Ldloc, data);
        code.Emit(OpCodes.Ldfld, repairType);
        LocalBuilder state = code.DeclareLocal(typeof(int));
        code.Emit(OpCodes.Stloc, state);
        code.Emit(OpCodes.Ldloc, action);
        code.Emit(OpCodes.Ldc_I4_0);
        code.Emit(OpCodes.Stfld, queued);
        code.Emit(OpCodes.Ldloc, action);
        code.Emit(OpCodes.Ldc_I4_0);
        code.Emit(OpCodes.Stfld, count);
        code.Emit(OpCodes.Ldloc, data);
        code.Emit(OpCodes.Ldc_R4, 0f);
        code.Emit(OpCodes.Stfld, progress);
        code.Emit(OpCodes.Ldloc, state);
        code.Emit(OpCodes.Ldc_I4, upgrade);
        code.Emit(OpCodes.Bne_Un, done);
        code.Emit(OpCodes.Ldloc, data);
        code.Emit(OpCodes.Ldc_I4, none);
        code.Emit(OpCodes.Stfld, repairType);
        code.MarkLabel(done);
        code.Emit(OpCodes.Ret);
        return method;
    }
}
