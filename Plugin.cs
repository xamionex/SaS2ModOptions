using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Timers;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.NET.Common;
using HarmonyLib;

namespace SaS2ModOptions;

[BepInPlugin(PluginInfo.PluginGuid, PluginInfo.PluginName, PluginInfo.PluginVersion)]
// ReSharper disable once ClassNeverInstantiated.Global
public class SaS2ModOptions : BasePlugin
{
    internal static SaS2ModOptions Instance;
    internal static readonly List<RegisteredConfig> RegisteredConfigs = [];
    internal static ConfigEntry<bool> WrapDown;
    internal static ConfigEntry<bool> WrapUp;
    internal static ConfigEntry<bool> RememberLastPosition;
    internal static ConfigEntry<bool> DodgeBlockSwitchMods;
    internal static Keybind SwitchModKeyBind;
    internal static ConfigEntry<float> MenuWidth;
    internal static ConfigEntry<float> MenuHeight;
    private Harmony _harmony;
    private FileSystemWatcher _configWatcher;
    private Timer _debounceTimer;

    public override void Load()
    {
        Instance = this;

        WrapDown = Config.Bind("Navigation", "WrapDown", true,
            "When on, pressing down on the last option wraps around to the top of the menu.");
        WrapUp = Config.Bind("Navigation", "WrapUp", true,
            "When on, pressing up on the top tab row wraps around to the bottom of the menu.");
        RememberLastPosition = Config.Bind("Navigation", "RememberLastPosition", true,
            "When on, reopening the menu restores the last selected mod, category and option.");
        DodgeBlockSwitchMods = Config.Bind("Navigation", "DodgeBlockSwitchMods", true,
            "When on, Dodge (LeftShift / R2) switches to the previous mod tab and Block (LeftCtrl / L2) switches to the next mod tab.");
        var switchModKey = Config.Bind("Navigation", "SwitchModKey", "None|None|0|0|1",
            "Extra key or button that switches to the next mod tab.");
        MenuWidth = Config.Bind("Appearance", "MenuWidth", 1.0f,
            "Width of the Mod Options menu, from 0.5 to 2. 1 is the default width.");
        MenuHeight = Config.Bind("Appearance", "MenuHeight", 1.0f,
            "Height of the Mod Options menu, from 0.5 to 1.2. 1 is the default height.");

        RegisterConfig(WrapDown, "Mod Options", "Navigation", "Wrap Around When Going Down", 1);
        RegisterConfig(WrapUp, "Mod Options", "Navigation", "Wrap Around When Going Up", 2);
        RegisterConfig(RememberLastPosition, "Mod Options", "Navigation", "Remember Last Position", 3);
        RegisterConfig(DodgeBlockSwitchMods, "Mod Options", "Navigation", "Dodge/Block Switch Mods", 4);
        RegisterKeybind(switchModKey, "Mod Options", "Navigation", "Switch Mod Tab", 5);
        SwitchModKeyBind = RegisteredConfigs[RegisteredConfigs.Count - 1].Keybind;
        RegisterConfig(MenuWidth, "Mod Options", "Appearance", "Menu Width", 1,
            minValue: LevelModOptions.MinMenuSize, maxValue: LevelModOptions.MaxMenuWidth);
        RegisterConfig(MenuHeight, "Mod Options", "Appearance", "Menu Height", 2,
            minValue: LevelModOptions.MinMenuSize, maxValue: LevelModOptions.MaxMenuHeight);

        var configDirectory = Path.GetDirectoryName(Config.ConfigFilePath);
        var configFileName = Path.GetFileName(Config.ConfigFilePath);
        if (!string.IsNullOrEmpty(configDirectory))
        {
            _configWatcher = new FileSystemWatcher(configDirectory, configFileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true
            };
            _debounceTimer = new Timer(1000) { AutoReset = false };
            _debounceTimer.Elapsed += (_, _) =>
            {
                Config.Reload();
                Log.LogInfo("Configuration reloaded.");
            };
            _configWatcher.Changed += (_, _) =>
            {
                _debounceTimer.Stop();
                _debounceTimer.Start();
            };
        }

        _harmony = new Harmony(PluginInfo.PluginGuid);
        _harmony.PatchAll();
        Log.LogInfo($"{PluginInfo.PluginName} v{PluginInfo.PluginVersion} loaded.");
    }

