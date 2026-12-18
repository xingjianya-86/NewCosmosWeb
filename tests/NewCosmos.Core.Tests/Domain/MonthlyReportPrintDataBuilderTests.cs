using NewCosmos.Constants;
using NewCosmos.Services.Domain.Reporting;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>月报打印装配纯函数：标题、中文日期转换、会议记录字段与多余成员段落删除列表。</summary>
public class MonthlyReportPrintDataBuilderTests
{
    [Theory]
    [InlineData(null, 2026, 1, "林口县城乡社会救助自然减员月报表（2026年1月）")]
    [InlineData("", 2026, 1, "林口县城乡社会救助自然减员月报表（2026年1月）")]
    [InlineData(MonthlyReportCategoryConstants.Subsistence, 2026, 12, "林口县城乡低保自然减员月报表（2026年12月）")]
    [InlineData(MonthlyReportCategoryConstants.LowIncomeEdge, 2027, 1, "林口县城乡低保边缘家庭自然减员月报表（2027年1月）")]
    [InlineData(MonthlyReportCategoryConstants.Destitute, 2026, 11, "林口县城乡特困自然减员月报表（2026年11月）")]
    [InlineData(MonthlyReportCategoryConstants.RigidExpenditure, 2026, 11, "林口县城乡刚性支出困难家庭自然减员月报表（2026年11月）")]
    public void NaturalReductionTitle_MatchesLegacy(string? category, int year, int month, string expected)
    {
        Assert.Equal(expected, MonthlyReportPrintDataBuilder.BuildNaturalReductionTitle(category, year, month));
    }

    [Theory]
    [InlineData(true, 2026, 12, "林口县农保自然减员月报表（2026年12月）")]
    [InlineData(false, 2026, 12, "林口县城保自然减员月报表（2026年12月）")]
    public void NaturalReductionSplitTitle_MatchesCityRural(bool isRural, int year, int month, string expected)
    {
        Assert.Equal(expected, MonthlyReportPrintDataBuilder.BuildNaturalReductionSplitTitle(isRural, year, month));
    }

    [Theory]
    [InlineData("2000年1月2日", "2000-01-02")]
    [InlineData("1998年12月31日", "1998-12-31")]
    [InlineData("2001-02-03", "2001-02-03")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ChineseDateToIso_MatchesLegacyFallback(string? input, string expected)
    {
        Assert.Equal(expected, MonthlyReportPrintDataBuilder.ConvertChineseDateToIso(input));
    }

    [Fact]
    public void MeetingFields_JoinAttendeesAndDefaultResolutionNames()
    {
        var meeting = new MonthlyMeeting
        {
            MeetingTime = "2026年11月7日 星期六",
            Host = "张三",
            Recorder = "李四",
            Attendees = "甲\r\n乙\n\n丙",
            Absentees = "丁\n戊",
            ApplyCategory = "最低生活保障",
            MemberInfo = "柳树镇某村村民 王五 家庭情况说明：因病",
            MemberNames = "",
        };

        var fields = MonthlyReportPrintDataBuilder.BuildMeetingFields(meeting, ["行1", "行2"]);

        Assert.Equal("甲、乙、丙", fields[FieldKeys.ATTENDEES]);
        Assert.Equal("丁、戊", fields[FieldKeys.ABSENTEES]);
        Assert.Equal("2", fields[FieldKeys.MEMBER_COUNT]);
        Assert.Equal("无", fields[FieldKeys.RESOLUTION_NAMES]);
        Assert.Equal(meeting.MemberInfo, fields[FieldKeys.NEW_MEMBER_INFO]);
    }

    [Fact]
    public void RemoveParagraphPlaceholders_KeepsFirstNMemberLines()
    {
        var none = MonthlyReportPrintDataBuilder.BuildMeetingRemoveParagraphPlaceholders(0);
        Assert.Equal(30, none.Count);
        Assert.Equal("{新增成员信息1}", none[0]);
        Assert.Equal("{新增成员信息30}", none[^1]);

        var two = MonthlyReportPrintDataBuilder.BuildMeetingRemoveParagraphPlaceholders(2);
        Assert.Equal(28, two.Count);
        Assert.Equal("{新增成员信息3}", two[0]);

        Assert.Empty(MonthlyReportPrintDataBuilder.BuildMeetingRemoveParagraphPlaceholders(30));
        Assert.Empty(MonthlyReportPrintDataBuilder.BuildMeetingRemoveParagraphPlaceholders(35));
    }
}
