using System.Text;
using OssQuickUpload.Core.Config;
using OssQuickUpload.Core.Device;

namespace OssQuickUpload.Core.Oss;

/// <summary>
/// Object Key 规划：{prefix}{deviceId}/{yyyyMMdd}/{shortId}/{原始文件名}
/// 例：upload/a3f9c2e18b04/20260807/7f3a9b/数据库备份.tar.gz
///
/// - deviceId  隔离不同电脑
/// - yyyyMMdd  便于按天排查、观察生命周期
/// - shortId   防同名覆盖，同时让链接不可猜测
/// - 保留原文件名，wget 下来直接就是正确名字
/// </summary>
internal static class ObjectKeyBuilder
{
    public static string Build(AppConfig config, string localFilePath)
    {
        string device = DeviceIdentity.GetOrCreate(config);
        string date   = DateTime.Now.ToString("yyyyMMdd");
        string shortId = Guid.NewGuid().ToString("N")[..6];
        string name   = SanitizeFileName(Path.GetFileName(localFilePath));

        return $"{config.NormalizedPrefix()}{device}/{date}/{shortId}/{name}";
    }

    /// <summary>该设备在 OSS 上的目录前缀，用于 ListObjects 对账。</summary>
    public static string DevicePrefix(AppConfig config)
        => $"{config.NormalizedPrefix()}{DeviceIdentity.GetOrCreate(config)}/";

    /// <summary>
    /// OSS key 允许 UTF-8（含中文），但不能含控制字符，反斜杠会被误解为路径分隔。
    /// 这里只做最小必要清洗，尽量保留原名。
    /// </summary>
    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "unnamed";

        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (char.IsControl(c)) continue;
            sb.Append(c is '\\' or '/' ? '_' : c);
        }

        string result = sb.ToString().Trim();
        return string.IsNullOrEmpty(result) ? "unnamed" : result;
    }
}
