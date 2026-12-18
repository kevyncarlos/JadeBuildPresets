using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace JadeBuildPresets;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BasePlugin
{
    public const string PluginGuid = "com.tiohub.jadebuildpresets";
    public const string PluginName = "JadeBuildPresets";
    public const string PluginVersion = "2.1";

    internal static ManualLogSource Logger;
    public static ConfigEntry<KeyCode> ToggleKey { get; private set; }
    public static ConfigEntry<KeyCode> Build1Key { get; private set; }
    public static ConfigEntry<KeyCode> Build2Key { get; private set; }
    public static ConfigEntry<KeyCode> Build3Key { get; private set; }
    public static ConfigEntry<bool> DockToStats { get; private set; }

    public override void Load()
    {
        Logger = Log;
        ToggleKey = Config.Bind("Atalhos", "AbrirFechar", KeyCode.F7, "Tecla para abrir/fechar o Build Presets.");
        Build1Key = Config.Bind("Atalhos", "Build1 (com Alt)", KeyCode.Alpha1, "Tecla para aplicar Build 1 (segurando Alt).");
        Build2Key = Config.Bind("Atalhos", "Build2 (com Alt)", KeyCode.Alpha2, "Tecla para aplicar Build 2 (segurando Alt).");
        Build3Key = Config.Bind("Atalhos", "Build3 (com Alt)", KeyCode.Alpha3, "Tecla para aplicar Build 3 (segurando Alt).");
        DockToStats = Config.Bind("Visual", "GrudarNoStats", true, "Gruda a janela automaticamente ao lado do painel STATS.");
        PresetStore.Load();
        ClassInjector.RegisterTypeInIl2Cpp<PresetsOverlay>();

        var go = new GameObject("JadeBuildPresets_Overlay");
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.hideFlags = HideFlags.HideAndDontSave;
        go.AddComponent<PresetsOverlay>();

        var harmony = new Harmony(PluginGuid);
        harmony.PatchAll(typeof(UiBlockHook));
        harmony.PatchAll(typeof(SwapSafetyHooks));

        Log.LogInfo($"{PluginName} v{PluginVersion} loaded! Press {ToggleKey.Value} to toggle.");
    }
}

public static class UiBlockHook
{
    [HarmonyPatch(typeof(SimpleMove), nameof(SimpleMove.PointerOverGameplayUI))]
    [HarmonyPostfix]
    public static void OnPointerOverGameplayUI(Vector2 pointer, ref bool __result)
    {
        if (__result || !PresetsOverlay.IsMouseOverWindow(pointer)) return;
        __result = true;
    }
}

public static class SwapSafetyHooks
{
    [HarmonyPatch(typeof(JadeInventoryItemView), "OnBeginDrag")]
    [HarmonyPrefix]
    public static bool BlockItemDrag() => !PresetsOverlay.IsSwapping;

    [HarmonyPatch(typeof(JadeInventoryPanel), "BeginItemDrag")]
    [HarmonyPrefix]
    public static bool BlockPanelDrag() => !PresetsOverlay.IsSwapping;

    [HarmonyPatch(typeof(JadeInventoryPanel), "TickCursor")]
    [HarmonyPrefix]
    public static bool BlockTickCursor() => Time.unscaledTime >= PresetsOverlay.BlockTickCursorUntil;
}

public class PresetsOverlay : MonoBehaviour
{
    public PresetsOverlay(IntPtr ptr) : base(ptr) { }

    private static bool _visibleStatic = false;
    private static Rect _windowRectStatic = new(340, 170, 425, 392);
    private bool _visible = false;
    private bool _manualOpen = false;
    private bool _wasStatsOpen = false;
    private bool _showHelp = false;
    private Rect _windowRect = new(340, 170, 425, 392);
    private string _statusMsg = "Pronto (F7 para abrir/fechar)";
    private string _toastText = "";
    private float _toastUntil = 0f;
    private uint _requestId = 1;
    private bool _styled;

    public static bool IsSwapping { get; private set; }
    public static float BlockTickCursorUntil { get; private set; }

