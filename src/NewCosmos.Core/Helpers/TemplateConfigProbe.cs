using System.Text.Json;

namespace NewCosmos.Helpers;

/// <summary>
/// 模板 <c>config_json</c> 只读探针。
/// <para>
/// 为什么在 Core：配置模型 <c>TemplateConfig</c> 位于 NewCosmos.Office（net10.0-windows），
/// 而 Server 是 net10.0 且不引用 Office（Linux 部署不跑 COM）——凡是服务端要在**装配期**
/// 按模板配置分流的判断，都放这里，禁止在各端点各抄一份 JSON 解析。
/// </para>
/// </summary>
public static class TemplateConfigProbe
{
    /// <summary>
    /// 是否「按赡养人/照料人每人生成一份文书」（config 的 <c>copiesBySupporter</c>）。
    /// 命中时装配期要用 <c>SupporterTableData</c>（无后缀键）替换普通表格行，
    /// 否则渲染方只能拿到成员行，赡养人占位符全空。
    /// </summary>
    public static bool IsCopiesBySupporter(string? configJson)
        => ReadBool(configJson, "copiesBySupporter");

    /// <summary>
    /// 模板生效份数：config_json 的 <c>copiesByClassification[classification]</c>（分类级优先）
    /// → <c>copies</c>（模板级默认）→ 1，钳制 1..99；缺失/损坏一律回退 1。
    /// 与桌面 <c>TemplateConfig.ResolveCopies</c> 同口径，供 Server 补打装配期使用。
    /// </summary>
    public static int ResolveCopies(string? configJson, string? classification)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return 1;
        }

        try
        {
            using var document = JsonDocument.Parse(configJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return 1;
            }

            if (!string.IsNullOrWhiteSpace(classification)
                && TryGetProperty(root, "copiesByClassification", out var byClassification)
                && byClassification.ValueKind == JsonValueKind.Object
                && TryGetProperty(byClassification, classification, out var exact)
                && exact.ValueKind == JsonValueKind.Number
                && exact.TryGetInt32(out var exactCopies)
                && exactCopies > 0)
            {
                return Math.Clamp(exactCopies, 1, 99);
            }

            if (TryGetProperty(root, "copies", out var copies)
                && copies.ValueKind == JsonValueKind.Number
                && copies.TryGetInt32(out var configuredCopies)
                && configuredCopies > 0)
            {
                return Math.Clamp(configuredCopies, 1, 99);
            }
        }
        catch (JsonException)
        {
            // 损坏配置按 1 份降级，不阻断模板清单/打印装配。
        }

        return 1;
    }

    private static bool ReadBool(string? configJson, string name)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(configJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return TryGetProperty(document.RootElement, name, out var value)
                   && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            // 配置损坏时按 false 处理（与 ReadTableMarkers 同口径：不阻断打印，只是不走该分支）
            return false;
        }
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        // config_json 历史上有 camelCase / PascalCase 两种写法。
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
