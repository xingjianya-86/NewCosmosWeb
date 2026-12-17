using NewCosmos.Services.Utilities;

namespace NewCosmos.Agent.Tests.Office;

/// <summary>
/// 活动打印机切换规划单测：覆盖中文/英文 Excel ActivePrinter 格式、默认打印机已是目标时跳过、
/// 前缀相似的打印机名不被误判、端口归一与候选顺序。
/// </summary>
public sealed class ActivePrinterPlannerTests
{
    private const string Canon = "Canon G4010 series";
    private const string CanonFax = "Canon G4010 series FAX";
    private const string CanonPort = "WSD-d4f900f7-b3ae-467e-94db-8549c5fb6bb5";
    private const string PdfPrinter = "Microsoft Print to PDF";
    private const string PdfPort = "PORTPROMPT:";

    [Fact]
    public void Build_ChineseExcelAlreadyOnTarget_SkipsActivation()
    {
        // 现场案例：中文 Excel 的 ActivePrinter 是「打印机名 在 端口:」，默认打印机就是目标。
        var active = $"{Canon} 在 {CanonPort}:";

        var plan = ActivePrinterPlanner.Build(Canon, CanonPort, active, Canon, CanonPort);

        Assert.True(plan.AlreadyActive);
        Assert.Equal("在", plan.Connector);
        Assert.Empty(plan.Candidates);
    }

    [Fact]
    public void ExtractConnector_ChineseExcel_ReturnsLocalizedConnector()
    {
        var active = $"{Canon} 在 {CanonPort}:";

        var connector = ActivePrinterPlanner.ExtractConnector(active, Canon, CanonPort);

        Assert.Equal("在", connector);
    }

    [Fact]
    public void ExtractConnector_EnglishExcel_ReturnsOn()
    {
        var active = $"{PdfPrinter} on {PdfPort}";

        var connector = ActivePrinterPlanner.ExtractConnector(active, PdfPrinter, PdfPort);

        Assert.Equal("on", connector);
    }

    [Fact]
    public void ExtractConnector_PortUnknown_FallsBackToLastTokenSplit()
    {
        var active = $"{PdfPrinter} on Ne01:";

        var connector = ActivePrinterPlanner.ExtractConnector(active, PdfPrinter, currentPrinterPort: null);

        Assert.Equal("on", connector);
    }

    [Fact]
    public void ExtractConnector_MismatchedCurrentPrinter_ReturnsNull()
    {
        var active = $"{PdfPrinter} on {PdfPort}";

        var connector = ActivePrinterPlanner.ExtractConnector(active, Canon, CanonPort);

        Assert.Null(connector);
    }

    [Fact]
    public void Build_ChineseExcelSwitchesToOtherPrinter_UsesLocalizedConnectorFirst()
    {
        // 池化 Excel 上次打在 Canon（中文格式），本次要切到 PDF 打印机。
        var active = $"{Canon} 在 {CanonPort}:";

        var plan = ActivePrinterPlanner.Build(PdfPrinter, "PORTPROMPT", active, Canon, CanonPort);

        Assert.False(plan.AlreadyActive);
        Assert.Equal("在", plan.Connector);
        Assert.Equal(
            new[]
            {
                $"{PdfPrinter} 在 {PdfPort}",
                $"{PdfPrinter} on {PdfPort}",
                PdfPrinter
            },
            plan.Candidates);
    }

    [Fact]
    public void Build_ActivePrinterUnknown_TriesEnglishOnThenPlainName()
    {
        var plan = ActivePrinterPlanner.Build(Canon, CanonPort, activePrinter: null, currentPrinterName: null, currentPrinterPort: null);

        Assert.False(plan.AlreadyActive);
        Assert.Null(plan.Connector);
        Assert.Equal(
            new[]
            {
                $"{Canon} on {CanonPort}:",
                Canon
            },
            plan.Candidates);
    }

    [Fact]
    public void Build_PrefixSimilarPrinterName_IsNotTreatedAsAlreadyActive()
    {
        // 目标 "Canon G4010 series"，当前是 "Canon G4010 series FAX 在 WSD-xxx:"：不能误判为已指向目标。
        var active = $"{CanonFax} 在 {CanonPort}:";

        var plan = ActivePrinterPlanner.Build(Canon, CanonPort, active, CanonFax, CanonPort);

        Assert.False(plan.AlreadyActive);
        Assert.Equal("在", plan.Connector);
        Assert.Equal($"{Canon} 在 {CanonPort}:", plan.Candidates[0]);
    }

    [Fact]
    public void Build_ActivePrinterIsPlainTargetName_SkipsActivation()
    {
        var plan = ActivePrinterPlanner.Build(Canon, CanonPort, Canon, currentPrinterName: null, currentPrinterPort: null);

        Assert.True(plan.AlreadyActive);
        Assert.Empty(plan.Candidates);
    }

    [Fact]
    public void Build_TargetPortMissing_OnlyTriesPlainTargetName()
    {
        var active = $"{PdfPrinter} on {PdfPort}";

        var plan = ActivePrinterPlanner.Build(Canon, targetPort: null, active, PdfPrinter, PdfPort);

        Assert.False(plan.AlreadyActive);
        Assert.Equal("on", plan.Connector);
        Assert.Equal(new[] { Canon }, plan.Candidates);
    }

    [Theory]
    [InlineData("PORTPROMPT", "PORTPROMPT:")]
    [InlineData("PORTPROMPT:", "PORTPROMPT:")]
    [InlineData("  WSD-abc  ", "WSD-abc:")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizePort_AppendsTrailingColon(string? input, string? expected)
    {
        Assert.Equal(expected, ActivePrinterPlanner.NormalizePort(input));
    }

    [Fact]
    public void Build_EmptyTarget_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            ActivePrinterPlanner.Build("  ", CanonPort, activePrinter: null, null, null));
    }
}
