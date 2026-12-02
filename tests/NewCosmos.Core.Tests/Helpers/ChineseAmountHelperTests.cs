using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 金额 → 中文大写（赡养费承诺书 SUPPORT_FEE_CHINESE）。
/// 与桌面 ConvertToChineseAmount 逐行同口径，锁点是**两端出同一段文字**。
/// </summary>
public class ChineseAmountHelperTests
{
    // decimal 不能作特性实参，用 double 传入后转 decimal（这几个值在 double 下精确可表示）。
    [Theory]
    [InlineData(0d, "零元整")]
    [InlineData(1234d, "壹仟贰佰叁拾肆元整")]
    [InlineData(200.50d, "贰佰零元伍角")]
    [InlineData(0.05d, "伍分")]
    public void 金额转中文大写(double amount, string expected)
        => Assert.Equal(expected, ChineseAmountHelper.ToChinese((decimal)amount));

    [Fact]
    public void 万元级含万位单位()
        => Assert.Equal("壹万零元整", ChineseAmountHelper.ToChinese(10000m));
}
