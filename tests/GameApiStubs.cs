using System.Collections.Generic;
using UnityEngine;

// Only API shapes and observations; UL's repair, upgrade and resource logic is not simulated.
public class EntityAlive { }

public sealed class EntityPlayerLocal : EntityAlive { }

public sealed class ItemInventoryData
{
    public readonly EntityAlive holdingEntity;
    public World world;

    public ItemInventoryData() : this(new EntityPlayerLocal()) { }

    public ItemInventoryData(EntityAlive holder)
    {
        holdingEntity = holder;
        world = new World { PrimaryPlayer = holder as EntityPlayerLocal };
    }
}

public sealed class World
{
    public EntityPlayerLocal? PrimaryPlayer;

    public EntityPlayerLocal? GetPrimaryPlayer() => PrimaryPlayer;
}

public class ItemActionData
{
    public ItemInventoryData invData = new();
    public bool ObservedQueuedHit;
}

public abstract class ItemAction
{
    public virtual void ExecuteAction(ItemActionData _actionData, bool _bReleased) { }
    public virtual void OnHoldingUpdate(ItemActionData _actionData) { }
}

public sealed class ItemActionULM_Repair : ItemAction
{
    public enum EnumRepairType { None, Repair, Upgrade }

    public sealed class InventoryDataRepair : ItemActionData
    {
        public EnumRepairType repairType;
        public bool bUseStarted;
        public float upgradePerc;
    }

    public bool isUpgradeItem = true;
    public bool bUpgradeCountChanged;
    public int blockUpgradeCount;

    public override void ExecuteAction(ItemActionData _actionData, bool _bReleased) { }

    public override void OnHoldingUpdate(ItemActionData _actionData)
    {
        _actionData.ObservedQueuedHit = bUpgradeCountChanged;
    }
}

public sealed class ItemActionRepair : ItemAction
{
    // Private fields and different enum values exercise binding without UL's publicized API or numeric assumptions.
    internal enum EnumRepairType { None = 7, Repair = 9, Upgrade = 11 }

    internal sealed class InventoryDataRepair : ItemActionData
    {
        internal EnumRepairType repairType;
        internal bool bUseStarted;
        internal float upgradePerc;
    }

    private bool isUpgradeItem = true;
    private bool bUpgradeCountChanged;
    private int blockUpgradeCount;

    internal bool UpgradeAllowed { get => isUpgradeItem; set => isUpgradeItem = value; }
    internal bool Queued { get => bUpgradeCountChanged; set => bUpgradeCountChanged = value; }
    internal int HitCount { get => blockUpgradeCount; set => blockUpgradeCount = value; }

    public override void ExecuteAction(ItemActionData _actionData, bool _bReleased) { }

    public override void OnHoldingUpdate(ItemActionData _actionData)
    {
        _actionData.ObservedQueuedHit = bUpgradeCountChanged;
    }
}

public static class TestInput
{
    public static bool ShiftHeld
    {
        set
        {
            Input.KeysHeld.Remove(KeyCode.LeftShift);
            Input.KeysHeld.Remove(KeyCode.RightShift);
            if (value) Input.KeysHeld.Add(KeyCode.LeftShift);
        }
    }

    public static int ReadCount => Input.ReadCount;
}

namespace UnityEngine
{
    public static class Input
    {
        public static HashSet<KeyCode> KeysHeld { get; } = new();
        public static int ReadCount;

        public static bool GetKey(KeyCode key)
        {
            ReadCount++;
            return KeysHeld.Contains(key);
        }
    }
}

public interface IModApi
{
    void InitMod(Mod _modInstance);
}

public sealed class Mod
{
    public string Path = "";
}

public static class GameManager
{
    public static bool IsDedicatedServer;
}

public static class Log
{
    public static List<string> Messages { get; } = new();

    public static void Out(string message) => Messages.Add(message);

    public static void Error(string message) => Messages.Add(message);
}