    public override bool Unload()
    {
        _configWatcher?.Dispose();
        _debounceTimer?.Dispose();
        _harmony?.UnpatchSelf();
        return base.Unload();
    }

    /// For a global config entry that was registered as perPlayer=true, returns the player-specific entry (creates it on first access, falling back to the global value).
    // ReSharper disable once UnusedMember.Global
    public static ConfigEntryBase GetPlayerConfigEntry(ConfigEntryBase globalEntry, int playerId)
    {
        var registered = RegisteredConfigs.FirstOrDefault(rc => rc.GlobalEntry == globalEntry);
        if (registered == null)
        {
            Instance.Log.LogError($"Config entry {globalEntry.Definition.Key} is not registered with SaS2ModOptions.");
            return globalEntry;
        }

        if (!registered.IsPerPlayer)
        {
            Instance.Log.LogWarning(
                $"Config entry {globalEntry.Definition.Key} is not per-player. Returning global entry.");
            return globalEntry;
        }

        return registered.GetEntryForPlayer(playerId);
    }

    /// <summary>
    /// Register a config entry to appear in the Mod Options menu.
    /// </summary>
    /// <param name="entry">The BepInEx config entry to expose.</param>
    /// <param name="modName">Section header shown in the menu (typically your mod's name).</param>
    /// <param name="displayName">Label shown next to the value, {value} in it is replaced with the value text.</param>
    /// <param name="order">Ascending sort order within the section.</param>
    /// <param name="perPlayer">
    ///     When true, each local-coop player gets their own independent copy of the setting.
    /// </param>
    /// <param name="acceptableValues">
    ///     Optional list of valid string values for <see cref="ConfigEntry{T}"/> entries whose type is <see cref="string"/>.
    ///     When provided, Left/Right cycle through the list.
    ///     Color strings (four comma-separated numbers) are handled separately and ignore this.
    /// </param>
    // ReSharper disable once UnusedMember.Global
    public static void RegisterConfig(ConfigEntryBase entry, string modName, string displayName, int order = 0,
        bool perPlayer = false, string[] acceptableValues = null)
    {
        RegisterConfig(entry, modName, null, displayName, order, perPlayer, acceptableValues, false);
    }

    /// <summary>
    /// Register a config entry to appear in the Mod Options menu.
    /// </summary>
    /// <param name="entry">The BepInEx config entry to expose.</param>
    /// <param name="modName">Mod name shown in the top tab row.</param>
    /// <param name="displayName">Label shown next to the value, {value} in it is replaced with the value text.</param>
    /// <param name="order">Ascending sort order within the section.</param>
    /// <param name="perPlayer">
    ///     When true, each local-coop player gets their own independent copy of the setting.
    /// </param>
    /// <param name="acceptableValues">
    ///     Optional list of valid string values for <see cref="ConfigEntry{T}"/> entries whose type is <see cref="string"/>.
    ///     When provided, Left/Right cycle through the list.
    ///     Color strings (four comma-separated numbers) are handled separately and ignore this.
    /// </param>
    /// <param name="showAsPercent">
    ///     When true and the entry type is <see cref="float"/>, the value is displayed as a percentage (1.0 = 100%) instead of a raw float.
    /// </param>
    // ReSharper disable once UnusedMember.Global
    public static void RegisterConfig(ConfigEntryBase entry, string modName, string displayName, int order = 0,
        bool perPlayer = false, string[] acceptableValues = null, bool showAsPercent = false)
    {
        RegisterConfig(entry, modName, null, displayName, order, perPlayer, acceptableValues, showAsPercent);
    }
    
    // Backward-compatible overload (4 params)
    // ReSharper disable once UnusedMember.Global
    public static void RegisterConfig(ConfigEntryBase entry, string modName, string displayName, int order)
    {
        RegisterConfig(entry, modName, null, displayName, order, false, null, false);
    }

