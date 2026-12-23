namespace NewCosmos.Server.Contracts;

#region 保障对象动态管理：查询

/// <summary>动态管理在享对象列表（分页）。</summary>
public sealed record ChangeManagementListResponse(
    IReadOnlyList<ChangeManagementListItemDto> Items,
    int PageIndex,
    int PageSize,
    long TotalCount,
    int TotalPages);

/// <summary>在享对象列表项。身份证统一脱敏；金额为 Core 已落库结果，前端不重算。</summary>
public sealed record ChangeManagementListItemDto(
    long ApplicationId,
    string ApplicationNo,
    string ApplicantName,
    string ApplicantIdCardMasked,
    string Town,
    string Village,
    string Classification,
    string ClassificationName,
    int FamilySize,
    decimal HouseholdMonthlyGuaranteeAmount,
    decimal TotalGuaranteeAmount,
    decimal PerCapitaAnnualIncome,
    string Status,
    string StatusText,
    DateTime? GracePeriodEndDate,
    int? GracePeriodMonths,
    int? GraceDaysLeft);

/// <summary>
/// 动态管理筛选与表单选项：乡镇/分类来自当前数据范围内的在享对象；
/// 其余字典项来自 nc_dict_items（增/减员原因、死亡原因、家庭关系等），不在代码里复制业务清单。
/// </summary>
public sealed record ChangeManagementFiltersResponse(
    IReadOnlyList<string> Towns,
    IReadOnlyList<ChangeClassificationOptionDto> Classifications,
    IReadOnlyList<ChangeDictOptionDto> DeathReasons,
    IReadOnlyList<ChangeDictOptionDto> MemberAddReasons,
    IReadOnlyList<ChangeDictOptionDto> MemberRemoveReasons,
    IReadOnlyList<ChangeDictOptionDto> Relationships,
    IReadOnlyList<ChangeDictOptionDto> HealthStatuses,
    IReadOnlyList<ChangeDictOptionDto> EmploymentStatuses,
    IReadOnlyList<ChangeDictOptionDto> EducationLevels,
    IReadOnlyList<ChangeDictOptionDto> MaritalStatuses,
    IReadOnlyList<ChangeDictOptionDto> PoliticalStatuses,
    IReadOnlyList<ChangeDictOptionDto> LaborAbilities,
    IReadOnlyList<ChangeDictOptionDto> HukouTypes,
    IReadOnlyList<ChangeDictOptionDto> MemberCategories,
    IReadOnlyList<ChangeDictOptionDto> Genders);

public sealed record ChangeClassificationOptionDto(string Code, string Name);

public sealed record ChangeDictOptionDto(string Code, string Name);

/// <summary>选中户详情：档案摘要 + 共同生活成员 + 渐退期 + 本月已办提示 + 入口可用性。</summary>
public sealed record ChangeManagementDetailDto(
    long ApplicationId,
    string ApplicationNo,
    string ApplicantName,
    string ApplicantIdCard,
    string ApplicantIdCardMasked,
    string ApplicantPhone,
    string Gender,
    string HukouType,
    string HukouTypeName,
    string Town,
    string Village,
    string Address,
    string Classification,
    string ClassificationName,
    string Status,
    string StatusText,
    bool IsStopped,
    int FamilySize,
    decimal HouseholdMonthlyGuaranteeAmount,
    decimal ClassifiedSubsidyAmount,
    decimal CaregiverSubsidyAmount,
    decimal TotalGuaranteeAmount,
    decimal TotalAnnualIncome,
    decimal PerCapitaAnnualIncome,
    decimal TotalFamilyIncome,
    decimal PerCapitaIncome,
    decimal? SubsistenceStandard,
    DateTime? FirstApprovedAt,
    DateTime? CreatedAt,
    bool CanManage,
    bool CanChangeMember,
    bool CanChangeHead,
    bool CanHouseholdDeath,
    bool CanGraceConfirm,
    bool CanVerifyStop,
    ChangeMonthlyFlagsDto Monthly,
    ChangeGraceInfoDto? Grace,
    ChangeHeadInfoDto Head,
    IReadOnlyList<ChangeMemberDto> Members,
    /// <summary>导入库建档未补全（source_type=imported_archive 且 data_completed_at 为空）：须先完成数据补全再办变更。</summary>
    bool CompletionRequired = false);

