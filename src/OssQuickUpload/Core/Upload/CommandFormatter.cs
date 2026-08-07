using System.Text;
using OssQuickUpload.Core.Config;

namespace OssQuickUpload.Core.Upload;

/// <summary>
/// 生成给服务器执行的下载命令。
///
/// 最关键的一点：URL 必须加双引号。签名里含 &amp;，不加引号会被 shell 截断，
/// 这是这套流程里最常见的踩坑点。
/// </summary>
internal static class CommandFormatter
{
    public static string Build(CommandFormat format, string fileName, string url, string md5)
    {
        string safeName = EscapeForDoubleQuotes(fileName);

        return format switch
        {
            CommandFormat.UrlOnly => url,

            CommandFormat.WithMd5 when !string.IsNullOrEmpty(md5) =>
                $"wget -O \"{safeName}\" \"{url}\" && md5sum \"{safeName}\"\n# 期望 MD5: {md5}",

            // 没算出 MD5 时退化成简单格式，不要输出一个空的期望值误导用户
            _ => $"wget -O \"{safeName}\" \"{url}\"",
        };
    }

    /// <summary>多任务完成后"复制全部命令"，输出可整段粘贴的多行命令。</summary>
    public static string BuildBatch(CommandFormat format, IEnumerable<UploadTask> tasks)
    {
        var sb = new StringBuilder();
        foreach (var t in tasks)
        {
            if (t.State != UploadState.Success || string.IsNullOrEmpty(t.DownloadUrl)) continue;
            sb.AppendLine(Build(format, t.FileName, t.DownloadUrl, t.Md5));
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>bash 双引号内需要转义的字符。文件名含这些字符很少见但不能不管。</summary>
    private static string EscapeForDoubleQuotes(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c is '"' or '\\' or '$' or '`') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