    /// <summary>
    /// Register a config entry to appear in the Mod Options menu.
    /// </summary>
    /// <param name="entry">The BepInEx config entry to expose.</param>
    /// <param name="modName">Mod name shown in the top tab row.</param>
    /// <param name="category">Category shown in the second tab row. When null, the mod name is used.</param>
    /// <param name="displayName">Label shown next to the value, {value} in it is replaced with the value text.</param>
    /// <param name="order">Ascending sort order within the section.</param>
    /// <param name="perPlayer">
    ///     When true, each local-coop player gets their own independent copy of the setting.
    /// </param>
    /// <param name="acceptableValues">
    ///     Optional list of valid string values for <see cref="ConfigEntry{T}"/> entries whose type is <see cref="string"/>.
    ///     When provided, Left/Right cycle through the list.
    ///     Color strings (four comma-separated numbers) are handled separately and ignore this.
    /// </param>
    /// <param name="showAsPercent">
    ///     When true and the entry type is <see cref="float"/>, the value is displayed as a percentage (1.0 = 100%) instead of a raw float.
    /// </param>
    // ReSharper disable once UnusedMember.Global
    public static void RegisterConfig(ConfigEntryBase entry, string modName, string category, string displayName, int order = 0,
        bool perPlayer = false, string[] acceptableValues = null, bool showAsPercent = false)
    {
        RegisteredConfigs.Add(new RegisteredConfig(entry, modName, category, displayName, order, perPlayer, acceptableValues, null, showAsPercent));
    }

    /// <summary>
    /// Register a number option with a minimum and maximum value, without a category.
    /// See the overload with a category for the parameters.
    /// </summary>
    // ReSharper disable once UnusedMember.Global
    public static void RegisterConfig(ConfigEntryBase entry, string modName, string displayName, int order,
        double? minValue, double? maxValue = null, bool perPlayer = false, bool showAsPercent = false)
    {
        RegisterConfig(entry, modName, null, displayName, order, minValue, maxValue, perPlayer, showAsPercent);
    }

    /// <summary>
    /// Register a number option with a minimum and maximum value.
    /// The limits apply to changes made in the menu.
    /// Bind the entry with an <see cref="AcceptableValueRange{T}"/> to also limit values from the config file.
    /// </summary>
    /// <param name="entry">The BepInEx config entry to expose. Other types than <see cref="int"/> and <see cref="float"/> ignore the limits.</param>
    /// <param name="modName">Mod name shown in the top tab row.</param>
    /// <param name="category">Category shown in the second tab row. When null, the mod name is used.</param>
    /// <param name="displayName">Label shown next to the value, {value} in it is replaced with the value text.</param>
    /// <param name="order">Ascending sort order within the section.</param>
    /// <param name="minValue">
    ///     Lowest value the menu can set, or null for no minimum.
    ///     Use whole numbers for <see cref="int"/> entries.
    /// </param>
    /// <param name="maxValue">
    ///     Highest value the menu can set, or null for no maximum.
    ///     Use whole numbers for <see cref="int"/> entries.
    /// </param>
    /// <param name="perPlayer">
    ///     When true, each local-coop player gets their own independent copy of the setting.
    /// </param>
    /// <param name="showAsPercent">
    ///     When true and the entry type is <see cref="float"/>, the value is displayed as a percentage (1.0 = 100%) instead of a raw float.
    ///     The limits stay raw, so a maximum of 2 is 200%.
    /// </param>
    // minValue has no default on purpose, because calls without limits would then be ambiguous with the overloads above.
    // ReSharper disable once UnusedMember.Global
    public static void RegisterConfig(ConfigEntryBase entry, string modName, string category, string displayName, int order,
        double? minValue, double? maxValue = null, bool perPlayer = false, bool showAsPercent = false)
    {
        if (minValue > maxValue)
            throw new ArgumentException($"minValue {minValue} is higher than maxValue {maxValue} for \"{displayName}\".");

        RegisteredConfigs.Add(new RegisteredConfig(entry, modName, category, displayName, order, perPlayer, null, null, showAsPercent)
        {
            MinValue = minValue,
            MaxValue = maxValue
        });
    }