    // Server-confirmed equipment swap queue (pattern inspired by Pack do Tio organizer)
    private readonly Queue<(int Slot, string ItemId)> _equipQueue = new();
    private bool _waitingRev;
    private bool _checkCursorAfterSwap;
    private uint _actionRev;
    private float _nextActionAt;
    private float _timeoutAt;
    private int _swappedCount;
    private string _activeBuildName = "";

    public static bool IsMouseOverWindow(Vector2 screenPointer)
    {
        if (!_visibleStatic) return false;
        var guiPos = new Vector2(screenPointer.x, Screen.height - screenPointer.y);
        return _windowRectStatic.Contains(guiPos);
    }

    private static Texture2D MakeTex(Color col)
    {
        var tex = new Texture2D(1, 1);
        tex.SetPixel(0, 0, col);
        tex.Apply();
        tex.hideFlags = HideFlags.HideAndDontSave;
        return tex;
    }

    private static Texture2D MakeBorderedTex(Color fill, Color border)
    {
        const int s = 16;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
        tex.filterMode = FilterMode.Point;
        for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
                tex.SetPixel(x, y, (x == 0 || y == 0 || x == s - 1 || y == s - 1) ? border : fill);
        tex.Apply();
        tex.hideFlags = HideFlags.HideAndDontSave;
        return tex;
    }

    private void EnsureStyles()
    {
        if (_styled) return;
        _styled = true;

        // Match Project Jade's native STATS panel palette (#121010 + #140E15 bordered buttons)
        var winBg = MakeBorderedTex(new Color(0.08f, 0.07f, 0.07f, 0.96f), new Color(0.24f, 0.20f, 0.16f, 1f));
        GUI.skin.window.normal.background = winBg;
        GUI.skin.window.onNormal.background = winBg;
        GUI.skin.window.border = new RectOffset(2, 2, 2, 2);
        GUI.skin.window.normal.textColor = new Color(0.92f, 0.87f, 0.76f, 1f);

        var btnNorm = MakeBorderedTex(new Color(0.08f, 0.05f, 0.09f, 0.98f), new Color(0.26f, 0.22f, 0.26f, 1f));
        var btnHover = MakeBorderedTex(new Color(0.16f, 0.12f, 0.14f, 1f), new Color(0.55f, 0.45f, 0.28f, 1f));
        var btnActive = MakeBorderedTex(new Color(0.22f, 0.17f, 0.14f, 1f), new Color(0.75f, 0.62f, 0.35f, 1f));
        GUI.skin.button.normal.background = btnNorm;
        GUI.skin.button.hover.background = btnHover;
        GUI.skin.button.active.background = btnActive;
        GUI.skin.button.border = new RectOffset(2, 2, 2, 2);
        GUI.skin.button.normal.textColor = new Color(0.94f, 0.91f, 0.85f, 1f);
        GUI.skin.button.hover.textColor = new Color(1f, 0.90f, 0.60f, 1f);

        var fieldBg = MakeBorderedTex(new Color(0.06f, 0.05f, 0.06f, 1f), new Color(0.24f, 0.20f, 0.18f, 1f));
        var fieldFocus = MakeBorderedTex(new Color(0.12f, 0.10f, 0.09f, 1f), new Color(0.65f, 0.52f, 0.28f, 1f));
        GUI.skin.textField.normal.background = fieldBg;
        GUI.skin.textField.hover.background = fieldFocus;
        GUI.skin.textField.focused.background = fieldFocus;
        GUI.skin.textField.border = new RectOffset(2, 2, 2, 2);
        GUI.skin.textField.normal.textColor = new Color(0.96f, 0.93f, 0.86f, 1f);
        GUI.skin.textField.focused.textColor = new Color(1f, 0.92f, 0.58f, 1f);

        var boxBg = MakeBorderedTex(new Color(0.11f, 0.10f, 0.10f, 0.96f), new Color(0.20f, 0.17f, 0.15f, 1f));
        GUI.skin.box.normal.background = boxBg;
        GUI.skin.box.border = new RectOffset(2, 2, 2, 2);
        GUI.skin.box.normal.textColor = new Color(0.92f, 0.87f, 0.76f, 1f);

        GUI.skin.label.normal.textColor = new Color(0.90f, 0.88f, 0.83f, 1f);
    }

