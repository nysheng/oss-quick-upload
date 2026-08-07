using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using OssQuickUpload.Core.Config;

namespace OssQuickUpload.Core.Device;

/// <summary>
/// 设备标识。用于在 OSS 上给每台电脑分配独立目录。
///
/// 不直接使用机器码原文：一是会暴露硬件信息，二是太长不适合做目录名。
/// 取 SHA-256 前 12 位十六进制，如 a3f9c2e18b04。
/// </summary>
internal static class DeviceIdentity
{
    /// <summary>
    /// 首次调用时生成并写入配置，之后一律读配置。
    /// 固化的原因：重装系统后 MachineGuid 会变，若每次重算，用户的历史记录会"整体丢失"。
    /// </summary>
    public static string GetOrCreate(AppConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.DeviceId))
            return config.DeviceId;

        string raw = $"{ReadMachineGuid()}|{Environment.MachineName}";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

        config.DeviceId = hash[..12].ToLowerInvariant();
        return config.DeviceId;
    }

    private static string ReadMachineGuid()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            string? guid = key?.GetValue("MachineGuid") as string;
            if (!string.IsNullOrWhiteSpace(guid)) return guid;
        }
        catch (Exception)
        {
            // 读不到就走兜底，不影响使用
        }

        // 兜底：随机 GUID。由于结果会被固化进配置，后续保持稳定。
        return Guid.NewGuid().ToString("N");
    }

    /// <summary>界面展示用：有别名显示别名，否则显示设备目录名。</summary>
    public static string DisplayName(AppConfig config)
    {
        string id = GetOrCreate(config);
        return string.IsNullOrWhiteSpace(config.DeviceAlias) ? id : $"{config.DeviceAlias} ({id})";
    }
}