    /// <summary>
    /// Register a rebindable key/button combo to appear in the Mod Options menu.
    /// The combo is stored in a string config entry (format "KbMod|KbKey|PadMod|PadButton");
    /// passing the entry (rather than a Keybind instance) keeps callers free of a hard
    /// dependency on this assembly's <see cref="Keybind"/> type, so they can keep their own copy.
    /// In the menu the row shows the current combo; Accept (or left-click) enters capture mode
    /// where the next pressed keyboard or gamepad combo is bound (Escape cancels).
    /// </summary>
    // ReSharper disable once UnusedMember.Global
    public static void RegisterKeybind(ConfigEntry<string> entry, string modName, string displayName, int order = 0)
    {
        RegisterKeybind(entry, modName, null, displayName, order);
    }

    /// <summary>
    /// Register a rebindable key/button combo to appear in the Mod Options menu.
    /// The combo is stored in a string config entry (format "KbMod|KbKey|PadMod|PadButton");
    /// passing the entry (rather than a Keybind instance) keeps callers free of a hard
    /// dependency on this assembly's <see cref="Keybind"/> type, so they can keep their own copy.
    /// In the menu the row shows the current combo; Accept (or left-click) enters capture mode
    /// where the next pressed keyboard or gamepad combo is bound (Escape cancels).
    /// </summary>
    // ReSharper disable once UnusedMember.Global
    public static void RegisterKeybind(ConfigEntry<string> entry, string modName, string category, string displayName, int order = 0)
    {
        RegisteredConfigs.Add(new RegisteredConfig(entry, modName, category, displayName, order, false, null, new Keybind(entry)));
    }

    /// <summary>
    /// Change the label of a registered option, also while the menu is open.
    /// Rows keep the position they have with the label they were registered with.
    /// </summary>
    /// <param name="entry">The config entry that was registered.</param>
    /// <param name="displayName">New label, {value} in it is replaced with the value text. Null restores the registered label.</param>
    // ReSharper disable once UnusedMember.Global
    public static void SetDisplayName(ConfigEntryBase entry, string displayName)
    {
        SetNameText(entry, displayName == null ? null : _ => displayName);
    }

    /// <summary>
    /// Build the label of a registered option from its current value.
    /// Rows keep the position they have with the label they were registered with.
    /// </summary>
    /// <param name="entry">The config entry that was registered.</param>
    /// <param name="getDisplayName">
    ///     Gets the current value and returns the label, {value} in it is replaced with the value text.
    ///     Runs on the game thread every frame, so it must be fast.
    ///     For per-player options it gets the value of the player who has the menu open.
    ///     Return null for the registered label, or pass null to remove the function.
    /// </param>
    // ReSharper disable once UnusedMember.Global
    public static void SetDisplayName<T>(ConfigEntry<T> entry, Func<T, string> getDisplayName)
    {
        SetNameText(entry, getDisplayName == null ? null : value => getDisplayName((T)value));
    }

    /// <summary>
    /// Build the value text of a registered option from its current value, for example "Off" instead of 0.
    /// This only changes the text, not the value.
    /// </summary>
    /// <param name="entry">The config entry that was registered.</param>
    /// <param name="getValueText">
    ///     Gets the current value and returns the text shown on the right side of the row and for {value} in the label.
    ///     Runs on the game thread every frame, so it must be fast.
    ///     For per-player options it gets the value of the player who has the menu open.
    ///     Return null for the normal text, or pass null to remove the function.
    /// </param>
    // ReSharper disable once UnusedMember.Global
    public static void SetValueText<T>(ConfigEntry<T> entry, Func<T, string> getValueText)
    {
        var text = getValueText == null ? null : new RowText("Value text", value => getValueText((T)value));
        foreach (var row in FindRows(entry)) row.ValueText = text;
    }

    /// <summary>
    /// Show or hide a registered option, also while the menu is open.
    /// This only hides the row, the setting keeps its value.
    /// Tabs without any visible rows are hidden too.
    /// </summary>
    /// <param name="entry">The config entry that was registered.</param>
    /// <param name="visible">False hides the option. Options are visible until this is called.</param>
    // ReSharper disable once UnusedMember.Global
    public static void SetVisibility(ConfigEntryBase entry, bool visible)
    {
        foreach (var row in FindRows(entry)) row.Hidden = !visible;
    }