    private void SyncDockToStats()
    {
        if (!Plugin.DockToStats.Value) return;

        var panels = JadeClientUI.Instance != null ? JadeClientUI.Instance.characterPanels : null;
        var statsGo = panels != null ? panels.statsPanel : null;
        bool statsOpen = statsGo != null && statsGo.activeInHierarchy;

        if (statsOpen && !_wasStatsOpen)
        {
            _visible = true;
            _manualOpen = false;
        }
        else if (!statsOpen && _wasStatsOpen && !_manualOpen)
        {
            _visible = false;
            _showHelp = false;
        }
        _wasStatsOpen = statsOpen;

        if (statsOpen && _visible)
        {
            var rt = statsGo.GetComponent<RectTransform>();
            if (rt != null)
            {
                var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
                rt.GetWorldCorners(corners);
                // corners[1] = top-left in screen space (bottom-left origin)
                float leftX = corners[1].x;
                float topY = Screen.height - corners[1].y;
                _windowRect.x = Mathf.Max(8f, leftX - _windowRect.width - 2f);
                _windowRect.y = Mathf.Clamp(topY, 8f, Screen.height - _windowRect.height - 8f);
            }
        }
    }

    private void Update()
    {
        IsSwapping = _equipQueue.Count > 0 || _waitingRev || _checkCursorAfterSwap;
        if (!IsSwapping) return;

        var player = FindLocalPlayer();
        var panel = JadeClientUI.Instance != null ? JadeClientUI.Instance.inventory : null;
        if (player == null)
        {
            _equipQueue.Clear();
            _waitingRev = false;
            return;
        }

        if (_waitingRev)
        {
            bool changed = player.InventoryRevision != _actionRev;
            bool timedOut = Time.unscaledTime > _timeoutAt;
            if (!changed && !timedOut) return;
            _waitingRev = false;
            _nextActionAt = Time.unscaledTime + 0.25f;
            if (timedOut && !changed)
            {
                _equipQueue.Clear();
                _statusMsg = $"Timeout ao trocar equipamento ({_swappedCount} trocados).";
                return;
            }
        }

        if (Time.unscaledTime < _nextActionAt) return;
        if (panel != null && !panel.CanRequestAction) return;

        // 1. If any item is sitting on the cursor (cell == -1), park it in the first free grid cell!
        //    (Must run BEFORE checking panel.cursorDrag, because an item on cursor sets cursorDrag = true!)
        var inv = player.InventoryView;
        if (inv != null)
        {
            SimpleMove.ItemStack cursorItem = null;
            for (int c = 0; c < inv.Count; c++)
            {
                if (inv[c] != null && inv[c].cell == SimpleMove.InventoryCursorCell && !string.IsNullOrEmpty(inv[c].id))
                {
                    cursorItem = inv[c];
                    break;
                }
            }

            if (cursorItem != null)
            {
                int freeCell = FindFreeCell(inv, cursorItem.id);
                if (freeCell >= 0)
                {
                    SendInventoryAction(player, panel, SimpleMove.InventoryCursorCell, freeCell);
                    return;
                }
                else
                {
                    _equipQueue.Clear();
                    _checkCursorAfterSwap = false;
                    _statusMsg = "Mochila sem espaço livre para guardar o item anterior!";
                    ShowToast("Sem espaço na mochila!");
                    return;
                }
            }
            _checkCursorAfterSwap = false;
        }

        if (panel != null && (panel.dragging || panel.cursorDrag)) return;

        // 2. Pop next equipment item to equip
        while (_equipQueue.Count > 0)
        {
            var next = _equipQueue.Dequeue();
            string curEqSig = GetEquippedSignature(player, next.Slot);
            if (MatchesSaved(curEqSig, next.ItemId))
                continue;

            if (inv != null)
            {
                int fallbackCell = -1;
                string wantId = ExtractItemId(next.ItemId);
                for (int c = 0; c < inv.Count; c++)
                {
                    var item = inv[c];
                    if (item == null || item.cell < 0 || item.id != wantId) continue;

                    string itemSig = BuildItemSignature(item.id, item.expertise, item.jewelry);
                    if (MatchesSaved(itemSig, next.ItemId))
                    {
                        _checkCursorAfterSwap = true;
                        SendInventoryAction(player, panel, item.cell, -100 - next.Slot);
                        _swappedCount++;
                        return;
                    }
                    if (fallbackCell < 0) fallbackCell = item.cell;
                }

                if (fallbackCell >= 0)
                {
                    _checkCursorAfterSwap = true;
                    SendInventoryAction(player, panel, fallbackCell, -100 - next.Slot);
                    _swappedCount++;
                    return;
                }
            }
        }

        if (_equipQueue.Count == 0 && !_waitingRev && _swappedCount > 0)
        {
            if (panel != null && (panel.dragging || panel.cursorDrag))
            {
                try { panel.ClearPrediction(); } catch { }
                if (panel.dragging || panel.cursorDrag)
                    try { panel.CancelDrag(); } catch { }
                BlockTickCursorUntil = Time.unscaledTime + 0.5f;
            }
            _statusMsg = $"Build '{_activeBuildName}' pronta ({_swappedCount} itens trocados)!";
            _swappedCount = 0;
        }
    }

