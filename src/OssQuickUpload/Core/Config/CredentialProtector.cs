using System.Security.Cryptography;
using System.Text;

namespace OssQuickUpload.Core.Config;

/// <summary>
/// 用 Windows DPAPI 加密 AccessKeySecret。
///
/// 安全边界要清楚：DPAPI 绑定当前 Windows 用户账户，配置文件被拷到另一台机器
/// 或另一个用户下都解不开，能防住"配置文件泄露/备份泄露"。
/// 但它防不住拿到本机当前用户权限的攻击者——真正的防线是 RAM 子账户最小权限
/// （只授权 upload/ 前缀），详见设计方案第六章。
/// </summary>
internal static class CredentialProtector
{
    /// 附加熵。不是密钥，作用是让别的程序无法用裸 DPAPI 直接解开我们的密文。
    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("OssQuickUpload.v1.credential");

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;

        byte[] cipher = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(cipher);
    }

    /// <summary>
    /// 解密。失败返回 false 而不是抛异常——换机器/换用户/配置损坏都会走到这里，
    /// 调用方应提示用户重新输入，而不是崩溃。
    /// </summary>
    public static bool TryUnprotect(string cipherBase64, out string plain)
    {
        plain = string.Empty;
        if (string.IsNullOrEmpty(cipherBase64)) return false;

        try
        {
            byte[] bytes = ProtectedData.Unprotect(
                Convert.FromBase64String(cipherBase64), Entropy, DataProtectionScope.CurrentUser);
            plain = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch (CryptographicException) { return false; }  // 非本机/本用户加密的密文
        catch (FormatException)        { return false; }  // Base64 损坏
    }

    /// <summary>把密钥打码成 LTAI5t****3xQp 形式，用于界面展示。</summary>
    public static string Mask(string secret)
    {
        if (string.IsNullOrEmpty(secret)) return string.Empty;
        if (secret.Length <= 8) return new string('*', secret.Length);
        return $"{secret[..4]}{new string('*', 8)}{secret[^4..]}";
    }
}
