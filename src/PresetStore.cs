using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BepInEx;

namespace JadeBuildPresets;

public class BuildPreset
{
    public string Name { get; set; } = "Build";
    public int Might { get; set; }
    public int Vigor { get; set; }
    public int Blessing { get; set; }
    public int Zeal { get; set; }
    public int Expertise { get; set; }
    public Dictionary<int, string> EquippedItems { get; set; } = new();
    public bool ApplyAttributes { get; set; } = true;
    public bool ApplyEquipment { get; set; } = true;
    public bool HasData { get; set; }
}

public static class PresetStore
{
    private static readonly string FilePath =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JadeBuildPresets",
            "jade-build-presets.json");

    private static readonly string LegacyFilePath =
        Path.Combine(Paths.ConfigPath, "jade-build-presets.json");

    public static BuildPreset[] Presets { get; private set; } = CreateDefault();

    private static BuildPreset[] CreateDefault() => new[]
    {
        new BuildPreset { Name = "Build 1" },
        new BuildPreset { Name = "Build 2" },
        new BuildPreset { Name = "Build 3" }
    };

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath) && File.Exists(LegacyFilePath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.Copy(LegacyFilePath, FilePath, overwrite: false);
            }
            if (!File.Exists(FilePath)) return;
            var json = File.ReadAllText(FilePath);
            var loaded = JsonSerializer.Deserialize<BuildPreset[]>(json);
            if (loaded != null && loaded.Length == 3)
                Presets = loaded;
        }
        catch
        {
            Presets = CreateDefault();
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = JsonSerializer.Serialize(Presets, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json);
        }
        catch { }
    }
}
