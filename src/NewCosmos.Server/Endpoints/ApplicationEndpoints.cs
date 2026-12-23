using NewCosmos.Constants;
using NewCosmos.Server.Contracts;
using NewCosmos.Server.Infrastructure;
using NewCosmos.Server.Services;
using NewCosmos.Services.Domain.Reporting;
using NewCosmos.Services.UserManagement;

namespace NewCosmos.Server.Endpoints;

/// <summary>
/// P1 申请只读接口。登录会话 + INCOME_VIEW 权限码，并按当前用户数据范围过滤
/// （数据范围由服务端解析，不信任前端传入的 userId/orgId）。
/// </summary>
public static class ApplicationEndpoints
{
    public static IEndpointRouteBuilder MapApplicationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/applications", ListAsync);
        app.MapGet("/api/applications/remote-assistance", ListRemoteAsync);
        app.MapGet("/api/applications/{id}", GetDetailAsync);
        app.MapPost("/api/applications/{id}/report-attribution", UpdateReportAttributionAsync);
        return app;
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        ApplicationQueryService applications,
        DataScopeFilterBuilder dataScope,
        INewPermissionService permissions,
        CancellationToken ct,
        int? page,
        int? pageSize,
        string? keyword,
        string? status)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var userId = context.GetUserId();
        if (userId is null)
        {
            return Unauthorized(context);
        }

        // 基础筛选参数个数决定数据范围占位符起点（见 CountFilterParameters）。
        var scope = await dataScope.BuildAsync(
            userId.Value,
            DataScopeTarget.Applications,
            "a",
            ApplicationQueryService.CountFilterParameters(status, keyword) + 1,
            ct);

        var result = await applications.ListAsync(
            page ?? 1,
            pageSize ?? ApplicationQueryService.DefaultPageSize,
            keyword,
            status,
            scope,
            ct);

        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> ListRemoteAsync(
        HttpContext context,
        ApplicationQueryService applications,
        DataScopeFilterBuilder dataScope,
        INewPermissionService permissions,
        CancellationToken ct,
        int? page,
        int? pageSize,
        string? keyword,
        string? status)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var userId = context.GetUserId();
        if (userId is null)
        {
            return Unauthorized(context);
        }

        var scope = await dataScope.BuildAsync(
            userId.Value,
            DataScopeTarget.Applications,
            "a",
            ApplicationQueryService.CountFilterParameters(status, keyword) + 1,
            ct);

        var result = await applications.ListRemoteAsync(
            page ?? 1,
            pageSize ?? ApplicationQueryService.DefaultPageSize,
            keyword,
            status,
            scope,
            ct);

        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> GetDetailAsync(
        string id,
        HttpContext context,
        ApplicationQueryService applications,
        DataScopeFilterBuilder dataScope,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var userId = context.GetUserId();
        if (userId is null)
        {
            return Unauthorized(context);
        }

        if (!long.TryParse(id, out var applicationId) || applicationId <= 0)
        {
            return ApiErrors.Write(context, StatusCodes.Status400BadRequest,
                ApiErrorCodes.ValidationError, "申请 ID 无效");
        }

        // 详情 id 固定 $1，数据范围参数从 $2 开始，防止按 id 越权读取其它乡镇档案。
        var scope = await dataScope.BuildAsync(
            userId.Value, DataScopeTarget.Applications, "a", 2, ct);

        var result = await applications.GetDetailAsync(applicationId, scope, ct);
        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// 设置/清除月报补报归属（report_date）。仅 CHANGE_MANAGE 权限 + 数据范围内可操作；
    /// 仅调整月报归属，不改 death_date/stop_date/change_date。
    /// </summary>
    private static async Task<IResult> UpdateReportAttributionAsync(
        string id,
        ReportAttributionRequest? request,
        HttpContext context,
        ApplicationQueryService applications,
        DataScopeFilterBuilder dataScope,
        INewPermissionService permissions,
        IMonthlyReportService reports,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.CHANGE_MANAGE, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (!long.TryParse(id, out var applicationId) || applicationId <= 0)
        {
            return ApiErrors.Write(context, StatusCodes.Status400BadRequest,
                ApiErrorCodes.ValidationError, "申请 ID 无效");
        }

        if (request is null)
        {
            return ApiErrors.Write(context, StatusCodes.Status400BadRequest,
                ApiErrorCodes.ValidationError, "请求体不能为空");
        }

        // 数据范围闸门：占用 id 固定 $1，scope 参数从 $2 开始
        var scope = await dataScope.BuildAsync(
            user.Id, DataScopeTarget.Applications, "a", 2, ct);
        var detailResult = await applications.GetDetailAsync(applicationId, scope, ct);
        if (detailResult.IsFailure)
        {
            return ApiErrors.FromResult(context, detailResult);
        }

        var result = await reports.AdjustReportAttributionAsync(
            applicationId, request.Year, request.Month, user.FullName ?? user.Username, ct);
        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(new
            {
                applicationId = result.Value.ApplicationId,
                reportDate = result.Value.ReportDate?.ToString("yyyy-MM-dd"),
                stopDate = result.Value.StopDate?.ToString("yyyy-MM-dd"),
                deathDate = result.Value.DeathDate?.ToString("yyyy-MM-dd"),
                status = result.Value.Status
            });
    }

    private static IResult Unauthorized(HttpContext context)
        => ApiErrors.Write(context, StatusCodes.Status401Unauthorized,
            ApiErrorCodes.AuthRequired, "请先登录");
}
