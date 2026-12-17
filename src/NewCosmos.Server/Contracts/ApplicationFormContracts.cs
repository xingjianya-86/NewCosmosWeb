using System.Text.Json;
using System.Text.Json.Serialization;
using NewCosmos.Models.Entities;

namespace NewCosmos.Server.Contracts;

#region 低收入人口认定五步表单

/// <summary>
/// 表单基本信息（Step1）。字段名与 web/src/views/applications/form/types.ts 保持一致；
/// 主表没有 hukou_province/hukou_city 等**名称**列，只有 hukou_address 与
/// hukou_city_id/hukou_county_id/hukou_town_id/hukou_village_id；保存时名称合并进
/// hukou_address、并按名称解析 ID 写入，读取时由 Service 反解为省/市/区/镇/村 + 详细地址。
/// </summary>
public sealed record ApplicationFormBasicDto(
    string HukouType,
    string ApplicantName,
    string ApplicantIdCard,
    string Gender,
    string Ethnicity,
    string Phone,
    string HukouProvince,
    string HukouCity,
    string HukouDistrict,
    string HukouTown,
    string HukouVillage,
    string HukouDetailAddress,
    string Province,
    string City,
    string District,
    string Town,
    string Village,
    string Address,
    string BankName,
    string BankAccount,
    string DisabilityCardNo,
    string ApplicationReason,
    string ApplicationReasonDetail,
    string Remark,
    string EducationLevel,
    string MaritalStatus,
    string PoliticalStatus,
    string HealthStatus,
    string DiseaseName,
    string DisabilityType,
    string DisabilityLevel,
    decimal? MedicalSelfPaid12m,
    // 2026-11 地址级联/疾病补全：新增字段一律追加在末尾并带默认值，保持旧客户端反序列化兼容。
    // DiseaseCategory = 一级疾病（落 disease_name），SecondaryDiseaseName = 二级疾病（落 secondary_disease_name）。
    string? DiseaseCode = null,
    string? DiseaseCategory = null,
    string? SecondaryDiseaseName = null,
    bool IsSevereDisease = false);

/// <summary>家庭成员（Step2）。id=0 表示新增；birthDate 使用 yyyy-MM-dd。</summary>
public sealed record ApplicationFormMemberDto(
    long Id,
    string Name,
    string IdCard,
    string Relation,
    string Gender,
    string BirthDate,
    int? Age,
    string Ethnicity,
    string Phone,
    string HukouType,
    string HealthStatus,
    string EmploymentStatus,
    string WorkUnit,
    string MainIncomeSource,
    decimal? AnnualIncome,
    decimal? MonthlyIncomeCapacity,
    bool IsHouseholdHead,
    bool IsApplicant,
    string MemberCategory,
    bool HasDisability,
    string DisabilityType,
    string DisabilityLevel,
    string DiseaseName,
    bool IsSevereDisease,
    bool IsLaborExempt,
    string EducationLevel,
    string MaritalStatus,
    string PoliticalStatus,
    string HukouAddress,
    string HomeAddress,
    string DiseaseCategory,
    decimal? MedicalSelfPaid12m,
    string DisabilityCertificateNo,
    string PersonType,
    bool IsSingleRescue,
    string SelfCareAbility,
    // 2026-11 地址级联/疾病补全：追加在末尾并带默认值，保持旧客户端兼容。
    // 注意 DiseaseCategory=一级疾病（落 disease_name），DiseaseName=二级疾病（落 secondary_disease）；
    // 成员表没有 hukou_village 列，故这里也不提供 HukouVillage。
    string? DiseaseCode = null,
    string? SecondaryDiseaseName = null,
    string? HomeProvince = null,
    string? HomeCity = null,
    string? HomeDistrict = null,
    string? HomeTown = null,
    string? HomeVillage = null,
    string? HukouProvince = null,
    string? HukouCity = null,
    string? HukouDistrict = null,
    string? HukouTown = null);

