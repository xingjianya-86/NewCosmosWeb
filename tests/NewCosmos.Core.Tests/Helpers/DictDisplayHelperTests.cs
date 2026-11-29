using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// DictDisplayHelper（字典缓存优先 → 内置兜底 → 原样返回 的三级展示收口）。
/// <para>
/// 与 <see cref="DictValueMapper"/> 的关系是**有意的双实现**，不是重复代码：
/// DictDisplayHelper 负责「字典标签可被用户改」的运行期路径（缓存命中优先），
/// DictValueMapper 负责「无字典/冷启动」的离线路径。本类锁点是**兜底层**与
/// DictValueMapper 结果一致——两条路径一旦漂移就会出现同一字段两种中文。
/// </para>
/// <para>测试进程不调用 UpdateFromCache，_healthStatuses 为空，稳定走兜底层。</para>
/// </summary>
public class DictDisplayHelperTests
{
    [Theory]
    [InlineData(HealthStatusConstants.HEALTHY, HealthStatusConstants.HEALTHY_DISPLAY)]
    [InlineData(HealthStatusConstants.FAIR_OR_WEAK, HealthStatusConstants.FAIR_OR_WEAK_DISPLAY)]
    [InlineData(HealthStatusConstants.SEVERE_DISEASE, HealthStatusConstants.SEVERE_DISEASE_DISPLAY)]
    [InlineData(HealthStatusConstants.SEVERE_DISABILITY, HealthStatusConstants.SEVERE_DISABILITY_DISPLAY)]
    [InlineData(HealthStatusConstants.SEVERE_DISEASE_AND_DISABILITY, HealthStatusConstants.SEVERE_DISEASE_AND_DISABILITY_DISPLAY)]
    [InlineData("Other", "其他")]
    public void 健康状况_冷启动兜底转中文(string key, string expected)
        => Assert.Equal(expected, DictDisplayHelper.GetHealthStatusDisplay(key));

    /// <summary>兜底层与 DictValueMapper 必须给出同一份中文（禁两处各自漂移）。</summary>
    [Theory]
    [InlineData(HealthStatusConstants.HEALTHY)]
    [InlineData(HealthStatusConstants.FAIR_OR_WEAK)]
    [InlineData(HealthStatusConstants.SEVERE_DISEASE)]
    [InlineData(HealthStatusConstants.SEVERE_DISABILITY)]
    [InlineData(HealthStatusConstants.SEVERE_DISEASE_AND_DISABILITY)]
    [InlineData("Other")]
    public void 健康状况_兜底层与DictValueMapper结果一致(string key)
        => Assert.Equal(
            DictValueMapper.ToFormHealthStatus(key),
            DictDisplayHelper.GetHealthStatusDisplay(key));

    [Fact]
    public void 健康状况_已中文原样_空值空串_未知英文原样()
    {
        // 已中文（字典未命中时按「兼容存量中文化值」原样返回）
        Assert.Equal("健康或良好", DictDisplayHelper.GetHealthStatusDisplay("健康或良好"));
        // 空值
        Assert.Equal(string.Empty, DictDisplayHelper.GetHealthStatusDisplay(null));
        Assert.Equal(string.Empty, DictDisplayHelper.GetHealthStatusDisplay("  "));
        // 未知英文：三级兜底的最后一级是原样返回（与 DictValueMapper「不猜测、不吞掉」一致）
        Assert.Equal("SomeNewKey", DictDisplayHelper.GetHealthStatusDisplay("SomeNewKey"));
    }

    [Fact]
    public void 家庭关系_空值返回横杠_有值原样()
    {
        Assert.Equal("-", DictDisplayHelper.GetFamilyRelationshipDisplay(null));
        Assert.Equal("-", DictDisplayHelper.GetFamilyRelationshipDisplay("  "));
        Assert.Equal("Head", DictDisplayHelper.GetFamilyRelationshipDisplay("Head"));
    }

    [Fact]
    public void 残疾类型与等级_空值空串_未命中原样()
    {
        Assert.Equal(string.Empty, DictDisplayHelper.GetDisabilityTypeDisplay(null));
        Assert.Equal(string.Empty, DictDisplayHelper.GetDisabilityLevelDisplay(""));
        Assert.Equal("Vision", DictDisplayHelper.GetDisabilityTypeDisplay("Vision"));
        Assert.Equal("Level3", DictDisplayHelper.GetDisabilityLevelDisplay("Level3"));
    }
}
