using NewCosmos.Agent.Models;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using PrintJobConstants = NewCosmos.Models.Entities.PrintJobConstants;

namespace NewCosmos.Agent.Services;

/// <summary>
/// 单个任务执行：模板取缓存（同 hash 复用）→ 渲染 PDF → 预览或打印 → 清理渲染产物。
/// 不访问数据库，也不把字段值/身份证/姓名写入日志。
/// <para>
/// 模板是公开文档，缓存到 %TEMP%\NewCosmos\TemplateCache 且任务完成后<b>不删除</b>；
/// 含个人信息的渲染源文件/PDF 仍在任务结束后立即清理。
/// </para>
/// </summary>
public sealed partial class JobTaskExecutor : IJobTaskExecutor
{
    private readonly ITemplateJobRenderer _renderer;
    private readonly IJobPrinter _printer;
    private readonly IPhotoJobPrinter _photoPrinter;
    private readonly JobFileStore _files;
    private readonly TemplateCache _templates;
    private readonly ILoggerService _logger;
    private readonly int _previewKeepCount;
    private readonly string _outputRoot;
    private readonly IAgentJobClient? _jobClient;
    private readonly string? _serverBaseUrl;
    private readonly string? _deviceKey;

    public JobTaskExecutor(
        ITemplateJobRenderer renderer,
        IJobPrinter printer,
        JobFileStore files,
        TemplateCache templates,
        ILoggerService logger,
        int previewKeepCount,
        string? outputRoot = null,
        IAgentJobClient? jobClient = null,
        string? serverBaseUrl = null,
        string? deviceKey = null,
        IPhotoJobPrinter? photoPrinter = null)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _printer = printer ?? throw new ArgumentNullException(nameof(printer));
        _photoPrinter = photoPrinter ?? new PhotoJobPrinter(logger ?? throw new ArgumentNullException(nameof(logger)));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _previewKeepCount = previewKeepCount < 1 ? 1 : previewKeepCount;
        _outputRoot = OutputFolderService.ResolveRoot(outputRoot);
        _jobClient = jobClient;
        _serverBaseUrl = serverBaseUrl;
        _deviceKey = deviceKey;
    }

    public async Task<string?> ExecuteAsync(AgentJob job, AgentJobPayload payload, CancellationToken ct)
    {
        if (payload == null)
            throw new BusinessException("JOB_PAYLOAD_INVALID", "任务负载为空");

        // 本机操作（LocalOp，通道层）：认领与 payload 下发已通，执行器按 fields.op 分发。
        // 成功返回 "RESULT:"+JSON（落任务完成消息供前端解析）；失败抛 BusinessException 走 fail 回传。
        if (IsLocalOp(job.JobKind) || IsLocalOp(payload.JobKind))
            return await LocalOpExecutor.ExecuteAsync(job, payload, _logger, ct).ConfigureAwait(false);

        // 照片任务最优先：没有模板，直接解码图片并按版式打印，不能落到模板/Office 路径。
        if (IsPhoto(job.JobKind) || IsPhoto(payload.JobKind))
            return await ExecutePhoto(job, payload, ct).ConfigureAwait(false);

        // 批量模板任务优先：一份负载内含多个模板/多页，走独立执行路径。
        if (payload.Batch is not null)
            return await ExecuteBatchAsync(job, payload, payload.Batch, ct).ConfigureAwait(false);

        var jobNo = FirstNonEmpty(job.JobNo, $"job-{job.Id}")!;
        var fileType = _renderer.ResolveFileType(payload.TemplateFileType, payload.TemplateFileName);
        var isPreview = IsPreview(job.JobKind) || IsPreview(payload.JobKind);

        var templatePath = _templates.TryGetPath(job.TemplateId, payload.TemplateHash, fileType);
        if (templatePath is null)
        {
            if (payload.Cached)
            {
                // 服务端按上报 hash 裁掉了模板字节，但本地缓存已被清理：本次按失败处理；
                // 用户重试时缓存清单不再包含该文件，服务端会重新下发完整模板。
                throw new BusinessException(
                    "JOB_TEMPLATE_CACHE_MISS",
                    "服务端判定模板已缓存，但本地缓存文件缺失，请重试任务");
            }

            if (string.IsNullOrWhiteSpace(payload.TemplateFileBase64))
            {
                throw new BusinessException(
                    "JOB_PAYLOAD_INVALID",
                    $"任务缺少模板文件（JobKind={FirstNonEmpty(job.JobKind, payload.JobKind) ?? "-"}）；Agent 目前仅支持模板任务");
            }

            var templateBytes = DecodeBase64(payload.TemplateFileBase64);
            var ensured = await _templates
                .EnsureAsync(job.TemplateId, payload.TemplateHash, fileType, templateBytes, ct)
                .ConfigureAwait(false);
            templatePath = ensured.Path;
        }

        _files.EnsureRoot();
        var sourcePath = _files.GetRenderedSourcePath(jobNo, fileType);
        var pdfPath = _files.GetPdfPath(jobNo);

        var fields = payload.Fields ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var tableRows = payload.TableRows ?? new List<Dictionary<string, string>>();
        var images = FilterImages(payload.Images);

        // 名册类模板用 FAMILY_MEMBER_NAME_1..N 索引槽承载一页；超过容量必须拆页，
        // 否则第 N+1 行起会被静默丢弃（旧版 PrintExecuteService 同样按槽位分页）。
        var slotCapacity = _renderer.GetIndexSlotCapacity(payload.TemplateConfigJson);

        // CopiesBySupporter 模板（赡养费承诺书等）：服务端已把赡养人按人行放进 tableRows，
        // 这里逐人把该行合并进 fields 后各渲染一份，最后合并成一个 PDF / 逐份送打印
        // （与桌面 PrintExecuteService 的按人分支同口径）。
        var perPerson = tableRows.Count > 0
                        && _renderer.IsCopiesBySupporter(payload.TemplateConfigJson);
        var chunks = !perPerson && slotCapacity > 0 && tableRows.Count > slotCapacity
            ? ChunkRows(tableRows, slotCapacity)
            : null;

        // 逐份输入：拆页 = 同一份 fields + 该页表格行；按人 = 主字段 ∪ 该赡养人行 + 无表格行。
        // 返回 null = 单份文书，走原来的单份渲染分支。
        var parts = BuildPartInputs(fields, tableRows, perPerson, chunks);

        var printerName = FirstNonEmpty(payload.PrinterName, job.PrinterName);
        var copies = payload.Copies > 0 ? payload.Copies : Math.Max(1, job.Copies);
        var isDuplex = payload.IsDuplex || job.IsDuplex;

        try
        {
            _logger.Info(
                $"[JobTask] 模板就绪: No={jobNo}, Type={fileType}, Template={job.TemplateId?.ToString() ?? "-"}, " +
                $"Fields={fields.Count}, Rows={tableRows.Count}, Images={images.Count}, " +
                $"Pages={(parts?.Fields.Count ?? 1)}, JobKind={(isPreview ? "Preview" : "Print")}");

            if (isPreview)
            {
                if (parts is null)
                {
                    await _renderer
                        .RenderPdfAsync(
                            templatePath, fileType, fields, tableRows, images,
                            payload.TemplateConfigJson, payload.TableStartMarker, payload.TableEndMarker, pdfPath, ct)
                        .ConfigureAwait(false);
                }
                else
                {
                    await RenderMergedPreviewAsync(
                        templatePath, fileType, parts.Fields, parts.Rows, images, payload, pdfPath, ct)
                        .ConfigureAwait(false);
                }

                _logger.Info($"[JobTask] 预览 PDF 已生成: No={jobNo}, Bytes={new FileInfo(pdfPath).Length}");

                // Web 预览：回传预览 PDF（status=Preview，不进补打历史），供浏览器内嵌查看。
                var previewRecord = await TryReadRecordAsync(
                        job.TemplateName,
                        BuildRecordFileName(job.TemplateName, jobNo, fileType),
                        fileType,
                        sourcePath,
                        pdfPath,
                        ct,
                        isPreview: true)
                    .ConfigureAwait(false);
                try
                {
                    await UploadPreviewRecordAsync(job.Id, previewRecord, ct).ConfigureAwait(false);
                }
                catch
                {
                    _files.TryDelete(pdfPath);
                    throw;
                }

                // 预览已回传到请求端浏览器展示，本机临时 PDF 不再保留（顺带清理历史遗留）。
                _files.TryDelete(pdfPath);
                _files.TrimPreviewFiles(_previewKeepCount);
                return null;
            }

            if (parts is not null)
            {
                var pageWarning = await PrintPartsAsync(
                    templatePath, fileType, parts.Fields, parts.Rows, images, payload,
                    job.Id, job.TemplateName, jobNo, printerName, copies, isDuplex, ct)
                    .ConfigureAwait(false);

                _logger.Info(
                    $"[JobTask] 打印完成并已清理渲染产物: No={jobNo}, Pages={parts.Fields.Count}, " +
                    $"Copies={copies}, Duplex={isDuplex}");
                return pageWarning;
            }

            await _renderer
                .RenderSourceAsync(
                    templatePath, fileType, fields, tableRows, images,
                    payload.TemplateConfigJson, payload.TableStartMarker, payload.TableEndMarker, sourcePath, ct)
                .ConfigureAwait(false);

            // 打印任务同样先生成 PDF（留档/降级打印用），再走打印。
            await _renderer
                .ExportPdfFromSourceAsync(sourcePath, fileType, pdfPath, ct)
                .ConfigureAwait(false);

            // 打印前读取字节：打印进程可能占用文件，且打印成功后会立即删除临时文件。
            var record = await TryReadRecordAsync(
                    job.TemplateName,
                    BuildRecordFileName(job.TemplateName, jobNo, fileType),
                    fileType,
                    sourcePath,
                    pdfPath,
                    ct)
                .ConfigureAwait(false);

            var warning = await _printer
                .PrintAsync(pdfPath, sourcePath, fileType, printerName, copies, isDuplex, ct)
                .ConfigureAwait(false);

            // 打印成功才回传；失败/取消由 UploadRecordAsync 内部降级为 Warn。
            await UploadRecordAsync(job.Id, record, ct).ConfigureAwait(false);

            // 打印成功：只清理渲染源/PDF（含个人敏感信息）；模板缓存保留复用。
            _files.TryDelete(sourcePath, pdfPath);
            _logger.Info($"[JobTask] 打印完成并已清理渲染产物: No={jobNo}, Copies={copies}, Duplex={isDuplex}");
            return warning;
        }
        catch
        {
            // 失败同样清理本地敏感文件，避免 %TEMP% 长期堆积文书。
            _files.TryDelete(sourcePath, pdfPath);
            throw;
        }
    }

    /// <summary>
    /// 照片任务：Base64 解码 → SkiaSharp 解码/EXIF 正向 → 按版式直接打印。
    /// 不读模板、不调用 Office COM；照片仅在内存处理，不产生临时文件。
    /// 日志只写任务号/类别/字节数，不写姓名或身份证号。
    /// </summary>
    private Task<string?> ExecutePhoto(AgentJob job, AgentJobPayload payload, CancellationToken ct)
    {
        var jobNo = FirstNonEmpty(job.JobNo, $"job-{job.Id}")!;
        var category = string.IsNullOrWhiteSpace(payload.PhotoCategory) ? "-" : payload.PhotoCategory.Trim();
        var photoData = DecodePhotoBase64(payload.PhotoDataBase64);
        var layout = PhotoLayoutMapping.ResolveLayout(payload.PhotoLayout, payload.PhotoCategory);
        var printerName = FirstNonEmpty(payload.PrinterName, job.PrinterName);
        var copies = payload.Copies > 0 ? payload.Copies : Math.Max(1, job.Copies);

        _logger.Info($"[JobTask] 照片任务: No={jobNo}, Category={category}, Bytes={photoData.Length}");

        // 照片任务固定单面（IsDuplex=false），版式由 PhotoLayoutMapping 统一映射。
        _photoPrinter.Print(
            photoData,
            layout,
            payload.PhotoCategory,
            printerName,
            copies,
            jobNo,
            payload.ApplicantName,
            payload.ApplicantIdCard,
            ct);

        _logger.Info($"[JobTask] 照片打印完成: No={jobNo}, Category={category}, Bytes={photoData.Length}");
        return Task.FromResult<string?>(null);
    }

    /// <summary>
    /// 多份渲染预览：逐份渲染 PDF 后合并成一个 PDF 再打开
    /// （名册拆页与 CopiesBySupporter 按人两种场景共用）。
    /// </summary>
    private async Task RenderMergedPreviewAsync(
        string templatePath,
        string fileType,
        IReadOnlyList<Dictionary<string, string>> partFields,
        IReadOnlyList<IReadOnlyList<Dictionary<string, string>>> partRows,
        IReadOnlyList<PrintImagePayload> images,
        AgentJobPayload payload,
        string pdfPath,
        CancellationToken ct)
    {
        var partPaths = new List<string>(partFields.Count);
        try
        {
            var partPdfs = new List<byte[]>(partFields.Count);
            for (var index = 0; index < partFields.Count; index++)
            {
                var partPath = $"{pdfPath}.part{index + 1}.pdf";
                partPaths.Add(partPath);

                await _renderer
                    .RenderPdfAsync(
                        templatePath, fileType, partFields[index], partRows[index], images,
                        payload.TemplateConfigJson, payload.TableStartMarker, payload.TableEndMarker,
                        partPath, ct)
                    .ConfigureAwait(false);

                partPdfs.Add(await File.ReadAllBytesAsync(partPath, ct).ConfigureAwait(false));
            }

            var merged = PdfMergeHelper.Merge(partPdfs);
            await File.WriteAllBytesAsync(pdfPath, merged, ct).ConfigureAwait(false);
            _files.TryDelete(partPaths.ToArray());
        }
        catch
        {
            _files.TryDelete(partPaths.ToArray());
            throw;
        }
    }

    /// <summary>
    /// 多份打印：逐份渲染源文件并交给 Office COM 打印，
    /// 保证每份的打印机/份数/双面参数生效（名册拆页与 CopiesBySupporter 按人共用）。
    /// </summary>
    private async Task<string?> PrintPartsAsync(
        string templatePath,
        string fileType,
        IReadOnlyList<Dictionary<string, string>> partFields,
        IReadOnlyList<IReadOnlyList<Dictionary<string, string>>> partRows,
        IReadOnlyList<PrintImagePayload> images,
        AgentJobPayload payload,
        long jobId,
        string? templateName,
        string jobNo,
        string? printerName,
        int copies,
        bool isDuplex,
        CancellationToken ct)
    {
        string? combinedWarning = null;
        var succeeded = 0;
        var failures = new List<PartFailure>();

        for (var index = 0; index < partFields.Count; index++)
        {
            var partNo = $"{jobNo}_p{index + 1}";
            var partSource = _files.GetRenderedSourcePath(partNo, fileType);
            var partPdf = _files.GetPdfPath(partNo);

            try
            {
                await _renderer
                    .RenderSourceAsync(
                        templatePath, fileType, partFields[index], partRows[index], images,
                        payload.TemplateConfigJson, payload.TableStartMarker, payload.TableEndMarker,
                        partSource, ct)
                    .ConfigureAwait(false);

                await _renderer
                    .ExportPdfFromSourceAsync(partSource, fileType, partPdf, ct)
                    .ConfigureAwait(false);

                // 打印前读取，打印成功后回传；本页失败则清理且不上传本页。
                var record = await TryReadRecordAsync(
                        templateName,
                        BuildRecordFileName(null, partNo, fileType),
                        fileType,
                        partSource,
                        partPdf,
                        ct)
                    .ConfigureAwait(false);

                var warning = await _printer
                    .PrintAsync(partPdf, partSource, fileType, printerName, copies, isDuplex, ct)
                    .ConfigureAwait(false);

                combinedWarning = CombineWarnings(combinedWarning, warning);
                await UploadRecordAsync(jobId, record, ct).ConfigureAwait(false);
                succeeded++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 单份失败不中断后续份数：继续打印其它份，最后统一汇总回写失败原因。
                failures.Add(new PartFailure(index + 1, null, ex.Message));
                _logger.Warn(
                    $"[JobTask] 第 {index + 1}/{partFields.Count} 份打印失败，继续后续份数: " +
                    $"No={jobNo}, Error={HttpAgentClient.Truncate(ex.Message, 300)}");
            }
            finally
            {
                // 每份（无论成功失败）立即清理渲染产物，避免含个人信息的文书在 %TEMP% 堆积。
                _files.TryDelete(partSource, partPdf);
            }
        }

        if (failures.Count > 0)
            throw BuildPartsFailureException("打印", partFields.Count, succeeded, failures);

        return combinedWarning;
    }

    private static List<List<Dictionary<string, string>>> ChunkRows(
        IReadOnlyList<Dictionary<string, string>> rows,
        int capacity)
    {
        var chunks = new List<List<Dictionary<string, string>>>();
        for (var index = 0; index < rows.Count; index += capacity)
        {
            chunks.Add(rows.Skip(index).Take(capacity).ToList());
        }

        return chunks;
    }

    /// <summary>
    /// 组装「多份渲染」输入；两种场景都不适用（单份文书）时返回 null，走原单份分支。
    /// <list type="bullet">
    /// <item>名册拆页：同一份 fields + 该页表格行（索引槽由渲染层展平）；</item>
    /// <item>CopiesBySupporter 按人：每份 = 主字段 ∪ 该赡养人行，且**不带表格行**
    /// （按人模板的占位符是无后缀的 SUPPORTER_*，表格行既用不上也不该再展平）。</item>
    /// </list>
    /// </summary>
    private static PartInputs? BuildPartInputs(
        Dictionary<string, string> fields,
        List<Dictionary<string, string>> tableRows,
        bool perPerson,
        List<List<Dictionary<string, string>>>? chunks)
    {
        if (perPerson)
        {
            var personFields = new List<Dictionary<string, string>>(tableRows.Count);
            var personRows = new List<IReadOnlyList<Dictionary<string, string>>>(tableRows.Count);
            foreach (var row in tableRows)
            {
                var merged = new Dictionary<string, string>(fields, StringComparer.Ordinal);
                foreach (var (key, value) in row)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        merged[key] = value;
                    }
                }

                personFields.Add(merged);
                personRows.Add(Array.Empty<Dictionary<string, string>>());
            }

            return new PartInputs(personFields, personRows);
        }

        if (chunks is null)
        {
            return null;
        }

        var pageFields = new List<Dictionary<string, string>>(chunks.Count);
        var pageRows = new List<IReadOnlyList<Dictionary<string, string>>>(chunks.Count);
        foreach (var chunk in chunks)
        {
            pageFields.Add(fields);
            pageRows.Add(chunk);
        }

        return new PartInputs(pageFields, pageRows);
    }

    /// <summary>多份渲染输入：份数 = Fields.Count，第 i 份用 Fields[i] + Rows[i]。</summary>
    private sealed record PartInputs(
        List<Dictionary<string, string>> Fields,
        List<IReadOnlyList<Dictionary<string, string>>> Rows);

    private sealed record PartFailure(int PartNo, string? Name, string Reason);

    private const int MaxPartFailureDetails = 3;
    private const int MaxPartFailureReasonLength = 120;

    /// <summary>
    /// 多份/批量打印部分失败汇总：单份失败后继续打印其余份数，最后统一抛出汇总失败，
    /// 文案说明总份数/成功份数/失败份数与失败明细，供服务端落库并在 Web 端直接展示可读原因。
    /// 总长度控制在 JobWorker 回写截断（500 字）以内可读的范围内（最多列前 3 份明细）。
    /// </summary>
    private static BusinessException BuildPartsFailureException(
        string actionLabel,
        int totalParts,
        int succeededParts,
        IReadOnlyList<PartFailure> failures)
    {
        var head = succeededParts > 0
            ? $"{actionLabel}部分失败：共 {totalParts} 份，成功 {succeededParts} 份，失败 {failures.Count} 份"
            : $"{actionLabel}失败：共 {totalParts} 份均未成功";

        var details = failures
            .Take(MaxPartFailureDetails)
            .Select(failure =>
            {
                var name = string.IsNullOrWhiteSpace(failure.Name)
                    ? string.Empty
                    : $"「{failure.Name.Trim()}」";
                return $"第 {failure.PartNo} 份{name}：{SummarizePartFailureReason(failure.Reason)}";
            });

        var summary = $"{head}（{string.Join("；", details)}";
        if (failures.Count > MaxPartFailureDetails)
            summary += $"；其余 {failures.Count - MaxPartFailureDetails} 份失败原因略";
        summary += "）";
        return new BusinessException(ErrorCodes.PRINT_FAILED, summary);
    }

    private static string SummarizePartFailureReason(string? reason)
    {
        var text = (reason ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length == 0 ? "未知错误" : HttpAgentClient.Truncate(text, MaxPartFailureReasonLength);
    }

    private static string? CombineWarnings(string? existing, string? next)
    {
        if (string.IsNullOrWhiteSpace(next))
        {
            return existing;
        }

        if (string.IsNullOrWhiteSpace(existing))
        {
            return next;
        }

        return existing.Contains(next, StringComparison.Ordinal)
            ? existing
            : $"{existing}; {next}";
    }

    /// <summary>只保留可用的照片图片（SIGNATURE_* 签名系统未设计，直接跳过）。</summary>
    private static List<PrintImagePayload> FilterImages(List<PrintImagePayload>? images)
    {
        if (images is not { Count: > 0 }) return [];

        return images
            .Where(image => image is { Placeholder.Length: > 0, Base64.Length: > 0 })
            .Where(image => !(image.FieldKey?.StartsWith("SIGNATURE_", StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();
    }

    private static bool IsPreview(string? jobKind)
        => string.Equals(jobKind?.Trim(), "Preview", StringComparison.OrdinalIgnoreCase);

    private static bool IsPhoto(string? jobKind)
        => string.Equals(jobKind?.Trim(), PrintJobConstants.JobKindPhoto, StringComparison.OrdinalIgnoreCase);

    /// <summary>本机操作任务（LocalOp）判定：命中后交给 <see cref="LocalOpExecutor"/> 按 op 分发。</summary>
    private static bool IsLocalOp(string? jobKind)
        => string.Equals(jobKind?.Trim(), PrintJobConstants.JobKindLocalOp, StringComparison.OrdinalIgnoreCase);

    /// <summary>照片 Base64 解码；错误摘要不包含原始数据，避免把图片内容写进日志/回写。</summary>
    private static byte[] DecodePhotoBase64(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            throw new BusinessException("JOB_PAYLOAD_INVALID", "照片任务缺少图片数据（photoDataBase64 为空）");

        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length == 0)
                throw new BusinessException("JOB_PAYLOAD_INVALID", "照片数据为空");

            return bytes;
        }
        catch (FormatException ex)
        {
            throw new BusinessException("JOB_PAYLOAD_INVALID", "照片 Base64 数据损坏，无法解码", ex);
        }
    }

    private static byte[] DecodeBase64(string base64)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length == 0)
                throw new BusinessException("JOB_PAYLOAD_INVALID", "模板文件为空");
            return bytes;
        }
        catch (FormatException ex)
        {
            throw new BusinessException("JOB_PAYLOAD_INVALID", "模板 Base64 数据损坏，无法解码", ex);
        }
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
