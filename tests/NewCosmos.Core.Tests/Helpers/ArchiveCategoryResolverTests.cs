using NewCosmos.Constants;
using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 档案模板分类解析 + 模板 241 数据回归锁（2026-11-28 修复：新增档混入《档案_变更告知书》）。
/// <para>
/// 根因：模板 241 的 categories 挂了「新增」，而补全/正常新增档的分类集 = [classification, 新增]，
/// 模板查询是 <c>categories && $1</c>（任一命中即入选）→ 新增档把变动文书打出来了。
/// 迁移 010 已从生产库移除「新增」；本文件把「三条合法路径仍通、新增档不再命中」锁死。
/// </para>
/// </summary>
public class ArchiveCategoryResolverTests
{
    /// <summary>
    /// 模板 241《档案_变更告知书》修复后的 categories（生产库 nc_biz_templates.id=241，
    /// 迁移 010 已移除「新增」操作位）。**数据回归锁**：谁把「新增」挂回去，相交断言立刻红。
    /// </summary>
    private static readonly string[] ChangeNoticeTemplateCategories =
    [
        "RuralIncomeExceeded", "UrbanIncomeExceeded", "IneligibleWithLabor",
        "Ineligible", "IneligibleOther", "档案_变更告知书"
    ];

    [Fact]
    public void 新增档分类集_不得与变更告知书模板相交()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralSubsistence);

        Assert.Empty(categories.Intersect(ChangeNoticeTemplateCategories));
    }

    [Fact]
    public void 新增档分类集_仍保留新增操作位()
        => Assert.Contains(
            "新增",
            ArchiveCategoryResolver.GetRecordCategories(
                "FamilyApplication", ClassificationConstants.RuralSubsistence));

    [Fact]
    public void 停保档_不加新增位且靠停保码命中告知书()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.Ineligible);

        Assert.DoesNotContain("新增", categories);
        // 命中路径：停保码直接落在模板 241 的 categories 上
        Assert.Contains(ClassificationConstants.Ineligible, categories);
        Assert.Contains(ClassificationConstants.Ineligible, ChangeNoticeTemplateCategories);
    }

    [Fact]
    public void 变动流程_靠操作位与变动分类集命中告知书()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralSubsistence, "人员变更");

        Assert.Contains(ClassificationConstants.RuralSubsistence, categories);
        Assert.Contains("人员变更", categories);
        // 变动分类集并入后，模板 241 的「档案_变更告知书」叶子可命中
        Assert.Contains("档案_变更告知书", categories);
        Assert.Contains("档案_变更告知书", ChangeNoticeTemplateCategories);
    }

    /// <summary>三条路径互不重叠地各自命中：新增档靠分类+新增，停保靠停保码，变动靠叶子分类。</summary>
    [Fact]
    public void 三条路径各自命中_互不串味()
    {
        var newCats = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralSubsistence);
        var stopCats = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.Ineligible);
        var changeCats = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralSubsistence, "人员变更");

        Assert.Empty(newCats.Intersect(ChangeNoticeTemplateCategories));
        Assert.Contains(ClassificationConstants.Ineligible, stopCats.Intersect(ChangeNoticeTemplateCategories));
        Assert.Contains("档案_变更告知书", changeCats.Intersect(ChangeNoticeTemplateCategories));
    }

    /// <summary>
    /// 停保特困档案（如单人户户主死亡整户停止，status=Stopped、classification_result 仍为特困码）
    /// 的补打/档案输出模板分类集必须命中《特困供养人员取消备案表》模板（仅挂唯一叶子 +「停止」）。
    /// </summary>
    [Theory]
    [InlineData(ClassificationConstants.RuralDestituteScattered)]
    [InlineData(ClassificationConstants.UrbanDestituteScattered)]
    [InlineData(ClassificationConstants.RuralDestituteCentralized)]
    [InlineData(ClassificationConstants.UrbanDestituteCentralized)]
    public void 停保特困档案_补挂取消备案表唯一叶子(string classification)
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", classification, null, ApplicationStatusCodes.STOPPED);

        Assert.Contains(ArchiveCategoryResolver.DestituteCancelFilingCategory, categories);
        Assert.NotEmpty(categories.Intersect(ArchiveCategoryResolver.DestituteCancelFilingCategories));
    }

    [Fact]
    public void 在享特困档案_不挂取消备案表()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralDestituteScattered, null, ApplicationStatusCodes.APPROVED);

        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, categories);
        Assert.Empty(categories.Intersect(ArchiveCategoryResolver.DestituteCancelFilingCategories));
    }

    [Fact]
    public void 停保非特困档案_不挂取消备案表()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralSubsistence, null, ApplicationStatusCodes.STOPPED);

        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, categories);
    }

    [Fact]
    public void 变动流程_不混入取消备案表()
    {
        var categories = ArchiveCategoryResolver.GetRecordCategories(
            "FamilyApplication", ClassificationConstants.RuralDestituteScattered, "人员变更", ApplicationStatusCodes.STOPPED);

        Assert.DoesNotContain(ArchiveCategoryResolver.DestituteCancelFilingCategory, categories);
    }

    [Fact]
    public void 补打批量模板库_纳入取消备案表唯一叶子()
    {
        var scope = ArchiveCategoryResolver.GetReprintDomainCategories("FamilyApplication");

        Assert.NotNull(scope);
        Assert.Contains(ArchiveCategoryResolver.DestituteCancelFilingCategory, scope!);
    }
}
