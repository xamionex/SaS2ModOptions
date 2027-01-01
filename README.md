# SaS2ModOptions

Adds in-game options for some of my other mods, does nothing by itself

## Changing labels

Write `{value}` in a label to show the current value there. It uses the same text as the right side of the row.

```csharp
SaS2ModOptions.SaS2ModOptions.RegisterConfig(Kills, "My Mod", "Enemies", "{value} kills needed to spawn minions", 1, minValue: 0);
```

Use `{{value}}` in `$"..."` strings.

Use `SetDisplayName` and `SetValueText` after registering to build the texts with your own code:

```csharp
SaS2ModOptions.SaS2ModOptions.SetDisplayName(Kills, kills => kills == 0
    ? "Kills needed to spawn minions (off)"
    : "{value} kills needed to spawn minions");
SaS2ModOptions.SaS2ModOptions.SetValueText(Kills, kills => kills == 0 ? "Off" : null);
```

- Return null to show the normal text.
- `SetDisplayName(Kills, "New label")` changes the label without a function.
- The functions run every frame while the row is visible, so they must be fast.
- Rows are sorted by the label they were registered with, so they do not move when the label changes.

`SetDisplayName` and `SetValueText` need Mod Options 1.7.0. Older versions show `{value}` as plain text.
To still load with an older version, call them in their own method and catch the error:

```csharp
try { SetLabels(); }
catch (MissingMethodException) { }

[MethodImpl(MethodImplOptions.NoInlining)]
private static void SetLabels()
{
    SaS2ModOptions.SaS2ModOptions.SetValueText(Kills, kills => kills == 0 ? "Off" : null);
}
```

Made with https://github.com/xamionex/SaltAndSacrificeBepInExTemplate
