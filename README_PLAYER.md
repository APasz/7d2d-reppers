# Reppers

Separate block repairs from upgrades in **7 Days to Die**, including **Undead Legacy** repair tools.

## Compatibility

Supports v1.4+ (prior versions may work but are untested), and Undead Legacy.

## Controls

Use your normal repair action (**right-click** by default):

- **Repair alone:** repair fully, then stop.
- **Hold Shift while repairing:** repair first, then allow upgrades. Either Shift key works.
- **Release Shift:** cancel pending upgrades and reset unfinished upgrade progress. Repairs remain available.

## Settings

Edit `Settings.xml` beside `Reppers.dll`, then restart the game:

```xml
<Reppers upgradeModifier="Shift" />
```

Use `Shift`, `Control`/`Ctrl`, `Alt`, or a Unity keyboard/mouse button name such as `LeftShift`, `F` or `Mouse3`. Names are case-insensitive. The chosen button retains its normal game action. Joysticks, combinations and toggles are unsupported; see the comments in `Settings.xml` for more examples.

Missing settings use the default; invalid settings stop initialisation.

## Install or update

1. Exit the game.
2. Extract the archive's `Reppers` folder into your game's `Mods` folder. The DLL, `ModInfo.xml` and `Settings.xml` belong directly inside `Mods/Reppers/`.
3. Launch with **Easy Anti-Cheat (EAC) disabled**.


Each player wanting the behaviour installs the mod on their client. To uninstall, exit the game and remove `Mods/Reppers/`.

## License

Licensed under [GNU GPL v3.0 only](LICENSE) (`GPL-3.0-only`). Game and third-party assemblies/assets are not bundled.

## Links

- [GitHub](https://github.com/APasz/7d2d-reppers)
- [Nexus Mods](https://www.nexusmods.com/7daystodie/mods/14546)
- [7daystodiemods.com](https://7daystodiemods.com/mods/reppers)

## Support

Support development on [Ko-fi](https://ko-fi.com/apasz).