    private static string BuildItemSignature(string id, ushort expertise, JadeJewelry.Roll jewelry)
    {
        if (string.IsNullOrEmpty(id)) return "";
        string sig = $"{id}|e={expertise}";
        if (jewelry != null && jewelry.modifiers != null && jewelry.modifiers.Length > 0)
        {
            var parts = new string[jewelry.modifiers.Length];
            for (int i = 0; i < jewelry.modifiers.Length; i++)
            {
                var m = jewelry.modifiers[i];
                parts[i] = $"{m.category}:{m.stat}:{m.value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}";
            }
            sig += "|j=" + string.Join(",", parts);
        }
        return sig;
    }

    private static string GetEquippedSignature(SimpleMove player, int slot)
    {
        var eq = player.EquipmentView;
        if (eq == null || slot < 0 || slot >= eq.Count || string.IsNullOrEmpty(eq[slot])) return "";
        ushort exp = 0;
        var expView = player.EquipmentExpertiseView;
        if (expView != null && slot < expView.Length) exp = expView[slot];
        JadeJewelry.Roll jew = null;
        var jewView = player.EquipmentJewelryView;
        if (jewView != null && slot < jewView.Length) jew = jewView[slot];
        return BuildItemSignature(eq[slot], exp, jew);
    }

    private static string ExtractItemId(string savedSig)
    {
        if (string.IsNullOrEmpty(savedSig)) return "";
        int sep = savedSig.IndexOf('|');
        return sep > 0 ? savedSig.Substring(0, sep) : savedSig;
    }

    private static bool MatchesSaved(string currentSig, string savedSig)
    {
        if (string.IsNullOrEmpty(savedSig)) return false;
        if (savedSig.IndexOf('|') >= 0) return currentSig == savedSig;
        return ExtractItemId(currentSig) == savedSig;
    }

    private void SendInventoryAction(SimpleMove player, JadeInventoryPanel panel, int fromCell, int toCell)
    {
        uint actionId;
        if (panel != null)
        {
            actionId = panel.nextActionId;
            panel.nextActionId = actionId + 1;
        }
        else
        {
            actionId = _requestId++;
        }

        _actionRev = player.InventoryRevision;
        _waitingRev = true;
        _timeoutAt = Time.unscaledTime + 3.0f;
        player.CmdInventoryAction(_actionRev, fromCell, toCell, actionId);
    }

