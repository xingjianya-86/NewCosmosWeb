using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Server.Contracts;
using NewCosmos.Server.Infrastructure;
using NewCosmos.Server.Services;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.Reporting;
using NewCosmos.Services.Domain.SocialAssistance;
using NewCosmos.Services.Domain.UserManagement;
using NewCosmos.Services.UserManagement;

namespace NewCosmos.Server.Endpoints;

/// <summary>
/// 低收入人口认定五步表单接口。
/// 所有端点先校验登录会话 + 权限码；读写单条档案前由 ApplicationFormService
/// 叠加 DataScopeFilterBuilder 数据范围（不信任前端 userId/orgId）。
/// </summary>
public static class ApplicationFormEndpoints
{
    public static IEndpointRouteBuilder MapApplicationFormEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/applications/{id}/form", GetFormAsync);
        app.MapPost("/api/applications/income-preview", PreviewIncomeAsync);
        app.MapPost("/api/applications/reason-preview", PreviewReasonAsync);
        app.MapGet("/api/applications/asset-source/{assetCheckId}", GetAssetSourceAsync);
        app.MapPost("/api/applications/form", CreateAsync);
        app.MapPut("/api/applications/{id}/form", UpdateAsync);
        app.MapPost("/api/applications/{id}/classify", ClassifyAsync);
        // 家庭成员变更模式 Step5 分类判定试算（只算不落库，对齐桌面内存判定；提交时才正式落库）
        app.MapPost("/api/applications/{id}/member-change-classify-preview", PreviewMemberChangeClassificationAsync);
        // 复核模式 Step5 分类判定试算（事务内试算后回滚，不修改旧档）
        app.MapPost("/api/applications/{id}/review-classify-preview", PreviewReviewClassificationAsync);
        app.MapPost("/api/applications/{id}/support-mode", UpdateSupportModeAsync);
        app.MapGet("/api/applications/{id}/capability-assessment", GetCapabilityAssessmentAsync);
        app.MapPut("/api/applications/{id}/capability-assessment", SaveCapabilityAssessmentAsync);
        app.MapGet("/api/applications/support-institutions", GetSupportInstitutionsAsync);
        app.MapPost("/api/applications/{id}/application-date", ChangeApplicationDateAsync);
        app.MapPost("/api/applications/{id}/complete", CompleteAsync);
        app.MapPost("/api/applications/{id}/remote-complete", CompleteRemoteAssistanceAsync);
        app.MapPost("/api/applications/{id}/visits", AddVisitAsync);
        app.MapGet("/api/applications/{id}/imports/subsidies", GetSubsidyImportsAsync);
        app.MapGet("/api/applications/{id}/imports/land-confirmation", GetLandConfirmationImportsAsync);
        app.MapGet("/api/applications/{id}/imports/bank-flow", GetBankFlowImportsAsync);
        app.MapDelete("/api/applications/{id}", DeleteAsync);
        return app;
    }

    private static async Task<IResult> GetFormAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (ReadMode(context, out var mode) is { } modeError)
        {
            return modeError;
        }

        if (await RequireChangeManageForModeAsync(context, permissions, mode, ct) is { } changeDenied)
        {
            return changeDenied;
        }

        var result = await forms.GetFormAsync(applicationId, userId, ct, mode, OperatorName(context.GetCurrentUser()!));
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// 收入核算实时预览：按当前表单值计算四项汇总，不落库。
    /// 只读接口，权限与表单读取一致（INCOME_VIEW）；已有申请仍走数据范围校验。
    /// </summary>
    private static async Task<IResult> PreviewIncomeAsync(
        ApplicationFormSaveRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await forms.PreviewIncomeAsync(request, userId, ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// 原因详情实时预览：按当前表单值生成「家庭情况说明」，不落库。
    /// 只读接口，权限与表单读取一致（INCOME_VIEW）；已有申请仍走数据范围校验。
    /// </summary>
    private static async Task<IResult> PreviewReasonAsync(
        ApplicationFormSaveRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await forms.PreviewApplicationReasonAsync(request, userId, ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// 五步表单右侧「来源数据」：按资产核对记录 ID 取详情（含同批次家庭成员）。
    /// 核对模块的 <c>/api/asset-verification/tasks/{id}</c> 要求 ASSET_VIEW，而表单用户只有
    /// INCOME_*，故在此新增表单侧端点，权限用 <see cref="PermissionCodes.INCOME_VIEW"/>；
    /// 查询本身复用 <see cref="AssetVerificationQueryService.GetDetailAsync"/>（其数据范围
    /// 仍按 AssetChecks 口径，越权/不存在统一 404），不在此重抄 SQL。
    /// </summary>
    private static async Task<IResult> GetAssetSourceAsync(
        string assetCheckId,
        HttpContext context,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        if (ParseId(assetCheckId) is not { } checkId)
        {
            return InvalidRequest(context, "资产核对记录 ID 无效");
        }

        var result = await CreateAssetQueryService(context).GetDetailAsync(userId, checkId, ct);
        return result.IsFailure
            ? ApiErrors.FromResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> CreateAsync(
        ApplicationFormSaveRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_CREATE, ct);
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

        var result = await forms.CreateAsync(request, user.Id, OperatorName(user), ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> UpdateAsync(
        string id,
        ApplicationFormSaveRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        if (ReadMode(context, out var mode) is { } modeError)
        {
            return modeError;
        }

        if (await RequireChangeManageForModeAsync(context, permissions, mode, ct) is { } changeDenied)
        {
            return changeDenied;
        }

        var result = await forms.UpdateAsync(applicationId, request, user.Id, OperatorName(user), ct, mode);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> ClassifyAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (ReadMode(context, out var mode) is { } modeError)
        {
            return modeError;
        }

        if (await RequireChangeManageForModeAsync(context, permissions, mode, ct) is { } changeDenied)
        {
            return changeDenied;
        }

        var result = await forms.ClassifyAsync(applicationId, user.Id, OperatorName(user), ct, mode);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> PreviewMemberChangeClassificationAsync(
        string id,
        ApplicationFormSaveRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        var changeDenied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.CHANGE_MANAGE, ct);
        if (changeDenied is not null)
        {
            return changeDenied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await forms.PreviewMemberChangeClassificationAsync(
            applicationId, request, user.Id, OperatorName(user), ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    private static Task<IResult> PreviewReviewClassificationAsync(
        string id,
        ApplicationFormSaveRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
        => PreviewClassificationCoreAsync(
            id, request, context, forms, permissions,
            (applicationId, body, userId, operatorName, token) =>
                forms.PreviewReviewClassificationAsync(applicationId, body, userId, operatorName, token),
            ct);

    private static async Task<IResult> PreviewClassificationCoreAsync(
        string id,
        ApplicationFormSaveRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        Func<long, ApplicationFormSaveRequest, int, string, CancellationToken, Task<Result<ApplicationFormDto>>> handler,
        CancellationToken ct)
    {
        _ = forms;
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        var changeDenied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.CHANGE_MANAGE, ct);
        if (changeDenied is not null)
        {
            return changeDenied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await handler(applicationId, request, user.Id, OperatorName(user), ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// 更新特困供养方式/供养机构（Step5）。body：{ supportType: "Centralized|Scattered", institutionId? }。
    /// 写主表 destitute_support_type / support_institution_id 后立即重新判定，返回最新 classification。
    /// </summary>
    /// <summary>
    /// 读取申请人的生活自理能力评估（Step5 供养信息）。无记录时按 PC 口径返回默认值。
    /// </summary>
    private static async Task<IResult> GetCapabilityAssessmentAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        ICapabilityAssessmentService assessments,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        // 复用表单读取做数据范围校验（越权统一 404，不泄露存在性）。
        var scopeResult = await forms.GetFormAsync(applicationId, user.Id, ct);
        if (scopeResult.IsFailure)
        {
            return MapResult(context, scopeResult);
        }

        var result = await assessments.GetByApplicationIdAsync(applicationId, ct);
        if (result.IsFailure)
        {
            return MapResult(context, result);
        }

        var assessment = result.Value;
        if (assessment is null)
        {
            var defaultName = string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName;
            var fallback = new CapabilityAssessment
            {
                ApplicationId = applicationId,
                AssessmentDate = DateTime.Today,
                AssessorName = defaultName ?? string.Empty,
            };
            return Results.Json(ToCapabilityAssessmentDto(fallback));
        }

        return Results.Json(ToCapabilityAssessmentDto(assessment));
    }

    /// <summary>
    /// 保存申请人的生活自理能力评估。完成项目数与自理等级由 6 项标志计算，
    /// 落库复用 Core ICapabilityAssessmentService。
    /// </summary>
    private static async Task<IResult> SaveCapabilityAssessmentAsync(
        string id,
        CapabilityAssessmentSaveRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        ICapabilityAssessmentService assessments,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var dateText = (request.AssessmentDate ?? string.Empty).Trim();
        if (!DateTime.TryParseExact(
                dateText,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var assessmentDate))
        {
            return InvalidRequest(context, "评估日期格式应为 YYYY-MM-DD");
        }

        var scopeResult = await forms.GetFormAsync(applicationId, user.Id, ct);
        if (scopeResult.IsFailure)
        {
            return MapResult(context, scopeResult);
        }

        var existingResult = await assessments.GetByApplicationIdAsync(applicationId, ct);
        if (existingResult.IsFailure)
        {
            return MapResult(context, existingResult);
        }

        var assessment = new CapabilityAssessment
        {
            Id = existingResult.Value?.Id ?? 0,
            ApplicationId = applicationId,
            AssessmentDate = assessmentDate,
            AssessorName = (request.AssessorName ?? string.Empty).Trim(),
            Eating = request.Eating ? 1 : 0,
            Dressing = request.Dressing ? 1 : 0,
            GettingInOutOfBed = request.GettingInOutOfBed ? 1 : 0,
            UsingToilet = request.UsingToilet ? 1 : 0,
            IndoorWalking = request.IndoorWalking ? 1 : 0,
            Bathing = request.Bathing ? 1 : 0,
            Remark = (request.Remark ?? string.Empty).Trim(),
        };

        var saved = await assessments.SaveAsync(assessment, ct);
        if (saved.IsFailure)
        {
            return MapResult(context, saved);
        }

        var savedAssessment = new CapabilityAssessment
        {
            Id = saved.Value,
            ApplicationId = assessment.ApplicationId,
            AssessmentDate = assessment.AssessmentDate,
            AssessorName = assessment.AssessorName,
            Eating = assessment.Eating,
            Dressing = assessment.Dressing,
            GettingInOutOfBed = assessment.GettingInOutOfBed,
            UsingToilet = assessment.UsingToilet,
            IndoorWalking = assessment.IndoorWalking,
            Bathing = assessment.Bathing,
            Remark = assessment.Remark,
        };
        return Results.Json(ToCapabilityAssessmentDto(savedAssessment));
    }

    private static CapabilityAssessmentDto ToCapabilityAssessmentDto(CapabilityAssessment assessment)
        => new(
            assessment.Id,
            assessment.ApplicationId,
            assessment.AssessmentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            assessment.AssessorName ?? string.Empty,
            assessment.Eating != 0,
            assessment.Dressing != 0,
            assessment.GettingInOutOfBed != 0,
            assessment.UsingToilet != 0,
            assessment.IndoorWalking != 0,
            assessment.Bathing != 0,
            assessment.CompletedItems,
            assessment.SelfCareLevel,
            assessment.CareLevel,
            assessment.Remark ?? string.Empty);

    private static async Task<IResult> UpdateSupportModeAsync(
        string id,
        ApplicationFormSupportModeRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        if (ReadMode(context, out var mode) is { } modeError)
        {
            return modeError;
        }

        if (await RequireChangeManageForModeAsync(context, permissions, mode, ct) is { } changeDenied)
        {
            return changeDenied;
        }

        var result = await forms.UpdateSupportModeAsync(
            applicationId, request, user.Id, OperatorName(user), ct, mode);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// 供养机构选项（Step5）。数据源 = 机构管理页勾了「特困供养机构」的机构
    /// （<c>nc_sys_organizations.is_special_care_institution</c>）；旧表
    /// <c>nc_biz_support_institutions</c> 已废弃，原实现恒返回空数组 → 集中供养时下拉永远为空。
    /// <para>
    /// 不做数据范围过滤：这是「把人送到哪家机构」的参照名录，跨乡镇/区县机构同样可选；
    /// 仍要求 INCOME_VIEW 权限，且只回名称/地址/电话（费用与床位机构管理不维护，按 0 返回，
    /// 前端只消费 id/name/address/phone）。
    /// </para>
    /// </summary>
    private static async Task<IResult> GetSupportInstitutionsAsync(
        HttpContext context,
        INewPermissionService permissions,
        IOrganizationService organizations,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        var result = await organizations.GetSpecialCareInstitutionsAsync(ct);
        if (result.IsFailure)
        {
            return MapResult(context, result);
        }

        var items = (result.Value ?? [])
            .Select(org => new ApplicationSupportInstitutionDto(
                org.Id, org.Name, org.Address, org.Phone,
                BedFee: 0m, CareFee: 0m, TotalFee: 0m,
                Capacity: 0, CurrentOccupancy: 0))
            .ToList();

        return Results.Json(items);
    }

    /// <summary>
    /// 修改申请日期（旧版 Step1「改期」）：请求体 { "newDate": "yyyy-MM-dd" }。
    /// 权限沿用表单编辑码；数据范围复用表单读取链路（内部即 LoadInScopeAsync），
    /// 越权与不存在统一 404。状态闸（仅 Draft 且 current_step&lt;5）、日期上下限、
    /// 编号重取与审计全部由 Core ChangeApplicationDateAsync 负责，端点不绕过。
    /// </summary>
    private static async Task<IResult> ChangeApplicationDateAsync(
        string id,
        ApplicationDateChangeRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        IApplicationService applications,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        if (!DateTime.TryParseExact(
                request.NewDate,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var newDate))
        {
            return InvalidRequest(context, "申请日期格式无效，应为 yyyy-MM-dd");
        }

        // 数据范围闸：GetFormAsync 首步即 LoadInScopeAsync（越权与不存在均 404）。
        var scopeResult = await forms.GetFormAsync(applicationId, user.Id, ct);
        if (scopeResult.IsFailure)
        {
            return MapResult(context, scopeResult);
        }

        var result = await applications.ChangeApplicationDateAsync(
            applicationId, newDate, OperatorName(user), ct);
        if (result.IsFailure)
        {
            // 同日序号并发被占用：改为可重试的 409，而不是通用 DB 500。
            if (result.ErrorCode == ErrorCodes.DB_UNIQUE_VIOLATION)
            {
                return ApiErrors.Write(
                    context,
                    StatusCodes.Status409Conflict,
                    "CONFLICT",
                    result.Message ?? "申请编号撞号，请重试");
            }

            return MapResult(context, result);
        }

        return Results.Json(result.Value);
    }

    private static async Task<IResult> CompleteAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        var result = await forms.CompleteAsync(applicationId, user.Id, OperatorName(user), ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> CompleteRemoteAssistanceAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        var result = await forms.CompleteRemoteAssistanceAsync(applicationId, user.Id, OperatorName(user), ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> AddVisitAsync(
        string id,
        ApplicationVisitCreateRequest? request,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_EDIT, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        if (request is null)
        {
            return InvalidRequest(context, "请求体不能为空");
        }

        var result = await forms.AddVisitAsync(
            applicationId, request, user.Id, OperatorName(user), ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    // ───────────────────────────── Step3 导入（只读） ─────────────────────────────

    /// <summary>
    /// 补贴导入：返回申请人 + 共同生活成员名下的年度种植补贴，前端放入表单后随 PUT /form 保存。
    /// </summary>
    private static async Task<IResult> GetSubsidyImportsAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        var result = await forms.GetSubsidyImportsAsync(applicationId, userId, ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// 土地确权导入：返回申请人 + 共同生活成员姓名匹配的确权地块，前端放入表单后随 PUT /form 保存。
    /// </summary>
    private static async Task<IResult> GetLandConfirmationImportsAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        var result = await forms.GetLandConfirmationImportsAsync(applicationId, userId, ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    /// <summary>
    /// 银行流水核对带入：按申请人 + 共同生活成员身份证从最新核对批次带出成员流水明细、
    /// 汇总与超阈值提示。只读；身份证清单由服务端按主表/成员行收集，**不接受前端传入身份证**
    /// （数据范围越权与不存在统一 404）。前端把合计余额写入金融资产存款额后随 PUT /form 保存。
    /// </summary>
    private static async Task<IResult> GetBankFlowImportsAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_VIEW, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetUserId() is not { } userId)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        var result = await forms.GetBankFlowImportsAsync(applicationId, userId, ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.Json(result.Value);
    }

    private static async Task<IResult> DeleteAsync(
        string id,
        HttpContext context,
        ApplicationFormService forms,
        INewPermissionService permissions,
        CancellationToken ct)
    {
        var denied = await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.INCOME_DELETE, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (context.GetCurrentUser() is not { } user)
        {
            return Unauthorized(context);
        }

        if (ParseId(id) is not { } applicationId)
        {
            return InvalidId(context);
        }

        var result = await forms.DeleteAsync(applicationId, user.Id, OperatorName(user), ct);
        return result.IsFailure
            ? MapResult(context, result)
            : Results.NoContent();
    }

    private static long? ParseId(string id)
        => long.TryParse(id, out var value) && value > 0 ? value : null;

    /// <summary>
    /// 读取并校验表单入口模式（query <c>mode</c>）。null/空 = 普通编辑；
    /// 白名单外的值一律 400——拼错的模式名若被静默忽略，会按普通编辑打开，
    /// 锁定矩阵与准入校验全部落空。返回非 null 表示应直接以该结果响应。
    /// </summary>
    private static IResult? ReadMode(HttpContext context, out string? mode)
    {
        var raw = context.Request.Query["mode"].ToString();
        mode = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        if (ApplicationFormModes.IsKnown(mode))
        {
            return null;
        }

        return InvalidRequest(context, $"未知的表单模式：{mode}");
    }

    /// <summary>
    /// 变更流程模式（经济复核 / 家庭信息修正 / 编辑家庭信息 / 家庭成员变更）的入口权限：
    /// 对齐桌面 <c>ChangeViewModel.EnsureChangeManagePermissionAsync</c>，直接输入 URL 也要求
    /// CHANGE_MANAGE。普通编辑/草稿模式不额外拦截（维持原 INCOME_VIEW/INCOME_EDIT 口径）。
    /// </summary>
    private static async Task<IResult?> RequireChangeManageForModeAsync(
        HttpContext context,
        INewPermissionService permissions,
        string? mode,
        CancellationToken ct)
    {
        if (!ApplicationFormModes.IsChangeFlowMode(mode))
        {
            return null;
        }

        return await EndpointSecurity.RequirePermissionAsync(
            context, permissions, PermissionCodes.CHANGE_MANAGE, ct);
    }

    /// <summary>
    /// AssetVerificationQueryService 未注册进 DI（核对模块按请求从 RequestServices 组合），
    /// 表单侧沿用同一组合方式，避免为单个端点改共享注册。
    /// </summary>
    private static AssetVerificationQueryService CreateAssetQueryService(HttpContext context)
    {
        var services = context.RequestServices;
        return new AssetVerificationQueryService(
            services.GetRequiredService<IDatabaseService>(),
            services.GetRequiredService<IStatisticsService>(),
            services.GetRequiredService<DataScopeFilterBuilder>());
    }

    /// <summary>操作人一律取会话中的登录用户名，不接受前端传入。</summary>
    private static string OperatorName(UserDto user)
        => string.IsNullOrWhiteSpace(user.Username) ? user.FullName ?? "System" : user.Username;

    /// <summary>
    /// 业务错误统一出口：共享 ApiErrors.Map 未覆盖的冲突/重复类错误在此收敛为
    /// 前端可读的 400/409，避免落入默认 500。
    /// </summary>
    private static IResult MapResult(HttpContext context, Result result)
    {
        if (result.ErrorCode is ErrorCodes.DUPLICATE_ID_CARD or ErrorCodes.INVALID_TRANSITION)
        {
            return ApiErrors.Write(
                context, StatusCodes.Status400BadRequest,
                ApiErrorCodes.ValidationError, result.Message);
        }

        if (result.ErrorCode == ErrorCodes.CONCURRENCY_CONFLICT)
        {
            return ApiErrors.Write(
                context, StatusCodes.Status409Conflict,
                "CONFLICT", result.Message);
        }

        // 变更入口准入失败（家庭信息修正的周期/状态闸）：文案与桌面提示逐字对齐，
        // 必须原样透传——ApiErrors.Map 对这两个未知码会替换成通用「服务器内部错误」。
        if (result.ErrorCode is ErrorCodes.ECONOMIC_REVIEW_OUT_OF_PERIOD
            or ErrorCodes.ECONOMIC_REVIEW_INVALID_STATUS)
        {
            return ApiErrors.Write(
                context, StatusCodes.Status400BadRequest,
                ApiErrorCodes.ValidationError, result.Message);
        }

        if (result.ErrorCode is ErrorCodes.APPLICATION_NOT_FOUND or ErrorCodes.FAMILY_MEMBER_NOT_FOUND)
        {
            return ApiErrors.Write(
                context, StatusCodes.Status404NotFound,
                ApiErrorCodes.NotFound, result.Message);
        }

        return ApiErrors.FromResult(context, result);
    }

    private static IResult InvalidId(HttpContext context)
        => InvalidRequest(context, "申请 ID 无效");

    private static IResult InvalidRequest(HttpContext context, string message)
        => ApiErrors.Write(context, StatusCodes.Status400BadRequest,
            ApiErrorCodes.ValidationError, message);

    private static IResult Unauthorized(HttpContext context)
        => ApiErrors.Write(context, StatusCodes.Status401Unauthorized,
            ApiErrorCodes.AuthRequired, "请先登录");
}

/// <summary>修改申请日期请求体（契约：{ "newDate": "yyyy-MM-dd" }）。</summary>
public sealed record ApplicationDateChangeRequest(string? NewDate);

/// <summary>生活自理能力评估视图（Step5 供养信息）。</summary>
public sealed record CapabilityAssessmentDto(
    long Id,
    long ApplicationId,
    string AssessmentDate,
    string AssessorName,
    bool Eating,
    bool Dressing,
    bool GettingInOutOfBed,
    bool UsingToilet,
    bool IndoorWalking,
    bool Bathing,
    int CompletedItems,
    string SelfCareLevel,
    string CareLevel,
    string Remark);

/// <summary>保存生活自理能力评估请求体。</summary>
public sealed record CapabilityAssessmentSaveRequest(
    string? AssessmentDate,
    string? AssessorName,
    bool Eating,
    bool Dressing,
    bool GettingInOutOfBed,
    bool UsingToilet,
    bool IndoorWalking,
    bool Bathing,
    string? Remark);
