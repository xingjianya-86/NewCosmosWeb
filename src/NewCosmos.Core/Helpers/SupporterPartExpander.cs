using NewCosmos.Constants;

namespace NewCosmos.Helpers;

/// <summary>
/// CopiesBySupporter（按赡养人每人一份）模板的**批量 part 展开**。
/// <para>
/// 批量渲染器（Agent TemplateJobRenderer / 批量保存）是「一个 part 出一份文书」，
/// 不会自己按人迭代；因此在服务端装配期把这类模板展开成 N 个 part：
/// 每个 part 的字段 = 业务主字段 ∪ 该赡养人的无后缀 <c>SUPPORTER_*</c> 行，
/// 文件名追加 <c>_{姓名}</c>（与桌面 PrintExecuteService 按人命名一致）。
/// </para>
/// <para>非按人模板原样返回单 part（NameSuffix = null），调用方行为不变。</para>
/// </summary>
public static class SupporterPartExpander
{
    /// <param name="configJson">模板 config_json（判断 copiesBySupporter）。</param>
    /// <param name="baseFields">业务主字段快照（每份都要复制，不能共享同一引用）。</param>
    /// <param name="supporterRows">赡养人按人行（ArchivePrintData.SupporterTableData）。</param>
    public static IReadOnlyList<ExpandedPart> Expand(
        string? configJson,
        IReadOnlyDictionary<string, string> baseFields,
        IReadOnlyList<Dictionary<string, string>>? supporterRows)
    {
        if (!TemplateConfigProbe.IsCopiesBySupporter(configJson)
            || supporterRows is not { Count: > 0 })
        {
            return [new ExpandedPart(CopyFields(baseFields), null)];
        }

        var parts = new List<ExpandedPart>(supporterRows.Count);
        foreach (var row in supporterRows)
        {
            var merged = CopyFields(baseFields);
            foreach (var (key, value) in row)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    merged[key] = value;
                }
            }

            var name = row.GetValueOrDefault(FieldKeys.SUPPORTER_NAME)?.Trim();
            parts.Add(new ExpandedPart(merged, string.IsNullOrEmpty(name) ? null : name));
        }

        return parts;
    }

    private static Dictionary<string, string> CopyFields(IReadOnlyDictionary<string, string> source)
        => new(source, StringComparer.Ordinal);

    /// <param name="Fields">该份文书的字段（已合并赡养人行）。</param>
    /// <param name="NameSuffix">文件名后缀（赡养人姓名），非按人模板为 null。</param>
    public sealed record ExpandedPart(Dictionary<string, string> Fields, string? NameSuffix);
}
