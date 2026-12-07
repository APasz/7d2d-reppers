using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Xml;
using HarmonyLib;
using Mono.Cecil;
using Reppers;
using UnityEngine;
using RepairData = ItemActionULM_Repair.InventoryDataRepair;
using RepairType = ItemActionULM_Repair.EnumRepairType;

internal static class Program
{
    private static readonly RepairAdapter LegacyAdapter = RepairAdapter.Create(typeof(ItemActionULM_Repair));
    private static readonly RepairAdapter VanillaAdapter = RepairAdapter.Create(typeof(ItemActionRepair));
    private static readonly IReadOnlyDictionary<RepairAdapter, Action<object, ItemActionData>> HoldingUpdatePrefixes =
        new Dictionary<RepairAdapter, Action<object, ItemActionData>>
        {
            [LegacyAdapter] = BindHoldingUpdatePrefix(LegacyAdapter),
            [VanillaAdapter] = BindHoldingUpdatePrefix(VanillaAdapter),
        };

    private static int Main(string[] args)
    {
        if (args.Length is < 3 or > 4)
        {
            Console.Error.WriteLine("Expected paths to Assembly-CSharp.dll, runtime 0Harmony.dll, production Reppers.dll, and optionally UndeadLegacy.dll.");
            return 1;
        }

        var tests = new List<(string Name, Action Run)>
        {
            ("Local upgrades require Shift", LocalUpgradesRequireShift),
            ("Native tool restrictions remain authoritative", NativeRestrictionsRemainAuthoritative),
            ("Nonlocal actions do not read local input", NonlocalActionsAreUntouched),
            ("Secondary local players do not use primary-player input", SecondaryLocalActionsAreUntouched),
            ("Releasing Shift cancels a queued hit before the original update", QueuedHitIsCancelled),
            ("Cancellation preserves active repair state", RepairStateIsPreserved),
            ("Holding Shift preserves upgrade progress", UpgradeStateIsPreserved),
            ("Nonlocal queued work is untouched", NonlocalQueueIsUntouched),
            ("Secondary local updates cannot cancel the primary player's shared action", SecondaryLocalQueueIsUntouched),
            ("Disconnected player updates cannot mutate shared actions", DisconnectedQueueIsUntouched),
            ("Invalid action data is rejected before changing shared state", InvalidActionDataIsRejected),
            ("Idle stale upgrade progress is cleared", StaleProgressIsCleared),
            ("Transpiler preserves existing instructions and metadata", ExistingInstructionsArePreserved),
            ("Missing upgrade gate is rejected", MissingGateIsRejected),
            ("Ambiguous upgrade gates are rejected", AmbiguousGatesAreRejected),
            ("A flag read outside an upgrade condition is rejected", UnrelatedFlagReadIsRejected),
            ("Mismatched condition locals are rejected", MismatchedLocalsAreRejected),
            ("Local-variable condition forms are supported", LocalConditionsAreSupported),
            ("Branches into an upgrade condition are rejected", ConditionEntryPointsAreRejected),
            ("Exception boundaries inside an upgrade condition are rejected", ConditionBoundariesAreRejected),
            ("Harmony API references exist in the selected runtime", () => RuntimeApiMatches(args[1], Assembly.GetExecutingAssembly().Location, args[2])),
            ("Production API references exist in the selected game runtime", () => ProductionGameApiMatches(args[0], args[2])),
            ("Production startup bindings resolve against the installed game", () => InstalledStartupBindingsResolve(args[0], args[1], args[2])),
            ("Bound readers support fields and properties without caching values", BoundReadersFollowMembers),
            ("Invalid inventory reader shapes are rejected", InvalidReadersAreRejected),
            ("Bound readers preserve null and getter exceptions", BoundReadersPreserveExceptions),
            ("Bound field and property readers allocate no memory per call", BoundReadersDoNotAllocate),
            ("Error logging supports legacy and optional-argument signatures", ErrorLoggerSignaturesAreSupported),
            ("Unsupported error logging APIs are rejected", InvalidErrorLoggersAreRejected),
            ("Production has no UL or BepInEx dependency", () => PortableAssemblyReferences(args[2])),
            ("Installed vanilla repair action matches the adapter", () => ValidateInstalledAssembly(args[0], VanillaAdapter)),
            ("Successful patch initialisation does not roll back", SuccessfulInitialisation),
            ("Failed initialisation rolls back and preserves the original exception", FailedInitialisation),
            ("Rollback failure preserves both errors", FailedRollback),
            ("Dedicated servers skip patch initialisation", DedicatedServerSkipsInitialisation),
            ("Packaged default accepts either Shift key", DefaultBindingAcceptsEitherShift),
            ("Named modifiers, keys and mouse buttons report held state", ConfigurableButtonsAreHeld),
            ("Only the configured button permits upgrades and preserves queued work", ConfiguredButtonControlsBothHooks),
            ("Invalid button names and unsupported joystick indices are rejected", InvalidBindingsAreRejected),
            ("Settings schema is validated strictly", InvalidSettingsAreRejected),
            ("Settings reject DTDs, malformed XML and oversized documents", UnsafeXmlIsRejected),
            ("Missing settings use the packaged default without creating files", MissingSettingsUseDefault),
            ("Invalid settings report their path without falling back", InvalidSettingsIdentifyTheirPath),
            ("Loaded settings do not read the file during gameplay", SettingsAreCached),
            ("Vanilla cancellation supports private fields and named enum values", VanillaCancellation),
            ("Vanilla repair state survives cancellation", VanillaRepairIsPreserved),
            ("Invalid vanilla data cannot partially change shared state", InvalidVanillaDataIsRejected),
            ("Cross-backend data cannot partially change shared state", CrossBackendDataIsRejected),
            ("Vanilla targets are discovered without Undead Legacy", VanillaDiscovery),
            ("Unsupported repair types and inherited methods are rejected", UnsupportedActionsAreRejected),
            ("Empty or duplicate repair targets are rejected", InvalidTargetsAreRejected),
            ("Both adapters emit executable upgrade gates", BothAdaptersEmitValidGates),
            ("Harmony resolves each holding-update factory to its bound prefix", HoldingUpdateFactoriesResolve),
            ("Holding-update prefixes allocate no memory per call", HoldingUpdatesDoNotAllocate),
        };

        if (args.Length == 4)
        {
            tests.Add(("Installed UL repair action matches the adapter", () => ValidateInstalledAssembly(args[3], LegacyAdapter)));
        }

        int failures = 0;
        foreach ((string name, Action run) in tests)
        {
            Input.KeysHeld.Clear();
            Input.ReadCount = 0;
            RepairPatches.Binding = ModSettings.LoadDefault();
            RepairPatches.Configure(new[] { LegacyAdapter, VanillaAdapter });
            GameManager.IsDedicatedServer = false;
            Log.Messages.Clear();
            try
            {
                run();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception exception)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {exception}");
            }
        }

