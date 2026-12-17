using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Server.Contracts;
using NewCosmos.Services.Domain.Reporting;

namespace NewCosmos.Server.Services;

/// <summary>
/// 救助月报表单批量任务：Core 装配 part → 固化当前账号默认绑定打印机 → 入队 TemplateBatch。
/// Server 不渲染文档；模板字节与字段由 Agent 认领后下发并执行（预览/打印/保存/打开目录）。
/// </summary>
public sealed class MonthlyReportPrintService(
    IMonthlyReportPrintDataBuilder builder,
    ArchivePrintQueueService queue,
    PrinterBindingService printers)
{
    /// <summary>批量任务分类（输出目录与留痕展示用）。</summary>
    public const string BatchCategory = "救助月报";

    public async Task<Result<MonthlyReportPrintCreated>> CreateAsync(
        int userId,
        string operatorName,
        int? organizationId,
        MonthlyReportPrintJobRequest request,
        CancellationToken ct = default)
    {
        if (request.Year is not (>= 1900 and <= 9999))
        {
            return Result.Failure<MonthlyReportPrintCreated>(
                ErrorCodes.VALIDATION_FAILED, "年份参数无效");
        }

        if (request.Month is not (>= 1 and <= 12))
        {
            return Result.Failure<MonthlyReportPrintCreated>(
                ErrorCodes.VALIDATION_FAILED, "月份参数应为 1-12");
        }

        var mode = (request.Mode ?? MonthlyReportPrintModes.Preview).Trim().ToLowerInvariant();
        if (!MonthlyReportPrintModes.All.Contains(mode, StringComparer.Ordinal))
        {
            return Result.Failure<MonthlyReportPrintCreated>(
                ErrorCodes.VALIDATION_FAILED,
                "mode 只能是 preview / print / save / open-folder");
        }

        var isOpenFolder = string.Equals(mode, MonthlyReportPrintModes.OpenFolder, StringComparison.Ordinal);
        var year = request.Year.Value;
        var month = request.Month.Value;
        var formKeys = (request.FormKeys ?? [])
            .Select(key => key?.Trim() ?? string.Empty)
            .Where(key => key.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (!isOpenFolder)
        {
            if (formKeys.Count == 0)
            {
                return Result.Failure<MonthlyReportPrintCreated>(
                    ErrorCodes.VALIDATION_FAILED, "请至少选择一个报表表单");
            }

            var supported = builder.SupportedFormKeys.ToHashSet(StringComparer.Ordinal);
            var unknown = formKeys.Where(key => !supported.Contains(key)).ToList();
            if (unknown.Count > 0)
            {
                return Result.Failure<MonthlyReportPrintCreated>(
                    ErrorCodes.VALIDATION_FAILED, $"未知报表表单：{string.Join("、", unknown)}");
            }
        }

        // 目标固定当前账号默认绑定（与核对月报/高龄月报一致，前端只选择表单与份数）。
        var targetResult = await printers.ResolveTargetAsync(userId, null, null, ct);
        if (targetResult.IsFailure)
        {
            return Result.Failure<MonthlyReportPrintCreated>(
                targetResult.ErrorCode!, targetResult.Message!);
        }

        var target = targetResult.Value;
        if (target is null || target.DeviceId <= 0)
        {
            return Result.Failure<MonthlyReportPrintCreated>(
                ErrorCodes.VALIDATION_FAILED,
                "当前账号未绑定打印机，请先在打印机绑定页生成绑定码并在本机 Agent 完成绑定");
        }

        if (string.IsNullOrWhiteSpace(target.PrinterName))
        {
            return Result.Failure<MonthlyReportPrintCreated>(
                ErrorCodes.VALIDATION_FAILED, "默认绑定缺少打印机名称，请重新绑定");
        }

        var period = $"{year:D4}{month:D2}";
        var batch = new PrintBatchDefinition
        {
            Mode = mode,
            Category = BatchCategory,
            Period = period,
        };

        var skipped = new List<MonthlyReportPrintSkippedForm>();
        if (!isOpenFolder)
        {
            var buildResult = await builder.BuildAsync(
                year, month, formKeys, request.Town ?? string.Empty, organizationId, ct);
            if (buildResult.IsFailure)
            {
                return Result.Failure<MonthlyReportPrintCreated>(
                    buildResult.ErrorCode!, buildResult.Message!);
            }

            var built = buildResult.Value;
            skipped = built.Skipped;

            // 会议记录 docx 依赖 Agent 端 RemovePlaceholderParagraphs（旧 Agent 会打出残留占位符段落）。
            if (built.Parts.Any(part => part.RemoveParagraphPlaceholders is { Count: > 0 }))
            {
                var capabilityResult = await queue.GetDeviceCapabilityAsync(target.DeviceId, ct);
                if (capabilityResult.IsFailure)
                {
                    return Result.Failure<MonthlyReportPrintCreated>(
                        capabilityResult.ErrorCode!, capabilityResult.Message!);
                }

                var capabilities = AgentCapabilityNormalizer.Read(capabilityResult.Value?.CapabilitiesJson);
                if (!capabilities.Contains(AgentCapabilityCodes.BatchRemoveParagraph, StringComparer.OrdinalIgnoreCase))
                {
                    return Result.Failure<MonthlyReportPrintCreated>(
                        ErrorCodes.VALIDATION_FAILED,
                        "当前 PC 端 Agent 版本过旧，不支持会议记录多余成员段落处理，请先升级 PC 端 Agent 后再输出会议记录");
                }
            }

            foreach (var part in built.Parts)
            {
                batch.Parts.Add(new PrintBatchPart
                {
                    TemplateId = part.TemplateId,
                    TemplateName = part.TemplateName,
                    FileName = part.FileName,
                    Fields = part.Fields,
                    TableRows = part.TableRows,
                    RemoveParagraphPlaceholders = part.RemoveParagraphPlaceholders,
                });
            }
        }

        var jobRequest = new PrintJobRequest
        {
            BusinessType = PrintBusinessTypes.SocialAssistanceMonthlyReport,
            BusinessId = year * 100L + month,
            Classification = BatchCategory,
            TemplateId = null,
            TemplateName = $"{BatchCategory} {year}年{month}月",
            PrinterName = target.PrinterName,
            TargetUserId = target.UserId,
            TargetDeviceId = target.DeviceId,
            TargetPrinter = target.PrinterName,
            Copies = Math.Clamp(request.Copies ?? 1, 1, 99),
            IsDuplex = request.IsDuplex ?? true,
            RequestedBy = userId,
            RequestedByName = operatorName,
            JobKind = PrintJobConstants.JobKindTemplateBatch,
            Batch = batch,
        };

        var enqueueResult = await queue.EnqueueAsync(jobRequest, ct);
        if (enqueueResult.IsFailure)
        {
            return Result.Failure<MonthlyReportPrintCreated>(
                enqueueResult.ErrorCode!, enqueueResult.Message!);
        }

        var job = enqueueResult.Value;
        return Result.Success(new MonthlyReportPrintCreated(
            job.Id,
            job.JobNo,
            job.Status,
            job.JobKind,
            batch.Parts.Count,
            skipped.Select(form => new MonthlyReportSkippedFormDto(form.FormKey, form.Reason)).ToList()));
    }
}

/// <summary>任务创建后的返回信息。</summary>
public sealed record MonthlyReportPrintCreated(
    long Id,
    string JobNo,
    string Status,
    string JobKind,
    int PartCount,
    IReadOnlyList<MonthlyReportSkippedFormDto> SkippedForms);
