using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using Common;
using HarmonyLib;
using Menumancer.hud;
using Menumancer.UIFormat;
using ProjectMage;
using ProjectMage.character;
using ProjectMage.config;
using ProjectMage.gamestate;
using ProjectMage.player;
using ProjectMage.player.menu;

namespace SaS2ModOptions;

public class LevelModOptions : LevelBase
{
    // Full sorted config list, doesn't change
    private List<SaS2ModOptions.RegisteredConfig> _allConfigs;

    // Configs for the currently active tab only
    private List<SaS2ModOptions.RegisteredConfig> _displayedConfigs;

    // Tab state: row 1 = mods, row 2 = the selected mod's option categories
    private List<string> _modTabs;
    private List<string> _catTabs;
    private int _currentModIndex;
    private int _currentCatIndex;

    private enum TabFocus
    {
        Mods,
        Cats,
        List
    }

    private TabFocus _tabFocus = TabFocus.Mods;

    private int _selectedIndex;
    private int _scrollIndex;
    private int _visibleRows = 8;
    private int _lastSelectedIndex = -1;
    private int _edgeNextMs;
    private bool _edgeScrolling;
    private readonly int _returnScreen;
    private int _currentPlayerId;

    /// Step size used to change number and color options.
    private enum FineTuning
    {
        Finest,
        Fine,
        Rough
    }

    private FineTuning _fineTuning = FineTuning.Fine;

    // Step sizes in the order of FineTuning
    private static readonly float[] FloatSteps = [0.01f, 0.05f, 0.5f];
    private static readonly int[] ColorSteps = [1, 5, 10];
    private static readonly float[] ColorAlphaSteps = [0.01f, 0.05f, 0.1f];

    // Last-position memory, shared across menu instances so reopening the menu restores the previous mod, category and selected option.
    // Not stored as positions, because those change when mods hide rows.
    private static string _lastMod;
    private static readonly Dictionary<string, string> LastCatByMod = new();
    private static readonly Dictionary<string, SaS2ModOptions.RegisteredConfig> LastSelectedByCat = new();

    // UI Constants
    private const float TabBarHeight = 36f; // height of one tab row
    private const float TabPadX = 18f; // horizontal text padding inside each tab
    private const float ItemHeight = 40f;
    private const float TopMargin = 40f; // space above the tab bar
    private const float BottomMargin = 40f; // space kept clear under the last item, above the control tips

    // The control tips keep the screen position they had before the box was made taller to cover tips
    private const float OldBoxHeightFactor = 0.7f;
    private const float TipsOffsetY = 25f;

    private const float BoxHeightFactor = 0.9f;
    private const float BoxOffsetY = 45f; // moves the box down so it covers the tips
    private const float ScreenMargin = 8f; // space kept between the box and the top and bottom screen edges
    private const int MinVisibleRows = 3; // small menu heights are raised until this many options fit

    // Limits of the Menu Width and Menu Height options
    internal const float MinMenuSize = 0.5f;
    internal const float MaxMenuWidth = 2f;
    internal const float MaxMenuHeight = 1.2f; // fills the screen

    // Cached result of FitHeight and the inputs it was computed for
    private float _fitHeight;
    private float _fitRequested;
    private float _fitBoxWidth;
    private int _fitScreenHeight;

    private float _listX;
    private float _listY;
    private float _listWidth;
    private const float ValueWidth = 240f;
    private const float MaxValueWidthFactor = 0.42f;

    // Replaced with the value text in labels
    private const string ValueToken = "{value}";

    // Color Editing State
    private int _colorCompIndex = -1; // -1 = none, 0=R, 1=G, 2=B, 3=A

    // Keybind capture state. Non-null while waiting for the user to press a key/button to rebind.
    private SaS2ModOptions.RegisteredConfig _rebindingConfig;
    private Keybind.Capture _rebindCapture;
    private bool _switchHeld;

    // Mouse hit-test rects recorded during Draw() and consumed by the next Update().
    // Mouse input only applies to the player whose ID == 0 (see MouseMgr), matching vanilla.
    private struct ItemHit
    {
        public int Index;
        public Rectangle Rect;
    }

    private Rectangle[] _modTabHitRects;
    private Rectangle[] _catTabHitRects;
    private readonly List<ItemHit> _itemHitRects = [];

    // 10 = LevelGameMenu, 25 = LevelMainMenu
    public LevelModOptions(Player player, int returnToScreen = 10)
    {
        this.player = player;
        _returnScreen = returnToScreen;
        Init("ModOptions", player);
    }

    public sealed override void Init(string strScreen, Player plr)
    {
        base.Init(strScreen, plr);
        // Make this screen modal to block game input
        if (!screen.uiFlag.Contains(9)) screen.uiFlag.Add(9);
        _currentPlayerId = plr.ID; // 0 = Player1, 1 = Player2

        _allConfigs =
        [
            .. SaS2ModOptions.RegisteredConfigs
                .OrderBy(c => c.ModName)
                .ThenBy(c => c.Order)
                .ThenBy(c => c.DisplayName)
        ];

        _modTabs = GetVisibleMods();
        _currentModIndex = SaS2ModOptions.RememberLastPosition.Value ? Math.Max(0, _modTabs.IndexOf(_lastMod)) : 0;
        _currentCatIndex = 0;
        // Start on the list so Z/X does not switch mods right away on open.
        _tabFocus = TabFocus.List;

        RefreshDisplayedConfigs();

        // Restore the last category for the restored mod.
        if (SaS2ModOptions.RememberLastPosition.Value && _modTabs.Count > 0 &&
            LastCatByMod.TryGetValue(_modTabs[_currentModIndex], out var lastCat) &&
            _catTabs.Contains(lastCat))
        {
            _currentCatIndex = _catTabs.IndexOf(lastCat);
            RefreshDisplayedConfigs();
        }
    }

    private void RefreshDisplayedConfigs()
    {
        if (_modTabs.Count == 0)
        {
            _displayedConfigs = [];
            return;
        }

        var mod = _modTabs[_currentModIndex];
        _catTabs = GetVisibleCategories(mod);
        if (_currentCatIndex >= _catTabs.Count) _currentCatIndex = 0;

        if (_catTabs.Count == 0)
        {
            _displayedConfigs = [];
            return;
        }

        var cat = _catTabs[_currentCatIndex];
        _displayedConfigs = [.. _allConfigs.Where(c => c.ModName == mod && c.Category == cat && c.IsVisible)];

        // Restore the last selected option for this category when remembering is on.
        var catKey = mod + "/" + cat;
        if (SaS2ModOptions.RememberLastPosition.Value && LastSelectedByCat.TryGetValue(catKey, out var lastSel))
            _selectedIndex = Math.Max(0, _displayedConfigs.IndexOf(lastSel));
        else
            _selectedIndex = 0;

        _scrollIndex = 0;
        _lastSelectedIndex = -1;
        _edgeNextMs = 0;
        _edgeScrolling = false;
        _colorCompIndex = -1;
        _fineTuning = FineTuning.Fine;
    }

    // Mods and categories without visible rows get no tab.
    private List<string> GetVisibleMods() => [.. _allConfigs.Where(c => c.IsVisible).Select(c => c.ModName).Distinct()];

    private List<string> GetVisibleCategories(string mod) =>
        [.. _allConfigs.Where(c => c.ModName == mod && c.IsVisible).Select(c => c.Category).Distinct()];