    /// <summary>
    /// Show or hide the value on the right side of a registered option, also while the menu is open.
    /// The option can still be changed, and {value} in its label still shows the value.
    /// The prompts for rebinding a key and editing a color are always shown.
    /// </summary>
    /// <param name="entry">The config entry that was registered.</param>
    /// <param name="visible">False hides the value. Values are visible until this is called.</param>
    // ReSharper disable once UnusedMember.Global
    public static void SetValueVisibility(ConfigEntryBase entry, bool visible)
    {
        foreach (var row in FindRows(entry)) row.ValueHidden = !visible;
    }

    private static void SetNameText(ConfigEntryBase entry, Func<object, string> getText)
    {
        var text = getText == null ? null : new RowText("Display name", getText);
        foreach (var row in FindRows(entry)) row.NameText = text;
    }

    /// The rows of a config entry, logs an error when there are none.
    private static List<RegisteredConfig> FindRows(ConfigEntryBase entry)
    {
        // Button rows have no entry, so null must not match them.
        var rows = RegisteredConfigs.Where(rc => entry != null && rc.GlobalEntry == entry).ToList();
        if (rows.Count == 0)
            Instance.Log.LogError($"Config entry {entry?.Definition.Key ?? "null"} is not registered with SaS2ModOptions.");
        return rows;
    }

    /// <summary>
    /// Register a button row that is not tied to a config entry.
    /// Accept or a left click runs <paramref name="activate"/>.
    /// The callbacks run on the game thread, <paramref name="label"/>, <paramref name="value"/> and <paramref name="visible"/> every frame, so they must be fast.
    /// </summary>
    /// <param name="modName">Mod name shown in the top tab row.</param>
    /// <param name="category">Category shown in the second tab row. When null, the mod name is used.</param>
    /// <param name="label">Text shown on the left side of the row. Rows with the same order are sorted by the label they have when the menu opens.</param>
    /// <param name="value">Text shown on the right side of the row. Can be null.</param>
    /// <param name="activate">Called when the row is used. Can be null for a row that only shows text.</param>
    /// <param name="order">Ascending sort order within the section.</param>
    /// <param name="description">Text shown under the control tips while the row is selected.</param>
    /// <param name="visible">When it returns false the row is hidden, also while the menu is open. Null means always visible.</param>
    // ReSharper disable once UnusedMember.Global
    public static void RegisterAction(string modName, string category, Func<string> label, Func<string> value,
        Action activate, int order = 0, string description = null, Func<bool> visible = null)
    {
        if (label == null) throw new ArgumentNullException(nameof(label));
        RegisteredConfigs.Add(new RegisteredConfig(null, modName, category, null, order, false)
        {
            Action = new ActionRow(label, value, activate, description, visible)
        });
    }

    /// The callbacks of a button row, see RegisterAction.
    internal class ActionRow(Func<string> label, Func<string> value, Action activate, string description,
        Func<bool> visible)
    {
        public string Label => label() ?? "";
        public string Value => value?.Invoke() ?? "";
        public string Description => description;
        public bool Visible => visible?.Invoke() ?? true;

        public void Activate()
        {
            try
            {
                activate?.Invoke();
            }
            catch (Exception ex)
            {
                Instance.Log.LogError($"Action \"{Label}\" failed: {ex}");
            }
        }
    }

    /// Text that a mod builds from the current value, see SetDisplayName and SetValueText.
    internal class RowText(string kind, Func<object, string> getText)
    {
        private bool _failed;

        /// Returns null when the row should show its normal text.
        public string Get(ConfigEntryBase entry)
        {
            try
            {
                return getText(entry.BoxedValue);
            }
            catch (Exception ex)
            {
                // This runs every frame, so only the first error is logged.
                if (!_failed) Instance.Log.LogError($"{kind} of \"{entry.Definition.Key}\" failed: {ex}");
                _failed = true;
                return null;
            }
        }
    }

