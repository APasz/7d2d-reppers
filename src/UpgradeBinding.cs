using System;
using UnityEngine;

namespace Reppers;

internal sealed class UpgradeBinding
{
    private readonly KeyCode primary;
    private readonly KeyCode? secondary;

    internal string Name { get; }

    private UpgradeBinding(string name, KeyCode primary, KeyCode? secondary = null)
    {
        Name = name;
        this.primary = primary;
        this.secondary = secondary;
    }

    internal bool IsHeld => Input.GetKey(primary) || (secondary.HasValue && Input.GetKey(secondary.Value));

    internal static UpgradeBinding Parse(string name)
    {
        string value = name.Trim();
        switch (value.ToUpperInvariant())
        {
            case "SHIFT": return new UpgradeBinding("Shift", KeyCode.LeftShift, KeyCode.RightShift);
            case "CONTROL":
            case "CTRL": return new UpgradeBinding("Control", KeyCode.LeftControl, KeyCode.RightControl);
            case "ALT": return new UpgradeBinding("Alt", KeyCode.LeftAlt, KeyCode.RightAlt);
        }

        // Accept named keyboard/mouse buttons, not enum numbers, combinations or raw joystick indices.
        if (value.Length == 0 || !char.IsLetter(value[0]) || value.IndexOf(',') >= 0
            || !Enum.TryParse(value, ignoreCase: true, out KeyCode key) || !Enum.IsDefined(typeof(KeyCode), key)
            || key == KeyCode.None || key >= KeyCode.JoystickButton0)
        {
            throw new FormatException($"Unknown upgrade modifier '{name}'. Use Shift, Control, Alt, or a Unity keyboard/mouse KeyCode name (for example F or Mouse3).");
        }

        return new UpgradeBinding(key.ToString(), key);
    }
}
