using System.Text.Json;
using System.Text.Json.Serialization;

namespace OssQuickUpload.Core.Config;

internal static class ConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly object Gate = new();

    public static AppConfig Load()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(AppPaths.ConfigFile)) return new AppConfig();
                string json = File.ReadAllText(AppPaths.ConfigFile);
                return JsonSerializer.Deserialize<AppConfig>(json, Options) ?? new AppConfig();
            }
            catch (Exception)
            {
                // 配置损坏时退回默认值，不让程序起不来。用户重新填一次即可。
                return new AppConfig();
            }
        }
    }

    public static void Save(AppConfig config)
    {
        lock (Gate)
        {
            AppPaths.EnsureCreated();

            // 先写临时文件再替换，避免写一半断电导致配置全丢
            string tmp = AppPaths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(config, Options));
            File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
        }
    }
}