    private static int FindFreeCell(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<SimpleMove.ItemStack> inv, string itemId)
    {
        int cols = SimpleMove.InventoryColumns;
        int rows = SimpleMove.InventoryRows;
        if (cols <= 0 || rows <= 0) return -1;

        bool[] occupied = new bool[cols * rows];
        for (int i = 0; i < inv.Length; i++)
        {
            var it = inv[i];
            if (it == null || it.cell < 0 || string.IsNullOrEmpty(it.id)) continue;
            var d = JadeItemCatalog.Find(it.id);
            int w = Mathf.Max(1, d != null ? d.inventoryWidth : 1);
            int h = Mathf.Max(1, d != null ? d.inventoryHeight : 1);
            int cx = it.cell % cols;
            int cy = it.cell / cols;
            for (int yy = 0; yy < h; yy++)
                for (int xx = 0; xx < w; xx++)
                    if (cx + xx < cols && cy + yy < rows)
                        occupied[(cy + yy) * cols + (cx + xx)] = true;
        }

        var targetData = JadeItemCatalog.Find(itemId);
        int tw = Mathf.Max(1, targetData != null ? targetData.inventoryWidth : 1);
        int th = Mathf.Max(1, targetData != null ? targetData.inventoryHeight : 1);

        for (int y = 0; y <= rows - th; y++)
        {
            for (int x = 0; x <= cols - tw; x++)
            {
                bool fits = true;
                for (int yy = 0; yy < th && fits; yy++)
                    for (int xx = 0; xx < tw; xx++)
                        if (occupied[(y + yy) * cols + (x + xx)]) { fits = false; break; }
                if (fits) return y * cols + x;
            }
        }
        return -1;
    }

    private void OnGUI()
    {
        var e = Event.current;
        if (e != null && e.type == EventType.KeyDown)
        {
            if (e.keyCode == Plugin.ToggleKey.Value)
            {
                _visible = !_visible;
                _manualOpen = _visible;
                if (!_visible) _showHelp = false;
                e.Use();
            }
            else if (e.alt)
            {
                if (e.keyCode == Plugin.Build1Key.Value) { ApplyPreset(0); e.Use(); }
                else if (e.keyCode == Plugin.Build2Key.Value) { ApplyPreset(1); e.Use(); }
                else if (e.keyCode == Plugin.Build3Key.Value) { ApplyPreset(2); e.Use(); }
            }
        }

        SyncDockToStats();
        _visibleStatic = _visible;
        _windowRectStatic = _windowRect;

        if (!string.IsNullOrEmpty(_toastText) && Time.unscaledTime < _toastUntil)
        {
            EnsureStyles();
            float w = 310f;
            float x = (Screen.width - w) * 0.5f;
            GUI.Box(new Rect(x, 70f, w, 30f), _toastText);
        }

        if (!_visible) return;

        EnsureStyles();
        _windowRect = GUI.Window(84922, _windowRect, (GUI.WindowFunction)DrawWindow, $"BUILD PRESETS ({Plugin.ToggleKey.Value})");
    }

