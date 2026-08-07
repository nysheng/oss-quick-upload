namespace OssQuickUpload.Core;

/// <summary>
/// 应用数据目录。统一放在 LocalAppData 而非 Roaming——
/// 域环境下 Roaming 会漫游到其他机器，而 DPAPI 密文换机器就解不开了。
/// </summary>
internal static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OssQuickUpload");

    public static string ConfigFile    => Path.Combine(Root, "config.json");
    public static string HistoryDbFile => Path.Combine(Root, "history.db");
    public static string CheckpointDir => Path.Combine(Root, "checkpoints");
    public static string LogDir        => Path.Combine(Root, "logs");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(CheckpointDir);
        Directory.CreateDirectory(LogDir);
    }
}