/// <summary>本月已办理提示（口径同旧版 ChangeViewModel：FundChange+经济复核 / 成员类 / 户主变更 / 户主死亡）。</summary>
public sealed record ChangeMonthlyFlagsDto(
    bool EconomicReviewDone,
    bool MemberChangeDone,
    bool HeadChangeDone,
    bool HeadDeathDone);

/// <summary>当前在效渐退期（无则详情 grace 为 null）。</summary>
public sealed record ChangeGraceInfoDto(
    long Id,
    int? Months,
    DateTime? StartDate,
    DateTime? EndDate,
    string OriginalClassification,
    string OriginalClassificationName,
    decimal? OriginalGuaranteeAmount,
    decimal? GraceGrantAmount,
    int? DaysLeft,
    bool IsActive);

public sealed record ChangeHeadInfoDto(
    long MemberId,
    string Name,
    string IdCard,
    string IdCardMasked,
    bool IsVirtual);

/// <summary>共同生活成员行（已排除赡养人与已登记死亡成员）。</summary>
public sealed record ChangeMemberDto(
    long Id,
    string Name,
    string IdCard,
    string IdCardMasked,
    string Relationship,
    string RelationshipText,
    string Gender,
    /// <summary>性别显示名（男/女）。服务端 DictValueMapper 生成，前端不要再用裸 gender 兜底。</summary>
    string GenderText,
    int? Age,
    DateTime? BirthDate,
    string HealthStatus,
    string HealthStatusText,
    string EmploymentStatus,
    string EmploymentStatusText,
    string WorkCapacity,
    string WorkCapacityText,
    string Phone,
    string WorkUnit,
    string EducationLevel,
    string EducationLevelText,
    string MaritalStatus,
    string MaritalStatusText,
    string PoliticalStatus,
    string PoliticalStatusText,
    string MemberCategory,
    string MemberCategoryText,
    bool IsHouseholdHead,
    bool IsApplicant,
    bool IsSupport);

/// <summary>变更历史行。</summary>
public sealed record ChangeHistoryItemDto(
    long Id,
    string ChangeNo,
    string ChangeType,
    string ChangeTypeDisplay,
    string ChangeReason,
    string? ChangeReasonType,
    DateTime ChangeDate,
    string OperatorName,
    DateTime ChangedAt);

public sealed record ChangeHistoryResponse(IReadOnlyList<ChangeHistoryItemDto> Items);

#endregion

#region 保障对象动态管理：历史导入库待建档

/// <summary>
/// 历史导入库检索结果项（变更页双源搜索的"导入库"半边，口径同桌面版
/// IImportedArchiveService.SearchAsync）。身份证统一脱敏；
/// 已建档（来源行或同身份证命中）会返回 ExistingApplicationId 与状态，前端据此避免重复待建档。
/// </summary>
public sealed record ImportedArchiveItemDto(
    int Source,
    string SourceDisplay,
    string SourceTable,
    long SourceId,
    string ApplicantName,
    string ApplicantIdCardMasked,
    string Address,
    int FamilySize,
    decimal TotalAmount,
    string HukouType,
    string MatchedPersonInfo,
    string DerivedClassificationCode,
    string DerivedClassificationName,
    long? ExistingApplicationId,
    string? ExistingApplicationStatus,
    string? ExistingApplicationStatusText);

public sealed record ImportedArchiveSearchResponse(IReadOnlyList<ImportedArchiveItemDto> Items);

/// <summary>导入库建档并进入变更流程的请求（分类码为空时按导入库来源推导）。</summary>
public sealed record MigrateImportedArchiveRequest(string? ClassificationCode);

/// <summary>建档结果：ApplicationId 为当前库档案 ID；AlreadyExisted 表示此前已建档（幂等）。</summary>
public sealed record MigrateImportedArchiveResponse(
    long ApplicationId,
    bool AlreadyExisted,
    int MigratedMemberCount);

#endregion

#region 保障对象动态管理：写请求

/// <summary>户主变更：新户主必须是本户非户主共同生活成员。</summary>
public sealed record HeadChangeRequest(long NewHeadMemberId, string ChangeReason);

/// <summary>
/// 户主死亡变更。DeathDate/DeathTime 由前端日期时间控件拆出；
/// 单人户（无其他共同生活成员）忽略 NewHeadMemberId，走整户停止。
/// </summary>
public sealed record HouseholdDeathRequest(
    long? DeceasedHeadMemberId,
    long? NewHeadMemberId,
    string DeathDate,
    string DeathTime,
    string DeathReason,
    string? DeathCertificateNo);