        Console.WriteLine($"{tests.Count - failures}/{tests.Count} tests passed.");
        return failures == 0 ? 0 : 1;
    }

    private static void LocalUpgradesRequireShift()
    {
        var data = new RepairData();
        Assert(!RepairPatches.CanUpgrade(true, data), "Upgrade was allowed without Shift.");
        TestInput.ShiftHeld = true;
        Assert(RepairPatches.CanUpgrade(true, data), "Shift did not allow upgrading.");
    }

    private static void NativeRestrictionsRemainAuthoritative()
    {
        TestInput.ShiftHeld = true;
        Assert(!RepairPatches.CanUpgrade(false, new RepairData()), "The tool's native restriction was overridden.");
        Assert(TestInput.ReadCount == 0, "Disabled tools should not poll input.");
    }

    private static void NonlocalActionsAreUntouched()
    {
        var data = new RepairData { invData = new ItemInventoryData(new EntityAlive()) };
        Assert(RepairPatches.CanUpgrade(true, data), "Nonlocal behaviour changed.");
        Assert(TestInput.ReadCount == 0, "Nonlocal actions polled local input.");
    }

    private static void SecondaryLocalActionsAreUntouched()
    {
        var data = new RepairData();
        data.invData.world.PrimaryPlayer = new EntityPlayerLocal();
        Assert(RepairPatches.CanUpgrade(true, data), "Secondary local behaviour changed.");
        Assert(TestInput.ReadCount == 0, "Secondary local actions polled primary-player input.");
    }

    private static void QueuedHitIsCancelled()
    {
        (ItemActionULM_Repair action, RepairData data) = PendingUpgrade();
        BeforeHoldingUpdate(action, data);
        action.OnHoldingUpdate(data);
        Assert(!data.ObservedQueuedHit, "The original update still saw a queued upgrade.");
        Assert(action.blockUpgradeCount == 0 && data.upgradePerc == 0f, "Upgrade progress survived cancellation.");
        Assert(data.repairType == RepairType.None, "Upgrade overlay remained active.");
        Assert(data.bUseStarted, "Cancellation interrupted the held repair action.");
    }

    private static void RepairStateIsPreserved()
    {
        var action = new ItemActionULM_Repair();
        var data = new RepairData { repairType = RepairType.Repair, bUseStarted = true };
        BeforeHoldingUpdate(action, data);
        Assert(data.repairType == RepairType.Repair && data.bUseStarted, "Repair state changed.");
    }

    private static void UpgradeStateIsPreserved()
    {
        TestInput.ShiftHeld = true;
        (ItemActionULM_Repair action, RepairData data) = PendingUpgrade();
        BeforeHoldingUpdate(action, data);
        Assert(action.bUpgradeCountChanged && action.blockUpgradeCount == 2, "Queued hits changed while Shift was held.");
        Assert(data.repairType == RepairType.Upgrade && data.upgradePerc == 0.5f, "Upgrade UI progress changed.");
    }

    private static void NonlocalQueueIsUntouched()
    {
        (ItemActionULM_Repair action, RepairData data) = PendingUpgrade();
        data.invData = new ItemInventoryData(new EntityAlive());
        BeforeHoldingUpdate(action, data);
        Assert(action.bUpgradeCountChanged && action.blockUpgradeCount == 2, "Nonlocal queued work changed.");
        Assert(TestInput.ReadCount == 0, "Nonlocal update polled local input.");
    }

    private static void SecondaryLocalQueueIsUntouched()
    {
        (ItemActionULM_Repair action, RepairData primaryData) = PendingUpgrade();
        var secondaryData = new RepairData
        {
            invData = new ItemInventoryData(new EntityPlayerLocal()) { world = primaryData.invData.world },
        };
        BeforeHoldingUpdate(action, secondaryData);
        Assert(action.bUpgradeCountChanged && action.blockUpgradeCount == 2, "A secondary player cancelled shared upgrade work.");
        Assert(TestInput.ReadCount == 0, "Secondary local update polled primary-player input.");
    }

    private static void DisconnectedQueueIsUntouched()
    {
        (ItemActionULM_Repair action, RepairData data) = PendingUpgrade();
        data.invData.world.PrimaryPlayer = null;
        BeforeHoldingUpdate(action, data);
        Assert(RepairPatches.CanUpgrade(true, data), "Disconnected action handling changed.");
        Assert(action.bUpgradeCountChanged && action.blockUpgradeCount == 2, "A disconnected actor cancelled shared upgrade work.");
        Assert(TestInput.ReadCount == 0, "A disconnected actor polled local input.");
    }

    private static void InvalidActionDataIsRejected()
    {
        (ItemActionULM_Repair action, _) = PendingUpgrade();
        AssertThrows<InvalidCastException>(() => BeforeHoldingUpdate(action, new ItemActionData()));
        Assert(action.bUpgradeCountChanged && action.blockUpgradeCount == 2, "Invalid data partially changed shared upgrade state.");
    }

    private static void StaleProgressIsCleared()
    {
        (ItemActionULM_Repair action, RepairData data) = PendingUpgrade();
        data.repairType = RepairType.None;
        data.bUseStarted = false;
        BeforeHoldingUpdate(action, data);
        TestInput.ShiftHeld = true;
        BeforeHoldingUpdate(action, data);
        Assert(!action.bUpgradeCountChanged && action.blockUpgradeCount == 0 && data.upgradePerc == 0f,
            "Re-pressing Shift restored cancelled progress.");
    }

    private static void ExistingInstructionsArePreserved()
    {
        CodeInstruction fieldRead = UpgradeFieldRead();
        var generator = new DynamicMethod("Labels", typeof(void), Type.EmptyTypes).GetILGenerator();
        fieldRead.labels.Add(generator.DefineLabel());
        fieldRead.blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
        var original = new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0), fieldRead,
            new CodeInstruction(OpCodes.Brfalse, generator.DefineLabel()), new CodeInstruction(OpCodes.Ret),
        };
        List<CodeInstruction> patched = Transpile(original).ToList();
        Assert(patched.Count == original.Length + 2, "Unexpected instruction changes.");
        Assert(ReferenceEquals(patched[0], original[0]) && ReferenceEquals(patched[1], fieldRead)
            && ReferenceEquals(patched[4], original[2]) && ReferenceEquals(patched[5], original[3]),
            "Original instructions were replaced.");
        Assert(fieldRead.labels.Count == 1 && fieldRead.blocks.Count == 1, "Instruction metadata was lost.");
        Assert(patched[2].opcode == OpCodes.Ldarg_1 && patched[3].opcode == OpCodes.Call,
            "The gate was not inserted immediately after the native flag read.");
        Assert(patched[3].operand is MethodInfo method && method.Name == nameof(RepairPatches.CanUpgrade),
            "The wrong gate was inserted.");
    }

    private static void MissingGateIsRejected()
    {
        AssertThrows<InvalidOperationException>(() => Transpile(
            new[] { new CodeInstruction(OpCodes.Ret) }).ToList());
    }

    private static void AmbiguousGatesAreRejected()
    {
        AssertThrows<InvalidOperationException>(() => Transpile(
            new[] { UpgradeFieldRead(), UpgradeFieldRead() }).ToList());
    }

    private static void UnrelatedFlagReadIsRejected()
    {
        AssertThrows<InvalidOperationException>(() => Transpile(
            new[] { UpgradeFieldRead(), new CodeInstruction(OpCodes.Ret) }).ToList());
    }

    private static void MismatchedLocalsAreRejected()
    {
        AssertThrows<InvalidOperationException>(() => Transpile(new[]
        {
            UpgradeFieldRead(), new CodeInstruction(OpCodes.Stloc_0), new CodeInstruction(OpCodes.Ldloc_1),
            new CodeInstruction(OpCodes.Brfalse),
        }).ToList());
    }

    private static void LocalConditionsAreSupported()
    {
        var generator = new DynamicMethod("Locals", typeof(void), Type.EmptyTypes).GetILGenerator();
        LocalBuilder local = generator.DeclareLocal(typeof(bool));
        var conditionForms = new[]
        {
            new[] { new CodeInstruction(OpCodes.Stloc_0), new CodeInstruction(OpCodes.Ldloc_0) },
            new[] { new CodeInstruction(OpCodes.Stloc_S, local), new CodeInstruction(OpCodes.Ldloc_S, local) },
            new[] { new CodeInstruction(OpCodes.Stloc, 4), new CodeInstruction(OpCodes.Ldloc, 4) },
        };
        foreach (CodeInstruction[] locals in conditionForms)
        {
            var code = new[]
            {
                UpgradeFieldRead(), locals[0], locals[1], new CodeInstruction(OpCodes.Brfalse_S, generator.DefineLabel()),
            };
            Assert(Transpile(code).Count() == code.Length + 2,
                "A valid local-variable upgrade condition was rejected.");
        }
    }

    private static void ConditionEntryPointsAreRejected()
    {
        var generator = new DynamicMethod("ConditionLabels", typeof(void), Type.EmptyTypes).GetILGenerator();
        var forms = new[]
        {
            new[] { UpgradeFieldRead(), new CodeInstruction(OpCodes.Brfalse, generator.DefineLabel()) },
            new[] { UpgradeFieldRead(), new CodeInstruction(OpCodes.Stloc_0), new CodeInstruction(OpCodes.Ldloc_0),
                new CodeInstruction(OpCodes.Brfalse, generator.DefineLabel()) },
        };
        foreach (CodeInstruction[] code in forms)
        {
            for (int index = 1; index < code.Length; index++)
            {
                Label entry = generator.DefineLabel();
                code[index].labels.Add(entry);
                var incoming = new List<CodeInstruction> { new(OpCodes.Ldc_I4_1) };
                if (code[index].opcode == OpCodes.Ldloc_0) incoming.Add(new CodeInstruction(OpCodes.Stloc_0));
                incoming.Add(new CodeInstruction(OpCodes.Br, entry));
                incoming.Add(new CodeInstruction(OpCodes.Ldarg_0));
                incoming.AddRange(code);
                AssertThrows<InvalidOperationException>(() => Transpile(incoming).ToList());
                code[index].labels.Clear();
            }
        }
    }

    private static void ConditionBoundariesAreRejected()
    {
        var code = new[] { UpgradeFieldRead(), new CodeInstruction(OpCodes.Brfalse) };
        code[1].blocks.Add(new ExceptionBlock(ExceptionBlockType.EndExceptionBlock));
        AssertThrows<InvalidOperationException>(() => Transpile(code).ToList());
    }

    private static void ValidateInstalledAssembly(string path, RepairAdapter adapter)
    {
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path);
        TypeDefinition repair = assembly.MainModule.GetType(adapter.ExecuteAction.DeclaringType!.Name);
        Assert(repair != null, "The repair action is missing.");
        MethodDefinition execute = repair!.Methods.Single(method => method.Name == nameof(ItemActionULM_Repair.ExecuteAction));
        Assert(execute.Parameters.Count == 2 && execute.Parameters[0].ParameterType.Name == nameof(ItemActionData)
            && execute.Parameters[1].ParameterType.MetadataType == MetadataType.Boolean, "ExecuteAction's signature changed.");

        var instructions = execute.Body.Instructions;
        int[] gates = instructions.Select((instruction, index) => (instruction, index))
            .Where(entry => entry.instruction.OpCode == Mono.Cecil.Cil.OpCodes.Ldfld
                && entry.instruction.Operand is FieldReference field && field.Name == nameof(ItemActionULM_Repair.isUpgradeItem))
            .Select(entry => entry.index).ToArray();
        Assert(gates.Length == 1, "The installed action no longer has one upgrade gate.");

        FieldDefinition upgradeFlag = repair.Fields.Single(field => field.Name == nameof(ItemActionULM_Repair.isUpgradeItem));
        TypeDefinition data = repair.NestedTypes.Single(type => type.Name == "InventoryDataRepair");
        foreach ((string name, MetadataType type) in new[]
        {
            ("isUpgradeItem", MetadataType.Boolean), ("bUpgradeCountChanged", MetadataType.Boolean), ("blockUpgradeCount", MetadataType.Int32),
        })
        {
            FieldDefinition field = repair.Fields.Single(field => field.Name == name);
            Assert(!field.IsStatic && !field.IsInitOnly && field.FieldType.MetadataType == type, $"Repair field {name} no longer matches the adapter.");
        }
        Assert(data.BaseType.Name == "ItemActionAttackData", "The repair data inheritance changed.");
        Assert(data.Fields.Single(field => field.Name == "upgradePerc").FieldType.MetadataType == MetadataType.Single,
            "The repair progress field changed.");
        string stateType = data.Fields.Single(field => field.Name == "repairType").FieldType.FullName;
        TypeDefinition state = repair.NestedTypes.Single(type => type.FullName == stateType);
        Assert(state.IsEnum && state.Fields.Single(field => field.Name == "value__").FieldType.MetadataType == MetadataType.Int32
            && state.Fields.Any(field => field.Name == "None") && state.Fields.Any(field => field.Name == "Upgrade"),
            "The repair state enum changed.");
        Dictionary<short, OpCode> opCodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(OpCode))
            .Select(field => (OpCode)field.GetValue(null)!).ToDictionary(opCode => opCode.Value);
        var code = instructions.Select(instruction => new CodeInstruction(opCodes[instruction.OpCode.Value],
            instruction.Operand switch
            {
                FieldReference field when field.FullName == upgradeFlag.FullName => adapter.UpgradeEnabledField,
                Mono.Cecil.Cil.VariableDefinition variable => variable.Index,
                _ => instruction.Operand,
            })).ToList();
        var codeByInstruction = instructions.Select((instruction, index) => (instruction, index))
            .ToDictionary(entry => entry.instruction, entry => code[entry.index]);
        ILGenerator labels = new DynamicMethod("NativeLabels", typeof(void), Type.EmptyTypes).GetILGenerator();
        foreach (Mono.Cecil.Cil.Instruction instruction in instructions)
        {
            if (instruction.Operand is Mono.Cecil.Cil.Instruction target) MarkTarget(target);
            else if (instruction.Operand is Mono.Cecil.Cil.Instruction[] targets)
            {
                foreach (Mono.Cecil.Cil.Instruction switchTarget in targets) MarkTarget(switchTarget);
            }
        }

        void MarkTarget(Mono.Cecil.Cil.Instruction target)
        {
            CodeInstruction entry = codeByInstruction[target];
            if (entry.labels.Count == 0) entry.labels.Add(labels.DefineLabel());
        }

        Assert(Transpile(code, adapter).Count() == code.Count + 2,
            "The production transpiler rejected the installed method.");
        int repairCheck = instructions.ToList().FindIndex(instruction => instruction.Operand is MethodReference method
            && method.Name == "CanRepair");
        Assert(repairCheck >= 0 && repairCheck < gates[0], "Repair no longer precedes the upgrade gate.");

        MethodDefinition update = repair.Methods.Single(method => method.Name == nameof(ItemActionULM_Repair.OnHoldingUpdate));
        Assert(update.Body.Instructions.Any(instruction => instruction.Operand is MethodReference method
            && method.Name == "RemoveRequiredResource"), "Deferred upgrade completion moved.");
        Assert(update.Body.Instructions.Any(instruction => instruction.OpCode == Mono.Cecil.Cil.OpCodes.Ldfld
            && instruction.Operand is FieldReference field && field.Name == nameof(ItemActionULM_Repair.bUpgradeCountChanged)),
            "The queued-hit flag moved.");
    }

    private static void ProductionGameApiMatches(string gamePath, string productionPath)
    {
        using AssemblyDefinition production = AssemblyDefinition.ReadAssembly(productionPath);
        string managedDirectory = Path.GetDirectoryName(gamePath)!;
        foreach (AssemblyNameReference reference in production.MainModule.AssemblyReferences)
        {
            if (reference.Name == "netstandard" || reference.Name == typeof(Harmony).Assembly.GetName().Name) continue;
            RuntimeApiMatches(Path.Combine(managedDirectory, reference.Name + ".dll"), productionPath);
        }
    }

    private static void InstalledStartupBindingsResolve(string gamePath, string harmonyPath, string productionPath)
    {
        var context = new AssemblyLoadContext("Reppers.StartupCompatibility", isCollectible: true);
        string[] directories = { Path.GetDirectoryName(Path.GetFullPath(harmonyPath))!, Path.GetDirectoryName(Path.GetFullPath(gamePath))! };
        context.Resolving += (_, name) =>
        {
            foreach (string directory in directories)
            {
                string path = Path.Combine(directory, name.Name + ".dll");
                if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
            }

            return null;
        };

        try
        {
            Assembly production = context.LoadFromAssemblyPath(Path.GetFullPath(productionPath));
            Type patches = production.GetType(typeof(RepairPatches).FullName!, throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(patches.TypeHandle);
            Type mod = production.GetType(typeof(ReppersMod).FullName!, throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(mod.TypeHandle);
        }
        finally
        {
            context.Unload();
        }
    }

    private sealed class ReaderFixture
    {
        internal readonly EntityAlive Holder = new EntityPlayerLocal();
        internal EntityAlive HoldingEntity => Holder;
        internal World World { get; set; } = new();
        internal readonly bool WrongField = true;
        internal bool WrongProperty => false;
        internal static readonly EntityAlive StaticField = new EntityAlive();
        internal static EntityAlive StaticProperty => StaticField;
        internal EntityAlive WriteOnly { set { } }
        internal EntityAlive this[int index] => Holder;
        internal readonly Exception Failure = new InvalidOperationException("Getter failure.");
        internal EntityAlive ThrowingProperty => throw Failure;
    }

    private static void BoundReadersFollowMembers()
    {
        var fixture = new ReaderFixture();
        Func<ReaderFixture, EntityAlive> field = RepairPatches.BindReader<ReaderFixture, EntityAlive>(nameof(ReaderFixture.Holder));
        Func<ReaderFixture, EntityAlive> property = RepairPatches.BindReader<ReaderFixture, EntityAlive>(nameof(ReaderFixture.HoldingEntity));
        Func<ReaderFixture, World> world = RepairPatches.BindReader<ReaderFixture, World>(nameof(ReaderFixture.World));
        Assert(ReferenceEquals(field(fixture), fixture.Holder) && ReferenceEquals(property(fixture), fixture.Holder),
            "The bound reader returned the wrong holder.");
        Assert(ReferenceEquals(world(fixture), fixture.World), "The bound reader returned the wrong world.");
        fixture.World = new World();
        Assert(ReferenceEquals(world(fixture), fixture.World), "The reader cached a stale world instead of its accessor.");
    }

    private static void InvalidReadersAreRejected()
    {
        MissingMemberException missing = AssertThrows<MissingMemberException>(() => RepairPatches.BindReader<ReaderFixture, EntityAlive>("Missing"));
        Assert(missing.Message.Contains("Missing", StringComparison.Ordinal), "The error omitted the missing member.");
        foreach (string name in new[]
        {
            nameof(ReaderFixture.WrongField), nameof(ReaderFixture.WrongProperty), nameof(ReaderFixture.StaticField),
            nameof(ReaderFixture.StaticProperty), nameof(ReaderFixture.WriteOnly), "Item",
        })
        {
            InvalidOperationException invalid = AssertThrows<InvalidOperationException>(() => RepairPatches.BindReader<ReaderFixture, EntityAlive>(name));
            Assert(invalid.Message.Contains(name, StringComparison.Ordinal), "The error omitted the invalid member.");
        }
    }

    private static void BoundReadersPreserveExceptions()
    {
        foreach (string name in new[] { nameof(ReaderFixture.Holder), nameof(ReaderFixture.HoldingEntity) })
        {
            Func<ReaderFixture, EntityAlive> reader = RepairPatches.BindReader<ReaderFixture, EntityAlive>(name);
            AssertThrows<NullReferenceException>(() => reader(null!));
        }

        var fixture = new ReaderFixture();
        Func<ReaderFixture, EntityAlive> throwing = RepairPatches.BindReader<ReaderFixture, EntityAlive>(nameof(ReaderFixture.ThrowingProperty));
        Exception observed = AssertThrows<InvalidOperationException>(() => throwing(fixture));
        Assert(ReferenceEquals(observed, fixture.Failure), "The getter exception was swallowed or wrapped.");
    }

    private static void BoundReadersDoNotAllocate()
    {
        var fixture = new ReaderFixture();
        foreach (string name in new[] { nameof(ReaderFixture.Holder), nameof(ReaderFixture.HoldingEntity) })
        {
            Func<ReaderFixture, EntityAlive> reader = RepairPatches.BindReader<ReaderFixture, EntityAlive>(name);
            AssertDoesNotAllocate(() => reader(fixture), name);
        }
    }

    private enum LogFailureCode { InvalidSettings }

    private static class ModernLoggerFixture
    {
        public static void Error(string message, string? context = null, LogFailureCode? errorCode = null)
        {
            Assert(context == null && errorCode == null, "The error logger supplied non-default arguments.");
            Log.Error(message);
        }

        public static void Error(string message, in LogFailureCode errorCode) => throw new InvalidOperationException("Selected the wrong overload.");
    }

    private static class InvalidLoggerFixture
    {
        public static void Error(string message, string context = "Unexpected") { }
    }

    private static void ErrorLoggerSignaturesAreSupported()
    {
        foreach (Type type in new[] { typeof(Log), typeof(ModernLoggerFixture) })
        {
            ReppersMod.BindErrorLogger(type)("Initialisation failure.");
            Assert(Log.Messages.Last() == "Initialisation failure.", "The bound error logger lost the message.");
        }
    }

    private static void InvalidErrorLoggersAreRejected()
    {
        AssertThrows<InvalidOperationException>(() => ReppersMod.BindErrorLogger(typeof(ReaderFixture)));
        AssertThrows<InvalidOperationException>(() => ReppersMod.BindErrorLogger(typeof(InvalidLoggerFixture)));
    }

    private static void RuntimeApiMatches(string path, params string[] assemblyPaths)
    {
        using AssemblyDefinition runtime = AssemblyDefinition.ReadAssembly(path);
        var missing = new List<string>();
        foreach (string assemblyPath in assemblyPaths)
        {
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(assemblyPath);
            foreach (TypeReference reference in assembly.MainModule.GetTypeReferences())
            {
                if (reference.Scope is AssemblyNameReference scope && scope.Name == runtime.Name.Name)
                {
                    if (runtime.MainModule.GetType(reference.FullName) == null) missing.Add(reference.FullName);
                }
            }

            foreach (MemberReference reference in assembly.MainModule.GetMemberReferences())
            {
                if (reference.DeclaringType.Scope is not AssemblyNameReference scope || scope.Name != runtime.Name.Name)
                {
                    continue;
                }

                TypeDefinition type = runtime.MainModule.GetType(reference.DeclaringType.FullName);
                bool exists = type != null && reference switch
                {
                    MethodReference method => type.Methods.Any(candidate => candidate.FullName == method.FullName && candidate.HasThis == method.HasThis),
                    FieldReference field => type.Fields.Any(candidate => candidate.FullName == field.FullName),
                    _ => false,
                };
                if (!exists) missing.Add(reference.FullName);
            }
        }

        Assert(missing.Count == 0, $"The runtime {runtime.Name.Name} is missing referenced APIs: {string.Join("; ", missing)}.");
    }

    private static void PortableAssemblyReferences(string path)
    {
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path);
        Assert(!assembly.MainModule.AssemblyReferences.Any(reference => reference.Name == "UndeadLegacy" || reference.Name.StartsWith("BepInEx", StringComparison.Ordinal)),
            "The production assembly requires UL or BepInEx.");
    }

    private static void EmitInstructions(ILGenerator generator, IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            foreach (Label label in instruction.labels)
            {
                generator.MarkLabel(label);
            }

            switch (instruction.operand)
            {
                case FieldInfo field:
                    generator.Emit(instruction.opcode, field);
                    break;
                case MethodInfo calledMethod:
                    generator.Emit(instruction.opcode, calledMethod);
                    break;
                case Type type:
                    generator.Emit(instruction.opcode, type);
                    break;
                case Label target:
                    generator.Emit(instruction.opcode, target);
                    break;
                case null:
                    generator.Emit(instruction.opcode);
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected probe operand: {instruction.operand}.");
            }
        }
    }

    private static void SuccessfulInitialisation()
    {
        bool applied = false;
        bool rolledBack = false;
        ReppersMod.ApplyPatches(() => applied = true, () => rolledBack = true);
        Assert(applied && !rolledBack, "Successful initialisation ran rollback or skipped patching.");
    }

    private static void FailedInitialisation()
    {
        var failure = new InvalidOperationException("Test patch failure");
        int rollbacks = 0;
        Exception observed = AssertThrows<InvalidOperationException>(() => ReppersMod.ApplyPatches(
            () => throw failure, () => rollbacks++));
        Assert(ReferenceEquals(observed, failure) && rollbacks == 1, "Initialisation did not preserve its failure or roll back exactly once.");
        Assert(Log.Messages.Any(message => message.Contains(failure.Message)), "The initialisation error was not logged.");
    }

    private static void FailedRollback()
    {
        var failure = new InvalidOperationException("Test patch failure");
        var rollbackFailure = new InvalidOperationException("Test cleanup failure");
        AggregateException observed = AssertThrows<AggregateException>(() => ReppersMod.ApplyPatches(
            () => throw failure, () => throw rollbackFailure));
        Assert(observed.InnerExceptions.Count == 2 && ReferenceEquals(observed.InnerExceptions[0], failure)
            && ReferenceEquals(observed.InnerExceptions[1], rollbackFailure), "Rollback failure hid the initialisation error.");
        Assert(Log.Messages.Any(message => message.Contains(failure.Message)), "The original failure was not logged before rollback.");
    }

    private static void DedicatedServerSkipsInitialisation()
    {
        GameManager.IsDedicatedServer = true;
        new ReppersMod().InitMod(new Mod());
        Assert(Log.Messages.Count == 1 && Log.Messages[0].Contains("skipping dedicated server"),
            "Dedicated-server initialisation did not stop before patching.");
    }

    private static void DefaultBindingAcceptsEitherShift()
    {
        Assert(RepairPatches.Binding.Name == "Shift", "The packaged default changed unexpectedly.");
        foreach (KeyCode key in new[] { KeyCode.LeftShift, KeyCode.RightShift })
        {
            Input.KeysHeld.Clear();
            Input.KeysHeld.Add(key);
            Assert(RepairPatches.CanUpgrade(true, new RepairData()), $"Default did not accept {key}.");
        }
    }

    private static void ConfigurableButtonsAreHeld()
    {
        var bindings = new (string Name, KeyCode[] Keys)[]
        {
            ("Shift", new[] { KeyCode.LeftShift, KeyCode.RightShift }),
            ("ctrl", new[] { KeyCode.LeftControl, KeyCode.RightControl }),
            ("Alt", new[] { KeyCode.LeftAlt, KeyCode.RightAlt }),
            (" LeftShift ", new[] { KeyCode.LeftShift }),
            ("rightcontrol", new[] { KeyCode.RightControl }),
            ("f", new[] { KeyCode.F }),
            ("Mouse3", new[] { KeyCode.Mouse3 }),
            ("Mouse4", new[] { KeyCode.Mouse4 }),
        };
        foreach ((string name, KeyCode[] keys) in bindings)
        {
            UpgradeBinding binding = UpgradeBinding.Parse(name);
            Input.KeysHeld.Clear();
            Assert(!binding.IsHeld, $"{name} started pressed.");
            foreach (KeyCode key in keys)
            {
                Input.KeysHeld.Add(key);
                Assert(binding.IsHeld && binding.IsHeld, $"{name} did not remain held for {key}.");
                Input.KeysHeld.Remove(key);
                Assert(!binding.IsHeld, $"{name} remained pressed after release.");
            }
        }
    }

    private static void ConfiguredButtonControlsBothHooks()
    {
        RepairPatches.Binding = ReadSettings("<Reppers upgradeModifier=\"Mouse3\" />");
        TestInput.ShiftHeld = true;
        (ItemActionULM_Repair action, RepairData data) = PendingUpgrade();
        Assert(!RepairPatches.CanUpgrade(true, data), "Shift bypassed the configured button.");
        BeforeHoldingUpdate(action, data);
        Assert(!action.bUpgradeCountChanged && data.upgradePerc == 0f, "The update hook still used Shift.");

        Input.KeysHeld.Add(KeyCode.Mouse3);
        (action, data) = PendingUpgrade();
        Assert(RepairPatches.CanUpgrade(true, data), "The configured button did not permit upgrades.");
        BeforeHoldingUpdate(action, data);
        Assert(action.bUpgradeCountChanged && data.upgradePerc == 0.5f, "The configured button did not preserve progress.");
        Input.KeysHeld.Remove(KeyCode.Mouse3);
        BeforeHoldingUpdate(action, data);
        Assert(!action.bUpgradeCountChanged && data.upgradePerc == 0f, "Releasing the configured button did not cancel progress.");
    }

    private static void InvalidBindingsAreRejected()
    {
        foreach (string value in new[] { "", " ", "None", "0", "323", "-1", "+304", "Mouse9", "JoystickButton0", "Joystick1Button0", "LeftShift, RightShift", "F9999", "Shift+F" })
        {
            AssertThrows<FormatException>(() => UpgradeBinding.Parse(value));
        }
    }

    private static void InvalidSettingsAreRejected()
    {
        foreach (string xml in new[]
        {
            "<Other upgradeModifier=\"Shift\" />", "<Reppers />", "<Reppers upgradeModifer=\"Shift\" />",
            "<Reppers upgradeModifier=\"Shift\" unknown=\"true\" />", "<Reppers upgradeModifier=\"None\" />",
            "<Reppers upgradeModifier=\"Shift\"><Other /></Reppers>", "<Reppers upgradeModifier=\"Shift\">text</Reppers>",
            "<Reppers xmlns=\"other\" upgradeModifier=\"Shift\" />",
        })
        {
            AssertThrows<FormatException>(() => ReadSettings(xml));
        }
    }

    private static void UnsafeXmlIsRejected()
    {
        AssertThrows<XmlException>(() => ReadSettings("<!DOCTYPE Reppers [<!ENTITY key 'Shift'>]><Reppers upgradeModifier=\"&key;\" />"));
        AssertThrows<XmlException>(() => ReadSettings("<Reppers upgradeModifier=\"Shift\">"));
        AssertThrows<XmlException>(() => ReadSettings($"<Reppers upgradeModifier=\"Shift\">{new string(' ', 4096)}</Reppers>"));
    }

    private static void MissingSettingsUseDefault()
    {
        WithSettingsDirectory(directory =>
        {
            Assert(ModSettings.Load(directory).Name == ModSettings.LoadDefault().Name, "Missing settings did not use the packaged default.");
            Assert(Directory.GetFiles(directory).Length == 0, "Loading defaults wrote a settings file.");
            Assert(Log.Messages.Any(message => message.Contains("packaged default")), "Missing settings were not reported.");
        });
    }

    private static void InvalidSettingsIdentifyTheirPath()
    {
        WithSettingsDirectory(directory =>
        {
            string path = Path.Combine(directory, ModSettings.FileName);
            File.WriteAllText(path, "<Reppers upgradeModifier=\"Shfit\" />");
            FormatException error = AssertThrows<FormatException>(() => ModSettings.Load(directory));
            Assert(error.Message.Contains(path) && error.Message.Contains("Shfit"), "The error did not identify the file and invalid value.");
            Assert(!Log.Messages.Any(message => message.Contains("packaged default")), "Invalid settings silently used defaults.");
        });
    }

    private static void SettingsAreCached()
    {
        WithSettingsDirectory(directory =>
        {
            string path = Path.Combine(directory, ModSettings.FileName);
            File.WriteAllText(path, "<Reppers upgradeModifier=\"Control\" />");
            RepairPatches.Binding = ModSettings.Load(directory);
            File.Delete(path);
            Input.KeysHeld.Add(KeyCode.RightControl);
            Assert(RepairPatches.CanUpgrade(true, new RepairData()), "Gameplay attempted to reload the removed settings file.");
        });
    }

    private static void VanillaCancellation()
    {
        RepairPatches.Binding = UpgradeBinding.Parse("F");
        var action = new ItemActionRepair { Queued = true, HitCount = 2 };
        var data = new ItemActionRepair.InventoryDataRepair
        {
            repairType = ItemActionRepair.EnumRepairType.Upgrade,
            upgradePerc = 0.5f,
            bUseStarted = true,
        };
        Input.KeysHeld.Add(KeyCode.F);
        BeforeHoldingUpdate(action, data, VanillaAdapter);
        Assert(action.Queued && action.HitCount == 2 && data.upgradePerc == 0.5f, "Held binding lost vanilla progress.");
        Input.KeysHeld.Remove(KeyCode.F);
        BeforeHoldingUpdate(action, data, VanillaAdapter);
        action.OnHoldingUpdate(data);
        Assert(!data.ObservedQueuedHit && action.HitCount == 0 && data.upgradePerc == 0f, "Vanilla queued work survived release.");
        Assert(data.repairType == ItemActionRepair.EnumRepairType.None && data.bUseStarted, "Vanilla state was not reset by enum name or repair was interrupted.");
    }

    private static void VanillaRepairIsPreserved()
    {
        var data = new ItemActionRepair.InventoryDataRepair { repairType = ItemActionRepair.EnumRepairType.Repair, bUseStarted = true };
        BeforeHoldingUpdate(new ItemActionRepair(), data, VanillaAdapter);
        Assert(data.repairType == ItemActionRepair.EnumRepairType.Repair && data.bUseStarted, "Vanilla repair state changed.");
    }

    private static void InvalidVanillaDataIsRejected()
    {
        var action = new ItemActionRepair { Queued = true, HitCount = 2 };
        AssertThrows<InvalidCastException>(() => BeforeHoldingUpdate(action, new ItemActionData(), VanillaAdapter));
        Assert(action.Queued && action.HitCount == 2, "Invalid vanilla data partially changed shared state.");
    }

    private static void CrossBackendDataIsRejected()
    {
        (ItemActionULM_Repair action, _) = PendingUpgrade();
        AssertThrows<InvalidCastException>(() => BeforeHoldingUpdate(action, new ItemActionRepair.InventoryDataRepair()));
        Assert(action.bUpgradeCountChanged && action.blockUpgradeCount == 2, "Cross-backend data partially changed shared state.");
    }

    private static void VanillaDiscovery()
    {
        IReadOnlyList<RepairAdapter> targets = RepairAdapter.Discover(typeof(ItemAction).Assembly, Array.Empty<Assembly>());
        Assert(targets.Count == 1 && targets[0].ExecuteAction.DeclaringType == typeof(ItemActionRepair), "Vanilla discovery required UL.");
    }

    private static void UnsupportedActionsAreRejected()
    {
        AssertThrows<InvalidOperationException>(() => RepairAdapter.Create(typeof(ItemActionData)));
        AssertThrows<MissingMethodException>(() => RepairAdapter.Create(typeof(UnknownRepairAction)));
    }

    private sealed class UnknownRepairAction : ItemAction { }

    private static void InvalidTargetsAreRejected()
    {
        AssertThrows<ArgumentException>(() => RepairPatches.Configure(Array.Empty<RepairAdapter>()));
        AssertThrows<ArgumentException>(() => RepairPatches.Configure(new[] { VanillaAdapter, VanillaAdapter }));
    }

    private static void BothAdaptersEmitValidGates()
    {
        foreach (RepairAdapter adapter in new[] { VanillaAdapter, LegacyAdapter })
        {
            Type actionType = adapter.ExecuteAction.DeclaringType!;
            var method = new DynamicMethod("BackendGate", typeof(bool), new[] { typeof(object), typeof(ItemActionData) }, typeof(Program).Module, true);
            ILGenerator code = method.GetILGenerator();
            Label disabled = code.DefineLabel();
            var result = new CodeInstruction(OpCodes.Ldc_I4_0);
            result.labels.Add(disabled);
            IEnumerable<CodeInstruction> patched = Transpile(new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Castclass, actionType),
                new CodeInstruction(OpCodes.Ldfld, adapter.UpgradeEnabledField), new CodeInstruction(OpCodes.Brfalse, disabled),
                new CodeInstruction(OpCodes.Ldc_I4_1), new CodeInstruction(OpCodes.Ret), result, new CodeInstruction(OpCodes.Ret),
            }, adapter);
            EmitInstructions(code, patched);
            var gate = (Func<object, ItemActionData, bool>)method.CreateDelegate(typeof(Func<object, ItemActionData, bool>));
            object action = Activator.CreateInstance(actionType)!;
            var data = new ItemActionData();
            Assert(!gate(action, data), "A backend allowed upgrading without the modifier.");
            TestInput.ShiftHeld = true;
            Assert(gate(action, data), "A backend rejected the held modifier.");
            adapter.UpgradeEnabledField.SetValue(action, false);
            Assert(!gate(action, data), "A backend bypassed its native tool restriction.");
            TestInput.ShiftHeld = false;
        }
    }

    private static UpgradeBinding ReadSettings(string xml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return ModSettings.Read(stream);
    }

    private static void WithSettingsDirectory(Action<string> test)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"reppers-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try { test(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void BeforeHoldingUpdate(object action, ItemActionData data, RepairAdapter? adapter = null)
    {
        HoldingUpdatePrefixes[adapter ?? LegacyAdapter](action, data);
    }

    private static Action<object, ItemActionData> BindHoldingUpdatePrefix(RepairAdapter adapter)
    {
        return (Action<object, ItemActionData>)adapter.HoldingUpdatePrefix.CreateDelegate(typeof(Action<object, ItemActionData>));
    }

    private static void HoldingUpdateFactoriesResolve()
    {
        MethodInfo factory = typeof(RepairPatches.HoldingUpdatePatch).GetMethod(nameof(RepairPatches.HoldingUpdatePatch.Prefix),
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var patch = new Patch(factory, 0, "Reppers.Tests", Priority.Normal, Array.Empty<string>(), Array.Empty<string>(), false);
        foreach (RepairAdapter adapter in new[] { LegacyAdapter, VanillaAdapter })
        {
            MethodInfo prefix = patch.GetMethod(adapter.OnHoldingUpdate);
            Assert(ReferenceEquals(prefix, adapter.HoldingUpdatePrefix), "Harmony did not resolve the correct bound prefix.");
            ParameterInfo[] parameters = prefix.GetParameters();
            Assert(parameters.Length == 2 && parameters[0].Name == "__instance" && parameters[1].Name == "__0",
                "The bound prefix's parameters cannot be supplied by Harmony.");
        }
    }

    private static void HoldingUpdatesDoNotAllocate()
    {
        foreach (RepairAdapter adapter in new[] { LegacyAdapter, VanillaAdapter })
        {
            Action<object, ItemActionData> prefix = HoldingUpdatePrefixes[adapter];
            object action = Activator.CreateInstance(adapter.ExecuteAction.DeclaringType!)!;
            Type dataType = adapter.ExecuteAction.DeclaringType!.GetNestedType("InventoryDataRepair", BindingFlags.Public | BindingFlags.NonPublic)!;
            var data = (ItemActionData)Activator.CreateInstance(dataType)!;
            AssertDoesNotAllocate(() => prefix(action, data), "The holding-update prefix");
        }
    }

    private static void AssertDoesNotAllocate(Action sample, string name)
    {
        const int sampleCount = 1000;
        for (int index = 0; index < sampleCount; index++) sample();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < sampleCount; index++) sample();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert(allocated == 0, $"{name} allocated {allocated} bytes.");
    }

    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> code, RepairAdapter? adapter = null)
    {
        return RepairPatches.ExecuteActionPatch.Transpiler(code, (adapter ?? LegacyAdapter).ExecuteAction);
    }

    private static (ItemActionULM_Repair Action, RepairData Data) PendingUpgrade()
    {
        return (new ItemActionULM_Repair { bUpgradeCountChanged = true, blockUpgradeCount = 2 },
            new RepairData { repairType = RepairType.Upgrade, upgradePerc = 0.5f, bUseStarted = true });
    }

    private static CodeInstruction UpgradeFieldRead()
    {
        return new CodeInstruction(OpCodes.Ldfld,
            typeof(ItemActionULM_Repair).GetField(nameof(ItemActionULM_Repair.isUpgradeItem))!);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static TException AssertThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException exception)
        {
            return exception;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
