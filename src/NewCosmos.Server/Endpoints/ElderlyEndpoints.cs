using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Server.Contracts;
using NewCosmos.Server.Infrastructure;
using NewCosmos.Server.Services;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.ElderlyBenefits;
using NewCosmos.Services.Domain.Reporting;
using NewCosmos.Services.System;
using NewCosmos.Services.UserManagement;

namespace NewCosmos.Server.Endpoints;

/// <summary>
/// 高龄津贴发放接口：
/// 只读（概览、登记列表/详情、下月待办、类别复核）与登记办理（表单回填、判类评估、导入名册、
/// 创建/更新/确认/删除、身份证 OCR）。
/// 所有端点先校验登录会话与对应 ELDERLY_* 权限；列表/详情在查询服务内叠加数据范围。
/// </summary>
public static class ElderlyEndpoints
{
    /// <summary>OCR 上传图片大小上限（与端点约定一致）。</summary>
    private const long MaxOcrUploadBytes = 10L * 1024 * 1024;

    /// <summary>OCR 请求体上限：文件 10MB + multipart 头开销。</summary>
    private const long MaxOcrRequestBodyBytes = MaxOcrUploadBytes + 1024 * 1024;

    public static IEndpointRouteBuilder MapElderlyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/elderly/summary", GetSummaryAsync);
        app.MapGet("/api/elderly/reports", GetMonthlyReportAsync);
        app.MapPost("/api/elderly/reports/jobs", CreateMonthlyReportJobsAsync);
        app.MapGet("/api/elderly/applications", ListApplicationsAsync);
        app.MapGet("/api/elderly/applications/idcard-check", CheckIdCardAsync);
        app.MapGet("/api/elderly/applications/{id:long}", GetApplicationDetailAsync);

        // 登记表单 / 评估 / 导入名册
        app.MapGet("/api/elderly/applications/{id:long}/form", GetApplicationFormAsync);
        app.MapGet("/api/elderly/evaluate", EvaluateApplicationAsync);
        app.MapPost("/api/elderly/evaluate/special", EvaluateSpecialPaybackAsync);
        app.MapPost("/api/elderly/recover-amount/preview", PreviewRecoverAmountAsync);
        app.MapGet("/api/elderly/imported", GetImportedByCardAsync);
        app.MapGet("/api/elderly/imported/search", SearchImportedAsync);
        app.MapPost("/api/elderly/imported/{historyId:long}/archive", EnsureArchiveFromHistoryAsync);

        // 写接口
        app.MapPost("/api/elderly/applications", CreateApplicationAsync);
        app.MapPut("/api/elderly/applications/{id:long}", UpdateApplicationAsync);
        app.MapPost("/api/elderly/applications/{id:long}/confirm", ConfirmApplicationAsync);
        app.MapDelete("/api/elderly/applications/{id:long}", DeleteApplicationAsync);
        app.MapPost("/api/elderly/applications/{id:long}/stop", StopApplicationAsync);
        app.MapPost("/api/elderly/stops/from-history/{historyId:long}", StopFromHistoryAsync);
        app.MapGet("/api/elderly/stops/stats", GetStopStatsAsync);
        app.MapGet("/api/elderly/operator-address", GetOperatorAddressAsync);

