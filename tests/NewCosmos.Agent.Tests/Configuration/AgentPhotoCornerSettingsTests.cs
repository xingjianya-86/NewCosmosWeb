using System.Text.Json;
using NewCosmos.Agent.Configuration;
using NewCosmos.Constants;
using Xunit;

namespace NewCosmos.Agent.Tests.Configuration;

/// <summary>
/// agent.json 的 photoCorner 段绑定：camelCase 键必须与 PhotoCornerOptions 对上，
/// 老配置文件缺段时由 AgentSettings 默认值兜底。
/// </summary>
public class AgentPhotoCornerSettingsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    [Fact]
    public void Json_BindsPhotoCornerSection()
    {
        const string json = """
{
  "photoCorner": {
    "corner": "BottomRight",
    "widthMm": 35,
    "heightMm": 49,
    "marginXMm": 12,
    "marginYMm": 8,
    "fitMode": "contain"
  }
}
""";

        var settings = JsonSerializer.Deserialize<AgentSettings>(json, JsonOptions);

        Assert.NotNull(settings);
        Assert.Equal(PhotoCornerConstants.BottomRight, settings!.PhotoCorner.Corner);
        Assert.Equal(35f, settings.PhotoCorner.WidthMm);
        Assert.Equal(49f, settings.PhotoCorner.HeightMm);
        Assert.Equal(12f, settings.PhotoCorner.MarginXMm);
        Assert.Equal(8f, settings.PhotoCorner.MarginYMm);
        Assert.Equal(PhotoCornerConstants.FitContain, settings.PhotoCorner.FitMode);
        Assert.False(settings.PhotoCorner.IsCover);
    }

    [Fact]
    public void Json_MissingSection_UsesDefaults()
    {
        var settings = JsonSerializer.Deserialize<AgentSettings>("{}", JsonOptions);

        Assert.NotNull(settings);
        Assert.Equal(PhotoCornerConstants.DefaultCorner, settings!.PhotoCorner.Corner);
        Assert.Equal(PhotoCornerConstants.DefaultWidthMm, settings.PhotoCorner.WidthMm);
        Assert.Equal(PhotoCornerConstants.FitCover, settings.PhotoCorner.FitMode);
    }
}
