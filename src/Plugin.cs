using System;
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
    public const string PluginVersion = "1.5";

    internal static ManualLogSource Logger;
    public static ConfigEntry<KeyCode> ToggleKey { get; private set; }
    public static ConfigEntry<KeyCode> Build1Key { get; private set; }
    public static ConfigEntry<KeyCode> Build2Key { get; private set; }
    public static ConfigEntry<KeyCode> Build3Key { get; private set; }

    public override void Load()
    {
        Logger = Log;
        ToggleKey = Config.Bind("Atalhos", "AbrirFechar", KeyCode.F7, "Tecla para abrir/fechar o Build Presets.");
        Build1Key = Config.Bind("Atalhos", "Build1 (com Alt)", KeyCode.Alpha1, "Tecla para aplicar Build 1 (segurando Alt).");
        Build2Key = Config.Bind("Atalhos", "Build2 (com Alt)", KeyCode.Alpha2, "Tecla para aplicar Build 2 (segurando Alt).");
        Build3Key = Config.Bind("Atalhos", "Build3 (com Alt)", KeyCode.Alpha3, "Tecla para aplicar Build 3 (segurando Alt).");
        PresetStore.Load();
        ClassInjector.RegisterTypeInIl2Cpp<PresetsOverlay>();

        var go = new GameObject("JadeBuildPresets_Overlay");
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.hideFlags = HideFlags.HideAndDontSave;
        go.AddComponent<PresetsOverlay>();

        new Harmony(PluginGuid).PatchAll(typeof(UiBlockHook));

        Log.LogInfo($"{PluginName} v{PluginVersion} loaded! Press F7 to toggle, Alt+1/2/3 to switch.");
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

public class PresetsOverlay : MonoBehaviour
{
    public PresetsOverlay(IntPtr ptr) : base(ptr) { }

    private static bool _visibleStatic = false;
    private static Rect _windowRectStatic = new(340, 200, 410, 315);
    private bool _visible = false;
    private bool _showHelp = false;
    private Rect _windowRect = new(340, 200, 410, 315);
    private string _statusMsg = "Pronto (F7 para abrir/fechar)";
    private string _toastText = "";
    private float _toastUntil = 0f;
    private uint _requestId = 1;
    private bool _styled;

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

    private void EnsureStyles()
    {
        if (_styled) return;
        _styled = true;

        var winBg = MakeTex(new Color(0.08f, 0.08f, 0.10f, 0.92f));
        GUI.skin.window.normal.background = winBg;
        GUI.skin.window.onNormal.background = winBg;
        GUI.skin.window.normal.textColor = new Color(0.88f, 0.76f, 0.48f, 1f);

        GUI.skin.button.normal.background = MakeTex(new Color(0.16f, 0.16f, 0.20f, 0.95f));
        GUI.skin.button.hover.background = MakeTex(new Color(0.24f, 0.22f, 0.18f, 1f));
        GUI.skin.button.active.background = MakeTex(new Color(0.30f, 0.26f, 0.16f, 1f));
        GUI.skin.button.normal.textColor = new Color(0.92f, 0.88f, 0.78f, 1f);
        GUI.skin.button.hover.textColor = new Color(1f, 0.90f, 0.60f, 1f);

        var fieldBg = MakeTex(new Color(0.18f, 0.18f, 0.23f, 1f));
        GUI.skin.textField.normal.background = fieldBg;
        GUI.skin.textField.hover.background = MakeTex(new Color(0.22f, 0.22f, 0.28f, 1f));
        GUI.skin.textField.focused.background = MakeTex(new Color(0.26f, 0.24f, 0.18f, 1f));
        GUI.skin.textField.normal.textColor = new Color(0.96f, 0.94f, 0.88f, 1f);
        GUI.skin.textField.focused.textColor = new Color(1f, 0.92f, 0.55f, 1f);

        GUI.skin.label.normal.textColor = new Color(0.90f, 0.89f, 0.86f, 1f);
    }

    private void OnGUI()
    {
        var e = Event.current;
        if (e != null && e.type == EventType.KeyDown)
        {
            if (e.keyCode == Plugin.ToggleKey.Value)
            {
                _visible = !_visible;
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

        _visibleStatic = _visible;
        _windowRectStatic = _windowRect;

        if (!string.IsNullOrEmpty(_toastText) && Time.unscaledTime < _toastUntil)
        {
            EnsureStyles();
            float w = 290f;
            float x = (Screen.width - w) * 0.5f;
            GUI.Box(new Rect(x, 70f, w, 30f), _toastText);
        }

        if (!_visible) return;

        EnsureStyles();
        _windowRect = GUI.Window(84922, _windowRect, (GUI.WindowFunction)DrawWindow, $"Build Presets ({Plugin.ToggleKey.Value})");
    }

    private void DrawWindow(int id)
    {
        if (GUI.Button(new Rect(_windowRect.width - 50, 2, 22, 18), "?"))
        {
            _showHelp = !_showHelp;
        }
        if (GUI.Button(new Rect(_windowRect.width - 26, 2, 22, 18), "X"))
        {
            _visible = false;
            _showHelp = false;
        }

        if (_showHelp)
        {
            string help =
                "• Nome da Build: clique no campo para renomear (salva sozinho).\n" +
                "• Salvar: guarda seus atributos atuais neste slot.\n" +
                "• Aplicar: aplica os atributos salvos (usa Rowlas se precisar resetar).\n" +
                "• Limpar: apaga os dados salvos daquele slot.\n" +
                "• Atalhos (Alt+1/2/3): trocam de build mesmo com a janela fechada.\n" +
                "• Mudar teclas: use o mod Jade Keybind Manager (ESC -> Atalhos de Mod).";
            GUI.Label(new Rect(12, 28, _windowRect.width - 24, _windowRect.height - 80), help);
            if (GUI.Button(new Rect(12, _windowRect.height - 50, _windowRect.width - 24, 24), "Voltar"))
            {
                _showHelp = false;
            }
            GUI.Label(new Rect(_windowRect.width - 82, _windowRect.height - 24, 74, 20), "by: Yiegall");
            GUI.DragWindow(new Rect(0, 0, _windowRect.width - 54, 24));
            return;
        }

        GUI.Label(new Rect(64, 24, 220, 18), "Nome da Build (clique para editar):");

        float y = 46;
        var keys = new[] { Plugin.Build1Key.Value, Plugin.Build2Key.Value, Plugin.Build3Key.Value };
        for (int i = 0; i < 3; i++)
        {
            var p = PresetStore.Presets[i];
            string keyLabel = keys[i].ToString().Replace("Alpha", "");
            GUI.Label(new Rect(12, y, 52, 22), $"Alt+{keyLabel}:");

            string currentName = p.Name ?? $"Build {i + 1}";
            string editedName = GUI.TextField(new Rect(64, y, 145, 22), currentName, 24);
            if (editedName != currentName)
            {
                p.Name = editedName;
                PresetStore.Save();
            }

            if (GUI.Button(new Rect(213, y, 58, 22), "Salvar"))
            {
                SaveCurrentToPreset(i);
            }
            if (GUI.Button(new Rect(275, y, 60, 22), "Aplicar"))
            {
                ApplyPreset(i);
            }
            if (GUI.Button(new Rect(339, y, 58, 22), "Limpar"))
            {
                ClearPreset(i);
            }

            y += 26;
            var summary = p.HasData
                ? $"M:{p.Might} V:{p.Vigor} B:{p.Blessing} Z:{p.Zeal} E:{p.Expertise}"
                : "(vazio)";
            GUI.Label(new Rect(12, y, 385, 18), summary);
            y += 24;
        }

        GUI.Label(new Rect(12, y + 6, 385, 40), _statusMsg);
        GUI.Label(new Rect(_windowRect.width - 82, _windowRect.height - 24, 74, 20), "by: Yiegall");

        GUI.DragWindow(new Rect(0, 0, _windowRect.width - 54, 24));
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
        preset.HasData = true;

        PresetStore.Save();
        _statusMsg = $"Build '{preset.Name}' salva!";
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
                _statusMsg = $"Build '{preset.Name}' aplicada!";
                ShowToast($"Build aplicada: {preset.Name}");
            }
            else
            {
                _statusMsg = $"Seus atributos já estão iguais aos de '{preset.Name}'.";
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
        preset.Name = $"Build {index + 1} (Alt+{index + 1})";
        preset.Might = 0;
        preset.Vigor = 0;
        preset.Blessing = 0;
        preset.Zeal = 0;
        preset.Expertise = 0;
        preset.HasData = false;

        PresetStore.Save();
        _statusMsg = $"Slot {index + 1} limpo!";
    }
}