/// <summary>渐退期确认：对当前在效渐退期确认/调整月数（1–12）。</summary>
public sealed record GraceConfirmRequest(int Months);

/// <summary>核验停止（拒绝配合核验工作）：只停不建新档。</summary>
public sealed record VerifyStopRequest(string? StopDate);

/// <summary>
/// 家庭成员变更：新增/减员/属性变更三路一起提交；逐人原因必填（SUPPORT 增员豁免，见下）。
/// 服务端先在同一事务内落成员行，再调 Core ExecuteMemberChangeAsync 重新认定并停旧建新。
/// <para>
/// 赡养行（member_category='Support'）的增/减经元素上的 <c>MemberCategory</c> 显式声明
/// （2026-11 赡养增减接管链）：不靠前端隐式映射，服务端按声明落 member_category 并与库内
/// 实际类别比对。缺省值保持旧客户端行为（增员=SharedLiving、减员须与库内类别一致才放行）。
/// </para>
/// </summary>
public sealed record MemberChangeRequest(
    string ChangeReason,
    IReadOnlyList<MemberAddRequest>? Additions,
    IReadOnlyList<MemberRemoveRequest>? Removals,
    IReadOnlyList<MemberModifyRequest>? Modifications,
    // 可选 Form：与成员变更同事务落库的整单表单块（members/supporters/economy/economicDetails/survey/
    // alimonyFamilySize）。提供时服务端按桌面 ExecuteMemberChangeSaveAsync 顺序：
    // 先在同一事务内保存成员/赡养人/经济明细并按表单现值重算收入，再调
    // ExecuteMemberChangeAsync 以重算后的 New* 重新认定、停旧建新、写变更记录。
    // 缺省（旧客户端/仅成员清单）沿用旧行为：只落成员行，经济沿用旧档汇总（按新人数重算人均）。
    ApplicationFormSaveRequest? Form = null,
    // 入口版本（GET /form 返回的 updatedAt 原值）：提交时与旧档当前 updated_at 比对，不一致即拒绝。
    string? EntryVersion = null);

/// <param name="MemberCategory">
/// 成员类别声明：缺省/空 = SharedLiving（旧客户端行为）；"Support" = 新增赡养抚养扶养行。
/// 取值经 <c>MemberCategoryHelper.Normalize</c> 归一（接受代码值与中文显示值），
/// 只放行 SharedLiving / Support，其余取值拒绝。增员没有库内行可比对，必须由该字段声明。
/// </param>
/// <param name="PersonType">赡养行：人员类型（赡养/抚养/扶养）；共同生活增员忽略。</param>
/// <param name="MonthlySupportFee">赡养行：月赡养费（元）。年费由服务端按 Core 口径派生，前端年费一律忽略。</param>
/// <param name="SupportMonths">赡养行：赡养月数（缺省 12）。</param>
/// <param name="SupporterFamilySize">赡养行：赡养人自家人口（缺省 1）。</param>
/// <param name="IsSupportAbility">赡养行：是否有赡养能力（分类特困「无义务人」判定输入；缺省 true）。</param>
public sealed record MemberAddRequest(
    string Name,
    string IdCard,
    string RelationshipToHead,
    string? Gender,
    int? Age,
    string? BirthDate,
    string? HealthStatus,
    string? Phone,
    string ReasonCode,
    string ReasonName,
    string? EventDate,
    string? Remark,
    string? MemberCategory = null,
    string? PersonType = null,
    decimal? MonthlySupportFee = null,
    int? SupportMonths = null,
    int? SupporterFamilySize = null,
    bool? IsSupportAbility = null);

/// <param name="MemberCategory">
/// 成员类别声明：缺省/空 = SharedLiving（旧客户端行为）。减员有库内行，服务端以库内实际类别为准、
/// 与本声明比对——行是 Support 而未声明 Support（或反之）一律拒绝，防止批量减员误删赡养行。
/// </param>
public sealed record MemberRemoveRequest(
    long MemberId,
    string ReasonCode,
    string ReasonName,
    string? EventDate,
    string? EventTime,
    string? Remark,
    string? MemberCategory = null);