/// <summary>
/// 赡养/抚养/扶养义务人（Step3）。
/// <para>
/// 新增字段一律放在末尾并带默认值，保持旧客户端（只传前 9 个字段）反序列化兼容。
/// </para>
/// <para>
/// 口径：AnnualSupportFee 为只读派生值，服务端按
/// <c>round(MonthlySupportFee × SupportMonths × AlimonyFamilySize, 2)</c> 重算并忽略前端传值；
/// AlimonyFamilySize 是**计赡养费人口**（独立于申请表家庭人口，可按依法应赡养人口人工核定，
/// 为空回退申请表 family_size）；本 DTO 的 FamilySize 字段承载该乘数。
/// 赡养人自家人口落在 nc_biz_family_members.family_size，经 SupporterFamilySize 读写，不参与计算。
/// </para>
/// <para>
/// 2026-11 赡养卡全量字段：个人信息/地址/健康残疾/就业收入与共同生活成员同口径。
/// 健康与残疾字段写 nc_biz_family_members 的 disease_*/disability_*/medical_self_paid_12m 列；
/// 疾病口径：DiseaseCategory = 一级疾病（落 disease_name/disease_category），
/// SecondaryDiseaseName = 二级疾病（落 secondary_disease），DiseaseCode 落 disease_code。
/// </para>
/// </summary>
public sealed record ApplicationFormSupporterDto(
    long Id,
    string Name,
    string IdCard,
    string Relation,
    string Gender,
    int? Age,
    decimal? AnnualSupportFee,
    decimal? MonthlySupportFee,
    bool IsSupportAbility,
    string? PersonType = null,
    decimal? MonthlyIncomeCapacity = null,
    int? SupportMonths = null,
    int? FamilySize = null,
    string? Phone = null,
    string? Address = null,
    // 2026-11 赡养卡补齐：以下字段均追加在末尾并带默认值，保持旧客户端反序列化兼容。
    string? Ethnicity = null,
    string? MaritalStatus = null,
    string? EducationLevel = null,
    string? PoliticalStatus = null,
    string? HukouType = null,
    string? HealthStatus = null,
    string? EmploymentStatus = null,
    string? WorkUnit = null,
    string? MainIncomeSource = null,
    string? HukouProvince = null,
    string? HukouCity = null,
    string? HukouDistrict = null,
    string? HukouTown = null,
    string? HomeProvince = null,
    string? HomeCity = null,
    string? HomeDistrict = null,
    string? HomeTown = null,
    string? HomeVillage = null,
    string? HomeAddress = null,
    string? DiseaseCode = null,
    string? DiseaseCategory = null,
    string? SecondaryDiseaseName = null,
    // 可空 bool：null = 旧客户端未传，服务端沿用旧值；false = 用户显式取消勾选。
    bool? IsSevereDisease = null,
    decimal? MedicalSelfPaid12m = null,
    string? DisabilityType = null,
    string? DisabilityLevel = null,
    string? DisabilityCertificateNo = null,
    // 赡养人自家人口（nc_biz_family_members.family_size，不参与年费计算）。
    int? SupporterFamilySize = null);

/// <summary>
/// 家庭经济收入（Step4）。月项：work/business/property/transfer/other/rigidExpenditure；
/// 年项：alimony/land/subsidy。total* 为服务端按 Core 公式重算后的只读汇总。
/// </summary>
public sealed record ApplicationFormEconomyDto(
    decimal? WorkIncome,
    decimal? BusinessIncome,
    decimal? PropertyIncome,
    decimal? TransferIncome,
    decimal? OtherIncome,
    decimal? AlimonyIncome,
    decimal? LandIncome,
    decimal? SubsidyTotal,
    decimal? RigidExpenditure,
    decimal? FamilyLandArea,
    decimal? SelfFarmedLandArea,
    decimal? SubleasedLandArea,
    decimal? ContractedLandArea,
    decimal TotalAnnualIncome,
    decimal TotalFamilyIncome,
    decimal PerCapitaAnnualIncome,
    decimal PerCapitaIncome);

