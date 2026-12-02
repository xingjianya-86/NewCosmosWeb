using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// CopiesBySupporter 模板的批量 part 展开（SupporterPartExpander）。
/// 锁点：按人模板逐人合并字段 + 姓名后缀、非按人模板单份原样、字段是副本不污染原字典。
/// </summary>
public class SupporterPartExpanderTests
{
    private static Dictionary<string, string> BaseFields()
        => new(StringComparer.Ordinal)
        {
            [FieldKeys.APPLICANT_NAME] = "张三",
            [FieldKeys.GUARANTEE_AMOUNT] = "500",
        };

    private static List<Dictionary<string, string>> SupporterRows()
        =>
        [
            new(StringComparer.Ordinal)
            {
                [FieldKeys.SUPPORTER_NAME] = "张三儿子",
                [FieldKeys.SUPPORTER_INCOME_SOURCE] = "工资性收入",
            },
            new(StringComparer.Ordinal)
            {
                [FieldKeys.SUPPORTER_NAME] = "张三女儿",
                [FieldKeys.SUPPORTER_INCOME_SOURCE] = "务农",
            },
        ];

    private const string BySupporterConfig = """{"copiesBySupporter":true,"fields":[]}""";
    private const string NormalConfig = """{"copiesBySupporter":false,"fields":[]}""";

    [Fact]
    public void 按人模板_展开成逐人part并带姓名后缀()
    {
        var parts = SupporterPartExpander.Expand(BySupporterConfig, BaseFields(), SupporterRows());

        Assert.Equal(2, parts.Count);
        Assert.Equal("张三儿子", parts[0].NameSuffix);
        Assert.Equal("张三女儿", parts[1].NameSuffix);

        // 每份 = 业务主字段 ∪ 该赡养人行
        Assert.Equal("张三", parts[0].Fields[FieldKeys.APPLICANT_NAME]);
        Assert.Equal("工资性收入", parts[0].Fields[FieldKeys.SUPPORTER_INCOME_SOURCE]);
        Assert.Equal("务农", parts[1].Fields[FieldKeys.SUPPORTER_INCOME_SOURCE]);
    }

    [Fact]
    public void 按人模板_字段是副本不污染原字典()
    {
        var baseFields = BaseFields();
        var parts = SupporterPartExpander.Expand(BySupporterConfig, baseFields, SupporterRows());

        parts[0].Fields[FieldKeys.APPLICANT_NAME] = "改过了";

        Assert.Equal("张三", baseFields[FieldKeys.APPLICANT_NAME]);
        Assert.DoesNotContain(FieldKeys.SUPPORTER_NAME, baseFields.Keys);
    }

    [Theory]
    [InlineData(NormalConfig)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{不是合法json")]
    public void 非按人模板或配置缺失_原样单part(string? configJson)
    {
        var parts = SupporterPartExpander.Expand(configJson, BaseFields(), SupporterRows());

        Assert.Single(parts);
        Assert.Null(parts[0].NameSuffix);
        Assert.Equal("张三", parts[0].Fields[FieldKeys.APPLICANT_NAME]);
        // 单份不合并赡养人行（否则普通模板会被塞进 SUPPORTER_* 键）
        Assert.DoesNotContain(FieldKeys.SUPPORTER_NAME, parts[0].Fields.Keys);
    }

    [Fact]
    public void 按人模板但无赡养人行_退回单part()
    {
        var parts = SupporterPartExpander.Expand(BySupporterConfig, BaseFields(), []);

        Assert.Single(parts);
        Assert.Null(parts[0].NameSuffix);
    }

    [Fact]
    public void 按人模板_姓名缺失时后缀为空()
    {
        var rows = new List<Dictionary<string, string>>
        {
            new(StringComparer.Ordinal) { [FieldKeys.SUPPORTER_INCOME_SOURCE] = "工资性收入" },
        };

        var parts = SupporterPartExpander.Expand(BySupporterConfig, BaseFields(), rows);

        Assert.Single(parts);
        Assert.Null(parts[0].NameSuffix);
        Assert.Equal("工资性收入", parts[0].Fields[FieldKeys.SUPPORTER_INCOME_SOURCE]);
    }
}