        // 身份证 OCR（multipart file；请求体上限略大于 10MB，端点再按文件大小拦截）
        app.MapPost("/api/elderly/ocr/idcard", RecognizeIdCardAsync)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxOcrRequestBodyBytes));

        app.MapGet("/api/elderly/pending", GetPendingAsync);
        app.MapGet("/api/elderly/reviews", ListReviewsAsync);
        app.MapGet("/api/elderly/reviews/evaluate", EvaluateReviewAsync);
        app.MapGet("/api/elderly/reviews/completion", GetReviewCompletionAsync);
        app.MapPost("/api/elderly/reviews/history-archive", EnsureReviewHistoryArchiveAsync);
        app.MapPost("/api/elderly/reviews/confirm", ConfirmReviewAsync);
        return app;
    }

    // ───────────────────────────── 只读查询 ─────────────────────────────

    private static async Task<IResult> GetSummaryAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var result = await CreateQueryService(context).GetSummaryAsync(ct);
        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// GET /api/elderly/reports?year=&amp;month=
    /// 高龄津贴月报表自然月统计：9 个明细表人数 + 新增/停止合计。
    /// 计数失败一律 500（不允许按 0 返回，避免误读为当月真实无数据）。
    /// </summary>
    private static async Task<IResult> GetMonthlyReportAsync(
        HttpContext context,
        INewPermissionService permissions,
        ILoggerService logger,
        CancellationToken ct,
        int? year,
        int? month)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (year is not (>= 1900 and <= 9999))
        {
            return InvalidRequest(context, "年份参数无效");
        }

        if (month is not (>= 1 and <= 12))
        {
            return InvalidRequest(context, "月份参数应为 1-12");
        }

        var yearValue = year.GetValueOrDefault();
        var monthValue = month.GetValueOrDefault();
        var result = await CreateReportService(context).GetStatisticsAsync(
            yearValue, monthValue, ct);
        if (result.IsFailure)
        {
            logger.Error(
                $"高龄月报统计失败: {yearValue}-{monthValue} {result.ErrorCode} {result.Message}");
            return ApiErrors.Write(
                context,
                StatusCodes.Status500InternalServerError,
                result.ErrorCode ?? ApiErrorCodes.DbError,
                result.Message);
        }

        return Results.Json(result.Value);
    }

    /// <summary>
    /// POST /api/elderly/reports/jobs
    /// 高龄月报批量打印任务：preview / print / save / open-folder，目标固定当前账号默认绑定打印机。
    /// </summary>
    private static async Task<IResult> CreateMonthlyReportJobsAsync(
        ElderlyMonthlyReportJobRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.PRINT_ELDERLYBENEFITS, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await CreateReportService(context).CreateBatchAsync(
            user.Id, OperatorName(user), user.OrganizationId, request, ct);
        if (result.IsFailure)
        {
            return MapElderlyResult(context, result);
        }

        var job = result.Value;
        return Results.Json(new ElderlyMonthlyReportJobCreatedResponse(
            job.Id, job.JobNo, job.Status, job.JobKind));
    }

    private static async Task<IResult> ListApplicationsAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct,
        int? page,
        int? pageSize,
        string? status,
        string? keyword)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        var result = await CreateQueryService(context).ListApplicationsAsync(
            userId,
            page ?? 1,
            pageSize ?? ElderlyQueryService.DefaultPageSize,
            status,
            keyword,
            ct);

        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// GET /api/elderly/applications/idcard-check?idCard=&amp;excludeId=
    /// 高龄申请输入身份证后提前查重：未删除记录（Draft/Confirmed/Stopped）都算已存在；编辑时排除自身。
    /// </summary>
    private static async Task<IResult> CheckIdCardAsync(
        string? idCard,
        long? excludeId,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        var result = await CreateQueryService(context).CheckIdCardAsync(userId, idCard, excludeId, ct);
        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> GetApplicationDetailAsync(
        long id,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        var result = await CreateQueryService(context).GetApplicationDetailAsync(userId, id, ct);
        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> GetPendingAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        var result = await CreateQueryService(context).GetPendingAsync(userId, ct);
        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> ListReviewsAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct,
        int? page,
        int? pageSize,
        string? status,
        string? keyword)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        var result = await CreateQueryService(context).ListReviewsAsync(
            userId,
            page ?? 1,
            pageSize ?? ElderlyQueryService.DefaultPageSize,
            status,
            keyword,
            ct);

        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>GET /api/elderly/reviews/evaluate?reviewId=&amp;applicationId=&amp;idCard=&amp;historyId=</summary>
    private static async Task<IResult> EvaluateReviewAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct,
        long? reviewId,
        long? applicationId,
        string? idCard,
        long? historyId)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        var service = context.RequestServices.GetRequiredService<IElderlyApplicationService>();
        var result = await EvaluateReviewTargetAsync(
            service, reviewId, applicationId, idCard, historyId, ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>GET /api/elderly/reviews/completion?applicationId= —— 复核前档案必填项缺口检查。</summary>
    private static async Task<IResult> GetReviewCompletionAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct,
        long? applicationId)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (applicationId is not > 0)
        {
            return InvalidRequest(context, "applicationId 必须为正整数");
        }

        var service = context.RequestServices.GetRequiredService<IElderlyApplicationService>();
        var result = await service.GetReviewIncompleteFieldsAsync(applicationId.Value, ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>POST /api/elderly/reviews/history-archive —— 历史名册复核前补建/补全当前库档案。</summary>
    private static async Task<IResult> EnsureReviewHistoryArchiveAsync(
        ElderlyReviewTargetRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var service = context.RequestServices.GetRequiredService<IElderlyApplicationService>();
        var evalResult = await EvaluateReviewTargetAsync(
            service, request.ReviewId, request.ApplicationId, request.IdCard, request.HistoryId, ct);
        if (evalResult.IsFailure || evalResult.Value is null)
        {
            return MapElderlyResult(context, evalResult);
        }

        var result = await service.EnsureReviewHistoryArchiveAsync(
            evalResult.Value, OperatorName(user), ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(new { id = result.Value });
    }

    /// <summary>POST /api/elderly/reviews/confirm —— 确认复核（无变化仅落复核记录，有变化停旧建新）。</summary>
    private static async Task<IResult> ConfirmReviewAsync(
        ElderlyReviewConfirmRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var service = context.RequestServices.GetRequiredService<IElderlyApplicationService>();
        var evalResult = await EvaluateReviewTargetAsync(
            service, request.ReviewId, request.ApplicationId, request.IdCard, request.HistoryId, ct);
        if (evalResult.IsFailure || evalResult.Value is null)
        {
            return MapElderlyResult(context, evalResult);
        }

        var hasChange = evalResult.Value.HasChange;
        var result = await service.ConfirmReviewAsync(
            request.ReviewId,
            request.ApplicationId,
            request.IdCard,
            request.HistoryId,
            (request.ReviewOpinion ?? string.Empty).Trim(),
            OperatorName(user),
            ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(new
            {
                newApplicationId = hasChange ? result.Value : 0L,
                hasChange,
            });
    }

    private static async Task<Result<ElderlyReviewEvaluation>> EvaluateReviewTargetAsync(
        IElderlyApplicationService service,
        long? reviewId,
        long? applicationId,
        string? idCard,
        long? historyId,
        CancellationToken ct)
    {
        if (reviewId is > 0)
        {
            return await service.EvaluateReviewByPendingAsync(reviewId.Value, ct);
        }

        if (applicationId is > 0 || historyId is > 0 || !string.IsNullOrWhiteSpace(idCard))
        {
            return await service.EvaluateReviewAsync(
                applicationId is > 0 ? applicationId : null,
                string.IsNullOrWhiteSpace(idCard) ? null : idCard.Trim(),
                historyId is > 0 ? historyId : null,
                ct);
        }

        return Result.Failure<ElderlyReviewEvaluation>(
            ErrorCodes.VALIDATION_FAILED,
            "请提供复核记录ID、档案ID、导入名册ID或身份证号");
    }

    // ───────────────────────────── 表单 / 评估 / 导入 ─────────────────────────────

    private static async Task<IResult> GetApplicationFormAsync(
        long id,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var result = await CreateWriteService(context).GetFormAsync(id, ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> EvaluateApplicationAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct,
        string? idCard,
        string? applyDate)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var apply = DateTime.Today;
        if (!string.IsNullOrWhiteSpace(applyDate))
        {
            if (!DateTime.TryParseExact(
                    applyDate.Trim(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var parsed))
            {
                return InvalidRequest(context, "applyDate 格式应为 yyyy-MM-dd");
            }

            apply = parsed.Date;
        }

        var result = await CreateWriteService(context).EvaluateAsync(idCard, apply, ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> EvaluateSpecialPaybackAsync(
        ElderlySpecialEvaluationRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await CreateWriteService(context).EvaluateSpecialPaybackAsync(
            request.IdCard, request.StartMonth, request.EndMonth, request.IdentityEffectiveMonth, ct);

        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// POST /api/elderly/recover-amount/preview
    /// 高龄多发追缴金额试算：按年龄档逐月分段；去世人员死亡当月不计算（起算月不早于死亡次月）。
    /// </summary>
    private static async Task<IResult> PreviewRecoverAmountAsync(
        ElderlyRecoverAmountPreviewRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await CreateWriteService(context).PreviewRecoverAmountAsync(
            request.IdCard, request.StartMonth, request.EndMonth, request.DeathDate,
            request.IdentityEffectiveMonth, ct);

        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> GetImportedByCardAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct,
        string? idCard)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (string.IsNullOrWhiteSpace(idCard))
        {
            return InvalidRequest(context, "请填写身份证号");
        }

        var result = await CreateWriteService(context).GetImportedByIdCardAsync(idCard, ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> SearchImportedAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct,
        string? keyword)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var result = await CreateWriteService(context).SearchImportedAsync(keyword, ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    // ───────────────────────────── 写接口 ─────────────────────────────

    private static async Task<IResult> CreateApplicationAsync(
        ElderlyApplicationFormRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_CREATE, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await CreateWriteService(context).CreateAsync(
            user.Id, OperatorName(user), request, ct);

        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> UpdateApplicationAsync(
        long id,
        ElderlyApplicationFormRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await CreateWriteService(context).UpdateAsync(
            id, OperatorName(user), request, ct);

        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.NoContent();
    }

    private static async Task<IResult> ConfirmApplicationAsync(
        long id,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        var result = await CreateWriteService(context).ConfirmAsync(id, OperatorName(user), ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.NoContent();
    }

    private static async Task<IResult> DeleteApplicationAsync(
        long id,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_DELETE, ct);
        if (denied is not null)
        {
            return denied;
        }

        var result = await CreateWriteService(context).DeleteAsync(id, ct);
        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.NoContent();
    }

    // ───────────────────────────── 停发办理 ─────────────────────────────

    private static async Task<IResult> GetOperatorAddressAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        var empty = new ElderlyOperatorAddressDto(
            null, null, null, null, null,
            string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
            0, "当前账号未绑定区划，地址不可选择", []);

        if (user.OrganizationId is not > 0)
        {
            return Results.Json(empty);
        }

        var database = context.RequestServices.GetRequiredService<IDatabaseService>();

        // 直接按组织主键 JOIN 区划表：避免 IRegionService 首次全量预热导致表单地址等待数分钟。
        const string orgSql = @"
            SELECT o.province_id, o.city_id, o.county_id, o.town_id, o.village_id,
                   COALESCE(rp.province_name, '') AS province_name,
                   COALESCE(rcity.city_name, '') AS city_name,
                   COALESCE(rc.county_name, '') AS county_name,
                   COALESCE(rt.town_name, '') AS town_name,
                   COALESCE(rv.village_name, '') AS village_name
            FROM nc_sys_organizations o
            LEFT JOIN nc_regions_provinces rp ON rp.id = o.province_id
            LEFT JOIN nc_regions_cities rcity ON rcity.id = o.city_id
            LEFT JOIN nc_regions_counties rc ON rc.id = o.county_id
            LEFT JOIN nc_regions_towns rt ON rt.id = o.town_id
            LEFT JOIN nc_regions_villages rv ON rv.id = o.village_id
            WHERE o.id = $1
            LIMIT 1";

        var orgResult = await database.QuerySingleAsync<ElderlyOperatorAddressRow>(
            orgSql, ct, user.OrganizationId.Value);
        if (orgResult.IsFailure || orgResult.Value is null)
        {
            return Results.Json(empty);
        }

        var org = orgResult.Value;
        var lockLevel = ComputeAddressLockLevel(org);
        var scopeDescription = lockLevel switch
        {
            >= 5 => $"户籍地址限本单位管辖范围（{org.ProvinceName}{org.CityName}{org.CountyName}{org.TownName}{org.VillageName}）",
            >= 4 => $"户籍地址限本单位管辖范围（{org.ProvinceName}{org.CityName}{org.CountyName}{org.TownName}，村/社区可选）",
            >= 3 => $"户籍地址限本单位管辖范围（{org.ProvinceName}{org.CityName}{org.CountyName}，乡镇村可选）",
            >= 2 => $"户籍地址限本单位管辖范围（{org.ProvinceName}{org.CityName}，县乡村可选）",
            >= 1 => $"户籍地址限本省范围（{org.ProvinceName}）",
            _ => "当前账号未绑定区划，地址不可选择"
        };

        var villages = new List<ElderlyOperatorVillageDto>();
        if (org.TownId is > 0)
        {
            const string villageSql = @"
                SELECT id, village_name, village_code
                FROM nc_regions_villages
                WHERE town_id = $1 AND is_active = TRUE
                ORDER BY sort_order, id";
            var villageResult = await database.QueryAsync<ElderlyOperatorAddressVillageRow>(
                villageSql, ct, org.TownId.Value);
            if (villageResult.IsSuccess)
            {
                villages = (villageResult.Value ?? [])
                    .Select(item => new ElderlyOperatorVillageDto(
                        item.Id, item.VillageName ?? string.Empty, item.VillageCode ?? string.Empty))
                    .ToList();
            }
        }

        return Results.Json(new ElderlyOperatorAddressDto(
            org.ProvinceId,
            org.CityId,
            org.CountyId,
            org.TownId,
            org.VillageId,
            org.ProvinceName ?? string.Empty,
            org.CityName ?? string.Empty,
            org.CountyName ?? string.Empty,
            org.TownName ?? string.Empty,
            org.VillageName ?? string.Empty,
            lockLevel,
            scopeDescription,
            villages));
    }

    private static int ComputeAddressLockLevel(ElderlyOperatorAddressRow org)
    {
        if (org.VillageId is > 0 && !string.IsNullOrWhiteSpace(org.VillageName)) return 5;
        if (org.TownId is > 0 && !string.IsNullOrWhiteSpace(org.TownName)) return 4;
        if (org.CountyId is > 0 && !string.IsNullOrWhiteSpace(org.CountyName)) return 3;
        if (org.CityId is > 0 && !string.IsNullOrWhiteSpace(org.CityName)) return 2;
        if (org.ProvinceId is > 0 && !string.IsNullOrWhiteSpace(org.ProvinceName)) return 1;
        return 0;
    }

    private sealed class ElderlyOperatorAddressRow
    {
        public int? ProvinceId { get; set; }
        public int? CityId { get; set; }
        public int? CountyId { get; set; }
        public int? TownId { get; set; }
        public int? VillageId { get; set; }
        public string? ProvinceName { get; set; }
        public string? CityName { get; set; }
        public string? CountyName { get; set; }
        public string? TownName { get; set; }
        public string? VillageName { get; set; }
    }

    private sealed class ElderlyOperatorAddressVillageRow
    {
        public long Id { get; set; }
        public string? VillageName { get; set; }
        public string? VillageCode { get; set; }
    }

    private static async Task<IResult> GetStopStatsAsync(
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var statistics = context.RequestServices.GetRequiredService<IStatisticsService>();
        var stopResult = await statistics.GetElderlyStopStatsAsync(ct);
        var activeResult = await statistics.GetElderlyStatsAsync(ct);

        return Results.Json(new
        {
            activeCount = activeResult.IsSuccess ? activeResult.Value.ActiveCount : (int?)null,
            monthlyStopped = stopResult.IsSuccess ? stopResult.Value.MonthlyStopped : (int?)null,
        });
    }

    private static async Task<IResult> StopApplicationAsync(
        long id,
        ElderlyStopRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var service = context.RequestServices.GetRequiredService<IElderlyApplicationService>();
        var existing = await service.GetByIdAsync(id, ct);
        if (existing.IsFailure)
        {
            return MapElderlyResult(context, existing);
        }

        if (existing.Value is null)
        {
            return NotFound(context, "登记记录不存在或已删除");
        }

        if (!string.Equals(
                existing.Value.Status, ElderlyBenefitConstants.StatusConfirmed, StringComparison.Ordinal))
        {
            return InvalidRequest(context, "只有已确认（在享）人员才能停发");
        }

        if (!TryBuildStopValues(request, out var values, out var validation))
        {
            return InvalidRequest(context, validation!);
        }

        var result = await service.StopAsync(
            id,
            values.Reason,
            OperatorName(user),
            values.DueStopDate,
            values.DeathDate,
            values.IsRecover,
            values.RecoverStartMonth,
            values.RecoverEndMonth,
            values.RecoverAmount,
            values.Remark,
            ct);

        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.NoContent();
    }

    /// <summary>
    /// 导入名册「建档并停发」第一步：仅从导入名册建高龄档案（幂等，已建档返回现有档案 id），不停发。
    /// 前端拿到 id 后进入档案补全模式（ElderlyApplicationFormView mode=stop-completion），
    /// 补全保存后再进停发表单，对齐桌面端「先建档补全、保存后进入停发」流程。
    /// </summary>
    private static async Task<IResult> EnsureArchiveFromHistoryAsync(
        long historyId,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        var service = context.RequestServices.GetRequiredService<IElderlyApplicationService>();
        var migrateResult = await service.MigrateFromHistoryAsync(historyId, OperatorName(user), ct);
        if (migrateResult.IsFailure)
        {
            return MapElderlyResult(context, migrateResult);
        }

        var applicationId = migrateResult.Value;
        var appResult = await service.GetByIdAsync(applicationId, ct);
        var status = appResult.IsSuccess && appResult.Value is not null
            ? appResult.Value.Status
            : string.Empty;
        return Results.Json(new { id = applicationId, status });
    }

    /// <summary>导入名册“建档并停发”：先迁移建档，再按同一停发参数停发。</summary>
    private static async Task<IResult> StopFromHistoryAsync(
        long historyId,
        ElderlyStopRequest? request,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        if (!TryBuildStopValues(request, out var values, out var validation))
        {
            return InvalidRequest(context, validation!);
        }

        var service = context.RequestServices.GetRequiredService<IElderlyApplicationService>();
        var operatorName = OperatorName(user);
        var migrateResult = await service.MigrateFromHistoryAsync(historyId, operatorName, ct);
        if (migrateResult.IsFailure)
        {
            return MapElderlyResult(context, migrateResult);
        }

        var applicationId = migrateResult.Value;
        var result = await service.StopAsync(
            applicationId,
            values.Reason,
            operatorName,
            values.DueStopDate,
            values.DeathDate,
            values.IsRecover,
            values.RecoverStartMonth,
            values.RecoverEndMonth,
            values.RecoverAmount,
            values.Remark,
            ct);

        return result.IsFailure
            ? MapElderlyResult(context, result)
            : Results.Json(new { id = applicationId });
    }

    private sealed record StopValues(
        string Reason,
        DateTime? DueStopDate,
        DateTime? DeathDate,
        bool IsRecover,
        string RecoverStartMonth,
        string RecoverEndMonth,
        decimal RecoverAmount,
        string Remark);

    private static bool TryBuildStopValues(
        ElderlyStopRequest request,
        out StopValues values,
        out string? error)
    {
        values = default!;
        error = null;

        var reasonKey = (request.StopReason ?? string.Empty).Trim();
        if (reasonKey.Length == 0)
        {
            error = "请选择停发原因";
            return false;
        }

        string reason;
        if (string.Equals(reasonKey, ElderlyBenefitConstants.StopReasonOther, StringComparison.Ordinal))
        {
            var other = (request.OtherReasonText ?? string.Empty).Trim();
            if (other.Length == 0)
            {
                error = "请填写“其他”停发原因说明";
                return false;
            }

            reason = other;
        }
        else
        {
            reason = reasonKey;
        }

        if (string.Equals(reasonKey, ElderlyBenefitConstants.StopReasonDeceased, StringComparison.Ordinal)
            && request.DeathDate is null)
        {
            error = "请选择死亡日期";
            return false;
        }

        var start = string.Empty;
        var end = string.Empty;
        var amount = 0m;
        if (request.IsRecover)
        {
            if (!TryReadMonth(request.RecoverStartMonth, out start))
            {
                error = "追缴起算月格式应为 yyyy-MM";
                return false;
            }

            if (!TryReadMonth(request.RecoverEndMonth, out end))
            {
                error = "追缴止算月格式应为 yyyy-MM";
                return false;
            }

            if (string.CompareOrdinal(start, end) > 0)
            {
                error = "追缴止算月不能早于起算月";
                return false;
            }

            // 高龄多发：去世人员死亡当月不计算，追缴起算月不得早于死亡次月
            var deathRuleError = ElderlyRecoverPeriod.ValidateRange(
                reasonKey, request.DeathDate?.Date, start, end);
            if (deathRuleError is not null)
            {
                error = deathRuleError;
                return false;
            }

            amount = request.RecoverAmount ?? 0m;
            if (amount < 0)
            {
                error = "追缴金额不能为负数";
                return false;
            }
        }

        values = new StopValues(
            reason,
            (request.DueStopDate ?? DateTime.Today).Date,
            request.DeathDate?.Date,
            request.IsRecover,
            start,
            end,
            amount,
            (request.Remark ?? string.Empty).Trim());
        return true;
    }

    private static bool TryReadMonth(string? raw, out string month)
    {
        month = string.Empty;
        var value = (raw ?? string.Empty).Trim();
        if (!DateTime.TryParseExact(
                value,
                "yyyy-MM",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            return false;
        }

        month = parsed.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return true;
    }

    // ───────────────────────────── OCR ─────────────────────────────

    private static async Task<IResult> RecognizeIdCardAsync(
        IFormFile? file,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        // OCR 只用于表单录入辅助，查看权限即可；新增/编辑权限在保存时再校验。
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.ELDERLY_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (file is null || file.Length <= 0)
        {
            return InvalidRequest(context, "请选择要识别的身份证图片");
        }

        if (file.Length > MaxOcrUploadBytes)
        {
            return InvalidRequest(context, "身份证图片不能超过 10MB");
        }

        if (string.IsNullOrWhiteSpace(file.ContentType)
            || !file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return InvalidRequest(context, "仅支持图片文件");
        }

        await using var stream = file.OpenReadStream();
        var result = await CreateOcrService(context).RecognizeIdCardAsync(stream, ct);

        if (result.IsFailure)
        {
            return MapOcrResult(context, result);
        }

        return Results.Json(result.Value);
    }

    // ───────────────────────────── 服务装配 ─────────────────────────────

    /// <summary>
    /// Program.cs 未注册本模块查询服务（共享文件不在本批改动范围），
    /// 依赖均已注册，这里按请求从 RequestServices 解析后组合。
    /// </summary>
    private static ElderlyQueryService CreateQueryService(HttpContext context)
    {
        var services = context.RequestServices;
        return new ElderlyQueryService(
            services.GetRequiredService<IDatabaseService>(),
            services.GetRequiredService<DataScopeFilterBuilder>(),
            services.GetRequiredService<IElderlyApplicationService>(),
            services.GetRequiredService<IStatisticsService>(),
            services.GetRequiredService<ILoggerService>());
    }

    /// <summary>写服务同样按请求组装（无状态：每次请求新建，避免跨请求共享可变状态）。</summary>
    private static ElderlyApplicationWriteService CreateWriteService(HttpContext context)
    {
        var services = context.RequestServices;
        return new ElderlyApplicationWriteService(
            services.GetRequiredService<IElderlyApplicationService>(),
            services.GetRequiredService<IRegionService>(),
            services.GetRequiredService<ILoggerService>());
    }

    /// <summary>高龄月报表服务：统计与批量任务共用同一套 Core 口径。</summary>
    private static ElderlyMonthlyReportService CreateReportService(HttpContext context)
    {
        var services = context.RequestServices;
        return new ElderlyMonthlyReportService(
            services.GetRequiredService<IElderlyApplicationService>(),
            services.GetRequiredService<ArchivePrintQueueService>(),
            services.GetRequiredService<PrinterBindingService>(),
            services.GetRequiredService<IDatabaseService>(),
            services.GetRequiredService<ILoggerService>());
    }

    private static ElderlyOcrService CreateOcrService(HttpContext context)
        => new(context.RequestServices.GetRequiredService<ILoggerService>());

    // ───────────────────────────── 通用 ─────────────────────────────

    /// <summary>操作人一律取会话中的登录用户名，不接受前端传入。</summary>
    private static string OperatorName(UserDto user)
        => string.IsNullOrWhiteSpace(user.Username) ? user.FullName ?? "System" : user.Username;

    /// <summary>
    /// 高龄写接口错误出口：未找到 404、身份证重复/唯一冲突 409、校验/配置 400，其余交统一映射。
    /// </summary>
    private static IResult MapElderlyResult(HttpContext context, Result result)
    {
        if (result.ErrorCode is ErrorCodes.RECORD_NOT_FOUND
            or ErrorCodes.NOT_FOUND
            or ErrorCodes.APPLICATION_NOT_FOUND)
        {
            return ApiErrors.Write(
                context, StatusCodes.Status404NotFound,
                ApiErrorCodes.NotFound, result.Message);
        }

        if (result.ErrorCode is ErrorCodes.DUPLICATE_ID_CARD)
        {
            return ApiErrors.Write(
                context, StatusCodes.Status409Conflict,
                ErrorCodes.DUPLICATE_ID_CARD, result.Message);
        }

        if (result.ErrorCode is ErrorCodes.DB_UNIQUE_VIOLATION or ErrorCodes.CONCURRENCY_CONFLICT)
        {
            return ApiErrors.Write(
                context, StatusCodes.Status409Conflict,
                "CONFLICT", result.Message);
        }

        if (result.ErrorCode is ErrorCodes.VALIDATION_FAILED
            or ErrorCodes.INVALID_ID_CARD
            or ErrorCodes.REQUIRED_FIELD_MISSING
            or ErrorCodes.CONFIG_NOT_FOUND)
        {
            return ApiErrors.Write(
                context, StatusCodes.Status400BadRequest,
                ApiErrorCodes.ValidationError, result.Message);
        }

        return ApiErrors.FromResult(context, result);
    }

    /// <summary>OCR 错误映射：图片问题 400、服务未配置/不可达 503、识别/超时 502。</summary>
    private static IResult MapOcrResult(HttpContext context, Result result)
    {
        var status = result.ErrorCode switch
        {
            ErrorCodes.OCR_SERVICE_UNREACHABLE => StatusCodes.Status503ServiceUnavailable,
            ErrorCodes.OCR_IMAGE_INVALID or ErrorCodes.OCR_NO_FIELD => StatusCodes.Status400BadRequest,
            ErrorCodes.OCR_TIMEOUT or ErrorCodes.OCR_RECOGNIZE_FAILED => StatusCodes.Status502BadGateway,
            ErrorCodes.CANCELLED => StatusCodes.Status408RequestTimeout,
            _ => StatusCodes.Status502BadGateway
        };

        return ApiErrors.Write(
            context,
            status,
            result.ErrorCode ?? ApiErrorCodes.InternalError,
            result.Message);
    }

    private static IResult InvalidRequest(HttpContext context, string message)
        => ApiErrors.Write(
            context,
            StatusCodes.Status400BadRequest,
            ApiErrorCodes.ValidationError,
            message);

    private static IResult NotFound(HttpContext context, string message)
        => ApiErrors.Write(
            context,
            StatusCodes.Status404NotFound,
            ApiErrorCodes.NotFound,
            message);

    private static IResult Unauthorized(HttpContext context)
        => ApiErrors.Write(
            context,
            StatusCodes.Status401Unauthorized,
            ApiErrorCodes.AuthRequired,
            "请先登录");
}