/// <summary>入户调查（Step4）。</summary>
public sealed record ApplicationFormSurveyDto(
    string SurveyDate,
    string SurveyorName,
    string SurveyorOrganization,
    string ApplicationReason,
    string ApplicationReasonDetail,
    string SurveyNotes,
    string RespondentName,
    string RespondentRelation,
    string SurveyConclusion);

/// <summary>
/// 经济明细（Step3/Step4）。直接复用 Core 实体列表，字段名与前端 economicDetails 的花名册一致。
/// 土地确权归户表按组整包读写（组内 records/persons 一起保存）；null 表示旧客户端未携带该块，
/// 服务端沿用库内已保存的组，避免整表重写把确权数据清空。
/// </summary>
public sealed record ApplicationFormEconomicDetailsDto(
    List<LaborIncome>? LaborIncomes,
    List<BusinessIncome>? BusinessIncomes,
    List<PropertyIncome>? PropertyIncomes,
    List<TransferIncome>? TransferIncomes,
    List<OtherIncome>? OtherIncomes,
    List<Subsidy>? Subsidies,
    List<BreedingIncome>? BreedingIncomes,
    List<RigidExpenditure>? RigidExpenditures,
    List<FamilyProperty>? FamilyProperties,
    List<Vehicle>? Vehicles,
    List<Machinery>? Machineries,
    List<FinancialAsset>? FinancialAssets,
    List<LandRegistration>? LandRegistrations,
    [property: JsonConverter(typeof(LandConfirmationGroupsJsonConverter))]
    List<LandConfirmationGroup>? LandConfirmationGroups = null);

