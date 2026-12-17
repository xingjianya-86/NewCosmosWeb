using System.Globalization;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Enums;
using NewCosmos.Models.Requests;
using NewCosmos.Models.Results;
using NewCosmos.Server.Contracts;
using NewCosmos.Server.Infrastructure;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.BankFlow;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.Domain.SocialAssistance;
using NewCosmos.Services.System;
using NewCosmos.Services.Utilities;

namespace NewCosmos.Server.Services;

using ApplicationEntity = NewCosmos.Models.Entities.Application;

/// <summary>
/// 低收入人口认定五步表单聚合服务。
/// <para>
/// 职责边界：本服务只做“表单 ↔ Core 服务”的编排与映射，不重抄任何业务公式——
/// 收入汇总走 <see cref="IIncomeCalculationService"/>，分类/保障金走
/// <see cref="IClassificationService"/> 与 <see cref="IGuaranteeAmountService"/>，
/// 主表/成员/赡养人/调查的持久化分别走对应 Core 服务。
/// </para>
/// <para>
/// 数据范围：GET/PUT/classify/complete/delete 均先按当前登录用户构造
/// nc_biz_applications 数据范围条件；越权与不存在统一返回 404（不泄露存在性）。
/// </para>
/// </summary>
public sealed class ApplicationFormService(
    IApplicationService applications,
    IClassificationService classification,
    IIncomeCalculationService incomeCalculation,
    IGuaranteeAmountService guaranteeAmountService,
    IGracePeriodService gracePeriods,
    ICapabilityAssessmentService capabilityAssessments,
    IStandardConfigService standardConfig,
    IFamilyMemberService familyMembers,
    ISupporterService supporters,
    ICaregiverService caregivers,
    IHouseholdSurveyService householdSurveys,
    IVisitRecordService visitRecords,
    IEconomicDetailService economicDetails,
    ISubsidyDataService subsidyData,
    ILandContractService landContracts,
    IBankFlowQueryService bankFlow,
    DataScopeFilterBuilder dataScope,
    IDatabaseService database,
    IRegionService regions,
    // 变更入口准入（家庭信息修正/编辑家庭信息）：周期校验走 Core 的变更历史与业务时间轴，
    // 本服务只做编排与文案，不重抄任何业务规则。
    IChangeService changes,
    IBusinessTimelineService businessTimelines,
    // 补全收尾：标记补全完成 + 删导入库源行（桌面 ValidationAndSubmit.cs:549/556 同款）。
    // 不接这两个，导入建档档案会永远停在 Draft、data_completed_at 永远空 →
    // IsCompletionMode 恒真 → 分类判定被永久锁死，且导入库行不删导致反复可建档（重复建档）。
    IImportedArchiveService importedArchives,
    ChangeEntrySessionStore changeEntrySessions,
    ILoggerService logger)
{
    private static readonly CultureInfo DateCulture = CultureInfo.InvariantCulture;

    // ───────────────────────────── 读取 ─────────────────────────────

    public async Task<Result<ApplicationFormDto>> GetFormAsync(
        long applicationId,
        int userId,
        CancellationToken ct = default,
        string? mode = null,
        string? operatorName = null)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(appResult.ErrorCode, appResult.Message);
        }

        var app = appResult.Value;

        // 复核模式：所有读写都落到独立工作新档（首次进入创建，后续复用），旧档保持只读不变。
        if (string.Equals(mode, ApplicationFormModes.Review, StringComparison.Ordinal)
            && !IsCompletionMode(app)
            && IsApprovedOrCompleted((app.Status ?? string.Empty).Trim()))
        {
            var draftResult = await ResolveReviewDraftIdAsync(app, operatorName ?? "System", ct);
            if (draftResult.IsFailure)
            {
                return Result.Failure<ApplicationFormDto>(
                    draftResult.ErrorCode!, draftResult.Message!);
            }

            var draftForm = await GetFormAsync(
                draftResult.Value, userId, ct, mode: null, operatorName: operatorName);
            if (draftForm.IsFailure)
            {
                return draftForm;
            }

            // 前端表单 ID 保持旧档 ID（路由/提交复核仍针对旧档），内容来自工作新档。
            return Result.Success(draftForm.Value with { Id = applicationId, UpdatedAt = app.UpdatedAt });
        }

        // 变更入口准入（复刻桌面 ChangeViewModel 的入口前置）：不满足时明确失败，
        // 不允许「打开后才发现不能改」——前端会把这条 message 原样显示在表单加载错误位。
        var entryCheck = await ValidateChangeEntryAsync(app, mode, checkPeriod: true, ct);
        if (entryCheck is not null)
        {
            return Result.Failure<ApplicationFormDto>(entryCheck.ErrorCode!, entryCheck.Message!);
        }

        // 家庭信息修正/编辑家庭信息：进入入口固化（或复用/刷新）变更会话快照落库。
        if (!IsCompletionMode(app)
            && (string.Equals(mode, ApplicationFormModes.FamilyCorrection, StringComparison.Ordinal)
                || string.Equals(mode, ApplicationFormModes.EditFamilyInfo, StringComparison.Ordinal)))
        {
            var sessionResult = await changeEntrySessions.EnsureOpenAsync(
                app, mode!, operatorName ?? "System", ct);
            if (sessionResult.IsFailure)
            {
                return Result.Failure<ApplicationFormDto>(
                    sessionResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    sessionResult.Message ?? "创建变更会话失败");
            }
        }

        var membersResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
        if (membersResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(membersResult.ErrorCode!, membersResult.Message!);
        }

        var supportersResult = await supporters.GetByApplicationIdAsync(applicationId, ct);
        if (supportersResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(supportersResult.ErrorCode!, supportersResult.Message!);
        }

        var surveyResult = await householdSurveys.GetByApplicationIdAsync(applicationId, ct);
        if (surveyResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(surveyResult.ErrorCode!, surveyResult.Message!);
        }

        var caregiversResult = await caregivers.GetByApplicationIdAsync(applicationId, ct);
        if (caregiversResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(caregiversResult.ErrorCode!, caregiversResult.Message!);
        }

        var visitsResult = await visitRecords.GetListByApplicationIdAsync(applicationId, ct);
        if (visitsResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(visitsResult.ErrorCode!, visitsResult.Message!);
        }

        var economicDetailsResult = await economicDetails.LoadAllAsync(applicationId, ct);
        if (economicDetailsResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(
                economicDetailsResult.ErrorCode!, economicDetailsResult.Message!);
        }

        // 赡养行由 supporters 块承载，members 只返回户主 + 共同生活成员，避免前端重复展示。
        // SupporterService 是赡养行的权威读取口（member_category='Support'）；它不映射
        // 疾病/残疾等全列，故按行 ID 从同一批 FamilyMember 行取全量字段后映射。
        var allMembers = membersResult.Value ?? [];
        var members = allMembers.Where(m => !IsSupportMember(m)).ToList();
        var memberById = allMembers.ToDictionary(m => m.Id);
        // 申请表家庭人口：主表 family_size 优先，尚未回填时按成员行现算。
        var familySize = ResolveApplicationFamilySize(app.FamilySize, members);
        // 计赡养费人口：独立乘数，已存值优先，为空回退申请表家庭人口。
        var alimonyFamilySize = ResolveAlimonyFamilySize(app.AlimonyFamilySize, familySize);

        // 地址分级列（户籍/现住）在主表只有 ID 或合并文本；先统一反解，成员回填可复用。
        var basicDto = await ToBasicDtoAsync(app, ct);

        // 照料人字典列落库为旧版 key，输出统一转中文，避免下拉回显英文代码。
        var caregiverDtos = (caregiversResult.Value ?? []).Select(ToFormCaregiver).ToList();

        var dto = new ApplicationFormDto(
            app.Id,
            app.ApplicationNo ?? string.Empty,
            app.Status ?? string.Empty,
            ApplicationQueryService.ToStatusText(app.Status),
            app.CurrentStep,
            basicDto,
            members.Select(m => ToMemberDto(m, basicDto)).ToList(),
            (supportersResult.Value ?? [])
                .Select(supporter => memberById.TryGetValue(supporter.Id, out var supportMember)
                    ? ToSupporterDto(supportMember, alimonyFamilySize)
                    : ToSupporterFallbackDto(supporter, alimonyFamilySize))
                .ToList(),
            ToEconomyDto(app),
            ToSurveyDto(app, surveyResult.Value),
            await ToClassificationDtoAsync(app, ct),
            ToEconomicDetailsDto(economicDetailsResult.Value),
            caregiverDtos,
            visitsResult.Value ?? [],
            app.ApplicationType,
            app.RemoteMarker,
            RemoteAssistanceConstants.MarkerDisplay(app.RemoteMarker),
            IsCompletionMode(app),
            alimonyFamilySize,
            app.UpdatedAt);

        // 补全模式：入户调查日期锁定为纳入时间（建档 created_at 当日），加载即覆写返回值——
        // 与桌面 ApplicationFormViewModel.Initialization 的 IsSurveyDateLocked 同语义，
        // 防止历史档调查日与纳入时间不一致时被经办人改动（影响批次锚点 / 公示窗口）。
        if (IsCompletionMode(app))
        {
            dto = dto with
            {
                Survey = dto.Survey with { SurveyDate = FormatDate(app.CreatedAt.Date) },
            };
        }

        return Result.Success(dto);
    }

    /// <summary>
    /// 数据补全模式判定：导入建档（source_type=ImportedArchive）且尚未补全（data_completed_at 为空）。
    /// 与桌面 <c>ChangeViewModel.NeedsCompletionAsync</c> 逐字同口径。
    /// 此模式下分类与保障金是建档时带过来的历史在享值，**不因经济数据变动而重算**。
    /// </summary>
    private static bool IsCompletionMode(Application app)
        => string.Equals(
               app.SourceType, ChainTypeConstants.IMPORTED_ARCHIVE, StringComparison.OrdinalIgnoreCase)
           && app.DataCompletedAt is null;

    // ───────────────────────────── 变更入口准入 ─────────────────────────────

    /// <summary>
    /// 变更入口模式（家庭信息修正 / 编辑家庭信息）准入校验，逐条复刻桌面
    /// <c>ChangeViewModel</c> 的入口前置：
    /// <list type="number">
    /// <item><c>ResolveChangeEntryModeAsync</c>：导入建档未补全 → 桌面转补全模式，此处放行
    /// （DTO 的 <c>CompletionRequired</c> 已让前端按补全模式渲染）；</item>
    /// <item><c>EnsureChangeableStatusAsync</c>：仅已审批/已完成档案可进入，否则给出桌面同款提示；</item>
    /// <item><c>ValidateCurrentPeriodAsync</c>（仅家庭信息修正）：必须已审批 + 最近一次变更落在
    /// 当前经济复核周期内。</item>
    /// </list>
    /// 返回 null 表示通过；<paramref name="checkPeriod"/> 只在「进入表单（GET）」时为 true——
    /// 与桌面一致，周期是**入口闸**，保存/判定不再重复校验（否则编辑到一半跨周期会被拒，进度全丢）。
    /// </summary>
    private async Task<Result?> ValidateChangeEntryAsync(
        ApplicationEntity app,
        string? mode,
        bool checkPeriod,
        CancellationToken ct)
    {
        if (!ApplicationFormModes.IsChangeEntry(mode))
        {
            return null;
        }

        // 导入建档且未补全：桌面 ResolveChangeEntryModeAsync 把模式换成 Completion，放行。
        if (IsCompletionMode(app))
        {
            return null;
        }

        var status = (app.Status ?? string.Empty).Trim();
        if (!IsApprovedOrCompleted(status))
        {
            // 导入建档未补全的分支已由上面放行，这里只会落到「未归档/已停保/不予受理」三种文案。
            return Result.Failure(
                ErrorCodes.INVALID_TRANSITION,
                status switch
                {
                    var s when string.Equals(s, ApplicationStatusCodes.STOPPED, StringComparison.OrdinalIgnoreCase)
                        => "已停保档案不可变更。请先办理「恢复保障」。",
                    var s when string.Equals(s, ApplicationStatusCodes.REFUSED, StringComparison.OrdinalIgnoreCase)
                        => "不予受理的档案不可变更。",
                    _ => "档案尚未完成归档（仍在草稿阶段），请先完成建档归档后再办理变更。"
                });
        }

        if (!checkPeriod
            || !string.Equals(mode, ApplicationFormModes.FamilyCorrection, StringComparison.Ordinal))
        {
            // 家庭成员变更入口（桌面 CanChangeMember = 在保 && FamilySize > 1）：
            // 单人户唯一成员即户主，无可变更的共同生活成员。
            if (string.Equals(mode, ApplicationFormModes.MemberChange, StringComparison.Ordinal)
                && app.FamilySize <= 1)
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED,
                    "单人户唯一成员即户主：家庭成员变更不可用，请按户主变更/户主死亡办理");
            }
            return null;
        }

        // 家庭信息修正只对「已审批」档案开放（桌面 ValidateCurrentPeriodAsync 的第一道闸）。
        if (!string.Equals(status, ApplicationStatusCodes.APPROVED, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure(
                ErrorCodes.ECONOMIC_REVIEW_INVALID_STATUS, "只能修正已批准状态的档案");
        }

        try
        {
            var timeline = await businessTimelines.GetCurrentTimelineAsync(TimelineType.EconomicReview);
            var history = await changes.GetChangeHistoryAsync(app.Id, ct);
            if (history.IsFailure)
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, "变更历史查询失败，请稍后重试");
            }

            // 无变更记录 = 新档案/本周期内未办过变更，放行（与桌面同口径）。
            var latest = (history.Value ?? [])
                .OrderByDescending(c => c.ChangedAt)
                .FirstOrDefault();
            if (latest is not null
                && (latest.ChangedAt < timeline.CycleStartDate || latest.ChangedAt > timeline.CycleEndDate))
            {
                return Result.Failure(
                    ErrorCodes.ECONOMIC_REVIEW_OUT_OF_PERIOD,
                    $"该档案最近一次变更不在当前复核周期内（{timeline.CycleStartDate:MM月dd日}-{timeline.CycleEndDate:MM月dd日}）");
            }
        }
        catch (Exception ex)
        {
            logger.Warn($"家庭信息修正周期校验失败: ApplicationId={app.Id}, {ex.Message}");
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "周期校验失败，请稍后重试");
        }

        return null;
    }

    /// <summary>在保状态闸：已审批/已完结（与桌面 EnsureChangeableStatusAsync 同口径）。</summary>
    private static bool IsApprovedOrCompleted(string status)
        => string.Equals(status, ApplicationStatusCodes.APPROVED, StringComparison.OrdinalIgnoreCase)
           || string.Equals(status, ApplicationStatusCodes.COMPLETED, StringComparison.OrdinalIgnoreCase);

    // ───────────────────────────── 新建草稿 ─────────────────────────────

    public async Task<Result<ApplicationFormSaveResult>> CreateAsync(
        ApplicationFormSaveRequest request,
        int userId,
        string operatorName,
        CancellationToken ct = default)
    {
        var members = request.Members ?? [];
        var familySize = ResolveFamilySize(members);
        var alimonyFamilySize = ResolveAlimonyFamilySize(request.AlimonyFamilySize, familySize);
        var alimonyAnnual = request.Supporters is { } createSupporters
            ? ResolveAlimonyAnnual(createSupporters, alimonyFamilySize)
            : 0m;
        var totals = CalculateIncome(request.Economy, familySize, alimonyAnnual);

        var application = new ApplicationEntity();
        if (request.Basic is { } basic)
        {
            ApplyBasic(application, basic);
            // 主表只有 hukou_*_id 与 city_id/county_id/... 等 ID 列：按名称解析后一并落库。
            await ApplyAddressIdsAsync(application, basic, ct);
        }
        // Step4 是 Web 端申请理由/详情的唯一编辑入口，保存时同步回主表。
        ApplySurveyReasonToApplication(application, request.Survey);
        ApplyHeadMemberToApplication(application, members);
        ApplyEconomy(application, request.Economy, familySize, alimonyAnnual, totals);
        application.AlimonyFamilySize = alimonyFamilySize;
        var landTotalsResult = await ApplyEconomicDetailsTotalsAsync(
            application, request.EconomicDetails, familySize, request.Members, null, ct);
        if (landTotalsResult.IsFailure)
        {
            return Result.Failure<ApplicationFormSaveResult>(
                landTotalsResult.ErrorCode, landTotalsResult.Message);
        }

        if (string.IsNullOrWhiteSpace(application.ApplicantName)
            || string.IsNullOrWhiteSpace(application.ApplicantIdCard))
        {
            return Result.Failure<ApplicationFormSaveResult>(
                ErrorCodes.VALIDATION_FAILED, "申请人姓名和身份证号不能为空");
        }

        // 设置业务类型（仅新建时生效；远程协助强制专用状态）
        var isRemote = string.Equals(
            request.ApplicationType,
            ApplicationTypeConstants.REMOTE_ASSISTANCE,
            StringComparison.OrdinalIgnoreCase);
        application.ApplicationType = isRemote
            ? ApplicationTypeConstants.REMOTE_ASSISTANCE
            : ApplicationTypeConstants.LOW_INCOME;

        application.Status = isRemote
            ? ApplicationStatusCodes.REMOTE_ASSISTANCE_DRAFT
            : ApplicationStatusCodes.DRAFT;
        application.CurrentStep = request.CurrentStep is { } requestedStep
            ? Math.Clamp(requestedStep, WorkflowSteps.ENTRY_START, WorkflowSteps.PENDING_ARCHIVE)
            : WorkflowSteps.ENTRY_START;
        application.CreatedBy = operatorName;
        application.UpdatedBy = operatorName;
        // Core CreateAsync 以 CreatedAt==default 判定“使用 DateTime.Now”，
        // 实体默认的 DateTime.UtcNow 会造成创建时间口径与存量记录不一致。
        application.CreatedAt = default;

        long createdId = 0;
        var saveResult = await applications.ExecuteInTransactionForResultAsync(async token =>
        {
            var createResult = await applications.CreateAsync(application, token);
            if (createResult.IsFailure)
            {
                return ToFailure(createResult);
            }

            createdId = createResult.Value;

            // Core CreateAsync 的 INSERT 不写 updated_by；补一条窄更新，保证审计字段从建档起完整。
            var touchResult = await database.ExecuteNonQueryAsync(
                "UPDATE nc_biz_applications SET updated_by = $1 WHERE id = $2 AND deleted_at IS NULL",
                token,
                operatorName,
                createdId);
            if (touchResult.IsFailure)
            {
                return ToFailure(touchResult);
            }

            var related = await SaveRelatedAsync(
                createdId, request, familySize, alimonyFamilySize, operatorName, token);
            if (related.IsFailure)
            {
                return related;
            }

            // 创建也必须落在当前用户数据范围内：范围外直接回滚，避免越权建档。
            var inScope = await LoadInScopeAsync(createdId, userId, token);
            return inScope.IsFailure
                ? Result.Failure(inScope.ErrorCode!, inScope.Message!)
                : Result.Success();
        }, ct);

        if (saveResult.IsFailure)
        {
            logger.Warn(
                $"低收入表单新建失败: Operator={operatorName}, {saveResult.ErrorCode} {saveResult.Message}");
            return Result.Failure<ApplicationFormSaveResult>(saveResult.ErrorCode, saveResult.Message);
        }

        var applicationNo = string.Empty;
        var reloadResult = await applications.GetByIdAsync(createdId, ct);
        if (reloadResult.HasValue)
        {
            applicationNo = reloadResult.Value.ApplicationNo ?? string.Empty;
        }
        else
        {
            logger.Warn($"低收入表单新建成功但读取申请编号失败: ApplicationId={createdId}");
        }

        logger.LogBusiness("低收入表单新建草稿",
            ("ApplicationId", createdId), ("Operator", operatorName));

        return Result.Success(new ApplicationFormSaveResult(createdId, applicationNo));
    }

    // ───────────────────────────── 保存草稿 ─────────────────────────────

    public async Task<Result<ApplicationFormSaveResult>> UpdateAsync(
        long applicationId,
        ApplicationFormSaveRequest request,
        int userId,
        string operatorName,
        CancellationToken ct = default,
        string? mode = null)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationFormSaveResult>(appResult.ErrorCode, appResult.Message);
        }

        var application = appResult.Value;

        // 复核模式：保存重定向到独立工作新档，旧档保持只读（桌面加载时快照/原档不改）。
        if (string.Equals(mode, ApplicationFormModes.Review, StringComparison.Ordinal)
            && !IsCompletionMode(application))
        {
            var draftResult = await ResolveReviewDraftIdAsync(application, operatorName, ct);
            if (draftResult.IsFailure)
            {
                return Result.Failure<ApplicationFormSaveResult>(
                    draftResult.ErrorCode!, draftResult.Message!);
            }

            var draftSave = await UpdateAsync(
                draftResult.Value, request, userId, operatorName, ct, mode: null);
            if (draftSave.IsFailure)
            {
                return draftSave;
            }

            return Result.Success(draftSave.Value with { Id = applicationId });
        }

        // 家庭成员变更模式：结构性变更只能走 member-change 专用端点（单事务重算经济 → 重新认定 →
        // 停旧建新）。这里拒绝普通 PUT，避免把成员增减/经济改动直接写进在保旧档案。
        // 例外：导入建档未补全档案（桌面 ResolveChangeEntryModeAsync 会先转 Completion 补全模式），
        // 补全保存仍按普通保存链路放行。
        if (string.Equals(mode, ApplicationFormModes.MemberChange, StringComparison.Ordinal)
            && !IsCompletionMode(application))
        {
            return Result.Failure<ApplicationFormSaveResult>(
                ErrorCodes.VALIDATION_FAILED,
                "家庭成员变更请在表单完成编辑后点击「提交」，由成员变更流程统一办理");
        }

        // 变更入口模式（家庭信息修正/编辑家庭信息）：按桌面放行已建档档案直接更新原档
        // （桌面 SaveApplicationCoreAsync 传 allowNonEditable=IsChangeMode），状态保持原值不降级；
        // 其余模式维持原闸「仅草稿可保存」不动。
        var changeEntry = ApplicationFormModes.IsChangeEntry(mode);
        var allowNonEditable = ApplicationFormModes.AllowsNonEditable(mode);
        if (changeEntry)
        {
            var entryCheck = await ValidateChangeEntryAsync(application, mode, checkPeriod: false, ct);
            if (entryCheck is not null)
            {
                return Result.Failure<ApplicationFormSaveResult>(
                    entryCheck.ErrorCode!, entryCheck.Message!);
            }

            // 原地保存类入口（家庭信息修正/编辑家庭信息）入口版本乐观并发校验：
            // 防止页面打开后被其他终端/复核修改，提交时用旧数据覆盖新状态。
            if (request.UpdatedAt is { } expectedUpdatedAt
                && application.UpdatedAt is { } actualUpdatedAt
                && actualUpdatedAt != default
                && expectedUpdatedAt != actualUpdatedAt)
            {
                return Result.Failure<ApplicationFormSaveResult>(
                    ErrorCodes.VALIDATION_FAILED,
                    "档案已被其他人修改，请刷新页面后重新办理");
            }
        }
        else if (allowNonEditable)
        {
            // 经济复核（mode=review）：不走变更入口准入（保持零准入现状），但必须放行写回，
            // 否则 Approved 档案的 Step3 经济存不进去、复核流程卡死。
            // 仍只放行在保档案——已停保/不予受理/草稿不该被复核写回。
            var reviewStatus = (application.Status ?? string.Empty).Trim();
            if (!IsApprovedOrCompleted(reviewStatus))
            {
                return Result.Failure<ApplicationFormSaveResult>(
                    ErrorCodes.INVALID_TRANSITION,
                    $"档案当前状态为{ApplicationQueryService.ToStatusText(reviewStatus)}，仅已审批/已完成档案可办理经济状况复核");
            }
        }
        else if (!IsDraft(application.Status))
        {
            return Result.Failure<ApplicationFormSaveResult>(
                ErrorCodes.VALIDATION_FAILED, "仅草稿状态的申请可以保存");
        }

        // ── 名册结构变化守卫（防绕过前端确认，把结构增减原地写进在保档案） ──
        // 桌面 TryTakeOverMemberChangeAsync（ApplicationFormViewModel.ValidationAndSubmit.cs:1057）
        // 在普通保存前按身份证集合比对加载快照，检出增员/减员即自动接管为家庭成员变更
        // （停旧建新 + 变更记录），绝不在保档案原地改名册。Web 的接管链放在前端确认后走既有
        // POST …/change-management/{id}/member-change（CHANGE_MANAGE 权限、数据范围、事务、
        // 停旧建新全在那条链上），接管成功后的表单余量写入新档案（Draft，即本守卫的放行区）。
        // 因此这里必须兜底：非草稿、非补全档案的普通保存一旦检出名册结构变化即拒绝——
        // 绕过前端（curl/脚本直调 PUT /form）也无法把增减员静默写进在保档案且不留变更记录。
        // 检测口径覆盖共同生活块与赡养块（Support 行的增/减与跨块移动），与桌面、前端
        // ApplicationFormView.detectRosterStructuralChange 三侧同口径，检测逻辑必须同步修改。
        // 不拦的情形：
        //  · 草稿（含异地协助办理中）：成员增减本就是普通编辑路径；member-change 端点只放行
        //    已审批/已完成档案，状态机也禁止 Draft→Stopped，草稿上不存在接管可走。
        //  · 数据补全模式：桌面接管链的跳过条件之一（IsCompletionMode），补全不接管。
        //  · 请求既未携带 members 块也未携带 supporters 块：本次保存两个名册都不改写
        //    （SaveRelatedAsync / SaveSupportersAsync 分块落库，缺块=该块原样不动）。
        if ((request.Members is not null || request.Supporters is not null)
            && !IsDraft(application.Status)
            && !IsCompletionMode(application))
        {
            var rosterChange = await DetectRosterStructuralChangeAsync(
                applicationId, request.Members, request.Supporters, ct);
            if (rosterChange.IsFailure)
            {
                return Result.Failure<ApplicationFormSaveResult>(
                    rosterChange.ErrorCode!, rosterChange.Message!);
            }

            if (rosterChange.Value is { } structural)
            {
                logger.Warn(
                    $"低收入表单保存被名册结构守卫拒绝: ApplicationId={applicationId}, " +
                    $"Added={structural.AddedCount}, Removed={structural.RemovedCount}, " +
                    $"CategoryChanged={structural.CategoryChangedCount}, " +
                    $"Operator={operatorName}, Mode={mode ?? string.Empty}");

                var guardParts = new List<string>(3);
                if (structural.AddedCount > 0) guardParts.Add($"新增 {structural.AddedCount} 人");
                if (structural.RemovedCount > 0) guardParts.Add($"减少 {structural.RemovedCount} 人");
                if (structural.CategoryChangedCount > 0)
                {
                    guardParts.Add($"身份类型变更 {structural.CategoryChangedCount} 人");
                }

                return Result.Failure<ApplicationFormSaveResult>(
                    ErrorCodes.VALIDATION_FAILED,
                    $"检测到家庭成员变化（{string.Join("、", guardParts)}）。在保档案不可通过普通保存直接增减家庭成员：" +
                    "请刷新表单后重试，保存时按提示确认「家庭成员变更」（停止旧档案并建立新档案），" +
                    "或到动态管理的「家庭成员变更」办理。");
            }
        }

        if (request.Basic is { } basic)
        {
            ApplyBasic(application, basic);
            await ApplyAddressIdsAsync(application, basic, ct);
        }
        if (request.Members is { } updateMembers)
        {
            ApplyHeadMemberToApplication(application, updateMembers);
        }
        // Step4 是 Web 端申请理由/详情的唯一编辑入口，保存时同步回主表
        // （打印/档案/月报/近亲属备案都读 application_reason* 列）。
        ApplySurveyReasonToApplication(application, request.Survey);

        var familySize = request.Members is { } memberList
            ? ResolveFamilySize(memberList)
            : application.FamilySize;
        // 未携带成员块且主表 family_size 为空（历史/外部建档）时，从已落库成员行补算，
        // 避免赡养年费乘数退化成 1。
        if (familySize <= 0)
        {
            var storedMembers = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
            if (storedMembers.IsFailure)
            {
                return Result.Failure<ApplicationFormSaveResult>(
                    storedMembers.ErrorCode!, storedMembers.Message!);
            }

            var shared = (storedMembers.Value ?? []).Where(m => !IsSupportMember(m)).ToList();
            familySize = ResolveApplicationFamilySize(0, shared);
        }
        // 计赡养费人口：请求显式值优先；未传时沿用已存值，再回退申请表家庭人口。
        var alimonyFamilySize = ResolveAlimonyFamilySize(
            request.AlimonyFamilySize ?? application.AlimonyFamilySize, familySize);
        application.AlimonyFamilySize = alimonyFamilySize;
        // 赡养收入只由 supporters 块派生；未传 supporters 时沿用主表现值。
        var alimonyAnnual = request.Supporters is { } updateSupporters
            ? ResolveAlimonyAnnual(updateSupporters, alimonyFamilySize)
            : application.AlimonyIncome;
        var totals = request.Economy is { } economy
            ? CalculateIncome(economy, familySize, alimonyAnnual)
            : null;
        ApplyEconomy(application, request.Economy, familySize, alimonyAnnual, totals);
        var landTotalsResult = await ApplyEconomicDetailsTotalsAsync(
            application, request.EconomicDetails, familySize, request.Members, applicationId, ct);
        if (landTotalsResult.IsFailure)
        {
            return Result.Failure<ApplicationFormSaveResult>(
                landTotalsResult.ErrorCode, landTotalsResult.Message);
        }

        if (string.IsNullOrWhiteSpace(application.ApplicantName)
            || string.IsNullOrWhiteSpace(application.ApplicantIdCard))
        {
            return Result.Failure<ApplicationFormSaveResult>(
                ErrorCodes.VALIDATION_FAILED, "申请人姓名和身份证号不能为空");
        }

        // 草稿步骤进度以 1..5 为界；归档（6）只能走 complete 接口。
        if (request.CurrentStep is { } requestedStep)
        {
            application.CurrentStep = Math.Clamp(
                requestedStep, WorkflowSteps.ENTRY_START, WorkflowSteps.PENDING_ARCHIVE);
        }

        // 补全模式必须在保存前捕获：MarkDataCompletedAsync 会写 data_completed_at，
        // 保存后再判 IsCompletionMode 就永远是 false 了。
        var completionMode = IsCompletionMode(application);
        var lockedDate = completionMode ? application.CreatedAt.Date : (DateTime?)null;

        application.UpdatedBy = operatorName;

        var saveResult = await applications.ExecuteInTransactionForResultAsync(async token =>
        {
            // allowNonEditable=true：Core 放行非草稿（ApplicationStateMachine.IsEditable 之外的在保档案），
            // 与桌面 SaveApplicationCoreAsync 的 allowNonEditable 同口径。
            var updateResult = await applications.UpdateAsync(application, token, allowNonEditable);
            if (updateResult.IsFailure)
            {
                return updateResult;
            }

            var related = await SaveRelatedAsync(
                applicationId, request, familySize, alimonyFamilySize, operatorName, token,
                lockedSurveyDate: lockedDate);
            if (related.IsFailure)
            {
                return related;
            }

            return Result.Success();
        }, ct);

        if (saveResult.IsFailure)
        {
            logger.Warn(
                $"低收入表单保存失败: ApplicationId={applicationId}, Operator={operatorName}, " +
                $"{saveResult.ErrorCode} {saveResult.Message}");
            return Result.Failure<ApplicationFormSaveResult>(saveResult.ErrorCode, saveResult.Message);
        }

        // 补全收尾**在保存事务提交之后**跑，且用 CancellationToken.None —— 对齐桌面
        // ApplicationFormViewModel.ValidationAndSubmit.cs:547-558 的 [CT 豁免] 注释：
        // 「补全标记落库必须完成，不响应页面离开」「删除导入库数据必须完成，中断会重新出现重复建档」。
        //
        // 为什么不能放在事务里（原实现）：HTTP 请求一取消（用户关页/切路由）整个事务回滚，
        // **连保存本身一起丢**；桌面的取舍是保存先落库、收尾用 CT.None 兜住，
        // 失败后果只是「下次进入仍会重复提示补全」——再存一次即可，可恢复。
        // 两步失败一律只记日志、不回滚已提交的保存（与桌面同）。
        if (completionMode)
        {
            await FinishCompletionAsync(applicationId, operatorName, CancellationToken.None);
        }

        logger.LogBusiness(
            changeEntry ? "低收入表单保存（变更入口模式）" : "低收入表单保存草稿",
            ("ApplicationId", applicationId), ("Operator", operatorName), ("Mode", mode ?? string.Empty));

        var latestUpdated = await database.QuerySingleAsync<DateTime?>(
            "SELECT updated_at FROM nc_biz_applications WHERE id = $1",
            CancellationToken.None,
            applicationId);

        // 家庭信息修正/编辑家庭信息：普通保存成功后刷新入口会话快照并递增版本号（落库审计留痕）。
        if (changeEntry && !completionMode
            && (string.Equals(mode, ApplicationFormModes.FamilyCorrection, StringComparison.Ordinal)
                || string.Equals(mode, ApplicationFormModes.EditFamilyInfo, StringComparison.Ordinal)))
        {
            var latestAppResult = await database.QuerySingleAsync<Application>(
                $"SELECT {ApplicationColumns.Full} FROM nc_biz_applications WHERE id = $1 AND deleted_at IS NULL",
                CancellationToken.None,
                applicationId);
            if (latestAppResult.IsFailure || latestAppResult.Value is null)
            {
                logger.Warn($"变更会话刷新读取档案失败: ApplicationId={applicationId}, {latestAppResult.Message}");
            }
            else
            {
                var refreshResult = await changeEntrySessions.RefreshAfterSaveAsync(
                    latestAppResult.Value, mode!, operatorName, CancellationToken.None);
                if (refreshResult.IsFailure)
                {
                    logger.Warn($"变更会话快照刷新失败: ApplicationId={applicationId}, {refreshResult.Message}");
                }
            }
        }

        return Result.Success(new ApplicationFormSaveResult(
            applicationId, application.ApplicationNo ?? string.Empty, completionMode,
            latestUpdated.IsSuccess ? latestUpdated.Value : null));
    }

    /// <summary>
    /// 家庭成员变更专用（桌面 ExecuteMemberChangeSaveAsync 同款顺序）：在调用方已开启的环境中
    /// 把表单的成员/赡养人/经济明细/调查按普通表单链路落库并重算收入，随后由
    /// ChangeManagementCommandService 调 Core ExecuteMemberChangeAsync 重新认定 + 停旧建新。
    /// <para>
    /// 只做表单块的持久化与收入重算，不做准入/权限/成员变更记录（由外层负责）；
    /// 所有事务参与者共用外层事务，任一失败整体回滚。
    /// </para>
    /// </summary>
    internal async Task<Result> ApplyMemberChangeFormAsync(
        ApplicationEntity application,
        ApplicationFormSaveRequest request,
        string operatorName,
        CancellationToken ct)
    {
        if (request.Members is not { } memberList)
        {
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "家庭成员变更缺少成员名册数据");
        }

        if (request.Economy is not { } economy)
        {
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "家庭成员变更缺少经济数据");
        }

        var familySize = ResolveFamilySize(memberList);
        var alimonyFamilySize = ResolveAlimonyFamilySize(
            request.AlimonyFamilySize ?? application.AlimonyFamilySize, familySize);
        application.AlimonyFamilySize = alimonyFamilySize;
        var alimonyAnnual = request.Supporters is { } supportersList
            ? ResolveAlimonyAnnual(supportersList, alimonyFamilySize)
            : application.AlimonyIncome;
        var totals = CalculateIncome(economy, familySize, alimonyAnnual);

        ApplyEconomy(application, economy, familySize, alimonyAnnual, totals);
        // 对齐桌面 ExecuteMemberChangeSaveAsync：不落 Step1 Basic、不落 Step2 户主卡、
        // 不落 Step4 调查表（这些字段在成员变更模式不属于本次落库范围，避免静默改写历史数据）。

        var detailsResult = await ApplyEconomicDetailsTotalsAsync(
            application, request.EconomicDetails, familySize, memberList, application.Id, ct);
        if (detailsResult.IsFailure)
        {
            return detailsResult;
        }

        // 桌面顺序：先存家庭成员/赡养人/经济明细，再同步主表收入汇总（UpdateEconomicInfoAsync）。
        var saveRequest = request with
        {
            Basic = null,
            Classification = null,
            Caregivers = null,
            Survey = null,
        };
        var related = await SaveRelatedAsync(
            application.Id, saveRequest, familySize, alimonyFamilySize, operatorName, ct);
        if (related.IsFailure)
        {
            return related;
        }

        var infoUpdate = await applications.UpdateEconomicInfoAsync(new EconomicInfoUpdateRequest
        {
            ApplicationId = application.Id,
            WageIncome = application.WorkIncomeTotal,
            BusinessIncome = application.BusinessIncomeTotal,
            PropertyIncome = application.PropertyIncomeTotal,
            TransferIncome = application.TransferIncomeTotal,
            OtherIncome = application.OtherIncomeTotal,
            SupportIncome = application.AlimonyIncome,
            RigidExpenditure = application.RigidExpenditure,
            LandIncome = application.LandIncomeTotal,
            SubsidyIncome = application.SubsidyTotal,
            TotalAnnualIncome = application.TotalAnnualIncome,
            PerCapitaAnnualIncome = application.PerCapitaAnnualIncome,
            FamilySize = familySize,
            UpdatedBy = operatorName,
        }, ct);
        if (infoUpdate.IsFailure)
        {
            return infoUpdate;
        }

        logger.LogBusiness(
            "家庭成员变更表单落库",
            ("ApplicationId", application.Id),
            ("FamilySize", familySize),
            ("TotalAnnualIncome", application.TotalAnnualIncome),
            ("Operator", operatorName));
        return Result.Success();
    }

    /// <summary>解析/创建工作新档：同一旧档只保留一个复核工作草稿（复用已有，不重复建）。</summary>
    internal async Task<Result<long>> ResolveReviewDraftIdAsync(
        ApplicationEntity source, string operatorName, CancellationToken ct)
    {
        var existing = await database.QuerySingleAsync<long?>(
            @"SELECT id FROM nc_biz_applications
              WHERE original_application_id = $1
                AND chain_type = $2
                AND status = 'Draft'
                AND deleted_at IS NULL
              ORDER BY id DESC LIMIT 1",
            ct,
            source.Id,
            ChainTypeConstants.CATEGORY_REBUILD);
        if (existing.IsFailure)
        {
            return Result.Failure<long>(
                existing.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                existing.Message ?? "查询复核工作新档失败");
        }

        if (existing.Value is > 0)
        {
            return Result.Success(existing.Value.Value);
        }

        return await changes.CreateWorkingDraftAsync(
            source.Id, ChainTypeConstants.CATEGORY_REBUILD, operatorName, ct);
    }

    /// <summary>
    /// 家庭成员变更模式的 Step5「分类判定」试算（对齐桌面 DetermineClassificationAsync：
    /// 用表单当前成员/赡养人/经济在内存判定，只回填界面，**不落库**）。
    /// <para>
    /// 实现：临时事务内按成员变更表单落库 → 走既有分类判定链路 → 整体回滚；
    /// 旧档分类/经济/成员/渐退均不会被改写，真正落库只在最终提交成员变更时一次完成。
    /// </para>
    /// </summary>
    public async Task<Result<ApplicationFormDto>> PreviewMemberChangeClassificationAsync(
        long applicationId,
        ApplicationFormSaveRequest request,
        int userId,
        string operatorName,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(appResult.ErrorCode, appResult.Message);
        }

        var application = appResult.Value;
        var entryCheck = await ValidateChangeEntryAsync(
            application, ApplicationFormModes.MemberChange, checkPeriod: false, ct);
        if (entryCheck is not null)
        {
            return Result.Failure<ApplicationFormDto>(
                entryCheck.ErrorCode!, entryCheck.Message!);
        }

        if (IsCompletionMode(application))
        {
            return Result.Failure<ApplicationFormDto>(
                ErrorCodes.VALIDATION_FAILED,
                "数据补全模式下禁止修改分类认定结果，请完成数据补全后再认定");
        }

        await using var tx = await database.BeginTransactionScopeAsync(ct);
        var applied = await ApplyMemberChangeFormAsync(application, request, operatorName, ct);
        if (applied.IsFailure)
        {
            await tx.RollbackAsync(ct);
            return Result.Failure<ApplicationFormDto>(
                applied.ErrorCode!, applied.Message!);
        }

        // 复用正式分类判定的全套逻辑（含渐退判定），随后整体回滚——只取界面展示结果。
        var classified = await ClassifyAsync(
            applicationId, userId, operatorName, ct, ApplicationFormModes.Review);
        await tx.RollbackAsync(ct);
        return classified;
    }

    /// <summary>
    /// 复核模式 Step5「分类判定」试算：不修改旧档，事务内按表单试算后整体回滚。
    /// 最终提交复核时再由 Core 统一生成新档并停旧档。
    /// </summary>
    public async Task<Result<ApplicationFormDto>> PreviewReviewClassificationAsync(
        long applicationId,
        ApplicationFormSaveRequest request,
        int userId,
        string operatorName,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(appResult.ErrorCode, appResult.Message);
        }

        var application = appResult.Value;
        var status = (application.Status ?? string.Empty).Trim();
        if (!IsApprovedOrCompleted(status))
        {
            return Result.Failure<ApplicationFormDto>(
                ErrorCodes.INVALID_TRANSITION,
                $"档案当前状态为{ApplicationQueryService.ToStatusText(status)}，仅已审批/已完成档案可办理经济状况复核");
        }

        // 预览用工作新档（GET 进入复核时已创建；没有则临时创建并在回滚时撤销）
        await using var tx = await database.BeginTransactionScopeAsync(ct);
        var draftResult = await ResolveReviewDraftIdAsync(application, operatorName, ct);
        if (draftResult.IsFailure)
        {
            await tx.RollbackAsync(ct);
            return Result.Failure<ApplicationFormDto>(
                draftResult.ErrorCode!, draftResult.Message!);
        }

        var draftId = draftResult.Value;
        var draftAppResult = await database.QuerySingleAsync<ApplicationEntity>(
            $"SELECT {ApplicationColumns.Full} FROM nc_biz_applications WHERE id = $1 AND deleted_at IS NULL",
            ct, draftId);
        if (draftAppResult.IsFailure || draftAppResult.Value is null)
        {
            await tx.RollbackAsync(ct);
            return Result.Failure<ApplicationFormDto>(
                ErrorCodes.APPLICATION_NOT_FOUND, "复核工作新档不存在");
        }

        var applied = await ApplyMemberChangeFormAsync(
            draftAppResult.Value, request, operatorName, ct);
        if (applied.IsFailure)
        {
            await tx.RollbackAsync(ct);
            return Result.Failure<ApplicationFormDto>(
                applied.ErrorCode!, applied.Message!);
        }

        var classified = await ClassifyAsync(
            draftId, userId, operatorName, ct, mode: null);
        await tx.RollbackAsync(ct);
        return classified.IsFailure
            ? classified
            : Result.Success(classified.Value with { Id = applicationId });
    }

    /// <summary>
    /// 收入核算实时预览：按保存链路同一 Core 口径计算汇总，**不写库**。
    /// 只做 Step3 编辑时的四项汇总预览；保存仍走 UpdateAsync。
    /// </summary>
    public async Task<Result<ApplicationIncomePreviewDto>> PreviewIncomeAsync(
        ApplicationFormSaveRequest request,
        int userId,
        CancellationToken ct = default)
    {
        var prepared = await PreparePreviewApplicationAsync(request, userId, ct);
        if (prepared.IsFailure)
        {
            return Result.Failure<ApplicationIncomePreviewDto>(
                prepared.ErrorCode!, prepared.Message!);
        }

        var application = prepared.Value;
        return Result.Success(new ApplicationIncomePreviewDto(
            application.TotalAnnualIncome,
            application.TotalFamilyIncome,
            application.PerCapitaAnnualIncome,
            application.PerCapitaIncome));
    }

    /// <summary>
    /// 原因详情实时预览：按保存链路同一 Core 口径生成「家庭情况说明」，**不写库**。
    /// 生成器与桌面 ApplicationFormViewModel.GenerateApplicationReasonDetail 同源
    /// （<see cref="FamilySituationTextBuilder"/>），前端只负责触发与回填。
    /// </summary>
    public async Task<Result<ApplicationReasonPreviewDto>> PreviewApplicationReasonAsync(
        ApplicationFormSaveRequest request,
        int userId,
        CancellationToken ct = default)
    {
        var prepared = await PreparePreviewApplicationAsync(request, userId, ct);
        if (prepared.IsFailure)
        {
            return Result.Failure<ApplicationReasonPreviewDto>(
                prepared.ErrorCode!, prepared.Message!);
        }

        var application = prepared.Value;

        // 理由以本次 Step4 的 survey 为准，旧客户端/补全入口只在 basic 带值时兜底。
        var reason = DictValueMapper.ToFormApplicationReason(FirstNonEmpty(
            request.Survey?.ApplicationReason,
            request.Basic?.ApplicationReason,
            application.ApplicationReason));
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Result.Success(new ApplicationReasonPreviewDto(string.Empty));
        }

        var details = request.EconomicDetails;
        var sharedMembers = (request.Members ?? [])
            .Where(member => !IsSupportMemberDto(member))
            .ToList();

        var context = new FamilySituationContext
        {
            ApplicantName = application.ApplicantName,
            HukouType = ToHukouTypeDisplay(application.HukouType),
            FamilySize = application.FamilySize,
            SickMembers = sharedMembers
                .Where(member => member.IsSevereDisease || IsSevereHealthStatus(member.HealthStatus))
                .Select(member => (member.Name ?? string.Empty, member.HealthStatus ?? string.Empty))
                .ToList(),
            Reason = reason,
            WorkIncomeTotal = application.WorkIncomeTotal,
            BusinessIncomeTotal = application.BusinessIncomeTotal,
            PropertyIncomeTotal = application.PropertyIncomeTotal,
            TransferIncomeTotal = application.TransferIncomeTotal,
            OtherIncomeTotal = application.OtherIncomeTotal,
            AlimonyIncome = application.AlimonyIncome,
            TotalFamilyIncome = application.TotalFamilyIncome,
            PerCapitaIncome = application.PerCapitaIncome,
            TotalAnnualIncome = application.TotalAnnualIncome,
            PerCapitaAnnualIncome = application.PerCapitaAnnualIncome,
            RigidExpenditure = application.RigidExpenditure,
            FamilyLandArea = application.FamilyLandArea,
            LandIncomeTotal = application.LandIncomeTotal,
            SubsidyTotal = application.SubsidyTotal,
            // 比例说明与保存/月报同源：无明细可算时传 null（不输出注记）。
            SubsidyRatioPercent = details?.Subsidies is { } subsidies
                ? Math.Round(SubsidyRatioHelper.GetEffectiveRatio(subsidies) * 100m, 2)
                : null,
            PropertyCount = details?.FamilyProperties?.Count ?? 0,
            VehicleCount = details?.Vehicles?.Count ?? 0,
            MachineryCount = details?.Machineries?.Count ?? 0,
            SupporterGroups = BuildSupporterGroups(request.Supporters)
        };

        var text = FamilySituationTextBuilder.Build(context);
        // 与桌面 Step4 编辑器 MaxLength=500 对齐（前端 textarea maxlength 同值），
        // 避免生成文本超出表单可编辑长度后用户无法核对/修改。
        if (text.Length > 500)
        {
            text = text[..500];
        }

        return Result.Success(new ApplicationReasonPreviewDto(text));
    }

    /// <summary>
    /// 收入/原因预览的公共准备：加载在范围申请并套用本次表单值，得到一份**内存态**
    /// Application（不写库），后续按保存链路同一 Core 口径取汇总。
    /// </summary>
    private async Task<Result<ApplicationEntity>> PreparePreviewApplicationAsync(
        ApplicationFormSaveRequest request,
        int userId,
        CancellationToken ct)
    {
        ApplicationEntity application;
        if (request.Id is > 0)
        {
            var storedResult = await LoadInScopeAsync(request.Id.Value, userId, ct);
            if (storedResult.IsFailure)
            {
                return Result.Failure<ApplicationEntity>(
                    storedResult.ErrorCode!, storedResult.Message!);
            }

            application = storedResult.Value;
        }
        else
        {
            application = new ApplicationEntity();
        }

        // 土地份额计算需要户主姓名；新建表单时主表还没有值，用当前请求补上。
        if (request.Basic is { } basic)
        {
            if (!string.IsNullOrWhiteSpace(basic.ApplicantName))
            {
                application.ApplicantName = basic.ApplicantName.Trim();
            }
            if (!string.IsNullOrWhiteSpace(basic.ApplicantIdCard))
            {
                application.ApplicantIdCard = basic.ApplicantIdCard.Trim();
            }
            // 家庭情况说明要用户口口径；Step1 改了户口未保存时也必须按当前表单生成。
            if (!string.IsNullOrWhiteSpace(basic.HukouType))
            {
                application.HukouType = basic.HukouType.Trim();
            }
        }

        var familySize = request.Members is { } memberList
            ? ResolveFamilySize(memberList)
            : application.FamilySize;
        if (familySize <= 0 && request.Id is > 0)
        {
            var storedMembers = await familyMembers.GetByApplicationIdAsync(request.Id.Value, ct);
            if (storedMembers.IsFailure)
            {
                return Result.Failure<ApplicationEntity>(
                    storedMembers.ErrorCode!, storedMembers.Message!);
            }

            var shared = (storedMembers.Value ?? []).Where(m => !IsSupportMember(m)).ToList();
            familySize = ResolveApplicationFamilySize(0, shared);
        }

        // 原因说明里“家庭共 N 人”必须与收入汇总同一人数口径。
        application.FamilySize = familySize;

        // 计赡养费人口：请求显式值优先；未传时沿用已存值，再回退申请表家庭人口。
        var alimonyFamilySize = ResolveAlimonyFamilySize(
            request.AlimonyFamilySize ?? application.AlimonyFamilySize, familySize);
        application.AlimonyFamilySize = alimonyFamilySize;
        var alimonyAnnual = request.Supporters is { } supporters
            ? ResolveAlimonyAnnual(supporters, alimonyFamilySize)
            : application.AlimonyIncome;
        var totals = request.Economy is { } economy
            ? CalculateIncome(economy, familySize, alimonyAnnual)
            : null;
        ApplyEconomy(application, request.Economy, familySize, alimonyAnnual, totals);

        var detailsResult = await ApplyEconomicDetailsTotalsAsync(
            application, request.EconomicDetails, familySize, request.Members, request.Id, ct);
        if (detailsResult.IsFailure)
        {
            return Result.Failure<ApplicationEntity>(
                detailsResult.ErrorCode!, detailsResult.Message!);
        }

        return Result.Success(application);
    }

    /// <summary>
    /// 数据补全收尾（**保存事务提交后**执行，CT=None）：
    /// ① <see cref="IApplicationService.MarkDataCompletedAsync"/>：status=Approved +
    ///    current_step=6(ARCHIVED) + first_approved_at=COALESCE(created_at) → 补全后就是
    ///    「过去的在保档案」，纳入时间保持建档时写的导入库纳入月份，不被 NOW() 覆盖
    ///    （否则月报「新增救助」会把存量导入户计成当期新增）；
    /// ② <see cref="IImportedArchiveService.DeleteImportedFamilyByApplicationAsync"/>：
    ///    删导入库家庭+人员行 —— 不删则源行一直在，配合幂等查重 `AND deleted_at IS NULL`
    ///    （软删不算）→ 每点一次「建档并办理」就新建一条草稿（实测源行 2642 曾产生 4 条）。
    /// <para>两步失败**只记日志、不阻断保存**（桌面同款）：保存已落库，下次进入仍是补全模式、
    /// 再存一次即可；异常也整体吞掉，不让收尾把已成功的保存拖失败。</para>
    /// </summary>
    private async Task FinishCompletionAsync(
        long applicationId, string operatorName, CancellationToken ct)
    {
        try
        {
            var markResult = await applications.MarkDataCompletedAsync(applicationId, ct);
            if (markResult.IsFailure)
            {
                logger.Error(
                    $"标记数据补全完成失败（下次进入仍会重复提示补全）: ApplicationId={applicationId}, " +
                    $"{markResult.ErrorCode} {markResult.Message}");
            }

            var deleteResult = await importedArchives.DeleteImportedFamilyByApplicationAsync(
                applicationId, ct);
            if (deleteResult.IsFailure)
            {
                logger.Error(
                    $"删除导入库家庭失败（存在重复建档风险）: ApplicationId={applicationId}, " +
                    $"{deleteResult.ErrorCode} {deleteResult.Message}");
            }

            if (markResult.IsSuccess && deleteResult.IsSuccess)
            {
                logger.LogBusiness(
                    "数据补全完成（状态推进为已审批在保 + 删除导入库源行）",
                    ("ApplicationId", applicationId), ("Operator", operatorName));
            }
        }
        catch (Exception ex)
        {
            logger.Error($"数据补全收尾异常: ApplicationId={applicationId}, {ex.Message}");
        }
    }

    // ───────────────────────────── 名册结构变化检测 ─────────────────────────────

    /// <summary>名册结构变化检测结果（任一计数 &gt;0 即触发上方保存守卫）。</summary>
    internal sealed record RosterStructuralChange(
        int AddedCount,
        int RemovedCount,
        int CategoryChangedCount);

    /// <summary>库内成员名册行（旧名册快照元素）。</summary>
    internal sealed record RosterMemberRow(
        long OldId,
        string Name,
        string IdCard,
        string Relationship,
        string Category);

    /// <summary>请求名册里的新增成员（Category 已归一化，IsSupport=赡养抚养扶养人）。</summary>
    internal sealed record RosterAddedMember(
        string Name,
        string IdCard,
        string Relationship,
        string Category,
        bool IsSupport);

    /// <summary>身份类型变更：同一身份证仍在册、归一化 member_category 变化（双向）。</summary>
    internal sealed record RosterCategoryChange(
        RosterMemberRow OldMember,
        string NewCategory,
        string NewName,
        string NewRelationship);

    /// <summary>
    /// 库内旧名册 vs 表单新名册的完整差异集合（成员变更单事务权威口径，对齐桌面
    /// ExecuteMemberChangeSaveAsync：Added / Removed / CategoryChanges 三组互斥）。
    /// </summary>
    internal sealed class RosterChangeAnalysis
    {
        public List<RosterAddedMember> Added { get; } = [];
        public List<RosterMemberRow> Removed { get; } = [];
        public List<RosterCategoryChange> CategoryChanges { get; } = [];

        public int AddedSharedCount => Added.Count(a => !a.IsSupport);
        public int AddedSupportCount => Added.Count(a => a.IsSupport);
        public bool HasStructuralChange =>
            Added.Count > 0 || Removed.Count > 0 || CategoryChanges.Count > 0;
    }

    /// <summary>
    /// 权威名册差异分析：按身份证集合比对库内旧名册与请求新名册（含共同生活 + 赡养两块），
    /// 返回新增、减员、双向身份类型变更三组明细。规则与桌面 ExecuteMemberChangeSaveAsync 同源：
    /// 同一身份证仍在册但 member_category 归一值变化 → 身份类型变更（不算增员/减员）；
    /// 身份证不在新名册 → 减员；不在旧名册 → 增员（支持新增）。
    /// <para>
    /// 名册块为 null 时按「本次不改写该块」（沿库内旧值），兼容分块保存守卫。
    /// 无基准（库内一条成员行都没有，含户主行）时返回空差异。
    /// </para>
    /// </summary>
    internal async Task<Result<RosterChangeAnalysis>> AnalyzeRosterChangeAsync(
        long applicationId,
        IReadOnlyList<ApplicationFormMemberDto>? requestMembers,
        IReadOnlyList<ApplicationFormSupporterDto>? requestSupporters,
        CancellationToken ct)
    {
        var storedResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
        if (storedResult.IsFailure)
        {
            return Result.Failure<RosterChangeAnalysis>(
                storedResult.ErrorCode!, storedResult.Message!);
        }

        var analysis = new RosterChangeAnalysis();
        var storedRows = storedResult.Value ?? [];
        // 无加载基准（库内一条成员行都没有，含户主行）不检测——与桌面
        // _loadedMemberEntities.Count == 0 跳过接管同口径。
        if (storedRows.Count == 0)
        {
            return Result.Success(analysis);
        }

        var oldByCard = new Dictionary<string, RosterMemberRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in storedRows)
        {
            var idCard = (row.IdCard ?? string.Empty).Trim();
            if (idCard.Length == 0)
            {
                continue;
            }

            var category = MemberCategoryHelper.Normalize(
                row.MemberCategory, row.IsApplicant, row.RelationshipToHead);
            if (string.Equals(
                    category, MemberCategoryConstants.HOUSEHOLD_HEAD, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            oldByCard.TryAdd(idCard, new RosterMemberRow(
                row.Id,
                row.Name ?? string.Empty,
                idCard,
                row.RelationshipToHead ?? string.Empty,
                category));
        }

        var newByCard = new Dictionary<string, RosterAddedMember>(StringComparer.OrdinalIgnoreCase);
        // 缺块 = 不改写该块：沿库内旧值
        if (requestMembers is null)
        {
            foreach (var old in oldByCard.Values.Where(o => !string.Equals(
                         o.Category, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase)))
            {
                newByCard[old.IdCard] = new RosterAddedMember(
                    old.Name, old.IdCard, old.Relationship, old.Category, false);
            }
        }
        else
        {
            foreach (var member in requestMembers)
            {
                var idCard = (member.IdCard ?? string.Empty).Trim();
                if (idCard.Length == 0)
                {
                    continue;
                }

                var category = MemberCategoryHelper.Normalize(
                    member.MemberCategory, member.IsApplicant, member.Relation);
                if (string.Equals(
                        category, MemberCategoryConstants.HOUSEHOLD_HEAD, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                newByCard[idCard] = new RosterAddedMember(
                    member.Name ?? string.Empty,
                    idCard,
                    member.Relation ?? string.Empty,
                    category,
                    string.Equals(category, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (requestSupporters is null)
        {
            foreach (var old in oldByCard.Values.Where(o => string.Equals(
                         o.Category, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase)))
            {
                newByCard[old.IdCard] = new RosterAddedMember(
                    old.Name, old.IdCard, old.Relationship, old.Category, true);
            }
        }
        else
        {
            foreach (var supporter in requestSupporters)
            {
                var idCard = (supporter.IdCard ?? string.Empty).Trim();
                if (idCard.Length == 0)
                {
                    continue;
                }

                newByCard[idCard] = new RosterAddedMember(
                    supporter.Name ?? string.Empty,
                    idCard,
                    supporter.Relation ?? string.Empty,
                    MemberCategoryConstants.SUPPORT,
                    true);
            }
        }

        foreach (var old in oldByCard.Values)
        {
            if (!newByCard.TryGetValue(old.IdCard, out var current))
            {
                analysis.Removed.Add(old);
                continue;
            }

            if (!string.Equals(old.Category, current.Category, StringComparison.OrdinalIgnoreCase))
            {
                analysis.CategoryChanges.Add(new RosterCategoryChange(
                    old, current.Category, current.Name, current.Relationship));
            }
        }

        foreach (var current in newByCard.Values)
        {
            if (!oldByCard.ContainsKey(current.IdCard))
            {
                analysis.Added.Add(current);
            }
        }

        return Result.Success(analysis);
    }

    /// <summary>
    /// 检测「库内名册 vs 本次请求名册」的结构变化，供普通保存守卫使用。
    /// 口径与 <see cref="AnalyzeRosterChangeAsync"/> / 前端 detectRosterStructuralChange /
    /// 桌面 TryTakeOverMemberChangeAsync 三侧同源。
    /// </summary>
    internal async Task<Result<RosterStructuralChange?>> DetectRosterStructuralChangeAsync(
        long applicationId,
        IReadOnlyList<ApplicationFormMemberDto>? requestMembers,
        IReadOnlyList<ApplicationFormSupporterDto>? requestSupporters,
        CancellationToken ct)
    {
        var analysisResult = await AnalyzeRosterChangeAsync(
            applicationId, requestMembers, requestSupporters, ct);
        if (analysisResult.IsFailure)
        {
            return Result.Failure<RosterStructuralChange?>(
                analysisResult.ErrorCode!, analysisResult.Message!);
        }

        var analysis = analysisResult.Value!;
        return Result.Success<RosterStructuralChange?>(
            analysis.HasStructuralChange
                ? new RosterStructuralChange(
                    analysis.Added.Count,
                    analysis.Removed.Count,
                    analysis.CategoryChanges.Count)
                : null);
    }

    // ───────────────────────────── 分类判定 ─────────────────────────────

    public async Task<Result<ApplicationFormDto>> ClassifyAsync(
        long applicationId,
        int userId,
        string operatorName,
        CancellationToken ct = default,
        string? mode = null)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(appResult.ErrorCode, appResult.Message);
        }

        var application = appResult.Value;

        // 复核模式：分类判定写到工作新档，不写旧档。
        if (string.Equals(mode, ApplicationFormModes.Review, StringComparison.Ordinal)
            && !IsCompletionMode(application)
            && IsApprovedOrCompleted((application.Status ?? string.Empty).Trim()))
        {
            var draftResult = await ResolveReviewDraftIdAsync(application, operatorName, ct);
            if (draftResult.IsFailure)
            {
                return Result.Failure<ApplicationFormDto>(
                    draftResult.ErrorCode!, draftResult.Message!);
            }

            var draftClassified = await ClassifyAsync(
                draftResult.Value, userId, operatorName, ct, mode: null);
            if (draftClassified.IsFailure)
            {
                return draftClassified;
            }

            return Result.Success(draftClassified.Value with { Id = applicationId });
        }

        // 家庭成员变更模式：分类由 member-change 链路按重算后的经济统一判定并停旧建新，
        // 不允许在这个模式的旧档案上单独分类（对齐全流程单事务口径）。
        // 导入未补全档案走 Completion 分支，由下方既有补全锁拦截（桌面先把模式换成 Completion）。
        if (string.Equals(mode, ApplicationFormModes.MemberChange, StringComparison.Ordinal)
            && !IsCompletionMode(application))
        {
            return Result.Failure<ApplicationFormDto>(
                ErrorCodes.VALIDATION_FAILED,
                "家庭成员变更由「提交」统一重新认定分类，无需单独分类判定");
        }

        // 异地协助不走分类认定
        if (string.Equals(application.ApplicationType, ApplicationTypeConstants.REMOTE_ASSISTANCE, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<ApplicationFormDto>(
                ErrorCodes.VALIDATION_FAILED, "异地协助不走分类认定流程");
        }

        // 补全模式（导入建档且 data_completed_at 为空）：分类与保障金是建档时从导入库带过来的
        // 历史在享值，按当前经济重算会覆盖它。与桌面 ApplicationFormViewModel.IsCompletionMode
        // 的守卫同口径（DetermineClassificationAsync 直接 return + 弹「补全模式下禁止修改分类认定结果」）。
        // 用户口径：补全模式最终金额不因经济数据变动而改变。
        if (IsCompletionMode(application))
        {
            return Result.Failure<ApplicationFormDto>(
                ErrorCodes.VALIDATION_FAILED,
                "数据补全模式下禁止修改分类认定结果，请完成数据补全后再认定");
        }

        // 变更入口模式（家庭信息修正/编辑家庭信息）：桌面 SaveClassificationResultAsync 传
        // allowNonEditable = IsCompletionMode || IsChangeMode，否则已审批档案在 Step5 判定
        // 写回时报「当前状态不允许编辑」。准入闸与保存同一套（状态口径，不含周期）。
        // 经济复核（mode=review）同样要放行写回，否则 Approved 档案的判定结果存不进去。
        var changeEntry = ApplicationFormModes.IsChangeEntry(mode);
        var allowNonEditable = ApplicationFormModes.AllowsNonEditable(mode);
        if (changeEntry)
        {
            var entryCheck = await ValidateChangeEntryAsync(application, mode, checkPeriod: false, ct);
            if (entryCheck is not null)
            {
                return Result.Failure<ApplicationFormDto>(
                    entryCheck.ErrorCode!, entryCheck.Message!);
            }
        }

        // 重新加载成员/赡养人，避免使用前端缓存的旧快照参与判定。
        var membersResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
        if (membersResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(
                membersResult.ErrorCode!, membersResult.Message!);
        }

        var supportersResult = await supporters.GetByApplicationIdAsync(applicationId, ct);
        if (supportersResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(
                supportersResult.ErrorCode!, supportersResult.Message!);
        }

        // 特困判定会用到照料人（有照料人 → 特困前置条件），必须传库内真实数据，
        // 不能传空数组（空数组会把“有照料人”误判成“无照料人”）。
        var caregiversResult = await caregivers.GetByApplicationIdAsync(applicationId, ct);
        if (caregiversResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(
                caregiversResult.ErrorCode!, caregiversResult.Message!);
        }

        // 草稿/提交中尚未享受低保，不得用上一次试算结果触发渐退。
        // 渐退只适用于已审批/已享受的低保户复核；否则会把“上一次判定”误当成“原享受分类”。
        var canTriggerGrace =
            !string.Equals(application.Status, ApplicationStatusCodes.DRAFT, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(application.Status, ApplicationStatusCodes.SUBMITTED, StringComparison.OrdinalIgnoreCase);

        // 主表没有渐退列：重复判定时原分类/原保障金额只能从 nc_biz_grace_periods 取，
        // 否则渐退期内再次判定会因 application.ClassificationResult 已变成“低收入”而丢失渐退。
        var priorGuarantee = application.HouseholdMonthlyGuaranteeAmount;
        var activeGraceResult = await gracePeriods.GetActiveAsync(applicationId, ct);
        GracePeriodRecord? activeGrace = null;
        if (activeGraceResult.IsFailure)
        {
            logger.Warn(
                $"低收入表单读取渐退期失败（按无渐退继续判定）: ApplicationId={applicationId}, " +
                $"{activeGraceResult.ErrorCode} {activeGraceResult.Message}");
        }
        else
        {
            activeGrace = activeGraceResult.Value;
        }

        if (activeGrace is not null && !string.IsNullOrWhiteSpace(activeGrace.OriginalClassification))
        {
            // 仅在内存中传给判定服务（主表无该列，UpdateAsync 不会写库）。
            application.OriginalClassificationResult = activeGrace.OriginalClassification;
        }

        if (!canTriggerGrace)
        {
            // 草稿/提交中不得把上一次试算分类当作“原享受分类”。
            application.OriginalClassificationResult = null;
        }

        var classificationResult = await classification.DetermineClassificationAsync(
            application,
            membersResult.Value ?? [],
            supportersResult.Value ?? [],
            caregiversResult.Value ?? [],
            ct);

        if (classificationResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(
                classificationResult.ErrorCode!, classificationResult.Message!);
        }

        var result = classificationResult.Value;

        if (!canTriggerGrace)
        {
            // 草稿/提交中不参与渐退：正常分类金额照常计算，渐退标记一律清空。
            result.ShouldTriggerGracePeriod = false;
            result.GracePeriod = new GracePeriodCheckResult();
        }

        // 照料护理费只对特困人员有意义；集中供养不发护理费（旧版口径），
        // 分散供养按能力鉴定计算；其余分类按 0 写入。
        var isDestitute = ClassificationConstants.IsCodeDestitute(result.Classification);
        var isCentralized = IsCentralizedSupport(application.DestituteSupportType);
        var caregiverSubsidy = isDestitute && !isCentralized
            ? await classification.CalculateCareAllowanceAsync(applicationId, ct)
            : 0m;
        var classifiedSubsidy = result.ClassifiedSubsidy?.TotalAmount ?? 0m;

        // 渐退期：判定命中才 UPSERT nc_biz_grace_periods；原额超“低保标准×家庭人数”时封顶，
        // 渐退期内按封顶额发放。主表没有渐退列，全部写独立表。
        if (result.ShouldTriggerGracePeriod && result.GracePeriod is { IsEligible: true })
        {
            var graceMonths = GracePeriodConstants.IsValidMonths(result.GracePeriod.Months)
                ? result.GracePeriod.Months
                : GracePeriodConstants.DEFAULT_MONTHS;

            var fallbackPeriod = gracePeriods.CalculatePeriod(graceMonths);
            var graceStart = result.GracePeriod.StartDate == default
                ? fallbackPeriod.GracePeriodStartDate
                : result.GracePeriod.StartDate;
            var graceEnd = result.GracePeriod.EndDate == default
                ? fallbackPeriod.GracePeriodEndDate
                : result.GracePeriod.EndDate;

            // 原额优先取既有渐退记录（重复判定时不得把原额改成续判后的 0），
            // 否则取判定前主表保障金额。
            var originalGuarantee = activeGrace?.OriginalGuaranteeAmount is > 0
                ? activeGrace.OriginalGuaranteeAmount.Value
                : priorGuarantee > 0 ? priorGuarantee : 0m;

            var graceGrantAmount = originalGuarantee;
            if (originalGuarantee > 0)
            {
                var familySize = ResolveApplicationFamilySize(
                    application.FamilySize,
                    (membersResult.Value ?? []).Where(m => !IsSupportMember(m)).ToList());
                var hukou = ClassificationConstants.HukouType.Normalize(application.HukouType);
                var standardType = string.Equals(
                    hukou, ClassificationConstants.HukouType.URBAN, StringComparison.Ordinal)
                    ? "UrbanSubsistenceStandard"
                    : "RuralSubsistenceStandard";
                var standardResult = await standardConfig.GetStandardValueAsync(
                    standardType, hukou, ct: ct);
                if (standardResult.IsSuccess && standardResult.Value > 0 && familySize > 0)
                {
                    var cap = standardResult.Value * familySize;
                    graceGrantAmount = originalGuarantee > cap ? cap : originalGuarantee;
                }
                else
                {
                    logger.Warn(
                        $"低收入表单渐退封顶标准读取失败（不封顶）: ApplicationId={applicationId}, " +
                        $"{standardResult.ErrorCode} {standardResult.Message}");
                }

                // 渐退期内按原享受额（封顶后）发放，不按本次补差公式重算。
                result.GuaranteeAmount = graceGrantAmount;
            }

            var activateResult = await gracePeriods.ActivateAsync(
                applicationId,
                graceMonths,
                graceStart,
                graceEnd,
                result.GracePeriod.OriginalClassification,
                originalGuarantee > 0 ? originalGuarantee : null,
                graceGrantAmount > 0 ? graceGrantAmount : null,
                ct);
            if (activateResult.IsFailure)
            {
                logger.Warn(
                    $"低收入表单渐退期写入失败: ApplicationId={applicationId}, " +
                    $"{activateResult.ErrorCode} {activateResult.Message}");
                return Result.Failure<ApplicationFormDto>(
                    activateResult.ErrorCode!, activateResult.Message!);
            }
        }
        else if (activeGrace is not null)
        {
            // 本次判定不再命中渐退 → 结清既有在效记录（is_active=false），与旧版判定后同步一致。
            var clearResult = await gracePeriods.ClearAsync(applicationId, ct);
            if (clearResult.IsFailure)
            {
                logger.Warn(
                    $"低收入表单渐退期结清失败: ApplicationId={applicationId}, " +
                    $"{clearResult.ErrorCode} {clearResult.Message}");
                return Result.Failure<ApplicationFormDto>(
                    clearResult.ErrorCode!, clearResult.Message!);
            }
        }

        var totalGuarantee = guaranteeAmountService.CalculateTotalGuaranteeAmount(
            result.GuaranteeAmount, classifiedSubsidy, caregiverSubsidy);

        // 只写主表已有列；IneligibleReason/DeterminationBasis 在主表没有对应列，
        // 在本次响应中返回给前端展示，不回写数据库。主表没有渐退列，渐退只写独立表。
        application.ClassificationResult = result.Classification;
        application.IsEligible = result.IsEligible;
        application.HouseholdMonthlyGuaranteeAmount = result.GuaranteeAmount;
        application.ClassifiedSubsidyType = result.ClassifiedSubsidy?.Types ?? string.Empty;
        application.ClassifiedSubsidyAmount = classifiedSubsidy;
        application.CaregiverSubsidyAmount = caregiverSubsidy;
        application.TotalGuaranteeAmount = totalGuarantee;
        application.UpdatedBy = operatorName;

        // 经济复核/变更入口要在已审批档案上写回判定结果，必须放行非草稿；
        // 普通编辑（mode 为空）仍是 false，维持「仅草稿可判定」原闸不动。
        var updateResult = await applications.UpdateAsync(application, ct, allowNonEditable);
        if (updateResult.IsFailure)
        {
            logger.Warn(
                $"低收入表单分类写回失败: ApplicationId={applicationId}, " +
                $"{updateResult.ErrorCode} {updateResult.Message}");
            return Result.Failure<ApplicationFormDto>(
                updateResult.ErrorCode!, updateResult.Message!);
        }

        logger.LogBusiness("低收入表单分类判定",
            ("ApplicationId", applicationId),
            ("Classification", result.Classification ?? string.Empty),
            ("Operator", operatorName));

        // 返回完整表单（含服务端刚重算的收入汇总）；渐退/能力鉴定由 GET 链路从权威表读取。
        // IneligibleReason/DeterminationBasis/判定明细等无主表列，用本次判定结果覆盖回填块。
        var formResult = await GetFormAsync(applicationId, userId, ct);
        if (formResult.IsFailure)
        {
            return Result.Failure<ApplicationFormDto>(formResult.ErrorCode, formResult.Message);
        }

        var classificationDto = formResult.Value.Classification with
        {
            IneligibleReason = result.IneligibleReason ?? string.Empty,
            DeterminationBasis = result.DeterminationBasis ?? string.Empty,
            ClassifiedSubsidyTypes = result.ClassifiedSubsidy?.Types ?? string.Empty,
            ClassifiedSubsidyCount = result.ClassifiedSubsidy?.Count,
            ClassifiedSubsidyPerPersonAmount = result.ClassifiedSubsidy?.PerPersonAmount,
            DeterminationDetails = result.DeterminationDetails ?? [],
            NeedsSingleRescueDraft = result.NeedsSingleRescueDraft,
            SingleRescueMembers = result.SingleRescueMembers ?? []
        };

        return Result.Success(formResult.Value with { Classification = classificationDto });
    }

    // ───────────────────────────── 特困供养方式 ─────────────────────────────

    /// <summary>
    /// 更新特困供养方式/供养机构，随后重新执行分类判定并保存。
    /// 只写主表 destitute_support_type / support_institution_id（旧版口径）；
    /// 集中/分散直接影响特困分类代码与照料护理费（集中供养护理费为 0）。
    /// </summary>
    public async Task<Result<ApplicationFormClassificationDto>> UpdateSupportModeAsync(
        long applicationId,
        ApplicationFormSupportModeRequest request,
        int userId,
        string operatorName,
        CancellationToken ct = default,
        string? mode = null)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationFormClassificationDto>(
                appResult.ErrorCode, appResult.Message);
        }

        var supportType = NormalizeSupportMode(request.SupportType);
        if (supportType.Length == 0)
        {
            return Result.Failure<ApplicationFormClassificationDto>(
                ErrorCodes.VALIDATION_FAILED, "供养方式无效，只能选择集中供养或分散供养");
        }

        // 变更入口模式：已审批档案按桌面同口径放行（桌面 UpdateSupportModeAsync →
        // DetermineClassificationAsync + SaveClassificationResultAsync 均带 allowNonEditable）。
        // 经济复核同理要放行，否则 Approved 档案改不了供养方式。
        var changeEntry = ApplicationFormModes.IsChangeEntry(mode);
        var allowNonEditable = ApplicationFormModes.AllowsNonEditable(mode);
        if (changeEntry)
        {
            var entryCheck = await ValidateChangeEntryAsync(
                appResult.Value, mode, checkPeriod: false, ct);
            if (entryCheck is not null)
            {
                return Result.Failure<ApplicationFormClassificationDto>(
                    entryCheck.ErrorCode!, entryCheck.Message!);
            }
        }

        var application = appResult.Value;
        application.DestituteSupportType = supportType;
        application.SupportInstitutionId = request.InstitutionId is > 0
            ? request.InstitutionId.Value
            : 0;
        application.UpdatedBy = operatorName;

        var updateResult = await applications.UpdateAsync(application, ct, allowNonEditable);
        if (updateResult.IsFailure)
        {
            logger.Warn(
                $"低收入表单供养方式写回失败: ApplicationId={applicationId}, " +
                $"{updateResult.ErrorCode} {updateResult.Message}");
            return Result.Failure<ApplicationFormClassificationDto>(
                updateResult.ErrorCode!, updateResult.Message!);
        }

        logger.LogBusiness("低收入表单更新特困供养方式",
            ("ApplicationId", applicationId),
            ("SupportType", supportType),
            ("InstitutionId", application.SupportInstitutionId),
            ("Operator", operatorName));

        // mode 透传：变更入口模式下本次判定同样要放行已审批档案写回。
        var classifyResult = await ClassifyAsync(applicationId, userId, operatorName, ct, mode);
        return classifyResult.IsFailure
            ? Result.Failure<ApplicationFormClassificationDto>(
                classifyResult.ErrorCode, classifyResult.Message)
            : Result.Success(classifyResult.Value.Classification);
    }

    // ───────────────────────────── 归档完成 ─────────────────────────────

    public async Task<Result<ApplicationFormCompleteResult>> CompleteAsync(
        long applicationId,
        int userId,
        string operatorName,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationFormCompleteResult>(appResult.ErrorCode, appResult.Message);
        }

        if (string.IsNullOrWhiteSpace(appResult.Value.ClassificationResult))
        {
            return Result.Failure<ApplicationFormCompleteResult>(
                ErrorCodes.VALIDATION_FAILED, "请先完成分类判定再归档");
        }

        // 异地协助不走正式归档
        if (string.Equals(appResult.Value.ApplicationType, ApplicationTypeConstants.REMOTE_ASSISTANCE, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<ApplicationFormCompleteResult>(
                ErrorCodes.VALIDATION_FAILED, "异地协助请使用办结操作，不走低收入归档");
        }

        var completeResult = await applications.CompleteArchiveAsync(applicationId, operatorName, ct);
        if (completeResult.IsFailure)
        {
            return Result.Failure<ApplicationFormCompleteResult>(
                completeResult.ErrorCode!, completeResult.Message!);
        }

        logger.LogBusiness("低收入表单归档完成",
            ("ApplicationId", applicationId), ("Operator", operatorName));

        return Result.Success(new ApplicationFormCompleteResult(
            ApplicationStatusCodes.APPROVED, WorkflowSteps.ARCHIVED));
    }

    /// <summary>
    /// 异地协助办结：将状态从 RemoteAssistanceDraft 置为 RemoteAssistanceCompleted。
    /// 已办结后为终态只读，不进入月报/在保/停保口径。
    /// </summary>
    public async Task<Result<ApplicationFormCompleteResult>> CompleteRemoteAssistanceAsync(
        long applicationId,
        int userId,
        string operatorName,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationFormCompleteResult>(appResult.ErrorCode, appResult.Message);
        }

        // 必须是异地协助类型
        if (!string.Equals(appResult.Value.ApplicationType, ApplicationTypeConstants.REMOTE_ASSISTANCE, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<ApplicationFormCompleteResult>(
                ErrorCodes.VALIDATION_FAILED, "仅异地协助记录可以使用办结操作");
        }

        // 必须是办理中状态
        if (!string.Equals(appResult.Value.Status, ApplicationStatusCodes.REMOTE_ASSISTANCE_DRAFT, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<ApplicationFormCompleteResult>(
                ErrorCodes.VALIDATION_FAILED, "仅异地协助办理中状态可以办结");
        }

        var completeResult = await applications.CompleteRemoteAssistanceAsync(applicationId, operatorName, ct);
        if (completeResult.IsFailure)
        {
            return Result.Failure<ApplicationFormCompleteResult>(
                completeResult.ErrorCode!, completeResult.Message!);
        }

        logger.LogBusiness("异地协助办结",
            ("ApplicationId", applicationId), ("Operator", operatorName));

        return Result.Success(new ApplicationFormCompleteResult(
            ApplicationStatusCodes.REMOTE_ASSISTANCE_COMPLETED, appResult.Value.CurrentStep));
    }

    // ───────────────────────────── 回访补录 ─────────────────────────────

    /// <summary>
    /// 补录一条回访。申请必须存在且在当前用户数据范围内；applicant_id_card 由
    /// IVisitRecordService.AddAsync 从主表同源带出，不接受前端传入。
    /// </summary>
    public async Task<Result<ApplicationVisitCreatedResult>> AddVisitAsync(
        long applicationId,
        ApplicationVisitCreateRequest request,
        int userId,
        string operatorName,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationVisitCreatedResult>(appResult.ErrorCode, appResult.Message);
        }

        var visitAt = ParseDate(request.VisitAt);
        if (visitAt is null)
        {
            if (!string.IsNullOrWhiteSpace(request.VisitAt))
            {
                return Result.Failure<ApplicationVisitCreatedResult>(
                    ErrorCodes.VALIDATION_FAILED, "回访时间格式无效");
            }

            visitAt = DateTime.Today;
        }

        if (string.IsNullOrWhiteSpace(request.VisitResult))
        {
            return Result.Failure<ApplicationVisitCreatedResult>(
                ErrorCodes.VALIDATION_FAILED, "回访情况不能为空");
        }

        var record = new VisitRecord
        {
            ApplicationId = applicationId,
            VisitAt = visitAt.Value,
            VisitBy = string.IsNullOrWhiteSpace(request.VisitBy)
                ? operatorName
                : request.VisitBy.Trim(),
            VisitResult = request.VisitResult.Trim(),
            VisitRemark = request.VisitRemark ?? string.Empty
        };

        var addResult = await visitRecords.AddAsync(record, operatorName, ct);
        if (addResult.IsFailure)
        {
            logger.Warn(
                $"低收入表单回访补录失败: ApplicationId={applicationId}, Operator={operatorName}, " +
                $"{addResult.ErrorCode} {addResult.Message}");
            return Result.Failure<ApplicationVisitCreatedResult>(
                addResult.ErrorCode!, addResult.Message!);
        }

        logger.LogBusiness("低收入表单回访补录",
            ("ApplicationId", applicationId),
            ("VisitRecordId", addResult.Value),
            ("Operator", operatorName));

        return Result.Success(new ApplicationVisitCreatedResult(addResult.Value));
    }

    // ───────────────────────────── Step3 导入 ─────────────────────────────

    /// <summary>
    /// Step3 补贴导入：按主表申请人 + 共同生活成员（排除赡养行）的身份证查询年度种植补贴。
    /// 只读，不写库；前端把结果放入 economicDetails.subsidies 后随 PUT /form 保存。
    /// </summary>
    public async Task<Result<List<SubsidyImportRecord>>> GetSubsidyImportsAsync(
        long applicationId,
        int userId,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<List<SubsidyImportRecord>>(appResult.ErrorCode, appResult.Message);
        }

        var idCards = new List<string>();
        var seenIdCards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddDistinct(idCards, seenIdCards, appResult.Value.ApplicantIdCard);

        var membersResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
        if (membersResult.IsFailure)
        {
            return Result.Failure<List<SubsidyImportRecord>>(
                membersResult.ErrorCode!, membersResult.Message!);
        }

        foreach (var member in membersResult.Value ?? [])
        {
            // 赡养人只在 Step3 赡养块维护，不属于共同生活成员，不参与补贴导入。
            if (IsSupportMember(member))
            {
                continue;
            }

            AddDistinct(idCards, seenIdCards, member.IdCard);
        }

        return await subsidyData.GetSubsidiesByIdCardsAsync(idCards, ct);
    }

    /// <summary>
    /// Step3 土地确权导入：按主表申请人 + 共同生活成员（排除赡养行）姓名查询确权地块。
    /// 确权底表只有承包人姓名、没有身份证列，故这里只能按姓名匹配。
    /// 只读，不写库；前端把结果放入 economicDetails 后随 PUT /form 保存。
    /// </summary>
    public async Task<Result<List<LandConfirmationRecord>>> GetLandConfirmationImportsAsync(
        long applicationId,
        int userId,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<List<LandConfirmationRecord>>(appResult.ErrorCode, appResult.Message);
        }

        var names = new List<string>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        AddDistinct(names, seenNames, appResult.Value.ApplicantName);

        var membersResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
        if (membersResult.IsFailure)
        {
            return Result.Failure<List<LandConfirmationRecord>>(
                membersResult.ErrorCode!, membersResult.Message!);
        }

        foreach (var member in membersResult.Value ?? [])
        {
            if (IsSupportMember(member))
            {
                continue;
            }

            AddDistinct(names, seenNames, member.Name);
        }

        return await landContracts.GetRecordsByNamesAsync(names, ct);
    }

    /// <summary>
    /// Step3 银行流水核对带入：按主表申请人 + 共同生活成员（排除赡养行）身份证查询最新核对批次，
    /// 返回命中/未命中成员明细 + 汇总 + 超阈值提示（阈值公式在 Core
    /// <see cref="IBankFlowQueryService.BuildExceedHintAsync"/>，本服务不重算金额）。
    /// 只读，不写库；前端把合计余额写入 economicDetails.financialAssets 存款额后随 PUT /form 保存，
    /// 明细表仅展示。
    /// </summary>
    public async Task<Result<BankFlowImportPreviewDto>> GetBankFlowImportsAsync(
        long applicationId,
        int userId,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<BankFlowImportPreviewDto>(appResult.ErrorCode, appResult.Message);
        }

        var idCards = new List<string>();
        var seenIdCards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddDistinct(idCards, seenIdCards, appResult.Value.ApplicantIdCard);

        var membersResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
        if (membersResult.IsFailure)
        {
            return Result.Failure<BankFlowImportPreviewDto>(
                membersResult.ErrorCode!, membersResult.Message!);
        }

        var members = (membersResult.Value ?? [])
            .Where(member => !IsSupportMember(member))
            .ToList();
        foreach (var member in members)
        {
            AddDistinct(idCards, seenIdCards, member.IdCard);
        }

        if (idCards.Count == 0)
        {
            return Result.Failure<BankFlowImportPreviewDto>(
                ErrorCodes.VALIDATION_FAILED, "请先填写申请人身份证号或添加家庭成员");
        }

        var queryResult = await bankFlow.GetByIdCardsAsync(idCards, ct);
        if (queryResult.IsFailure)
        {
            return Result.Failure<BankFlowImportPreviewDto>(
                queryResult.ErrorCode, queryResult.Message);
        }

        var data = queryResult.Value ?? new Dictionary<string, BankFlowPersonData>();
        var applicantIdCard = appResult.Value.ApplicantIdCard?.Trim() ?? string.Empty;

        // 明细行：申请人在前，其余成员按录入顺序；命中/未命中都返回给前端展示。
        var rows = new List<BankFlowMemberRowDto>(idCards.Count);
        decimal totalBalance = 0;
        decimal maxFlow = 0;
        var hasMachineryExceed = false;

        foreach (var idCard in idCards)
        {
            if (data.TryGetValue(idCard.Trim().ToUpperInvariant(), out var person))
            {
                var record = person.Record;
                totalBalance += record.TotalBalance;
                if (record.MaxFlowAmount > maxFlow)
                {
                    maxFlow = record.MaxFlowAmount;
                }

                hasMachineryExceed |= record.IsMachineryExceed;
                rows.Add(new BankFlowMemberRowDto(
                    record.PersonName ?? string.Empty,
                    record.IdCard ?? string.Empty,
                    true,
                    record.TotalBalance,
                    record.TotalBalanceDisplay,
                    record.MaxFlowAmount,
                    record.MaxFlowAmountDisplay,
                    record.BankSummary ?? string.Empty,
                    record.IsExceed));
                continue;
            }

            var unmatchedName = members
                .FirstOrDefault(member => string.Equals(
                    (member.IdCard ?? string.Empty).Trim(),
                    idCard.Trim(),
                    StringComparison.OrdinalIgnoreCase))
                ?.Name
                ?? (string.Equals(idCard.Trim(), applicantIdCard, StringComparison.OrdinalIgnoreCase)
                    ? "申请人"
                    : string.Empty);

            rows.Add(new BankFlowMemberRowDto(
                unmatchedName, idCard, false, 0m, "—", 0m, "—",
                "核对数据中无此身份证", false));
        }

        var matchedCount = rows.Count(row => row.Matched);
        var batchNo = data.Count > 0 ? data.Values.First().BatchNo : string.Empty;
        var summary = BuildBankFlowSummary(
            batchNo, matchedCount, idCards.Count, totalBalance, maxFlow);

        // 家庭人数：主表/成员行现算值与已收集身份证数取大者（与桌面版口径一致，至少 1 人）。
        var familySize = Math.Max(
            ResolveApplicationFamilySize(appResult.Value.FamilySize, members),
            idCards.Count);
        var exceedHint = await bankFlow.BuildExceedHintAsync(
            totalBalance,
            familySize,
            appResult.Value.ClassificationResult,
            ClassificationConstants.HukouType.Normalize(appResult.Value.HukouType),
            ct);

        return Result.Success(new BankFlowImportPreviewDto(
            batchNo,
            totalBalance,
            maxFlow,
            matchedCount,
            idCards.Count,
            summary,
            exceedHint,
            hasMachineryExceed,
            rows));
    }

    /// <summary>带入摘要文案（与桌面版 ApplicationFormViewModel.BankFlow 一致，金额固定两位小数）。</summary>
    private static string BuildBankFlowSummary(
        string batchNo,
        int matchedCount,
        int totalCount,
        decimal totalBalance,
        decimal maxFlow)
    {
        var summary =
            $"批次 {batchNo}：命中 {matchedCount}/{totalCount} 人，" +
            $"合计余额 {totalBalance.ToString("N2", CultureInfo.InvariantCulture)} 元，" +
            $"12月最高流水 {maxFlow.ToString("N2", CultureInfo.InvariantCulture)} 元";

        return matchedCount < totalCount
            ? summary + $"（{totalCount - matchedCount} 人未在核对数据中，已在明细标注）"
            : summary;
    }

    // ───────────────────────────── 删除草稿 ─────────────────────────────

    public async Task<Result> DeleteAsync(
        long applicationId,
        int userId,
        string operatorName,
        CancellationToken ct = default)
    {
        var appResult = await LoadInScopeAsync(applicationId, userId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure(appResult.ErrorCode, appResult.Message);
        }

        if (!IsDraft(appResult.Value.Status))
        {
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "仅草稿状态的申请可以删除");
        }

        var deleteResult = await applications.DeleteAsync(applicationId, ct);
        if (deleteResult.IsFailure)
        {
            return deleteResult;
        }

        logger.LogBusiness("低收入表单删除草稿",
            ("ApplicationId", applicationId), ("Operator", operatorName));

        return Result.Success();
    }

    // ───────────────────────────── 数据范围 ─────────────────────────────

    /// <summary>
    /// 读取申请并强制当前用户数据范围。越权与不存在都返回 NOT_FOUND（404）。
    /// </summary>
    private async Task<Result<ApplicationEntity>> LoadInScopeAsync(
        long applicationId,
        int userId,
        CancellationToken ct)
    {
        var scope = await dataScope.BuildAsync(
            userId, DataScopeTarget.Applications, "a", 2, ct);

        var sql = "SELECT COUNT(*) FROM nc_biz_applications a " +
                  "WHERE a.id = $1 AND a.deleted_at IS NULL";
        var parameters = new List<object?> { applicationId };
        if (!scope.IsEmpty)
        {
            sql += " AND " + scope.Sql;
            parameters.AddRange(scope.Parameters);
        }

        var countResult = await database.ExecuteScalarAsync<long?>(sql, ct, parameters.ToArray());
        if (countResult.IsFailure)
        {
            return Result.Failure<ApplicationEntity>(countResult.ErrorCode!, countResult.Message!);
        }

        if ((countResult.Value ?? 0) == 0)
        {
            return Result.Failure<ApplicationEntity>(ApiErrorCodes.NotFound, "申请不存在");
        }

        var appResult = await applications.GetByIdAsync(applicationId, ct);
        if (appResult.IsFailure)
        {
            return Result.Failure<ApplicationEntity>(appResult.ErrorCode!, appResult.Message!);
        }

        if (appResult.Value is null)
        {
            return Result.Failure<ApplicationEntity>(ApiErrorCodes.NotFound, "申请不存在");
        }

        return Result.Success(appResult.Value);
    }

    // ───────────────────────────── 关联数据保存 ─────────────────────────────

    /// <summary>
    /// 主表保存后的关联数据编排：成员 → 户主行同步 → 赡养人 → 入户调查。
    /// 调用方已处于事务中，任一失败由外层事务整体回滚。
    /// </summary>
    private async Task<Result> SaveRelatedAsync(
        long applicationId,
        ApplicationFormSaveRequest request,
        int familySize,
        int alimonyFamilySize,
        string operatorName,
        CancellationToken ct,
        DateTime? lockedSurveyDate = null)
    {
        var memberIdMap = new Dictionary<long, long>();
        if (request.Members is { } memberDtos)
        {
            var saveMembers = await SaveMembersAsync(applicationId, memberDtos, request.Basic, ct);
            if (saveMembers.IsFailure)
            {
                return Result.Failure(saveMembers.ErrorCode, saveMembers.Message);
            }

            memberIdMap = saveMembers.Value;
        }

        // 户主行由主表单向维护（成员表不参与全删全插），每次保存后同步一次，幂等。
        var headResult = await familyMembers.UpsertHouseholdHeadFromApplicationAsync(applicationId, ct);
        if (headResult.IsFailure)
        {
            return headResult;
        }

        if (request.Supporters is { } supporterDtos)
        {
            var saveSupporters = await SaveSupportersAsync(
                applicationId, supporterDtos, alimonyFamilySize, ct);
            if (saveSupporters.IsFailure)
            {
                return saveSupporters;
            }
        }

        if (request.Survey is { } surveyDto)
        {
            var saveSurvey = await SaveSurveyAsync(applicationId, surveyDto, ct, lockedSurveyDate);
            if (saveSurvey.IsFailure)
            {
                return saveSurvey;
            }
        }

        if (request.EconomicDetails is { } detailsDto)
        {
            var saveDetails = await SaveEconomicDetailsAsync(
                applicationId, detailsDto, memberIdMap, ct);
            if (saveDetails.IsFailure)
            {
                return saveDetails;
            }
        }

        if (request.Caregivers is { } caregiverDtos)
        {
            var saveCaregivers = await SaveCaregiversAsync(applicationId, caregiverDtos, memberIdMap, ct);
            if (saveCaregivers.IsFailure)
            {
                return saveCaregivers;
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 经济明细整批重写。土地确权组随请求整包重写（SaveAllAsync 先插新组再删旧组）；
    /// 请求未携带该块（null）时沿用库内已保存的组，兼容旧客户端。
    /// </summary>
    private async Task<Result> SaveEconomicDetailsAsync(
        long applicationId,
        ApplicationFormEconomicDetailsDto dto,
        IReadOnlyDictionary<long, long> memberIdMap,
        CancellationToken ct)
    {
        // 只有请求明确未携带土地组时才需要读库回填；携带（含空数组）时直接以请求为准。
        var landGroups = dto.LandConfirmationGroups;
        if (landGroups is null)
        {
            var existingResult = await economicDetails.LoadAllAsync(applicationId, ct);
            if (existingResult.IsFailure)
            {
                return Result.Failure(existingResult.ErrorCode!, existingResult.Message!);
            }

            landGroups = existingResult.Value.LandConfirmationGroups ?? [];
        }

        // 过滤空组并重排组号；土地状态缺失时按旧版默认“存活享有”。
        var groupsToSave = new List<LandConfirmationGroup>(landGroups.Count);
        foreach (var group in landGroups)
        {
            if (group is null)
            {
                continue;
            }

            group.GroupId = groupsToSave.Count + 1;
            foreach (var person in group.Persons)
            {
                if (string.IsNullOrWhiteSpace(person.LandStatus))
                {
                    person.LandStatus = LandStatusConstants.LIVING_ENTITLED;
                }
            }

            groupsToSave.Add(group);
        }

        // 明细行统一归到当前申请；成员行全删全插换了 id，明细的 member_id 同步迁移。
        long MapMember(long memberId)
            => memberId > 0 && memberIdMap.TryGetValue(memberId, out var newId) ? newId : memberId;

        foreach (var item in dto.LaborIncomes ?? [])
        {
            item.ApplicationId = applicationId;
            item.MemberId = MapMember(item.MemberId);
        }
        foreach (var item in dto.BusinessIncomes ?? [])
        {
            item.ApplicationId = applicationId;
            item.MemberId = MapMember(item.MemberId);
        }
        foreach (var item in dto.PropertyIncomes ?? [])
        {
            item.ApplicationId = applicationId;
            item.MemberId = MapMember(item.MemberId);
        }
        foreach (var item in dto.TransferIncomes ?? [])
        {
            item.ApplicationId = applicationId;
            item.MemberId = MapMember(item.MemberId);
        }
        foreach (var item in dto.RigidExpenditures ?? [])
        {
            item.ApplicationId = applicationId;
            item.MemberId = MapMember(item.MemberId);
        }
        foreach (var item in dto.FamilyProperties ?? [])
        {
            item.ApplicationId = applicationId;
            item.MemberId = MapMember(item.MemberId);
        }
        foreach (var item in dto.Vehicles ?? [])
        {
            item.ApplicationId = applicationId;
            item.MemberId = MapMember(item.MemberId);
        }
        foreach (var item in dto.Machineries ?? [])
        {
            item.ApplicationId = applicationId;
            item.MemberId = MapMember(item.MemberId);
        }
        foreach (var item in dto.OtherIncomes ?? []) item.ApplicationId = applicationId;
        foreach (var item in dto.Subsidies ?? []) item.ApplicationId = applicationId;
        foreach (var item in dto.BreedingIncomes ?? []) item.ApplicationId = applicationId;
        foreach (var item in dto.FinancialAssets ?? []) item.ApplicationId = applicationId;
        foreach (var item in dto.LandRegistrations ?? []) item.ApplicationId = applicationId;

        var saveResult = await economicDetails.SaveAllAsync(
            applicationId,
            dto.LaborIncomes ?? [],
            dto.BusinessIncomes ?? [],
            dto.PropertyIncomes ?? [],
            dto.TransferIncomes ?? [],
            dto.OtherIncomes ?? [],
            dto.Subsidies ?? [],
            dto.BreedingIncomes ?? [],
            dto.RigidExpenditures ?? [],
            dto.FamilyProperties ?? [],
            dto.Vehicles ?? [],
            dto.Machineries ?? [],
            dto.FinancialAssets ?? [],
            dto.LandRegistrations ?? [],
            groupsToSave,
            ct);

        return saveResult.IsFailure
            ? Result.Failure(saveResult.ErrorCode!, saveResult.Message!)
            : Result.Success();
    }

    private async Task<Result> SaveCaregiversAsync(
        long applicationId,
        List<Caregiver> caregiverDtos,
        IReadOnlyDictionary<long, long> memberIdMap,
        CancellationToken ct)
    {
        // 不直接回写请求实体：Caregiver 的 Selected* 绑定属性 setter 会联动清空
        // EmploymentStatus/MainIncomeSource（GET 回传的 null 选项），这里只复制落库列。
        var list = new List<Caregiver>(caregiverDtos.Count);
        foreach (var dto in caregiverDtos)
        {
            if (dto is null)
            {
                continue;
            }

            list.Add(new Caregiver
            {
                ApplicationId = applicationId,
                // 共同生活成员保存时全删全插会换新 id，按旧→新映射迁移被照料人引用；
                // 户主行不重建，其旧 id 继续有效（映射表里没有则原样保留）。
                CaredMemberId = dto.CaredMemberId > 0
                                 && memberIdMap.TryGetValue(dto.CaredMemberId, out var newMemberId)
                    ? newMemberId
                    : dto.CaredMemberId,
                Name = dto.Name ?? string.Empty,
                IdCard = (dto.IdCard ?? string.Empty).Trim(),
                Phone = dto.Phone ?? string.Empty,
                Relationship = ToCoreRelationship(dto.Relationship),
                Gender = NormalizeGender(dto.Gender),
                Age = dto.Age,
                Ethnicity = ToCoreEthnicity(dto.Ethnicity),
                MaritalStatus = ToCoreMaritalStatus(dto.MaritalStatus),
                HukouType = dto.HukouType ?? string.Empty,
                EducationLevel = ToCoreEducationLevel(dto.EducationLevel),
                PoliticalStatus = ToCorePoliticalStatus(dto.PoliticalStatus),
                HealthStatus = ToCoreHealthStatus(dto.HealthStatus),
                EmploymentStatus = ToCoreEmploymentStatus(dto.EmploymentStatus),
                MainIncomeSource = ToCoreIncomeSource(dto.MainIncomeSource),
                WorkUnit = dto.WorkUnit ?? string.Empty,
                Position = dto.Position ?? string.Empty,
                Address = dto.Address ?? string.Empty,
                BankName = dto.BankName ?? string.Empty,
                BankAccount = dto.BankAccount ?? string.Empty
            });
        }

        var saveResult = await caregivers.SaveAsync(applicationId, list, ct);
        return saveResult.IsFailure
            ? Result.Failure(saveResult.ErrorCode!, saveResult.Message!)
            : Result.Success();
    }

    /// <summary>
    /// 全删全插共同生活成员，返回“旧成员 id → 新成员 id”映射，供照料人 cared_member_id 迁移。
    /// </summary>
    private async Task<Result<Dictionary<long, long>>> SaveMembersAsync(
        long applicationId,
        List<ApplicationFormMemberDto> memberDtos,
        ApplicationFormBasicDto? basic,
        CancellationToken ct)
    {
        // 先读取旧成员，用于保留表单未建模的列（家庭住址、婚姻/学历/政治面貌、疾病分类等），
        // 避免“全删全插”把这些字段静默清零。
        var existingResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
        if (existingResult.IsFailure)
        {
            return Result.Failure<Dictionary<long, long>>(
                existingResult.ErrorCode!, existingResult.Message!);
        }

        var existingById = new Dictionary<long, FamilyMember>();
        var existingByIdCard = new Dictionary<string, FamilyMember>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in existingResult.Value ?? [])
        {
            if (IsSupportMember(existing))
            {
                continue;
            }

            existingById[existing.Id] = existing;
            if (!string.IsNullOrWhiteSpace(existing.IdCard))
            {
                existingByIdCard.TryAdd(existing.IdCard.Trim(), existing);
            }
        }

        var deleteResult = await familyMembers.DeleteNonSupportByApplicationIdAsync(applicationId, ct);
        if (deleteResult.IsFailure)
        {
            return Result.Failure<Dictionary<long, long>>(
                deleteResult.ErrorCode!, deleteResult.Message!);
        }

        var seenIdCards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requests = new List<FamilyMemberCreateRequest>(memberDtos.Count);
        var applicantIdCard = (basic?.ApplicantIdCard ?? string.Empty).Trim();

        foreach (var member in memberDtos)
        {
            var category = MemberCategoryHelper.Normalize(
                member.MemberCategory, member.IsApplicant, member.Relation);

            // 赡养行由 SupporterService 独占写入；户主行由 UpsertHouseholdHead 维护。
            if (string.Equals(category, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (member.IsApplicant
                || member.IsHouseholdHead
                || string.Equals(category, MemberCategoryConstants.HOUSEHOLD_HEAD, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(member.Name) || string.IsNullOrWhiteSpace(member.IdCard))
            {
                continue;
            }

            var idCard = member.IdCard.Trim();

            // 即使前端漏标 isHouseholdHead/memberCategory，身份证与主表申请人一致的成员也归户主行，
            // 不能再插入一份（会与 UpsertHouseholdHead 的户主行撞身份证唯一校验）。
            if (applicantIdCard.Length > 0
                && string.Equals(idCard, applicantIdCard, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!seenIdCards.Add(idCard))
            {
                logger.Info($"低收入表单跳过重复身份证成员: ApplicationId={applicationId}");
                continue;
            }

            FamilyMember? existing = null;
            if (member.Id > 0)
            {
                existingById.TryGetValue(member.Id, out existing);
            }
            if (existing is null)
            {
                existingByIdCard.TryGetValue(idCard, out existing);
            }

            var createRequest = ToMemberCreateRequest(applicationId, member, basic);
            PreserveUnmodeledMemberFields(createRequest, existing);
            requests.Add(createRequest);
        }

        if (requests.Count == 0)
        {
            return Result.Success(new Dictionary<long, long>());
        }

        var addResult = await familyMembers.AddRangeAsync(requests, ct);
        if (addResult.IsFailure)
        {
            return Result.Failure<Dictionary<long, long>>(
                addResult.ErrorCode!, addResult.Message!);
        }

        // 旧行已删除，按身份证把旧 id 映射到新插入的 id（户主行未重建，不在此表）。
        var newIdByIdCard = addResult.Value;
        var idMap = new Dictionary<long, long>();
        foreach (var (oldId, oldMember) in existingById)
        {
            var idCard = (oldMember.IdCard ?? string.Empty).Trim();
            if (idCard.Length > 0 && newIdByIdCard.TryGetValue(idCard, out var newId))
            {
                idMap[oldId] = newId;
            }
        }

        return Result.Success(idMap);
    }

    /// <summary>
    /// 保存赡养/抚养/扶养义务人。年赡养费是只读派生值：
    /// <c>round(月费 × 月数 × 计赡养费人口, 2)</c>，前端传来的 annualSupportFee 一律忽略；
    /// 月数落在 nc_biz_family_members.support_months（supporter 行，member_category='Support'），
    /// 乘数取申请表 alimony_family_size（独立于申请表家庭人口，已由调用方解析），
    /// 赡养人自家人口落 family_size 列、不参与计算。
    /// 基础列与地址由 SupporterService 写入；疾病/残疾列不在 Supporter 实体中，
    /// 保存后按行 ID 用一次批量 UPDATE 补齐（同事务，失败整体回滚）。
    /// </summary>
    private async Task<Result> SaveSupportersAsync(
        long applicationId,
        List<ApplicationFormSupporterDto> supporterDtos,
        int alimonyFamilySize,
        CancellationToken ct)
    {
        var existingResult = await supporters.GetByApplicationIdAsync(applicationId, ct);
        if (existingResult.IsFailure)
        {
            return Result.Failure(existingResult.ErrorCode!, existingResult.Message!);
        }

        var existingList = existingResult.Value ?? [];
        var existingById = existingList.ToDictionary(x => x.Id);
        var existingByIdCard = new Dictionary<string, Supporter>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in existingList)
        {
            if (!string.IsNullOrWhiteSpace(existing.IdCard))
            {
                existingByIdCard.TryAdd(existing.IdCard.Trim(), existing);
            }
        }

        // 疾病/残疾/地址文本列不在 Supporter 实体中：先取旧值，供旧客户端未传字段时保持原值。
        // 不按 member_category 过滤：历史行可能是中文分类值，按 id 命中即可（仅本申请范围）。
        var healthById = new Dictionary<long, SupporterHealthRow>();
        const string healthSql = @"SELECT id, disease_code, disease_category, disease_name,
                secondary_disease, is_severe_disease, medical_self_paid_12m,
                disability_type, disability_level, disability_certificate_no,
                is_disabled, is_severe_disability, hukou_address
            FROM nc_biz_family_members
            WHERE application_id = $1 AND deleted_at IS NULL";
        var healthResult = await database.QueryAsync<SupporterHealthRow>(healthSql, ct, applicationId);
        if (healthResult.IsFailure)
        {
            return Result.Failure(healthResult.ErrorCode!, healthResult.Message!);
        }

        foreach (var row in healthResult.Value ?? [])
        {
            healthById[row.Id] = row;
        }

        var multiplier = alimonyFamilySize > 0 ? alimonyFamilySize : 1;
        var list = new List<Supporter>(supporterDtos.Count);
        var healthUpdates = new List<SupporterHealthUpdate>(supporterDtos.Count);

        foreach (var dto in supporterDtos)
        {
            var id = dto.Id > 0 && existingById.ContainsKey(dto.Id) ? dto.Id : 0;
            var idCard = (dto.IdCard ?? string.Empty).Trim();
            if (id == 0 && idCard.Length > 0 && existingByIdCard.TryGetValue(idCard, out var byCard))
            {
                id = byCard.Id;
            }

            Supporter? existing = null;
            if (id > 0)
            {
                existingById.TryGetValue(id, out existing);
            }

            healthById.TryGetValue(id, out var existingHealth);

            // 月数：本次有值优先；否则沿用旧行；旧行也没有则按旧版默认 12。
            var months = dto.SupportMonths is > 0
                ? dto.SupportMonths.Value
                : existing is { SupportMonths: > 0 } ? existing.SupportMonths : 12;
            var monthly = ResolveMonthlySupportFee(dto);

            // 赡养人自家人口（family_size 列）：本次有值优先，否则沿用旧值，最低 1。
            var supporterFamilySize = dto.SupporterFamilySize is > 0
                ? dto.SupporterFamilySize.Value
                : existing is { SupporterFamilySize: > 0 } ? existing.SupporterFamilySize : 1;

            var supporter = new Supporter
            {
                Id = id,
                ApplicationId = applicationId,
                Name = dto.Name ?? string.Empty,
                IdCard = idCard,
                Relationship = ToCoreRelationship(dto.Relation),
                Gender = NormalizeGender(dto.Gender),
                Age = dto.Age,
                MonthlySupportFee = monthly,
                IsSupportAbility = dto.IsSupportAbility,
                SupportMonths = months,
                SupporterFamilySize = supporterFamilySize
            };

            // 表单未建模的赡养人字段沿用旧值；新增字段以 null 区分“旧客户端未传”（保持旧值）
            // 与“用户显式清空”（空字符串落库）。
            supporter.AnnualIncome = existing?.AnnualIncome ?? 0m;
            supporter.WorkCapacity = existing?.WorkCapacity ?? string.Empty;

            supporter.Ethnicity = dto.Ethnicity is null
                ? existing?.Ethnicity ?? string.Empty
                : ToCoreEthnicity(dto.Ethnicity);
            supporter.HukouType = dto.HukouType ?? existing?.HukouType ?? string.Empty;
            supporter.WorkUnit = dto.WorkUnit ?? existing?.WorkUnit ?? string.Empty;
            supporter.MainIncomeSource = dto.MainIncomeSource is null
                ? existing?.MainIncomeSource ?? string.Empty
                : ToCoreIncomeSource(dto.MainIncomeSource);

            supporter.MaritalStatus = dto.MaritalStatus is null
                ? existing?.MaritalStatus ?? string.Empty
                : ToCoreMaritalStatus(dto.MaritalStatus);
            supporter.EducationLevel = dto.EducationLevel is null
                ? existing?.EducationLevel ?? string.Empty
                : ToCoreEducationLevel(dto.EducationLevel);
            supporter.PoliticalStatus = dto.PoliticalStatus is null
                ? existing?.PoliticalStatus ?? string.Empty
                : ToCorePoliticalStatus(dto.PoliticalStatus);
            // 健康状况的派生放到下方疾病/残疾字段算完之后（与共同生活成员同表同规则）。
            supporter.EmploymentStatus = dto.EmploymentStatus is null
                ? existing?.EmploymentStatus ?? string.Empty
                : ToCoreEmploymentStatus(dto.EmploymentStatus);

            supporter.HomeProvince = dto.HomeProvince ?? existing?.HomeProvince ?? string.Empty;
            supporter.HomeCity = dto.HomeCity ?? existing?.HomeCity ?? string.Empty;
            supporter.HomeDistrict = dto.HomeDistrict ?? existing?.HomeDistrict ?? string.Empty;
            supporter.HomeTown = dto.HomeTown ?? existing?.HomeTown ?? string.Empty;
            supporter.HomeVillage = dto.HomeVillage ?? existing?.HomeVillage ?? string.Empty;
            supporter.HukouProvince = dto.HukouProvince ?? existing?.HukouProvince ?? string.Empty;
            supporter.HukouCity = dto.HukouCity ?? existing?.HukouCity ?? string.Empty;
            supporter.HukouDistrict = dto.HukouDistrict ?? existing?.HukouDistrict ?? string.Empty;
            supporter.HukouTown = dto.HukouTown ?? existing?.HukouTown ?? string.Empty;

            // HomeAddress 新字段优先；旧客户端只传 Address 时回退。null=未传（保持旧值），
            // 空字符串=用户显式清空。
            var homeAddress = dto.HomeAddress ?? dto.Address;
            supporter.HomeAddress = homeAddress is null
                ? existing?.HomeAddress ?? string.Empty
                : homeAddress.Trim();

            if (!string.IsNullOrWhiteSpace(dto.PersonType))
            {
                supporter.PersonType = dto.PersonType.Trim();
            }
            else if (existing is not null)
            {
                supporter.PersonType = existing.PersonType;
            }

            if (!string.IsNullOrWhiteSpace(dto.Phone))
            {
                supporter.Phone = dto.Phone.Trim();
            }
            else if (existing is not null)
            {
                supporter.Phone = existing.Phone;
            }

            supporter.MonthlyIncomeCapacity = dto.MonthlyIncomeCapacity
                ?? existing?.MonthlyIncomeCapacity
                ?? 0m;

            // 疾病/残疾列：与 Step1/Step2 成员同口径。
            var (previousCategory, previousSecondary) = NormalizeDiseaseFields(
                existingHealth?.DiseaseCategory,
                existingHealth?.DiseaseName,
                existingHealth?.SecondaryDisease);
            var diseaseCategory = dto.DiseaseCategory is null
                ? previousCategory
                : dto.DiseaseCategory.Trim();
            var secondaryDisease = dto.SecondaryDiseaseName is null
                ? previousSecondary
                : dto.SecondaryDiseaseName.Trim();
            var diseaseCode = dto.DiseaseCode ?? existingHealth?.DiseaseCode ?? string.Empty;
            var isSevereDisease = dto.IsSevereDisease ?? existingHealth?.IsSevereDisease ?? false;
            var medicalSelfPaid = dto.MedicalSelfPaid12m ?? existingHealth?.MedicalSelfPaid12m;

            var disabilityType = dto.DisabilityType is null
                ? existingHealth?.DisabilityType ?? string.Empty
                : ToCoreDisabilityType(dto.DisabilityType);
            var disabilityLevel = dto.DisabilityLevel is null
                ? existingHealth?.DisabilityLevel ?? string.Empty
                : ToCoreDisabilityLevel(dto.DisabilityLevel);
            var disabilityCertificateNo = dto.DisabilityCertificateNo
                ?? existingHealth?.DisabilityCertificateNo
                ?? string.Empty;

            // 身体状况派生（写侧·赡养行，与成员同表同规则）：一级疾病=diseaseCategory、
            // 年龄取自赡养人身份证；dto.HealthStatus 为 null 时沿用旧值作“当前值”
            // （历史非标准值仍由派生守卫原样保留）。
            supporter.HealthStatus = ToCoreHealthStatus(HealthStatusDeriver.Derive(
                diseaseCategory,
                disabilityType,
                disabilityLevel,
                IdCardValidator.ExtractAgeBasic(idCard),
                isSevereDisease,
                dto.HealthStatus ?? existing?.HealthStatus ?? string.Empty));

            // 户籍文本列：SUPPORTER 表没有 hukou_address 明细字段，按四级名称拼接；
            // 本次未传户籍（旧客户端）时沿用旧文本，避免清空历史地址。
            var hukouAddress = ComposeRegionAddress(
                [supporter.HukouProvince, supporter.HukouCity, supporter.HukouDistrict, supporter.HukouTown],
                null);
            if (hukouAddress.Length == 0)
            {
                hukouAddress = existingHealth?.HukouAddress ?? string.Empty;
            }

            healthUpdates.Add(new SupporterHealthUpdate(
                diseaseCode,
                diseaseCategory,
                diseaseCategory,
                secondaryDisease,
                isSevereDisease,
                medicalSelfPaid,
                disabilityType,
                disabilityLevel,
                disabilityCertificateNo,
                // is_disabled / is_severe_disability 与成员创建路径同口径：
                // 一、二级任意类型 + 三级智力/精神均计重残（IsSevereForAssistance 单点）。
                disabilityType.Length > 0,
                ClassificationConstants.DisabilityLevel.IsSevereForAssistance(
                    disabilityLevel, disabilityType),
                hukouAddress));

            // 年费最后赋值：避免 ObservableObject 的月费/月数/人数联动覆盖本次公式结果。
            supporter.CalcFamilySize = multiplier;
            supporter.AnnualSupportFee = CalculateAnnualSupportFee(monthly, months, multiplier);
            list.Add(supporter);
        }

        var saveResult = await supporters.SaveAsync(applicationId, list, ct);
        if (saveResult.IsFailure)
        {
            return Result.Failure(saveResult.ErrorCode!, saveResult.Message!);
        }

        return await SaveSupporterHealthAsync(applicationId, list, healthUpdates, ct);
    }

    /// <summary>
    /// 补齐 SupporterService 未覆盖的疾病/残疾/户籍文本列。savedSupporters 与 updates 一一对应，
    /// 只更新本次写库成功（Id 已回填）的行；空集合直接跳过。
    /// </summary>
    private async Task<Result> SaveSupporterHealthAsync(
        long applicationId,
        IReadOnlyList<Supporter> savedSupporters,
        IReadOnlyList<SupporterHealthUpdate> updates,
        CancellationToken ct)
    {
        var ids = new List<long>(savedSupporters.Count);
        var diseaseCodes = new List<string>(savedSupporters.Count);
        var diseaseCategories = new List<string>(savedSupporters.Count);
        var diseaseNames = new List<string>(savedSupporters.Count);
        var secondaryDiseases = new List<string>(savedSupporters.Count);
        var severeDiseases = new List<bool>(savedSupporters.Count);
        var medicalSelfPaids = new List<decimal?>(savedSupporters.Count);
        var disabilityTypes = new List<string>(savedSupporters.Count);
        var disabilityLevels = new List<string>(savedSupporters.Count);
        var disabilityCertificateNos = new List<string>(savedSupporters.Count);
        var disabledFlags = new List<bool>(savedSupporters.Count);
        var severeDisabilityFlags = new List<bool>(savedSupporters.Count);
        var hukouAddresses = new List<string>(savedSupporters.Count);

        for (var i = 0; i < savedSupporters.Count && i < updates.Count; i++)
        {
            var id = savedSupporters[i].Id;
            if (id <= 0)
            {
                continue;
            }

            var update = updates[i];
            ids.Add(id);
            diseaseCodes.Add(update.DiseaseCode);
            diseaseCategories.Add(update.DiseaseCategory);
            diseaseNames.Add(update.DiseaseName);
            secondaryDiseases.Add(update.SecondaryDisease);
            severeDiseases.Add(update.IsSevereDisease);
            medicalSelfPaids.Add(update.MedicalSelfPaid12m);
            disabilityTypes.Add(update.DisabilityType);
            disabilityLevels.Add(update.DisabilityLevel);
            disabilityCertificateNos.Add(update.DisabilityCertificateNo);
            disabledFlags.Add(update.IsDisabled);
            severeDisabilityFlags.Add(update.IsSevereDisability);
            hukouAddresses.Add(update.HukouAddress);
        }

        if (ids.Count == 0)
        {
            return Result.Success();
        }

        const string sql = @"UPDATE nc_biz_family_members m SET
                disease_code = v.disease_code,
                disease_category = v.disease_category,
                disease_name = v.disease_name,
                secondary_disease = v.secondary_disease,
                is_severe_disease = v.is_severe_disease,
                medical_self_paid_12m = v.medical_self_paid_12m,
                disability_type = v.disability_type,
                disability_level = v.disability_level,
                disability_certificate_no = v.disability_certificate_no,
                is_disabled = v.is_disabled,
                is_severe_disability = v.is_severe_disability,
                hukou_address = v.hukou_address,
                updated_at = NOW()
            FROM (
                SELECT * FROM unnest(
                    $1::bigint[], $2::text[], $3::text[], $4::text[], $5::text[], $6::boolean[],
                    $7::numeric[], $8::text[], $9::text[], $10::text[], $11::boolean[], $12::boolean[],
                    $13::text[]
                ) AS t(id, disease_code, disease_category, disease_name, secondary_disease,
                       is_severe_disease, medical_self_paid_12m, disability_type, disability_level,
                       disability_certificate_no, is_disabled, is_severe_disability, hukou_address)
            ) v
            WHERE m.id = v.id AND m.application_id = $14";

        var result = await database.ExecuteNonQueryAsync(
            sql,
            ct,
            ids,
            diseaseCodes,
            diseaseCategories,
            diseaseNames,
            secondaryDiseases,
            severeDiseases,
            medicalSelfPaids,
            disabilityTypes,
            disabilityLevels,
            disabilityCertificateNos,
            disabledFlags,
            severeDisabilityFlags,
            hukouAddresses,
            applicationId);

        return result.IsFailure
            ? Result.Failure(result.ErrorCode!, result.Message!)
            : Result.Success();
    }

    /// <summary>nc_biz_family_members 中 SupporterService 未映射的疾病/残疾/户籍文本列（读旧值用）。</summary>
    private sealed class SupporterHealthRow
    {
        public long Id { get; set; }
        public string? DiseaseCode { get; set; }
        public string? DiseaseCategory { get; set; }
        public string? DiseaseName { get; set; }
        public string? SecondaryDisease { get; set; }
        public bool IsSevereDisease { get; set; }
        public decimal? MedicalSelfPaid12m { get; set; }
        public string? DisabilityType { get; set; }
        public string? DisabilityLevel { get; set; }
        public string? DisabilityCertificateNo { get; set; }
        public bool IsDisabled { get; set; }
        public bool IsSevereDisability { get; set; }
        public string? HukouAddress { get; set; }
    }

    /// <summary>单个赡养行待补齐的健康/残疾列值（与 Supporter 列表同序）。</summary>
    private sealed record SupporterHealthUpdate(
        string DiseaseCode,
        string DiseaseCategory,
        string DiseaseName,
        string SecondaryDisease,
        bool IsSevereDisease,
        decimal? MedicalSelfPaid12m,
        string DisabilityType,
        string DisabilityLevel,
        string DisabilityCertificateNo,
        bool IsDisabled,
        bool IsSevereDisability,
        string HukouAddress);

    private async Task<Result> SaveSurveyAsync(
        long applicationId,
        ApplicationFormSurveyDto dto,
        CancellationToken ct,
        DateTime? lockedSurveyDate = null)
    {
        var existingResult = await householdSurveys.GetByApplicationIdAsync(applicationId, ct);
        if (existingResult.IsFailure)
        {
            return Result.Failure(existingResult.ErrorCode!, existingResult.Message!);
        }

        var surveyDate = ParseDate(dto.SurveyDate);
        var hasContent = surveyDate is not null
            || !string.IsNullOrWhiteSpace(dto.SurveyorName)
            || !string.IsNullOrWhiteSpace(dto.SurveyorOrganization)
            || !string.IsNullOrWhiteSpace(dto.ApplicationReason)
            || !string.IsNullOrWhiteSpace(dto.ApplicationReasonDetail)
            || !string.IsNullOrWhiteSpace(dto.SurveyNotes)
            || !string.IsNullOrWhiteSpace(dto.RespondentName)
            || !string.IsNullOrWhiteSpace(dto.RespondentRelation)
            || !string.IsNullOrWhiteSpace(dto.SurveyConclusion);

        // 空调查块不落库：避免把 0001-01-01 写成调查日期，影响批次锚点。
        if (!hasContent)
        {
            return Result.Success();
        }

        // 补全模式：调查日期锁定为纳入时间（桌面 IsSurveyDateLocked 同语义）。
        // 放在 hasContent 之后——纯「日期被覆写」不会凭空造出一条调查记录，
        // 只有本来就要落库的调查块才强制改日期（服务端强制，前端 disabled 只是提示）。
        if (lockedSurveyDate is { } lockedDay)
        {
            surveyDate = lockedDay;
        }

        var existing = existingResult.Value;
        var survey = new HouseholdSurvey
        {
            ApplicationId = applicationId,
            SurveyDate = surveyDate ?? DateTime.Today,
            SurveyorName = dto.SurveyorName ?? string.Empty,
            SurveyorOrganization = dto.SurveyorOrganization ?? string.Empty,
            ApplicationReason = dto.ApplicationReason ?? string.Empty,
            ApplicationReasonDetail = dto.ApplicationReasonDetail ?? string.Empty,
            SurveyNotes = dto.SurveyNotes ?? string.Empty,
            RespondentName = string.IsNullOrWhiteSpace(dto.RespondentName)
                ? existing?.RespondentName ?? string.Empty
                : dto.RespondentName.Trim(),
            RespondentRelation = string.IsNullOrWhiteSpace(dto.RespondentRelation)
                ? existing?.RespondentRelation ?? string.Empty
                : dto.RespondentRelation.Trim(),
            SurveyConclusion = string.IsNullOrWhiteSpace(dto.SurveyConclusion)
                ? string.IsNullOrWhiteSpace(existing?.SurveyConclusion)
                    ? "属实"
                    : existing!.SurveyConclusion
                : dto.SurveyConclusion.Trim()
        };

        var saveResult = await householdSurveys.SaveAsync(applicationId, survey, ct);
        return saveResult.IsFailure
            ? Result.Failure(saveResult.ErrorCode!, saveResult.Message!)
            : Result.Success();
    }

    // ───────────────────────────── 主表字段映射 ─────────────────────────────

    private static void ApplyBasic(ApplicationEntity application, ApplicationFormBasicDto basic)
    {
        application.ApplicantName = (basic.ApplicantName ?? string.Empty).Trim();
        application.ApplicantIdCard = (basic.ApplicantIdCard ?? string.Empty).Trim();
        application.ApplicantPhone = basic.Phone ?? string.Empty;
        application.Gender = NormalizeGender(basic.Gender);
        application.Ethnicity = ToCoreEthnicity(basic.Ethnicity);
        application.HukouType = basic.HukouType ?? string.Empty;
        application.HukouAddress = ComposeHukouAddress(basic);

        // AddressInfo 不落库，但分类判定的户主快照会读取，故仍在内存中填好。
        application.HukouAddressInfo = new AddressInfo
        {
            Province = basic.HukouProvince ?? string.Empty,
            City = basic.HukouCity ?? string.Empty,
            District = basic.HukouDistrict ?? string.Empty,
            Town = basic.HukouTown ?? string.Empty,
            Community = basic.HukouVillage ?? string.Empty,
            Detail = basic.HukouDetailAddress ?? string.Empty
        };

        application.Province = basic.Province ?? string.Empty;
        application.City = basic.City ?? string.Empty;
        application.District = basic.District ?? string.Empty;
        application.Town = basic.Town ?? string.Empty;
        application.Community = basic.Village ?? string.Empty;
        application.Village = basic.Village ?? string.Empty;
        application.Address = basic.Address ?? string.Empty;

        application.ResidentialAddressInfo = new AddressInfo
        {
            Province = application.Province,
            City = application.City,
            District = application.District,
            Town = application.Town,
            Community = application.Community,
            Detail = application.Address
        };

        application.BankName = basic.BankName ?? string.Empty;
        application.BankAccount = basic.BankAccount ?? string.Empty;
        application.DisabilityCardNo = basic.DisabilityCardNo ?? string.Empty;
        application.ApplicationReason = basic.ApplicationReason ?? string.Empty;
        application.ApplicationReasonDetail = basic.ApplicationReasonDetail ?? string.Empty;

        // Step1 扩展字段（户主本人）。成员块若同时携带户主行，ApplyHeadMemberToApplication
        // 会在其后覆盖健康/疾病/残疾三项，保证两处编辑口径一致。
        application.EducationLevel = ToCoreEducationLevel(basic.EducationLevel);
        application.MaritalStatus = ToCoreMaritalStatus(basic.MaritalStatus);
        application.PoliticalStatus = ToCorePoliticalStatus(basic.PoliticalStatus);
        // 身体状况派生（写侧）：一级疾病=diseaseCategory、残疾类型/等级=中文表单值，
        // 年龄取自身份证（解析失败视为未满 60），派生后再归一为 Core key。
        application.HealthStatus = ToCoreHealthStatus(HealthStatusDeriver.Derive(
            basic.DiseaseCategory,
            basic.DisabilityType,
            basic.DisabilityLevel,
            IdCardValidator.ExtractAgeBasic(application.ApplicantIdCard),
            basic.IsSevereDisease,
            basic.HealthStatus));
        // 疾病口径（与 Core ClassificationService 的主表快照一致）：
        // disease_name = 一级分类 DiseaseCategory，secondary_disease_name = 二级疾病。
        // DiseaseName 仍兼容旧前端（只传 diseaseName 表示二级疾病）。
        application.DiseaseCode = basic.DiseaseCode ?? string.Empty;
        application.DiseaseName = basic.DiseaseCategory ?? string.Empty;
        application.SecondaryDiseaseName = FirstNonEmpty(basic.SecondaryDiseaseName, basic.DiseaseName);
        application.IsSevereDisease = basic.IsSevereDisease;
        application.DisabilityType = ToCoreDisabilityType(basic.DisabilityType);
        application.DisabilityLevel = ToCoreDisabilityLevel(basic.DisabilityLevel);
        application.MedicalSelfPaid12m = basic.MedicalSelfPaid12m;

        // basic.Remark 在主表没有对应列（ApplicationColumns.Full 已对 pg_dump 校验），
        // 契约保留字段以兼容前端模型，但服务端不持久化。
    }

    /// <summary>
    /// 户主成员行不参与成员表全删全插，其健康/残疾/疾病信息以主表为权威列。
    /// 前端 Step1 不含这些字段，Step2 户主卡编辑，保存时回写主表，分类判定与
    /// UpsertHouseholdHeadFromApplicationAsync 才能取到。
    /// </summary>
    private static void ApplyHeadMemberToApplication(
        ApplicationEntity application,
        IEnumerable<ApplicationFormMemberDto> members)
    {
        var list = members as IReadOnlyCollection<ApplicationFormMemberDto> ?? members.ToList();
        if (list.Count == 0)
        {
            return;
        }

        var applicantIdCard = (application.ApplicantIdCard ?? string.Empty).Trim();
        var head = list.FirstOrDefault(m => m.IsApplicant)
                   ?? list.FirstOrDefault(m => m.IsHouseholdHead)
                   ?? list.FirstOrDefault(m => string.Equals(
                       MemberCategoryHelper.Normalize(m.MemberCategory, m.IsApplicant, m.Relation),
                       MemberCategoryConstants.HOUSEHOLD_HEAD,
                       StringComparison.OrdinalIgnoreCase))
                   ?? list.FirstOrDefault(m => applicantIdCard.Length > 0
                       && string.Equals((m.IdCard ?? string.Empty).Trim(), applicantIdCard,
                           StringComparison.OrdinalIgnoreCase));

        if (head is null)
        {
            return;
        }

        // 健康状况派生放到疾病/残疾/重病三项回写之后：派生输入取主表最终值
        // （Step1 权威、户主卡补空），当前值仍取户主卡原值（历史非标准值原样保留）。
        application.DisabilityType = ToCoreDisabilityType(head.DisabilityType);
        application.DisabilityLevel = ToCoreDisabilityLevel(head.DisabilityLevel);
        // 户主卡疾病与 Step1 同源：一级→disease_name，二级→secondary_disease_name。
        // Step1 是权威：只有主表为空时才用户主卡补空，避免户主行旧值覆盖 Step1 新值。
        if (string.IsNullOrWhiteSpace(application.DiseaseName)
            && !string.IsNullOrWhiteSpace(head.DiseaseCategory))
        {
            application.DiseaseName = head.DiseaseCategory.Trim();
        }
        var headSecondary = FirstNonEmpty(head.SecondaryDiseaseName, head.DiseaseName);
        if (string.IsNullOrWhiteSpace(application.SecondaryDiseaseName) && headSecondary.Length > 0)
        {
            application.SecondaryDiseaseName = headSecondary;
        }
        if (string.IsNullOrWhiteSpace(application.DiseaseCode)
            && !string.IsNullOrWhiteSpace(head.DiseaseCode))
        {
            application.DiseaseCode = head.DiseaseCode.Trim();
        }
        if (string.IsNullOrWhiteSpace(application.DiseaseName)
            && string.IsNullOrWhiteSpace(application.SecondaryDiseaseName)
            && string.IsNullOrWhiteSpace(application.DiseaseCode))
        {
            application.IsSevereDisease = head.IsSevereDisease;
        }

        // 身体状况派生（写侧·户主卡）：输入用主表最终的疾病/残疾/重病值，
        // 年龄按户主身份证（缺失时回落申请人身份证），当前值=户主卡传来的健康状况。
        application.HealthStatus = ToCoreHealthStatus(HealthStatusDeriver.Derive(
            application.DiseaseName,
            application.DisabilityType,
            application.DisabilityLevel,
            IdCardValidator.ExtractAgeBasic(
                FirstNonEmpty(head.IdCard, application.ApplicantIdCard)),
            application.IsSevereDisease,
            head.HealthStatus));

        // Step2 户主卡与 Step1 共用同一人：户主卡有值的新增字段回写主表，
        // 避免“只在成员卡修改”时因户主行不参与全删全插而丢失。
        if (!string.IsNullOrWhiteSpace(head.EducationLevel))
        {
            application.EducationLevel = head.EducationLevel.Trim();
        }
        if (!string.IsNullOrWhiteSpace(head.MaritalStatus))
        {
            application.MaritalStatus = head.MaritalStatus.Trim();
        }
        if (!string.IsNullOrWhiteSpace(head.PoliticalStatus))
        {
            application.PoliticalStatus = head.PoliticalStatus.Trim();
        }
        if (head.MedicalSelfPaid12m is { } medicalSelfPaid)
        {
            application.MedicalSelfPaid12m = medicalSelfPaid;
        }
    }

    private static void ApplyEconomy(
        ApplicationEntity application,
        ApplicationFormEconomyDto? economy,
        int familySize,
        decimal alimonyAnnual,
        IncomeTotals? totals)
    {
        application.FamilySize = familySize;
        // 赡养年值只认 supporters 派生值（旧版口径），前端 economy.AlimonyIncome 一律忽略。
        application.AlimonyIncome = alimonyAnnual;

        if (economy is null || totals is null)
        {
            return;
        }

        application.WorkIncomeTotal = economy.WorkIncome ?? 0m;
        application.BusinessIncomeTotal = economy.BusinessIncome ?? 0m;
        application.PropertyIncomeTotal = economy.PropertyIncome ?? 0m;
        application.TransferIncomeTotal = economy.TransferIncome ?? 0m;
        application.OtherIncomeTotal = economy.OtherIncome ?? 0m;
        application.LandIncomeTotal = economy.LandIncome ?? 0m;
        application.SubsidyTotal = economy.SubsidyTotal ?? 0m;
        application.RigidExpenditure = economy.RigidExpenditure ?? 0m;

        application.FamilyLandArea = economy.FamilyLandArea ?? 0m;
        application.SelfFarmedLandArea = economy.SelfFarmedLandArea ?? 0m;
        application.SubleasedLandArea = economy.SubleasedLandArea ?? 0m;
        application.ContractedLandArea = economy.ContractedLandArea ?? 0m;

        application.TotalAnnualIncome = totals.TotalAnnualIncome;
        application.TotalFamilyIncome = totals.TotalFamilyIncome;
        application.PerCapitaAnnualIncome = totals.PerCapitaAnnualIncome;
        application.PerCapitaIncome = totals.PerCapitaIncome;
    }

    private IncomeTotals CalculateIncome(
        ApplicationFormEconomyDto? economy,
        int familySize,
        decimal alimonyAnnual)
    {
        if (economy is null)
        {
            return new IncomeTotals(0m, 0m, 0m, 0m);
        }

        var totalAnnual = incomeCalculation.CalculateAnnualFamilyIncome(
            economy.WorkIncome ?? 0m,
            economy.BusinessIncome ?? 0m,
            economy.PropertyIncome ?? 0m,
            economy.TransferIncome ?? 0m,
            economy.OtherIncome ?? 0m,
            alimonyAnnual,
            economy.LandIncome ?? 0m,
            economy.SubsidyTotal ?? 0m,
            economy.RigidExpenditure ?? 0m);

        return new IncomeTotals(
            totalAnnual,
            incomeCalculation.MonthlyFromAnnual(totalAnnual),
            incomeCalculation.CalculatePerCapitaAnnual(totalAnnual, familySize),
            incomeCalculation.PerCapitaMonthly(totalAnnual, familySize));
    }

    /// <summary>
    /// 明细口径覆盖主表汇总：工资/经营/财产/转移/其他/补贴/刚性支出取明细求和，
    /// 土地年值改为从土地确权归户表按旧版口径现算（不再采信前端 economy.LandIncome），
    /// 赡养费仍取本次保存的主表派生值，最后按 Core 公式重算年/月/人均。
    /// 未携带 economicDetails 时整块跳过（保留原值）；携带但明细为空时只保留土地口径，
    /// 其余分项沿用主表现值，避免把历史手填汇总清零。
    /// </summary>
    private async Task<Result> ApplyEconomicDetailsTotalsAsync(
        ApplicationEntity application,
        ApplicationFormEconomicDetailsDto? details,
        int familySize,
        IReadOnlyList<ApplicationFormMemberDto>? requestMembers,
        long? applicationId,
        CancellationToken ct)
    {
        if (details is null)
        {
            return Result.Success();
        }

        // 土地确权组：旧客户端未携带（null）时沿用库内已保存的组，避免把土地收入误清为 0；
        // 携带时（含空数组）以本次请求为准。
        List<LandConfirmationGroup>? landGroups = details.LandConfirmationGroups;
        if (landGroups is null && applicationId is > 0)
        {
            var existingResult = await economicDetails.LoadAllAsync(applicationId.Value, ct);
            if (existingResult.IsFailure)
            {
                return Result.Failure(existingResult.ErrorCode!, existingResult.Message!);
            }

            landGroups = existingResult.Value.LandConfirmationGroups ?? [];
        }
        landGroups ??= [];

        // 家庭姓名集：户主 + 共同生活成员（排除赡养行），与旧版 CalculateLandConfirmationArea 同口径。
        var familyNamesResult = await ResolveLandFamilyNamesAsync(
            application, requestMembers, applicationId, ct);
        if (familyNamesResult.IsFailure)
        {
            return Result.Failure(familyNamesResult.ErrorCode!, familyNamesResult.Message!);
        }

        var hasDetailRows = HasAnyEconomicDetail(details);

        decimal workIncome;
        decimal businessIncome;
        decimal propertyIncome;
        decimal transferIncome;
        decimal otherIncome;
        decimal subsidyIncome;
        decimal rigidExpenditure;

        if (hasDetailRows)
        {
            workIncome = incomeCalculation.CalculateLaborIncome(details.LaborIncomes ?? []);
            businessIncome = incomeCalculation.CalculateBusinessNetIncome(details.BusinessIncomes ?? []);
            propertyIncome = (details.PropertyIncomes ?? []).Sum(x => x.Amount);
            // 月收入体系：计入收入 = 月发放额，不乘发放次数；TotalAmount 仅作旧数据兜底。
            transferIncome = (details.TransferIncomes ?? [])
                .Sum(x => x.MonthlyAmount ?? x.TotalAmount);
            otherIncome = (details.OtherIncomes ?? []).Sum(x => x.Amount);
            subsidyIncome = incomeCalculation.CalculateSubsidyIncome(details.Subsidies ?? []);
            rigidExpenditure = incomeCalculation.CalculateRigidExpenditure(
                details.RigidExpenditures ?? []);
        }
        else
        {
            // 没有其他明细行：沿用 ApplyEconomy 刚写入的分项，只替换土地口径。
            workIncome = application.WorkIncomeTotal;
            businessIncome = application.BusinessIncomeTotal;
            propertyIncome = application.PropertyIncomeTotal;
            transferIncome = application.TransferIncomeTotal;
            otherIncome = application.OtherIncomeTotal;
            subsidyIncome = application.SubsidyTotal;
            rigidExpenditure = application.RigidExpenditure;
        }

        var land = CalculateLandConfirmationTotals(landGroups, familyNamesResult.Value);

        var totalAnnual = incomeCalculation.CalculateAnnualFamilyIncome(
            workIncome,
            businessIncome,
            propertyIncome,
            transferIncome,
            otherIncome,
            application.AlimonyIncome,
            land.Income,
            subsidyIncome,
            rigidExpenditure);

        application.WorkIncomeTotal = workIncome;
        application.BusinessIncomeTotal = businessIncome;
        application.PropertyIncomeTotal = propertyIncome;
        application.TransferIncomeTotal = transferIncome;
        application.OtherIncomeTotal = otherIncome;
        application.SubsidyTotal = subsidyIncome;
        application.RigidExpenditure = rigidExpenditure;

        // 土地年值/面积与旧版 Step3 汇总同源：份额折算后的家庭口径。
        application.LandIncomeTotal = land.Income;
        application.FamilyLandArea = land.FamilyArea;
        application.SelfFarmedLandArea = land.SelfFarmedArea;
        application.SubleasedLandArea = land.SubleasedArea;
        application.ContractedLandArea = land.ContractedArea;

        application.TotalAnnualIncome = totalAnnual;
        application.TotalFamilyIncome = incomeCalculation.MonthlyFromAnnual(totalAnnual);
        application.PerCapitaAnnualIncome = incomeCalculation.CalculatePerCapitaAnnual(totalAnnual, familySize);
        application.PerCapitaIncome = incomeCalculation.PerCapitaMonthly(totalAnnual, familySize);

        return Result.Success();
    }

    /// <summary>
    /// 家庭姓名集：主表申请人 + 共同生活成员；本次请求带 members 时优先用请求，否则读库。
    /// 赡养/抚养/扶养人不属于本户共同生活成员，不参与土地份额折算。
    /// </summary>
    private async Task<Result<HashSet<string>>> ResolveLandFamilyNamesAsync(
        ApplicationEntity application,
        IReadOnlyList<ApplicationFormMemberDto>? requestMembers,
        long? applicationId,
        CancellationToken ct)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        AddName(application.ApplicantName);

        if (requestMembers is { Count: > 0 })
        {
            foreach (var member in requestMembers)
            {
                var category = MemberCategoryHelper.Normalize(
                    member.MemberCategory, member.IsApplicant, member.Relation);
                if (string.Equals(category, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AddName(member.Name);
            }

            return Result.Success(names);
        }

        if (applicationId is > 0)
        {
            var storedMembers = await familyMembers.GetByApplicationIdAsync(applicationId.Value, ct);
            if (storedMembers.IsFailure)
            {
                return Result.Failure<HashSet<string>>(
                    storedMembers.ErrorCode!, storedMembers.Message!);
            }

            foreach (var member in storedMembers.Value ?? [])
            {
                if (IsSupportMember(member))
                {
                    continue;
                }

                AddName(member.Name);
            }
        }

        return Result.Success(names);

        void AddName(string? value)
        {
            var trimmed = (value ?? string.Empty).Trim();
            if (trimmed.Length > 0)
            {
                names.Add(trimmed);
            }
        }
    }

    /// <summary>
    /// 土地确权汇总（旧版 CalculateLandConfirmationArea 的等价实现）：
    /// 组内份额走 <see cref="LandShareCalculator.ComputeEffectiveShares"/>（死亡继承份额转移），
    /// 家庭占比 = 本户有效份额 ÷ 全组有效份额；土地收入 = Σ 组内土地价值 × 家庭占比，
    /// 逐组舍入到分后求和，最终再舍入到分。没有组时全部为 0。
    /// </summary>
    private static LandConfirmationTotals CalculateLandConfirmationTotals(
        IReadOnlyCollection<LandConfirmationGroup> groups,
        IReadOnlySet<string> familyNames)
    {
        decimal totalArea = 0m;
        decimal totalShares = 0m;
        decimal familyArea;
        decimal familyShares = 0m;
        decimal selfFarmedArea = 0m;
        decimal subleasedArea = 0m;
        decimal contractedArea = 0m;
        decimal familyIncome = 0m;

        foreach (var group in groups)
        {
            var groupArea = (decimal)group.TotalArea;
            var groupShares = (decimal)group.TotalShares;
            totalArea += groupArea;
            totalShares += groupShares;

            var effectiveShares = LandShareCalculator.ComputeEffectiveShares(group);
            decimal groupFamilyShares = 0m;
            foreach (var (name, shares) in effectiveShares)
            {
                if (familyNames.Contains(name))
                {
                    familyShares += shares;
                    groupFamilyShares += shares;
                }
            }

            var familyRatio = groupShares > 0 ? groupFamilyShares / groupShares : 0m;

            decimal groupIncome = 0m;
            foreach (var record in group.Records)
            {
                groupIncome += record.LandValue;
                // 归一后再 switch：历史写法有 4 种（含 Rust 侧标准显示「自行耕种」14 行），
                // 原样比对会静默落到分支外、该行面积不计入任何一桶。
                switch (DictionaryConstants.LandUsage.Normalize(record.LandUsage))
                {
                    case DictionaryConstants.LandUsage.SELF_FARM:
                        selfFarmedArea += record.LandArea;
                        break;
                    case DictionaryConstants.LandUsage.SUBLEASE:
                        subleasedArea += record.LandArea;
                        break;
                    case DictionaryConstants.LandUsage.CONTRACT:
                        contractedArea += record.LandArea;
                        break;
                }
            }

            familyIncome += Math.Round(groupIncome * familyRatio, 2);
        }

        familyArea = totalShares > 0
            ? Math.Round(totalArea / totalShares * familyShares, 2)
            : 0m;

        var familyRatioAll = totalShares > 0 ? familyShares / totalShares : 0m;

        return new LandConfirmationTotals(
            Math.Round(familyIncome, 2),
            familyArea,
            Math.Round(selfFarmedArea * familyRatioAll, 2),
            Math.Round(subleasedArea * familyRatioAll, 2),
            Math.Round(contractedArea * familyRatioAll, 2));
    }

    private static bool HasAnyEconomicDetail(ApplicationFormEconomicDetailsDto details)
        => (details.LaborIncomes?.Count ?? 0) > 0
           || (details.BusinessIncomes?.Count ?? 0) > 0
           || (details.PropertyIncomes?.Count ?? 0) > 0
           || (details.TransferIncomes?.Count ?? 0) > 0
           || (details.OtherIncomes?.Count ?? 0) > 0
           || (details.Subsidies?.Count ?? 0) > 0
           || (details.BreedingIncomes?.Count ?? 0) > 0
           || (details.RigidExpenditures?.Count ?? 0) > 0
           || (details.FamilyProperties?.Count ?? 0) > 0
           || (details.Vehicles?.Count ?? 0) > 0
           || (details.Machineries?.Count ?? 0) > 0
           || (details.FinancialAssets?.Count ?? 0) > 0
           || (details.LandRegistrations?.Count ?? 0) > 0
           || (details.LandConfirmationGroups?.Count ?? 0) > 0;

    // ───────────────────────────── 成员/赡养人映射 ─────────────────────────────

    /// <summary>
    /// 成员回填。疾病口径：成员表 disease_name 存一级分类、secondary_disease 存二级疾病
    /// （见 FamilyMemberService.UpsertHouseholdHeadFromApplicationAsync 的主表→成员同步）；
    /// 旧数据只有 disease_category/disease_name 时按旧语义兜底，避免历史值丢失。
    /// 成员表没有 hukou_village 列，户籍村/社区不单独回填。
    /// </summary>
    private static ApplicationFormMemberDto ToMemberDto(
        FamilyMember member,
        ApplicationFormBasicDto? basic)
    {
        // 新数据：disease_category 与 disease_name 同为一级、secondary_disease 为二级；
        // 旧数据：disease_category=一级、disease_name=二级、secondary_disease 为空。
        // 两者都按“一级→DiseaseCategory、二级→DiseaseName/SecondaryDiseaseName”归一，不反向。
        var (category, secondary) = NormalizeDiseaseFields(
            member.DiseaseCategory, member.DiseaseName, member.SecondaryDisease);

        return new(
            member.Id,
            member.Name ?? string.Empty,
            member.IdCard ?? string.Empty,
            ToFormRelationship(member.RelationshipToHead),
            member.Gender ?? string.Empty,
            FormatDate(member.BirthDate),
            member.Age,
            ToFormEthnicity(member.Ethnicity),
            member.Phone ?? string.Empty,
            member.HukouType ?? string.Empty,
            // 身体状况（读侧）：与写侧同规则派生；一级疾病取 NormalizeDiseaseFields 归一后的
            // category，年龄按身份证解析（与 ToMemberCreateRequest 写侧同源）。
            HealthStatusDeriver.Derive(
                category,
                member.DisabilityType,
                member.DisabilityLevel,
                IdCardValidator.ExtractAgeBasic(member.IdCard ?? string.Empty),
                member.IsSevereDisease,
                ToFormHealthStatus(member.HealthStatus)),
            ToFormEmploymentStatus(member.EmploymentStatus),
            member.WorkUnit ?? string.Empty,
            ToFormIncomeSource(member.MainIncomeSource),
            member.AnnualIncome,
            member.MonthlyIncomeCapacity,
            member.IsHouseholdHead,
            member.IsApplicant,
            member.MemberCategory ?? string.Empty,
            member.IsDisabled,
            ToFormDisabilityType(member.DisabilityType),
            ToFormDisabilityLevel(member.DisabilityLevel),
            secondary,
            member.IsSevereDisease,
            member.IsLaborExempt,
            ToFormEducationLevel(member.EducationLevel),
            ToFormMaritalStatus(member.MaritalStatus),
            ToFormPoliticalStatus(member.PoliticalStatus),
            member.HukouAddress ?? string.Empty,
            member.HomeAddress ?? string.Empty,
            category,
            member.MedicalSelfPaid12m,
            member.DisabilityCertificateNo ?? string.Empty,
            member.PersonType ?? string.Empty,
            member.IsSingleRescue,
            member.SelfCareAbility ?? string.Empty,
            member.DiseaseCode ?? string.Empty,
            secondary,
            member.HomeProvince ?? string.Empty,
            member.HomeCity ?? string.Empty,
            member.HomeDistrict ?? string.Empty,
            member.HomeTown ?? string.Empty,
            member.HomeVillage ?? string.Empty,
            // 共同生活成员的户籍分级在保存时按申请人户籍写入；主表有值时以成员列为准，
            // 空值回落到申请人户籍，避免户主行同步后显示空白。
            FirstNonEmpty(member.HukouProvince, basic?.HukouProvince),
            FirstNonEmpty(member.HukouCity, basic?.HukouCity),
            FirstNonEmpty(member.HukouDistrict, basic?.HukouDistrict),
            FirstNonEmpty(member.HukouTown, basic?.HukouTown));
    }

    /// <summary>
    /// 赡养人回填。年费 = 月费 × 月数 × 计赡养费人口（familySize 参数，独立于申请表家庭人口）；
    /// 旧数据年费 &gt; 0、月费 = 0（且仍有赡养能力）时按旧版回退月费 = 年费 / 12、月数 = 12，
    /// 避免打开卡片就显示 0 导致保存后赡养收入被清零。
    /// 字段来源是 nc_biz_family_members 的 Support 行（FamilyMember 读取含疾病/残疾全列）。
    /// </summary>
    private static ApplicationFormSupporterDto ToSupporterDto(FamilyMember member, int familySize)
    {
        var monthly = member.MonthlySupportFee;
        var months = member.SupportMonths is > 0 ? member.SupportMonths.Value : 12;

        if (member.IsSupportAbility && monthly <= 0 && member.AnnualSupportFee > 0)
        {
            monthly = Math.Round(member.AnnualSupportFee / 12m, 2);
            months = 12;
        }

        var (diseaseCategory, secondaryDisease) = NormalizeDiseaseFields(
            member.DiseaseCategory, member.DiseaseName, member.SecondaryDisease);

        return new ApplicationFormSupporterDto(
            member.Id,
            member.Name ?? string.Empty,
            member.IdCard ?? string.Empty,
            ToFormRelationship(member.RelationshipToHead),
            member.Gender ?? string.Empty,
            member.Age,
            member.AnnualSupportFee,
            monthly,
            member.IsSupportAbility,
            member.PersonType ?? string.Empty,
            member.MonthlyIncomeCapacity,
            months,
            familySize > 0 ? familySize : 1,
            member.Phone ?? string.Empty,
            // Address 是旧字段，语义=家庭详细地址，保持与 HomeAddress 同步。
            member.HomeAddress ?? string.Empty,
            ToFormEthnicity(member.Ethnicity),
            ToFormMaritalStatus(member.MaritalStatus),
            ToFormEducationLevel(member.EducationLevel),
            ToFormPoliticalStatus(member.PoliticalStatus),
            member.HukouType ?? string.Empty,
            // 身体状况（读侧）：赡养行与成员同表同规则派生。
            HealthStatusDeriver.Derive(
                diseaseCategory,
                member.DisabilityType,
                member.DisabilityLevel,
                IdCardValidator.ExtractAgeBasic(member.IdCard ?? string.Empty),
                member.IsSevereDisease,
                ToFormHealthStatus(member.HealthStatus)),
            ToFormEmploymentStatus(member.EmploymentStatus),
            member.WorkUnit ?? string.Empty,
            ToFormIncomeSource(member.MainIncomeSource),
            member.HukouProvince ?? string.Empty,
            member.HukouCity ?? string.Empty,
            member.HukouDistrict ?? string.Empty,
            member.HukouTown ?? string.Empty,
            member.HomeProvince ?? string.Empty,
            member.HomeCity ?? string.Empty,
            member.HomeDistrict ?? string.Empty,
            member.HomeTown ?? string.Empty,
            member.HomeVillage ?? string.Empty,
            member.HomeAddress ?? string.Empty,
            member.DiseaseCode ?? string.Empty,
            diseaseCategory,
            secondaryDisease,
            member.IsSevereDisease,
            member.MedicalSelfPaid12m,
            ToFormDisabilityType(member.DisabilityType),
            ToFormDisabilityLevel(member.DisabilityLevel),
            member.DisabilityCertificateNo ?? string.Empty,
            member.FamilySize is > 0 ? member.FamilySize : 1);
    }

    /// <summary>
    /// 兜底映射：FamilyMember 中找不到同 Id 的赡养行时（正常不应发生，两表同源），
    /// 仅返回 Supporter 实体已有的基础字段，避免整单 GET 失败。
    /// </summary>
    private static ApplicationFormSupporterDto ToSupporterFallbackDto(Supporter supporter, int familySize)
    {
        var monthly = supporter.MonthlySupportFee;
        var months = supporter.SupportMonths > 0 ? supporter.SupportMonths : 12;

        if (supporter.IsSupportAbility && monthly <= 0 && supporter.AnnualSupportFee > 0)
        {
            monthly = Math.Round(supporter.AnnualSupportFee / 12m, 2);
            months = 12;
        }

        return new ApplicationFormSupporterDto(
            supporter.Id,
            supporter.Name ?? string.Empty,
            supporter.IdCard ?? string.Empty,
            ToFormRelationship(supporter.Relationship),
            supporter.Gender ?? string.Empty,
            supporter.Age,
            supporter.AnnualSupportFee,
            monthly,
            supporter.IsSupportAbility,
            supporter.PersonType ?? string.Empty,
            supporter.MonthlyIncomeCapacity,
            months,
            familySize > 0 ? familySize : 1,
            supporter.Phone ?? string.Empty,
            supporter.HomeAddress ?? string.Empty,
            ToFormEthnicity(supporter.Ethnicity),
            ToFormMaritalStatus(supporter.MaritalStatus),
            ToFormEducationLevel(supporter.EducationLevel),
            ToFormPoliticalStatus(supporter.PoliticalStatus),
            supporter.HukouType ?? string.Empty,
            // 兜底映射无疾病/残疾列可用（Supporter 实体没有这些字段），无法按规则派生，
            // 保持原值直出——正常路径走 ToSupporterDto（FamilyMember 行），必然已派生。
            ToFormHealthStatus(supporter.HealthStatus),
            ToFormEmploymentStatus(supporter.EmploymentStatus),
            supporter.WorkUnit ?? string.Empty,
            ToFormIncomeSource(supporter.MainIncomeSource),
            supporter.HukouProvince ?? string.Empty,
            supporter.HukouCity ?? string.Empty,
            supporter.HukouDistrict ?? string.Empty,
            supporter.HukouTown ?? string.Empty,
            supporter.HomeProvince ?? string.Empty,
            supporter.HomeCity ?? string.Empty,
            supporter.HomeDistrict ?? string.Empty,
            supporter.HomeTown ?? string.Empty,
            supporter.HomeVillage ?? string.Empty,
            supporter.HomeAddress ?? string.Empty,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            supporter.SupporterFamilySize > 0 ? supporter.SupporterFamilySize : 1);
    }

    private static FamilyMemberCreateRequest ToMemberCreateRequest(
        long applicationId,
        ApplicationFormMemberDto member,
        ApplicationFormBasicDto? basic)
    {
        var disabilityType = ToCoreDisabilityType(member.DisabilityType);
        var disabilityLevel = ToCoreDisabilityLevel(member.DisabilityLevel);
        // 残疾标记按类型/等级派生后覆盖写入（与 FamilyMember.UpdateHealthStatus 同口径）：
        // is_disabled = 残疾类型非空；is_severe_disability = 一、二级任意类型 + 三级智力/精神。
        var isDisabled = disabilityType.Length > 0;
        var isSevereDisability = ClassificationConstants.DisabilityLevel.IsSevereForAssistance(
            disabilityLevel, disabilityType);
        // 身体状况派生（写侧·共同生活成员）：一级疾病 = diseaseCategory，年龄取自身份证。
        var healthStatus = ToCoreHealthStatus(HealthStatusDeriver.Derive(
            member.DiseaseCategory,
            disabilityType,
            disabilityLevel,
            IdCardValidator.ExtractAgeBasic(member.IdCard),
            member.IsSevereDisease,
            member.HealthStatus));

        var createRequest = new FamilyMemberCreateRequest
        {
            ApplicationId = applicationId,
            Name = (member.Name ?? string.Empty).Trim(),
            IdCard = (member.IdCard ?? string.Empty).Trim(),
            Relation = ToCoreRelationship(member.Relation),
            Gender = NormalizeGender(member.Gender),
            Age = member.Age,
            BirthDate = ParseDate(member.BirthDate),
            Ethnicity = ToCoreEthnicity(member.Ethnicity),
            Phone = member.Phone ?? string.Empty,
            HukouType = member.HukouType ?? string.Empty,
            HealthStatus = healthStatus,
            // is_severe_disability 列（CreateRequest 字段历史命名为 HasSevereIllness）
            HasSevereIllness = isSevereDisability,
            HasDisability = isDisabled,
            DisabilityType = disabilityType,
            DisabilityLevel = disabilityLevel,
            // 成员表 disease_name=一级分类（DiseaseCategory），secondary_disease=二级疾病；
            // DiseaseName 字段继续承载二级，兼容旧前端（旧前端只传 diseaseName）。
            DiseaseName = member.DiseaseCategory ?? string.Empty,
            SecondaryDiseaseName = FirstNonEmpty(member.SecondaryDiseaseName, member.DiseaseName),
            DiseaseCode = member.DiseaseCode ?? string.Empty,
            IsSevereDisease = member.IsSevereDisease,
            IsLaborExempt = member.IsLaborExempt,
            EducationLevel = ToCoreEducationLevel(member.EducationLevel),
            MaritalStatus = ToCoreMaritalStatus(member.MaritalStatus),
            PoliticalStatus = ToCorePoliticalStatus(member.PoliticalStatus),
            DiseaseCategory = member.DiseaseCategory ?? string.Empty,
            MedicalSelfPaid12m = member.MedicalSelfPaid12m,
            DisabilityCertificateNo = member.DisabilityCertificateNo ?? string.Empty,
            PersonType = member.PersonType ?? string.Empty,
            HomeProvince = member.HomeProvince ?? string.Empty,
            HomeCity = member.HomeCity ?? string.Empty,
            HomeDistrict = member.HomeDistrict ?? string.Empty,
            HomeTown = member.HomeTown ?? string.Empty,
            HomeVillage = member.HomeVillage ?? string.Empty,
            HomeAddress = member.HomeAddress ?? string.Empty,
            IsHouseholdHead = false,
            MemberCategory = MemberCategoryConstants.SHARED_LIVING,
            EmploymentStatus = ToCoreEmploymentStatus(member.EmploymentStatus),
            WorkUnit = member.WorkUnit ?? string.Empty,
            MainIncomeSource = ToCoreIncomeSource(member.MainIncomeSource),
            AnnualIncome = member.AnnualIncome ?? 0m,
            MonthlyIncomeCapacity = member.MonthlyIncomeCapacity ?? 0m,
            IsSupportAbility = true
        };

        // 成员户籍分级：优先成员自己的级联值，缺失时按旧版沿用申请人户籍（共同生活成员口径）。
        var memberHukouAddress = (member.HukouAddress ?? string.Empty).Trim();
        createRequest.HukouProvince = FirstNonEmpty(member.HukouProvince, basic?.HukouProvince);
        createRequest.HukouCity = FirstNonEmpty(member.HukouCity, basic?.HukouCity);
        createRequest.HukouDistrict = FirstNonEmpty(member.HukouDistrict, basic?.HukouDistrict);
        createRequest.HukouTown = FirstNonEmpty(member.HukouTown, basic?.HukouTown);
        // 成员表无 hukou_village 列，village 只在完整地址文本里体现。
        var hukouDetail = memberHukouAddress.Length > 0
            ? memberHukouAddress
            : (basic?.HukouDetailAddress ?? string.Empty).Trim();
        createRequest.HukouAddress = ComposeRegionAddress(
            new[]
            {
                createRequest.HukouProvince, createRequest.HukouCity,
                createRequest.HukouDistrict, createRequest.HukouTown
            },
            hukouDetail);

        return createRequest;
    }

    /// <summary>
    /// 表单未建模的成员列从旧行沿用，避免全删全插导致数据静默丢失。
    /// 表单已建模的列（姓名/身份证/健康/残疾/疾病/就业/收入等）仍以本次请求为准。
    /// </summary>
    private static void PreserveUnmodeledMemberFields(
        FamilyMemberCreateRequest request,
        FamilyMember? existing)
    {
        if (existing is null)
        {
            return;
        }

        // 表单已建模的扩展字段只在本次为空时回填旧值；有值则以请求为准。
        if (string.IsNullOrWhiteSpace(request.MaritalStatus))
        {
            request.MaritalStatus = existing.MaritalStatus;
        }
        if (string.IsNullOrWhiteSpace(request.EducationLevel))
        {
            request.EducationLevel = existing.EducationLevel;
        }
        if (string.IsNullOrWhiteSpace(request.PoliticalStatus))
        {
            request.PoliticalStatus = existing.PoliticalStatus;
        }
        if (string.IsNullOrWhiteSpace(request.DiseaseCategory))
        {
            request.DiseaseCategory = existing.DiseaseCategory;
        }
        if (string.IsNullOrWhiteSpace(request.DisabilityCertificateNo))
        {
            request.DisabilityCertificateNo = existing.DisabilityCertificateNo;
        }
        if (string.IsNullOrWhiteSpace(request.PersonType))
        {
            request.PersonType = existing.PersonType;
        }
        request.MedicalSelfPaid12m ??= existing.MedicalSelfPaid12m;

        // 表单已建模的列：本次为空才沿用旧值，有值以请求为准（否则新增的疾病二级/编码会被旧值覆盖）。
        if (string.IsNullOrWhiteSpace(request.SecondaryDiseaseName))
        {
            request.SecondaryDiseaseName = existing.SecondaryDisease;
        }
        if (string.IsNullOrWhiteSpace(request.DiseaseCode))
        {
            request.DiseaseCode = existing.DiseaseCode;
        }

        // 表单未建模的列仍原样沿用，避免全删全插静默丢失。
        request.WorkCapacity = existing.WorkCapacity;
        request.FamilySize = existing.FamilySize;
        request.AnnualSupportFee = existing.AnnualSupportFee;
        request.MonthlySupportFee = existing.MonthlySupportFee;
        request.SupportMonths = existing.SupportMonths;
        request.IsSupportAbility = existing.IsSupportAbility;

        if (string.IsNullOrWhiteSpace(request.HukouProvince))
        {
            request.HukouProvince = existing.HukouProvince;
        }
        if (string.IsNullOrWhiteSpace(request.HukouCity))
        {
            request.HukouCity = existing.HukouCity;
        }
        if (string.IsNullOrWhiteSpace(request.HukouDistrict))
        {
            request.HukouDistrict = existing.HukouDistrict;
        }
        if (string.IsNullOrWhiteSpace(request.HukouTown))
        {
            request.HukouTown = existing.HukouTown;
        }
        if (string.IsNullOrWhiteSpace(request.HukouAddress))
        {
            request.HukouAddress = existing.HukouAddress;
        }

        // 现住址已建模：逐级按“本次为空则沿用旧值”，否则新增的级联选择会被旧值覆盖。
        if (string.IsNullOrWhiteSpace(request.HomeProvince))
        {
            request.HomeProvince = existing.HomeProvince;
        }
        if (string.IsNullOrWhiteSpace(request.HomeCity))
        {
            request.HomeCity = existing.HomeCity;
        }
        if (string.IsNullOrWhiteSpace(request.HomeDistrict))
        {
            request.HomeDistrict = existing.HomeDistrict;
        }
        if (string.IsNullOrWhiteSpace(request.HomeTown))
        {
            request.HomeTown = existing.HomeTown;
        }
        if (string.IsNullOrWhiteSpace(request.HomeVillage))
        {
            request.HomeVillage = existing.HomeVillage;
        }
        if (string.IsNullOrWhiteSpace(request.HomeAddress))
        {
            request.HomeAddress = existing.HomeAddress;
        }

        if (request.BirthDate is null && existing.BirthDate.Year >= 1900)
        {
            request.BirthDate = existing.BirthDate;
        }
        request.Age ??= existing.Age;
        if (string.IsNullOrWhiteSpace(request.Ethnicity))
        {
            request.Ethnicity = existing.Ethnicity;
        }
        if (string.IsNullOrWhiteSpace(request.Phone))
        {
            request.Phone = existing.Phone;
        }
        if (string.IsNullOrWhiteSpace(request.HukouType))
        {
            request.HukouType = existing.HukouType;
        }
    }

    // ───────────────────────────── DTO 映射 ─────────────────────────────

    /// <summary>
    /// 基本信息回填。地址分级在主表并非全量文本列：
    /// 户籍只有 hukou_address + hukou_*_id，现住有 province/city/district/town/community + *_id。
    /// 先按 ID 取名称，再按 nc_regions_* 名称从合并地址里拆分补齐；拆不出就整段留在详细地址。
    /// </summary>
    private async Task<ApplicationFormBasicDto> ToBasicDtoAsync(
        ApplicationEntity app,
        CancellationToken ct)
    {
        var hukou = await ResolveStoredAddressAsync(
            app.HukouCityId,
            app.HukouCountyId,
            app.HukouTownId,
            app.HukouVillageId,
            string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
            app.HukouAddress,
            ct);

        var home = await ResolveStoredAddressAsync(
            app.CityId,
            app.CountyId,
            app.TownId,
            app.VillageId,
            app.Province,
            app.City,
            app.District,
            app.Town,
            FirstNonEmpty(app.Community, app.Village),
            app.Address,
            ct);

        // 历史导入库建档只落了居住地址文本，户籍没有 hukou_*_id / hukou_address，
        // 补全模式下户籍会整段空白且省份只读无法选择。这里仅在户籍完全为空时
        // 按「户籍=居住」回填展示；用户保存后会经 ResolveRegionIdsAsync 落成正式户籍 ID。
        var hukouEmpty = string.IsNullOrWhiteSpace(hukou.Province)
            && string.IsNullOrWhiteSpace(hukou.City)
            && string.IsNullOrWhiteSpace(hukou.District)
            && string.IsNullOrWhiteSpace(hukou.Town)
            && string.IsNullOrWhiteSpace(hukou.Village)
            && string.IsNullOrWhiteSpace(app.HukouAddress)
            && app.HukouCityId is null
            && app.HukouCountyId is null
            && app.HukouTownId is null
            && app.HukouVillageId is null;

        if (hukouEmpty
            && string.Equals(app.SourceType, "ImportedArchive", StringComparison.OrdinalIgnoreCase))
        {
            hukou = new ResolvedFormAddress(
                home.Province, home.City, home.District, home.Town, home.Village, home.Detail);
        }

        // disease_name=一级分类、secondary_disease_name=二级疾病（与 Core 主表快照一致）。
        var diseaseCategory = app.DiseaseName ?? string.Empty;
        var secondaryDisease = app.SecondaryDiseaseName ?? string.Empty;

        return new ApplicationFormBasicDto(
            app.HukouType ?? string.Empty,
            app.ApplicantName ?? string.Empty,
            app.ApplicantIdCard ?? string.Empty,
            NormalizeGender(app.Gender),
            ToFormEthnicity(app.Ethnicity),
            app.ApplicantPhone ?? string.Empty,
            hukou.Province,
            hukou.City,
            hukou.District,
            hukou.Town,
            hukou.Village,
            hukou.Detail,
            home.Province,
            home.City,
            home.District,
            home.Town,
            home.Village,
            home.Detail,
            app.BankName ?? string.Empty,
            app.BankAccount ?? string.Empty,
            app.DisabilityCardNo ?? string.Empty,
            app.ApplicationReason ?? string.Empty,
            app.ApplicationReasonDetail ?? string.Empty,
            string.Empty,
            ToFormEducationLevel(app.EducationLevel),
            ToFormMaritalStatus(app.MaritalStatus),
            ToFormPoliticalStatus(app.PoliticalStatus),
            // 身体状况（读侧）：Core 值转表单值后按共享规则派生，输出仍是表单值。
            // 一级疾病取 disease_name（见上方注释），残疾类型/等级可能是 Core key 或历史中文值。
            HealthStatusDeriver.Derive(
                diseaseCategory,
                app.DisabilityType,
                app.DisabilityLevel,
                IdCardValidator.ExtractAgeBasic(app.ApplicantIdCard ?? string.Empty),
                app.IsSevereDisease,
                ToFormHealthStatus(app.HealthStatus)),
            secondaryDisease,
            ToFormDisabilityType(app.DisabilityType),
            ToFormDisabilityLevel(app.DisabilityLevel),
            app.MedicalSelfPaid12m,
            app.DiseaseCode ?? string.Empty,
            diseaseCategory,
            secondaryDisease,
            app.IsSevereDisease);
    }

    private static ApplicationFormEconomyDto ToEconomyDto(ApplicationEntity app)
        => new(
            app.WorkIncomeTotal,
            app.BusinessIncomeTotal,
            app.PropertyIncomeTotal,
            app.TransferIncomeTotal,
            app.OtherIncomeTotal,
            app.AlimonyIncome,
            app.LandIncomeTotal,
            app.SubsidyTotal,
            app.RigidExpenditure,
            app.FamilyLandArea,
            app.SelfFarmedLandArea,
            app.SubleasedLandArea,
            app.ContractedLandArea,
            app.TotalAnnualIncome,
            app.TotalFamilyIncome,
            app.PerCapitaAnnualIncome,
            app.PerCapitaIncome);

    private static ApplicationFormSurveyDto ToSurveyDto(
        ApplicationEntity application,
        HouseholdSurvey? survey)
    {
        if (survey is null)
        {
            return new ApplicationFormSurveyDto(
                string.Empty, string.Empty, string.Empty,
                // 调查表尚未建立时，主表 application_reason* 是唯一存量来源：
                // 回显到 Step4 才能让保存链路把同一份理由写回，打印/月报不丢。
                DictValueMapper.ToCoreApplicationReason(application.ApplicationReason),
                application.ApplicationReasonDetail ?? string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty);
        }

        var reason = DictValueMapper.ToCoreApplicationReason(survey.ApplicationReason);
        var detail = survey.ApplicationReasonDetail ?? string.Empty;
        if (reason.Length == 0)
        {
            reason = DictValueMapper.ToCoreApplicationReason(application.ApplicationReason);
        }
        if (detail.Length == 0)
        {
            detail = application.ApplicationReasonDetail ?? string.Empty;
        }

        return new ApplicationFormSurveyDto(
            FormatDate(survey.SurveyDate),
            survey.SurveyorName ?? string.Empty,
            survey.SurveyorOrganization ?? string.Empty,
            // 历史/导入数据可能存中文（"因病"），下拉 value 是 key；统一归一化后再回显。
            reason,
            detail,
            survey.SurveyNotes ?? string.Empty,
            survey.RespondentName ?? string.Empty,
            survey.RespondentRelation ?? string.Empty,
            survey.SurveyConclusion ?? string.Empty);
    }

    private static ApplicationFormEconomicDetailsDto ToEconomicDetailsDto(EconomicDetailData data)
        => new(
            data.LaborIncomes,
            data.BusinessIncomes,
            data.PropertyIncomes,
            data.TransferIncomes,
            data.OtherIncomes,
            data.Subsidies,
            data.BreedingIncomes,
            data.RigidExpenditures,
            data.FamilyProperties,
            data.Vehicles,
            data.Machineries,
            data.FinancialAssets,
            data.LandRegistrations,
            // 无数据时返回空数组，前端可直接 map/编辑，不出现 null。
            data.LandConfirmationGroups ?? []);

    /// <summary>
    /// Step5 分类判定回填：主表只存结论与金额；渐退期从 nc_biz_grace_periods 读，
    /// 能力鉴定从 nc_biz_capability_assessments 读。无记录/查询失败时对应字段留空，
    /// 前端统一显示“—”，不伪造数据。
    /// </summary>
    private async Task<ApplicationFormClassificationDto> ToClassificationDtoAsync(
        ApplicationEntity app,
        CancellationToken ct)
    {
        var classificationResult = app.ClassificationResult ?? string.Empty;

        GracePeriodRecord? grace = null;
        var graceResult = await gracePeriods.GetActiveAsync(app.Id, ct);
        if (graceResult.IsFailure)
        {
            logger.Warn(
                $"低收入表单读取渐退期失败（回填留空）: ApplicationId={app.Id}, " +
                $"{graceResult.ErrorCode} {graceResult.Message}");
        }
        else
        {
            grace = graceResult.Value;
        }

        CapabilityAssessment? assessment = null;
        var assessmentResult = await capabilityAssessments.GetByApplicationIdAsync(app.Id, ct);
        if (assessmentResult.IsFailure)
        {
            logger.Warn(
                $"低收入表单读取能力鉴定失败（回填留空）: ApplicationId={app.Id}, " +
                $"{assessmentResult.ErrorCode} {assessmentResult.Message}");
        }
        else
        {
            assessment = assessmentResult.Value;
        }

        return new ApplicationFormClassificationDto(
            classificationResult,
            ClassificationConstants.ConvertFromCode(classificationResult),
            app.IsEligible,
            // 主表无 ineligible_reason / determination_basis 列；这两个值只在 classify 响应中返回。
            string.Empty,
            string.Empty,
            app.HouseholdMonthlyGuaranteeAmount,
            app.ClassifiedSubsidyAmount,
            app.CaregiverSubsidyAmount,
            app.TotalGuaranteeAmount,
            grace is not null,
            grace?.GracePeriodMonths,
            FormatDate(grace?.EndDate),
            // 主表只存分类施保类型/金额，人数与每人标准无列可存 → 留空（classify 响应有值）。
            ClassifiedSubsidyTypes: string.IsNullOrWhiteSpace(app.ClassifiedSubsidyType)
                ? null
                : app.ClassifiedSubsidyType,
            ClassifiedSubsidyCount: null,
            ClassifiedSubsidyPerPersonAmount: null,
            DeterminationDetails: [],
            NeedsSingleRescueDraft: false,
            SingleRescueMembers: [],
            GracePeriodStartDate: FormatDate(grace?.StartDate),
            OriginalGuaranteeAmount: grace?.OriginalGuaranteeAmount,
            GracePeriodStatusText: BuildGracePeriodStatusText(grace),
            GraceGrantAmount: grace?.GraceGrantAmount,
            CapabilityEating: ToCapabilityFlag(assessment?.Eating),
            CapabilityDressing: ToCapabilityFlag(assessment?.Dressing),
            CapabilityGettingInOutOfBed: ToCapabilityFlag(assessment?.GettingInOutOfBed),
            CapabilityUsingToilet: ToCapabilityFlag(assessment?.UsingToilet),
            CapabilityIndoorWalking: ToCapabilityFlag(assessment?.IndoorWalking),
            CapabilityBathing: ToCapabilityFlag(assessment?.Bathing),
            CapabilityCompletedItems: assessment?.CompletedItems,
            CapabilitySelfCareLevel: assessment?.SelfCareLevel,
            DestituteSupportType: string.IsNullOrWhiteSpace(app.DestituteSupportType)
                ? null
                : app.DestituteSupportType,
            SupportInstitutionId: app.SupportInstitutionId > 0 ? app.SupportInstitutionId : null,
            SupportInstitutionName: string.IsNullOrWhiteSpace(app.SupportInstitutionName)
                ? null
                : app.SupportInstitutionName);
    }

    /// <summary>旧版渐退状态口径：剩余 N 天（至 yyyy-MM-dd）/ 已结束（yyyy-MM-dd）/ 渐退期中。</summary>
    private static string BuildGracePeriodStatusText(GracePeriodRecord? grace)
    {
        if (grace is null)
        {
            return string.Empty;
        }

        if (grace.EndDate is not { } endDate)
        {
            return "渐退期中";
        }

        var today = DateTime.Today;
        if (grace.StartDate is { } startDate && today < startDate.Date)
        {
            return $"未开始（{startDate:yyyy-MM-dd} 起）";
        }

        var daysLeft = (endDate.Date - today).Days;
        return daysLeft >= 0
            ? $"剩余 {daysLeft} 天（至 {endDate:yyyy-MM-dd}）"
            : $"已结束（{endDate:yyyy-MM-dd}）";
    }

    /// <summary>能力鉴定列 0=不能完成、1=能完成；无记录时留空。</summary>
    private static bool? ToCapabilityFlag(int? value)
        => value is null ? null : value > 0;

    /// <summary>旧版集中供养判定：特困供养方式集中，或旧 support_mode=Centralized。</summary>
    private static bool IsCentralizedSupport(string? destituteSupportType)
        => string.Equals(
            destituteSupportType,
            ClassificationConstants.SupportMode.CENTRALIZED,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>供养方式归一：只接受集中/分散（含中文别名），其余视为无效。</summary>
    private static string NormalizeSupportMode(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (text.Equals(ClassificationConstants.SupportMode.CENTRALIZED, StringComparison.OrdinalIgnoreCase)
            || text is "集中供养" or "集中")
        {
            return ClassificationConstants.SupportMode.CENTRALIZED;
        }

        if (text.Equals(ClassificationConstants.SupportMode.SCATTERED, StringComparison.OrdinalIgnoreCase)
            || text is "分散供养" or "分散")
        {
            return ClassificationConstants.SupportMode.SCATTERED;
        }

        return string.Empty;
    }

    // ───────────────────────────── 小工具 ─────────────────────────────

    private sealed record IncomeTotals(
        decimal TotalAnnualIncome,
        decimal TotalFamilyIncome,
        decimal PerCapitaAnnualIncome,
        decimal PerCapitaIncome);

    /// <summary>土地确权汇总结果：Income/面积均为家庭份额折算后的年度口径。</summary>
    private sealed record LandConfirmationTotals(
        decimal Income,
        decimal FamilyArea,
        decimal SelfFarmedArea,
        decimal SubleasedArea,
        decimal ContractedArea);

    private static bool IsDraft(string? status)
        => string.Equals(status, ApplicationStatusCodes.DRAFT, StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, ApplicationStatusCodes.REMOTE_ASSISTANCE_DRAFT, StringComparison.OrdinalIgnoreCase);

    private static bool IsSupportMember(FamilyMember member)
        => string.Equals(
            MemberCategoryHelper.Normalize(
                member.MemberCategory, member.IsApplicant, member.RelationshipToHead),
            MemberCategoryConstants.SUPPORT,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>请求 DTO 口径的赡养行判定（与 <see cref="IsSupportMember"/> 同口径）。</summary>
    private static bool IsSupportMemberDto(ApplicationFormMemberDto member)
        => string.Equals(
            MemberCategoryHelper.Normalize(
                member.MemberCategory, member.IsApplicant, member.Relation),
            MemberCategoryConstants.SUPPORT,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 重病/重残判定：按健康状态【显示值】命中，兼容字典键与已中文化的存量值
    /// （与桌面 ApplicationFormViewModel.IsSevereHealthStatus 同口径）。
    /// </summary>
    private static bool IsSevereHealthStatus(string? healthStatus)
    {
        var display = DictDisplayHelper.GetHealthStatusDisplay(healthStatus);
        return display is HealthStatusConstants.SEVERE_DISEASE_DISPLAY
            or HealthStatusConstants.SEVERE_DISABILITY_DISPLAY
            or HealthStatusConstants.SEVERE_DISEASE_AND_DISABILITY_DISPLAY;
    }

    /// <summary>户口类型 key/中文 → 家庭情况说明用中文显示。</summary>
    private static string ToHukouTypeDisplay(string? value)
        => DictValueMapper.ToCoreHukouType(value) switch
        {
            ClassificationConstants.HukouType.URBAN => "城市户口",
            ClassificationConstants.HukouType.RURAL => "农村户口",
            _ => string.Empty
        };

    /// <summary>
    /// 赡养/抚养/扶养人按类型分组（人数 + 年给付），供家庭情况说明使用。
    /// 类型为空统一按「赡养」归并，避免生成两段同名说明。
    /// </summary>
    private static List<(string PersonType, int Count, decimal AnnualFee)> BuildSupporterGroups(
        IEnumerable<ApplicationFormSupporterDto>? supporterDtos)
    {
        if (supporterDtos is null)
        {
            return [];
        }

        return supporterDtos
            .Select(dto => new
            {
                PersonType = NormalizeSupporterType(dto.PersonType),
                AnnualFee = dto.AnnualSupportFee ?? 0m
            })
            .GroupBy(item => item.PersonType)
            .Select(group => (
                PersonType: group.Key,
                Count: group.Count(),
                AnnualFee: group.Sum(item => item.AnnualFee)))
            .ToList();
    }

    private static string NormalizeSupporterType(string? personType)
        => (personType ?? string.Empty).Trim() switch
        {
            "抚养" => "抚养",
            "扶养" => "扶养",
            _ => "赡养"
        };

    /// <summary>
    /// Step4 的申请理由/详情是 Web 端唯一编辑入口：保存时同步写回主表，
    /// 保证打印、档案、月报、近亲属备案读取的 application_reason* 与调查表一致。
    /// 两段都为空时保留主表原值（不因未进入 Step4 的普通保存静默清空）。
    /// </summary>
    private static void ApplySurveyReasonToApplication(
        ApplicationEntity application,
        ApplicationFormSurveyDto? survey)
    {
        if (survey is null)
        {
            return;
        }

        var reason = (survey.ApplicationReason ?? string.Empty).Trim();
        var detail = (survey.ApplicationReasonDetail ?? string.Empty).Trim();
        if (reason.Length == 0 && detail.Length == 0)
        {
            return;
        }

        if (reason.Length > 0)
        {
            application.ApplicationReason = DictValueMapper.ToCoreApplicationReason(reason);
        }

        application.ApplicationReasonDetail = detail;
    }

    /// <summary>去空格、去空值、去重后追加，供导入接口拼身份证/姓名清单。</summary>
    private static void AddDistinct(List<string> values, HashSet<string> seen, string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        if (seen.Add(trimmed))
        {
            values.Add(trimmed);
        }
    }

    /// <summary>
    /// 家庭人数：非赡养成员数（含户主）；若表单未携带户主行则 +1。
    /// 最低 1，避免主表 family_size=0 影响分类/人均口径。
    /// </summary>
    private static int ResolveFamilySize(IEnumerable<ApplicationFormMemberDto> members)
    {
        var list = members as IReadOnlyCollection<ApplicationFormMemberDto> ?? members.ToList();
        if (list.Count == 0)
        {
            return 1;
        }

        var sharedCount = 0;
        var hasHouseholdHead = false;
        foreach (var member in list)
        {
            var category = MemberCategoryHelper.Normalize(
                member.MemberCategory, member.IsApplicant, member.Relation);
            if (string.Equals(category, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            sharedCount++;
            if (member.IsHouseholdHead
                || member.IsApplicant
                || string.Equals(category, MemberCategoryConstants.HOUSEHOLD_HEAD, StringComparison.OrdinalIgnoreCase))
            {
                hasHouseholdHead = true;
            }
        }

        if (sharedCount == 0)
        {
            return 1;
        }

        return hasHouseholdHead ? sharedCount : sharedCount + 1;
    }

    /// <summary>
    /// 年赡养费口径复用 Core <see cref="Supporter"/> 的联动公式：
    /// 月费 × 月数 × 计赡养费人口（CalcFamilySize），结果舍入到分。
    /// internal：成员变更端点（ChangeManagementCommandService）新增赡养行时复用同一实现，
    /// 禁止在 Server 第二处重抄公式。
    /// </summary>
    internal static decimal CalculateAnnualSupportFee(decimal monthlySupportFee, int supportMonths, int familySize)
    {
        var months = supportMonths > 0 ? supportMonths : 12;
        var size = familySize > 0 ? familySize : 1;
        var supporter = new Supporter
        {
            MonthlySupportFee = monthlySupportFee,
            SupportMonths = months,
            SupporterFamilySize = size,
            CalcFamilySize = size
        };
        return supporter.AnnualSupportFee;
    }

    /// <summary>
    /// 月赡养费：以本次请求为准；旧客户端只传年费时按旧版回退 月费 = 年费 / 12。
    /// </summary>
    private static decimal ResolveMonthlySupportFee(ApplicationFormSupporterDto dto)
    {
        if (dto.MonthlySupportFee is { } monthly)
        {
            return monthly > 0 ? monthly : 0m;
        }

        if (dto.AnnualSupportFee is { } annual && annual > 0)
        {
            return Math.Round(annual / 12m, 2);
        }

        return 0m;
    }

    /// <summary>
    /// 赡养年收入 = Σ(有赡养能力者的年赡养费)，逐笔年费先舍入、再求和（legacy
    /// IncomeCalculationService.CalculateAlimonyAnnual 口径）。前端 economy.AlimonyIncome 不参与。
    /// </summary>
    private static decimal ResolveAlimonyAnnual(
        IEnumerable<ApplicationFormSupporterDto>? supporterDtos,
        int alimonyFamilySize)
    {
        if (supporterDtos is null)
        {
            return 0m;
        }

        var multiplier = alimonyFamilySize > 0 ? alimonyFamilySize : 1;
        decimal total = 0m;
        foreach (var dto in supporterDtos)
        {
            if (!dto.IsSupportAbility)
            {
                continue;
            }

            var months = dto.SupportMonths is > 0 ? dto.SupportMonths.Value : 12;
            total += CalculateAnnualSupportFee(ResolveMonthlySupportFee(dto), months, multiplier);
        }

        return total;
    }

    /// <summary>
    /// 计赡养费人口：配置/请求值（&gt;0）优先，否则回退申请表家庭人口（最低 1）。
    /// 独立于申请表 family_size：共同生活成员可能是赡养人无赡养义务的同辈亲属，不能直接按成员数相乘。
    /// </summary>
    private static int ResolveAlimonyFamilySize(int? configured, int applicationFamilySize)
    {
        if (configured is > 0)
        {
            return configured.Value;
        }

        return applicationFamilySize > 0 ? applicationFamilySize : 1;
    }

    /// <summary>
    /// 申请表家庭人口（含户主）：主表 family_size 已有值优先；否则按共同生活成员行现算，
    /// 无户主行时 +1（与前端 Step2「共同生活成员数 + 1」同口径）。
    /// </summary>
    private static int ResolveApplicationFamilySize(
        int storedFamilySize,
        IReadOnlyCollection<FamilyMember> members)
    {
        if (storedFamilySize > 0)
        {
            return storedFamilySize;
        }

        if (members.Count == 0)
        {
            return 1;
        }

        var hasHouseholdHead = members.Any(member =>
            member.IsHouseholdHead
            || member.IsApplicant
            || string.Equals(
                MemberCategoryHelper.Normalize(
                    member.MemberCategory, member.IsApplicant, member.RelationshipToHead),
                MemberCategoryConstants.HOUSEHOLD_HEAD,
                StringComparison.OrdinalIgnoreCase));

        return hasHouseholdHead ? members.Count : members.Count + 1;
    }

    private static string ComposeHukouAddress(ApplicationFormBasicDto basic)
        => ComposeRegionAddress(
            new[]
            {
                basic.HukouProvince, basic.HukouCity, basic.HukouDistrict,
                basic.HukouTown, basic.HukouVillage
            },
            basic.HukouDetailAddress);

    /// <summary>
    /// 五级名称 + 详细地址拼成完整地址；逐级去重，详细地址里已含的层级不再前置，
    /// 避免“林口县林口县…”这类重复。
    /// </summary>
    private static string ComposeRegionAddress(IEnumerable<string?> parts, string? detail)
    {
        var text = (detail ?? string.Empty).Trim();
        var prefix = string.Concat(
            parts
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!.Trim())
                .Where(x => !text.Contains(x, StringComparison.Ordinal)));

        return prefix + text;
    }

    // ───────────────────────── 地址解析（名称 ↔ ID / 文本拆分） ─────────────────────────

    private sealed record ResolvedFormAddress(
        string Province,
        string City,
        string District,
        string Town,
        string Village,
        string Detail);

    private sealed record ResolvedRegionIds(
        int? CityId,
        int? CountyId,
        int? TownId,
        int? VillageId);

    /// <summary>
    /// 保存：按五级名称解析主表 ID 列（nc_regions_* 主键）。
    /// 区划数据不可用或市级匹配不到时返回 null，调用方保留原 ID，避免一次查询失败清空历史值。
    /// </summary>
    private async Task<ResolvedRegionIds?> ResolveRegionIdsAsync(
        string? province,
        string? city,
        string? district,
        string? town,
        string? village,
        CancellationToken ct)
    {
        var cityName = (city ?? string.Empty).Trim();
        if (cityName.Length == 0)
        {
            return null;
        }

        var provincesResult = await regions.GetProvincesAsync(ct);
        var provinceEntity = provincesResult.Value?
            .FirstOrDefault(p => RegionNameEquals(p.ProvinceName, province));

        RegionCity? cityEntity;
        if (provinceEntity is not null)
        {
            var citiesResult = await regions.GetCitiesByProvinceIdAsync(provinceEntity.Id, ct);
            cityEntity = citiesResult.Value?
                .FirstOrDefault(c => RegionNameEquals(c.CityName, cityName));
        }
        else
        {
            // 历史数据可能只有市/县没有省：按市名做一次全国匹配。
            var cityResult = await regions.GetCityByNameAsync(cityName, ct);
            cityEntity = cityResult.HasValue && cityResult.Value is { } found ? found : null;
        }

        if (cityEntity is null)
        {
            return null;
        }

        int? countyId = null;
        int? townId = null;
        int? villageId = null;

        var districtName = (district ?? string.Empty).Trim();
        if (districtName.Length > 0)
        {
            var countiesResult = await regions.GetCountiesByCityIdAsync(cityEntity.Id, ct);
            var county = countiesResult.Value?
                .FirstOrDefault(c => RegionNameEquals(c.CountyName, districtName));

            if (county is not null)
            {
                countyId = county.Id;

                var townName = (town ?? string.Empty).Trim();
                if (townName.Length > 0)
                {
                    var townsResult = await regions.GetTownsByCountyIdAsync(county.Id, ct);
                    var townEntity = townsResult.Value?
                        .FirstOrDefault(t => RegionNameEquals(t.TownName, townName));

                    if (townEntity is not null)
                    {
                        townId = townEntity.Id;

                        var villageName = (village ?? string.Empty).Trim();
                        if (villageName.Length > 0)
                        {
                            var villagesResult = await regions.GetVillagesByTownIdAsync(townEntity.Id, ct);
                            villageId = villagesResult.Value?
                                .FirstOrDefault(v => RegionNameEquals(v.VillageName, villageName))?.Id;
                        }
                    }
                }
            }
        }

        return new ResolvedRegionIds(cityEntity.Id, countyId, townId, villageId);
    }

    /// <summary>
    /// 保存：Basic 的户籍/现住名称解析成主表 ID 列。
    /// nc_biz_applications 实际列：hukou_city_id/hukou_county_id/hukou_town_id/hukou_village_id、
    /// city_id/county_id/town_id/village_id（没有 hukou_province_id，也没有 home_* 列）。
    /// </summary>
    private async Task ApplyAddressIdsAsync(
        ApplicationEntity application,
        ApplicationFormBasicDto basic,
        CancellationToken ct)
    {
        var hukou = await ResolveRegionIdsAsync(
            basic.HukouProvince, basic.HukouCity, basic.HukouDistrict,
            basic.HukouTown, basic.HukouVillage, ct);

        if (hukou is not null)
        {
            application.HukouCityId = hukou.CityId;
            application.HukouCountyId = hukou.CountyId;
            application.HukouTownId = hukou.TownId;
            application.HukouVillageId = hukou.VillageId;
        }
        else if (!HasAnyRegionName(
                     basic.HukouProvince, basic.HukouCity, basic.HukouDistrict,
                     basic.HukouTown, basic.HukouVillage))
        {
            // 用户清空了户籍地址：同步清空 ID，避免回填出旧地址。
            application.HukouCityId = null;
            application.HukouCountyId = null;
            application.HukouTownId = null;
            application.HukouVillageId = null;
        }

        var home = await ResolveRegionIdsAsync(
            basic.Province, basic.City, basic.District, basic.Town, basic.Village, ct);

        if (home is not null)
        {
            application.CityId = home.CityId;
            application.CountyId = home.CountyId;
            application.TownId = home.TownId;
            application.VillageId = home.VillageId;
        }
        else if (!HasAnyRegionName(
                     basic.Province, basic.City, basic.District, basic.Town, basic.Village))
        {
            application.CityId = null;
            application.CountyId = null;
            application.TownId = null;
            application.VillageId = null;
        }
    }

    private static bool HasAnyRegionName(params string?[] values)
        => values.Any(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>
    /// 回填：把主表存量地址还原成五级名称 + 详细地址。
    /// 1) 有 ID 的先按 ID 取名称；2) 名称仍缺、地址文本非空时按 nc_regions_* 名称拆分；
    /// 3) 拆不出就把原文整段放进 Detail（不丢原始地址）。
    /// </summary>
    private async Task<ResolvedFormAddress> ResolveStoredAddressAsync(
        int? cityId,
        int? countyId,
        int? townId,
        int? villageId,
        string? provinceName,
        string? cityName,
        string? districtName,
        string? townName,
        string? villageName,
        string? fullAddress,
        CancellationToken ct)
    {
        var province = (provinceName ?? string.Empty).Trim();
        var city = (cityName ?? string.Empty).Trim();
        var district = (districtName ?? string.Empty).Trim();
        var town = (townName ?? string.Empty).Trim();
        var village = (villageName ?? string.Empty).Trim();
        var address = (fullAddress ?? string.Empty).Trim();

        if (cityId is { } cityIdValue)
        {
            var cityResult = await regions.GetCityByIdAsync(cityIdValue, ct);
            if (cityResult.HasValue && cityResult.Value is { } cityEntity)
            {
                if (city.Length == 0)
                {
                    city = (cityEntity.CityName ?? string.Empty).Trim();
                }
                if (province.Length == 0 && cityEntity.ProvinceId is { } provinceId)
                {
                    province = await GetProvinceNameAsync(provinceId, ct);
                }
            }
        }

        if (countyId is { } countyIdValue && district.Length == 0)
        {
            var countyResult = await regions.GetCountyByIdAsync(countyIdValue, ct);
            if (countyResult.HasValue && countyResult.Value is { } countyEntity)
            {
                district = (countyEntity.CountyName ?? string.Empty).Trim();
            }
        }

        if (townId is { } townIdValue && town.Length == 0)
        {
            var townResult = await regions.GetTownByIdAsync(townIdValue, ct);
            if (townResult.HasValue && townResult.Value is { } townEntity)
            {
                town = (townEntity.TownName ?? string.Empty).Trim();
            }
        }

        if (villageId is { } villageIdValue && village.Length == 0)
        {
            var villageResult = await regions.GetVillageByIdAsync(villageIdValue, ct);
            if (villageResult.HasValue && villageResult.Value is { } villageEntity)
            {
                village = (villageEntity.VillageName ?? string.Empty).Trim();
            }
        }

        var detail = address;
        if (address.Length > 0)
        {
            // 主表 hukou_address 是“五级 + 详细”的合并串，即使层级已由 ID 还原也要剥掉前缀，
            // 否则详细地址会重复带上省/市/县。拆不出（只剩门牌等）时保留原文。
            var parsed = await ParseAddressTextAsync(address, ct);
            if (parsed is not null)
            {
                province = province.Length > 0 ? province : parsed.Province;
                city = city.Length > 0 ? city : parsed.City;
                district = district.Length > 0 ? district : parsed.District;
                town = town.Length > 0 ? town : parsed.Town;
                village = village.Length > 0 ? village : parsed.Village;
                detail = parsed.Detail;
            }
        }

        return new ResolvedFormAddress(province, city, district, town, village, detail);
    }

    /// <summary>
    /// 按 nc_regions_* 名称从完整地址文本中逐级拆分（省→市→县→镇→村）。
    /// 省匹配不到时返回 null，调用方保留整段原文。剩余文本作为详细地址。
    /// </summary>
    private async Task<ResolvedFormAddress?> ParseAddressTextAsync(string text, CancellationToken ct)
    {
        var working = text.Trim();
        if (working.Length == 0)
        {
            return null;
        }

        var provincesResult = await regions.GetProvincesAsync(ct);
        var province = MatchRegionByName(provincesResult.Value, text, x => x.ProvinceName);
        if (province is null)
        {
            return null;
        }

        var citiesResult = await regions.GetCitiesByProvinceIdAsync(province.Id, ct);
        var city = MatchRegionByName(citiesResult.Value, text, x => x.CityName);
        if (city is null)
        {
            working = RemoveFirstOccurrence(working, province.ProvinceName);
            return new ResolvedFormAddress(
                province.ProvinceName.Trim(), string.Empty, string.Empty, string.Empty, string.Empty,
                NormalizeDetail(working, text));
        }

        var countiesResult = await regions.GetCountiesByCityIdAsync(city.Id, ct);
        var county = MatchRegionByName(countiesResult.Value, text, x => x.CountyName);

        RegionTown? townEntity = null;
        RegionVillage? villageEntity = null;
        if (county is not null)
        {
            var townsResult = await regions.GetTownsByCountyIdAsync(county.Id, ct);
            townEntity = MatchRegionByName(townsResult.Value, text, x => x.TownName);

            if (townEntity is not null)
            {
                var villagesResult = await regions.GetVillagesByTownIdAsync(townEntity.Id, ct);
                villageEntity = MatchRegionByName(villagesResult.Value, text, x => x.VillageName);
            }
        }

        foreach (var name in new[]
                 {
                     province.ProvinceName, city.CityName, county?.CountyName,
                     townEntity?.TownName, villageEntity?.VillageName
                 })
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                working = RemoveFirstOccurrence(working, name.Trim());
            }
        }

        return new ResolvedFormAddress(
            province.ProvinceName.Trim(),
            city.CityName.Trim(),
            (county?.CountyName ?? string.Empty).Trim(),
            (townEntity?.TownName ?? string.Empty).Trim(),
            (villageEntity?.VillageName ?? string.Empty).Trim(),
            NormalizeDetail(working, text));
    }

    /// <summary>名称匹配：优先取文本中出现的最长名称，避免“林口县/林口镇”互相误配。</summary>
    private static T? MatchRegionByName<T>(
        IEnumerable<T>? options,
        string text,
        Func<T, string?> nameSelector)
        where T : class
    {
        if (options is null || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        T? matched = null;
        var matchedLength = 0;
        foreach (var option in options)
        {
            var name = nameSelector(option)?.Trim();
            if (string.IsNullOrEmpty(name) || !text.Contains(name, StringComparison.Ordinal))
            {
                continue;
            }

            if (name.Length > matchedLength)
            {
                matched = option;
                matchedLength = name.Length;
            }
        }

        return matched;
    }

    private static string RemoveFirstOccurrence(string text, string part)
    {
        var index = text.IndexOf(part, StringComparison.Ordinal);
        return index < 0 ? text : text.Remove(index, part.Length);
    }

    /// <summary>剥离层级名称后剩余的详细地址；没剥离出任何内容时返回空串。</summary>
    private static string NormalizeDetail(string working, string original)
    {
        var detail = working.Trim(' ', '\t', ',', '，', '/', '\\', ';', '；', '-', '—', '、');
        return string.Equals(detail, original.Trim(), StringComparison.Ordinal) ? string.Empty : detail;
    }

    private async Task<string> GetProvinceNameAsync(int provinceId, CancellationToken ct)
    {
        var provincesResult = await regions.GetProvincesAsync(ct);
        return (provincesResult.Value?
            .FirstOrDefault(p => p.Id == provinceId)?.ProvinceName ?? string.Empty).Trim();
    }

    /// <summary>名称相等：先精确，再忽略行政区划后缀（兼容“林口”/“林口县”）。</summary>
    private static bool RegionNameEquals(string? left, string? right)
    {
        var a = (left ?? string.Empty).Trim();
        var b = (right ?? string.Empty).Trim();
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return true;
        }

        return string.Equals(NormalizeRegionName(a), NormalizeRegionName(b), StringComparison.Ordinal);
    }

    private static string NormalizeRegionName(string value)
        => value.Trim().TrimEnd('省', '市', '区', '县', '镇', '乡', '村');

    // ── 旧版字典 key ↔ 中文显示值（表单只显示中文，落库保留 key） ────────────────
    // 换算表唯一权威在 Core DictValueMapper；这里只做委托，禁止再写 switch 副本。
    private static string ToFormEducationLevel(string? value)
        => DictValueMapper.ToFormEducationLevel(value);

    private static string ToCoreEducationLevel(string? value)
        => DictValueMapper.ToCoreEducationLevel(value);

    private static string ToFormMaritalStatus(string? value)
        => DictValueMapper.ToFormMaritalStatus(value);

    private static string ToCoreMaritalStatus(string? value)
        => DictValueMapper.ToCoreMaritalStatus(value);

    private static string ToFormPoliticalStatus(string? value)
        => DictValueMapper.ToFormPoliticalStatus(value);

    private static string ToCorePoliticalStatus(string? value)
        => DictValueMapper.ToCorePoliticalStatus(value);

    private static string ToFormEthnicity(string? value) => DictValueMapper.ToFormEthnicity(value);

    private static string ToCoreEthnicity(string? value) => DictValueMapper.ToCoreEthnicity(value);

    private static string ToFormEmploymentStatus(string? value)
        => DictValueMapper.ToFormEmploymentStatus(value);

    private static string ToCoreEmploymentStatus(string? value)
        => DictValueMapper.ToCoreEmploymentStatus(value);

    /// <summary>主要收入来源 key → 中文（开放词表，自由文本原样透传）。</summary>
    private static string ToFormIncomeSource(string? value)
        => DictValueMapper.ToFormIncomeSource(value);

    /// <summary>主要收入来源中文 → key；自由文本保留，超列宽截断。</summary>
    private static string ToCoreIncomeSource(string? value)
        => DictValueMapper.ToCoreIncomeSource(value);

    /// <summary>家庭关系 key → 旧版中文显示值；未知英文 key 退化为“其他”，中文历史值原样保留。</summary>
    private static string ToFormRelationship(string? value)
        => DictValueMapper.ToFormRelationship(value);

    private static string ToCoreRelationship(string? value)
        => DictValueMapper.ToCoreRelationship(value);

    /// <summary>照料人输出：字典列由 key 转中文显示值（落库仍为旧版 key）。</summary>
    private static Caregiver ToFormCaregiver(Caregiver source) => new()
    {
        Id = source.Id,
        ApplicationId = source.ApplicationId,
        CaredMemberId = source.CaredMemberId,
        Name = source.Name,
        IdCard = source.IdCard,
        Phone = source.Phone,
        Relationship = ToFormRelationship(source.Relationship),
        Gender = NormalizeGender(source.Gender),
        Age = source.Age,
        Ethnicity = ToFormEthnicity(source.Ethnicity),
        MaritalStatus = ToFormMaritalStatus(source.MaritalStatus),
        HukouType = source.HukouType,
        EducationLevel = ToFormEducationLevel(source.EducationLevel),
        PoliticalStatus = ToFormPoliticalStatus(source.PoliticalStatus),
        HealthStatus = ToFormHealthStatus(source.HealthStatus),
        EmploymentStatus = ToFormEmploymentStatus(source.EmploymentStatus),
        MainIncomeSource = ToFormIncomeSource(source.MainIncomeSource),
        WorkUnit = source.WorkUnit,
        Position = source.Position,
        Address = source.Address,
        BankName = source.BankName,
        BankAccount = source.BankAccount,
        CreatedAt = source.CreatedAt,
        DeletedAt = source.DeletedAt,
        GenderAgeDisplay = source.GenderAgeDisplay
    };
    /// <summary>历史数据存在 Male/Female 英文代码，表单统一输出/保存为中文。</summary>
    private static string NormalizeGender(string? value) => DictValueMapper.ToFormGender(value);

    private static string FormatDate(DateTime? value)
        => value is { Year: >= 1900 } date
            ? date.ToString("yyyy-MM-dd", DateCulture)
            : string.Empty;

    // 健康状况换算收口到 Core DictValueMapper（Core key ↔ 表单中文档位，含旧字典显示值与
    // 大小写容错）。未知历史值（患病/残疾/其他等）原样保留，空值/空白统一返回空字符串。

    private static string ToCoreHealthStatus(string? value)
        => DictValueMapper.ToCoreHealthStatus(value);

    private static string ToFormHealthStatus(string? value)
        => DictValueMapper.ToFormHealthStatus(value);

    private static string ToCoreDisabilityType(string? value)
        => DictValueMapper.ToCoreDisabilityType(value);

    private static string ToFormDisabilityType(string? value)
        => DictValueMapper.ToFormDisabilityType(value);

    private static string ToCoreDisabilityLevel(string? value)
        => DictValueMapper.ToCoreDisabilityLevel(value);

    private static string ToFormDisabilityLevel(string? value)
        => DictValueMapper.ToFormDisabilityLevel(value);

    private static DateTime? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTime.TryParse(
            value.Trim(),
            DateCulture,
            DateTimeStyles.None,
            out var date)
            ? date
            : null;
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// 疾病字段归一：一级疾病取 disease_category（空则回退 disease_name），二级疾病取
    /// secondary_disease；旧版行 disease_category=一级、disease_name=二级 时把 disease_name 兜底为二级。
    /// 成员与赡养人共用同一口径。
    /// </summary>
    private static (string Category, string Secondary) NormalizeDiseaseFields(
        string? category,
        string? diseaseName,
        string? secondaryDisease)
    {
        var normalizedCategory = string.IsNullOrWhiteSpace(category)
            ? (diseaseName ?? string.Empty).Trim()
            : category.Trim();
        var secondary = (secondaryDisease ?? string.Empty).Trim();
        if (secondary.Length == 0
            && !string.IsNullOrWhiteSpace(category)
            && !string.IsNullOrWhiteSpace(diseaseName)
            && !string.Equals(category.Trim(), diseaseName.Trim(), StringComparison.Ordinal))
        {
            secondary = diseaseName.Trim();
        }

        return (normalizedCategory, secondary);
    }

    private static Result ToFailure(Result source)
        => Result.Failure(
            string.IsNullOrEmpty(source.ErrorCode) ? ErrorCodes.UNKNOWN_ERROR : source.ErrorCode,
            string.IsNullOrEmpty(source.Message) ? "保存失败" : source.Message);
}
