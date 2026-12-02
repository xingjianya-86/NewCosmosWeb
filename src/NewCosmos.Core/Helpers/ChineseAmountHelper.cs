namespace NewCosmos.Helpers;

/// <summary>
/// 金额 → 中文大写（文书用，如月赡养费 → SUPPORT_FEE_CHINESE）。
/// <para>
/// 口径与桌面端 <c>ArchiveProductionViewModel.DocumentFields.ConvertToChineseAmount</c> **逐行一致**
/// （含其零位处理的既有写法，如 200.50 → "贰佰零元伍角"）——两端同一笔钱必须出同一段文字，
/// 改这里必须同步桌面端，不许只在一边"顺手修"。
/// </para>
/// </summary>
public static class ChineseAmountHelper
{
    private static readonly string[] Digits = ["零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖"];
    private static readonly string[] IntUnits = ["", "拾", "佰", "仟"];
    private static readonly string[] BigUnits = ["", "万", "亿", "兆"];

    /// <summary>转中文大写；0 → "零元整"。</summary>
    public static string ToChinese(decimal amount)
    {
        if (amount == 0)
        {
            return "零元整";
        }

        var parts = amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture).Split('.');
        if (!long.TryParse(parts[0], out var intPart))
        {
            // 超出 long 范围（理论不可达：文书金额不会到 10^19），原样返回避免抛异常打断打印。
            return amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        }

        var decPart = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        var result = string.Empty;

        if (intPart > 0)
        {
            var intStr = intPart.ToString(System.Globalization.CultureInfo.InvariantCulture);
            for (var i = 0; i < intStr.Length; i++)
            {
                var n = intStr[i] - '0';
                var pos = intStr.Length - i - 1;
                var bigUnit = pos / 4;
                var smallUnit = pos % 4;

                if (n == 0)
                {
                    if (result.Length > 0 && result[^1] != '零')
                    {
                        result += "零";
                    }
                }
                else
                {
                    result += Digits[n] + IntUnits[smallUnit];
                }

                if (smallUnit == 0 && bigUnit > 0 && result.Length > 0 && result[^1] != '零')
                {
                    result += BigUnits[bigUnit];
                }
            }

            result += "元";
        }

        var jiao = decPart / 10;
        var fen = decPart % 10;

        if (jiao > 0)
        {
            result += Digits[jiao] + "角";
        }

        if (fen > 0)
        {
            result += Digits[fen] + "分";
        }

        if (jiao == 0 && fen == 0)
        {
            result += "整";
        }

        return result;
    }
}
