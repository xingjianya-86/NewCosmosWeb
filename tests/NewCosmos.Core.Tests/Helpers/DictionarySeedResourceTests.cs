using System.Reflection;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 字典种子资源守卫：DictionaryService.InitializeFromSeedAsync 按固定逻辑名读嵌入资源，
/// 缺资源时 seed 端点只会报"资源文件未找到"（不会有人发现是 csproj 少了 Include）。
/// 词表权威与桌面端 NewCosmosCode\Resources\Seed\sys_dictionary 逐字节一致，改一边必须同步另一边。
/// </summary>
public class DictionarySeedResourceTests
{
    private const string CategoriesIndex = "NewCosmos.Resources.Seed.sys_dictionary.categories._index.yaml";
    private const string IncomeSourceItems = "NewCosmos.Resources.Seed.sys_dictionary.items.income_source.yaml";

    private static string[] ManifestNames()
        => Assembly.GetAssembly(typeof(DictValueMapper))!.GetManifestResourceNames();

    [Fact]
    public void 字典种子_分类索引与收入来源项均已嵌入()
    {
        var names = ManifestNames();
        Assert.Contains(CategoriesIndex, names);
        Assert.Contains(IncomeSourceItems, names);
    }

    [Fact]
    public void 字典种子_收入来源词表与表单选项同源()
    {
        var assembly = Assembly.GetAssembly(typeof(DictValueMapper))!;
        using var stream = assembly.GetManifestResourceStream(IncomeSourceItems);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        var yaml = reader.ReadToEnd();

        // 与 web options.ts 的 INCOME_SOURCE_OPTIONS 一一对应（value=item_key）。
        foreach (var key in new[]
                 {
                     "SalaryIncome", "BusinessIncome", "PropertyIncome",
                     "TransferIncome", "OtherIncome",
                 })
        {
            Assert.Contains(key, yaml, StringComparison.Ordinal);
        }

        // 分类 ID=31（nc_dict_categories 权威 id，撞号会让 seed 中止）
        Assert.Contains("IncomeSources", yaml, StringComparison.Ordinal);
    }

    [Fact]
    public void 字典种子_分类索引含收入来源分类()
    {
        var assembly = Assembly.GetAssembly(typeof(DictValueMapper))!;
        using var stream = assembly.GetManifestResourceStream(CategoriesIndex);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        var yaml = reader.ReadToEnd();

        Assert.Contains("category: \"IncomeSources\"", yaml, StringComparison.Ordinal);
    }
}
