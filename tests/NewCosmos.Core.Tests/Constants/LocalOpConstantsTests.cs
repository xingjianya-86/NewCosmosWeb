using NewCosmos.Constants;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 本机操作（LocalOp）op 白名单：服务端入队 400 校验与 Agent 执行器分发共用同一份 Core 常量。
/// </summary>
public class LocalOpConstantsTests
{
    [Fact]
    public void KnownOps_ContainsOnlyFontOps()
    {
        // 与 Agent README §12.4 的 op 清单一一对应；ZeroTier 客户端管理已独立为 ZTManager。
        Assert.Equal(2, LocalOpConstants.KnownOps.Count);
        Assert.Contains(LocalOpConstants.OpFontCheck, LocalOpConstants.KnownOps);
        Assert.Contains(LocalOpConstants.OpFontInstall, LocalOpConstants.KnownOps);
    }

    [Theory]
    [InlineData("font.check")]
    [InlineData("font.install")]
    public void IsKnownOp_KnownOps_ReturnsTrue(string op)
    {
        Assert.True(LocalOpConstants.IsKnownOp(op));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("font.unknown")]
    [InlineData("FONT.CHECK")]
    [InlineData("font.check ")]
    [InlineData("zerotier.status")]
    [InlineData("zerotier.install")]
    [InlineData("zerotier.join")]
    [InlineData("zerotier.leave")]
    public void IsKnownOp_UnknownOrMalformed_ReturnsFalse(string? op)
    {
        Assert.False(LocalOpConstants.IsKnownOp(op));
    }
}
