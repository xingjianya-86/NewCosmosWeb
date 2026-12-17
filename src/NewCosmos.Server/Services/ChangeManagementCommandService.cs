using System.Globalization;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Requests;
using NewCosmos.Models.Results;
using NewCosmos.Server.Contracts;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.Domain.SocialAssistance;
using ApplicationEntity = NewCosmos.Models.Entities.Application;

namespace NewCosmos.Server.Services;

/// <summary>
/// 保障对象动态管理写编排：
/// 户主变更 / 成员变更 / 户主死亡 / 渐退确认 / 核验停止 / 恢复保障。
/// 业务判定全部交 Core（IChangeService / IGracePeriodService / IApplicationStatusService）；本类只做参数校验、
/// 数据范围与状态闸、成员行落库（成员变更需要先落行再调 Core 重新认定）。
/// 成员行与 Core 调用在同一环境事务内，任一步失败整体回滚。
/// 家庭成员变更同时承载共同生活行与赡养行（member_category='Support'）的增/减：
/// 类别由请求元素的 MemberCategory 显式声明并逐条与库内比对，落库仍走
/// IFamilyMemberService（Core），本类不另写业务 SQL。
/// </summary>
public static class ChangeManagementCommandService
{
    // ───────────────────────────── 户主变更 ─────────────────────────────