    private void DrawWindow(int id)
    {
        if (GUI.Button(new Rect(6, 2, 54, 18), Plugin.DockToStats.Value ? "Fixo" : "Livre"))
        {
            Plugin.DockToStats.Value = !Plugin.DockToStats.Value;
        }
        if (GUI.Button(new Rect(_windowRect.width - 50, 2, 22, 18), "?"))
            _showHelp = !_showHelp;

        if (GUI.Button(new Rect(_windowRect.width - 26, 2, 22, 18), "X"))
        {
            _visible = false;
            _manualOpen = false;
            _showHelp = false;
        }

        if (_showHelp)
        {
            string help =
                "• Nome da Build: clique no campo para renomear (salva sozinho).\n" +
                "• Salvar: guarda seus atributos E equipamentos atuais neste slot.\n" +
                "• Aplicar: aplica atributos e/ou equipamentos conforme os filtros no topo.\n" +
                "• Filtros (Atributos / Equips): desmarque Atributos para trocar só itens sem gastar Rowlas!\n" +
                "• Troca Segura: espera confirmação do servidor e guarda itens que sobrarem no mouse.\n" +
                "• Atalhos (Alt+1/2/3): funcionam mesmo com a janela fechada.";
            GUI.Label(new Rect(12, 28, _windowRect.width - 24, _windowRect.height - 80), help);
            if (GUI.Button(new Rect(12, _windowRect.height - 50, _windowRect.width - 24, 24), "Voltar"))
                _showHelp = false;
            GUI.Label(new Rect(_windowRect.width - 82, _windowRect.height - 24, 74, 20), "by: Yiegall");
            GUI.DragWindow(new Rect(0, 0, _windowRect.width - 54, 24));
            return;
        }

        GUI.Label(new Rect(14, 24, 395, 18), "Clique no nome da build para renomear:");

        float y = 46;
        var keys = new[] { Plugin.Build1Key.Value, Plugin.Build2Key.Value, Plugin.Build3Key.Value };
        for (int i = 0; i < 3; i++)
        {
            var p = PresetStore.Presets[i];
            string keyLabel = keys[i].ToString().Replace("Alpha", "");

            // Visual card container separating each build clearly
            GUI.Box(new Rect(10, y, _windowRect.width - 20, 86), "");

            // Row 1: Hotkey + Editable Name + Action buttons
            GUI.Label(new Rect(18, y + 8, 48, 22), $"Alt+{keyLabel}");

            string currentName = p.Name ?? $"Build {i + 1}";
            string editedName = GUI.TextField(new Rect(68, y + 7, 150, 22), currentName, 24);
            if (editedName != currentName)
            {
                p.Name = editedName;
                PresetStore.Save();
            }

            var prevColor = GUI.contentColor;
            GUI.contentColor = new Color(1f, 0.88f, 0.50f, 1f);
            if (GUI.Button(new Rect(224, y + 7, 60, 22), "Aplicar"))
                ApplyPreset(i);
            GUI.contentColor = prevColor;

            if (GUI.Button(new Rect(288, y + 7, 56, 22), "Salvar"))
                SaveCurrentToPreset(i);
            if (GUI.Button(new Rect(348, y + 7, 58, 22), "Limpar"))
                ClearPreset(i);

            // Row 2: Sleek native-style toggle pills (gold ● when ON, dim ○ when OFF)
            GUI.contentColor = p.ApplyAttributes
                ? new Color(0.96f, 0.84f, 0.48f, 1f)
                : new Color(0.50f, 0.48f, 0.46f, 0.85f);
            if (GUI.Button(new Rect(18, y + 34, 122, 20), p.ApplyAttributes ? "●  Atributos" : "○  Atributos"))
            {
                p.ApplyAttributes = !p.ApplyAttributes;
                PresetStore.Save();
            }

            GUI.contentColor = p.ApplyEquipment
                ? new Color(0.96f, 0.84f, 0.48f, 1f)
                : new Color(0.50f, 0.48f, 0.46f, 0.85f);
            if (GUI.Button(new Rect(146, y + 34, 138, 20), p.ApplyEquipment ? "●  Equipamentos" : "○  Equipamentos"))
            {
                p.ApplyEquipment = !p.ApplyEquipment;
                PresetStore.Save();
            }
            GUI.contentColor = prevColor;

            // Row 3: Clean stat & gear summary
            int eqCount = p.EquippedItems != null ? p.EquippedItems.Count : 0;
            var summary = p.HasData
                ? $"M:{p.Might}  V:{p.Vigor}  B:{p.Blessing}  Z:{p.Zeal}  E:{p.Expertise}   •   {eqCount} itens"
                : "Slot vazio — clique em Salvar para gravar sua build atual";
            GUI.Label(new Rect(18, y + 60, _windowRect.width - 36, 18), summary);

            y += 94;
        }

        GUI.Label(new Rect(14, y + 4, _windowRect.width - 28, 22), _statusMsg);
        GUI.Label(new Rect(14, _windowRect.height - 24, _windowRect.width - 100, 20),
            Plugin.DockToStats.Value ? "Modo: Fixo ao STATS (clique 'Fixo' p/ mover)" : "Modo: Livre (clique 'Livre' p/ fixar no STATS)");
        GUI.Label(new Rect(_windowRect.width - 82, _windowRect.height - 24, 74, 20), "by: Yiegall");
        if (!Plugin.DockToStats.Value)
            GUI.DragWindow(new Rect(62, 0, _windowRect.width - 116, 24));
    }

    private static SimpleMove FindLocalPlayer()
    {
        var players = UnityEngine.Object.FindObjectsOfType<SimpleMove>();
        if (players == null) return null;
        foreach (var p in players)
        {
            if (p != null && p.isLocalPlayer) return p;
        }
        return null;
    }

