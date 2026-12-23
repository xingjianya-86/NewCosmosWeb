using System.Globalization;
using NewCosmos.Constants;
using NewCosmos.Models.Enums;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.Utilities;

namespace NewCosmos.Services.Domain.Reporting;

/// <summary>
/// 救助月报表单打印/预览/保存的数据装配（Core 唯一口径）。
/// <para>
/// 逐字对齐旧版桌面端 <c>PrintService.BuildMonthlyFormDataAsync</c>：字段 KEY、标题文案、
/// 城乡分页、临时救助四段分页、分类施保逐户、会议记录多余成员段落删除列表等全部保持同口径。
/// Server 只负责校验请求、解析默认打印机并入队；渲染/打印由 PC Agent 完成。
/// </para>
/// </summary>
public interface IMonthlyReportPrintDataBuilder
{
    /// <summary>支持的表单键（与 Web 月报页 formDefinitions 完全一致）。</summary>
    IReadOnlyList<string> SupportedFormKeys { get; }

    /// <summary>
    /// 按勾选的表单键组装逐页打印 part（无数据表单自动跳过并记入 Skipped）。
    /// </summary>
    Task<Result<MonthlyReportPrintBuildResult>> BuildAsync(
        int year,
        int month,
        IReadOnlyList<string> formKeys,
        string town,
        int? organizationId,
        CancellationToken ct = default);
}

/// <summary>月报表单输出模式（与 PC Agent 批量任务契约一致）。</summary>
public static class MonthlyReportPrintModes
{
    public const string Preview = "preview";
    public const string Print = "print";
    public const string Save = "save";
    public const string OpenFolder = "open-folder";

    public static readonly string[] All = [Preview, Print, Save, OpenFolder];
}

/// <summary>月报单页打印产物（= 一个 batch part）。</summary>
public sealed class MonthlyReportPrintPart
{
    public long TemplateId { get; set; }
    public string TemplateName { get; set; } = string.Empty;
    public string FileType { get; set; } = "xlsx";
    public string FormKey { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.Ordinal);
    public List<Dictionary<string, string>> TableRows { get; set; } = new();
    public List<string>? RemoveParagraphPlaceholders { get; set; }
}

/// <summary>被跳过的无数据表单。</summary>
public sealed record MonthlyReportPrintSkippedForm(string FormKey, string Reason);

/// <summary>月报打印装配结果。</summary>
public sealed class MonthlyReportPrintBuildResult
{
    public List<MonthlyReportPrintPart> Parts { get; } = new();
    public List<MonthlyReportPrintSkippedForm> Skipped { get; } = new();
}

