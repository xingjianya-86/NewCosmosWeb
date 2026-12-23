using NewCosmos.Constants;
using NewCosmos.Services.Domain.ChangeManagement;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 导入库行 → 当前库已有档案匹配：同人跨导入库命中时按状态优先级择优，
/// 防止已停保/在享对象在「在享对象」里继续显示为待建档。
/// </summary>
public class ImportedArchiveMatchResolverTests
{
    [Theory]
    [InlineData(" 23102519900101491x ", "23102519900101491X")]
    [InlineData("23102519900101491X", "23102519900101491X")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void 身份证匹配键_去空格并统一末位大写(string? raw, string expected)
    {
        Assert.Equal(expected, ImportedArchiveMatchResolver.NormalizeIdCardKey(raw));
    }

    [Fact]
    public void 一人多条档案_在享优先于已停保与草稿()
    {
        var older = DateTime.Today.AddDays(-30);
        var newer = DateTime.Today;

        var best = ImportedArchiveMatchResolver.PickBest(
        [
            new ImportedArchiveMatch(1, ApplicationStatusCodes.STOPPED, newer, true),
            new ImportedArchiveMatch(2, ApplicationStatusCodes.APPROVED, older, false),
            new ImportedArchiveMatch(3, ApplicationStatusCodes.DRAFT, newer, false),
        ]);

        Assert.NotNull(best);
        Assert.Equal(2, best!.ApplicationId);
        Assert.Equal(ApplicationStatusCodes.APPROVED, best.Status);
    }

    [Fact]
    public void 已停保与草稿并存_草稿优先()
    {
        var best = ImportedArchiveMatchResolver.PickBest(
        [
            new ImportedArchiveMatch(10, ApplicationStatusCodes.STOPPED, DateTime.Today, true),
            new ImportedArchiveMatch(11, ApplicationStatusCodes.DRAFT, DateTime.Today.AddDays(-1), false),
        ]);

        Assert.Equal(11, best!.ApplicationId);
    }

    [Fact]
    public void 只有已停保档案_仍命中原档案()
    {
        var best = ImportedArchiveMatchResolver.PickBest(
        [
            new ImportedArchiveMatch(21, ApplicationStatusCodes.STOPPED, DateTime.Today.AddDays(-1), false),
            new ImportedArchiveMatch(20, ApplicationStatusCodes.REFUSED, DateTime.Today, false),
        ]);

        Assert.Equal(21, best!.ApplicationId);
        Assert.Equal(ApplicationStatusCodes.STOPPED, best.Status);
    }

    [Fact]
    public void 同级状态_取最近更新再取较大ID()
    {
        var best = ImportedArchiveMatchResolver.PickBest(
        [
            new ImportedArchiveMatch(30, ApplicationStatusCodes.APPROVED, DateTime.Today.AddDays(-2), false),
            new ImportedArchiveMatch(31, ApplicationStatusCodes.APPROVED, DateTime.Today, false),
            new ImportedArchiveMatch(32, ApplicationStatusCodes.APPROVED, DateTime.Today, false),
        ]);

        Assert.Equal(32, best!.ApplicationId);
    }

    [Fact]
    public void 无候选_返回空()
    {
        Assert.Null(ImportedArchiveMatchResolver.PickBest([]));
        Assert.Null(ImportedArchiveMatchResolver.PickBest(null));
    }
}