    private void SaveCurrentToPreset(int index)
    {
        var player = FindLocalPlayer();
        if (player == null)
        {
            _statusMsg = "Entre no jogo antes de salvar uma build.";
            return;
        }

        var attr = player.attributes;
        var preset = PresetStore.Presets[index];
        preset.Might = attr.might;
        preset.Vigor = attr.vigor;
        preset.Blessing = attr.blessing;
        preset.Zeal = attr.zeal;
        preset.Expertise = attr.expertise;

        preset.EquippedItems ??= new Dictionary<int, string>();
        preset.EquippedItems.Clear();
        var eq = player.EquipmentView;
        if (eq != null)
        {
            for (int s = 0; s < eq.Count; s++)
            {
                if (!string.IsNullOrEmpty(eq[s]))
                    preset.EquippedItems[s] = GetEquippedSignature(player, s);
            }
        }

        preset.HasData = true;
        PresetStore.Save();
        _statusMsg = $"Build '{preset.Name}' salva ({preset.EquippedItems.Count} itens)!";
        ShowToast($"Build salva: {preset.Name}");
    }

    private void ShowToast(string msg)
    {
        _toastText = msg;
        _toastUntil = Time.unscaledTime + 2.5f;
    }

    private void ApplyPreset(int index)
    {
        var preset = PresetStore.Presets[index];
        if (!preset.HasData)
        {
            _statusMsg = $"Slot {index + 1} está vazio.";
            ShowToast(_statusMsg);
            return;
        }

        var player = FindLocalPlayer();
        if (player == null)
        {
            _statusMsg = "Entre no jogo antes de aplicar uma build.";
            return;
        }

        try
        {
            bool didAttr = false;
            if (preset.ApplyAttributes)
            {
                var attr = player.attributes;
                bool attrChanged =
                    attr.might != preset.Might ||
                    attr.vigor != preset.Vigor ||
                    attr.blessing != preset.Blessing ||
                    attr.zeal != preset.Zeal ||
                    attr.expertise != preset.Expertise;

                if (attrChanged)
                {
                    player.CmdCommitAttributes(
                        player.attributeRevision,
                        preset.Might,
                        preset.Vigor,
                        preset.Blessing,
                        preset.Zeal,
                        preset.Expertise,
                        true,
                        _requestId++);
                    didAttr = true;
                }
            }

            int queuedEq = 0;
            _equipQueue.Clear();
            _waitingRev = false;
            _swappedCount = 0;
            _activeBuildName = preset.Name;

            if (preset.ApplyEquipment && preset.EquippedItems != null && preset.EquippedItems.Count > 0)
            {
                foreach (var kv in preset.EquippedItems)
                {
                    string curEqSig = GetEquippedSignature(player, kv.Key);
                    if (MatchesSaved(curEqSig, kv.Value))
                        continue;
                    _equipQueue.Enqueue((kv.Key, kv.Value));
                    queuedEq++;
                }
                _nextActionAt = Time.unscaledTime + 0.1f;
            }

            if (didAttr || queuedEq > 0)
            {
                _statusMsg = $"Aplicando '{preset.Name}' ({queuedEq} itens na fila)...";
                ShowToast($"Build aplicada: {preset.Name}");
            }
            else
            {
                _statusMsg = $"Build '{preset.Name}' já está ativa.";
                ShowToast($"Build já ativa: {preset.Name}");
            }
        }
        catch (Exception ex)
        {
            _statusMsg = $"Erro ao aplicar: {ex.Message}";
        }
    }

    private void ClearPreset(int index)
    {
        var preset = PresetStore.Presets[index];
        preset.Name = $"Build {index + 1}";
        preset.Might = 0;
        preset.Vigor = 0;
        preset.Blessing = 0;
        preset.Zeal = 0;
        preset.Expertise = 0;
        preset.EquippedItems?.Clear();
        preset.HasData = false;

        PresetStore.Save();
        _statusMsg = $"Slot {index + 1} limpo!";
    }
}
