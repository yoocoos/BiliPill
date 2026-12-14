using System.IO;
using System.Text.Json;
using BiliPill.Models;

namespace BiliPill.Services;

public static class ConfigService
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BiliPill");

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg != null)
                {
                    cfg.Volume = Math.Clamp(cfg.Volume, 0.0, 1.0);
                    cfg.BackgroundOpacity = Math.Clamp(cfg.BackgroundOpacity, 0.5, 1.0);
                    if (cfg.ApiPort is < 1024 or > 65535) cfg.ApiPort = 22333;
                    return cfg;
                }
            }
        }
        catch
        {
            // Ignore malformed config and fallback to defaults.
        }

        return new AppConfig();
    }

    public static void Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // Non-fatal persistence error.
        }
    }
}