/// <summary>
/// 属性变更（姓名/身份证/户主标识不在可改范围）：仅允许关系、健康、就业、劳动能力、
/// 联系方式、工作单位、文化程度、婚姻、政治面貌。逐人原因写入变更明细。
/// </summary>
public sealed record MemberModifyRequest(
    long MemberId,
    string? RelationshipToHead,
    string? HealthStatus,
    string? EmploymentStatus,
    string? WorkCapacity,
    string? Phone,
    string? WorkUnit,
    string? EducationLevel,
    string? MaritalStatus,
    string? PoliticalStatus,
    string Reason,
    string? Remark);

/// <summary>变更办理结果（金额/分类均为 Core 判定结果，前端只展示）。</summary>
public sealed record ChangeOperationResultDto(
    long ChangeId,
    bool IsSuccess,
    string OldClassification,
    string OldClassificationName,
    string NewClassification,
    string NewClassificationName,
    decimal OldGuaranteeAmount,
    decimal NewGuaranteeAmount,
    bool TriggeredGracePeriod,
    bool TriggeredStop,
    bool Rebuilt,
    long NewApplicationId);

/// <summary>渐退确认结果。</summary>
public sealed record GraceConfirmResultDto(
    bool Success,
    int Months,
    DateTime? StartDate,
    DateTime? EndDate);

/// <summary>
/// 恢复保障结果（已停保档案 → 在保）。状态机校验、stop_reason/stop_date 清空、审计留痕、
/// 业务日志与「其他困难人员台账」撤回全部由 Core <c>IApplicationStatusService.ResumeAsync</c> 完成，
/// Server 只做权限 + 数据范围 + 调用。
/// </summary>
public sealed record ResumeGuaranteeResponse(
    bool Success,
    long ApplicationId,
    /// <summary>
    /// 恢复后分类仍属**停保族**（归档终结停保：判定不合格/分类为停保类）——
    /// 不重新认定会出现「在保但分类为停保类」的脏口径，需引导先办经济状况复核。
    /// 对齐桌面 <c>ChangeViewModel.cs:1163-1168</c> 的分类护栏。
    /// </summary>
    bool NeedEconomicReview = false);

/// <summary>
/// 经济复核「覆写前收入分项」快照（主表口径：前六项月值、后三项年值）。
/// </summary>
public sealed record EconomicReviewIncomeSnapshot(
    decimal WorkIncomeTotal,
    decimal BusinessIncomeTotal,
    decimal PropertyIncomeTotal,
    decimal TransferIncomeTotal,
    decimal OtherIncomeTotal,
    decimal RigidExpenditure,
    decimal AlimonyIncome,
    decimal LandIncomeTotal,
    decimal SubsidyTotal);

/// <summary>
/// 经济复核「覆写前旧值」快照：进入 Review 模式时由服务端按**表单加载时刻**固化。
/// <para>
/// 必须在 Step5 分类判定落库**之前**取，否则 needRebuild 的分类/金额比较恒判「无变化」、
/// <c>nc_biz_change_records.old_*</c> 记假旧值——与桌面端 <c>_entryApplicationSnapshot</c> 同口径
/// （见 <c>EconomicReviewContext.Old*</c> 注释）。Web 的 classify 是独立端点且会先落库，
/// 因此快照只能在加载时刻由服务端固化并随接口返回，不能提交时再读库。
/// </para>
/// </summary>
public sealed record EconomicReviewSnapshotDto(
    int FamilySize,
    decimal TotalFamilyIncome,
    decimal PerCapitaIncome,
    decimal TotalAnnualIncome,
    decimal PerCapitaAnnualIncome,
    decimal RigidExpenditure,
    decimal TotalGuaranteeAmount,
    decimal HouseholdMonthlyGuaranteeAmount,
    decimal ClassifiedSubsidyAmount,
    decimal CaregiverSubsidyAmount,
    string Classification,
    bool IsEligible,
    EconomicReviewIncomeSnapshot Income);

/// <summary>
/// 提交经济复核：<c>New*</c> 由服务端从档案现值读取（Step3 经济、Step5 分类已落库），
/// 旧值**以服务端持久化快照为准**（防前端篡改/过期），<c>Old</c> 仅作快照缺失时的兜底。
/// </summary>
public sealed record EconomicReviewRequest(
    string? ReviewReason,
    bool IsFamilyCorrection,
    EconomicReviewSnapshotDto? Old = null);

#endregion