    public static async Task<Result<ChangeOperationResultDto>> HeadChangeAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IChangeService changes,
        IFamilyMemberService familyMembers,
        ILoggerService logger,
        int userId,
        string operatorName,
        long applicationId,
        HeadChangeRequest request,
        CancellationToken ct = default)
    {
        try
        {
            var scopeFailure = await EnsureInScopeAsync(
                database, dataScope, logger, userId, applicationId, ct);
            if (scopeFailure is not null)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    scopeFailure.ErrorCode!, scopeFailure.Message!);
            }

            if (request.NewHeadMemberId <= 0)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED, "请选择新户主");
            }

            if (string.IsNullOrWhiteSpace(request.ChangeReason))
            {
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED, "请填写变更原因");
            }

            var appResult = await LoadChangeableApplicationAsync(database, applicationId, ct);
            if (appResult.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    appResult.ErrorCode!, appResult.Message!);
            }

            var application = appResult.Value!;
            if (NeedsCompletion(application))
            {
                return CompletionRequiredFailure();
            }

            var membersResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
            if (membersResult.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    membersResult.ErrorCode!, membersResult.Message!);
            }

            var members = membersResult.Value ?? [];
            var headResolution = HouseholdHeadResolver.Resolve(application, members);
            var oldHead = headResolution.Head;
            var newHead = members.FirstOrDefault(m => m.Id == request.NewHeadMemberId);

            if (newHead is null || string.Equals(
                    newHead.MemberCategory, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.FAMILY_MEMBER_NOT_FOUND, "新户主必须是本户非赡养共同生活成员");
            }

            if (oldHead is not null && oldHead.Id > 0 && newHead.Id == oldHead.Id)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED, "新户主不能是当前户主本人");
            }

            if (string.IsNullOrWhiteSpace(newHead.IdCard))
            {
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED, "新户主缺少身份证号，无法建立新档案");
            }

            var result = await changes.ExecuteHeadChangeAsync(new HeadChangeContext
            {
                ApplicationId = applicationId,
                OldHeadMemberId = oldHead?.Id ?? 0,
                NewHeadMemberId = newHead.Id,
                OldHeadName = oldHead?.Name ?? application.ApplicantName ?? string.Empty,
                NewHeadName = newHead.Name,
                ChangeReason = request.ChangeReason.Trim(),
                OperatorName = operatorName
            }, ct);

            return MapChangeResult(result, "户主变更失败");
        }
        catch (Exception ex)
        {
            logger.Error($"户主变更异常: ApplicationId={applicationId}, {ex.Message}");
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.DB_QUERY_ERROR, ex.Message);
        }
    }

    // ───────────────────────────── 家庭成员变更 ─────────────────────────────

    public static async Task<Result<ChangeOperationResultDto>> MemberChangeAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IChangeService changes,
        IFamilyMemberService familyMembers,
        ApplicationFormService forms,
        IIncomeCalculationService incomeCalculation,
        ILoggerService logger,
        int userId,
        string operatorName,
        long applicationId,
        MemberChangeRequest request,
        CancellationToken ct = default)
    {
        var additions = request.Additions?.ToList() ?? [];
        var removals = request.Removals?.ToList() ?? [];
        var modifications = request.Modifications?.ToList() ?? [];

        if (string.IsNullOrWhiteSpace(request.ChangeReason))
        {
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.VALIDATION_FAILED, "请填写变更原因（入户调查步骤的“原因详情”）");
        }

        // 整单表单模式（桌面 ExecuteMemberChangeSaveAsync 同款）：成员变更只此一条数据流，
        // 增员/减员/身份类型变更一律由服务端按库内旧名册 vs 表单新名册权威推导。
        var formPayload = request.Form;
        if (formPayload is null)
        {
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.VALIDATION_FAILED, "家庭成员变更缺少表单数据，请刷新后重试");
        }

        if (formPayload.Members is null)
        {
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.VALIDATION_FAILED, "家庭成员变更缺少成员名册数据");
        }

        try
        {
            var scopeFailure = await EnsureInScopeAsync(
                database, dataScope, logger, userId, applicationId, ct);
            if (scopeFailure is not null)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    scopeFailure.ErrorCode!, scopeFailure.Message!);
            }

            var appResult = await LoadChangeableApplicationAsync(database, applicationId, ct);
            if (appResult.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    appResult.ErrorCode!, appResult.Message!);
            }

            var application = appResult.Value!;
            if (NeedsCompletion(application))
            {
                return CompletionRequiredFailure();
            }

            DateTime? expectedUpdatedAt = null;
            if (!string.IsNullOrWhiteSpace(request.EntryVersion)
                && DateTime.TryParse(
                    request.EntryVersion.Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsedVersion))
            {
                expectedUpdatedAt = parsedVersion;
            }

            // 乐观并发校验必须在任何写入之前（后续 ApplyMemberChangeFormAsync 会刷新旧档 updated_at）
            if (expectedUpdatedAt is { } exp && exp != default
                && application.UpdatedAt != default && application.UpdatedAt != exp)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED, "档案已被他人修改，请刷新后重新办理");
            }

            // 变更前真值快照：必须在任何写入（整单表单落库 / 成员行写入）之前捕获，
            // 供 Core ExecuteMemberChangeAsync 写 Before 快照、还原旧档、重判分类与保障金变更登记。
            var oldClassification = application.ClassificationResult;
            var oldIsEligible = application.IsEligible;
            var oldGuaranteeAmount = application.TotalGuaranteeAmount;
            var oldHouseholdMonthly = application.HouseholdMonthlyGuaranteeAmount;
            var oldClassifiedSubsidy = application.ClassifiedSubsidyAmount;
            var oldCaregiverSubsidy = application.CaregiverSubsidyAmount;
            var oldTotalFamilyIncome = application.TotalFamilyIncome;
            var oldPerCapitaIncome = application.PerCapitaIncome;
            var oldTotalAnnualIncome = application.TotalAnnualIncome;
            var oldPerCapitaAnnualIncome = application.PerCapitaAnnualIncome;
            var oldRigidExpenditure = application.RigidExpenditure;
            var oldComponents = new IncomeComponentValues
            {
                WorkIncomeTotal = application.WorkIncomeTotal,
                BusinessIncomeTotal = application.BusinessIncomeTotal,
                PropertyIncomeTotal = application.PropertyIncomeTotal,
                TransferIncomeTotal = application.TransferIncomeTotal,
                OtherIncomeTotal = application.OtherIncomeTotal,
                RigidExpenditure = application.RigidExpenditure,
                AlimonyIncome = application.AlimonyIncome,
                LandIncomeTotal = application.LandIncomeTotal,
                SubsidyTotal = application.SubsidyTotal
            };

            await using var tx = await database.BeginTransactionScopeAsync(ct);

            var membersResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
            if (membersResult.IsFailure)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    membersResult.ErrorCode!, membersResult.Message!);
            }

            var oldMembers = membersResult.Value ?? [];
            var oldHeadResolution = HouseholdHeadResolver.Resolve(application, oldMembers);
            var oldHead = oldHeadResolution.Head;
            var oldHouseholdCount = oldMembers.Count(m => !IsSupport(m));
            var oldFamilySize = application.FamilySize > 0 ? application.FamilySize : oldHouseholdCount;

            var validation = ValidateMemberOperations(
                oldMembers, oldHead, additions, removals, modifications);
            if (validation is not null)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    validation.ErrorCode!, validation.Message!);
            }

            // ── 权威名册差异（桌面 ExecuteMemberChangeSaveAsync 同口径）：服务端按库内旧名册
            //    vs 表单新名册直接推导 增员 / 减员 / 身份类型变更（双向），不信任前端增删清单 ──
            var analysisResult = await forms.AnalyzeRosterChangeAsync(
                applicationId, formPayload.Members, formPayload.Supporters, ct);
            if (analysisResult.IsFailure)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    analysisResult.ErrorCode!, analysisResult.Message!);
            }

            var analysis = analysisResult.Value!;
            if (!analysis.HasStructuralChange)
            {
                await tx.RollbackAsync(ct);
                // 失败也留痕：此前无日志，前端/服务端同文案的“未检测到变化”无法追溯（2026-12-17 排查教训）
                logger.Warn(
                    $"成员变更被拒（库内名册与请求名册无结构差异）: ApplicationId={applicationId}, " +
                    $"RequestMembers={formPayload.Members.Count}, RequestSupporters={formPayload.Supporters?.Count ?? 0}, " +
                    $"Operator={operatorName}");
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED,
                    "未检测到家庭成员变化（增员、减员或身份类型变更），无需执行成员变更");
            }

            // 新增行必须填全姓名/身份证号（桌面 blankAdded 校验同口径）
            var blankAdded = formPayload.Members.Count(m =>
                    !m.IsHouseholdHead && !m.IsApplicant && m.Id <= 0
                    && (string.IsNullOrWhiteSpace(m.Name) || string.IsNullOrWhiteSpace(m.IdCard)))
                + (formPayload.Supporters ?? []).Count(s =>
                    s.Id <= 0 && (string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.IdCard)));
            if (blankAdded > 0)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED,
                    $"有 {blankAdded} 名新增成员未填写姓名或身份证号，请补全后再提交");
            }

            // 前端清单仅作逐人原因/事由日期来源：按身份证（新增）与成员ID（减员）建索引
            var additionByCard = new Dictionary<string, MemberAddRequest>(StringComparer.OrdinalIgnoreCase);
            foreach (var addition in additions)
            {
                var idCard = (addition.IdCard ?? string.Empty).Trim();
                if (idCard.Length > 0)
                {
                    additionByCard.TryAdd(idCard, addition);
                }
            }
            var removalById = new Dictionary<long, MemberRemoveRequest>();
            foreach (var removal in removals)
            {
                removalById.TryAdd(removal.MemberId, removal);
            }

            var entries = new List<MemberChangeEntry>();
            var summaryParts = new List<string>();
            var missingReason = new List<string>();
            const string autoCode = "AUTO";
            const string autoName = "家庭成员变更";

            // 1) 增员（顺序同桌面 addedMembers：共同生活增员在前、赡养增员在后）
            foreach (var added in analysis.Added)
            {
                if (added.IsSupport)
                {
                    // 桌面口径：赡养/抚养/扶养人新增不登记增员原因，ReasonCode/ReasonName/Remark 留空
                    summaryParts.Add($"新增 {added.Name}");
                    entries.Add(new MemberChangeEntry
                    {
                        Direction = DictionaryConstants.ChangeType.MEMBER_ADD,
                        MemberId = 0,
                        Name = added.Name,
                        IdCard = added.IdCard,
                        RelationshipToHead = added.Relationship,
                        MemberCategory = MemberCategoryConstants.SUPPORT,
                        ReasonCode = string.Empty,
                        ReasonName = string.Empty,
                        EventDate = DateTime.Today,
                        Remark = string.Empty
                    });
                    continue;
                }

                additionByCard.TryGetValue(added.IdCard, out var addition);
                var reasonCode = (addition?.ReasonCode ?? string.Empty).Trim();
                var reasonName = (addition?.ReasonName ?? string.Empty).Trim();
                if (reasonCode.Length == 0 || reasonName.Length == 0)
                {
                    missingReason.Add(added.Name);
                    continue;
                }

                var eventDate = ParseDate(addition?.EventDate) ?? DateTime.Today;
                summaryParts.Add($"新增 {added.Name}（{reasonName}）");
                entries.Add(new MemberChangeEntry
                {
                    Direction = DictionaryConstants.ChangeType.MEMBER_ADD,
                    MemberId = 0,
                    Name = added.Name,
                    IdCard = added.IdCard,
                    RelationshipToHead = added.Relationship,
                    MemberCategory = MemberCategoryConstants.SHARED_LIVING,
                    ReasonCode = reasonCode,
                    ReasonName = reasonName,
                    EventDate = eventDate,
                    Remark = addition?.Remark ?? string.Empty
                });
            }

            // 2) 减员（纯减员：旧名册有、新名册没有）
            foreach (var removed in analysis.Removed)
            {
                removalById.TryGetValue(removed.OldId, out var removal);
                var reasonCode = (removal?.ReasonCode ?? string.Empty).Trim();
                var reasonName = (removal?.ReasonName ?? string.Empty).Trim();
                if (reasonCode.Length == 0 || reasonName.Length == 0)
                {
                    missingReason.Add(removed.Name);
                    continue;
                }

                var eventDate = ParseDate(removal!.EventDate) ?? DateTime.Today;
                TimeSpan? eventTime = null;
                if (MemberChangeReasonConstants.IsDeath(reasonCode))
                {
                    if (!TryParseTime(removal.EventTime, out var parsedTime))
                    {
                        await tx.RollbackAsync(ct);
                        return Result.Failure<ChangeOperationResultDto>(
                            ErrorCodes.VALIDATION_FAILED,
                            $"减员 {removed.Name} 选择「{reasonName}」时必须填写死亡确切时间");
                    }

                    eventTime = parsedTime;
                    if (eventDate.Date + parsedTime > DateTime.Now)
                    {
                        await tx.RollbackAsync(ct);
                        return Result.Failure<ChangeOperationResultDto>(
                            ErrorCodes.VALIDATION_FAILED,
                            $"减员 {removed.Name} 的死亡时间不能晚于当前时间");
                    }
                }

                summaryParts.Add($"减员 {removed.Name}（{reasonName}）");
                entries.Add(new MemberChangeEntry
                {
                    Direction = DictionaryConstants.ChangeType.MEMBER_REMOVE,
                    MemberId = removed.OldId,
                    Name = removed.Name,
                    IdCard = removed.IdCard,
                    RelationshipToHead = removed.Relationship,
                    MemberCategory = removed.Category,
                    ReasonCode = reasonCode,
                    ReasonName = reasonName,
                    EventDate = eventDate,
                    EventTime = eventTime,
                    Remark = removal.Remark ?? string.Empty
                });
            }

            // 3) 身份类型变更（同一身份证仍在册、归一化 member_category 变化，双向均支持）
            //    结构完全对齐桌面 ExecuteMemberChangeSaveAsync：拆成「减旧身份 + 增新身份」两条明细
            //    （Direction 只允许 MemberAdd/MemberRemove，避免下游把身份变更误读成死亡退出）。
            //    补充设计：保留用户在删除原身份时登记的逐人原因；自动接管无人工登记才用 AUTO。
            foreach (var change in analysis.CategoryChanges)
            {
                removalById.TryGetValue(change.OldMember.OldId, out var removal);
                if (removal is not null
                    && MemberChangeReasonConstants.IsDeath(removal.ReasonCode))
                {
                    await tx.RollbackAsync(ct);
                    return Result.Failure<ChangeOperationResultDto>(
                        ErrorCodes.VALIDATION_FAILED,
                        $"成员 {change.OldMember.Name} 的减员原因为人员死亡，不能以新身份重新加入家庭成员");
                }

                var retainedCode = (removal?.ReasonCode ?? string.Empty).Trim();
                var retainedName = (removal?.ReasonName ?? string.Empty).Trim();
                var useRetained = retainedCode.Length > 0 && retainedName.Length > 0
                                  && !string.Equals(retainedCode, autoCode, StringComparison.OrdinalIgnoreCase);
                var reasonCode = useRetained ? retainedCode : autoCode;
                var reasonName = useRetained ? retainedName : autoName;
                var eventDate = useRetained
                    ? ParseDate(removal!.EventDate) ?? DateTime.Today
                    : DateTime.Today;

                var oldDisplay = MemberCategoryHelper.ToDisplay(change.OldMember.Category);
                var newDisplay = MemberCategoryHelper.ToDisplay(change.NewCategory);
                var transition = $"身份类型变更：{oldDisplay}→{newDisplay}";
                var memberName = string.IsNullOrWhiteSpace(change.NewName)
                    ? change.OldMember.Name
                    : change.NewName;

                summaryParts.Add($"身份变更 {memberName}（{oldDisplay}→{newDisplay}）");
                entries.Add(new MemberChangeEntry
                {
                    Direction = DictionaryConstants.ChangeType.MEMBER_REMOVE,
                    MemberId = change.OldMember.OldId,
                    Name = change.OldMember.Name,
                    IdCard = change.OldMember.IdCard,
                    RelationshipToHead = change.OldMember.Relationship,
                    MemberCategory = change.OldMember.Category,
                    ReasonCode = reasonCode,
                    ReasonName = reasonName,
                    EventDate = eventDate,
                    Remark = transition + "（旧身份）"
                });
                entries.Add(new MemberChangeEntry
                {
                    Direction = DictionaryConstants.ChangeType.MEMBER_ADD,
                    MemberId = change.OldMember.OldId,
                    Name = memberName,
                    IdCard = change.OldMember.IdCard,
                    RelationshipToHead = change.NewRelationship,
                    MemberCategory = change.NewCategory,
                    ReasonCode = reasonCode,
                    ReasonName = reasonName,
                    EventDate = eventDate,
                    Remark = transition + "（新身份）"
                });
            }

            if (missingReason.Count > 0)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED,
                    $"以下成员缺少变更原因登记：{string.Join("、", missingReason.Distinct())}");
            }

            // 4) 工作草稿模式：先克隆旧档为独立 Draft（成员/赡养人/经济明细/调查/照料人），
            //    之后所有表单写入只落草稿；旧档关联表全程保持原样，定稿时停旧档并原地转正草稿。
            long draftId;
            var existingDraftResult = await database.QuerySingleAsync<long?>(
                @"SELECT id FROM nc_biz_applications
                  WHERE original_application_id = $1
                    AND chain_type = $2
                    AND status = 'Draft'
                    AND deleted_at IS NULL
                  ORDER BY id DESC LIMIT 1",
                ct, applicationId, ChainTypeConstants.MEMBER_CHANGE);
            if (existingDraftResult.IsFailure)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    existingDraftResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    existingDraftResult.Message ?? "查询成员变更工作新档失败");
            }
            if (existingDraftResult.Value is > 0)
            {
                draftId = existingDraftResult.Value.Value;
            }
            else
            {
                var createDraftResult = await changes.CreateWorkingDraftAsync(
                    applicationId, ChainTypeConstants.MEMBER_CHANGE, operatorName, ct);
                if (createDraftResult.IsFailure)
                {
                    await tx.RollbackAsync(ct);
                    return Result.Failure<ChangeOperationResultDto>(
                        createDraftResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                        createDraftResult.Message ?? "创建成员变更工作新档失败");
                }
                draftId = createDraftResult.Value;
            }

            // 旧成员 ID → 草稿成员 ID 映射（按身份证；用于把表单成员/经济明细 ID 改指草稿行）
            var draftMembersResult = await familyMembers.GetByApplicationIdAsync(draftId, ct);
            if (draftMembersResult.IsFailure)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    draftMembersResult.ErrorCode!, draftMembersResult.Message!);
            }
            var draftByCard = (draftMembersResult.Value ?? [])
                .Where(m => !string.IsNullOrWhiteSpace(m.IdCard))
                .GroupBy(m => m.IdCard.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
            var oldToDraftMemberId = new Dictionary<long, long>();
            foreach (var oldMember in oldMembers)
            {
                var card = (oldMember.IdCard ?? string.Empty).Trim();
                if (card.Length > 0 && draftByCard.TryGetValue(card, out var draftMemberId))
                {
                    oldToDraftMemberId[oldMember.Id] = draftMemberId;
                }
            }

            var remappedMembers = formPayload.Members
                .Select(m => m with
                {
                    Id = m.Id > 0 && oldToDraftMemberId.TryGetValue(m.Id, out var draftIdForMember)
                        ? draftIdForMember
                        : 0L
                })
                .ToList();
            var draftPayload = formPayload with { Members = remappedMembers };

            // 经济明细中的成员 ID 同步改指草稿成员行
            long MapDraftMemberId(long oldMemberId)
                => oldMemberId > 0 && oldToDraftMemberId.TryGetValue(oldMemberId, out var draftMemberId)
                    ? draftMemberId
                    : oldMemberId;
            if (draftPayload.EconomicDetails is { } draftDetails)
            {
                foreach (var item in draftDetails.LaborIncomes ?? []) item.MemberId = MapDraftMemberId(item.MemberId);
                foreach (var item in draftDetails.BusinessIncomes ?? []) item.MemberId = MapDraftMemberId(item.MemberId);
                foreach (var item in draftDetails.PropertyIncomes ?? []) item.MemberId = MapDraftMemberId(item.MemberId);
                foreach (var item in draftDetails.TransferIncomes ?? []) item.MemberId = MapDraftMemberId(item.MemberId);
                foreach (var item in draftDetails.RigidExpenditures ?? []) item.MemberId = MapDraftMemberId(item.MemberId);
                foreach (var item in draftDetails.FamilyProperties ?? []) item.MemberId = MapDraftMemberId(item.MemberId);
                foreach (var item in draftDetails.Vehicles ?? []) item.MemberId = MapDraftMemberId(item.MemberId);
                foreach (var item in draftDetails.Machineries ?? []) item.MemberId = MapDraftMemberId(item.MemberId);
            }

            var draftAppResult = await database.QuerySingleAsync<ApplicationEntity>(
                $"SELECT {ApplicationColumns.Full} FROM nc_biz_applications WHERE id = $1 AND deleted_at IS NULL",
                ct, draftId);
            if (draftAppResult.IsFailure || draftAppResult.Value is null)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    draftAppResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                    draftAppResult.Message ?? "成员变更工作新档不存在");
            }

            // 5) 整单表单落库 + 经济重算（只写工作草稿，同事务）
            var applyResult = await forms.ApplyMemberChangeFormAsync(
                draftAppResult.Value, draftPayload, operatorName, ct);
            if (applyResult.IsFailure)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    applyResult.ErrorCode!, applyResult.Message!);
            }

            var updatedDraftResult = await database.QuerySingleAsync<ApplicationEntity>(
                $"SELECT {ApplicationColumns.Full} FROM nc_biz_applications WHERE id = $1 AND deleted_at IS NULL",
                ct, draftId);
            if (updatedDraftResult.IsFailure || updatedDraftResult.Value is null)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    updatedDraftResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                    updatedDraftResult.Message ?? "成员变更工作新档不存在");
            }
            var updatedDraft = updatedDraftResult.Value;

            var newFamilySize = updatedDraft.FamilySize;
            if (newFamilySize <= 0)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED, "变更后家庭共同生活成员不能为空");
            }

            // 变更类型只按增员/减员计数（桌面同式）：纯身份类型变更落 MemberModify
            var changeType = analysis.Added.Count > 0 && analysis.Removed.Count == 0
                ? DictionaryConstants.ChangeType.MEMBER_ADD
                : analysis.Removed.Count > 0 && analysis.Added.Count == 0
                    ? DictionaryConstants.ChangeType.MEMBER_REMOVE
                    : DictionaryConstants.ChangeType.MEMBER_MODIFY;

            var newTotalAnnualIncome = updatedDraft.TotalAnnualIncome;
            var newPerCapitaAnnualIncome = updatedDraft.PerCapitaAnnualIncome;
            var newTotalFamilyIncome = updatedDraft.TotalFamilyIncome;
            var newPerCapitaIncome = updatedDraft.PerCapitaIncome;
            var newRigidExpenditure = updatedDraft.RigidExpenditure;

            var context = new MemberChangeContext
            {
                ApplicationId = applicationId,
                WorkingDraftId = draftId,
                ChangeType = changeType,
                ChangeSummary = string.Join("；", summaryParts),
                ChangeReason = request.ChangeReason.Trim(),
                Entries = entries,
                OldFamilySize = oldFamilySize,
                OldClassification = oldClassification,
                OldIsEligible = oldIsEligible,
                OldGuaranteeAmount = oldGuaranteeAmount,
                OldHouseholdMonthlyGuaranteeAmount = oldHouseholdMonthly,
                OldClassifiedSubsidyAmount = oldClassifiedSubsidy,
                OldCaregiverSubsidyAmount = oldCaregiverSubsidy,
                OldTotalFamilyIncome = oldTotalFamilyIncome,
                OldPerCapitaIncome = oldPerCapitaIncome,
                OldRigidExpenditure = oldRigidExpenditure,
                OldTotalAnnualIncome = oldTotalAnnualIncome,
                OldPerCapitaAnnualIncome = oldPerCapitaAnnualIncome,
                OldComponents = oldComponents,
                NewTotalAnnualIncome = newTotalAnnualIncome,
                NewPerCapitaAnnualIncome = newPerCapitaAnnualIncome,
                NewTotalFamilyIncome = newTotalFamilyIncome,
                NewPerCapitaIncome = newPerCapitaIncome,
                NewRigidExpenditure = newRigidExpenditure,
                NewFamilySize = newFamilySize,
                ExpectedUpdatedAt = expectedUpdatedAt,
                OperatorName = operatorName
            };

            var changeResult = await changes.ExecuteMemberChangeAsync(context, ct);
            if (changeResult.IsFailure || changeResult.Value is null || !changeResult.Value.IsSuccess)
            {
                await tx.RollbackAsync(ct);
                return Result.Failure<ChangeOperationResultDto>(
                    changeResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    changeResult.Message ?? "家庭成员变更失败");
            }

            // 成员变更成功：关闭该旧档所有 Open 变更入口会话（家庭信息修正/编辑家庭信息接管等）。
            var closeSessionResult = await database.ExecuteNonQueryAsync(
                @"UPDATE nc_sys_change_sessions
                  SET status = 'Committed', request_id = $2, updated_at = NOW()
                  WHERE source_application_id = $1 AND status = 'Open'",
                ct, applicationId, changeResult.Value.ChangeId.ToString());
            if (closeSessionResult.IsFailure)
            {
                logger.Warn($"成员变更关闭入口会话失败: ApplicationId={applicationId}, {closeSessionResult.Message}");
            }

            await tx.CommitAsync(ct);
            return Result.Success(MapChangeResultValue(changeResult.Value));
        }
        catch (Exception ex)
        {
            logger.Error($"家庭成员变更异常: ApplicationId={applicationId}, {ex.Message}");
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.DB_QUERY_ERROR, ex.Message);
        }
    }

    // ───────────────────────────── 户主死亡变更 ─────────────────────────────

    public static async Task<Result<ChangeOperationResultDto>> HouseholdDeathAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IChangeService changes,
        IFamilyMemberService familyMembers,
        ILoggerService logger,
        int userId,
        string operatorName,
        long applicationId,
        HouseholdDeathRequest request,
        CancellationToken ct = default)
    {
        var deathDate = ParseDate(request.DeathDate);
        if (deathDate is null)
        {
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.VALIDATION_FAILED, "请选择死亡日期");
        }

        if (!TryParseTime(request.DeathTime, out var deathTime))
        {
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.VALIDATION_FAILED, "请选择死亡确切时间");
        }

        var deathAt = deathDate.Value.Date + deathTime;
        if (deathAt > DateTime.Now)
        {
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.VALIDATION_FAILED, "死亡时间不能晚于当前时间");
        }

        if (string.IsNullOrWhiteSpace(request.DeathReason))
        {
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.VALIDATION_FAILED, "请选择死亡原因");
        }

        try
        {
            var scopeFailure = await EnsureInScopeAsync(
                database, dataScope, logger, userId, applicationId, ct);
            if (scopeFailure is not null)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    scopeFailure.ErrorCode!, scopeFailure.Message!);
            }

            var appResult = await LoadChangeableApplicationAsync(database, applicationId, ct);
            if (appResult.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    appResult.ErrorCode!, appResult.Message!);
            }

            var application = appResult.Value!;
            if (NeedsCompletion(application))
            {
                return CompletionRequiredFailure();
            }
            var membersResult = await familyMembers.GetByApplicationIdAsync(applicationId, ct);
            if (membersResult.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    membersResult.ErrorCode!, membersResult.Message!);
            }

            var members = membersResult.Value ?? [];
            var headResolution = HouseholdHeadResolver.Resolve(
                application, members, request.DeceasedHeadMemberId ?? 0);
            var deceasedHead = headResolution.Head;
            if (deceasedHead is null)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.FAMILY_MEMBER_NOT_FOUND, "未找到死亡原户主成员记录");
            }

            var eligible = members
                .Where(m => m.Id != deceasedHead.Id && !IsSupport(m))
                .ToList();

            var singlePersonHousehold = eligible.Count == 0;
            long newHeadMemberId = 0;
            FamilyMember? newHead = null;

            if (!singlePersonHousehold)
            {
                newHeadMemberId = request.NewHeadMemberId ?? 0;
                newHead = eligible.FirstOrDefault(m => m.Id == newHeadMemberId);
                if (newHead is null)
                {
                    return Result.Failure<ChangeOperationResultDto>(
                        ErrorCodes.VALIDATION_FAILED, "请选择新户主");
                }
            }

            var context = new HouseholdDeathContext
            {
                ApplicationId = applicationId,
                DeceasedHeadMemberId = deceasedHead.Id,
                DeceasedHeadName = deceasedHead.Name,
                DeceasedHeadIdCard = deceasedHead.IdCard,
                NewHeadMemberId = newHeadMemberId,
                NewHeadName = newHead?.Name ?? string.Empty,
                NewHeadIdCard = newHead?.IdCard ?? string.Empty,
                DeathDate = deathDate.Value.Date,
                DeathTime = deathTime,
                DeathReason = request.DeathReason.Trim(),
                DeathCertificateNo = request.DeathCertificateNo?.Trim() ?? string.Empty,
                OperatorName = operatorName
            };

            var result = singlePersonHousehold
                ? await changes.ExecuteHouseholdHeadDeathStopOnlyAsync(context, ct)
                : await changes.ExecuteHouseholdDeathAsync(context, ct);

            return MapChangeResult(result, "户主死亡变更失败");
        }
        catch (Exception ex)
        {
            logger.Error($"户主死亡变更异常: ApplicationId={applicationId}, {ex.Message}");
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.DB_QUERY_ERROR, ex.Message);
        }
    }

    // ───────────────────────────── 渐退确认 ─────────────────────────────

    public static async Task<Result<GraceConfirmResultDto>> GraceConfirmAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IGracePeriodService gracePeriods,
        ILoggerService logger,
        int userId,
        long applicationId,
        GraceConfirmRequest request,
        CancellationToken ct = default)
    {
        if (!GracePeriodConstants.IsValidMonths(request.Months))
        {
            return Result.Failure<GraceConfirmResultDto>(
                ErrorCodes.VALIDATION_FAILED, "渐退期月数必须在 1–12 之间");
        }

        try
        {
            var scopeFailure = await EnsureInScopeAsync(
                database, dataScope, logger, userId, applicationId, ct);
            if (scopeFailure is not null)
            {
                return Result.Failure<GraceConfirmResultDto>(
                    scopeFailure.ErrorCode!, scopeFailure.Message!);
            }

            var appResult = await LoadChangeableApplicationAsync(database, applicationId, ct);
            if (appResult.IsFailure)
            {
                return Result.Failure<GraceConfirmResultDto>(
                    appResult.ErrorCode!, appResult.Message!);
            }

            var activeResult = await gracePeriods.GetActiveAsync(applicationId, ct);
            if (activeResult.IsFailure)
            {
                return Result.Failure<GraceConfirmResultDto>(
                    activeResult.ErrorCode!, activeResult.Message!);
            }

            var active = activeResult.Value;
            if (active is null)
            {
                return Result.Failure<GraceConfirmResultDto>(
                    ErrorCodes.VALIDATION_FAILED,
                    "当前无进行中的渐退期。渐退资格须在经济状况复核 Step5 分类判定后确认，本页不能凭空创建渐退期。");
            }

            var startDate = active.StartDate
                            ?? gracePeriods.CalculatePeriod(request.Months).GracePeriodStartDate;
            var endDate = startDate.AddMonths(request.Months).AddDays(-1);

            var activateResult = await gracePeriods.ActivateAsync(
                applicationId,
                request.Months,
                startDate,
                endDate,
                active.OriginalClassification,
                active.OriginalGuaranteeAmount,
                active.GraceGrantAmount,
                ct);
            if (activateResult.IsFailure)
            {
                return Result.Failure<GraceConfirmResultDto>(
                    activateResult.ErrorCode!, activateResult.Message!);
            }

            return Result.Success(new GraceConfirmResultDto(
                true, request.Months, startDate, endDate));
        }
        catch (Exception ex)
        {
            logger.Error($"渐退确认异常: ApplicationId={applicationId}, {ex.Message}");
            return Result.Failure<GraceConfirmResultDto>(
                ErrorCodes.DB_QUERY_ERROR, ex.Message);
        }
    }

    // ───────────────────────────── 只停不建新档（核验停止 / 整户停保·户籍迁出） ─────────────────────────────

    /// <summary>核验停止（动态管理「拒绝配合核验工作」）。</summary>
    public static Task<Result<ChangeOperationResultDto>> VerifyStopAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IChangeService changes,
        ILoggerService logger,
        int userId,
        string operatorName,
        long applicationId,
        VerifyStopRequest request,
        CancellationToken ct = default)
        => StopOnlyAsync(database, dataScope, changes, logger, userId, operatorName,
            applicationId, request, ct,
            stopReason: null, changeType: null, reasonType: null,
            failureMessage: "核验停止失败", operationName: "核验停止");

    /// <summary>
    /// 整户停保（户籍迁出）：全家迁出本县 → 只停旧档、不建新档，与核验停止**同一条 Core 链路**
    /// （<c>ExecuteVerifyStopAsync</c>），差别只有理由 / change_type / reason_type 三个参数。
    /// <para><c>change_category=NULL</c>（不入《增减员调整表》——整户停保是**档案级**事件，
    /// 人随档案一起退出，月报走「停保汇总表」）；<c>triggered_stop=true</c>（渐退审批表分支 D 需要）。</para>
    /// </summary>
    public static Task<Result<ChangeOperationResultDto>> HouseholdMoveOutStopAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IChangeService changes,
        ILoggerService logger,
        int userId,
        string operatorName,
        long applicationId,
        VerifyStopRequest request,
        CancellationToken ct = default)
        => StopOnlyAsync(database, dataScope, changes, logger, userId, operatorName,
            applicationId, request, ct,
            stopReason: DictionaryConstants.StopReason.HOUSEHOLD_MOVE_OUT,
            changeType: DictionaryConstants.ChangeType.HOUSEHOLD_MOVE_OUT,
            reasonType: ChangeReasonTypeConstants.HouseholdMoveOut,
            failureMessage: "整户停保（户籍迁出）失败",
            operationName: "整户停保（户籍迁出）");

    /// <summary>
    /// 「只停不建新档」共用编排：数据范围校验 → 在保状态预检 → Core <c>ExecuteVerifyStopAsync</c>。
    /// 理由/类型不传即为核验停止原行为。
    /// </summary>
    private static async Task<Result<ChangeOperationResultDto>> StopOnlyAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IChangeService changes,
        ILoggerService logger,
        int userId,
        string operatorName,
        long applicationId,
        VerifyStopRequest request,
        CancellationToken ct,
        string? stopReason,
        string? changeType,
        string? reasonType,
        string failureMessage,
        string operationName)
    {
        var stopDate = ParseDate(request.StopDate) ?? DateTime.Today;
        if (stopDate > DateTime.Today)
        {
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.VALIDATION_FAILED, "停止日期不能晚于今天");
        }

        try
        {
            var scopeFailure = await EnsureInScopeAsync(
                database, dataScope, logger, userId, applicationId, ct);
            if (scopeFailure is not null)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    scopeFailure.ErrorCode!, scopeFailure.Message!);
            }

            var appResult = await LoadChangeableApplicationAsync(database, applicationId, ct);
            if (appResult.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    appResult.ErrorCode!, appResult.Message!);
            }

            if (NeedsCompletion(appResult.Value!))
            {
                return CompletionRequiredFailure();
            }

            var result = await changes.ExecuteVerifyStopAsync(new VerifyStopContext
            {
                ApplicationId = applicationId,
                StopDate = stopDate,
                OperatorName = operatorName,
                StopReason = stopReason ?? DictionaryConstants.StopReason.VERIFY_STOP,
                ChangeType = changeType ?? DictionaryConstants.ChangeType.VERIFY_STOP,
                ChangeReasonType = reasonType ?? ChangeReasonTypeConstants.VerifyStop
            }, ct);

            return MapChangeResult(result, failureMessage);
        }
        catch (Exception ex)
        {
            logger.Error($"{operationName}异常: ApplicationId={applicationId}, {ex.Message}");
            return Result.Failure<ChangeOperationResultDto>(
                ErrorCodes.DB_QUERY_ERROR, ex.Message);
        }
    }

    // ───────────────────────────── 恢复保障 ─────────────────────────────

    /// <summary>
    /// 恢复保障：已停保档案 → 在保（Stopped → Approved，清 stop_reason/stop_date，写审计）。
    /// 与 <see cref="VerifyStopAsync"/> 对称：本方法只做数据范围与异常兜底，
    /// 状态机校验、停旧建新链守卫、审计与业务日志全在 Core
    /// <c>IApplicationStatusService.ResumeAsync</c>（唯一权威入口，Server 不重抄）。
    /// 注意不能复用 <c>LoadChangeableApplicationAsync</c>——它只放行 Approved/Completed，
    /// 而恢复保障恰恰要求当前为 Stopped。
    /// </summary>
    public static async Task<Result<ResumeGuaranteeResponse>> ResumeGuaranteeAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IApplicationStatusService applicationStatus,
        ILoggerService logger,
        int userId,
        string operatorName,
        long applicationId,
        CancellationToken ct = default)
    {
        try
        {
            var scopeFailure = await EnsureInScopeAsync(
                database, dataScope, logger, userId, applicationId, ct);
            if (scopeFailure is not null)
            {
                return Result.Failure<ResumeGuaranteeResponse>(
                    scopeFailure.ErrorCode!, scopeFailure.Message!);
            }

            var result = await applicationStatus.ResumeAsync(applicationId, operatorName, ct);
            if (result.IsFailure)
            {
                return Result.Failure<ResumeGuaranteeResponse>(
                    result.ErrorCode!, result.Message!);
            }

            // 分类护栏（桌面 ChangeViewModel.cs:1163-1168）：归档终结停保的档案恢复后
            // 分类仍是停保类，不重新认定会出现「在保但分类为停保类」的脏口径
            // → 前端据此改用「请接着办理经济状况复核」的提示。
            var classification = await database.QuerySingleAsync<string>(
                "SELECT COALESCE(classification_result, '') FROM nc_biz_applications WHERE id = $1",
                ct, applicationId);
            var needEconomicReview = classification.IsSuccess
                && ClassificationConstants.StopCategoryCodes.Contains(classification.Value ?? string.Empty);

            return Result.Success(new ResumeGuaranteeResponse(true, applicationId, needEconomicReview));
        }
        catch (Exception ex)
        {
            logger.Error($"恢复保障异常: ApplicationId={applicationId}, {ex.Message}");
            return Result.Failure<ResumeGuaranteeResponse>(
                ErrorCodes.DB_QUERY_ERROR, ex.Message);
        }
    }

    // ───────────────────────────── 共用 ─────────────────────────────

    private static async Task<Result?> EnsureInScopeAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        ILoggerService logger,
        int userId,
        long applicationId,
        CancellationToken ct)
    {
        if (applicationId <= 0)
        {
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "申请 ID 无效");
        }

        var scopeResult = await GracePeriodQueryService.IsApplicationInScopeAsync(
            database, dataScope, logger, userId, applicationId, ct);
        if (scopeResult.IsFailure)
        {
            return Result.Failure(scopeResult.ErrorCode!, scopeResult.Message!);
        }

        if (!scopeResult.Value)
        {
            return Result.Failure(ErrorCodes.NOT_FOUND, "申请档案不存在或不在数据范围内");
        }

        return null;
    }

    /// <summary>
    /// 写接口状态闸：只有已审批/已完成（在保）档案可办理变更；
    /// 与旧版 ChangeViewModel.EnsureChangeableStatusAsync 同口径。
    /// </summary>
    /// <summary>导入库建档未补全（必须先走数据补全，不允许直接办变更）。</summary>
    private static bool NeedsCompletion(Application application)
        => string.Equals(application.SourceType, ChainTypeConstants.IMPORTED_ARCHIVE, StringComparison.OrdinalIgnoreCase)
           && application.DataCompletedAt is null;

    private static Result<ChangeOperationResultDto> CompletionRequiredFailure()
        => Result.Failure<ChangeOperationResultDto>(
            ErrorCodes.VALIDATION_FAILED, "该档案为导入库未补全档案，请先完成数据补全后再办理变更");

    private static async Task<Result<Application>> LoadChangeableApplicationAsync(
        IDatabaseService database,
        long applicationId,
        CancellationToken ct)
    {
        var appResult = await database.QuerySingleAsync<Application>(
            $"SELECT {ApplicationColumns.Full} FROM nc_biz_applications " +
            "WHERE id = $1 AND deleted_at IS NULL",
            ct,
            applicationId);
        if (appResult.IsFailure)
        {
            return Result.Failure<Application>(
                appResult.ErrorCode!, appResult.Message!);
        }

        var application = appResult.Value;
        if (application is null)
        {
            return Result.Failure<Application>(
                ErrorCodes.APPLICATION_NOT_FOUND, "申请不存在");
        }

        var status = (application.Status ?? string.Empty).Trim();
        if (!string.Equals(status, ApplicationStatusCodes.APPROVED, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(status, ApplicationStatusCodes.COMPLETED, StringComparison.OrdinalIgnoreCase))
        {
            // 导入建档且未补全：给出与桌面 ResolveChangeEntryModeAsync 同语义的明确指引，
            // 而不是笼统的「仅已审批/已完成」——经办人需要知道先去补全。
            if (string.Equals(
                    application.SourceType, ChainTypeConstants.IMPORTED_ARCHIVE, StringComparison.OrdinalIgnoreCase)
                && application.DataCompletedAt is null)
            {
                return Result.Failure<Application>(
                    ErrorCodes.INVALID_TRANSITION,
                    "该档案为导入建档且尚未完成数据补全，请先补全档案信息后再办理动态管理业务");
            }

            return Result.Failure<Application>(
                ErrorCodes.INVALID_TRANSITION,
                $"档案当前状态为{ApplicationQueryService.ToStatusText(status)}，仅已审批/已完成档案可办理动态管理业务");
        }

        return Result.Success(application);
    }

    private static Result? ValidateMemberOperations(
        IReadOnlyList<FamilyMember> members,
        FamilyMember? head,
        IReadOnlyList<MemberAddRequest> additions,
        IReadOnlyList<MemberRemoveRequest> removals,
        IReadOnlyList<MemberModifyRequest> modifications)
    {
        var duplicateIdCards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var addition in additions)
        {
            var name = addition.Name?.Trim() ?? string.Empty;
            var idCard = addition.IdCard?.Trim() ?? string.Empty;
            if (name.Length == 0 || idCard.Length == 0)
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, "新增成员必须填写姓名与身份证号");
            }

            if (!IdCardValidator.IsValid(idCard))
            {
                return Result.Failure(
                    ErrorCodes.INVALID_ID_CARD, $"新增成员 {name} 的身份证号不合法");
            }

            if (members.Any(m => string.Equals(m.IdCard, idCard, StringComparison.OrdinalIgnoreCase))
                || !duplicateIdCards.Add(idCard))
            {
                return Result.Failure(
                    ErrorCodes.DUPLICATE_ID_CARD, $"新增成员 {name} 的身份证号已在本户或本次新增清单中存在");
            }

            if (string.IsNullOrWhiteSpace(addition.RelationshipToHead))
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, $"新增成员 {name} 未选择与户主关系");
            }

            if (IsHeadRelationship(addition.RelationshipToHead))
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED,
                    $"新增成员 {name} 不能直接登记为户主，请使用「户主变更」办理");
            }

            // 成员类别声明（增员没有库内行可比对，必须由 MemberCategory 显式声明；缺省 SharedLiving）
            var requestedCategory = ResolveRequestedMemberCategory(addition.MemberCategory);
            if (requestedCategory is null)
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED,
                    $"新增成员 {name} 的成员类别取值不合法（仅支持 SharedLiving / Support）");
            }

            // 逐人增员原因：共同生活成员必填；赡养/抚养/扶养（SUPPORT）豁免——桌面
            // ApplicationFormViewModel.ValidationAndSubmit.cs L1212-1213 同口径（赡养行属
            // 「被赡养对象登记」，不构成家庭成员增员事由，ReasonCode/ReasonName 留空）。
            if (!string.Equals(
                    requestedCategory, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(addition.ReasonCode)
                    || string.IsNullOrWhiteSpace(addition.ReasonName)))
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, $"新增成员 {name} 未登记增员原因");
            }
        }

        foreach (var removal in removals)
        {
            var member = members.FirstOrDefault(m => m.Id == removal.MemberId);
            if (member is null)
            {
                return Result.Failure(
                    ErrorCodes.FAMILY_MEMBER_NOT_FOUND, "待减员成员不存在或已删除");
            }

            // 减员类别以库内行实际类别为准，与请求声明比对（不信任前端）：
            // 赡养行必须显式声明 Support 才放行；声明 Support 但实际不是赡养行同样拒绝。
            var requestedCategory = ResolveRequestedMemberCategory(removal.MemberCategory);
            if (IsSupport(member))
            {
                if (!string.Equals(
                        requestedCategory, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase))
                {
                    return Result.Failure(
                        ErrorCodes.VALIDATION_FAILED,
                        $"成员 {member.Name} 是赡养抚养扶养人，请以赡养类别（memberCategory=Support）提交减员");
                }
            }
            else if (string.Equals(
                requestedCategory, MemberCategoryConstants.SUPPORT, StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED,
                    $"成员 {member.Name} 不是赡养抚养扶养人，减员类别声明与实际不符");
            }

            if (head is not null && member.Id == head.Id)
            {
                return Result.Failure(
                    ErrorCodes.MEMBER_IS_HEAD, "户主不能直接减员，请先办理户主变更");
            }

            if (string.IsNullOrWhiteSpace(removal.ReasonCode)
                || string.IsNullOrWhiteSpace(removal.ReasonName))
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, $"减员成员 {member.Name} 未登记减员原因");
            }
        }

        foreach (var modification in modifications)
        {
            var member = members.FirstOrDefault(m => m.Id == modification.MemberId);
            if (member is null)
            {
                return Result.Failure(
                    ErrorCodes.FAMILY_MEMBER_NOT_FOUND, "待修改成员不存在或已删除");
            }

            if (IsSupport(member))
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED,
                    $"成员 {member.Name} 是赡养抚养扶养人，请在赡养人维护中处理");
            }

            if (string.IsNullOrWhiteSpace(modification.Reason))
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, $"成员 {member.Name} 未填写属性变更原因");
            }

            if (modification.RelationshipToHead is not null)
            {
                var isHead = (head is not null && member.Id == head.Id)
                             || ChangeManagementQueryService.IsHeadMember(member);
                if (!isHead && IsHeadRelationship(modification.RelationshipToHead))
                {
                    return Result.Failure(
                        ErrorCodes.VALIDATION_FAILED,
                        $"成员 {member.Name} 不能通过属性变更登记为户主，请使用「户主变更」办理");
                }

                if (isHead && !IsHeadRelationship(modification.RelationshipToHead))
                {
                    return Result.Failure(
                        ErrorCodes.VALIDATION_FAILED,
                        $"户主 {member.Name} 与户主关系不能通过属性变更修改");
                }
            }

            if (!HasAttributeChange(member, modification))
            {
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, $"成员 {member.Name} 未检测到属性变化");
            }
        }

        return null;
    }

    private static bool HasAttributeChange(FamilyMember member, MemberModifyRequest modification)
    {
        static bool Diff(string current, string? next)
            => next is not null && !string.Equals(current ?? string.Empty, next.Trim(), StringComparison.Ordinal);

        return Diff(member.RelationshipToHead, modification.RelationshipToHead)
               || Diff(member.HealthStatus, modification.HealthStatus)
               || Diff(member.EmploymentStatus, modification.EmploymentStatus)
               || Diff(member.WorkCapacity, modification.WorkCapacity)
               || Diff(member.Phone, modification.Phone)
               || Diff(member.WorkUnit, modification.WorkUnit)
               || Diff(member.EducationLevel, modification.EducationLevel)
               || Diff(member.MaritalStatus, modification.MaritalStatus)
               || Diff(member.PoliticalStatus, modification.PoliticalStatus);
    }

    private static FamilyMemberUpdateRequest BuildUpdateRequest(
        FamilyMember member,
        MemberModifyRequest modification)
        => new()
        {
            MemberId = member.Id,
            Name = member.Name,
            IdCard = member.IdCard,
            Relation = ValueOrCurrent(member.RelationshipToHead, modification.RelationshipToHead),
            Gender = member.Gender,
            Age = NewCosmos.Server.Services.ChangeManagementQueryService.ResolveAge(member),
            BirthDate = member.BirthDate == default ? null : member.BirthDate,
            Ethnicity = member.Ethnicity,
            Phone = ValueOrCurrent(member.Phone, modification.Phone),
            HukouType = member.HukouType,
            HukouAddress = member.HukouAddress,
            HomeProvince = member.HomeProvince,
            HomeCity = member.HomeCity,
            HomeDistrict = member.HomeDistrict,
            HomeTown = member.HomeTown,
            HomeVillage = member.HomeVillage,
            HomeAddress = member.HomeAddress,
            HukouProvince = member.HukouProvince,
            HukouCity = member.HukouCity,
            HukouDistrict = member.HukouDistrict,
            HukouTown = member.HukouTown,
            MaritalStatus = ValueOrCurrent(member.MaritalStatus, modification.MaritalStatus),
            EducationLevel = ValueOrCurrent(member.EducationLevel, modification.EducationLevel),
            PoliticalStatus = ValueOrCurrent(member.PoliticalStatus, modification.PoliticalStatus),
            HealthStatus = ValueOrCurrent(member.HealthStatus, modification.HealthStatus),
            HasSevereIllness = member.HasSevereIllness,
            HasDisability = member.IsDisabled || member.IsSevereDisability,
            DisabilityType = member.DisabilityType,
            DisabilityLevel = member.DisabilityLevel,
            DisabilityCertificateNo = member.DisabilityCertificateNo,
            DiseaseCategory = member.DiseaseCategory,
            DiseaseName = member.DiseaseName,
            SecondaryDiseaseName = member.SecondaryDisease,
            DiseaseCode = member.DiseaseCode,
            IsSevereDisease = member.IsSevereDisease,
            MedicalSelfPaid12m = member.MedicalSelfPaid12m,
            IsLaborExempt = member.IsLaborExempt,
            IsHouseholdHead = member.IsApplicant || member.IsHouseholdHead,
            MemberCategory = member.MemberCategory,
            EmploymentStatus = ValueOrCurrent(member.EmploymentStatus, modification.EmploymentStatus),
            WorkUnit = ValueOrCurrent(member.WorkUnit, modification.WorkUnit),
            MainIncomeSource = member.MainIncomeSource,
            AnnualIncome = member.AnnualIncome,
            WorkCapacity = ValueOrCurrent(member.WorkCapacity, modification.WorkCapacity),
            MonthlyIncomeCapacity = member.MonthlyIncomeCapacity,
            FamilySize = member.SupporterFamilySize,
            PersonType = member.PersonType,
            AnnualSupportFee = member.AnnualSupportFee,
            MonthlySupportFee = member.MonthlySupportFee,
            SupportMonths = member.SupportMonths,
            IsSupportAbility = member.IsSupportAbility,
            UpdatedBy = string.Empty
        };

    private static string ValueOrCurrent(string current, string? next)
        => next is null ? current : next.Trim();

    private static string NormalizeGender(string? value) => value?.Trim() switch
    {
        "Male" or "M" or "男" => "男",
        "Female" or "F" or "女" => "女",
        var other => other ?? string.Empty
    };

    private static bool IsSupport(FamilyMember member)
        => string.Equals(
            member.MemberCategory, MemberCategoryConstants.SUPPORT,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 请求声明的成员类别：缺省/空 = SharedLiving（旧客户端行为，保持兼容）；显式值经
    /// <see cref="MemberCategoryHelper.Normalize"/> 归一（接受代码值与中文显示值），
    /// 只放行 SharedLiving / Support；其余取值（含 HouseholdHead/户主）返回 null 由调用方拒绝。
    /// 增员没有库内行可比对，类别只能来自该声明——不允许服务端按关系/姓名猜。
    /// </summary>
    private static string? ResolveRequestedMemberCategory(string? memberCategory)
    {
        if (string.IsNullOrWhiteSpace(memberCategory))
        {
            return MemberCategoryConstants.SHARED_LIVING;
        }

        var normalized = MemberCategoryHelper.Normalize(memberCategory.Trim());
        return normalized is MemberCategoryConstants.SHARED_LIVING or MemberCategoryConstants.SUPPORT
            ? normalized
            : null;
    }

    private static bool IsHeadRelationship(string? relationship)
        => (relationship ?? string.Empty).Trim() switch
        {
            "Head" or "户主" or "本人" or "本人/户主" => true,
            _ => false
        };

    // ───────────────────────────── 经济复核（停旧建新） ─────────────────────────────

    /// <summary>
    /// 经济复核旧值快照：进入 Review 模式时按**表单加载时刻**固化，**落库持久化**。
    /// <para>
    /// 已固化过则原样返回、**不重新抓**——Step5 分类判定会覆写
    /// <c>classification_result</c> / <c>total_guarantee_amount</c>，重抓会把覆写后的值
    /// 当成旧值 → <c>needRebuild</c> 恒判「无变化」→ 该停旧建新的不停。
    /// </para>
    /// </summary>
    public static async Task<Result<EconomicReviewSnapshotDto>> GetEconomicReviewSnapshotAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        EconomicReviewSnapshotStore snapshots,
        ILoggerService logger,
        int userId,
        long applicationId,
        CancellationToken ct = default)
    {
        try
        {
            var scopeFailure = await EnsureInScopeAsync(
                database, dataScope, logger, userId, applicationId, ct);
            if (scopeFailure is not null)
            {
                return Result.Failure<EconomicReviewSnapshotDto>(
                    scopeFailure.ErrorCode!, scopeFailure.Message!);
            }

            var existingResult = await snapshots.FindAsync(applicationId, ct);
            if (existingResult.IsFailure)
            {
                return Result.Failure<EconomicReviewSnapshotDto>(
                    existingResult.ErrorCode!,
                    existingResult.Message ?? "经济复核旧值快照无法读取（表可能未迁移，请先执行 Migrations/011）");
            }

            if (existingResult.Value is { } existing)
            {
                return Result.Success(existing);
            }

            var appResult = await LoadChangeableApplicationAsync(database, applicationId, ct);
            if (appResult.IsFailure)
            {
                return Result.Failure<EconomicReviewSnapshotDto>(
                    appResult.ErrorCode!, appResult.Message!);
            }

            var snapshot = ToSnapshot(appResult.Value!);
            var saveResult = await snapshots.SaveAsync(applicationId, snapshot, ct);
            if (saveResult.IsFailure)
            {
                return Result.Failure<EconomicReviewSnapshotDto>(
                    saveResult.ErrorCode!,
                    saveResult.Message ?? "经济复核旧值快照无法固化（表可能未迁移，请先执行 Migrations/011）");
            }

            return Result.Success(snapshot);
        }
        catch (Exception ex)
        {
            logger.Error($"经济复核快照异常: ApplicationId={applicationId}, {ex.Message}");
            return Result.Failure<EconomicReviewSnapshotDto>(ErrorCodes.DB_QUERY_ERROR, ex.Message);
        }
    }

    /// <summary>
    /// 提交经济复核：<c>New*</c> 从档案现值读（Step3 经济 / Step5 分类已由表单落库），
    /// <c>Old*</c> 以服务端持久化快照为准（前端回传的仅作快照缺失兜底）——
    /// 分类 / 保障金 / 停保任一变化即由 Core 判定停旧建新（<c>ChainType=CategoryRebuild</c>），
    /// 与桌面端同口径；提交成功后清除快照，下次复核重新固化。
    /// </summary>
    public static async Task<Result<ChangeOperationResultDto>> EconomicReviewAsync(
        IDatabaseService database,
        DataScopeFilterBuilder dataScope,
        IChangeService changes,
        EconomicReviewSnapshotStore snapshots,
        ILoggerService logger,
        int userId,
        string operatorName,
        long applicationId,
        EconomicReviewRequest request,
        CancellationToken ct = default)
    {
        try
        {
            var scopeFailure = await EnsureInScopeAsync(
                database, dataScope, logger, userId, applicationId, ct);
            if (scopeFailure is not null)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    scopeFailure.ErrorCode!, scopeFailure.Message!);
            }

            // 旧值以服务端持久化快照为准（防篡改、防刷新后重抓到覆写后值）；
            // 快照缺失时才退回前端回传值（兼容快照表迁移前发起的复核）。
            var persistedResult = await snapshots.FindAsync(applicationId, ct);
            if (persistedResult.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    persistedResult.ErrorCode!,
                    persistedResult.Message ?? "经济复核旧值快照无法读取（表可能未迁移，请先执行 Migrations/011）");
            }

            var old = persistedResult.Value ?? request.Old;
            if (old is null || old.Income is null)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    ErrorCodes.VALIDATION_FAILED,
                    "缺少经济复核旧值快照，请刷新页面后重新进入复核");
            }

            var appResult = await LoadChangeableApplicationAsync(database, applicationId, ct);
            if (appResult.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    appResult.ErrorCode!, appResult.Message!);
            }

            var oldApp = appResult.Value!;

            // 复核工作新档（第一次进入/保存时创建，旧档保持只读）：
            // New* 取工作新档最终态；只要草稿相对旧档存在业务数据差异就强制停旧建新。
            var draftId = 0L;
            var draftLookup = await database.QuerySingleAsync<long?>(
                @"SELECT id FROM nc_biz_applications
                  WHERE original_application_id = $1 AND chain_type = $2
                    AND status = 'Draft' AND deleted_at IS NULL
                  ORDER BY id DESC LIMIT 1",
                ct, applicationId, ChainTypeConstants.CATEGORY_REBUILD);
            if (draftLookup.IsFailure)
            {
                return Result.Failure<ChangeOperationResultDto>(
                    draftLookup.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    draftLookup.Message ?? "查询复核工作新档失败");
            }
            if (draftLookup.Value is > 0)
            {
                draftId = draftLookup.Value.Value;
            }

            var valueSource = oldApp;
            if (draftId > 0)
            {
                var draftRow = await database.QuerySingleAsync<Application>(
                    $"SELECT {ApplicationColumns.Full} FROM nc_biz_applications WHERE id = $1 AND deleted_at IS NULL",
                    ct, draftId);
                if (draftRow.IsFailure || draftRow.Value is null)
                {
                    return Result.Failure<ChangeOperationResultDto>(
                        draftRow.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                        draftRow.Message ?? "复核工作新档不存在");
                }
                valueSource = draftRow.Value;
            }

            var draftDiffers = draftId > 0
                && (valueSource.ClassificationResult != oldApp.ClassificationResult
                    || valueSource.IsEligible != oldApp.IsEligible
                    || valueSource.TotalGuaranteeAmount != oldApp.TotalGuaranteeAmount
                    || valueSource.HouseholdMonthlyGuaranteeAmount != oldApp.HouseholdMonthlyGuaranteeAmount
                    || valueSource.ClassifiedSubsidyAmount != oldApp.ClassifiedSubsidyAmount
                    || valueSource.FamilySize != oldApp.FamilySize
                    || valueSource.TotalAnnualIncome != oldApp.TotalAnnualIncome
                    || valueSource.TotalFamilyIncome != oldApp.TotalFamilyIncome
                    || valueSource.PerCapitaAnnualIncome != oldApp.PerCapitaAnnualIncome
                    || valueSource.PerCapitaIncome != oldApp.PerCapitaIncome
                    || valueSource.RigidExpenditure != oldApp.RigidExpenditure
                    || valueSource.WorkIncomeTotal != oldApp.WorkIncomeTotal
                    || valueSource.BusinessIncomeTotal != oldApp.BusinessIncomeTotal
                    || valueSource.PropertyIncomeTotal != oldApp.PropertyIncomeTotal
                    || valueSource.TransferIncomeTotal != oldApp.TransferIncomeTotal
                    || valueSource.OtherIncomeTotal != oldApp.OtherIncomeTotal
                    || valueSource.AlimonyIncome != oldApp.AlimonyIncome
                    || valueSource.LandIncomeTotal != oldApp.LandIncomeTotal
                    || valueSource.SubsidyTotal != oldApp.SubsidyTotal);

            // 复核模式 Step4 调查表也可编辑：调查表相对旧档有任何内容差异同样必须停旧建新。
            if (draftId > 0 && !draftDiffers)
            {
                const string surveySql = @"SELECT id, application_id, survey_date, surveyor_name,
                        surveyor_organization, respondent_name, respondent_relation, application_reason,
                        application_reason_detail, survey_conclusion, survey_notes,
                        created_at, updated_at, deleted_at
                    FROM nc_biz_household_surveys
                    WHERE application_id = $1 AND deleted_at IS NULL
                    ORDER BY id DESC LIMIT 1";
                var oldSurveyResult = await database.QuerySingleAsync<HouseholdSurvey?>(surveySql, ct, applicationId);
                var draftSurveyResult = await database.QuerySingleAsync<HouseholdSurvey?>(surveySql, ct, draftId);
                if (oldSurveyResult.IsSuccess && draftSurveyResult.IsSuccess)
                {
                    var os = oldSurveyResult.Value;
                    var ds = draftSurveyResult.Value;
                    if ((os is null) != (ds is null))
                    {
                        draftDiffers = true;
                    }
                    else if (os is not null && ds is not null
                        && (os.SurveyDate != ds.SurveyDate
                            || !string.Equals(os.SurveyorName ?? string.Empty, ds.SurveyorName ?? string.Empty, StringComparison.Ordinal)
                            || !string.Equals(os.SurveyorOrganization ?? string.Empty, ds.SurveyorOrganization ?? string.Empty, StringComparison.Ordinal)
                            || !string.Equals(os.RespondentName ?? string.Empty, ds.RespondentName ?? string.Empty, StringComparison.Ordinal)
                            || !string.Equals(os.RespondentRelation ?? string.Empty, ds.RespondentRelation ?? string.Empty, StringComparison.Ordinal)
                            || !string.Equals(os.ApplicationReason ?? string.Empty, ds.ApplicationReason ?? string.Empty, StringComparison.Ordinal)
                            || !string.Equals(os.ApplicationReasonDetail ?? string.Empty, ds.ApplicationReasonDetail ?? string.Empty, StringComparison.Ordinal)
                            || !string.Equals(os.SurveyConclusion ?? string.Empty, ds.SurveyConclusion ?? string.Empty, StringComparison.Ordinal)
                            || !string.Equals(os.SurveyNotes ?? string.Empty, ds.SurveyNotes ?? string.Empty, StringComparison.Ordinal)))
                    {
                        draftDiffers = true;
                    }
                }
            }

            var result = await changes.ExecuteEconomicReviewAsync(new EconomicReviewContext
            {
                ApplicationId = applicationId,
                ForceRebuild = draftDiffers,
                WorkingDraftId = draftId,

                // New*：复核工作新档最终态（无草稿时回退旧档现值）
                NewTotalFamilyIncome = valueSource.TotalFamilyIncome,
                NewPerCapitaIncome = valueSource.PerCapitaIncome,
                NewTotalAnnualIncome = valueSource.TotalAnnualIncome,
                NewPerCapitaAnnualIncome = valueSource.PerCapitaAnnualIncome,
                NewRigidExpenditure = valueSource.RigidExpenditure,
                NewFamilySize = valueSource.FamilySize,

                ReviewReason = string.IsNullOrWhiteSpace(request.ReviewReason)
                    ? "经济复核"
                    : request.ReviewReason.Trim(),
                OperatorName = operatorName,
                IsFamilyCorrection = request.IsFamilyCorrection,

                // Old*：进入复核模式时固化的加载时刻快照
                OldFamilySize = old.FamilySize,
                OldTotalFamilyIncome = old.TotalFamilyIncome,
                OldTotalAnnualIncome = old.TotalAnnualIncome,
                OldPerCapitaIncome = old.PerCapitaIncome,
                OldPerCapitaAnnualIncome = old.PerCapitaAnnualIncome,
                OldRigidExpenditure = old.RigidExpenditure,
                OldClassification = old.Classification,
                OldGuaranteeAmount = old.TotalGuaranteeAmount,
                OldHouseholdMonthlyGuaranteeAmount = old.HouseholdMonthlyGuaranteeAmount,
                OldClassifiedSubsidyAmount = old.ClassifiedSubsidyAmount,
                OldCaregiverSubsidyAmount = old.CaregiverSubsidyAmount,
                OldIsEligible = old.IsEligible,
                OldComponents = new IncomeComponentValues
                {
                    WorkIncomeTotal = old.Income.WorkIncomeTotal,
                    BusinessIncomeTotal = old.Income.BusinessIncomeTotal,
                    PropertyIncomeTotal = old.Income.PropertyIncomeTotal,
                    TransferIncomeTotal = old.Income.TransferIncomeTotal,
                    OtherIncomeTotal = old.Income.OtherIncomeTotal,
                    RigidExpenditure = old.Income.RigidExpenditure,
                    AlimonyIncome = old.Income.AlimonyIncome,
                    LandIncomeTotal = old.Income.LandIncomeTotal,
                    SubsidyTotal = old.Income.SubsidyTotal
                }
            }, ct);

            var mapped = MapChangeResult(result, "经济复核失败");
            if (mapped.IsSuccess)
            {
                // 复核完成 → 清除旧值快照；仅未停旧建新（草稿未转正）时清理工作新档
                await snapshots.ClearAsync(applicationId, ct);
                if (draftId > 0 && !(result.Value?.Rebuilt ?? false))
                {
                    await database.ExecuteNonQueryAsync(
                        @"UPDATE nc_biz_applications
                          SET deleted_at = NOW(), is_working_draft = FALSE, updated_at = NOW()
                          WHERE id = $1 AND status = 'Draft' AND deleted_at IS NULL",
                        ct, draftId);
                }
            }

            return mapped;
        }
        catch (Exception ex)
        {
            logger.Error($"经济复核异常: ApplicationId={applicationId}, {ex.Message}");
            return Result.Failure<ChangeOperationResultDto>(ErrorCodes.DB_QUERY_ERROR, ex.Message);
        }
    }

    /// <summary>按表单加载时刻固化旧值快照（收入分项取主表口径：前六项月值、后三项年值）。</summary>
    private static EconomicReviewSnapshotDto ToSnapshot(Application app) => new(
        app.FamilySize,
        app.TotalFamilyIncome,
        app.PerCapitaIncome,
        app.TotalAnnualIncome,
        app.PerCapitaAnnualIncome,
        app.RigidExpenditure,
        app.TotalGuaranteeAmount,
        app.HouseholdMonthlyGuaranteeAmount,
        app.ClassifiedSubsidyAmount,
        app.CaregiverSubsidyAmount,
        app.ClassificationResult ?? string.Empty,
        app.IsEligible,
        new EconomicReviewIncomeSnapshot(
            app.WorkIncomeTotal,
            app.BusinessIncomeTotal,
            app.PropertyIncomeTotal,
            app.TransferIncomeTotal,
            app.OtherIncomeTotal,
            app.RigidExpenditure,
            app.AlimonyIncome,
            app.LandIncomeTotal,
            app.SubsidyTotal));

    private static Result<ChangeOperationResultDto> MapChangeResult(
        Result<ChangeResult> result,
        string fallbackMessage)
    {
        if (result.IsFailure || result.Value is null || !result.Value.IsSuccess)
        {
            return Result.Failure<ChangeOperationResultDto>(
                result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                result.Message ?? fallbackMessage);
        }

        return Result.Success(MapChangeResultValue(result.Value));
    }

    private static ChangeOperationResultDto MapChangeResultValue(ChangeResult value)
        => new(
            value.ChangeId,
            value.IsSuccess,
            value.OldClassification,
            ClassificationConstants.ConvertFromCode(value.OldClassification),
            value.NewClassification,
            ClassificationConstants.ConvertFromCode(value.NewClassification),
            value.OldGuaranteeAmount,
            value.NewGuaranteeAmount,
            value.TriggeredGracePeriod,
            value.TriggeredStop,
            value.Rebuilt,
            value.NewApplicationId);

    private static DateTime? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTime.TryParseExact(
            value.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var date)
            ? date.Date
            : null;
    }

    private static bool TryParseTime(string? value, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var formats = new[] { @"hh\:mm", @"hh\:mm\:ss", @"h\:mm", @"h\:mm\:ss" };
        return TimeSpan.TryParseExact(
            value.Trim(),
            formats,
            CultureInfo.InvariantCulture,
            out time);
    }
}
