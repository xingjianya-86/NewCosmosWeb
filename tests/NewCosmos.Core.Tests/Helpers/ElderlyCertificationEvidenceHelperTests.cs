using NewCosmos.Helpers;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 认证凭证按人 SHA 比对：相同不处理（保留原批次），不同才替换。
/// </summary>
public class ElderlyCertificationEvidenceHelperTests
{
    [Theory]
    [InlineData("ABCDEF0123", "ABCDEF0123", true)]
    [InlineData("abcdef0123", "ABCDEF0123", true)]
    [InlineData("  ABCDEF0123  ", "ABCDEF0123", true)]
    [InlineData("ABCDEF0123", "ABCDEF0124", false)]
    [InlineData(null, "ABCDEF0123", false)]
    [InlineData("", "ABCDEF0123", false)]
    [InlineData("   ", "ABCDEF0123", false)]
    [InlineData("ABCDEF0123", null, false)]
    [InlineData("ABCDEF0123", "", false)]
    public void IsSameSha_按人比对(string? existing, string? incoming, bool expected)
    {
        Assert.Equal(expected, ElderlyCertificationEvidenceHelper.IsSameSha(existing, incoming));
    }
}