    /// Applies tabs that appeared or disappeared while the menu is open, keeping the same mod and category selected.
    /// Returns false when the selected one is gone, its neighbor is shown then.
    private bool RefreshVisibleTabs()
    {
        var mods = GetVisibleMods();
        if (!mods.SequenceEqual(_modTabs))
        {
            var index = _modTabs.Count > 0 ? mods.IndexOf(_modTabs[_currentModIndex]) : -1;
            _modTabs = mods;
            _modTabHitRects = null;
            _fitRequested = 0f;
            _currentModIndex = index >= 0 ? index : Clamp(_currentModIndex, 0, Math.Max(0, mods.Count - 1));
            if (index < 0)
            {
                _lastMod = mods.ElementAtOrDefault(_currentModIndex);
                ShowNeighborTab(0);
                return false;
            }
        }

        if (_modTabs.Count == 0) return false;

        var cats = GetVisibleCategories(_modTabs[_currentModIndex]);
        if (cats.SequenceEqual(_catTabs)) return true;

        var catIndex = cats.IndexOf(_catTabs[_currentCatIndex]);
        if (catIndex < 0)
        {
            ShowNeighborTab(Math.Min(_currentCatIndex, cats.Count - 1));
            return false;
        }

        _catTabs = cats;
        _catTabHitRects = null;
        _currentCatIndex = catIndex;
        if (_tabFocus == TabFocus.Cats && cats.Count <= 1) _tabFocus = TabFocus.List;
        return true;
    }

    private void ShowNeighborTab(int category)
    {
        // The recorded rects belong to the old tabs and rows, the next Draw records them again.
        _catTabHitRects = null;
        _itemHitRects.Clear();
        _currentCatIndex = category;
        RefreshDisplayedConfigs();
        RememberCategory();
        if (_tabFocus == TabFocus.Cats && _catTabs.Count <= 1) _tabFocus = TabFocus.List;
    }

    /// Applies rows that were shown or hidden while the menu is open, keeping the same row selected.
    private void RefreshVisibleRows()
    {
        if (!RefreshVisibleTabs()) return;

        var mod = _modTabs[_currentModIndex];
        var cat = _catTabs[_currentCatIndex];
        List<SaS2ModOptions.RegisteredConfig> rows =
            [.. _allConfigs.Where(c => c.ModName == mod && c.Category == cat && c.IsVisible)];
        if (rows.SequenceEqual(_displayedConfigs)) return;

        var selected = _selectedIndex < _displayedConfigs.Count ? _displayedConfigs[_selectedIndex] : null;
        _displayedConfigs = rows;
        // The recorded rects belong to the old rows, the next Draw records them again.
        _itemHitRects.Clear();
        _colorCompIndex = -1;
        var index = rows.IndexOf(selected);
        SetSelected(index >= 0 ? index : Clamp(_selectedIndex, 0, Math.Max(0, rows.Count - 1)));
        EnsureVisible();
    }

    private bool HasTabs => _modTabs.Count > 1 || _catTabs is { Count: > 1 };

    /// Switches to the next/previous mod and resets the category selection.
    /// <paramref name="lastCategory"/> selects the last category when wrapping left.
    private void SwitchMod(int dir, bool lastCategory = false)
    {
        _currentModIndex = (_currentModIndex + dir + _modTabs.Count) % _modTabs.Count;
        _currentCatIndex = 0;
        _lastMod = _modTabs[_currentModIndex];
        RefreshDisplayedConfigs();

        if (lastCategory && _catTabs.Count > 1)
        {
            _currentCatIndex = _catTabs.Count - 1;
            RefreshDisplayedConfigs();
        }

        RememberCategory();

        // The new mod may not have a category row; drop focus to the list in that case.
        if (_tabFocus == TabFocus.Cats && _catTabs.Count <= 1)
            _tabFocus = TabFocus.List;
    }

    /// Cycles the category selection, wrapping into the next/previous mod at the ends.
    private void CycleCategories(int dir)
    {
        if (_catTabs.Count > 1)
        {
            var next = _currentCatIndex + dir;
            if (next < 0 || next >= _catTabs.Count)
            {
                // Wrapping left lands on the last category of the previous mod.
                SwitchMod(dir, next < 0);
                return;
            }

            _currentCatIndex = next;
            RememberCategory();
            RefreshDisplayedConfigs();
            return;
        }

        // Single category: wrap into the next/previous mod. Wrapping left lands on the
        // previous mod's last category when that mod has categories.
        SwitchMod(dir, dir < 0);
    }

    /// Records the current mod/category pair for the Remember Last Position feature.
    private void RememberCategory()
    {
        if (_modTabs.Count > 0 && _currentModIndex < _modTabs.Count)
            LastCatByMod[_modTabs[_currentModIndex]] = _catTabs.ElementAtOrDefault(_currentCatIndex);
    }

    // Helper to get the correct ConfigEntryBase for the current player
    private ConfigEntryBase GetActiveEntry(SaS2ModOptions.RegisteredConfig cfg) =>
        cfg.GetEntryForPlayer(_currentPlayerId);

