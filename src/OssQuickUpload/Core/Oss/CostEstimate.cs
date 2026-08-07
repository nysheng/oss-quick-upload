using System.Text;

namespace OssQuickUpload.Core.Oss;

/// <summary>
/// 粗略估算一次传输的 OSS 费用，用于大文件上传前的确认提示。
///
/// 存在的意义：这套方案里"贵的不是上传，是下载"——公网入流量免费，
/// 而出流量按 GB 计费，且每下载一次就再花一次。把这笔账在用户点确认之前
/// 摆到眼前，比事后看账单强。
/// </summary>
internal static class CostEstimate
{
    // 阿里云价目会变，这里只用于量级提示，界面上必须标注"估算"
    private const decimal StorageYuanPerGbMonth = 0.12m;
    private const decimal DownloadYuanPerGb     = 0.50m;

    /// 与推荐的生命周期规则保持一致（README / 设计方案里都是 8 天）
    private const int LifecycleDays = 8;

    public static string BuildWarning(IReadOnlyList<(string Name, long Size)> files)
    {
        long total = files.Sum(f => f.Size);
        decimal gb = total / 1024m / 1024m / 1024m;

        decimal storage  = gb * StorageYuanPerGbMonth * LifecycleDays / 30m;
        decimal download = gb * DownloadYuanPerGb;

        var sb = new StringBuilder();
        sb.AppendLine(files.Count == 1
            ? "这个文件比较大，确认要上传吗？"
            : $"以下 {files.Count} 个文件比较大，确认要上传吗？");
        sb.AppendLine();

        foreach ((string name, long size) in files.Take(8))
            sb.AppendLine($"    {Truncate(name, 38)}    {FormatSize(size)}");

        if (files.Count > 8)
            sb.AppendLine($"    …… 另有 {files.Count - 8} 个文件");

        if (files.Count > 1)
        {
            sb.AppendLine();
            sb.AppendLine($"    合计 {FormatSize(total)}");
        }

        sb.AppendLine();
        sb.AppendLine("费用估算（以阿里云实际价目为准）：");
        sb.AppendLine("    上传流量        免费");
        sb.AppendLine($"    存储 {LifecycleDays} 天        约 ¥{storage:0.00}");
        sb.AppendLine($"    每下载一次      约 ¥{download:0.00}   ← 主要成本");
        sb.AppendLine();
        sb.Append("下载费用按次计算，重复下载会重复产生。");

        return sb.ToString();
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double v = bytes / 1024.0;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {units[i]}";
    }
}
