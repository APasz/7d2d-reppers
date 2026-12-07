using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Reppers;

public sealed class ReppersMod : IModApi
{
    internal const string LogPrefix = "[Reppers]";
    private const string HarmonyId = "Reppers.HoldToUpgrade";
    private static readonly Action<string> WriteError;

    static ReppersMod()
    {
        WriteError = BindErrorLogger(typeof(Log));
    }

    public void InitMod(Mod _modInstance)
    {
        if (GameManager.IsDedicatedServer)
        {
            Log.Out($"{LogPrefix} Input patches are client-side; skipping dedicated server.");
            return;
        }

        var harmony = new Harmony(HarmonyId);
        ApplyPatches(() =>
        {
            UpgradeBinding binding = ModSettings.Load(_modInstance.Path);
            IReadOnlyList<RepairAdapter> targets = RepairAdapter.Discover(typeof(ItemAction).Assembly, AppDomain.CurrentDomain.GetAssemblies());
            RepairPatches.Binding = binding;
            RepairPatches.Apply(harmony, targets);
            Log.Out($"{LogPrefix} Enabled: hold {binding.Name} to allow upgrades; otherwise repair only. Targets: {string.Join(", ", targets.Select(target => target.ExecuteAction.DeclaringType!.Name))}.");
        }, harmony.UnpatchSelf);
    }

    internal static void ApplyPatches(Action apply, Action rollback)
    {
        try
        {
            apply();
        }
        catch (Exception exception)
        {
            WriteError($"{LogPrefix} Could not enable hold-to-upgrade. {exception}");
            try
            {
                rollback();
            }
            catch (Exception rollbackException)
            {
                throw new AggregateException("Reppers initialisation and patch cleanup both failed.",
                    exception, rollbackException);
            }

            throw;
        }
    }

    internal static Action<string> BindErrorLogger(Type logType)
    {
        MethodInfo[] matches = logType.GetMethods(BindingFlags.Static | BindingFlags.Public).Where(method =>
        {
            if (method.Name != nameof(Log.Error) || method.ReturnType != typeof(void) || method.ContainsGenericParameters) return false;
            ParameterInfo[] parameters = method.GetParameters();
            return parameters.Length > 0 && parameters[0].ParameterType == typeof(string)
                && parameters.Skip(1).All(parameter => parameter.IsOptional && parameter.DefaultValue == null
                    && !parameter.ParameterType.IsByRef && !parameter.ParameterType.IsPointer
                    && (!parameter.ParameterType.IsValueType || Nullable.GetUnderlyingType(parameter.ParameterType) != null));
        }).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException($"Expected exactly one supported {logType.FullName}.Error overload accepting a message and optional null arguments.");

        // 3.x adds optional context and error-code arguments; avoid embedding either version's signature.
        var method = new DynamicMethod("Reppers_LogError", typeof(void), new[] { typeof(string) }, typeof(ReppersMod).Module, skipVisibility: true);
        ILGenerator code = method.GetILGenerator();
        code.Emit(OpCodes.Ldarg_0);
        foreach (ParameterInfo parameter in matches[0].GetParameters().Skip(1))
        {
            if (parameter.ParameterType.IsValueType)
            {
                LocalBuilder value = code.DeclareLocal(parameter.ParameterType);
                code.Emit(OpCodes.Ldloca, value);
                code.Emit(OpCodes.Initobj, parameter.ParameterType);
                code.Emit(OpCodes.Ldloc, value);
            }
            else
            {
                code.Emit(OpCodes.Ldnull);
            }
        }

        code.Emit(OpCodes.Call, matches[0]);
        code.Emit(OpCodes.Ret);
        return (Action<string>)method.CreateDelegate(typeof(Action<string>));
    }
}
