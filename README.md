# Reppers

Repair blocks without accidentally upgrading them. Hold a configurable modifier to allow upgrades. Supports vanilla **7 Days to Die** and **Undead Legacy** repair tools.

See the [player guide](README_PLAYER.md) for controls, installation and settings.

## Compatibility

Compatibility has been checked against these runtimes:

| Game | Runtime Harmony | Evidence |
| --- | --- | --- |
| Vanilla 1.4 b8 | TFP 2.13.0.0 | API checks and gameplay confirmed with 0.2.2 |
| Vanilla 2.6 b14 | TFP 2.13.0.0 | API checks |
| 2.6 b14 + Undead Legacy 2.7.40 | BepInEx 2.9.0.0 | API checks and native patch installation |
| Vanilla 3.5.0 b10 experimental | TFP 2.13.0.0 | API checks and native patch installation with 0.2.2 |


This is a client input mod: each player wanting the behaviour installs it locally. It affects only the world's primary local player; dedicated servers skip the patches. Other repair implementations and maintenance-station item upgrades are outside its scope.

## Implementation

At startup, adapters discover `ItemActionRepair` and optional `ItemActionULM_Repair`, then validate their methods, fields and named repair states. A shared transpiler gates the native upgrade condition; a bound prefix cancels queued upgrade work before deferred completion. Repairs retain priority over upgrades.

Typed readers bind inventory fields or properties once, supporting the 3.x API changes. Error logging also binds the runtime's `Log.Error` overload. Gameplay callbacks perform no reflection, dictionary lookup, boxing, allocation or file access. There is no assembly dependency on Undead Legacy or BepInEx.

The transpiler requires exactly one native upgrade condition with no entry points or exception boundaries inside it. Initialisation failures are logged and roll back only Reppers' patches. Mods that replace the repair methods or perform independent upgrades can conflict.

## Build and test

Requires a **.NET 8+ SDK**, the game assemblies and its runtime Harmony. Production targets **.NET Standard 2.1**.

Set `SEVEN_DAYS_TO_DIE_DIR` or append `-p:GameDir="/path/to/7 Days To Die"` to each command. Otherwise the usual Steam directory is used. Select a separate UL installation explicitly.

```sh
dotnet build Reppers.csproj -c Release
dotnet run --project tests/Reppers.Tests.csproj -c Release
dotnet build Reppers.csproj -c Release -t:PackageModlet
```

Builds prefer `BepInEx/core/0Harmony.dll` when present, otherwise `Mods/0_TFP_Harmony/0Harmony.dll`. Override with `-p:HarmonyDir="/path/to/runtime/Harmony"`. Tests require `Mono.Cecil.dll` beside Harmony or at `-p:CecilPath="/path/to/Mono.Cecil.dll"`.

The harness checks settings, ownership, emitted gates and prefixes, installed method shapes, binary API compatibility, startup bindings, rollback and per-call allocations. It runs without Unity or native Harmony detours. For cross-version checks, invoke the compiled test DLL directly with paths to `Assembly-CSharp.dll`, runtime `0Harmony.dll`, the **same** production `Reppers.dll`, and optional `UndeadLegacy.dll`; `dotnet run` rebuilds production for the selected game.

Packaging stages four files under `artifacts/package/Reppers/`: `Reppers.dll`, `ModInfo.xml`, `Settings.xml` and `README_PLAYER.md` renamed to `README.md`. It writes `dist/Reppers-<version>.zip`, using the version in `Reppers.csproj`. Game and Harmony assemblies are excluded. Builds and tests never install the mod.

## Manual validation

Look for `[Reppers] Enabled` in the game log, naming the binding and repair targets. In a disposable world:

1. Repair a damaged, upgradeable block without the modifier: repair fully, then stop without spending upgrade materials.
2. Hold the modifier: repair first, then upgrade with native requirements and costs.
3. Release during single-hit or multi-hit upgrade work: cancel the pending upgrade; pressing again must restart progress.
4. Toggle the modifier while changing blocks. Check missing materials, UL research, broken tools, protected blocks and tool restrictions.
5. Configure `Control` or `Mouse3`, restart and confirm Shift alone no longer permits upgrades.
6. Check a listen-server host, modded and unmodded clients, reconnects and a dedicated server. One player's binding must not affect another player's upgrades or costs.