    // Helper to replace missing Math.Clamp in .NET Framework 4.5
    private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));
    private static float Clamp(float value, float min, float max) => Math.Max(min, Math.Min(max, value));

    public override void Update(Character character, float frameTime)
    {
        if (!CanInput()) return;

        // While rebinding, capture the next key press and ignore all other input.
        if (_rebindingConfig != null)
        {
            HandleRebindCapture();
            return;
        }

        RefreshVisibleRows();

        // Mouse navigation (player 0 only). Returns true when it consumes a discrete action (tab click, value click, scroll) so keyboard handling is skipped this frame.
        // Pure hover-select updates the selection but lets keyboard input continue.
        if (HandleMouseInput()) return;

        // While a color channel is active, Up/Down changes the value and Left/Right selects the channel.
        if (_colorCompIndex != -1)
        {
            HandleColorEditKeyboard();
            return;
        }

        var switchKey = SaS2ModOptions.SwitchModKeyBind;
        if (switchKey != null && _modTabs.Count > 1)
        {
            var held = switchKey.Held(GlobalInputMgr.ks, GetPlayerGamePad());
            var justPressed = held && !_switchHeld;
            _switchHeld = held;
            if (justPressed)
            {
                SwitchMod(1);
                PlaySelect();
                return;
            }
        }

        // Dodge (LeftShift / R2) and offhand (LeftCtrl / L2) switch mod tabs from anywhere in the menu.
        // On the pad the triggers are sided: dodge is the right trigger (R2) and moves to the next tab, offhand is the left trigger (L2) and moves to the previous one.
        // The keyboard combos share the same flags and keep their own left = previous, right = next direction (LeftShift / LeftCtrl).
        if (SaS2ModOptions.DodgeBlockSwitchMods.Value && _modTabs.Count > 1)
        {
            var mapping = player.inputProfile?.inputMapping;
            if (mapping != null && mapping.Length > 9)
            {
                var dodgePressed = mapping[8].pressed && !mapping[8].prevPressed;
                var blockPressed = mapping[9].pressed && !mapping[9].prevPressed;
                if (dodgePressed || blockPressed)
                {
                    // Pad input is mirrored because the flags arrive with dodge on the right trigger; the keyboard combos keep LeftShift = previous and LeftCtrl = next.
                    var dir = dodgePressed ? -1 : 1;
                    if (!player.inputProfile.keyMouseEnable) dir = -dir;

                    SwitchMod(dir);
                    PlaySelect();
                    return;
                }
            }
        }

        // Tab navigation: Z/X switches tabs in the hovered row, or in the default row when nothing is hovered.
        // Categories wrap into the next/previous mod at the ends.
        if (player.keys.keyCatLeft || player.keys.keyCatRight)
        {
            var dir = player.keys.keyCatRight ? 1 : -1;
            var mouse = MouseMgr.mLoc;

            var hoveringMods = _modTabHitRects != null && _modTabHitRects.Any(r => PointInRect(mouse, r));
            var hoveringCats = _catTabs.Count > 1 && _catTabHitRects != null &&
                               _catTabHitRects.Any(r => PointInRect(mouse, r));

            if (hoveringMods || (!hoveringCats && _tabFocus == TabFocus.Mods))
            {
                SwitchMod(dir, dir < 0);
                PlaySelect();
                return;
            }

            if (hoveringCats || _tabFocus == TabFocus.Cats)
            {
                CycleCategories(dir);
                PlaySelect();
                return;
            }

            // Nothing hovered and focus is on the list: cycle categories when there are several, otherwise cycle mods.
            // Moving left lands on the previous mod's last category when it has categories.

            if (_catTabs.Count > 1)
                CycleCategories(dir);
            else
                SwitchMod(dir, dir < 0);
            PlaySelect();
            return;
        }

        if (player.keys.keyUp || player.keys.keyDown)
        {
            var up = player.keys.keyUp;
            switch (_tabFocus)
            {
                case TabFocus.Mods:
                    if (up)
                    {
                        // Wrap up: jump from the tab row to the bottom of the list.
                        if (!SaS2ModOptions.WrapUp.Value || _displayedConfigs.Count <= 0) return;
                        _tabFocus = TabFocus.List;
                        SetSelected(_displayedConfigs.Count - 1);
                        PlaySelect();
                        EnsureVisible();
                        return;
                    }

                    // Down enters the category row, or the list when there is only one category.
                    _tabFocus = _catTabs.Count > 1 ? TabFocus.Cats : TabFocus.List;
                    PlaySelect();
                    return;

                case TabFocus.Cats:
                    if (up)
                    {
                        _tabFocus = TabFocus.Mods;
                        PlaySelect();
                        return;
                    }

                    _tabFocus = TabFocus.List;
                    PlaySelect();
                    return;

                case TabFocus.List:
                    if (_displayedConfigs.Count == 0) return;
                    if (up && _selectedIndex == 0)
                    {
                        // Move up into the tab rows; wrap up happens from the mod row instead.
                        _tabFocus = _catTabs.Count > 1 ? TabFocus.Cats : TabFocus.Mods;
                        PlaySelect();
                        return;
                    }

                    break;
            }

            if (_displayedConfigs.Count == 0) return;

            if (up)
            {
                if (_selectedIndex > 0)
                    SetSelected(_selectedIndex - 1);
                else if (SaS2ModOptions.WrapUp.Value)
                    SetSelected(_displayedConfigs.Count - 1);
                else
                    return;
            }
            else
            {
                if (_selectedIndex < _displayedConfigs.Count - 1)
                    SetSelected(_selectedIndex + 1);
                else if (SaS2ModOptions.WrapDown.Value)
                    SetSelected(0);
                else
                    return;
            }

            _colorCompIndex = -1;
            PlaySelect();
            EnsureVisible();
            return;
        }

        // Every row of the category can be hidden, only leaving the menu is possible then.
        if (_displayedConfigs.Count == 0)
        {
            if (player.keys.keyCancel) Close();
            return;
        }

        var config = _displayedConfigs[_selectedIndex];

        if (config.Action != null)
        {
            if (player.keys.keyAccept)
            {
                PlayAccept();
                config.Action.Activate();
            }
            else if (player.keys.keyCancel)
            {
                Close();
            }

            return;
        }

        var activeEntry = GetActiveEntry(config);
        var isColor = IsColorString(activeEntry);
        var isBool = IsBool(activeEntry);
        var isKeybind = config.IsKeybind;
        var valueChanged = false;

        // Reset to default: X-option (Backspace / controller X) works on any option type.
        if (player.keys.keyXOption)
        {
            ResetOption(config);
            PlaySelect();
            return;
        }

        // Keybind: Accept enters capture mode; Y-option (Tab / controller Y) toggles enable/disable.
        if (isKeybind)
        {
            if (player.keys.keyAccept)
            {
                BeginRebind(config);
                return;
            }

            if (player.keys.keyYOption)
            {
                config.Keybind.ToggleEnabled();
                PlaySelect();
                return;
            }
        }

        // Color picker: Accept or Left/Right enters channel edit mode. Up/Down keeps navigating rows until it is active.
        if (isColor && _colorCompIndex == -1 &&
            (player.keys.keyAccept || player.keys.keyLeft || player.keys.keyRight))
        {
            _colorCompIndex = 0;
            _fineTuning = FineTuning.Fine;
            PlayAccept();
            return;
        }

        if ((player.keys.keyLeft || player.keys.keyRight || isBool && player.keys.keyAccept) && !isKeybind)
        {
            ModifyValue(config, player.keys.keyRight, _fineTuning);
            valueChanged = true;
        }
        else if (player.keys.keyAccept && !isColor && !isKeybind)
        {
            CycleFineTuning();
        }

        if (valueChanged)
        {
            GetActiveEntry(config).ConfigFile.Save();
            PlaySelect();
        }

        if (player.keys.keyCancel) Close();
    }

    private void Close()
    {
        PlayCancel();
        Deactivate();
        player.menu.GetLevelByScreen(_returnScreen).Activate();
    }

    // Keyboard handling while a color channel is active.
    private void HandleColorEditKeyboard()
    {
        if (_displayedConfigs is not { Count: > 0 } || _selectedIndex < 0 ||
            _selectedIndex >= _displayedConfigs.Count)
        {
            _colorCompIndex = -1;
            return;
        }

        var config = _displayedConfigs[_selectedIndex];
        if (!IsColorString(GetActiveEntry(config)))
        {
            _colorCompIndex = -1;
            return;
        }

        if (player.keys.keyCancel)
        {
            _colorCompIndex = -1;
            PlayCancel();
            return;
        }

        if (player.keys.keyXOption)
        {
            ResetOption(config);
            PlaySelect();
            return;
        }

        if (player.keys.keyAccept || player.keys.keyYOption)
        {
            CycleFineTuning();
            PlaySelect();
            return;
        }

        if (player.keys.keyLeft || player.keys.keyRight)
        {
            _colorCompIndex = (_colorCompIndex + (player.keys.keyRight ? 1 : 3)) % 4;
            PlaySelect();
            return;
        }

        if (player.keys.keyUp || player.keys.keyDown)
        {
            ModifyColorComponent(config, _colorCompIndex, player.keys.keyUp, _fineTuning);
            GetActiveEntry(config).ConfigFile.Save();
            PlaySelect();
        }
    }

    // Mouse navigation for player 0. Reads MouseMgr public state and the hit-test rects recorded during the previous Draw().
    // Mirrors vanilla CheckMouseHover: hover only re-selects while the cursor is actually moving (MouseMgr.moveFrame > 0), so it never fights keyboard/controller navigation when the cursor is at rest.
    // Unlike vanilla queueClick, the MouseMgr click and wheel flags stay latched until EndDraw, which runs once per rendered frame while this handler runs once per Update.
    // They are therefore consumed here as soon as an action is taken, so one press or one wheel notch performs exactly one action no matter how many Updates a frame runs.
    // Returns true when a discrete action (tab/value click or scroll) was performed.
    private bool HandleMouseInput()
    {
        // The mouse belongs to the keyboard player (ID 0) only, matching MouseMgr.
        if (player.ID != 0) return false;

        // While a color channel is active, the wheel changes that channel instead of scrolling the list.
        if (_colorCompIndex != -1 && (MouseMgr.isScrollUp || MouseMgr.isScrollDown))
        {
            var up = MouseMgr.isScrollUp;
            var down = MouseMgr.isScrollDown;
            MouseMgr.isScrollUp = false;
            MouseMgr.isScrollDown = false;
            if (_displayedConfigs is { Count: > 0 } && _selectedIndex >= 0 &&
                _selectedIndex < _displayedConfigs.Count)
            {
                var editConfig = _displayedConfigs[_selectedIndex];
                if (IsColorString(GetActiveEntry(editConfig)))
                {
                    ModifyColorComponent(editConfig, _colorCompIndex, down, _fineTuning);
                    GetActiveEntry(editConfig).ConfigFile.Save();
                    PlaySelect();
                }
                else
                {
                    _colorCompIndex = -1;
                }
            }
            return true;
        }

        // Scroll wheel scrolls the list viewport instead of moving the selection.
        if ((MouseMgr.isScrollUp || MouseMgr.isScrollDown) && _displayedConfigs.Count > 0)
        {
            var up = MouseMgr.isScrollUp;
            MouseMgr.isScrollUp = false;
            MouseMgr.isScrollDown = false;

            var rows = Math.Max(1, _visibleRows);
            var maxScroll = Math.Max(0, _displayedConfigs.Count - rows);
            _scrollIndex = Clamp(_scrollIndex + (up ? 1 : -1), 0, maxScroll);
            _tabFocus = TabFocus.List;
            _fineTuning = FineTuning.Fine;
            _edgeNextMs = unchecked(Environment.TickCount + 140);
            return true;
        }

        if (!MouseMgr.isActive) return false;

        var moved = MouseMgr.moveFrame > 0f;
        var clickActive = GameStateManager.activeFocus;
        var leftClick = clickActive && MouseMgr.isLeftClick;
        var rightClick = clickActive && MouseMgr.isRightClick;

        // Middle click switches the fine tuning from anywhere in the menu, the mouse equivalent of Accept on non-bool rows.
        if (clickActive && MouseMgr.isMiddleClick)
        {
            MouseMgr.isMiddleClick = false;
            CycleFineTuning();
            PlaySelect();
            return true;
        }

        var mouse = MouseMgr.mLoc;

        // Mod row clicks switch mods.
        if (leftClick && _modTabHitRects != null)
        {
            for (var t = 0; t < _modTabHitRects.Length && t < _modTabs.Count; t++)
            {
                if (!PointInRect(mouse, _modTabHitRects[t])) continue;
                ConsumeClick(leftClick, rightClick);
                if (t != _currentModIndex)
                {
                    _currentModIndex = t;
                    _currentCatIndex = 0;
                    _lastMod = _modTabs[t];
                    RefreshDisplayedConfigs();
                    PlaySelect();
                }

                _tabFocus = TabFocus.Mods;
                return true;
            }
        }

        // Category row clicks switch categories.
        if (leftClick && _catTabHitRects != null)
        {
            for (var t = 0; t < _catTabHitRects.Length && t < _catTabs.Count; t++)
            {
                if (!PointInRect(mouse, _catTabHitRects[t])) continue;
                ConsumeClick(leftClick, rightClick);
                if (t != _currentCatIndex)
                {
                    _currentCatIndex = t;
                    RememberCategory();
                    RefreshDisplayedConfigs();
                    PlaySelect();
                }

                _tabFocus = TabFocus.Cats;
                return true;
            }
        }

        // Hovering a category tab focuses the category row so Z/X switches categories.
        if (moved && _catTabHitRects != null)
        {
            for (var t = 0; t < _catTabHitRects.Length && t < _catTabs.Count; t++)
            {
                if (!PointInRect(mouse, _catTabHitRects[t])) continue;
                _tabFocus = TabFocus.Cats;
                return false;
            }
        }

        // Hovering a mod tab focuses the mod row.
        if (moved && _modTabHitRects != null)
        {
            for (var t = 0; t < _modTabHitRects.Length && t < _modTabs.Count; t++)
            {
                if (!PointInRect(mouse, _modTabHitRects[t])) continue;
                _tabFocus = TabFocus.Mods;
                return false;
            }
        }

        if (_displayedConfigs.Count == 0) return false;

        // Item hover / click.
        foreach (var hit in _itemHitRects.Where(hit => PointInRect(mouse, hit.Rect)))
        {
            var hoverMoved = moved || _edgeScrolling;
            switch (hoverMoved)
            {
                // Resting cursor over the list: do nothing, let keyboard/controller drive.
                case false when !leftClick && !rightClick:
                    return false;
                // Moving the cursor, or edge scrolling rows under it, selects the row underneath.
                case true when hit.Index != _selectedIndex:
                    SetSelected(hit.Index);
                    _colorCompIndex = -1;
                    PlaySelect();
                    break;
            }

            if (_colorCompIndex != -1 && hit.Index != _selectedIndex)
            {
                SetSelected(hit.Index);
                _colorCompIndex = -1;
            }

            if (!leftClick && !rightClick) return false; // hover only, no value change

            // Any click from here on is acted upon, so consume the latched press: one press is one value change.
            ConsumeClick(leftClick, rightClick);

            // A click acts on the clicked row: left = increase, right = decrease.
            if (hit.Index != _selectedIndex)
            {
                SetSelected(hit.Index);
                _colorCompIndex = -1;
            }

            var config = _displayedConfigs[_selectedIndex];
            if (config.Action != null)
            {
                if (!leftClick) return true;
                PlayAccept();
                config.Action.Activate();
                return true;
            }

            var entry = GetActiveEntry(config);

            // Keybind: left click enters capture mode; right click resets to default.
            if (config.IsKeybind)
            {
                if (leftClick) BeginRebind(config);
                else if (rightClick)
                {
                    config.Keybind.ResetToDefault();
                    PlaySelect();
                }

                return true;
            }

            // Color picker: a click enters channel mode and selects R. While a channel is active,
            // left and right click nudge it up or down.
            if (IsColorString(entry))
            {
                if (_colorCompIndex == -1)
                {
                    _colorCompIndex = 0;
                    _fineTuning = FineTuning.Fine;
                }
                else
                {
                    ModifyColorComponent(config, _colorCompIndex, leftClick, _fineTuning);
                }
            }
            else
            {
                ModifyValue(config, leftClick, _fineTuning);
            }

            GetActiveEntry(config).ConfigFile.Save();
            PlaySelect();
            return true;
        }

        return false;
    }

    private static bool PointInRect(Vector2 p, Rectangle r) =>
        p.X > r.X && p.X < r.Right && p.Y > r.Y && p.Y < r.Bottom;

    // Consumes the latched click flags so a single physical press is acted on once, even when a frame runs several Updates.
    // MouseMgr only clears them in EndDraw, which happens once per rendered frame, while the mouse is handled here in Update.
    private static void ConsumeClick(bool left, bool right)
    {
        if (left) MouseMgr.isLeftClick = false;
        if (right) MouseMgr.isRightClick = false;
    }

    // The gamepad assigned to this menu's player (falls back to pad 0 for keyboard players), used when capturing controller combos.
    private GamePadState GetPlayerGamePad()
    {
        var idx = player.inputProfile?.gamepadIdx ?? -1;
        if (idx < 0) idx = 0;
        var gps = GlobalInputMgr.gps;
        return gps != null && idx < gps.Length ? gps[idx] : default;
    }

    // Reset an option to its registered default. Keybinds restore their default combo (and re-enable), every other option restores the config entry's default value.
    private void ResetOption(SaS2ModOptions.RegisteredConfig config)
    {
        if (config.IsKeybind)
        {
            config.Keybind.ResetToDefault();
            return;
        }

        var entry = GetActiveEntry(config);
        entry.BoxedValue = config.GlobalEntry.DefaultValue;
        entry.ConfigFile.Save();
        _colorCompIndex = -1;
    }

    // Enter keybind capture mode. Inputs held right now (e.g. the Accept key/button) are ignored until released, the combo commits only once all capture inputs are released.
    private void BeginRebind(SaS2ModOptions.RegisteredConfig config)
    {
        _rebindingConfig = config;
        _rebindCapture = new Keybind.Capture(GlobalInputMgr.ks, GetPlayerGamePad());
        PlayAccept();
    }

    // Drive the capture each frame; commit on release. Escape cancels.
    private void HandleRebindCapture()
    {
        var ks = GlobalInputMgr.ks;
        if (ks.IsKeyDown(Keys.Escape))
        {
            EndRebind();
            PlayCancel();
            return;
        }

        if (_rebindCapture.Poll(ks, GetPlayerGamePad(), _rebindingConfig.Keybind))
        {
            _rebindingConfig.Keybind.Save();
            EndRebind();
            PlayAccept();
        }
    }

    private void EndRebind()
    {
        _rebindingConfig = null;
        _rebindCapture = null;
    }

    private void CycleFineTuning()
    {
        _fineTuning = _fineTuning == FineTuning.Rough ? FineTuning.Finest : _fineTuning + 1;
    }

    private void ModifyValue(SaS2ModOptions.RegisteredConfig config, bool increase, FineTuning tuning)
    {
        var entry = GetActiveEntry(config);
        var type = entry.SettingType;

        if (type == typeof(bool))
        {
            ((ConfigEntry<bool>)entry).Value = !((ConfigEntry<bool>)entry).Value;
        }
        else if (type.IsEnum)
        {
            CycleEnum(entry, increase);
        }
        else if (type == typeof(int))
        {
            var next = ((ConfigEntry<int>)entry).Value + (increase ? 1.0 : -1.0);
            ((ConfigEntry<int>)entry).Value = (int)config.Clamp(next);
        }
        else if (type == typeof(float))
        {
            var step = FloatSteps[(int)tuning];
            var next = ((ConfigEntry<float>)entry).Value + (increase ? step : -step);
            // Rounding keeps the error of repeated steps from adding up, for example to 0.9999999 instead of 1.
            ((ConfigEntry<float>)entry).Value = (float)config.Clamp(Math.Round(next, 2));
        }
        else if (type == typeof(string))
        {
            // Cycle through the registered acceptable values list (if provided).
            // Color strings (4-part comma format) are handled separately via the color picker and never reach this branch.
            var acceptable = config.AcceptableValues;
            if (acceptable == null || acceptable.Length == 0) return;

            var current = (string)entry.BoxedValue ?? "";
            var idx = Array.IndexOf(acceptable, current);

            // If the stored value isn't in the list, snap to the first item
            if (idx < 0) idx = 0;
            else
                idx = increase
                    ? (idx + 1) % acceptable.Length
                    : (idx - 1 + acceptable.Length) % acceptable.Length;

            ((ConfigEntry<string>)entry).Value = acceptable[idx];
        }
    }

    private void ModifyColorComponent(SaS2ModOptions.RegisteredConfig config, int comp, bool inc, FineTuning tuning)
    {
        var entry = GetActiveEntry(config);
        var parts = ((string)entry.BoxedValue).Split(',');
        if (parts.Length != 4) return;

        if (comp < 3) // RGB channels (0-255)
        {
            if (int.TryParse(parts[comp], out var v))
            {
                var step = ColorSteps[(int)tuning];
                v = Clamp(inc ? v + step : v - step, 0, 255);
                parts[comp] = v.ToString();
            }
        }
        else // Alpha channel (0.0-1.0)
        {
            if (float.TryParse(parts[comp], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                var step = ColorAlphaSteps[(int)tuning];
                v = (float)Math.Round(Clamp(inc ? v + step : v - step, 0f, 1f), 2);
                parts[comp] = v.ToString(CultureInfo.InvariantCulture);
            }
        }

        entry.BoxedValue = string.Join(",", parts);
    }

    private static void CycleEnum(ConfigEntryBase entry, bool forward)
    {
        var values = Enum.GetValues(entry.SettingType);
        var index = Array.IndexOf(values, entry.BoxedValue);
        index = forward
            ? (index + 1) % values.Length
            : (index - 1 + values.Length) % values.Length;
        entry.BoxedValue = values.GetValue(index);
    }

    private static bool IsColorString(ConfigEntryBase entry) =>
        entry?.SettingType == typeof(string) && ((string)entry.BoxedValue)?.Split(',').Length == 4;

    private static bool IsBool(ConfigEntryBase entry) => entry.SettingType == typeof(bool);

    /// Draws the two tab rows (mods on top, the selected mod's categories below) and returns the total height used.
    /// Each row wraps onto multiple lines when needed.
    /// The category row is skipped entirely when the selected mod has only one category.
    private float LayoutAndDrawTabs(float boxX, float boxY, float boxWidth, float scale = 1f)
    {
        if (!HasTabs) return 0f;

        var tabY = boxY + 6f * scale;
        var tabH = (TabBarHeight - 6f) * scale;

        // Pre-measure each tab width
        var modWidths = MeasureTabs(_modTabs, boxWidth, scale);
        var showCatRow = _catTabs.Count > 1;
        var catWidths = showCatRow ? MeasureTabs(_catTabs, boxWidth, scale) : [];

        // Build rows
        var modRows = BuildTabRows(modWidths, boxWidth);
        var catRows = showCatRow ? BuildTabRows(catWidths, boxWidth) : [];

        var totalTabHeight = TabsHeight(modRows.Count, catRows.Count, scale);

        // (Re)build the tab hit-test tables for mouse clicks.
        if (_modTabHitRects == null || _modTabHitRects.Length != _modTabs.Count)
            _modTabHitRects = new Rectangle[_modTabs.Count];
        if (_catTabHitRects == null || _catTabHitRects.Length != _catTabs.Count)
            _catTabHitRects = new Rectangle[_catTabs.Count];

        // Mod row(s), centered
        var rowY = tabY;
        foreach (var rowIndices in modRows)
        {
            var rowTotalWidth = rowIndices.Sum(idx => modWidths[idx]) + (rowIndices.Count - 1) * TabGap * scale;
            var curX = boxX + (boxWidth - rowTotalWidth) / 2f;

            foreach (var idx in rowIndices)
            {
                var tw = modWidths[idx];
                var rect = new Rectangle((int)curX, (int)rowY, (int)tw, (int)tabH);
                _modTabHitRects[idx] = rect;

                var selected = idx == _currentModIndex;
                var focused = selected && _tabFocus == TabFocus.Mods;
                DrawTab(rect, _modTabs[idx], focused, selected, scale);

                curX += tw + TabGap * scale;
            }

            rowY += TabBarHeight * scale;
        }

        // Divider between the mod row and the category row.
        if (catRows.Count > 0)
        {
            rowY += TabDividerHeight * 0.5f * scale;
            UIRender.DrawDivider(new Vector2(boxX + boxWidth / 2f, rowY), 0.7f * scale, 1f, 1f, 1f, 0.5f, 1,
                UIRender.interfaceTex);
            rowY += TabDividerHeight * 0.5f * scale;
        }

        // Category row(s), centered
        foreach (var rowIndices in catRows)
        {
            var rowTotalWidth = rowIndices.Sum(idx => catWidths[idx]) + (rowIndices.Count - 1) * TabGap * scale;
            var curX = boxX + (boxWidth - rowTotalWidth) / 2f;

            foreach (var idx in rowIndices)
            {
                var tw = catWidths[idx];
                var rect = new Rectangle((int)curX, (int)rowY, (int)tw, (int)tabH);
                _catTabHitRects[idx] = rect;

                var selected = idx == _currentCatIndex;
                var focused = selected && _tabFocus == TabFocus.Cats;
                DrawTab(rect, _catTabs[idx], focused, selected, scale);

                curX += tw + TabGap * scale;
            }

            rowY += TabBarHeight * scale;
        }

        return totalTabHeight;
    }

    private const float TabGap = 2f;
    private const float TabDividerHeight = 10f;

    /// Width of each tab, limited to the box width.
    private float[] MeasureTabs(List<string> tabs, float boxWidth, float scale) =>
    [
        .. tabs.Select(tab => Math.Min(boxWidth,
            Text.GetStringSpace(new StringBuilder(tab), 0.65f * scale, player, 1) + TabPadX * 2f * scale))
    ];

    private static float TabsHeight(int modRows, int catRows, float scale) =>
        (modRows + catRows) * TabBarHeight * scale + (catRows > 0 ? TabDividerHeight * scale : 0f);

    /// Vertical placement of the box and the control tips, kept inside the screen.
    /// <paramref name="height"/> is the Menu Height option, <paramref name="scale"/> the text scale.
    private static void GetVerticalLayout(float vpHeight, float height, float scale, out float top, out float bottom,
        out float tipsY)
    {
        var halfHeight = vpHeight * BoxHeightFactor * height / 2f;
        var maxBottom = vpHeight - ScreenMargin * scale;
        top = Math.Max(ScreenMargin * scale, vpHeight / 2f - halfHeight + BoxOffsetY * scale);
        bottom = Math.Min(maxBottom, vpHeight / 2f + halfHeight + BoxOffsetY * scale);

        // The space below the tips is the same for every height.
        var defaultBottom = Math.Min(maxBottom, vpHeight * (1f + BoxHeightFactor) / 2f + BoxOffsetY * scale);
        var defaultTipsY = vpHeight * (1f + OldBoxHeightFactor) / 2f + TipsOffsetY * scale;
        tipsY = bottom - (defaultBottom - defaultTipsY);
    }

    private static float GetListHeight(float tipsY, float listY, float scale) =>
        Math.Max(0f, tipsY - (ItemHeight + BottomMargin) * scale - listY);

    /// Smallest menu height from the requested one that leaves room for a few options.
    /// Uses the mod with the most tab rows so the menu does not change size when switching mods.
    private float FitHeight(float requested, float boxWidth, int vpHeight, float scale)
    {
        if (_fitRequested == requested && _fitBoxWidth == boxWidth && _fitScreenHeight == vpHeight) return _fitHeight;

        var categories = _modTabs
            .Select(mod => _allConfigs.Where(c => c.ModName == mod).Select(c => c.Category).Distinct().ToList())
            .Where(cats => cats.Count > 1).ToList();

        var modRows = BuildTabRows(MeasureTabs(_modTabs, boxWidth, scale), boxWidth).Count;
        var catRows = categories.Select(cats => BuildTabRows(MeasureTabs(cats, boxWidth, scale), boxWidth).Count)
            .DefaultIfEmpty(0).Max();
        var tabsHeight = TabsHeight(modRows, catRows, scale);

        var height = requested;
        while (height < MaxMenuHeight)
        {
            GetVerticalLayout(vpHeight, height, scale, out var top, out _, out var tipsY);
            var listY = top + TopMargin * scale + tabsHeight;
            if (GetListHeight(tipsY, listY, scale) >= MinVisibleRows * ItemHeight * scale) break;
            height = Math.Min(MaxMenuHeight, height + 0.01f);
        }

        _fitRequested = requested;
        _fitBoxWidth = boxWidth;
        _fitScreenHeight = vpHeight;
        _fitHeight = height;
        return height;
    }

    /// Builds the list of rows that fit inside boxWidth, each row a list of tab indices.
    private static List<List<int>> BuildTabRows(float[] tabWidths, float boxWidth)
    {
        var rows = new List<List<int>>();
        var currentRow = new List<int>();
        var currentRowWidth = 0f;

        for (var t = 0; t < tabWidths.Length; t++)
        {
            var w = tabWidths[t];
            if (currentRow.Count > 0 && currentRowWidth + w + TabGap > boxWidth)
            {
                rows.Add(currentRow);
                currentRow = [];
                currentRowWidth = 0f;
            }

            currentRow.Add(t);
            currentRowWidth += w + (currentRow.Count > 1 ? TabGap : 0f);
        }

        if (currentRow.Count > 0) rows.Add(currentRow);
        return rows;
    }

    /// Draws a single tab. Focused tabs get a bright border, selected tabs are yellow.
    private static void DrawTab(Rectangle rect, string label, bool focused, bool selected, float scale = 1f)
    {
        var textSize = 0.65f * scale;
        var maxWidth = rect.Width - TabPadX * scale;
        if (focused)
        {
            UIRender.DrawRect(rect, 0.35f, 3, 1f, 1f, UIRender.interfaceTex);
            DrawFittedText(new StringBuilder(label),
                new Vector2(rect.X + rect.Width / 2f, rect.Y + rect.Height * 0.72f),
                Color.Yellow, textSize, 1, maxWidth);
        }
        else if (selected)
        {
            UIRender.DrawRect(rect, 0.25f, 0, 1f, 1f, UIRender.interfaceTex);
            DrawFittedText(new StringBuilder(label),
                new Vector2(rect.X + rect.Width / 2f, rect.Y + rect.Height * 0.72f),
                Color.Yellow, textSize, 1, maxWidth);
        }
        else
        {
            UIRender.DrawRect(rect, 0.15f, 0, 1f, 1f, UIRender.interfaceTex);
            DrawFittedText(new StringBuilder(label),
                new Vector2(rect.X + rect.Width / 2f, rect.Y + rect.Height * 0.72f),
                new Color(0.7f, 0.7f, 0.7f, 1f), textSize, 1, maxWidth);
        }
    }

    public override void Draw()
    {
        base.Draw();
        var vp = Game1.Instance.GraphicsDevice.Viewport;
        // Text and spacing grow with the screen above 1080p, the width and height options only change the box.
        var scale = Math.Max(1f, vp.Height / 1080f);
        var boxWidth = vp.Width * 0.5f * Clamp(SaS2ModOptions.MenuWidth.Value, MinMenuSize, MaxMenuWidth);
        var height = FitHeight(Clamp(SaS2ModOptions.MenuHeight.Value, MinMenuSize, MaxMenuHeight), boxWidth,
            vp.Height, scale);
        GetVerticalLayout(vp.Height, height, scale, out var boxY, out var boxBottom, out var tipsY);
        var boxHeight = boxBottom - boxY;

        // Always assume local coop; menu takes place in respective player's side
        // Above width 1 the second player's box grows to the left instead of running off the right edge.
        // Wide boxes keep the margin of the default width, so the option names stay on the screen.
        var margin = Math.Min(boxWidth, vp.Width * 0.5f) * 0.025f;
        var isMainPlayer = player.ID == GameSessionMgr.gameSession.mainPlayerIdx;
        var boxX = isMainPlayer
            ? 0f - margin
            : Math.Min(vp.Width * 0.5f + margin, vp.Width + margin - boxWidth);

        UIRender.DrawRect(new Rectangle((int)boxX, (int)boxY, (int)boxWidth, (int)boxHeight), 0.85f, 0, 1f, 1f,
            UIRender.interfaceTex);

        // Draw tabs
        var usedTabHeight = LayoutAndDrawTabs(boxX, boxY, boxWidth, scale);

        // Config list area.
        _listX = boxX + 40f * scale;
        _listY = boxY + TopMargin * scale + usedTabHeight;
        _listWidth = boxWidth - 80f * scale;
        var listHeight = GetListHeight(tipsY, _listY, scale);
        var rowHeight = Math.Max(14f, ItemHeight * scale);
        _visibleRows = Math.Max(1, (int)(listHeight / rowHeight));

        if (_selectedIndex != _lastSelectedIndex)
        {
            _lastSelectedIndex = _selectedIndex;
            EnsureVisible();
        }

        var maxScroll = Math.Max(0, _displayedConfigs.Count - _visibleRows);
        _scrollIndex = Clamp(_scrollIndex, 0, maxScroll);

        _edgeScrolling = false;
        if (MouseMgr.isActive && _rebindingConfig == null && _colorCompIndex == -1 &&
            _displayedConfigs.Count > _visibleRows)
        {
            var mouse = MouseMgr.mLoc;
            if (mouse.X > _listX && mouse.X < _listX + _listWidth)
            {
                var band = Math.Max(16f, rowHeight * 1.5f);
                var dir = 0;
                if (mouse.Y >= _listY && mouse.Y <= _listY + band)
                    dir = -1;
                else if (mouse.Y >= _listY + listHeight - band && mouse.Y <= _listY + listHeight)
                    dir = 1;

                if (dir != 0)
                {
                    _edgeScrolling = true;
                    var now = Environment.TickCount;
                    if (unchecked(now - _edgeNextMs) >= 0)
                    {
                        _scrollIndex = Clamp(_scrollIndex + dir, 0, maxScroll);
                        _edgeNextMs = unchecked(now + 140);
                    }
                }
            }
        }
        if (!_edgeScrolling) _edgeNextMs = 0;

        // Rebuild the item hit-test table each frame for mouse hover/click.
        _itemHitRects.Clear();
        var listWidth = _listWidth;
        var showScrollbar = _displayedConfigs.Count > _visibleRows;
        if (showScrollbar) listWidth -= Math.Max(3, (int)(5f * scale));

        // The value column is capped so names keep most of the row on narrow screens.
        var valueWidth = Math.Min(ValueWidth * scale, listWidth * MaxValueWidthFactor);
        var valueX = _listX + listWidth - valueWidth;
        var nameX = _listX + 10f * scale;

        for (var i = _scrollIndex; i < _displayedConfigs.Count && i < _scrollIndex + _visibleRows; i++)
        {
            var cfg = _displayedConfigs[i];
            var selected = i == _selectedIndex;
            var rowY = _listY + (i - _scrollIndex) * rowHeight;
            var row = new Rectangle((int)_listX, (int)rowY, (int)listWidth, (int)rowHeight);
            _itemHitRects.Add(new ItemHit { Index = i, Rect = row });

            if (selected)
                UIRender.DrawRect(row, 0.2f, 3, 1f, 1f, UIRender.interfaceTex);

            var textColor = selected ? Color.Yellow : Color.White;
            var textY = rowY + rowHeight * 0.75f;

            // Without a value the label can use the whole row.
            var valStr = FormatValue(cfg, selected);
            var nameEnd = cfg.ValueHidden && valStr.Length == 0 ? _listX + listWidth : valueX;
            DrawFittedText(new StringBuilder(FormatName(cfg)), new Vector2(nameX, textY), textColor,
                0.7f * scale, 0, nameEnd - nameX - 10f * scale);

            DrawFittedText(new StringBuilder(valStr), new Vector2(valueX, textY), textColor, 0.7f * scale, 0,
                valueWidth - 8f * scale);
        }

        if (showScrollbar && _displayedConfigs.Count > 0)
        {
            var trackX = (int)(_listX + _listWidth - Math.Max(2, (int)(3f * scale)));
            var thumbHeight = Math.Max((int)(8f * scale),
                (int)(listHeight * _visibleRows / _displayedConfigs.Count));
            var remaining = Math.Max(1, _displayedConfigs.Count - _visibleRows);
            var thumbY = (int)_listY + (int)((listHeight - thumbHeight) * _scrollIndex / remaining);
            SpriteTools.sprite.Draw(Game1.nullTex,
                new Rectangle(trackX, thumbY, Math.Max(2, (int)(2f * scale)), thumbHeight),
                new Color(1f, 1f, 1f, 0.35f));
        }

        DrawHelpBar(boxX, boxWidth, tipsY, boxBottom, scale);
    }

    // Control tips plus the selected setting's description, drawn right under the tip bar.
    private void DrawHelpBar(float boxX, float boxWidth, float tipsY, float boxBottom, float scale = 1f)
    {
        var useKeyboard = player.inputProfile.keyMouseEnable;
        // The game measures any literal '[' as a fixed-width icon, so plain key names are written without brackets to keep the fitting exact.
        var action = useKeyboard ? "Space" : "[a]";
        var centerX = boxX + boxWidth / 2f;
        var maxWidth = boxWidth - 40f * scale;

        var selectedKeybind = _displayedConfigs is { Count: > 0 } && _selectedIndex >= 0 &&
                              _selectedIndex < _displayedConfigs.Count &&
                              _displayedConfigs[_selectedIndex].IsKeybind;

        // Fine tuning only applies to float options (Accept switches it).
        var selectedFloat = _displayedConfigs is { Count: > 0 } && _selectedIndex >= 0 &&
                            _selectedIndex < _displayedConfigs.Count &&
                            GetActiveEntry(_displayedConfigs[_selectedIndex])?.SettingType == typeof(float);
        var selectedAction = _displayedConfigs is { Count: > 0 } && _selectedIndex >= 0 &&
                             _selectedIndex < _displayedConfigs.Count &&
                             _displayedConfigs[_selectedIndex].Action != null;

        var selectedColor = _displayedConfigs is { Count: > 0 } && _selectedIndex >= 0 &&
                            _selectedIndex < _displayedConfigs.Count &&
                            IsColorString(GetActiveEntry(_displayedConfigs[_selectedIndex]));
        var colorEditing = selectedColor && _colorCompIndex != -1;

        // Line 1: edit / change / reset (/ enable toggle for keybinds, / fine tuning for floats, / color channels).
        var top = new StringBuilder();
        if (colorEditing)
        {
            top.Append("\u02ef[ll]/[lr]\u02f0 Channel  |  \u02ef[lu]/[ld]\u02f0 Value  |  ");
            top.Append($"\u02ef{action}\u02f0 Fine Tuning: {_fineTuning}");
        }
        else if (selectedAction)
        {
            top.Append($"\u02ef{action}\u02f0 Select");
        }
        else
        {
            top.Append($"\u02ef{action}\u02f0 Cycle/Edit  |  \u02ef[ll]/[lr]\u02f0 Change  |  ");
            top.Append(useKeyboard ? "\u02efBksp\u02f0 Reset" : "\u02ef[x]\u02f0 Reset");
            if (selectedKeybind)
                top.Append(useKeyboard ? "  |  \u02efTab\u02f0 On/Off" : "  |  \u02ef[y]\u02f0 On/Off");
            else if (selectedFloat)
            {
                // Middle click also switches the fine tuning, which controller players do not have.
                var tuningKeys = useKeyboard ? $"\u02ef{action}\u02f0/\u02efMMB\u02f0" : $"\u02ef{action}\u02f0";
                top.Append($"  |  {tuningKeys} Fine Tuning: {_fineTuning}");
            }
        }
        DrawFittedText(top, new Vector2(centerX, tipsY), Color.White, 0.6f * scale, 1, maxWidth, player, 1);

        // Line 2: back / tab (kept on their own line so the bar does not get too wide).
        var bottom = new StringBuilder();
        if (colorEditing)
        {
            bottom.Append(useKeyboard ? "\u02efEsc\u02f0 Done" : "\u02ef[b]\u02f0 Done");
        }
        else
        {
            bottom.Append("\u02ef[b]\u02f0 Back");
            if (HasTabs)
            {
                bottom.Append(useKeyboard
                    ? "  |  \u02efZ/X\u02f0 Tab  |  \u02efUp/Dn\u02f0 Row"
                    : "  |  \u02ef[lb]/[rb]\u02f0 Tab  |  \u02ef[lu]/[ld]\u02f0 Row");
                if (SaS2ModOptions.DodgeBlockSwitchMods.Value)
                    bottom.Append(useKeyboard ? "  |  \u02efShift/Ctrl\u02f0 Mod" : "  |  \u02ef[lt]/[rt]\u02f0 Mod");
            }
        }

        var line2Y = tipsY + 30f * scale;
        DrawFittedText(bottom, new Vector2(centerX, line2Y), Color.White, 0.6f * scale, 1, maxWidth, player, 1);

        DrawSelectedDescription(boxX, boxWidth, line2Y + 30f * scale, boxBottom, scale);
    }

    // Draws what the currently selected setting does (its config description), word-wrapped to the menu width.
    private void DrawSelectedDescription(float boxX, float boxWidth, float startY, float boxBottom, float scale)
    {
        if (_displayedConfigs is not { Count: > 0 } || _selectedIndex < 0 || _selectedIndex >= _displayedConfigs.Count)
            return;

        var config = _displayedConfigs[_selectedIndex];
        var desc = config.Action != null
            ? config.Action.Description
            : GetActiveEntry(config).Description.Description;
        if (string.IsNullOrEmpty(desc)) return;

        var size = 0.55f * scale;
        var color = new Color(0.75f, 0.75f, 0.75f, 1f);
        var centerX = boxX + boxWidth / 2f;
        var y = startY;
        // Stop once the lines would run off the bottom of the box.
        foreach (var line in WrapText(desc, size, boxWidth - 80f * scale).TakeWhile(_ => !(y > boxBottom - 2f * scale)))
        {
            Text.DrawText(new StringBuilder(line), new Vector2(centerX, y), color, size, 1, player, 1);
            y += size * 40f;
        }
    }

    // Word-wraps text into lines that fit maxWidth, measured with the game's own font metrics.
    private List<string> WrapText(string txt, float size, float maxWidth)
    {
        var lines = new List<string>();
        foreach (var rawLine in txt.Replace("\r\n", "\n").Split('\n'))
        {
            var current = "";
            foreach (var word in rawLine.Split([' '], StringSplitOptions.RemoveEmptyEntries))
            {
                // A single word wider than a whole line is hard-split so nothing overflows.
                if (current.Length == 0 && MeasureText(word, size) > maxWidth)
                {
                    var chunk = "";
                    foreach (var ch in word)
                    {
                        if (chunk.Length > 0 && MeasureText(chunk + ch, size) > maxWidth)
                        {
                            lines.Add(chunk);
                            chunk = "";
                        }

                        chunk += ch;
                    }

                    current = chunk;
                    continue;
                }

                var candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && MeasureText(candidate, size) > maxWidth)
                {
                    lines.Add(current);
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }

            lines.Add(current);
        }

        return lines;
    }

    // Draws text squeezed horizontally to fit maxWidth, text that already fits keeps its normal width.
    // The game's width-limited DrawText uses a different glyph origin than the plain one and does not pick the font texture, so both are corrected here.
    private static void DrawFittedText(StringBuilder text, Vector2 position, Color color, float size, int align,
        float maxWidth, Player plr = null, int replaceIcons = 0)
    {
        Text.texture = ConfigMgr.accessiblefont ? Text.textAccessibleTex : Text.textTex;
        var origin = position - new Vector2(8f, 16f) * (size * 0.8f);
        Text.DrawText(text, origin, color, size, align, Math.Max(1f, maxWidth), plr, replaceIcons, false, false);
    }

    // Width of a string as DrawText renders it at the same size (DrawText scales glyphs by 0.8 internally).
    private float MeasureText(string txt, float size) =>
        Text.GetStringSpace(new StringBuilder(txt), size * 0.8f, player, 1);

    /// Label of a row, with {value} replaced by the value text.
    private string FormatName(SaS2ModOptions.RegisteredConfig config)
    {
        if (config.Action != null) return config.Action.Label;

        var entry = GetActiveEntry(config);
        var name = config.NameText?.Get(entry) ?? config.DisplayName ?? "";
        return name.Contains(ValueToken)
            ? name.Replace(ValueToken, config.ValueText?.Get(entry) ?? FormatPlainValue(config, entry))
            : name;
    }

    private string FormatValue(SaS2ModOptions.RegisteredConfig config, bool selected)
    {
        if (config.Action != null) return config.Action.Value;

        var entry = GetActiveEntry(config);

        // Keybind: show a prompt while capturing.
        if (config.IsKeybind && _rebindingConfig == config) return "Press input... (Esc)";

        // Color string: show component highlight when actively editing
        if (IsColorString(entry) && selected && _colorCompIndex != -1)
        {
            var p = ((string)entry.BoxedValue).Split(',');
            p[_colorCompIndex] = ">" + p[_colorCompIndex] + "<";
            return string.Join(",", p);
        }

        if (config.ValueHidden) return "";

        var customText = config.ValueText?.Get(entry);
        if (customText != null) return customText;

        // String with acceptable-values list: show "Value (N/Total)"
        if (entry.SettingType == typeof(string) &&
            config.AcceptableValues is { Length: > 0 } values &&
            !IsColorString(entry))
        {
            var current = (string)entry.BoxedValue ?? "";
            var idx = Array.IndexOf((Array)values, current);
            var pos = idx >= 0 ? idx + 1 : 1; // snap display to 1 if value is unexpected
            return $"{current} ({pos}/{values.Length})";
        }

        return FormatPlainValue(config, entry);
    }

    /// The value without the list position or the markers shown while editing.
    private static string FormatPlainValue(SaS2ModOptions.RegisteredConfig config, ConfigEntryBase entry)
    {
        if (config.IsKeybind) return config.Keybind.DisplayString();

        // Bool
        if (entry.SettingType == typeof(bool)) return ((ConfigEntry<bool>)entry).Value ? "On" : "Off";

        // Float
        if (entry.SettingType == typeof(float))
        {
            var value = ((ConfigEntry<float>)entry).Value;
            return config.IsPercent ? $"{Math.Round(value * 100f)}%" : value.ToString("F2");
        }

        return entry.BoxedValue?.ToString() ?? "null";
    }

    // Scrolling helpers
    /// Sets the selected option and records it for the Remember Last Position feature.
    private void SetSelected(int index)
    {
        _selectedIndex = index;
        if (_modTabs.Count > 0 && _currentModIndex < _modTabs.Count &&
            _catTabs.Count > 0 && _currentCatIndex < _catTabs.Count)
        {
            LastSelectedByCat[_modTabs[_currentModIndex] + "/" + _catTabs[_currentCatIndex]] = _displayedConfigs.ElementAtOrDefault(index);
        }
    }

    private void EnsureVisible()
    {
        if (_displayedConfigs.Count == 0)
        {
            _scrollIndex = 0;
            return;
        }

        var rows = Math.Max(1, _visibleRows);
        if (_selectedIndex < _scrollIndex)
            _scrollIndex = _selectedIndex;
        if (_selectedIndex >= _scrollIndex + rows)
            _scrollIndex = _selectedIndex - rows + 1;

        var maxScroll = Math.Max(0, _displayedConfigs.Count - rows);
        _scrollIndex = Clamp(_scrollIndex, 0, maxScroll);
    }

    private new void PlaySelect() => AccessTools.Method(typeof(LevelBase), "PlaySelect")?.Invoke(this, null);
    private new void PlayAccept() => AccessTools.Method(typeof(LevelBase), "PlayAccept")?.Invoke(this, null);
    private new void PlayCancel() => AccessTools.Method(typeof(LevelBase), "PlayCancel")?.Invoke(this, null);
    private new bool CanInput() => (bool)AccessTools.Method(typeof(LevelBase), "CanInput")?.Invoke(this, null)!;
}