/// <summary>
/// 土地确权组列表转换器。
/// <para>
/// Core 的 <see cref="LandConfirmationGroup.Records"/> / <see cref="LandConfirmationGroup.Persons"/>
/// 是只读集合（仅 getter），System.Text.Json 默认不会向只读集合回填元素，直接反序列化会得到
/// 空组，保存时会把地块与人员静默丢掉。此转换器显式读取嵌套数组后逐个 Add，保证整包读写。
/// </para>
/// </summary>
public sealed class LandConfirmationGroupsJsonConverter : JsonConverter<List<LandConfirmationGroup>>
{
    public override List<LandConfirmationGroup>? Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("landConfirmationGroups 必须是数组");
        }

        using var document = JsonDocument.ParseValue(ref reader);
        var groups = new List<LandConfirmationGroup>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("土地确权组必须是对象");
            }

            groups.Add(ReadGroup(element, options));
        }

        return groups;
    }

    public override void Write(
        Utf8JsonWriter writer,
        List<LandConfirmationGroup> value,
        JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var group in value)
        {
            JsonSerializer.Serialize(writer, group, options);
        }
        writer.WriteEndArray();
    }

    private static LandConfirmationGroup ReadGroup(
        JsonElement element,
        JsonSerializerOptions options)
    {
        var group = new LandConfirmationGroup
        {
            Id = ReadInt64(element, "id"),
            GroupId = ReadInt32(element, "groupId"),
            ContractorName = ReadString(element, "contractorName"),
            VillageName = ReadString(element, "villageName"),
            DryFieldArea = ReadDouble(element, "dryFieldArea"),
            WetFieldArea = ReadDouble(element, "wetFieldArea"),
        };

        if (element.TryGetProperty("records", out var records)
            && records.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in records.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var record = item.Deserialize<LandConfirmationRecord>(options);
                if (record is not null)
                {
                    group.Records.Add(record);
                }
            }
        }

        if (element.TryGetProperty("persons", out var persons)
            && persons.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in persons.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var person = item.Deserialize<LandConfirmationPerson>(options);
                if (person is not null)
                {
                    group.Persons.Add(person);
                }
            }
        }

        return group;
    }

    private static string ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long ReadInt64(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Number
           && value.TryGetInt64(out var parsed)
            ? parsed
            : 0;

    private static int ReadInt32(JsonElement element, string name)
        => (int)ReadInt64(element, name);

    private static double ReadDouble(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Number
           && value.TryGetDouble(out var parsed)
            ? parsed
            : 0;
}

/// <summary>回访补录请求。applicantIdCard 由服务端从主表同源带出，不接受前端传入。</summary>
public sealed record ApplicationVisitCreateRequest(
    string? VisitAt,
    string? VisitBy,
    string? VisitResult,
    string? VisitRemark);

/// <summary>回访补录返回。</summary>
public sealed record ApplicationVisitCreatedResult(long Id);

/// <summary>
/// 分类判定结果（Step5）。金额与分类只由 Core IClassificationService 产出。
/// <para>
/// 2026-11 Step5 legacy 对齐：渐退期/能力鉴定/判定明细/分类施保/单人保/特困供养字段
/// 一律追加在末尾并带默认值，保持旧客户端反序列化兼容。
/// 渐退期只从 nc_biz_grace_periods 读取（主表没有渐退列）。
/// </para>
/// </summary>
public sealed record ApplicationFormClassificationDto(
    string ClassificationResult,
    string ClassificationText,
    bool IsEligible,
    string IneligibleReason,
    string DeterminationBasis,
    decimal? HouseholdMonthlyGuaranteeAmount,
    decimal? ClassifiedSubsidyAmount,
    decimal? CaregiverSubsidyAmount,
    decimal? TotalGuaranteeAmount,
    bool IsInGracePeriod,
    int? GracePeriodMonths,
    string GracePeriodEndDate,
    string? ClassifiedSubsidyTypes = null,
    int? ClassifiedSubsidyCount = null,
    decimal? ClassifiedSubsidyPerPersonAmount = null,
    List<string>? DeterminationDetails = null,
    bool NeedsSingleRescueDraft = false,
    List<FamilyMember>? SingleRescueMembers = null,
    string GracePeriodStartDate = "",
    decimal? OriginalGuaranteeAmount = null,
    string GracePeriodStatusText = "",
    decimal? GraceGrantAmount = null,
    bool? CapabilityEating = null,
    bool? CapabilityDressing = null,
    bool? CapabilityGettingInOutOfBed = null,
    bool? CapabilityUsingToilet = null,
    bool? CapabilityIndoorWalking = null,
    bool? CapabilityBathing = null,
    int? CapabilityCompletedItems = null,
    string? CapabilitySelfCareLevel = null,
    string? DestituteSupportType = null,
    long? SupportInstitutionId = null,
    string? SupportInstitutionName = null);

/// <summary>特困供养方式更新请求（Step5）：只写 destitute_support_type / support_institution_id。</summary>
public sealed record ApplicationFormSupportModeRequest(
    string? SupportType,
    long? InstitutionId);

/// <summary>供养机构选项（Step5）。</summary>
public sealed record ApplicationSupportInstitutionDto(
    long Id,
    string Name,
    string Address,
    string Phone,
    decimal BedFee,
    decimal CareFee,
    decimal TotalFee,
    int Capacity,
    int CurrentOccupancy);

/// <summary>完整表单回填模型。</summary>
public sealed record ApplicationFormDto(
    long Id,
    string ApplicationNo,
    string Status,
    string StatusText,
    int CurrentStep,
    ApplicationFormBasicDto Basic,
    IReadOnlyList<ApplicationFormMemberDto> Members,
    IReadOnlyList<ApplicationFormSupporterDto> Supporters,
    ApplicationFormEconomyDto Economy,
    ApplicationFormSurveyDto Survey,
    ApplicationFormClassificationDto Classification,
    ApplicationFormEconomicDetailsDto? EconomicDetails,
    List<Caregiver>? Caregivers,
    List<VisitRecord> VisitRecords,
    string? ApplicationType = null,
    string? RemoteMarker = null,
    string? RemoteMarkerText = null,
    // 数据补全模式（导入建档且 data_completed_at 为空）：分类与保障金是建档时从导入库带过来的
    // 历史在享值，**不因经济数据变动而重算**。前端据此禁用 Step5 分类认定
    //（服务端 ClassifyAsync 也会再拒一次，前端只是提示）。
    bool CompletionRequired = false,
    // 计赡养费人口（赡养费乘数；独立于申请表 FamilySize，为空时后端回退申请表家庭人口）。
    int? AlimonyFamilySize = null,
    // 入口版本（旧档 updated_at）：成员变更提交时回传做乐观并发校验，对齐桌面 _loadedUpdatedAt。
    DateTime? UpdatedAt = null);

/// <summary>
/// 表单保存请求。与响应用同一结构；保存端读取 basic/members/supporters/economy/survey/
/// economicDetails/caregivers，classification 块忽略（分类只能走 POST /classify，防止前端注入金额）。
/// visitRecords 只在 GET 返回，补录走 POST /api/applications/{id}/visits。
/// 各块为 null 表示本次不修改该块（更新时保留原值；新建时按空处理）。
/// ApplicationType 仅新建时生效（LowIncome / RemoteAssistance），更新时忽略。
/// </summary>
public sealed record ApplicationFormSaveRequest(
    long? Id,
    string? ApplicationNo,
    string? Status,
    string? StatusText,
    int? CurrentStep,
    ApplicationFormBasicDto? Basic,
    List<ApplicationFormMemberDto>? Members,
    List<ApplicationFormSupporterDto>? Supporters,
    ApplicationFormEconomyDto? Economy,
    ApplicationFormSurveyDto? Survey,
    ApplicationFormClassificationDto? Classification,
    ApplicationFormEconomicDetailsDto? EconomicDetails,
    List<Caregiver>? Caregivers,
    string? ApplicationType = null,
    // 计赡养费人口（赡养费乘数；null/0 = 未传，沿用已有值或回退申请表家庭人口）。
    int? AlimonyFamilySize = null,
    // 入口版本（进入页面时 GET /form 返回的 updated_at 原值）：提交时与当前 updated_at 比对，
    // 不一致拒绝，防止家庭信息修正/编辑家庭信息等原地保存入口覆盖他人并发修改。
    DateTime? UpdatedAt = null);

/// <summary>新建/保存草稿返回。</summary>
public sealed record ApplicationFormSaveResult(
    long Id,
    string ApplicationNo,
    /// <summary>
    /// 本次保存是否**完成了数据补全**（导入建档档案的首次补全落库）。
    /// 服务端在同一事务里做了两件事：`MarkDataCompletedAsync`（status=Approved、
    /// current_step=6、first_approved_at=created_at 过去式）+ `DeleteImportedFamilyByApplicationAsync`
    /// （删导入库源行，从源头杜绝重复建档）。前端据此提示并返回动态管理页——
    /// 补全是「把历史在享档案补进当前库」，不是新办业务，不进档案制作。
    /// </summary>
    bool CompletionCompleted = false,
    // 保存后的 updated_at：前端据此刷新入口版本，保证连续保存不会误报并发冲突。
    DateTime? UpdatedAt = null);

/// <summary>
/// 收入核算实时预览（只读、不落库）。保存链路同一 Core 口径，供 Step3 编辑时防抖刷新。
/// </summary>
public sealed record ApplicationIncomePreviewDto(
    decimal TotalAnnualIncome,
    decimal TotalFamilyIncome,
    decimal PerCapitaAnnualIncome,
    decimal PerCapitaIncome);

/// <summary>
/// 原因详情实时预览（只读、不落库）。按保存链路同一 Core 口径生成
/// 「家庭情况说明」，供 Step4 选择申请理由后自动填充。
/// </summary>
public sealed record ApplicationReasonPreviewDto(string ReasonDetail);

/// <summary>归档完成返回。</summary>
public sealed record ApplicationFormCompleteResult(string Status, int CurrentStep);

/// <summary>
/// 表单入口模式（query <c>mode</c>）白名单，与桌面 <c>FormOperationMode</c> 一一对应。
/// <para>未知值必须显式拒绝：拼错的模式名若被静默忽略，会按普通编辑打开，
/// 锁定矩阵与准入校验全部落空（已审批档案会被当成草稿编辑）。</para>
/// </summary>
public static class ApplicationFormModes
{
    /// <summary>经济复核（桌面 <c>FormOperationMode.Review</c>）：锁 Step1/2，放行 Step3/4/5。</summary>
    public const string Review = "review";

    /// <summary>
    /// 家庭信息修正（桌面 <c>ReviewWithFamilyCorrection</c>）：全步骤可编辑、仅锁申请人姓名/身份证，
    /// 仅限当前经济复核周期内的已审批档案。
    /// </summary>
    public const string FamilyCorrection = "family-correction";

    /// <summary>
    /// 编辑家庭信息（桌面 <c>EditFamilyInfo</c>）：与家庭信息修正同一锁定矩阵，无周期限制。
    /// </summary>
    public const string EditFamilyInfo = "edit-family-info";

    /// <summary>
    /// 家庭成员变更（桌面 <c>FormOperationMode.MemberChange</c>）：锁 Step1 户主，Step2 增删成员、
    /// Step3 经济可调，保存走 member-change 单事务链路（重算收入 → 重新认定 → 停旧建新）。
    /// </summary>
    public const string MemberChange = "member-change";

    /// <summary>是否为变更入口模式（区别于普通编辑与经济复核）。</summary>
    public static bool IsChangeEntry(string? mode)
        => string.Equals(mode, FamilyCorrection, StringComparison.Ordinal)
           || string.Equals(mode, EditFamilyInfo, StringComparison.Ordinal)
           || string.Equals(mode, MemberChange, StringComparison.Ordinal);

    /// <summary>
    /// 是否属于「动态管理变更流程模式」：经济复核 + 三个变更入口。
    /// 这些模式的表单读写都要求办理信息变更权限（CHANGE_MANAGE），对齐桌面
    /// <c>ChangeViewModel.EnsureChangeManagePermissionAsync</c>（各入口最前统一拦截）。
    /// </summary>
    public static bool IsChangeFlowMode(string? mode)
        => AllowsNonEditable(mode);

    /// <summary>
    /// 是否放行「非草稿档案」的写回（Core <c>UpdateAsync</c> 的 <c>allowNonEditable</c> 参数）。
    /// <para>四个模式都需要：经济复核要在 <c>Approved</c> 档案上写回 Step3 经济与 Step5 判定；
    /// 三个变更入口要写回全表单。家庭成员变更模式另有专用 member-change 端点，
    /// PUT/classify 直调会被服务层拒绝，避免把结构变化写进在保档案。</para>
    /// <para><b>必须与 <see cref="IsChangeEntry"/> 分开</b>——准入校验只对两个变更入口做
    ///（经济复核保持零准入现状），而写回放行三者都要。混用会让 <c>mode=review</c> 保存时
    /// 落到「仅草稿状态的申请可以保存」分支，已审批档案的经济数据存不进去，
    /// 整个经济复核流程卡死。</para>
    /// </summary>
    public static bool AllowsNonEditable(string? mode)
        => IsChangeEntry(mode) || string.Equals(mode, Review, StringComparison.Ordinal);

    /// <summary>是否为白名单内的已知模式（null = 未指定，按普通编辑处理）。</summary>
    public static bool IsKnown(string? mode)
        => mode is null or Review or FamilyCorrection or EditFamilyInfo or MemberChange;
}

#endregion
