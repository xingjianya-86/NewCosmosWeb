namespace NewCosmos.Helpers;

/// <summary>
/// 照片打印纸面抬头（2026-11-15 定稿，2026-12-04 抽到 Core 供 PC/Agent 共用）：
/// <c>姓名 ｜ 身份证号 ｜ 照片类别</c>，只拼有值字段；三者全空返回空串（调用方不插抬头行）。
/// PC 端 Word 排版与 Agent 端 PrintDocument 都必须调用此方法，避免两端文案漂移。
/// </summary>
public static class PhotoCaptionHelper
{
    public static string Build(string? name, string? idCard, string? category)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(name)) parts.Add($"姓名：{name.Trim()}");
        if (!string.IsNullOrWhiteSpace(idCard)) parts.Add($"身份证号：{idCard.Trim()}");
        if (!string.IsNullOrWhiteSpace(category)) parts.Add($"照片类别：{category.Trim()}");
        return string.Join(" ｜ ", parts);
    }
}
