using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace BazaarBackdrop.Core;

[JsonConverter(typeof(StringEnumConverter))]
public enum BackdropFitMode { Cover, Contain }

[JsonConverter(typeof(StringEnumConverter))]
public enum StaticMotionMode { None, Breathing, Parallax }

public sealed class BackdropConfig
{
    public const string DefaultCatalogUrl = "https://github.com/linzihong594/BazaarBackdrop/releases/download/catalog-v1/backdrop-catalog.json";
    public string CatalogUrl { get; set; } = DefaultCatalogUrl;
    public const string DefaultUpdateFeedUrl = "https://github.com/linzihong594/BazaarBackdrop/releases/latest/download/backdrop-update.json";
    public string UpdateFeedUrl { get; set; } = DefaultUpdateFeedUrl;
    public string SelectedFile { get; set; } = "";
    public BackdropFitMode FitMode { get; set; }
    public StaticMotionMode StaticMotion { get; set; }
    public float DimOpacity { get; set; } = .15f;
    public int MaxVideoWidth { get; set; } = 1920;
    public int MaxVideoHeight { get; set; } = 1080;
    public bool ReleaseOnMatchEnter { get; set; } = true;
    public bool ShowPerfOverlay { get; set; } = false;

    public BackdropConfig Clone() => (BackdropConfig)MemberwiseClone();

    public void Normalize()
    {
        if (!BackdropUpdater.IsValidFeedUrl(UpdateFeedUrl)) UpdateFeedUrl = DefaultUpdateFeedUrl;
        if (!BackdropUpdater.IsValidFeedUrl(CatalogUrl)) CatalogUrl = DefaultCatalogUrl;
        SelectedFile ??= "";
        if (!Enum.IsDefined(typeof(BackdropFitMode), FitMode)) FitMode = BackdropFitMode.Cover;
        if (!Enum.IsDefined(typeof(StaticMotionMode), StaticMotion)) StaticMotion = StaticMotionMode.None;
        DimOpacity = float.IsNaN(DimOpacity) ? .15f : Math.Clamp(DimOpacity, 0, .75f);
        MaxVideoWidth = Math.Clamp(MaxVideoWidth, 320, 3840);
        MaxVideoHeight = Math.Clamp(MaxVideoHeight, 180, 2160);
    }
}

public static class BackdropConfigStore
{
    public static BackdropConfig Load(string path, Action<string>? warn = null)
    {
        try
        {
            var config = JsonConvert.DeserializeObject<BackdropConfig>(File.ReadAllText(path))
                ?? throw new JsonException("配置为空");
            config.Normalize();
            return config;
        }
        catch (Exception e)
        {
            warn?.Invoke($"使用默认配置 ({path}): {e.Message}");
            return new();
        }
    }

    public static void Save(string path, BackdropConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var copy = config.Clone();
            copy.Normalize();
            File.WriteAllText(temp, JsonConvert.SerializeObject(copy, Formatting.Indented));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}