    public class RegisteredConfig(
        ConfigEntryBase entry,
        string modName,
        string category,
        string displayName,
        int order,
        bool perPlayer,
        string[] acceptableValues = null,
        Keybind keybind = null,
        bool showAsPercent = false)
    {
        /// Null for button rows.
        public ConfigEntryBase GlobalEntry { get; } = entry;
        public string ModName { get; } = modName;
        public string Category { get; } = category ?? modName;

        /// The label from the registration, the menu shows NameText instead when a mod has set it.
        public string DisplayName => Action != null ? Action.Label : displayName;

        /// Null when the mod did not change the text.
        internal RowText NameText { get; set; }
        internal RowText ValueText { get; set; }

        /// Set by mods, see SetVisibility and SetValueVisibility.
        internal bool Hidden { get; set; }
        internal bool ValueHidden { get; set; }

        public int Order { get; } = order;
        public bool IsPerPlayer { get; } = perPlayer;

        /// Non-null when this row is a rebindable key/button combo (see Keybind).
        public Keybind Keybind { get; } = keybind;
        public bool IsKeybind => Keybind != null;

        /// Non-null when this row is a button without a config entry.
        internal ActionRow Action { get; set; }

        internal bool IsVisible => !Hidden && (Action == null || Action.Visible);

        /// When true and the entry type is <see cref="float"/>, the value is displayed as a percentage.
        public bool IsPercent { get; } = showAsPercent;

        /// <summary>
        /// When non-null and the entry type is <see cref="string"/>, Left/Right cycle through these values in the Mod Options menu.
        /// </summary>
        public string[] AcceptableValues { get; } = acceptableValues;

        /// Limits for numbers changed in the menu, null means no limit.
        internal double? MinValue { get; set; }
        internal double? MaxValue { get; set; }

        /// Keeps a number between MinValue and MaxValue.
        internal double Clamp(double value)
        {
            if (value < MinValue) return MinValue.Value;
            return value > MaxValue ? MaxValue.Value : value;
        }

        private readonly Dictionary<int, ConfigEntryBase> _playerEntries = new();

        public ConfigEntryBase GetEntryForPlayer(int playerId)
        {
            if (!IsPerPlayer) return GlobalEntry;
            if (_playerEntries.TryGetValue(playerId, out var existing)) return existing;

            // Create player-specific key: "SettingName_P1", "SettingName_P2"
            var playerKey = $"{GlobalEntry.Definition.Key}_P{playerId + 1}";
            var configFile = GlobalEntry.ConfigFile;

            // Bind a new entry of the same type
            ConfigEntryBase playerEntry = GlobalEntry.SettingType switch
            {
                var t when t == typeof(bool) => configFile.Bind(GlobalEntry.Definition.Section, playerKey,
                    ((ConfigEntry<bool>)GlobalEntry).Value, GlobalEntry.Description),
                var t when t == typeof(int) => configFile.Bind(GlobalEntry.Definition.Section, playerKey,
                    ((ConfigEntry<int>)GlobalEntry).Value, GlobalEntry.Description),
                var t when t == typeof(float) => configFile.Bind(GlobalEntry.Definition.Section, playerKey,
                    ((ConfigEntry<float>)GlobalEntry).Value, GlobalEntry.Description),
                // The enum type is only known at runtime, and BepInEx does not accept the value as an object.
                var t when t.IsEnum => (ConfigEntryBase)AccessTools.Method(typeof(RegisteredConfig), nameof(BindEnum), null, [t])
                    .Invoke(this, [playerKey]),
                var t when t == typeof(string) => configFile.Bind(GlobalEntry.Definition.Section, playerKey,
                    (string)GlobalEntry.BoxedValue, GlobalEntry.Description),
                _ => throw new NotSupportedException($"Unsupported config type: {GlobalEntry.SettingType}")
            };
            _playerEntries[playerId] = playerEntry;
            return playerEntry;
        }

        private ConfigEntryBase BindEnum<T>(string key) => GlobalEntry.ConfigFile.Bind(GlobalEntry.Definition.Section,
            key, ((ConfigEntry<T>)GlobalEntry).Value, GlobalEntry.Description);
    }
}
