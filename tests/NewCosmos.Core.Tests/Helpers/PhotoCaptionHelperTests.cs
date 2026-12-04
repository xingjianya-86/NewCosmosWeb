using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 照片打印纸面抬头（PC Word 排版与 Agent PrintDocument 共用）：
/// 文案固定为 姓名 ｜ 身份证号 ｜ 照片类别，空字段省略，三者全空返回空串。
/// </summary>
public class PhotoCaptionHelperTests
{
    [Fact]
    public void Build_AllFields_JoinsWithFullWidthSeparator()
    {
        var caption = PhotoCaptionHelper.Build("张三", "123456789012345678", "身份证");

        Assert.Equal("姓名：张三 ｜ 身份证号：123456789012345678 ｜ 照片类别：身份证", caption);
    }

    [Theory]
    [InlineData(null, "123456789012345678", "身份证")]
    [InlineData("张三", null, "身份证")]
    [InlineData("张三", "123456789012345678", null)]
    public void Build_MissingField_OmitsSegment(string? name, string? idCard, string? category)
    {
        var caption = PhotoCaptionHelper.Build(name, idCard, category);

        Assert.DoesNotContain("｜  ｜", caption);
        Assert.Equal(2, caption.Split(" ｜ ").Length);
    }

    [Fact]
    public void Build_AllEmpty_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, PhotoCaptionHelper.Build(null, "  ", ""));
    }

    [Fact]
    public void Build_TrimsValues()
    {
        var caption = PhotoCaptionHelper.Build(" 张三 ", " 123456789012345678 ", " 身份证 ");

        Assert.Equal("姓名：张三 ｜ 身份证号：123456789012345678 ｜ 照片类别：身份证", caption);
    }
}