public sealed class MonthlyReportPrintDataBuilder(
    IDatabaseService database,
    IMonthlyReportService monthlyReportService,
    IBusinessTimelineService timelineService,
    ILoggerService logger) : IMonthlyReportPrintDataBuilder
{
    private const string TemplateCategory = "月报表";
    private const string NoDataReason = "月报表表单无数据";

    private static readonly string[] SupportedKeys =
    [
        .. MonthlyReportCategoryConstants.SplitCategories.Select(c => $"新增救助明细_{c}"),
        .. MonthlyReportCategoryConstants.FormKeySuffixes.Select(c => $"停保汇总表_{c}"),
        $"保障金增发表_{MonthlyReportCategoryConstants.Subsistence}",
        $"保障金减发表_{MonthlyReportCategoryConstants.Subsistence}",
        "施保金减发",
        "分类施保增加",
        "自然减员表",
        .. MonthlyReportCategoryConstants.SplitCategories.Select(c => $"自然减员表_{c}"),
        "临时救助新增汇总表",
        "档案_退出对象兜底情况纠治表",
        .. MonthlyReportCategoryConstants.SplitCategories.Select(c => $"档案_退出对象兜底情况纠治表_{c}"),
        "会议记录",
    ];

    public IReadOnlyList<string> SupportedFormKeys => SupportedKeys;

    public async Task<Result<MonthlyReportPrintBuildResult>> BuildAsync(
        int year,
        int month,
        IReadOnlyList<string> formKeys,
        string town,
        int? organizationId,
        CancellationToken ct = default)
    {
        var townSafe = NormalizeTown(town);
        var supported = SupportedKeys.ToHashSet(StringComparer.Ordinal);
        var keys = (formKeys ?? [])
            .Select(key => key?.Trim() ?? string.Empty)
            .Where(key => key.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (keys.Count == 0)
        {
            return Result.Failure<MonthlyReportPrintBuildResult>(
                ErrorCodes.VALIDATION_FAILED, "请至少选择一个报表表单");
        }

        var unknown = keys.Where(key => !supported.Contains(key)).ToList();
        if (unknown.Count > 0)
        {
            return Result.Failure<MonthlyReportPrintBuildResult>(
                ErrorCodes.VALIDATION_FAILED, $"未知报表表单：{string.Join("、", unknown)}");
        }

        try
        {
            var context = await CreateContextAsync(year, month, townSafe, organizationId, ct);
            var result = new MonthlyReportPrintBuildResult();
            var templateCache = new Dictionary<string, TemplateRow?>(StringComparer.OrdinalIgnoreCase);

            foreach (var formKey in keys)
            {
                var (baseForm, category) = MonthlyReportCategoryConstants.SplitFormKey(formKey);
                var pagesResult = await BuildFormPagesAsync(context, baseForm, category, ct);
                if (pagesResult.IsFailure)
                {
                    return Result.Failure<MonthlyReportPrintBuildResult>(
                        pagesResult.ErrorCode!, pagesResult.Message!);
                }

                var pages = pagesResult.Value.Pages;
                if (pages.Count == 0)
                {
                    result.Skipped.Add(new MonthlyReportPrintSkippedForm(formKey, NoDataReason));
                    continue;
                }

                var templateName = ResolveTemplateName(baseForm, category);
                var templateResult = await ResolveTemplateAsync(templateName, templateCache, ct);
                if (templateResult.IsFailure)
                {
                    return Result.Failure<MonthlyReportPrintBuildResult>(
                        templateResult.ErrorCode!, templateResult.Message!);
                }
                var template = templateResult.Value!;

                var extension = ResolveExtension(baseForm, template.FileType);
                foreach (var page in pages)
                {
                    result.Parts.Add(new MonthlyReportPrintPart
                    {
                        TemplateId = template.Id,
                        TemplateName = template.Name,
                        FileType = template.FileType,
                        FormKey = formKey,
                        FileName = $"{year:D4}{month:D2}_{formKey}{page.TitleSuffix}{extension}",
                        Fields = page.Fields,
                        TableRows = page.Rows,
                        RemoveParagraphPlaceholders = page.RemoveParagraphPlaceholders.Count > 0
                            ? page.RemoveParagraphPlaceholders
                            : null,
                    });
                }
            }

            if (result.Parts.Count == 0)
            {
                var message = keys.Count == 1 && result.Skipped.Count == 1
                    ? result.Skipped[0].Reason
                    : $"所选表单本周期均无数据：{string.Join("、", result.Skipped.Select(s => s.FormKey))}";
                return Result.Failure<MonthlyReportPrintBuildResult>(ErrorCodes.NOT_FOUND, message);
            }

            return Result.Success(result);
        }
        catch (Exception ex)
        {
            logger.Error($"月报打印数据装配异常: Year={year}, Month={month}, {ex.Message}");
            return Result.Failure<MonthlyReportPrintBuildResult>(
                ErrorCodes.DOCUMENT_GENERATION_FAILED, $"月报打印数据装配失败: {ex.Message}");
        }
    }

    // ───────────────────────────── 上下文 ─────────────────────────────

    private async Task<PrintContext> CreateContextAsync(
        int year, int month, string town, int? organizationId, CancellationToken ct)
    {
        var fillUnit = await ResolveReportUnitAsync(organizationId, town, ct);
        var timeline = await timelineService.CalculateTimelineAsync(year, month, TimelineType.BusinessProcess);
        var fillDate = timeline.CycleEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // 标题月份 = 周期结束日的次月（B 线周期上月~本月，报表标注次月业务；跨年处理）
        var titleYear = month == 12 ? year + 1 : year;
        var titleMonth = month == 12 ? 1 : month + 1;

        return new PrintContext(year, month, town, fillUnit, fillDate, titleYear, titleMonth, organizationId);
    }

    private async Task<Result<MonthlyFormPagesResult>> BuildFormPagesAsync(
        PrintContext ctx, string baseForm, string? category, CancellationToken ct)
    {
        var year = ctx.Year;
        var month = ctx.Month;
        var townSafe = ctx.Town;
        var fillUnit = ctx.FillUnit;
        var fillDate = ctx.FillDate;
        var titleYear = ctx.TitleYear;
        var titleMonth = ctx.TitleMonth;

        var formName = baseForm switch
        {
            "新增救助明细" => "新增救助明细",
            "停保汇总表" => "停保汇总",
            "保障金增发表" => "保障金增发",
            "保障金减发表" => "保障金减发",
            "施保金减发" => "分类施保金减发人员表（最低生活保障）",
            "分类施保增加" => "分类施保金增发人员表（最低生活保障）",
            "自然减员表" => "人员变动_自然减员月报表",
            "档案_退出对象兜底情况纠治表" => "退出对象兜底情况纠治表（批量）",
            "会议记录" => "会议记录",
            _ => "救助业务"
        };
        // 名称已含"月报表"（如人员变动_自然减员月报表）时不再追加后缀
        var reportTit = formName.EndsWith("月报表", StringComparison.Ordinal)
            ? $"{titleYear}年{titleMonth}月{formName}"
            : $"{titleYear}年{titleMonth}月{formName}月报表";

        var pages = new List<MonthlyFormPageData>();

        switch (baseForm)
        {
            case "新增救助明细":
            case "停保汇总表":
            {
                var catTag = string.IsNullOrWhiteSpace(category) ? "" : category;
                var areaTag = string.IsNullOrEmpty(catTag) ? "" : $"（{catTag}）";
                var isEdgeFamilyStopForm = baseForm == "停保汇总表"
                    && string.Equals(category, MonthlyReportCategoryConstants.LowIncomeEdge, StringComparison.Ordinal);
                var isOtherDifficultyStopForm = baseForm == "停保汇总表"
                    && string.Equals(category, MonthlyReportCategoryConstants.OtherDifficulty, StringComparison.Ordinal);
                var isDestituteStopForm = baseForm == "停保汇总表"
                    && string.Equals(category, MonthlyReportCategoryConstants.Destitute, StringComparison.Ordinal);
                var isSubsistenceStopForm = baseForm == "停保汇总表"
                    && string.Equals(catTag, MonthlyReportCategoryConstants.Subsistence, StringComparison.Ordinal);
                // 新增救助明细（最低生活保障）：低保对象按城乡写农保/城保并分页；其他类别新增表保持原农村/城市分页
                var isSubsistenceAddedForm = baseForm == "新增救助明细"
                    && string.Equals(catTag, MonthlyReportCategoryConstants.Subsistence, StringComparison.Ordinal);
                foreach (var rural in new[] { true, false })
                {
                    var titleSuffix = isSubsistenceAddedForm
                        ? (rural ? "_农保" : "_城保")
                        : (rural ? "_农村" : "_城市");
                    var areaName = rural ? "农村" : "城市";
                    var pageAreaTag = isSubsistenceStopForm
                        ? $"（{areaName}最低生活保障）"
                        : isSubsistenceAddedForm
                            ? $"（{(rural ? "农保" : "城保")}）"
                            : areaTag;
                    var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [FieldKeys.REPORT_TITLE] = isEdgeFamilyStopForm
                            ? $"林口县{titleYear}年{titleMonth}月城乡低保边缘家庭停止、减员汇总表"
                            : isOtherDifficultyStopForm
                                ? $"林口县{titleYear}年{titleMonth}月其他困难人员停止、减员汇总表"
                                : isDestituteStopForm
                                    ? $"林口县城乡特困人员停止表（{titleYear}年{titleMonth}月）"
                                    : reportTit + pageAreaTag,
                        ["REPORT_UNIT"] = fillUnit,
                        ["REPORT_DATE"] = fillDate
                    };
                    var rows = new List<Dictionary<string, string>>();

                    if (baseForm == "新增救助明细")
                    {
                        var src = await monthlyReportService.GetAddedRowsAsync(year, month, townSafe, category, ct);
                        if (src.IsFailure)
                        {
                            return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                        }
                        foreach (var r in (src.Value ?? []).Where(x => x.IsRural == rural))
                        {
                            rows.Add(new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["NEW_AUDIT_DATE"] = fillDate,
                                ["NEW_NAME"] = r.Name,
                                ["NEW_ID_CARD"] = r.IdCard,
                                ["NEW_AGE"] = r.Age,
                                ["NEW_GENDER"] = r.Gender,
                                ["NEW_ADDRESS"] = r.Address,
                                ["NEW_FAMILY_SIZE"] = r.FamilySize,
                                ["NEW_CATEGORY"] = r.Classification,
                                ["NEW_MARITAL_STATUS"] = r.MaritalStatus,
                                ["NEW_ANNUAL_INCOME"] = r.AnnualIncome.ToString("F2", CultureInfo.InvariantCulture),
                                ["NEW_RELATION"] = r.Relation,
                                ["NEW_HEALTH"] = r.HealthStatus,
                                ["NEW_BANK_ACCOUNT"] = r.BankAccount
                            });
                        }
                    }
                    else
                    {
                        var src = await monthlyReportService.GetStoppedRowsAsync(year, month, townSafe, category, ct);
                        if (src.IsFailure)
                        {
                            return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                        }
                        foreach (var r in (src.Value ?? []).Where(x => x.IsRural == rural))
                        {
                            rows.Add(new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["HEAD_NAME"] = r.HeadName,
                                ["HEAD_ID_CARD"] = r.HeadIdCard,
                                ["HEAD_FAMILY_SIZE"] = r.FamilySize,
                                ["HEAD_ADDRESS"] = r.Address,
                                ["CATEGORY"] = r.Category,
                                ["CLASSIFICATION"] = r.Classification,
                                ["MONTH_AMOUNT"] = r.MonthAmount,
                                ["STOP_REASON"] = r.StopReason,
                                ["STOP_DATE"] = r.StopDate,
                                ["ENJOY_DATE"] = r.EnjoyDate,
                                ["BIZ_TYPE"] = r.BizType
                            });
                        }
                    }

                    if (rows.Count > 0)
                    {
                        pages.Add(new MonthlyFormPageData { Fields = fields, Rows = rows, TitleSuffix = titleSuffix });
                    }
                }
                break;
            }
            case "保障金增发表":
            {
                var src = await monthlyReportService.GetIncreaseRowsAsync(year, month, townSafe, category, ct);
                if (src.IsFailure)
                {
                    return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                }
                var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [FieldKeys.REPORT_TITLE] = reportTit + (string.IsNullOrWhiteSpace(category) ? "" : $"（{category}）"),
                    ["REPORT_UNIT"] = fillUnit,
                    ["REPORT_DATE"] = fillDate
                };
                var rows = new List<Dictionary<string, string>>();
                foreach (var r in src.Value ?? [])
                {
                    rows.Add(new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["HEAD_NAME"] = r.HeadName,
                        ["HEAD_BIRTH"] = r.HeadBirth,
                        ["HEAD_FAMILY_SIZE"] = r.FamilySize,
                        ["HEAD_ADDRESS"] = r.Address,
                        ["CATEGORY"] = r.Category,
                        ["ENJOY_DATE"] = r.EnjoyDate,
                        ["OLD_AMOUNT"] = r.OldAmount,
                        ["NEW_AMOUNT"] = r.NewAmount,
                        ["NEW_CLASSIFICATION"] = r.Classification,
                        ["INCREASE_AMOUNT"] = r.ChangeAmount,
                        ["INCREASE_REASON"] = r.Reason
                    });
                }
                if (rows.Count > 0)
                {
                    pages.Add(new MonthlyFormPageData { Fields = fields, Rows = rows });
                }
                break;
            }
            case "保障金减发表":
            {
                var src = await monthlyReportService.GetDecreaseRowsAsync(year, month, townSafe, category, ct);
                if (src.IsFailure)
                {
                    return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                }
                var sourceRows = src.Value ?? [];
                // 保障金减发表按城乡分页（农保 → 城保），标题与文件名后缀同步带类别
                foreach (var rural in new[] { true, false })
                {
                    var label = rural ? "农保" : "城保";
                    var rows = sourceRows
                        .Where(r => r.IsRural == rural)
                        .Select(r => new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["HEAD_NAME"] = r.HeadName,
                            ["HEAD_BIRTH"] = r.HeadBirth,
                            ["OLD_FAMILY_SIZE"] = r.OldFamilySize,
                            ["HEAD_ADDRESS"] = r.Address,
                            ["CATEGORY"] = r.Category,
                            ["ENJOY_DATE"] = r.EnjoyDate,
                            ["OLD_AMOUNT"] = r.OldAmount,
                            ["CURRENT_AMOUNT"] = r.NewAmount,
                            ["CURRENT_CLASSIFICATION"] = r.ClassifiedSubsidyAmount.ToString("F2", CultureInfo.InvariantCulture),
                            ["CURRENT_FAMILY_SIZE"] = r.FamilySize,
                            ["DECREASE_PERSON"] = r.DecreasePerson > 0 ? r.DecreasePerson.ToString(CultureInfo.InvariantCulture) : "0",
                            ["DECREASE_MEMBER_REASON"] = r.Reason,
                            ["DECREASE_AMOUNT"] = r.ChangeAmount
                        })
                        .ToList();
                    if (rows.Count == 0)
                    {
                        continue;
                    }
                    var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [FieldKeys.REPORT_TITLE] = reportTit + $"（{label}）",
                        ["REPORT_UNIT"] = fillUnit,
                        ["REPORT_DATE"] = fillDate
                    };
                    pages.Add(new MonthlyFormPageData
                    {
                        Fields = fields,
                        Rows = rows,
                        TitleSuffix = $"_{label}"
                    });
                }
                break;
            }
            case "施保金减发":
            {
                var src = await monthlyReportService.GetShiBaoReductionRowsAsync(year, month, ct);
                if (src.IsFailure)
                {
                    return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                }
                var sourceRows = src.Value ?? [];

                // 按类别分页打印：固定 农保 → 城保 → 其他类别（保持首次出现顺序）
                var categoryOrder = new List<string>();
                if (sourceRows.Any(r => string.Equals(r.Category, "农保", StringComparison.Ordinal)))
                {
                    categoryOrder.Add("农保");
                }
                if (sourceRows.Any(r => string.Equals(r.Category, "城保", StringComparison.Ordinal)))
                {
                    categoryOrder.Add("城保");
                }
                categoryOrder.AddRange(sourceRows
                    .Select(r => r.Category ?? string.Empty)
                    .Where(c => !string.Equals(c, "农保", StringComparison.Ordinal)
                                && !string.Equals(c, "城保", StringComparison.Ordinal))
                    .Distinct(StringComparer.Ordinal));

                foreach (var categoryName in categoryOrder)
                {
                    var rows = sourceRows
                        .Where(r => string.Equals(r.Category ?? string.Empty, categoryName, StringComparison.Ordinal))
                        .Select(r => new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["HEAD_NAME"] = r.HeadName,
                            ["HEAD_ADDRESS"] = r.Address,
                            ["CATEGORY"] = r.Category,
                            ["ENJOY_DATE"] = r.EnjoyDate,
                            ["DECREASE_MEMBER"] = r.MemberName,
                            ["DECREASE_AMOUNT"] = r.DecreaseAmount,
                            ["OLD_AMOUNT"] = r.OriginalAmount,
                            ["NEW_AMOUNT"] = r.CurrentAmount,
                            ["OLD_CLASSIFICATION"] = r.OriginalClassified,
                            ["NEW_CLASSIFICATION"] = r.CurrentClassified,
                            ["DECREASE_REASON"] = r.Reason
                        })
                        .ToList();
                    if (rows.Count == 0)
                    {
                        continue;
                    }

                    var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [FieldKeys.REPORT_TITLE] = $"{titleYear}年{titleMonth}月分类施保金减发人员表（{categoryName}）月报表",
                        ["REPORT_UNIT"] = fillUnit,
                        ["REPORT_DATE"] = fillDate
                    };
                    pages.Add(new MonthlyFormPageData
                    {
                        Fields = fields,
                        Rows = rows,
                        TitleSuffix = $"_{categoryName}"
                    });
                }
                break;
            }
            case "自然减员表":
            {
                var src = await monthlyReportService.GetDeathRowsAsync(year, month, townSafe, category, ct);
                if (src.IsFailure)
                {
                    return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                }
                var sourceRows = src.Value ?? [];
                if (string.Equals(category, MonthlyReportCategoryConstants.Subsistence, StringComparison.Ordinal))
                {
                    // 自然减员月报表（最低生活保障）：按城乡分页（农保 → 城保）
                    foreach (var rural in new[] { true, false })
                    {
                        var label = rural ? "农保" : "城保";
                        var rows = sourceRows
                            .Where(r => r.IsRural == rural)
                            .Select(r => new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["HEAD_NAME"] = r.HeadName,
                                ["HEAD_ID_CARD"] = r.HeadIdCard,
                                ["HEAD_ADDRESS"] = r.Address,
                                ["DECEASED_NAME"] = r.DeceasedName,
                                ["DECEASED_DATE"] = r.IsLateReport ? $"{r.DeceasedDate}（补报）" : r.DeceasedDate,
                                ["ENJOY_DATE"] = r.EnjoyDate
                            })
                            .ToList();
                        if (rows.Count == 0)
                        {
                            continue;
                        }
                        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            [FieldKeys.REPORT_TITLE] = BuildNaturalReductionSplitTitle(rural, titleYear, titleMonth),
                            ["REPORT_UNIT"] = fillUnit,
                            ["REPORT_DATE"] = fillDate
                        };
                        pages.Add(new MonthlyFormPageData
                        {
                            Fields = fields,
                            Rows = rows,
                            TitleSuffix = $"_{label}"
                        });
                    }
                    break;
                }

                var baseFields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [FieldKeys.REPORT_TITLE] = BuildNaturalReductionTitle(category, titleYear, titleMonth),
                    ["REPORT_UNIT"] = fillUnit,
                    ["REPORT_DATE"] = fillDate
                };
                var baseRows = new List<Dictionary<string, string>>();
                foreach (var r in sourceRows)
                {
                    baseRows.Add(new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["HEAD_NAME"] = r.HeadName,
                        ["HEAD_ID_CARD"] = r.HeadIdCard,
                        ["HEAD_ADDRESS"] = r.Address,
                        ["DECEASED_NAME"] = r.DeceasedName,
                        ["DECEASED_DATE"] = r.IsLateReport ? $"{r.DeceasedDate}（补报）" : r.DeceasedDate,
                        ["ENJOY_DATE"] = r.EnjoyDate
                    });
                }
                if (baseRows.Count > 0)
                {
                    pages.Add(new MonthlyFormPageData { Fields = baseFields, Rows = baseRows });
                }
                break;
            }
            case "档案_退出对象兜底情况纠治表":
            {
                var src = await monthlyReportService.GetExitRectificationRowsAsync(year, month, townSafe, category, ct);
                if (src.IsFailure)
                {
                    return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                }
                var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["REPORT_UNIT"] = fillUnit,
                    ["REPORT_DATE"] = fillDate
                };
                var rows = new List<Dictionary<string, string>>();
                var seq = 1;
                foreach (var r in src.Value ?? [])
                {
                    rows.Add(new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["SEQ"] = (seq++).ToString(CultureInfo.InvariantCulture),
                        ["NAME"] = r.Name,
                        ["ID_CARD"] = r.IdCard,
                        ["CATEGORY"] = r.Category,
                        ["FAMILY_SIZE"] = r.FamilySize,
                        ["STOP_MONTH"] = r.StopMonth,
                        ["STOP_REASON"] = r.StopReason,
                        ["GRACE_PERIOD"] = r.GracePeriod,
                        ["INTO_DIBAO"] = r.IntoDibao,
                        ["INTO_TEKU"] = r.IntoTeku,
                        ["INTO_EDGE"] = r.IntoEdge,
                        ["INTO_RIGID"] = r.IntoRigid,
                        ["DIRECT_EXIT"] = r.DirectExit
                    });
                }
                if (rows.Count > 0)
                {
                    pages.Add(new MonthlyFormPageData { Fields = fields, Rows = rows });
                }
                break;
            }
            case "临时救助新增汇总表":
            {
                var src = await monthlyReportService.GetTempReliefSummaryRowsAsync(year, month, townSafe, ct);
                if (src.IsFailure)
                {
                    return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                }

                // 申报月份 = 所选月份本身（临时救助报表时间不顺延次月）
                var reportMonth = $"{year}年{month}月";
                var (countyInsured, countyUninsured, reserveInsured, reserveUninsured) =
                    TempReliefSummaryGrouper.SplitByCategory(src.Value ?? []);
                var segments = new (string Tag, List<MonthlyTempReliefRow> SegmentRows)[]
                {
                    (TempReliefConstants.SegmentTagCountyInsured, countyInsured),
                    (TempReliefConstants.SegmentTagCountyUninsured, countyUninsured),
                    (TempReliefConstants.SegmentTagReserveInsured, reserveInsured),
                    (TempReliefConstants.SegmentTagReserveUninsured, reserveUninsured)
                };

                // 模板表体槽位 1..10：超 10 条拆多页（每段独立分页）
                const int pageCapacity = 10;
                foreach (var (tag, segmentRows) in segments)
                {
                    if (segmentRows.Count == 0) continue;

                    var pageCount = (int)Math.Ceiling(segmentRows.Count / (double)pageCapacity);
                    for (var pageIndex = 0; pageIndex * pageCapacity < segmentRows.Count; pageIndex++)
                    {
                        var pageRows = segmentRows.Skip(pageIndex * pageCapacity).Take(pageCapacity).ToList();
                        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            [FieldKeys.TR_REPORT_MONTH] = $"{reportMonth}（{tag}）",
                            ["REPORT_UNIT"] = fillUnit,
                            ["REPORT_DATE"] = fillDate
                        };
                        var rows = new List<Dictionary<string, string>>();
                        var seq = pageIndex * pageCapacity + 1;
                        foreach (var r in pageRows)
                        {
                            rows.Add(new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                [FieldKeys.TR_SEQ] = (seq++).ToString(CultureInfo.InvariantCulture),
                                [FieldKeys.TR_NAME] = r.Name,
                                [FieldKeys.TR_ID_CARD] = r.IdCard,
                                [FieldKeys.TR_AGE] = r.Age,
                                [FieldKeys.TR_GENDER] = r.Gender,
                                [FieldKeys.TR_FAMILY_SIZE] = r.FamilySize,
                                [FieldKeys.TR_ADDRESS] = r.Address,
                                [FieldKeys.TR_CATEGORY] = r.Category,
                                [FieldKeys.TR_PHONE] = r.Phone,
                                [FieldKeys.TR_AMOUNT] = r.Amount,
                                [FieldKeys.TR_AUDIT_DATE] = r.AuditDate,
                                [FieldKeys.TR_REASON] = r.Reason,
                                [FieldKeys.TR_SELF_PAY] = r.SelfPay,
                                [FieldKeys.TR_BANK_ACCOUNT] = r.BankAccount
                            });
                        }
                        pages.Add(new MonthlyFormPageData
                        {
                            Fields = fields,
                            Rows = rows,
                            TitleSuffix = $"（{tag}）" + (pageCount > 1 ? $"_{pageIndex + 1}" : string.Empty)
                        });
                    }
                }
                break;
            }
            case "会议记录":
            {
                var src = await monthlyReportService.GetMeetingAsync(year, month, townSafe, false, ct);
                if (src.IsFailure)
                {
                    return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                }
                var m = src.Value;
                var lines = (m.MemberInfo ?? string.Empty)
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToList();

                var fields = BuildMeetingFields(m, lines);
                // 多余成员行（模板预留 30 行，仅填实际行数）：整段删除，不留空行
                for (var i = 0; i < lines.Count && i < 30; i++)
                {
                    fields[$"NEW_MEMBER_INFO_{i + 1}"] = lines[i];
                }
                pages.Add(new MonthlyFormPageData
                {
                    Fields = fields,
                    RemoveParagraphPlaceholders = BuildMeetingRemoveParagraphPlaceholders(lines.Count)
                });
                break;
            }
            case "分类施保增加":
            {
                var src = await monthlyReportService.GetClassifiedSubsidyAddRowsAsync(year, month, ct);
                if (src.IsFailure)
                {
                    return Result.Failure<MonthlyFormPagesResult>(src.ErrorCode!, src.Message!);
                }

                // 批复机构（乡镇名/单位名，与档案模板15 OrganizationInfoDto 同源）
                var (orgTown, orgUnit) = await ResolveReportOrganizationAsync(ctx.OrganizationId, ct);

                foreach (var r in src.Value ?? [])
                {
                    var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [FieldKeys.REPORT_TITLE] = reportTit,
                        ["REPORT_UNIT"] = fillUnit,
                        ["REPORT_DATE"] = fillDate,
                        ["OPERATOR_UNIT"] = fillUnit,
                        ["APPLICANT_NAME"] = r.ApplicantName,
                        ["APPLICANT_GENDER"] = r.ApplicantGender,
                        ["APPLICANT_BIRTH_DATE"] = ConvertChineseDateToIso(r.ApplicantBirthDate),
                        ["NATIONALITY"] = r.Nationality,
                        ["HEALTH_STATUS"] = r.HealthStatus,
                        ["AUDIT_CLASSIFICATION"] = r.Classification,
                        ["FAMILY_SIZE"] = r.FamilySize,
                        ["CONTACT_PHONE"] = r.Phone,
                        ["FAMILY_ADDRESS"] = r.Address,
                        ["APPLICANT_ID_CARD"] = r.ApplicantIdCard,
                        ["CLASSIFIED_SUBSIDY_TYPE"] = "☑60周岁以上老人 □重病 □重残 □18周岁以下未成年人",
                        ["CLASSIFIED_TOTAL_COUNT"] = $"共计 {r.Count} 人，其中 60周岁以上老人",
                        ["CLASSIFIED_TOTAL_AMOUNT"] = $"经 {orgTown}（{orgUnit}）批准加发 {r.Amount.ToString("N2", CultureInfo.InvariantCulture)} 元"
                    };
                    // 家庭成员 1~6（不足留空，模板占位符替换为空串）
                    var members = r.Members ?? [];
                    for (var i = 0; i < 6; i++)
                    {
                        var m = i < members.Count ? members[i] : null;
                        var idx = i + 1;
                        fields[$"CLASSIFIED_MEMBER_NAME_{idx}"] = m?.Name ?? "";
                        fields[$"CLASSIFIED_MEMBER_GENDER_{idx}"] = m?.Gender ?? "";
                        fields[$"CLASSIFIED_MEMBER_BIRTH_DATE_{idx}"] = ConvertChineseDateToIso(m?.BirthDate);
                        fields[$"CLASSIFIED_MEMBER_RELATION_{idx}"] = m?.Relation ?? "";
                        fields[$"CLASSIFIED_MEMBER_HEALTH_{idx}"] = m?.Health ?? "";
                        fields[$"CLASSIFIED_MEMBER_INCOME_{idx}"] = m is { AnnualIncome: > 0 }
                            ? m.AnnualIncome.ToString("N2", CultureInfo.InvariantCulture)
                            : "";
                    }
                    pages.Add(new MonthlyFormPageData { Fields = fields, TitleSuffix = $"_{r.ApplicantName}" });
                }
                break;
            }
            default:
                return Result.Failure<MonthlyFormPagesResult>(ErrorCodes.NOT_FOUND, "未知月报表表单");
        }

        return Result.Success(new MonthlyFormPagesResult { Pages = pages });
    }

    // ───────────────────────────── 模板 / 机构 ─────────────────────────────

    private static string ResolveTemplateName(string baseForm, string? category) => baseForm switch
    {
        "新增救助明细" => category == MonthlyReportCategoryConstants.LowIncomeEdge
            ? "月报_新增救助明细_最低生活保障边缘家庭"
            : "月报_新增救助明细",
        "停保汇总表" => category switch
        {
            MonthlyReportCategoryConstants.LowIncomeEdge or MonthlyReportCategoryConstants.OtherDifficulty
                => "月报_停保汇总表_最低生活保障边缘家庭",
            MonthlyReportCategoryConstants.Destitute => "月报_特困人群_停保汇总表",
            _ => "月报_停保汇总表"
        },
        "保障金增发表" => "月报_保障金增发表",
        "保障金减发表" => "月报_保障金减发表",
        "施保金减发" => "月报_施保金减发",
        "分类施保增加" => "月报_分类施保增发",
        "自然减员表" => "月报_自然减员表",
        "会议记录" => "月报_会议记录",
        "临时救助新增汇总表" => "月报_临时救助新增汇总表",
        _ => $"月报_{baseForm}"
    };

    private static string ResolveExtension(string baseForm, string fileType)
    {
        if (!string.IsNullOrWhiteSpace(fileType))
        {
            var normalized = fileType.Trim().ToLowerInvariant();
            if (normalized is "docx" or "word" or "xlsx" or "excel")
            {
                return normalized is "docx" or "word" ? ".docx" : ".xlsx";
            }
        }

        return baseForm == "会议记录" ? ".docx" : ".xlsx";
    }

    private async Task<Result<TemplateRow?>> ResolveTemplateAsync(
        string name, Dictionary<string, TemplateRow?> cache, CancellationToken ct)
    {
        if (cache.TryGetValue(name, out var cached))
        {
            return cached is null
                ? Result.Failure<TemplateRow?>(ErrorCodes.NOT_FOUND, $"月报模板不存在: {name}")
                : Result.Success<TemplateRow?>(cached);
        }

        var result = await database.QuerySingleAsync<TemplateRow?>(
            @"SELECT id, name, file_type
              FROM nc_biz_templates
              WHERE $1 = ANY(categories)
                AND lower(name) = lower($2)
              ORDER BY sort_order, id
              LIMIT 1",
            ct, TemplateCategory, name);

        if (result.IsFailure)
        {
            logger.Warn($"月报模板查询失败（{name}）: {result.ErrorCode} {result.Message}");
            return Result.Failure<TemplateRow?>(
                result.ErrorCode!, $"月报模板查询失败（{name}）: {result.Message}");
        }

        cache[name] = result.Value;
        if (result.Value is null)
        {
            return Result.Failure<TemplateRow?>(ErrorCodes.NOT_FOUND, $"月报模板不存在: {name}");
        }

        return Result.Success<TemplateRow?>(result.Value);
    }

    /// <summary>填报单位：当前机构名称；机构缺失/查询失败回退乡镇参数（全部）。</summary>
    private async Task<string> ResolveReportUnitAsync(int? organizationId, string town, CancellationToken ct)
    {
        if (organizationId is > 0)
        {
            var org = await database.QuerySingleAsync<string?>(
                "SELECT name FROM nc_sys_organizations WHERE id = $1", ct, organizationId.Value);
            if (org.IsFailure)
            {
                logger.Warn($"月报填报单位查询失败，回退乡镇参数: {org.ErrorCode} {org.Message}");
            }
            else if (!string.IsNullOrWhiteSpace(org.Value))
            {
                return org.Value.Trim();
            }
        }
        return string.IsNullOrEmpty(town) ? "全部" : town;
    }

    /// <summary>
    /// 分类施保加发批复机构（与档案模板15 OrganizationInfoDto 同源）：
    /// 乡镇名 = 当前机构所属乡镇（town_name），缺失时回退父级机构名；单位名 = 当前机构名称。
    /// </summary>
    private async Task<(string Town, string UnitName)> ResolveReportOrganizationAsync(int? organizationId, CancellationToken ct)
    {
        if (organizationId is not > 0)
        {
            return ("全部", string.Empty);
        }

        var org = await database.QuerySingleAsync<ReportOrgRow>(
            @"SELECT o.name, rt.town_name, p.name AS parent_name
              FROM nc_sys_organizations o
              LEFT JOIN nc_regions_towns rt ON o.town_id = rt.id
              LEFT JOIN nc_sys_organizations p ON o.parent_id = p.id
              WHERE o.id = $1", ct, organizationId.Value);
        if (org.IsFailure || org.Value is null)
        {
            if (org.IsFailure)
            {
                logger.Warn($"月报批复机构查询失败，批复机构栏将以「全部」占位: {org.ErrorCode} {org.Message}");
            }
            return ("全部", string.Empty);
        }

        var town = !string.IsNullOrWhiteSpace(org.Value.TownName)
            ? org.Value.TownName
            : (!string.IsNullOrWhiteSpace(org.Value.ParentName) ? org.Value.ParentName : "全部");
        return (town, org.Value.Name ?? string.Empty);
    }

    // ───────────────────────────── 纯函数辅助 ─────────────────────────────

    /// <summary>
    /// 自然减员月报表标题（全分类统一格式）：林口县城乡{分类名}自然减员月报表（{年}年{月}月）。
    /// 空分类 = 社会救助；月份沿用月报业务周期（周期结束日次月），不补零。
    /// </summary>
    public static string BuildNaturalReductionTitle(string? category, int year, int month)
    {
        var categoryName = category switch
        {
            null or "" => "社会救助",
            MonthlyReportCategoryConstants.Subsistence => "低保",
            MonthlyReportCategoryConstants.LowIncomeEdge => "低保边缘家庭",
            MonthlyReportCategoryConstants.Destitute => "特困",
            MonthlyReportCategoryConstants.RigidExpenditure => "刚性支出困难家庭",
            _ => category
        };
        return $"林口县城乡{categoryName}自然减员月报表（{year}年{month}月）";
    }

    /// <summary>自然减员月报表（最低生活保障）按城乡分页标题：林口县农保/城保自然减员月报表（YYYY年M月）。</summary>
    public static string BuildNaturalReductionSplitTitle(bool isRural, int year, int month)
        => $"林口县{(isRural ? "农保" : "城保")}自然减员月报表（{year}年{month}月）";

    /// <summary>
    /// 中文日期（yyyy年MM月dd日）→ ISO（yyyy-MM-dd）；解析失败回退原值（与档案模板15 出生日期格式一致）。
    /// </summary>
    public static string ConvertChineseDateToIso(string? chineseDate)
    {
        if (string.IsNullOrWhiteSpace(chineseDate)) return string.Empty;
        var match = global::System.Text.RegularExpressions.Regex.Match(chineseDate,
            @"^(\d{4})年(\d{1,2})月(\d{1,2})日$");
        if (!match.Success) return chineseDate;
        return $"{match.Groups[1].Value.PadLeft(4, '0')}-{match.Groups[2].Value.PadLeft(2, '0')}-{match.Groups[3].Value.PadLeft(2, '0')}";
    }

    /// <summary>会议记录字段（出席/缺席以顿号连接；无新增人员时人员名单显式「无」）。</summary>
    public static Dictionary<string, string> BuildMeetingFields(MonthlyMeeting meeting, IReadOnlyList<string> memberLines)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [FieldKeys.MEETING_TIME] = meeting.MeetingTime,
            [FieldKeys.HOST] = meeting.Host,
            [FieldKeys.RECORDER] = meeting.Recorder,
            [FieldKeys.ATTENDEES] = string.Join("、", SplitLines(meeting.Attendees)),
            [FieldKeys.ABSENTEES] = string.Join("、", SplitLines(meeting.Absentees)),
            [FieldKeys.MEMBER_COUNT] = memberLines.Count.ToString(CultureInfo.InvariantCulture),
            [FieldKeys.APPLY_CATEGORY] = meeting.ApplyCategory,
            [FieldKeys.NEW_MEMBER_INFO] = meeting.MemberInfo,
            [FieldKeys.RESOLUTION_NAMES] = string.IsNullOrWhiteSpace(meeting.MemberNames) ? "无" : meeting.MemberNames
        };
    }

    /// <summary>会议记录多余成员段落占位符：模板预留 30 行，仅保留前 memberLineCount 行。</summary>
    public static List<string> BuildMeetingRemoveParagraphPlaceholders(int memberLineCount)
    {
        var result = new List<string>();
        for (var i = memberLineCount + 1; i <= 30; i++)
        {
            result.Add($"{{新增成员信息{i}}}");
        }
        return result;
    }

    private static List<string> SplitLines(string? text)
        => (text ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();

    private static string NormalizeTown(string? town)
    {
        var value = town?.Trim() ?? string.Empty;
        return value == "全部" ? string.Empty : value;
    }

    // ───────────────────────────── 私有类型 ─────────────────────────────

    private sealed record PrintContext(
        int Year, int Month, string Town, string FillUnit, string FillDate, int TitleYear, int TitleMonth, int? OrganizationId);

    private sealed class MonthlyFormPageData
    {
        public Dictionary<string, string> Fields { get; set; } = new(StringComparer.Ordinal);
        public List<Dictionary<string, string>> Rows { get; set; } = new();
        public string TitleSuffix { get; set; } = string.Empty;
        public List<string> RemoveParagraphPlaceholders { get; set; } = new();
    }

    private sealed class MonthlyFormPagesResult
    {
        public List<MonthlyFormPageData> Pages { get; set; } = new();
    }

    private sealed class TemplateRow
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string FileType { get; set; } = string.Empty;
    }

    private sealed class ReportOrgRow
    {
        public string? Name { get; set; }
        public string? TownName { get; set; }
        public string? ParentName { get; set; }
    }
}
