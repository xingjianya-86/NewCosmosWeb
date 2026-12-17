using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Enums;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Domain.ArchiveManagement;
using NewCosmos.Services.Domain.AssetVerification;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.Domain.NearRelative;
using NewCosmos.Services.Domain.SocialAssistance;
using NewCosmos.Services.Domain.SpecialApproval;
using NewCosmos.Services.Domain.UserManagement;
using NewCosmos.Services.System;
using NewCosmos.Services.Utilities;
using ApplicationEntity = NewCosmos.Models.Entities.Application;

namespace NewCosmos.Services.Domain.ArchiveManagement;

/// <summary>
/// 档案字段装配（桌面端 + Web 端共用源）。
/// 由桌面端 ArchiveProductionViewModel 的字段字典装配抽取而来；数据读取仍走两端现有 Core 服务，
/// 只统一“取数 → 字段/表格/赡养人行”的装配口径，避免两端各维护一份。
/// </summary>
public sealed partial class ArchiveFieldBuilder
{
    private readonly IApplicationService _applicationService;
    private readonly IUserService _userService;
    private readonly IOrganizationService _organizationService;
    private readonly IDictCacheService _dictCacheService;
    private readonly ILoggerService _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly IFamilyMemberService _familyMemberService;
    private readonly ISupporterService _supporterService;
    private readonly ICaregiverService _caregiverService;
    private readonly IHouseholdSurveyService _householdSurveyService;
    private readonly IEconomicDetailService _economicDetailService;
    private readonly IGracePeriodService _gracePeriodService;
    private readonly IBusinessTimelineService _timelineService;
    private readonly ICapabilityAssessmentService _capabilityAssessmentService;
    private readonly IChangeService _changeService;
    private readonly IStandardConfigService _standardConfigService;
    private readonly IClassificationService _classificationService;
    private readonly IIncomeCalculationService _incomeCalculationService;

    private readonly int _userId;
    private readonly int _organizationId;
    private readonly string _operatorName;

    public ArchiveFieldBuilder(
        IApplicationService applicationService,
        IUserService userService,
        IOrganizationService organizationService,
        IDictCacheService dictCacheService,
        ILoggerService logger,
        IServiceProvider serviceProvider,
        IFamilyMemberService familyMemberService,
        ISupporterService supporterService,
        ICaregiverService caregiverService,
        IHouseholdSurveyService householdSurveyService,
        IEconomicDetailService economicDetailService,
        IGracePeriodService gracePeriodService,
        IBusinessTimelineService timelineService,
        ICapabilityAssessmentService capabilityAssessmentService,
        IChangeService changeService,
        IStandardConfigService standardConfigService,
        IClassificationService classificationService,
        IIncomeCalculationService incomeCalculationService,
        int userId,
        int organizationId,
        string operatorName)
    {
        _applicationService = applicationService;
        _userService = userService;
        _organizationService = organizationService;
        _dictCacheService = dictCacheService;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _familyMemberService = familyMemberService;
        _supporterService = supporterService;
        _caregiverService = caregiverService;
        _householdSurveyService = householdSurveyService;
        _economicDetailService = economicDetailService;
        _gracePeriodService = gracePeriodService;
        _timelineService = timelineService;
        _capabilityAssessmentService = capabilityAssessmentService;
        _changeService = changeService;
        _standardConfigService = standardConfigService;
        _classificationService = classificationService;
        _incomeCalculationService = incomeCalculationService;
        _userId = userId;
        _organizationId = organizationId;
        _operatorName = operatorName ?? string.Empty;
    }

    // 装配过程只写不读的展示属性（桌面端原 ViewModel 属性，Web 端无需展示）
    public string BusinessTypeDisplay { get; set; } = string.Empty;
    public string ApplicantName { get; set; } = string.Empty;
    public string ApplicantIdCard { get; set; } = string.Empty;
    public string FamilyInfo { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
    public bool HasBusinessData { get; set; }
    public bool IsReady { get; set; }
    public string DataSourceType { get; set; } = string.Empty;

    private string _currentBusinessType = string.Empty;
    private long? _currentBusinessId;
    private string _currentClassification = string.Empty;
    private string _currentStatus = string.Empty;
    private string _docClassification = string.Empty;
    private Dictionary<string, string> _fieldData = new(StringComparer.Ordinal);
    private List<Dictionary<string, string>> _tableData = new();
    private List<Dictionary<string, string>> _supporterTableData = new();
    private List<Dictionary<string, string>> _nearRelativePairs = new();

    private List<FamilyMember>? _cachedFamilyMembers;
    private List<Caregiver>? _cachedCaregivers;
    private HouseholdSurvey? _cachedHouseholdSurvey;
    private CapabilityAssessment? _cachedCapabilityAssessment;

    /// <summary>
    /// 装配完整字段快照。返回的 Fields/TableRows/SupporterTableData 与桌面端 ArchiveProductionViewModel 同口径。
    /// </summary>
    public async Task<ArchiveFieldBuildResult> BuildAsync(long applicationId, CancellationToken ct = default)
    {
        // Web Server 启动时不会预热字典缓存；共享 Builder 依赖 GetValue 输出中文，
        // 未预热会回退成英文 key（Han/Weak/Farming/Spouse 等）。桌面端已预热时这里为 no-op。
        await _dictCacheService.EnsureFreshAsync(ct);
        var ok = await LoadApplicationDataAsync(applicationId, ct);
        if (!ok)
        {
            return ArchiveFieldBuildResult.Failed();
        }
        return new ArchiveFieldBuildResult(
            _fieldData,
            _tableData,
            _supporterTableData,
            _nearRelativePairs,
            _docClassification,
            ApplicantName,
            ApplicantIdCard);
    }
    private async Task<bool> LoadApplicationDataAsync(long applicationId, CancellationToken ct)
    {
        LogBusiness("LoadApplicationDataAsync 开始", ("ApplicationId", applicationId.ToString()));
        StatusText = "正在查询申请记录...";

        // 10秒超时兜底，防止查询挂起卡死页面
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await _applicationService.GetByIdAsync(applicationId, cts.Token);
        if (result.IsFailure || result.Value == null)
        {
            LogBusiness("申请记录查询失败", ("ApplicationId", applicationId.ToString()), ("IsFailure", result.IsFailure.ToString()));
            return false;
        }

        LogBusiness("申请记录查询成功", ("ApplicationId", applicationId.ToString()), ("ApplicantName", result.Value.ApplicantName));
        var app = result.Value;

        StatusText = "正在获取经办人信息...";
        var civilAssistantName = await GetCivilAssistantNameAsync();
        var operatorIdentity = await GetOperatorIdentityAsync();
        LogBusiness("经办人信息获取完成", ("CivilAssistantName", civilAssistantName));

        StatusText = "正在获取机构信息...";
        var orgInfo = await GetOrganizationInfoAsync();
        LogBusiness("机构信息获取完成", ("OperatorUnitName", orgInfo.OperatorUnitName));

        _currentBusinessType = PrintBusinessTypes.FamilyApplication;
        _currentBusinessId = app.Id;
        // 模板选型/导航用档案自身分类（停保档的变更告知书、封面、目录靠它选中，禁止改旧分类）
        _currentClassification = app.ClassificationResult ?? "";
        _currentStatus = app.Status ?? "";

        // 文书内容用「复核前旧分类」：复核/停旧建新后新档分类是复核结论，
        // 文书（入户调查表标题、定期复核表享受类别、封面/目录、调查走访情况…）仍描述原救助身份
        StatusText = "正在解析文书分类...";
        _docClassification = await ResolveDocumentClassificationAsync(app, ct);

        BusinessTypeDisplay = "社会救助申请";
        DataSourceType = "社会救助申请";
        ApplicantName = app.ApplicantName;
        ApplicantIdCard = DataMasker.MaskIdCard(app.ApplicantIdCard);
        FamilyInfo = $"家庭成员 {app.FamilySize} 人";
        HasBusinessData = true;
        IsReady = true;

        // 构建地址信息
        StatusText = "正在构建地址信息...";
        LogBusiness("构建地址信息", ("Community", app.Community ?? ""));
        // 地址统一走文本级唯一入口（缺哪级补哪级、已含则跳过、清村后缀）。
        // 原实现 $"{app.Town}{app.Community}{app.Address}" 裸拼：address 列本身已是全地址时
        // 会重复叠加（实测 id=105 → 「柳树镇柞木村村民委员会林口县柳树镇柞木村委会」）。
        var fullAddress = AddressResolver.BuildAddressFromText(app.District, app.Town, app.Community, app.Address);
        LogBusiness("地址信息构建完成", ("FullAddress", fullAddress));

        StatusText = "正在构建字段数据...";
        LogBusiness("开始构建字段数据", ("ApplicationId", applicationId.ToString()));
        var landIncomeSituation = await BuildLandIncomeSituationAsync(app);
        var landIncomeSituationV2 = await BuildLandIncomeSituationAsync(app, includeLead: false);

        // 预加载经济明细（用于单人保、财产豁免、申请理由等字段）
        Services.Domain.SocialAssistance.EconomicDetailData? economicDetail = null;
        try
        {
            var econService = _serviceProvider.GetRequiredService<IEconomicDetailService>();
            var detailResult = await econService.LoadAllAsync(app.Id, ct);
            if (detailResult.IsSuccess)
                economicDetail = detailResult.Value;
        }
        catch (Exception ex)
        {
            _logger.Warn($"预加载经济明细失败: {ex.Message}");
        }

        // 预加载入户调查（用于政府意见）
        if (_cachedHouseholdSurvey == null)
        {
            try
            {
                var surveyResult = await _householdSurveyService.GetByApplicationIdAsync(applicationId, ct);
                if (surveyResult.IsSuccess)
                    _cachedHouseholdSurvey = surveyResult.Value;
                else
                    _logger.Warn($"预加载入户调查失败（政府意见/调查日期将缺失）: {surveyResult.ErrorCode} {surveyResult.Message}");
            }
            catch (Exception ex)
            {
                _logger.Warn($"预加载入户调查异常（政府意见/调查日期将缺失）: {ex.Message}");
            }
        }

        // B线时间轴：公示起止/审核确认日/档案生效/卷号/入户调查日期（统一走 BusinessTimelineService）
        // 锚点 = 业务锚点（申请日期=调查日期新口径；周期差 {0,+1} 生效，否则回退受理锚点），
        // 批次由调查日决定且与 UI 时间排斥校验同源，保证文书上公示起日 ≥ 调查日、不随当天漂移
        var (applicationDate, tl) = ResolveBusinessAnchor(app, _cachedHouseholdSurvey?.SurveyDate);
        var publicityStart = tl.PublicityStartDate.ToString("yyyy-MM-dd");
        var publicityEnd = tl.PublicityEndDate.ToString("yyyy-MM-dd");
        var auditDate = tl.AuditDate.ToString("yyyy-MM-dd");
        var archiveEffective = new DateTime(tl.CycleEndDate.Year, tl.CycleEndDate.Month, 1).AddMonths(1).ToString("yyyy-MM-dd");
        var volumeDate = new DateTime(tl.CycleEndDate.Year, tl.CycleEndDate.Month, 1).AddMonths(1).ToString("yyyy-M-d");
        var reviewEffective = new DateTime(tl.CycleEndDate.Year, tl.CycleEndDate.Month, 1).AddMonths(1).ToString("M月d日");
        var surveyDate = ResolveSurveyDate(tl, _cachedHouseholdSurvey?.SurveyDate, applicationDate);
        var hukouAddress = await ResolveHukouAddressAsync(app);
        var hukouParts = await ResolveHukouRegionPartsAsync(app);

        _fieldData = new Dictionary<string, string>
        {
            [FieldKeys.APPLICANT_NAME] = app.ApplicantName,
            [FieldKeys.APPLICANT_ID_CARD] = app.ApplicantIdCard,
            [FieldKeys.APPLICANT_ID_TYPE] = "居民身份证",
            [FieldKeys.FAMILY_ADDRESS] = fullAddress,
            [FieldKeys.RESIDENCE_ADDRESS] = fullAddress,
            [FieldKeys.COMMUNITY] = app.Community ?? "",
            [FieldKeys.APPLICATION_REASON] = GetApplicationReasonDisplay(app.ApplicationReason),
            [FieldKeys.APPLICATION_DATE] = applicationDate.ToString("yyyy-MM-dd"),
            // {诚信承诺时间}（2026-11-11 口径改）：= 入户调查当天（复用上方 surveyDate，与 SURVEY_DATE 同源同值）
            [FieldKeys.PROMISE_DATE] = surveyDate,
            [FieldKeys.CONTACT_PHONE] = app.ApplicantPhone,
            [FieldKeys.STATUS] = ApplicationStatusExtensions.FromCode(app.Status ?? "").GetDescription(),
            [FieldKeys.OPERATOR_NAME] = _operatorName,
            [FieldKeys.OPERATOR_UNIT] = orgInfo.OperatorUnitName,
            [FieldKeys.OPERATOR_ID_CARD] = operatorIdentity.IdCard,
            [FieldKeys.OPERATOR_TITLE] = operatorIdentity.Position,
            [FieldKeys.IS_AGENT] = "否",
            [FieldKeys.AGENT_NAME] = "",
            [FieldKeys.AGENT_ID_CARD] = "",
            [FieldKeys.AGENT_RELATION] = "",
            [FieldKeys.AGENT_CERT_TYPE] = "",
            [FieldKeys.APPLICANT_COUNT] = app.FamilySize.ToString(),
            [FieldKeys.HEAD_FAMILY_SIZE] = $"{app.FamilySize}口人",
            [FieldKeys.REPORT_DATE] = DateTime.Now.ToString("yyyy-MM-dd"),
            [FieldKeys.CIVIL_ASSISTANT_NAME] = civilAssistantName,
            [FieldKeys.DISTRICT] = orgInfo.District,
            [FieldKeys.TOWN] = orgInfo.Town,
            [FieldKeys.NOTICE_NUMBER] = GenerateNoticeNumber(),
            [FieldKeys.DISTRICT_CIVIL_BUREAU] = orgInfo.DistrictCivilBureau,
            [FieldKeys.DISTRICT_CIVIL_BUREAU_PHONE] = orgInfo.DistrictCivilBureauPhone,
            [FieldKeys.OPERATOR_UNIT_PHONE] = orgInfo.OperatorUnitPhone,
            [FieldKeys.HEAD_ID_CARD] = app.ApplicantIdCard,
            [FieldKeys.APPLICATION_NO] = app.ApplicationNo ?? "",
            // 文书分类文字（目录{社会救助类型}/一事一议/渐退{享受类型}）一律用复核前旧分类
            [FieldKeys.CLASSIFICATION_RESULT] = ClassificationConstants.ConvertToFullName(_docClassification),
            [FieldKeys.HUKOU_ADDRESS] = hukouAddress,
            [FieldKeys.HUKOU_DISTRICT] = hukouParts.District,
            [FieldKeys.HUKOU_TOWN] = hukouParts.Town,
            [FieldKeys.HUKOU_COMMUNITY] = hukouParts.Village,
            [FieldKeys.SURVEY_DATE] = surveyDate, // SURVEY_TIME 已于 2026-10-16 批3 并入本键（config 同批迁移，供给行随之删除）
            [FieldKeys.APPLICATION_REASON_DETAIL] = "-",  // 模板10其它困难原因：需求要求固定留空为"-"
            // 家庭总收入/人均收入：城乡口径（城市=月值=年÷12、农村=年值），见 FormatIncomeByHukou
            [FieldKeys.TOTAL_FAMILY_INCOME_ANNUAL] = FormatIncomeByHukou(app.HukouType, app.TotalAnnualIncome),
            [FieldKeys.PER_CAPITA_INCOME_ANNUAL] = FormatIncomeByHukou(app.HukouType, app.PerCapitaAnnualIncome),
            [FieldKeys.TOTAL_FAMILY_INCOME_MONTHLY] = FormatDecimal(app.TotalFamilyIncome),
            [FieldKeys.PER_CAPITA_INCOME_MONTHLY] = FormatDecimal(app.PerCapitaIncome),
            [FieldKeys.RIGID_EXPENDITURE_DETAIL] = BuildRigidExpenditureDisplay(app, economicDetail),
            [FieldKeys.LAND_INCOME_SELF_FARM] = "0",
            [FieldKeys.LAND_INCOME_SUBLEASE] = "0",
            [FieldKeys.LAND_INCOME_CONTRACT] = "0",
            [FieldKeys.LAND_INCOME_SITUATION] = landIncomeSituation,
            [FieldKeys.LAND_INCOME_SITUATION_V2] = landIncomeSituationV2,
            [FieldKeys.SINGLE_RESCUE_SITUATION] = BuildSingleRescueSituation(app),
            [FieldKeys.PROPERTY_EXEMPTION_SITUATION] = BuildPropertyExemptionSituation(app, economicDetail),
            [FieldKeys.KINSHIP_FILING_SITUATION] = BuildKinshipFilingSituation(),
            [FieldKeys.SURVEY_VISIT_SITUATION] = BuildSurveyVisitSituation(app),

            // 模板10 需要的字段
            ["APPLICANT_GENDER"] = AddressResolver.ExtractGenderFromIdCard(app.ApplicantIdCard),
            ["APPLICANT_AGE"] = AddressResolver.ExtractAgeFromIdCard(app.ApplicantIdCard),
            [FieldKeys.INCOME_SITUATION] = BuildIncomeSituationText(app, economicDetail),
            [FieldKeys.FAMILY_MEMBER_INFO] = "",  // 延迟到加载家庭成员后填充
            // 模板10（最低生活保障申请书）专用：简称，避免与模板16的CLASSIFICATION_RESULT冲突
            [FieldKeys.APPLY_CLASSIFICATION] = ClassificationConstants.ConvertFromCode(_docClassification),
            // 定期复核审批表：享受类别缩写（低保/低保边缘/特困/刚性支出）——复核后仍出复核前类别
            [FieldKeys.CLASSIFICATION_MAJOR] = ClassificationConstants.ConvertToMajorCategoryName(_docClassification),

            // 模板8（邻里访问调查表）需要的字段
            [FieldKeys.INCOME_SOURCE] = BuildIncomeSourceSummary(app, economicDetail),
            [FieldKeys.INCOME_BREEDING_DESC] = BuildBreedingIncomeDesc(economicDetail),
            [FieldKeys.INCOME_BUSINESS_DESC] = BuildBusinessIncomeDesc(economicDetail),
            [FieldKeys.INCOME_LABOR_DESC] = BuildLaborIncomeDesc(economicDetail),
            [FieldKeys.PROPERTY_FARM_EQUIPMENT] = BuildFarmEquipmentDesc(economicDetail),
            ["PROPERTY_VEHICLE"] = BuildVehicleDesc(economicDetail),
            [FieldKeys.PROPERTY_HOUSE_DESC] = BuildHouseDesc(economicDetail),
            [FieldKeys.APPLICANT_LIFE_SITUATION] = "",  // 延迟到加载家庭成员后填充
            // 模板8（邻里访问调查表）专用：简称，避免与模板16的CLASSIFICATION_RESULT冲突
            // 入户调查表(159)标题「林口县申请城乡{保障类型}入户调查表」与邻里访问(162)均取复核前旧分类
            [FieldKeys.SURVEY_CLASSIFICATION] = ClassificationConstants.ConvertFromCode(_docClassification),

            // 模板13（公示文件）需要的字段
            ["GUARANTEE_TYPE_DISPLAY"] = BuildGuaranteeTypeDisplay(_docClassification),
            [FieldKeys.GUARANTEE_AMOUNT] = app.TotalGuaranteeAmount.ToString("N2"),
            [FieldKeys.PUBLICITY_START_DATE] = publicityStart,
            [FieldKeys.PUBLICITY_END_DATE] = publicityEnd,
            [FieldKeys.PUBLICITY_RANGE] = BuildPublicityRange(tl),
            // 模板13（公示文件）专用：避免与模板16的CLASSIFICATION_RESULT冲突
            [FieldKeys.PUBLICITY_CLASSIFICATION] = ClassificationConstants.ConvertToFullName(_docClassification),

            // 模板14（低保审核确认表）需要的字段
            [FieldKeys.CONFIRM_AMOUNT] = app.HouseholdMonthlyGuaranteeAmount > 0 ? $"{app.HouseholdMonthlyGuaranteeAmount:N2}元" : "",
            [FieldKeys.APPLICANT_GENDER] = AddressResolver.ExtractGenderFromIdCard(app.ApplicantIdCard),
            [FieldKeys.EMPLOYMENT_STATUS] = _dictCacheService.GetValue(DictionaryTypeCodes.EmploymentStatuses, app.EmploymentStatus ?? ""),
            [FieldKeys.HOUSING_CATEGORY] = "",
            [FieldKeys.HEALTH_STATUS] = _dictCacheService.GetValue(DictionaryTypeCodes.HealthStatuses, app.HealthStatus ?? ""),
            [FieldKeys.MARITAL_STATUS] = _dictCacheService.GetValue(DictionaryTypeCodes.MaritalStatuses, app.MaritalStatus ?? ""),
            [FieldKeys.URBAN_MONTHLY_INCOME] = ClassificationConstants.HukouType.IsHukouUrban(app.HukouType) ? FormatDecimal(app.TotalFamilyIncome) : "",
            [FieldKeys.RURAL_ANNUAL_INCOME] = ClassificationConstants.HukouType.IsHukouRural(app.HukouType) ? FormatDecimal(app.TotalAnnualIncome) : "",
            [FieldKeys.ENJOY_CLASSIFIED_SUBSIDY] = BuildCheckboxWithLabel(app.ClassifiedSubsidyAmount > 0, "享受分类施保加发"),
            [FieldKeys.CLASSIFIED_SUBSIDY_AMOUNT] = app.ClassifiedSubsidyAmount > 0 ? $"{FormatDecimal(app.ClassifiedSubsidyAmount)}元" : "",
            [FieldKeys.ENJOY_DISABILITY_ALLOWANCE] = BuildCheckboxWithLabel(false, "享受失能老人津贴"),
            [FieldKeys.DISABILITY_ALLOWANCE_AMOUNT] = "",
            [FieldKeys.ENJOY_ELDERLY_ALLOWANCE] = BuildCheckboxWithLabel(false, "享受高龄老人津贴"),
            [FieldKeys.ELDERLY_ALLOWANCE_AMOUNT] = "",
            [FieldKeys.SINGLE_PERSON_GUARANTEE] = BuildYesNoCheckbox(ClassificationConstants.IsCodeSingleRescue(_docClassification)),
            [FieldKeys.GUARANTEE_FAMILY_SIZE] = $"{app.FamilySize}口人",
            [FieldKeys.RIGID_EXPENDITURE] = BuildYesNoCheckbox(app.RigidExpenditure > 0),
            [FieldKeys.KINSHIP_FILING] = BuildYesNoCheckbox(false),
            [FieldKeys.PROPERTY_EXEMPTION] = BuildYesNoCheckbox(false),
            [FieldKeys.PUBLICITY_STATUS] = "已公示、无异议",
            [FieldKeys.GOVERNMENT_OPINION] = BuildGovernmentOpinion(_cachedHouseholdSurvey),
            [FieldKeys.AUDIT_DATE] = auditDate,
            [FieldKeys.VERIFIED_BENEFIT] = BuildVerifiedBenefitText(app),
[FieldKeys.ARCHIVE_EFFECTIVE_DATE] = archiveEffective,
            // 定期复核审批表：审核次月日期（M月d日）
            [FieldKeys.REVIEW_EFFECTIVE_DATE] = reviewEffective,
            // 定期复核审批表：复核组默认值（真实值由 ApplyReviewGroupAsync 覆写；无变更记录时打 "-" 而非报未映射）
            [FieldKeys.REVIEW_SITUATION] = "",
            [FieldKeys.REVIEW_TIME] = "",
            [FieldKeys.REVIEW_CLASSIFICATION_CHANGE] = "",
            [FieldKeys.REVIEW_AMOUNT_CHANGE] = "",
            // 模板14（低保审核确认表）专用：简称，单人保显示为"单人保"
            [FieldKeys.AUDIT_CLASSIFICATION] = ClassificationConstants.ConvertToShortName(_docClassification),

            // 模板15（分类施保调整表）需要的字段
            [FieldKeys.APPLICANT_BIRTH_DATE] = IdCardValidator.ExtractBirthDate(app.ApplicantIdCard)?.ToString("yyyy-MM-dd") ?? "",
            [FieldKeys.NATIONALITY] = _dictCacheService.GetValue(DictionaryTypeCodes.Ethnicities, app.Ethnicity ?? ""),
            [FieldKeys.CLASSIFIED_SUBSIDY_TYPE] = "",  // 延迟到加载家庭成员后填充
            [FieldKeys.CLASSIFIED_TOTAL_COUNT] = "",  // 延迟到加载家庭成员后填充
            [FieldKeys.CLASSIFIED_TOTAL_AMOUNT] = $"经 {orgInfo.Town}（{orgInfo.OperatorUnitName}）批准加发 {FormatDecimal(app.ClassifiedSubsidyAmount)} 元",
            [FieldKeys.AUDIT_OPINION] = "",  // 延迟到加载家庭成员后填充
            [FieldKeys.AUDIT_DATE] = auditDate,

            // 渐退期审批表字段（初始空值，侧栏加载时填充）
            [FieldKeys.GP_HEAD_NAME] = "",
            [FieldKeys.GP_HEAD_GENDER] = "",
            [FieldKeys.GP_HEAD_ID_CARD] = "",
            [FieldKeys.GP_HEAD_AGE] = "",
            [FieldKeys.GP_FAMILY_SIZE] = "",
            [FieldKeys.GP_CLASSIFICATION] = "",
            [FieldKeys.GP_ADDRESS] = "",
            [FieldKeys.GP_PHONE] = "",
            [FieldKeys.GP_CHANGE_DETAIL] = "",
            [FieldKeys.GP_PERIOD_MONTHS] = "",
            [FieldKeys.GP_START] = "",
            [FieldKeys.GP_END] = "",
            [FieldKeys.GP_PERIOD_RANGE] = "",
            [FieldKeys.GP_EXIT_SITUATION] = "",
            [FieldKeys.GP_AUDIT_TIME] = "",

            // 增减员调整表字段（初始空值，侧栏加载时填充）
            [FieldKeys.ADJ_FILL_UNIT] = "",
            [FieldKeys.ADJ_HEAD_NAME] = "",
            [FieldKeys.ADJ_HEAD_GENDER] = "",
            [FieldKeys.ADJ_HEAD_BIRTH] = "",
            [FieldKeys.ADJ_HEAD_NATION] = "",
            [FieldKeys.ADJ_HEAD_FAMILY_SIZE] = "",
            [FieldKeys.ADJ_HEAD_FAMILY_TYPE] = "",
            [FieldKeys.ADJ_HEAD_ADDRESS] = "",
            [FieldKeys.ADJ_HEAD_CLASSIFICATION] = "",
            [FieldKeys.ADJ_HEAD_HUKOU] = "",
            [FieldKeys.ADJ_HEAD_ID_CARD] = "",
            [FieldKeys.ADJ_ADD_NAME_1] = "", [FieldKeys.ADJ_ADD_GENDER_1] = "", [FieldKeys.ADJ_ADD_ID_CARD_1] = "",
            [FieldKeys.ADJ_ADD_RELATION_1] = "", [FieldKeys.ADJ_ADD_HEALTH_1] = "", [FieldKeys.ADJ_ADD_WORKPLACE_1] = "",
            [FieldKeys.ADJ_ADD_REASON_1] = "", [FieldKeys.ADJ_ADD_INCOME_1] = "",
            [FieldKeys.ADJ_ADD_NAME_2] = "", [FieldKeys.ADJ_ADD_GENDER_2] = "", [FieldKeys.ADJ_ADD_ID_CARD_2] = "",
            [FieldKeys.ADJ_ADD_RELATION_2] = "", [FieldKeys.ADJ_ADD_HEALTH_2] = "", [FieldKeys.ADJ_ADD_WORKPLACE_2] = "",
            [FieldKeys.ADJ_ADD_REASON_2] = "", [FieldKeys.ADJ_ADD_INCOME_2] = "",
            [FieldKeys.ADJ_ADD_NAME_3] = "", [FieldKeys.ADJ_ADD_GENDER_3] = "", [FieldKeys.ADJ_ADD_ID_CARD_3] = "",
            [FieldKeys.ADJ_ADD_RELATION_3] = "", [FieldKeys.ADJ_ADD_HEALTH_3] = "", [FieldKeys.ADJ_ADD_WORKPLACE_3] = "",
            [FieldKeys.ADJ_ADD_REASON_3] = "", [FieldKeys.ADJ_ADD_INCOME_3] = "",
            [FieldKeys.ADJ_REMOVE_NAME_1] = "", [FieldKeys.ADJ_REMOVE_GENDER_1] = "", [FieldKeys.ADJ_REMOVE_ID_CARD_1] = "",
            [FieldKeys.ADJ_REMOVE_RELATION_1] = "", [FieldKeys.ADJ_REMOVE_HEALTH_1] = "", [FieldKeys.ADJ_REMOVE_WORKPLACE_1] = "",
            [FieldKeys.ADJ_REMOVE_REASON_1] = "", [FieldKeys.ADJ_REMOVE_INCOME_1] = "",
            [FieldKeys.ADJ_REMOVE_NAME_2] = "", [FieldKeys.ADJ_REMOVE_GENDER_2] = "", [FieldKeys.ADJ_REMOVE_ID_CARD_2] = "",
            [FieldKeys.ADJ_REMOVE_RELATION_2] = "", [FieldKeys.ADJ_REMOVE_HEALTH_2] = "", [FieldKeys.ADJ_REMOVE_WORKPLACE_2] = "",
            [FieldKeys.ADJ_REMOVE_REASON_2] = "", [FieldKeys.ADJ_REMOVE_INCOME_2] = "",
            [FieldKeys.ADJ_REMOVE_NAME_3] = "", [FieldKeys.ADJ_REMOVE_GENDER_3] = "", [FieldKeys.ADJ_REMOVE_ID_CARD_3] = "",
            [FieldKeys.ADJ_REMOVE_RELATION_3] = "", [FieldKeys.ADJ_REMOVE_HEALTH_3] = "", [FieldKeys.ADJ_REMOVE_WORKPLACE_3] = "",
            [FieldKeys.ADJ_REMOVE_REASON_3] = "", [FieldKeys.ADJ_REMOVE_INCOME_3] = "",
            [FieldKeys.ADJ_FAMILY_DETAIL] = "", [FieldKeys.ADJ_CHANGE_SUMMARY] = "",
            [FieldKeys.ADJ_INCREASE_AMOUNT] = "", // 批T255：原 ADJ_AUDIT_TIME 空初值行已删（config 已迁 AUDIT_DATE+format）
            [FieldKeys.ADJ_DECREASE_AMOUNT] = "", [FieldKeys.ADJ_EFFECTIVE_DATE] = "",
            // 增/减人数：无人员变动时也须有值，否则打印端记「未映射的字段」并输出 "-"
            [FieldKeys.ADJ_ADD_COUNT] = "0", [FieldKeys.ADJ_REMOVE_COUNT] = "0",

            // 模板16（经济财产声明书）需要的字段 — 从 economicDetail 填充
            [FieldKeys.DECLARATION_CLASSIFICATION] = BuildClassificationCheckbox(_docClassification),
            [FieldKeys.LAND_STATUS] = BuildLandStatusCheckbox(app),
            [FieldKeys.LAND_AREA] = BuildLandAreaDetail(app),
            [FieldKeys.HAS_PENSION] = "否",
            [FieldKeys.PENSION_AMOUNT] = "",
            [FieldKeys.HAS_UNEMPLOYMENT] = "否",
            [FieldKeys.UNEMPLOYMENT_AMOUNT] = "",
            [FieldKeys.HAS_ODD_JOB] = "",
            [FieldKeys.ODD_JOB_AMOUNT] = "",
            [FieldKeys.HAS_BUSINESS] = economicDetail?.BusinessIncomes?.Count > 0 ? "是" : "否",
            [FieldKeys.BUSINESS_AMOUNT] = FormatDecimal(economicDetail?.BusinessIncomes?.Sum(b => b.AnnualIncome) ?? 0) + "元",
            [FieldKeys.OTHER_INCOME] = "",
            [FieldKeys.HAS_CASH] = economicDetail?.FinancialAssets?.Any(f => f.HasCash) == true ? "是" : "否",
            [FieldKeys.CASH_AMOUNT] = FormatDecimal(economicDetail?.FinancialAssets?.FirstOrDefault(f => f.HasCash)?.CashAmount ?? 0),
            [FieldKeys.HAS_BANK_DEPOSIT] = economicDetail?.FinancialAssets?.Any(f => f.HasBankDeposit) == true ? "是" : "否",
            [FieldKeys.BANK_DEPOSIT_AMOUNT] = FormatDecimal(economicDetail?.FinancialAssets?.FirstOrDefault(f => f.HasBankDeposit)?.BankDepositAmount ?? 0),
            [FieldKeys.BANK_DEPOSIT_NAME] = "",
            [FieldKeys.HAS_STOCK] = economicDetail?.FinancialAssets?.Any(f => f.HasSecurities) == true ? "是" : "否",
            [FieldKeys.STOCK_AMOUNT] = FormatDecimal(economicDetail?.FinancialAssets?.FirstOrDefault(f => f.HasSecurities)?.SecuritiesAmount ?? 0),
            [FieldKeys.STOCK_BANK_NAME] = "",
            [FieldKeys.HAS_HOUSE] = economicDetail?.FamilyProperties?.Count > 0 ? "是" : "否",
            [FieldKeys.LIVING_AREA] = FormatDecimal(economicDetail?.FamilyProperties?.Sum(p => p.Area) ?? 0),
            [FieldKeys.HAS_VEHICLE] = economicDetail?.Vehicles?.Count > 0 ? "是" : "否",
            [FieldKeys.LICENSE_PLATE] = string.Join("/", economicDetail?.Vehicles?.Where(v => !string.IsNullOrEmpty(v.LicensePlate)).Select(v => v.LicensePlate) ?? Array.Empty<string>()),
            [FieldKeys.HAS_INSURANCE] = economicDetail?.FinancialAssets?.Any(f => f.HasCommercialInsurance) == true ? "是" : "否",
            [FieldKeys.INSURANCE_AMOUNT] = FormatDecimal(economicDetail?.FinancialAssets?.FirstOrDefault(f => f.HasCommercialInsurance)?.CommercialInsuranceAmount ?? 0) + "元",

            // 模板17/18（土地证明）需要的字段
            [FieldKeys.SUBSIDY_TYPE_CONTENT] = BuildSubsidyTypeContent(app, economicDetail),
            [FieldKeys.LAND_DETAIL_INFO] = "",  // 模板17/18村级土地说明：延迟到家庭成员加载后填充（需本户成员名单匹配台账人员）

            // 模板19（赡养费承诺书）需要的字段 — 默认户主+第一赡养人，实际打印时按人迭代覆盖
            [FieldKeys.HEAD_INFO] = $"{app.ApplicantName} {AddressResolver.ExtractGenderFromIdCard(app.ApplicantIdCard)} {AddressResolver.ExtractAgeFromIdCard(app.ApplicantIdCard)}",
            [FieldKeys.SPOUSE_INFO] = "",  // 延迟到加载家庭成员后填充
            [FieldKeys.SUPPORTER_INFO] = "",
            [FieldKeys.SUPPORT_FEE] = "",
            [FieldKeys.SUPPORT_FEE_CHINESE] = "",
            [FieldKeys.AUDIT_DATE] = auditDate,

            // 模板23（特困入户调查表）需要的字段
            [FieldKeys.DESTITUTE_SUPPORT_TYPE] = BuildDestituteSupportTypeDisplay(app),
            [FieldKeys.DESTITUTE_CAREGIVER_SITUATION] = BuildDestituteCaregiverSituation(app, null),  // 延迟到加载照料人后填充
            [FieldKeys.DESTITUTE_HEALTH_ASSESSMENT] = BuildDestituteHealthAssessment(app, null),  // 延迟到加载家庭成员后填充
            [FieldKeys.DESTITUTE_LIVING_CONDITION] = BuildDestituteLivingCondition(app, economicDetail),
            [FieldKeys.DESTITUTE_DAILY_CARE] = BuildDestituteDailyCare(app, null),  // 延迟到加载照料人后填充
            [FieldKeys.DESTITUTE_MEDICAL_SITUATION] = BuildDestituteMedicalSituation(app),
            [FieldKeys.DESTITUTE_FAMILY_STATUS] = BuildDestituteFamilyStatus(app, null),  // 延迟到加载家庭成员后填充
            [FieldKeys.DESTITUTE_PROPERTY_SITUATION] = BuildDestitutePropertySituation(app, economicDetail),
            [FieldKeys.DESTITUTE_SURVEY_CONCLUSION] = BuildDestituteSurveyConclusion(app),
            [FieldKeys.DESTITUTE_INSTITUTION_INFO] = BuildDestituteInstitutionInfo(app),
            [FieldKeys.DESTITUTE_SELF_CARE_ABILITY] = BuildSelfCareAbility(app),
            [FieldKeys.DESTITUTE_SELF_CARE_DETAIL] = BuildSelfCareDetail(app),
            [FieldKeys.DESTITUTE_CARE_LEVEL] = BuildCareLevel(app),

            // 特困审核确认表（模板75）专用字段
            [FieldKeys.DESTITUTE_AUDIT_CATEGORY] = BuildPersonCategory(app),
            [FieldKeys.DESTITUTE_AUDIT_CLASSIFICATION] = ClassificationConstants.ConvertToFullName(_docClassification),
            [FieldKeys.DESTITUTE_DISABILITY] = BuildDisabilityDisplay(app),

            // 户口性质（特困审核确认表/分散供养协议共用）
            [FieldKeys.HUKOU_TYPE_DISPLAY] = app.HukouType?.ToLowerInvariant() switch
            {
                "rural" => "农村户口",
                "urban" => "城市户口",
                _ => app.HukouType ?? ""
            },
            // 批D2 清理（2026-10-16）：原 FAMILY_VILLAGE 行已删——其值 app.Community 与同字典上方
            // COMMUNITY 行同源同值，T222 config 迁移后读上方行即可（重复键行就此消除）
            [FieldKeys.COPYRIGHT_INFO] = CopyrightHelper.BuildCopyrightInfo(app.ApplicantIdCard),

            // 能力鉴定字段
            [FieldKeys.CAPABILITY_SELF_CARE_LEVEL] = "",  // 延迟到加载能力鉴定后填充
            [FieldKeys.CAPABILITY_COMPLETED_ITEMS] = "",  // 延迟到加载能力鉴定后填充
            [FieldKeys.CAPABILITY_ASSESSMENT_DATE] = "",  // 延迟到加载能力鉴定后填充
            [FieldKeys.CAPABILITY_ASSESSOR] = "",  // 延迟到加载能力鉴定后填充

            // 集中供养协议字段
            [FieldKeys.INSTITUTION_NAME] = "",  // 延迟到加载机构后填充
            [FieldKeys.INSTITUTION_ADDRESS] = "",  // 延迟到加载机构后填充
            [FieldKeys.INSTITUTION_PHONE] = "",  // 延迟到加载机构后填充
            ["INSTITUTION_TOTAL_FEE"] = "",  // 延迟到加载机构后填充
            [FieldKeys.SUPPORT_START_DATE] = DateTime.Now.ToString("yyyy-MM-dd"),
            [FieldKeys.SUPPORT_END_DATE] = DateTime.Now.AddYears(1).ToString("yyyy-MM-dd"),

            // 照料服务协议字段
            [FieldKeys.CAREGIVER_NAME] = "",  // 延迟到加载照料人后填充
            [FieldKeys.CAREGIVER_ID_CARD] = "",  // 延迟到加载照料人后填充
            [FieldKeys.CAREGIVER_RELATIONSHIP] = "",  // 延迟到加载照料人后填充
            [FieldKeys.CAREGIVER_PHONE] = "",  // 延迟到加载照料人后填充
            [FieldKeys.CAREGIVER_GENDER] = "",  // 延迟到加载照料人后填充（分散供养协议丙方性别）
            [FieldKeys.CAREGIVER_AGE] = "",  // 延迟到加载照料人后填充（丙方年龄）
            [FieldKeys.CAREGIVER_ADDRESS] = "",  // 延迟到加载照料人后填充（丙方/监护人家庭住址）
            [FieldKeys.CAREGIVER_WORK_UNIT] = "",  // 延迟到加载照料人后填充（丙方单位名称）
            ["CARE_CONTENT"] = "日常生活照料",
            ["CARE_FREQUENCY"] = "每日",
            ["CAREGIVER_SUBSIDY"] = "",  // 延迟到计算后填充（照料补贴金额，带"元"）
            [FieldKeys.CAREGIVER_SUBSIDY_AMOUNT] = "",  // 延迟到计算后填充（照料护理费纯数字）
            [FieldKeys.CAREGIVER_SUBSIDY_UPPER] = "",  // 延迟到计算后填充（照料护理费中文大写）
            [FieldKeys.AGREEMENT_PERIOD] = "1年",
            // 协议期按自然年：起 = 生成日、止 = 本年12月31日（每年生成时自动滚动到当年）
            [FieldKeys.CARE_AGREEMENT_START_DATE] = DateTime.Now.ToString("yyyy-MM-dd"),
            [FieldKeys.CARE_AGREEMENT_END_DATE] = new DateTime(DateTime.Now.Year, 12, 31).ToString("yyyy-MM-dd"),
            // 2026-10-18：原 CARE_AGREEMENT_PROMISE_TIME 供给已删——T221 {诚信承诺时间} config 已迁 PROMISE_DATE
            //（dict A/B 本有 PROMISE_DATE 供给 + config format=yyyy年MM月dd日），避免"打印当天"漂移。
            // 批D2 清理（2026-10-16）：原 SCATTERED_AUDIT_TIME 供给已删——T222 config 已迁 AUDIT_DATE
            //（dict A/B 本有 AUDIT_DATE=tl.AuditDate ISO + config format=yyyy年M月d日，同源同值）
            // 照料服务协议：无数据源字段留空（占位符替换为空，避免残留）
            // 经办人职务/身份证已有数据源（登录用户 IdentityCard/Position），见上方 OPERATOR_TITLE/OPERATOR_ID_CARD
            [FieldKeys.CAREGIVER_BANK_NAME] = "",  // 延迟到加载照料人后填充（分散照料开户行）
            [FieldKeys.CAREGIVER_BANK_ACCOUNT] = "",  // 延迟到加载照料人后填充（分散照料银行卡号）
            [FieldKeys.CAREGIVER_ORG_LEGAL] = "",
            [FieldKeys.CAREGIVER_ORG_ADDRESS] = "",
            [FieldKeys.CAREGIVER_ORG_POSTAL] = "",
            [FieldKeys.CAREGIVER_ORG_PHONE] = "",

            // 档案封面专用字段（避免与模板16的CLASSIFICATION_RESULT冲突）
            [FieldKeys.COVER_CLASSIFICATION] = ClassificationConstants.ConvertToFullName(_docClassification),
            // 定期复核审批表：档案分类 A类/B类（享受待遇4族=A，停保/其他=B）——按复核前旧分类判族
            [FieldKeys.ARCHIVE_CLASS] = ClassificationConstants.ArchiveCategoryCodes.Contains(_docClassification) ? "A类" : "B类",
            [FieldKeys.ARCHIVE_NUMBER] = volumeDate,

            // 档案认定结果告知书专用字段（避免与模板16的CLASSIFICATION_RESULT冲突）
            // ⚠️ 例外（2026-11 业务确认）：认定结果告知书公告的是**本次**认定/复核结果，
            //    保留档案自身分类，不随文书基准分类（复核前旧分类）改写
            [FieldKeys.NOTICE_CLASSIFICATION_RESULT] = ClassificationConstants.ConvertToFullName(app.ClassificationResult ?? ""),
        };

        // ── 林口县社会救助告知书（停保/变更告知）字段装配 ──
        // 不按 app.Status 设门槛：成员变更停旧建新后输出的是新档案（Draft），停保事实由变更记录承载；
        // 记录匹配（application_id OR new_application_id）同时兼容经济复核输出旧档案与成员变更输出新档案
        try
        {
            var stopRecordResult = await _changeService.GetLatestTriggeredStopRecordAsync(
                applicationId, ClassificationConstants.StopCategoryCodes, ct);
            if (stopRecordResult.IsFailure)
                _logger.Warn($"告知书：查询停保变更记录失败，按无记录继续: ApplicationId={applicationId}, {stopRecordResult.Message}");
            var stopRecord = stopRecordResult.IsSuccess ? stopRecordResult.Value : null;

            // 链上前分类（方向②"原分类"的回退源，单点 Helpers\ChainPreClassification，与归档终结
            // 补写 CategoryStop 的写入侧同源）：查询失败降级为 null（沿用 stopRecord 降级模式）+ 告警。
            async Task<string?> ResolveChainPreClassificationAsync()
            {
                var preResult = await _changeService.GetLatestChainPreClassificationAsync(applicationId, ct);
                if (preResult.IsFailure)
                    _logger.Warn($"链上前分类查询失败，告知书方向按回退口径判定: ApplicationId={applicationId}, {preResult.Message}");
                return preResult.IsSuccess ? preResult.Value : null;
            }

            // 归档终结拒保兜底：CompleteArchiveAsync 对判不合格的档案直接置 Stopped
            // （只写 stop_reason/stop_date，不写变更记录）→ stopRecord 恒 null，下方"待遇调整"
            // 分支也落空，NOTICE_* 一个都不装配，打印出空白告知书（仲立亮 app95 实测错例）。
            // 方向按"原分类是否在保"装配（2026-11-19 丁玉花 app113 实测错例收口）：
            //  ① 链上有在保前分类（停旧建新产物，如户主死亡 112→113、前分类=农村低保）→ 原分类=链上前分类
            //     → wasInScope=true 出「停止」（曾享受、因收入超标被拒，业务口径为停止告知）；
            //  ② 取不到（真·首次申请即被拒，app110 同型）→ 原分类=档案自身停保码 → 出「不予认定」。
            // 写入侧（ApplicationStatusService）补写的 CategoryStop 命中时 stopRecord 非空、本兜底不触发，
            // 两侧共用同一 ChainPreClassification，口径不劈叉。
            var stopNewClassification = stopRecord?.NewClassification;
            var stopOldClassification = stopRecord?.OldClassification;
            if (stopRecord == null
                && string.Equals(app.Status, ApplicationStatusCodes.STOPPED, StringComparison.Ordinal)
                && ClassificationConstants.IsCodeStop(app.ClassificationResult ?? string.Empty))
            {
                stopNewClassification = app.ClassificationResult;
                var chainPre = await ResolveChainPreClassificationAsync();
                stopOldClassification = NoticeStopDirection.ResolveArchiveRefusedOriginal(
                    chainPre, app.ClassificationResult ?? "");
                LogBusiness("归档终结拒保：按链上前分类/档案自身停保码装配告知书方向",
                    ("ApplicationId", applicationId.ToString()),
                    ("ClassificationResult", app.ClassificationResult ?? ""),
                    ("OriginalClassification", stopOldClassification ?? ""));
            }

            // 单人户户主死亡整户停止：无 CategoryStop 记录、分类未变（非停保码），按死亡事实装配
            // "停止/停止享受"告知书（理由复用现有户主死亡句式）。走最前——死亡停保最具体，优先于通用分支。
            var deathStopResult = await _changeService.GetLatestHouseholdDeathStopRecordAsync(applicationId, ct);
            if (deathStopResult.IsFailure)
                _logger.Warn($"告知书：查询户主死亡停保记录失败，按无记录继续: ApplicationId={applicationId}, {deathStopResult.Message}");
            var deathStopRecord = deathStopResult.IsSuccess ? deathStopResult.Value : null;

            // 核验停止（动态管理「拒绝配合核验工作」）记录：无 CategoryStop、分类未变（非停保码），
            // 走专用分支装配"停止/停止享受"告知书
            var verifyStopResult = await _changeService.GetLatestVerifyStopRecordAsync(applicationId, ct);
            if (verifyStopResult.IsFailure)
                _logger.Warn($"告知书：查询核验停止记录失败，按无记录继续: ApplicationId={applicationId}, {verifyStopResult.Message}");
            var verifyStopRecord = verifyStopResult.IsSuccess ? verifyStopResult.Value : null;

            if (deathStopRecord != null)
            {
                _fieldData[FieldKeys.NOTICE_BUSINESS_CATEGORY] = "停止";
                _fieldData[FieldKeys.COMMUNITY] = app.Community ?? "";
                _fieldData[FieldKeys.NOTICE_FAMILY_SIZE_TEXT] = $"{app.FamilySize}人";
                _fieldData[FieldKeys.NOTICE_HANDLING_CATEGORY] = ClassificationConstants.ConvertToFullName(app.ClassificationResult ?? "");
                _fieldData[FieldKeys.NOTICE_BENEFIT_TYPE] = "停止享受";
                _fieldData[FieldKeys.NOTICE_BENEFIT_RESULT] = "社会救助保障待遇";
                _fieldData[FieldKeys.NOTICE_DETAILED_REASON] =
                    $"于{deathStopRecord.DeathDate:yyyy年MM月dd日}原户主死亡，依据相关规定，经批准，予以停止保障";
                _fieldData[FieldKeys.NOTICE_CUSTOM_REASON] = "";
                _fieldData[FieldKeys.NOTICE_DELIVERER] = _operatorName ?? "";
                _fieldData[FieldKeys.NOTICE_ORG_UNIT] = orgInfo.OperatorUnitName ?? "";
                _fieldData[FieldKeys.NOTICE_DATE] = DateTime.Now.ToString("yyyy年MM月dd日");

                LogBusiness("户主死亡整户停止告知书字段已装配",
                    ("ApplicationId", applicationId.ToString()),
                    ("DeathDate", deathStopRecord.DeathDate.ToString("yyyy-MM-dd")));
            }
            else if (verifyStopRecord != null)
            {
                // 核验停止（拒绝配合核验工作）：分类未变、无 CategoryStop 记录，按核验事实装配
                // "停止/停止享受"告知书。顺序置于死亡之后、停保/不予认定之前——本记录是链上最新停保事件
                //（恢复保障后再次核验停止场景），先判可避免被历史 CategoryStop 记录抢走方向。
                _fieldData[FieldKeys.NOTICE_BUSINESS_CATEGORY] = "停止";
                _fieldData[FieldKeys.COMMUNITY] = app.Community ?? "";
                _fieldData[FieldKeys.NOTICE_FAMILY_SIZE_TEXT] = $"{app.FamilySize}人";
                _fieldData[FieldKeys.NOTICE_HANDLING_CATEGORY] = ClassificationConstants.ConvertToFullName(app.ClassificationResult ?? "");
                _fieldData[FieldKeys.NOTICE_BENEFIT_TYPE] = "停止享受";
                _fieldData[FieldKeys.NOTICE_BENEFIT_RESULT] = "社会救助保障待遇";
                // 模板 241 正文「具体原因：{具体原因}。」自带收尾句号，文案不带尾句号（防「。。」）
                _fieldData[FieldKeys.NOTICE_DETAILED_REASON] =
                    $"于{verifyStopRecord.StopDate:yyyy年MM月dd日}经核验，你户拒绝配合核验工作，依据相关规定，经批准，予以停止保障";
                _fieldData[FieldKeys.NOTICE_CUSTOM_REASON] = "";
                _fieldData[FieldKeys.NOTICE_DELIVERER] = _operatorName ?? "";
                _fieldData[FieldKeys.NOTICE_ORG_UNIT] = orgInfo.OperatorUnitName ?? "";
                _fieldData[FieldKeys.NOTICE_DATE] = DateTime.Now.ToString("yyyy年MM月dd日");

                LogBusiness("核验停止告知书字段已装配",
                    ("ApplicationId", applicationId.ToString()),
                    ("StopDate", verifyStopRecord.StopDate.ToString("yyyy-MM-dd")));
            }
            else if (!string.IsNullOrEmpty(stopNewClassification))
            {
                var newClassification = stopNewClassification;

                // 判断是"停止告知"还是"不予认定告知"
                // 停止告知：原先在低收入人口认定范围内（原分类为有效分类），因收入超标被停保
                // 不予认定告知：首次申请即被拒（原分类为 IncomeExceeded/Ineligible 等停保类）
                // 原分类三级回退：变更记录 old → 链上前分类（Helpers\ChainPreClassification）→ 档案自身分类。
                // 成员变更输出的是停保类新档案，直接取 app 分类会误判为"不予认定"（既有坑，故第一级取记录 old）；
                // 记录 old 为空的存量行同理会落进 app 分类，2026-11-19 补链上前分类一级收口
                //（丁玉花 app113 同型；归档终结拒保无变更记录的场景 stopOldClassification 已按上文置妥）。
                var originalClassification = stopOldClassification;
                if (string.IsNullOrEmpty(originalClassification))
                {
                    var chainPre = await ResolveChainPreClassificationAsync();
                    originalClassification = string.IsNullOrEmpty(chainPre)
                        ? (app.ClassificationResult ?? "")
                        : chainPre;
                }
                bool wasInScope = NoticeStopDirection.WasInScope(originalClassification);

                _fieldData[FieldKeys.NOTICE_BUSINESS_CATEGORY] = wasInScope ? "停止" : "不予认定";
                // 批4 双写→批D2 清理（2026-10-16）：原 NOTICE_TOWN/NOTICE_VILLAGE 已删（T241 config 已迁
                // TOWN=dict A orgInfo.Town(L704)、COMMUNITY 同源 app.Community；本分支 COMMUNITY 与同字典
                // L684 行同值，保留以保证告知分支独立成立）
                _fieldData[FieldKeys.COMMUNITY] = app.Community ?? "";
                _fieldData[FieldKeys.NOTICE_FAMILY_SIZE_TEXT] = $"{app.FamilySize}人";

                // 承办分类：显示具体救助类型
                _fieldData[FieldKeys.NOTICE_HANDLING_CATEGORY] = ClassificationConstants.ConvertToFullName(originalClassification);

                _fieldData[FieldKeys.NOTICE_BENEFIT_TYPE] = wasInScope ? "停止享受" : "不予认定";
                _fieldData[FieldKeys.NOTICE_BENEFIT_RESULT] = "社会救助保障待遇";

                // 自动生成详细经济理由（H4：标准读配置，缺失显式失败，禁止 632/832 硬编码回退）。
                // 按 newClassification 分流——原实现对所有停保无差别套「收入超标」模板，
                // 致使 IneligibleWithLabor（有劳动力）档案被写成「已超过低收入标准上限」，
                // 与其自身数字（713.92 < 948）自相矛盾。分类是拒保理由的唯一事实来源。
                // TrimEnd('。')：模板 241 正文「具体原因：{具体原因}。」自带收尾句号，生成文本再带
                // 句号会渲染成「。。」（20261103 修复）；死亡/待遇调整/渐退三分支的文案本就不带尾句号。
                _fieldData[FieldKeys.NOTICE_DETAILED_REASON] = (IsLaborIneligible(newClassification)
                    ? await BuildLaborIneligibleReasonAsync(app, ct)
                    : await BuildIncomeExceededReasonAsync(app, newClassification)).TrimEnd('。');
                _fieldData[FieldKeys.NOTICE_CUSTOM_REASON] = "";
                _fieldData[FieldKeys.NOTICE_DELIVERER] = _operatorName ?? "";
                _fieldData[FieldKeys.NOTICE_ORG_UNIT] = orgInfo.OperatorUnitName ?? "";
                _fieldData[FieldKeys.NOTICE_DATE] = DateTime.Now.ToString("yyyy年MM月dd日");

                LogBusiness("停保告知书字段已装配",
                    ("ApplicationId", applicationId.ToString()),
                    ("BusinessCategory", _fieldData[FieldKeys.NOTICE_BUSINESS_CATEGORY]),
                    ("OriginalClassification", originalClassification),
                    ("NewClassification", newClassification ?? "null"));
            }
            else
            {
                // ── 待遇调整场景：无停保但链上有"保障金变更登记"记录（复核/成员变更/户主死亡停旧建新，
                //    旧/新同属低保且户月保障金差 ≥ 阈值）——告知书表达"待遇调整"而非"停止/不予认定"。
                //    模板不改，仅按场景分支填 NOTICE_* 取值。分类施保变动不并入本场景（另有独立登记记录）。
                var regResult = await _changeService.GetLatestFundChangeRegistrationAsync(
                    applicationId, ct);
                var reg = regResult.IsSuccess ? regResult.Value : null;

                if (reg != null)
                {
                    var direction = reg.IsIncrease ? "增发" : "减发";
                    var diff = global::System.Math.Abs(reg.NewGuaranteeAmount - reg.OldGuaranteeAmount);

                    _fieldData[FieldKeys.NOTICE_BUSINESS_CATEGORY] = "变更";
                    // 批4 双写→批D2 清理（2026-10-16）：原 NOTICE_TOWN/NOTICE_VILLAGE 已删（同上，同源同值）
                    _fieldData[FieldKeys.COMMUNITY] = app.Community ?? "";
                    _fieldData[FieldKeys.NOTICE_FAMILY_SIZE_TEXT] = $"{app.FamilySize}人";

                    // 承办分类：新档（链尾现役档案）当前享受分类，与停保场景同口径取全称
                    _fieldData[FieldKeys.NOTICE_HANDLING_CATEGORY] =
                        ClassificationConstants.ConvertToFullName(
                            string.IsNullOrEmpty(reg.NewClassification)
                                ? app.ClassificationResult ?? ""
                                : reg.NewClassification);

                    _fieldData[FieldKeys.NOTICE_BENEFIT_TYPE] = "调整享受";
                    _fieldData[FieldKeys.NOTICE_BENEFIT_RESULT] = "社会救助保障待遇";

                    // 具体原因：面向群众的口径表述（不暴露"登记/停旧建新"等内部术语）；
                    // 分支来源（经济复核/成员变更/户主死亡）保留在 change_reason 中供审计，不进正文
                    _fieldData[FieldKeys.NOTICE_DETAILED_REASON] =
                        $"经审核，你户月保障金由{reg.OldGuaranteeAmount:F2}元调整为{reg.NewGuaranteeAmount:F2}元"
                        + $"（{direction}{diff:F2}元/月）";
                    _fieldData[FieldKeys.NOTICE_CUSTOM_REASON] = "";
                    _fieldData[FieldKeys.NOTICE_DELIVERER] = _operatorName ?? "";
                    _fieldData[FieldKeys.NOTICE_ORG_UNIT] = orgInfo.OperatorUnitName ?? "";
                    _fieldData[FieldKeys.NOTICE_DATE] = DateTime.Now.ToString("yyyy年MM月dd日");

                    LogBusiness("待遇调整告知书字段已装配",
                        ("ApplicationId", applicationId.ToString()),
                        ("ChangeId", reg.Id.ToString()),
                        ("Direction", direction),
                        ("OldAmount", reg.OldGuaranteeAmount.ToString("F2")),
                        ("NewAmount", reg.NewGuaranteeAmount.ToString("F2")));
                }
                else
                {
                    // 登记缺失 → 次级子场景：**渐退封顶减发**（A2 口径，2026-11 拍板；登记优先由本 if/else 结构保证）
                    var noticeFilled = await TryFillGraceCapReduceNoticeAsync(app, orgInfo, applicationId);
                    if (!noticeFilled
                        && string.Equals(app.Status, ApplicationStatusCodes.STOPPED, StringComparison.Ordinal))
                    {
                        // 方向④落空（死亡 / 停保·不予认定 / 待遇调整 / 渐退封顶减发四者皆空）且档案已停保：
                        // 此时若清单门仍放行告知书，打出来就是空白告知书（app95 同型错例的可观测化）。
                        // 正常在保档案四方向皆空属预期（根本不会出告知书），不记日志防噪音。
                        _logger.Warn($"告知书方向未命中（死亡/停保/待遇调整/渐退封顶减发四者皆空），若输出告知书将为空白: "
                            + $"ApplicationId={applicationId}, Status={app.Status}, "
                            + $"ClassificationResult={app.ClassificationResult}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"变更告知书字段装配失败: {ex.Message}");
        }

        // 一事一议申报表字段装配（两端特殊审批服务接口不同，通过 Provider 适配）
        if (app.IsSpecialApproval)
        {
            try
            {
                var provider = _serviceProvider.GetService(typeof(IArchiveSpecialApprovalFieldsProvider))
                    as IArchiveSpecialApprovalFieldsProvider;
                var spForm = provider is null
                    ? null
                    : await provider.GetByApplicationIdAsync(applicationId, ct);
                if (spForm is not null)
                {
                    _fieldData[FieldKeys.SPECIAL_APPROVAL_BASIC_SITUATION] = spForm.BasicSituation;
                    _fieldData[FieldKeys.SPECIAL_APPROVAL_MATTERS] = spForm.SpecialMatters;
                    _fieldData[FieldKeys.SPECIAL_APPROVAL_AUDIT_RESULT] = spForm.AuditResult;
                    _fieldData[FieldKeys.APPLICANT_ID_CARD] = app.ApplicantIdCard;
                    _fieldData[FieldKeys.CONTACT_PHONE] = app.ApplicantPhone;
                    _fieldData[FieldKeys.HEAD_FAMILY_SIZE] = $"{app.FamilySize}口人";
                    _fieldData[FieldKeys.OPERATOR_UNIT] = spForm.ReportUnit;
                    LogBusiness("一事一议申报表字段已装配", ("ApplicationId", applicationId.ToString()));
                }
            }
            catch (Exception ex)
            {
                _logger.Warn($"一事一议申报表字段装配失败: {ex.Message}");
            }
        }

        // 近亲属备案字段装配（档案近亲属两表：工作人员关联信息表/救助对象信息表；按申请检索关联备案，每对一页）
        try
        {
            // 每次装配先清空：BuildPrintDataAsync 由补打/文书直出按户重复调用（主表实例复用），防上一户对数据残留
            _nearRelativePairs = new List<Dictionary<string, string>>();
            var nearRelativeService = _serviceProvider.GetRequiredService<INearRelativeService>();
            var pairsResult = await nearRelativeService.GetPairsByApplicationIdAsync(applicationId, ct);
            if (pairsResult.HasValue && pairsResult.Value.Count > 0)
            {
                _fieldData[FieldKeys.NEAR_RELATIVE_HAS_DATA] = "1";
                _nearRelativePairs = pairsResult.Value
                    .Select(p => NearRelativePrintDataBuilder.BuildArchivePairFields(p, auditDate))
                    .ToList();
                LogBusiness("近亲属备案字段已装配", ("ApplicationId", applicationId.ToString()), ("Pairs", _nearRelativePairs.Count.ToString()));
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"近亲属备案字段装配失败: {ex.Message}");
        }

        // 特困供养人员取消（停止）情况表字段装配（仅停发特困档案；退出/停发时专用）：
        // 复用 DestitutePrintDataBuilder（含年保障金额=特困供养标准×12 一次舍入）：
        // 停发时间=整句（于{日期}停止其特困{分散|集中}供养待遇。），停发原因=详细文本（户主死亡补死亡原因）。
        try
        {
            if (string.Equals(app.Status, ApplicationStatusCodes.STOPPED, StringComparison.Ordinal)
                && ClassificationConstants.IsCodeDestitute(app.ClassificationResult ?? string.Empty))
            {
                var deathReason = await Services.Domain.SocialAssistance.DestitutePrintDataBuilder
                    .ResolveDeathReasonIfNeededAsync(_changeService, app, ct);
                var stopReasonFallback = await Services.Domain.SocialAssistance.DestitutePrintDataBuilder
                    .ResolveStopReasonFallbackAsync(_changeService, app, ct);
                var cancelFields = await Services.Domain.SocialAssistance.DestitutePrintDataBuilder
                    .BuildSingleFieldsAsync(_standardConfigService, app, deathReason, stopReasonFallback, ct);
                // 仅补 DESTITUTE_CANCEL_* 新键；共享键（APPLICANT_NAME/FAMILY_ADDRESS/DESTITUTE_SUPPORT_TYPE…）
                // 制作中心已按各自口径装配（FAMILY_ADDRESS 等有 code/文本双语义），此处不覆盖，避免影响封面/告知书等其它模板。
                foreach (var kv in cancelFields)
                    if (kv.Key.StartsWith("DESTITUTE_CANCEL_", StringComparison.Ordinal))
                        _fieldData[kv.Key] = kv.Value;
                LogBusiness("特困取消备案表字段已装配", ("ApplicationId", applicationId.ToString()));
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"特困取消备案表字段装配失败: {ex.Message}");
        }

        // 从经济明细补充住房类别
        if (economicDetail?.FamilyProperties != null && economicDetail.FamilyProperties.Count > 0)
        {
            var housingNatures = economicDetail.FamilyProperties
                .Where(p => !string.IsNullOrEmpty(p.HousingNature))
                .Select(p => p.HousingNature)
                .Distinct()
                .ToList();
            if (housingNatures.Count > 0)
                _fieldData[FieldKeys.HOUSING_CATEGORY] = string.Join("/", housingNatures);
        }

        StatusText = "正在构建表格数据...";
        LogBusiness("开始构建表格数据", ("ApplicationId", applicationId.ToString()));
        // 构建 _tableData：户主始终在第 1 位
        var headEntry = BuildHeadMemberEntry(app.ApplicantName, app.ApplicantIdCard, fullAddress);
        _tableData = new List<Dictionary<string, string>> { headEntry };
        LogBusiness("户主条目构建完成");

        // 添加其他家庭成员（跳过户主）
        StatusText = "正在加载家庭成员...";
        LogBusiness("开始加载家庭成员", ("ApplicationId", applicationId.ToString()));
        using var memberCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var membersResult = await _familyMemberService.GetByApplicationIdAsync(applicationId, memberCts.Token);
        _cachedFamilyMembers = membersResult.Value;
        LogBusiness("家庭成员查询完成", ("IsSuccess", membersResult.IsSuccess.ToString()), ("Count", membersResult.Value?.Count.ToString() ?? "0"));
if (membersResult.HasValue)
        {
            // 聚合为一条 Debug 且脱敏（原逐成员 Info：热路径刷日志 + 姓名/身份证明文入盘，违反 AGENTS §10）
            _logger.Debug($"家庭成员明细({membersResult.Value.Count}): " + string.Join("; ", membersResult.Value.Select(m =>
                $"{DataMasker.MaskName(m.Name)}/{m.MemberCategory}/户主={m.IsHouseholdHead}/{DataMasker.MaskIdCard(m.IdCard ?? string.Empty)}")));

            // 查询已死亡登记成员（历史数据未软删，生成档案时须统一过滤）
            var deathIdCards = new List<string>();
            var deathResult = await _familyMemberService.GetDeadIdCardsByApplicationIdAsync(applicationId, ct);
            if (deathResult.HasValue)
                deathIdCards = deathResult.Value;

            // 共同生活成员（索引字段，不含户主本人、不含已死亡成员）
            var sharedMembers = membersResult.Value
                .Where(m => m.MemberCategory == MemberCategoryConstants.SHARED_LIVING && !m.IsHouseholdHead && m.IdCard != app.ApplicantIdCard && !deathIdCards.Contains(m.IdCard ?? ""))
                .ToList();
            _logger.Info($"共同生活成员数: {sharedMembers.Count}");

            // 户主（申请人本人）索引：只写模板1/15/16/74 的专用字段
            //（SHARED_MEMBER_* 三表——定期复核/入户调查/特困入户调查——不含户主，成员从第 1 行起）
            var headGender = AddressResolver.ExtractGenderFromIdCard(app.ApplicantIdCard);
            var headAge = AddressResolver.ExtractAgeFromIdCard(app.ApplicantIdCard);
            var headBirthDate = IdCardValidator.ExtractBirthDate(app.ApplicantIdCard)?.ToString("yyyy-MM-dd") ?? "";
            var headHealthDisplay = _dictCacheService.GetValue(DictionaryTypeCodes.HealthStatuses, app.HealthStatus ?? "");
            var headEmploymentDisplay = _dictCacheService.GetValue(DictionaryTypeCodes.EmploymentStatuses, app.EmploymentStatus ?? "");
            var headHukouDisplay = _dictCacheService.GetValue(DictionaryTypeCodes.HukouTypes, app.HukouType ?? "");
            var headIncomeAnnual = app.TotalAnnualIncome > 0 ? FormatDecimal(app.TotalAnnualIncome) : "";

            // 模板15（分类施保调整表）户主索引
            _fieldData["FAMILY_MEMBER_NAME_1"] = app.ApplicantName;
            _fieldData["FAMILY_MEMBER_GENDER_1"] = headGender;
            _fieldData["FAMILY_MEMBER_BIRTH_DATE_1"] = headBirthDate;
            _fieldData["FAMILY_MEMBER_RELATION_1"] = "本人/户主";
            _fieldData["FAMILY_MEMBER_HEALTH_1"] = headHealthDisplay;
            _fieldData["FAMILY_MEMBER_INCOME_1"] = headIncomeAnnual;

            // 模板74（低收入审核确认表）户主索引
            _fieldData[$"{FieldKeys.FAMILY_MEMBER_AGE}_1"] = headAge;
            _fieldData[$"{FieldKeys.FAMILY_MEMBER_HUKOU}_1"] = headHukouDisplay;
            _fieldData[$"{FieldKeys.FAMILY_MEMBER_EMPLOYMENT}_1"] = headEmploymentDisplay;

            // 模板1（授权承诺书）户主索引
            _fieldData["FAMILY_MEMBER_ID_CARD_1"] = app.ApplicantIdCard;
            _fieldData["FAMILY_MEMBER_CERT_TYPE_1"] = _dictCacheService.GetValue(DictionaryTypeCodes.IdTypes, "ResidentIdCard");

            // 模板16（经济财产声明书）户主索引
            _fieldData["SHARED_NAME_1"] = app.ApplicantName;
            _fieldData["SHARED_GENDER_1"] = headGender;
            _fieldData["SHARED_NATIONALITY_1"] = _dictCacheService.GetValue(DictionaryTypeCodes.Ethnicities, app.Ethnicity ?? "");
            _fieldData["SHARED_MARITAL_1"] = _dictCacheService.GetValue(DictionaryTypeCodes.MaritalStatuses, app.MaritalStatus ?? "");
            _fieldData["SHARED_HEALTH_1"] = headHealthDisplay;
            _fieldData["SHARED_ADDRESS_1"] = "-";
            _fieldData["SHARED_RELATION_1"] = "本人/户主";

            // 共同生活成员：SHARED_MEMBER_*（定期复核/入户调查/特困入户调查三表）不含户主，从第 1 位起最多 6 人；
            // FAMILY_MEMBER_*/SHARED_*（模板1/15/16/74）第 1 位是户主，成员仍从第 2 位起最多 5 人（i<5 守卫，容量与既往一致）
            for (int i = 0; i < sharedMembers.Count && i < 6; i++)
            {
                var m = sharedMembers[i];
                var sharedIdx = i + 1;
                _fieldData[$"{FieldKeys.SHARED_MEMBER_NAME}_{sharedIdx}"] = m.Name;
                _fieldData[$"{FieldKeys.SHARED_MEMBER_GENDER}_{sharedIdx}"] = DisplayGender(m.Gender);
                _fieldData[$"{FieldKeys.SHARED_MEMBER_AGE}_{sharedIdx}"] = m.Age?.ToString() ?? "";
                _fieldData[$"{FieldKeys.SHARED_MEMBER_RELATION}_{sharedIdx}"] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, m.RelationshipToHead);
                _fieldData[$"{FieldKeys.SHARED_MEMBER_EMPLOYMENT}_{sharedIdx}"] = _dictCacheService.GetValue(DictionaryTypeCodes.EmploymentStatuses, m.EmploymentStatus ?? "");

                if (i < 5)
                {
                    var suffix = i + 2;

                    // 模板15（分类施保调整表）家庭成员索引
                    _fieldData[$"FAMILY_MEMBER_NAME_{suffix}"] = m.Name;
                    _fieldData[$"FAMILY_MEMBER_GENDER_{suffix}"] = DisplayGender(m.Gender);
                    _fieldData[$"FAMILY_MEMBER_BIRTH_DATE_{suffix}"] = IdCardValidator.ExtractBirthDate(m.IdCard)?.ToString("yyyy-MM-dd") ?? "";
                    _fieldData[$"FAMILY_MEMBER_RELATION_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, m.RelationshipToHead);
                    _fieldData[$"FAMILY_MEMBER_HEALTH_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.HealthStatuses, m.HealthStatus ?? "");
                    _fieldData[$"FAMILY_MEMBER_INCOME_{suffix}"] = m.AnnualIncome > 0 ? FormatDecimal(m.AnnualIncome) : "";

                    // 模板74（低收入审核确认表）成员索引
                    _fieldData[$"{FieldKeys.FAMILY_MEMBER_AGE}_{suffix}"] = m.Age?.ToString() ?? "";
                    _fieldData[$"{FieldKeys.FAMILY_MEMBER_HUKOU}_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.HukouTypes, m.HukouType ?? "");
                    _fieldData[$"{FieldKeys.FAMILY_MEMBER_EMPLOYMENT}_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.EmploymentStatuses, m.EmploymentStatus ?? "");

                    // 模板1（授权承诺书）家庭成员索引
                    _fieldData[$"FAMILY_MEMBER_ID_CARD_{suffix}"] = m.IdCard ?? "";
                    _fieldData[$"FAMILY_MEMBER_CERT_TYPE_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.IdTypes, "ResidentIdCard");

                    // 模板16（经济财产声明书）共同生活成员索引
                    _fieldData[$"SHARED_NAME_{suffix}"] = m.Name;
                    _fieldData[$"SHARED_GENDER_{suffix}"] = DisplayGender(m.Gender);
                    _fieldData[$"SHARED_NATIONALITY_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.Ethnicities, m.Ethnicity ?? "");
                    _fieldData[$"SHARED_MARITAL_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.MaritalStatuses, m.MaritalStatus ?? "");
                    _fieldData[$"SHARED_HEALTH_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.HealthStatuses, m.HealthStatus ?? "");
                    _fieldData[$"SHARED_ADDRESS_{suffix}"] = "-";
                    _fieldData[$"SHARED_RELATION_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, m.RelationshipToHead);

                    // 同时添加到 _tableData
                    _tableData.Add(BuildMemberEntry(m.Name, m.IdCard ?? "", m.RelationshipToHead, fullAddress, app.ApplicantIdCard));
                }
            }

            // 模板15（分类施保调整表）家庭成员索引：不含户主本人（户主信息已在上方单独填写），从第 1 位起，最多 6 人
            for (int i = 0; i < sharedMembers.Count && i < 6; i++)
            {
                var m = sharedMembers[i];
                var csIdx = i + 1;
                _fieldData[$"CLASSIFIED_MEMBER_NAME_{csIdx}"] = m.Name;
                _fieldData[$"CLASSIFIED_MEMBER_GENDER_{csIdx}"] = DisplayGender(m.Gender);
                _fieldData[$"CLASSIFIED_MEMBER_BIRTH_DATE_{csIdx}"] = IdCardValidator.ExtractBirthDate(m.IdCard)?.ToString("yyyy-MM-dd") ?? "";
                _fieldData[$"CLASSIFIED_MEMBER_RELATION_{csIdx}"] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, m.RelationshipToHead);
                _fieldData[$"CLASSIFIED_MEMBER_HEALTH_{csIdx}"] = _dictCacheService.GetValue(DictionaryTypeCodes.HealthStatuses, m.HealthStatus ?? "");
                _fieldData[$"CLASSIFIED_MEMBER_INCOME_{csIdx}"] = m.AnnualIncome > 0 ? FormatDecimal(m.AnnualIncome) : "";
            }

            // 填充模板10的户主及家庭成员状况：只拼户主 + 共同生活成员，不含赡养人
            _fieldData[FieldKeys.FAMILY_MEMBER_INFO] = BuildFamilyMemberInfoText(app, sharedMembers);

            // 模板17/18（村级土地说明）{土地详细信息}：延迟填充。
            // 登记人数/本户人数/总台账面积从确权台账实时汇总
            //（主表 total_confirmed_land_area / confirmed_person_count 为无人维护的死列，不再读取）；
            // 本户成员口径 = 户主 + 共同生活成员，与申请表单 CalculateLandConfirmationArea 一致。
            if (economicDetail?.LandConfirmationGroups is { Count: > 0 })
            {
                var landFamilyNames = new HashSet<string>(StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(app.ApplicantName))
                    landFamilyNames.Add(app.ApplicantName);
                foreach (var m in sharedMembers)
                {
                    if (!string.IsNullOrWhiteSpace(m.Name))
                        landFamilyNames.Add(m.Name.Trim());
                }
                _fieldData[FieldKeys.LAND_DETAIL_INFO] = BuildLandDetailInfo(app, economicDetail, landFamilyNames);
            }

            // 模板15：修正家庭人口 + 分类施保享受类型 + 分类施保共计人数 + 审核确认意见
            // 家庭人口 = 主表 family_size（与其他模板 HEAD_FAMILY_SIZE 口径一致；权威 ClassificationService 亦优先取主表值）
            _fieldData[FieldKeys.FAMILY_SIZE] = app.FamilySize.ToString();

            // 分类施保判定集合 = 户主（主表）+ 共同生活成员（sharedMembers 已排除赡养义务人/已死亡/非共同生活）
            _fieldData[FieldKeys.CLASSIFIED_SUBSIDY_TYPE] = BuildClassifiedSubsidyTypeDisplay(app, sharedMembers);
            var classifiedCount = BuildClassifiedCount(app, sharedMembers);
            _fieldData[FieldKeys.CLASSIFIED_TOTAL_COUNT] = classifiedCount.text;
            _fieldData[FieldKeys.AUDIT_OPINION] = BuildAuditOpinion(app, sharedMembers, orgInfo);
        }

        // 赡养人（索引字段）— 从家庭成员表中筛选 member_category=赡养抚养扶养
        StatusText = "正在加载赡养人...";
        LogBusiness("开始加载赡养人", ("ApplicationId", applicationId.ToString()));
        var supporters = membersResult.HasValue
            ? membersResult.Value.Where(m => m.MemberCategory == MemberCategoryConstants.SUPPORT).ToList()
            : new List<FamilyMember>();
        LogBusiness("赡养人加载完成", ("Count", supporters.Count.ToString()));

        for (int i = 0; i < supporters.Count && i < 6; i++)
        {
            var s = supporters[i];
            var suffix = i + 1;
            _fieldData[$"{FieldKeys.SUPPORTER_NAME}_{suffix}"] = s.Name;
            _fieldData[$"{FieldKeys.SUPPORTER_GENDER}_{suffix}"] = DisplayGender(s.Gender);
            _fieldData[$"{FieldKeys.SUPPORTER_AGE}_{suffix}"] = s.Age?.ToString() ?? "";
            _fieldData[$"{FieldKeys.SUPPORTER_RELATION}_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, s.RelationshipToHead);
            _fieldData[$"{FieldKeys.SUPPORTER_AMOUNT}_{suffix}"] = FormatDecimal(s.AnnualSupportFee);
            _fieldData[$"{FieldKeys.SUPPORTER_ABILITY}_{suffix}"] = s.IsSupportAbility ? "有" : "无";
            _fieldData[$"{FieldKeys.SUPPORTER_WORK}_{suffix}"] = s.WorkUnit ?? "";
            _fieldData[$"{FieldKeys.SUPPORTER_INCOME_SOURCE}_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.IncomeSources, s.MainIncomeSource ?? "");
            _fieldData[$"{FieldKeys.SUPPORTER_INCOME}_{suffix}"] = s.MonthlyIncomeCapacity > 0 ? FormatDecimal(s.MonthlyIncomeCapacity) : "";

            // 模板74（低收入审核确认表）赡养义务人索引
            _fieldData[$"{FieldKeys.SUPPORTER_FAMILY_SIZE}_{suffix}"] = s.FamilySize?.ToString() ?? "";
            _fieldData[$"{FieldKeys.SUPPORTER_OCCUPATION}_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.EmploymentStatuses, s.EmploymentStatus ?? "");
            _fieldData[$"{FieldKeys.SUPPORTER_MONTHLY_INCOME}_{suffix}"] = s.MonthlyIncomeCapacity > 0 ? FormatDecimal(s.MonthlyIncomeCapacity) : "";

            // 模板16（经济财产声明书）赡扶抚人索引
            _fieldData[$"SUPPORTER_NAME_{suffix}"] = s.Name;
            _fieldData[$"SUPPORTER_GENDER_{suffix}"] = DisplayGender(s.Gender);
            _fieldData[$"SUPPORTER_AGE_{suffix}"] = s.Age?.ToString() ?? "";
            _fieldData[$"SUPPORTER_RELATION_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, s.RelationshipToHead);
            _fieldData[$"SUPPORTER_NATIONALITY_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.Ethnicities, s.Ethnicity ?? "");
            _fieldData[$"SUPPORTER_MARITAL_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.MaritalStatuses, s.MaritalStatus ?? "");
            _fieldData[$"SUPPORTER_HEALTH_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.HealthStatuses, s.HealthStatus ?? "");
            _fieldData[$"SUPPORTER_OCCUPATION_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.EmploymentStatuses, s.EmploymentStatus ?? "");
            _fieldData[$"SUPPORTER_WORKPLACE_{suffix}"] = s.WorkUnit ?? "";
            _fieldData[$"SUPPORTER_WORK_{suffix}"] = s.WorkUnit ?? "";
            _fieldData[$"SUPPORTER_INCOME_SOURCE_{suffix}"] = _dictCacheService.GetValue(DictionaryTypeCodes.IncomeSources, s.MainIncomeSource ?? "");
            _fieldData[$"SUPPORTER_INCOME_{suffix}"] = s.MonthlyIncomeCapacity > 0 ? FormatDecimal(s.MonthlyIncomeCapacity) : "";
            _fieldData[$"SUPPORTER_ID_CARD_{suffix}"] = s.IdCard ?? "";
            _fieldData[$"SUPPORTER_PHONE_{suffix}"] = s.Phone ?? "";
            _fieldData[$"SUPPORTER_AMOUNT_{suffix}"] = FormatDecimal(s.AnnualSupportFee);
        }

        // 模板74（低收入审核确认表）赡养义务人合计：只统计赡养抚养扶养义务人
        // 使用专用键，避免覆盖模板15 的家庭人口 FAMILY_SIZE（原实现误用 FAMILY_SIZE 导致模板15 家庭人口恒为赡养义务人合计）
        var supporterTotalSize = supporters.Sum(s => s.FamilySize ?? 0);
        var supporterTotalIncome = supporters.Sum(s => s.MonthlyIncomeCapacity);
        _fieldData[FieldKeys.SUPPORTER_TOTAL_FAMILY_SIZE] = supporterTotalSize.ToString();
        _fieldData[FieldKeys.SUPPORTER_TOTAL_INCOME_MONTHLY] = FormatDecimal(supporterTotalIncome);
        _fieldData[FieldKeys.SUPPORTER_PER_CAPITA_INCOME_MONTHLY] = supporterTotalSize > 0
            ? FormatDecimal(supporterTotalIncome / supporterTotalSize)
            : "0.00";
        LogBusiness("模板74赡养义务人合计",
            ("TotalSize", supporterTotalSize.ToString()),
            ("TotalIncome", supporterTotalIncome.ToString()),
            ("PerCapita", _fieldData[FieldKeys.SUPPORTER_PER_CAPITA_INCOME_MONTHLY]));

        // 加载照料人 + 能力鉴定（特困分散供养协议/照料服务协议/特困审核确认表/入户调查表用）
        StatusText = "正在加载照料人及能力鉴定...";
        List<Caregiver>? caregivers = null;
        using var careCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var caregiversResult = await _caregiverService.GetByApplicationIdAsync(applicationId, careCts.Token);
        if (caregiversResult.HasValue)
        {
            caregivers = caregiversResult.Value;
            _cachedCaregivers = caregivers;
        }

        CapabilityAssessment? capability = null;
        var capResult = await _capabilityAssessmentService.GetByApplicationIdAsync(applicationId, careCts.Token);
        if (capResult.HasValue)
        {
            capability = capResult.Value;
            _cachedCapabilityAssessment = capability;
        }

        // 特困入户调查表：照料情况/健康评估/日常照料/家庭状况（此前传 null 导致永远走默认文案）
        _fieldData[FieldKeys.DESTITUTE_CAREGIVER_SITUATION] = BuildDestituteCaregiverSituation(app, caregivers);
        _fieldData[FieldKeys.DESTITUTE_DAILY_CARE] = BuildDestituteDailyCare(app, caregivers);
        _fieldData[FieldKeys.DESTITUTE_HEALTH_ASSESSMENT] = BuildDestituteHealthAssessment(app, membersResult.Value);
        _fieldData[FieldKeys.DESTITUTE_FAMILY_STATUS] = BuildDestituteFamilyStatus(app, membersResult.Value);

        // 自理能力三档（优先使用能力鉴定结论）+ 六项明细（逐项勾选式）
        _fieldData[FieldKeys.DESTITUTE_SELF_CARE_ABILITY] = BuildSelfCareAbility(app, capability);
        _fieldData[FieldKeys.DESTITUTE_SELF_CARE_DETAIL] = BuildSelfCareDetail(app, capability);
        _fieldData[FieldKeys.DESTITUTE_CARE_LEVEL] = BuildCareLevel(app, capability);

        // 能力鉴定字段（特困审核确认表"生活自理情况"）
        _fieldData[FieldKeys.CAPABILITY_SELF_CARE_LEVEL] = BuildSelfCareAbility(app, capability);
        _fieldData[FieldKeys.CAPABILITY_COMPLETED_ITEMS] = capability != null ? capability.CompletedItems.ToString() : "";
        _fieldData[FieldKeys.CAPABILITY_ASSESSMENT_DATE] = capability != null ? capability.AssessmentDate.ToString("yyyy-MM-dd") : "";
        _fieldData[FieldKeys.CAPABILITY_ASSESSOR] = capability?.AssessorName ?? "";

        // 照料服务协议（模板77）：取第一位照料人
        if (caregivers != null && caregivers.Count > 0)
        {
            var cg = caregivers[0];
            _fieldData[FieldKeys.CAREGIVER_NAME] = cg.Name ?? "";
            _fieldData[FieldKeys.CAREGIVER_ID_CARD] = cg.IdCard ?? "";
            _fieldData[FieldKeys.CAREGIVER_RELATIONSHIP] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, cg.Relationship ?? "");
            _fieldData[FieldKeys.CAREGIVER_PHONE] = cg.Phone ?? "";
            _fieldData[FieldKeys.CAREGIVER_GENDER] = _dictCacheService.GetValue(DictionaryTypeCodes.Gender, cg.Gender ?? "") ?? cg.Gender ?? "";
            _fieldData[FieldKeys.CAREGIVER_AGE] = cg.Age > 0 ? cg.Age.ToString() : "";
            _fieldData[FieldKeys.CAREGIVER_ADDRESS] = cg.Address ?? "";
            _fieldData[FieldKeys.CAREGIVER_WORK_UNIT] = cg.WorkUnit ?? "";
            _fieldData[FieldKeys.CAREGIVER_BANK_NAME] = cg.BankName ?? "";
            _fieldData[FieldKeys.CAREGIVER_BANK_ACCOUNT] = cg.BankAccount ?? "";
            // 照料护理费：分散供养+能力鉴定时按最低工资公式实时计算（跟随配置更新），否则用落库值
            var careAmount = await ResolveCareAllowanceForPrintAsync(app, capability);
            _fieldData["CAREGIVER_SUBSIDY"] = careAmount > 0 ? $"{FormatDecimal(careAmount)}元" : "";
            _fieldData[FieldKeys.CAREGIVER_SUBSIDY_AMOUNT] = careAmount > 0 ? FormatDecimal(careAmount) : "";
            _fieldData[FieldKeys.CAREGIVER_SUBSIDY_UPPER] = careAmount > 0 ? ConvertToChineseAmount(careAmount) : "";
        }
        // 批D2 清理：原 APPLICANT_PHONE 裸串供给已删（T221 config 已迁 CONTACT_PHONE，dict A/B L688/1792 同源同值）

        // 声明类模板专用字段：配偶信息、户主所在市、当前日期
        _fieldData[FieldKeys.SPOUSE_NAME] = "";
        _fieldData[FieldKeys.SPOUSE_GENDER] = "";
        _fieldData[FieldKeys.SPOUSE_ID_CARD] = "";
        _fieldData[FieldKeys.HEAD_CITY] = app.City ?? "";
        _fieldData[FieldKeys.CURRENT_DATE] = DateTime.Now.ToString("yyyy年M月d日");
        if (membersResult.HasValue)
        {
            var spouse = membersResult.Value.FirstOrDefault(m =>
                m.RelationshipToHead == "Spouse" && !m.IsHouseholdHead);
            if (spouse != null)
            {
                _fieldData[FieldKeys.SPOUSE_NAME] = spouse.Name ?? "";
                _fieldData[FieldKeys.SPOUSE_GENDER] = AddressResolver.ExtractGenderFromIdCard(spouse.IdCard);
                _fieldData[FieldKeys.SPOUSE_ID_CARD] = spouse.IdCard ?? "";
            }
        }

        // 构建赡养人表格数据（用于赡养费承诺书模板按人迭代）
        _supporterTableData.Clear();
        if (supporters.Count > 0)
        {
            // 查找配偶信息
            string spouseInfo = "";
            if (_cachedFamilyMembers != null)
            {
                var spouse = _cachedFamilyMembers.FirstOrDefault(m =>
                    m.RelationshipToHead == "Spouse" && !m.IsHouseholdHead);
                if (spouse != null)
                {
                    var spouseGender = AddressResolver.ExtractGenderFromIdCard(spouse.IdCard);
                    var spouseAge = AddressResolver.ExtractAgeFromIdCard(spouse.IdCard);
                    var spouseRel = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, spouse.RelationshipToHead ?? "");
                    spouseInfo = $"{spouse.Name} {spouseGender} {spouseAge}岁 {spouseRel}";
                }
            }

            foreach (var s in supporters)
            {
                var supporterRel = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, s.RelationshipToHead);
                var supporterInfo = $"{s.Name} {DisplayGender(s.Gender)} {(s.Age ?? 0)}岁 {supporterRel}";

                _supporterTableData.Add(new Dictionary<string, string>
                {
                    ["SUPPORTER_NAME"] = s.Name,
                    ["SUPPORTER_GENDER"] = DisplayGender(s.Gender),
                    ["SUPPORTER_AGE"] = s.Age?.ToString() ?? "",
                    ["SUPPORTER_RELATION"] = supporterRel,
                    ["SUPPORTER_INFO"] = supporterInfo,
                    ["SPOUSE_INFO"] = spouseInfo,
                    ["SUPPORT_FEE"] = s.MonthlySupportFee > 0 ? FormatDecimal(s.MonthlySupportFee) : "",
                    ["SUPPORT_FEE_CHINESE"] = s.MonthlySupportFee > 0 ? ConvertToChineseAmount(s.MonthlySupportFee) : "",
                    ["ANNUAL_SUPPORT_FEE"] = s.AnnualSupportFee > 0 ? FormatDecimal(s.AnnualSupportFee) : "",
                });
            }
        }

        // 加载经济明细数据（务工详情、财产详情等）
        StatusText = "正在加载经济明细...";
        LogBusiness("开始加载经济明细", ("ApplicationId", applicationId.ToString()));
        using var economicCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        economicCts.CancelAfter(TimeSpan.FromSeconds(30));
        var economicResult = await _economicDetailService.LoadAllAsync(applicationId, economicCts.Token);
        LogBusiness("经济明细查询完成", ("IsSuccess", economicResult.IsSuccess.ToString()));

        // 农业补贴折算条件注记（比例≠100% 时非空），经济明细加载成功后计算，供下方 INCOME_SUBSIDY 等输出附加
        var subsidyRatioNote = "";

        if (economicResult.HasValue)
        {
            var economic = economicResult.Value;
            subsidyRatioNote = SubsidyRatioHelper.BuildNote(economic.Subsidies);
            LogBusiness("经济明细数据",
                ("LaborIncomes", (economic.LaborIncomes?.Count ?? 0).ToString()),
                ("BreedingIncomes", (economic.BreedingIncomes?.Count ?? 0).ToString()),
                ("FamilyProperties", (economic.FamilyProperties?.Count ?? 0).ToString()),
                ("Vehicles", (economic.Vehicles?.Count ?? 0).ToString()),
                ("FinancialAssets", (economic.FinancialAssets?.Count ?? 0).ToString()));

            // 养殖业收入
            var breedingIncome = economic.BreedingIncomes?.Sum(x => x.AnnualIncome) ?? 0m;
            _fieldData[FieldKeys.INCOME_BREEDING] = FormatDecimal(breedingIncome) + "元";

            // 务工收入详情（索引字段，最多2条）
            if (economic.LaborIncomes != null)
            {
                for (int i = 0; i < economic.LaborIncomes.Count && i < 2; i++)
                {
                    var labor = economic.LaborIncomes[i];
                    var suffix = i + 1;
                    _fieldData[$"{FieldKeys.LABOR_LOCATION}_{suffix}"] = labor.WorkUnit ?? "";
                    _fieldData[$"{FieldKeys.LABOR_TYPE}_{suffix}"] =
                        IncomeDetailTypeMapper.GetLaborSubTypeDisplay(labor.IncomeSubType);
                }
            }

            // 房产信息
            if (economic.FamilyProperties != null && economic.FamilyProperties.Count > 0)
            {
                var property = economic.FamilyProperties[0];
                _fieldData[FieldKeys.PROPERTY_RENTAL] = property.HousingNature?.Contains("租赁") == true ? "是" : "否";
                _fieldData[FieldKeys.PROPERTY_BUILDING_AREA] = FormatDecimal(property.Area);
                _fieldData[FieldKeys.PROPERTY_PRIVATE] = property.HousingNature?.Contains("自有") == true ? "是" : "否";
                _fieldData[FieldKeys.PROPERTY_STRUCTURE] = property.HousingStructure ?? "";
            }
            else
            {
                _fieldData[FieldKeys.PROPERTY_RENTAL] = "否";
                _fieldData[FieldKeys.PROPERTY_BUILDING_AREA] = "0";
                _fieldData[FieldKeys.PROPERTY_PRIVATE] = "否";
                _fieldData[FieldKeys.PROPERTY_STRUCTURE] = "";
            }

            // 车辆信息（使用格式化描述，不覆盖模板8的描述）
            if (economic.Vehicles != null && economic.Vehicles.Count > 0)
            {
                // PROPERTY_VEHICLE 已在字典初始化时由 BuildVehicleDesc 设置，此处不再覆盖
                // 仅更新其他车辆相关字段
            }
            else
            {
                _fieldData[FieldKeys.PROPERTY_VEHICLE] = "";
            }

            // 金融资产
            if (economic.FinancialAssets != null && economic.FinancialAssets.Count > 0)
            {
                var financial = economic.FinancialAssets[0];
                _fieldData[FieldKeys.PROPERTY_DEPOSIT] = FormatDecimal(financial.BankDepositAmount);
                _fieldData[FieldKeys.PROPERTY_SECURITY] = FormatDecimal(financial.SecuritiesAmount);
                _fieldData[FieldKeys.PROPERTY_FUND] = "0";
                _fieldData[FieldKeys.PROPERTY_INSURANCE] = FormatDecimal(financial.CommercialInsuranceAmount);
                _fieldData[FieldKeys.PROPERTY_BUSINESS_REG] = "0";
                _fieldData[FieldKeys.PROPERTY_BOND] = "0";
                _fieldData[FieldKeys.PROPERTY_OTHER] = "0";
            }
            else
            {
                _fieldData[FieldKeys.PROPERTY_DEPOSIT] = "0";
                _fieldData[FieldKeys.PROPERTY_SECURITY] = "0";
                _fieldData[FieldKeys.PROPERTY_FUND] = "0";
                _fieldData[FieldKeys.PROPERTY_INSURANCE] = "0";
                _fieldData[FieldKeys.PROPERTY_BUSINESS_REG] = "0";
                _fieldData[FieldKeys.PROPERTY_BOND] = "0";
                _fieldData[FieldKeys.PROPERTY_OTHER] = "0";
            }

            // 土地确权信息
            if (economic.LandConfirmationGroups != null && economic.LandConfirmationGroups.Count > 0)
            {
                var totalConfirmedArea = economic.LandConfirmationGroups.Sum(g => g.TotalArea);
                _fieldData[FieldKeys.TOTAL_CONFIRMED_LAND_AREA] = FormatDecimal((decimal)totalConfirmedArea);
            }

            // 档案_定期复核审批表：副业种类/数量（经营类明细汇总）+ 财产性收入明细叙述
            var businessTypes = economic.BusinessIncomes?
                .Select(x => IncomeDetailTypeMapper.GetBusinessSubTypeDisplay(x.VendorType))
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct()
                .ToList() ?? new List<string>();
            _fieldData[FieldKeys.SIDEBUSINESS_TYPE] = string.Join("、", businessTypes);
            _fieldData[FieldKeys.SIDEBUSINESS_COUNT] = (economic.BusinessIncomes?.Count ?? 0).ToString();
            _fieldData[FieldKeys.INCOME_PROPERTY_DESC] = economic.PropertyIncomes is { Count: > 0 }
                ? string.Join("；", economic.PropertyIncomes.Select(p =>
                    $"{(string.IsNullOrWhiteSpace(p.IncomeType) ? "财产性" : IncomeDetailTypeMapper.GetPropertyIncomeTypeDisplay(p.IncomeType))}"
                    + $"{(string.IsNullOrWhiteSpace(p.PropertyDescription) ? "" : $"({p.PropertyDescription})")}"
                    + $"{FormatDecimal(p.Amount)}元"))
                : "";
        }

        // 收入状况（以 Application 表汇总字段为准，明细表仅用于详情补充）
        // 【年值基准】月值项（务工/经营/财产/转移/赡养/其他/刚性）主表存月，农村打印×12 年化；
        // 年值项（赡养/土地/补贴）主表存年，直接显示（城市打印时赡养÷12 转月）。
        StatusText = "正在计算收入数据...";
        LogBusiness("开始计算收入数据", ("HukouType", app.HukouType ?? ""));
        var isRural = app.HukouType != "Urban";
        var monthToDisplay = isRural ? 12m : 1m;

        // 档案_定期复核审批表收入行：标签在单元格文字里已含"收入"，值格统一补"元"单位
        // 打印口径（2026-11 业务确认）：{务工收入} = 务工明细月值 + 转移性（工资性）收入月值。
        // 入户调查表/定期复核审批表/特困入户调查表三张模板都没有"转移性收入"行，
        // 不并入则分项加总 ≠ 家庭总收入（奚德芳：务工0 + 其他0 vs 家庭总收入2000）。
        // INCOME_TRANSFER 键当前无任何模板引用，不存在重复显示。
        _fieldData[FieldKeys.INCOME_LABOR] = FormatDecimal(
            (app.WorkIncomeTotal + app.TransferIncomeTotal) * monthToDisplay) + "元";
        _fieldData[FieldKeys.INCOME_BUSINESS] = FormatDecimal(app.BusinessIncomeTotal * monthToDisplay) + "元";
        _fieldData[FieldKeys.INCOME_TRANSFER] = FormatDecimal(app.TransferIncomeTotal * monthToDisplay);
        // 财产性收入 = 月财产性收入(×12) + 年土地收入 + 年补贴
        _fieldData[FieldKeys.INCOME_PROPERTY] = FormatDecimal(
            app.PropertyIncomeTotal * monthToDisplay
            + app.LandIncomeTotal + app.SubsidyTotal) + "元";
        _fieldData[FieldKeys.INCOME_ALIMONY] = FormatDecimal(
            isRural ? app.AlimonyIncome : Math.Round(app.AlimonyIncome / 12m, 2)) + "元";
        _fieldData[FieldKeys.INCOME_OTHER] = FormatDecimal(app.OtherIncomeTotal * monthToDisplay) + "元";
        _fieldData[FieldKeys.INCOME_SUBSIDY] = FormatDecimal(app.SubsidyTotal) + subsidyRatioNote;  // 年收入直接显示；折算后附条件注记
        _fieldData[FieldKeys.INCOME_LAND] = FormatDecimal(app.LandIncomeTotal);  // 年收入直接显示

        // 总收入：农村打印年值权威口径（TotalAnnualIncome），城市打印月值（年÷12）——单点 FormatIncomeByHukou
        var annualTotal = app.TotalAnnualIncome;
        _fieldData[FieldKeys.INCOME_TOTAL] = FormatIncomeByHukou(app.HukouType, annualTotal);
        _fieldData[FieldKeys.INCOME_RIGID_EXPENDITURE] = BuildRigidExpenditureDisplay(app, economicDetail);

        LogBusiness("收入数据计算完成",
            ("WorkIncome", app.WorkIncomeTotal.ToString()),
            ("BusinessIncome", app.BusinessIncomeTotal.ToString()),
            ("TotalAnnualIncome", annualTotal.ToString()));

        // 土地面积信息（从申请表获取）
        StatusText = "正在处理土地信息...";
        _fieldData[FieldKeys.FAMILY_LAND_AREA] = app.FamilyLandArea > 0 ? FormatDecimal(app.FamilyLandArea) : "0";
        _fieldData[FieldKeys.SELF_FARMED_LAND_AREA] = app.SelfFarmedLandArea > 0 ? FormatDecimal(app.SelfFarmedLandArea) : "0";
        _fieldData[FieldKeys.SUBLEASED_LAND_AREA] = app.SubleasedLandArea > 0 ? FormatDecimal(app.SubleasedLandArea) : "0";
        _fieldData[FieldKeys.CONTRACTED_LAND_AREA] = app.ContractedLandArea > 0 ? FormatDecimal(app.ContractedLandArea) : "0";
        _fieldData[FieldKeys.LAND_INCOME_TOTAL] = app.LandIncomeTotal > 0 ? FormatDecimal(app.LandIncomeTotal) : "0";

        // 档案_定期复核审批表：刚性支出+财产豁免（两段拼接）、复核组（最近一条复核/变更记录，含死亡与成员变更流程）
        _fieldData[FieldKeys.RIGID_AND_EXEMPTION] =
            $"{_fieldData.GetValueOrDefault(FieldKeys.RIGID_EXPENDITURE_DETAIL, "")}；{_fieldData.GetValueOrDefault(FieldKeys.PROPERTY_EXEMPTION_SITUATION, "")}";

        // 复核组：{定期复核情况}/{复核时间}/{待遇变化分类}/{待遇变化金额}（按流程分支，见 ApplyReviewGroupAsync）
        await ApplyReviewGroupAsync(app, applicationId);

        // 渐退期审批表（GP_*）与增员减员调整表（ADJ_*）：原先只在 PC ArchiveProductionViewModel.Sidebar 填充，
        // PC 打印改走本共享 Builder 后全部丢失（增员减员调整表打印全空/渐退期表同隐患）；迁入共享源三端同源。
        await ApplyGraceGroupAsync(app, applicationId, subsidyRatioNote);
        await ApplyMemberChangeGroupAsync(app, applicationId);

        LogBusiness("LoadApplicationDataAsync 完成", ("ApplicationId", applicationId.ToString()), ("FieldCount", _fieldData.Count.ToString()));
        return true;
    }

    /// <summary>
    /// 渐退期审批表字段组（GP_*）：基础 8 项（户主/人口/分类/地址/电话等）不依赖渐退行，
    /// 有渐退记录时再填变动说明/月数/起止/退出说明（取最近一条，含已退出）。
    /// </summary>
    private async Task ApplyGraceGroupAsync(ApplicationEntity app, long applicationId, string subsidyRatioNote)
    {
        _fieldData[FieldKeys.GP_HEAD_NAME] = app.ApplicantName ?? "";
        _fieldData[FieldKeys.GP_HEAD_GENDER] = ResolveGender(app.ApplicantIdCard, app.Gender);
        _fieldData[FieldKeys.GP_HEAD_ID_CARD] = app.ApplicantIdCard ?? "";
        _fieldData[FieldKeys.GP_HEAD_AGE] = (IdCardValidator.ExtractAge(app.ApplicantIdCard ?? "") ?? 0).ToString();
        _fieldData[FieldKeys.GP_FAMILY_SIZE] = app.FamilySize.ToString();
        _fieldData[FieldKeys.GP_CLASSIFICATION] = ClassificationConstants.ConvertToFullName(_docClassification);
        _fieldData[FieldKeys.GP_ADDRESS] = AddressResolver.BuildAddressFromText(app.District, app.Town, app.Community, app.Address);
        _fieldData[FieldKeys.GP_PHONE] = app.ApplicantPhone ?? "";
        _fieldData[FieldKeys.GP_AUDIT_TIME] = DateTime.Now.ToString("yyyy年M月d日");

        var graceRes = await _gracePeriodService.GetLatestAsync(applicationId);
        if (!graceRes.HasValue || graceRes.Value is null)
        {
            if (graceRes.IsFailure)
                _logger.Warn($"渐退期记录查询失败（渐退期审批表动态字段留空）: ApplicationId={applicationId}, {graceRes.ErrorCode} {graceRes.Message}");
            return;
        }

        var grace = graceRes.Value;
        _fieldData[FieldKeys.GP_CHANGE_DETAIL] = await BuildGraceChangeDetailAsync(app, grace, subsidyRatioNote);
        _fieldData[FieldKeys.GP_PERIOD_MONTHS] = grace.GracePeriodMonths?.ToString() ?? "";
        _fieldData[FieldKeys.GP_START] = grace.StartDate?.ToString("yyyy年M月d日") ?? "";
        _fieldData[FieldKeys.GP_END] = grace.EndDate?.ToString("yyyy年M月d日") ?? "";
        var gpStartText = grace.StartDate?.ToString("yyyy年M月d日") ?? "";
        var gpEndText = grace.EndDate?.ToString("yyyy年M月d日") ?? "";
        _fieldData[FieldKeys.GP_PERIOD_RANGE] =
            string.IsNullOrEmpty(gpStartText) && string.IsNullOrEmpty(gpEndText) ? ""
            : string.IsNullOrEmpty(gpStartText) ? $"渐退期至{gpEndText}为止"
            : string.IsNullOrEmpty(gpEndText) ? $"渐退期自{gpStartText}起"
            : $"渐退期自{gpStartText}起，至{gpEndText}为止";
        _fieldData[FieldKeys.GP_EXIT_SITUATION] = await BuildGraceExitSituationAsync(app, grace);
    }

    /// <summary>
    /// 增员减员调整表字段组（ADJ_*）：表头公共字段无条件填；变更记录/逐人增减明细挂在旧档时经
    /// new_application_id 关联到新档（GetMemberChangeRecordsAsync/GetMemberAdjustEntriesAsync 已含 OR 关联）。
    /// 金额口径：渐退期内 0.00 → 有保障金变更登记取登记差额 → 否则旧记录差额累加且须过登记阈值。
    /// </summary>
    private async Task ApplyMemberChangeGroupAsync(ApplicationEntity app, long applicationId)
    {
        var changeRes = await _changeService.GetMemberChangeRecordsAsync(applicationId, 5);
        var graceRes = await _gracePeriodService.GetLatestAsync(applicationId);

        // 审批时间走档案文书时间轴（停旧建新复核归档按所在 B 线周期当月工单 → 845 为 2026-12-15）
        var (_, tlAdj) = ResolveBusinessAnchor(app, _cachedHouseholdSurvey?.SurveyDate);
        var adjAuditTime = tlAdj.AuditDate;

        _fieldData[FieldKeys.ADJ_HEAD_NAME] = app.ApplicantName ?? "";
        _fieldData[FieldKeys.ADJ_HEAD_GENDER] = ResolveGender(app.ApplicantIdCard, app.Gender);
        _fieldData[FieldKeys.ADJ_HEAD_BIRTH] = IdCardValidator.ExtractBirthDate(app.ApplicantIdCard ?? "")?.ToString("yyyy-MM-dd") ?? "";
        _fieldData[FieldKeys.ADJ_HEAD_NATION] = _dictCacheService.GetValue(DictionaryTypeCodes.Ethnicities, app.Ethnicity ?? "");
        _fieldData[FieldKeys.ADJ_HEAD_FAMILY_SIZE] = app.FamilySize.ToString();
        _fieldData[FieldKeys.ADJ_HEAD_FAMILY_TYPE] = app.HukouType ?? "";
        _fieldData[FieldKeys.ADJ_HEAD_ADDRESS] = AddressResolver.BuildAddressFromText(app.District, app.Town, app.Community, app.Address);
        _fieldData[FieldKeys.ADJ_HEAD_CLASSIFICATION] = _docClassification;
        _fieldData[FieldKeys.ADJ_HEAD_HUKOU] = await ResolveHukouAddressAsync(app);
        _fieldData[FieldKeys.ADJ_HEAD_ID_CARD] = app.ApplicantIdCard ?? "";
        // 执行时间 = 审批时间的次月 1 号（与模板1 复核组 {审核次月日期} 同口径）
        _fieldData[FieldKeys.ADJ_EFFECTIVE_DATE] =
            new DateTime(adjAuditTime.Year, adjAuditTime.Month, 1).AddMonths(1).ToString("yyyy年M月1日");

        if (!changeRes.HasValue || changeRes.Value is not { Count: > 0 })
        {
            if (changeRes.IsFailure)
                _logger.Warn($"增减员调整表：变更记录查询失败，仅输出表头: ApplicationId={applicationId}, {changeRes.ErrorCode} {changeRes.Message}");
            return;
        }

        int addCount = 0, removeCount = 0;
        decimal amountDiff = 0;
        static bool IsRemoveType(string t) => t is "MemberDeath" or "MemberRemove" or "HouseholdDeath";
        foreach (var ch in changeRes.Value)
        {
            var chType = ch.ChangeType ?? "";
            var oldAmt = ch.OldGuaranteeAmount ?? 0;
            var newAmt = ch.NewGuaranteeAmount ?? 0;
            if (IsRemoveType(chType)) removeCount++;
            else if (chType is "MemberAdd" or "MemberModify" or "HouseholdHeadChange") addCount++;
            amountDiff += newAmt - oldAmt;
        }

        var inGracePeriod = graceRes.HasValue && graceRes.Value is { IsActive: true };
        var registrationRes = await _changeService.GetLatestFundChangeRegistrationAsync(applicationId);
        if (registrationRes.IsFailure)
            _logger.Warn($"增减员调整表：保障金变更登记查询失败，按无登记分支计算: ApplicationId={applicationId}, {registrationRes.ErrorCode} {registrationRes.Message}");
        var registration = registrationRes.IsSuccess ? registrationRes.Value : null;
        if (inGracePeriod)
        {
            amountDiff = 0m;
        }
        else if (registration != null)
        {
            amountDiff = registration.NewGuaranteeAmount - registration.OldGuaranteeAmount;
        }
        else if (!FundChangeThresholdHelper.MeetsThreshold(amountDiff))
        {
            amountDiff = 0m;
        }

        if (amountDiff > 0)
        {
            _fieldData[FieldKeys.ADJ_INCREASE_AMOUNT] = amountDiff.ToString("N2");
            _fieldData[FieldKeys.ADJ_DECREASE_AMOUNT] = "0.00";
        }
        else
        {
            _fieldData[FieldKeys.ADJ_INCREASE_AMOUNT] = "0.00";
            _fieldData[FieldKeys.ADJ_DECREASE_AMOUNT] = global::System.Math.Abs(amountDiff).ToString("N2");
        }

        var adjustRes = await _changeService.GetMemberAdjustEntriesAsync(applicationId, 5);
        var adjustEntries = adjustRes.HasValue && adjustRes.Value is not null
            ? adjustRes.Value
            : new List<MemberAdjustEntry>();
        if (adjustRes.IsFailure)
            _logger.Warn($"增减员调整表：逐人明细加载失败，人员槽留空: ApplicationId={applicationId}, {adjustRes.ErrorCode} {adjustRes.Message}");

        var addAll = adjustEntries
            .Where(e => string.Equals(e.Direction, DictionaryConstants.ChangeType.MEMBER_ADD, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var removeAll = adjustEntries
            .Where(e => string.Equals(e.Direction, DictionaryConstants.ChangeType.MEMBER_REMOVE, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (addAll.Count > 0) addCount = addAll.Count;
        if (removeAll.Count > 0) removeCount = removeAll.Count;

        for (var slot = 0; slot < addAll.Count && slot < 3; slot++)
            FillAdjustSlot(isAdd: true, slot + 1, addAll[slot]);
        for (var slot = 0; slot < removeAll.Count && slot < 3; slot++)
            FillAdjustSlot(isAdd: false, slot + 1, removeAll[slot]);

        // 镇政府意见-家庭具体情况 = 逐人增减摘要 + 定期复核情况全文（复核组已先行装配）
        var summaryParts = new List<string>();
        foreach (var e in removeAll.Take(3))
        {
            var reason = ResolveAdjustShortReason(e);
            summaryParts.Add(string.IsNullOrEmpty(reason) ? $"减员：{e.Name}" : $"减员：{e.Name}（{reason}）");
        }
        foreach (var e in addAll.Take(3))
        {
            var reason = ResolveAdjustShortReason(e);
            summaryParts.Add(string.IsNullOrEmpty(reason) ? $"增员：{e.Name}" : $"增员：{e.Name}（{reason}）");
        }
        var adjustSummary = string.Join("；", summaryParts);
        var reviewSituation = _fieldData.GetValueOrDefault(FieldKeys.REVIEW_SITUATION, "");
        var familyFallback = $"{app.ApplicantName}户，家庭人口{app.FamilySize}人，" +
            $"{ClassificationConstants.ConvertToFullName(_docClassification)}，月保障金{FormatDecimal(app.TotalGuaranteeAmount)}元";
        _fieldData[FieldKeys.ADJ_FAMILY_DETAIL] = string.IsNullOrWhiteSpace(reviewSituation)
            ? (string.IsNullOrWhiteSpace(adjustSummary) ? familyFallback : $"{adjustSummary}。{familyFallback}")
            : string.IsNullOrWhiteSpace(adjustSummary) ? reviewSituation : $"{adjustSummary}。{reviewSituation}";
        _fieldData[FieldKeys.ADJ_CHANGE_SUMMARY] = $"增员{addCount}人，减员{removeCount}人";
        _fieldData[FieldKeys.ADJ_ADD_COUNT] = addCount.ToString();
        _fieldData[FieldKeys.ADJ_REMOVE_COUNT] = removeCount.ToString();
    }

    /// <summary>增/减员槽位填充（槽位 1..3）：关系/身体状况走字典显示值、性别按身份证推导、收入按年值。</summary>
    private void FillAdjustSlot(bool isAdd, int slot, MemberAdjustEntry entry)
    {
        var name = entry.Name ?? "";
        var idCard = entry.IdCard ?? "";
        var gender = ResolveGender(idCard, entry.Gender);
        var relation = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, entry.RelationshipToHead ?? "");
        var health = _dictCacheService.GetValue(DictionaryTypeCodes.HealthStatuses, entry.HealthStatus ?? "");
        var workplace = entry.WorkUnit ?? "";
        var income = entry.AnnualIncome > 0 ? $"{entry.AnnualIncome:N2}元/年" : "";
        var reason = ResolveAdjustShortReason(entry);

        if (isAdd)
        {
            switch (slot)
            {
                case 1:
                    _fieldData[FieldKeys.ADJ_ADD_NAME_1] = name; _fieldData[FieldKeys.ADJ_ADD_ID_CARD_1] = idCard;
                    _fieldData[FieldKeys.ADJ_ADD_GENDER_1] = gender; _fieldData[FieldKeys.ADJ_ADD_RELATION_1] = relation;
                    _fieldData[FieldKeys.ADJ_ADD_HEALTH_1] = health; _fieldData[FieldKeys.ADJ_ADD_WORKPLACE_1] = workplace;
                    _fieldData[FieldKeys.ADJ_ADD_REASON_1] = reason; _fieldData[FieldKeys.ADJ_ADD_INCOME_1] = income;
                    break;
                case 2:
                    _fieldData[FieldKeys.ADJ_ADD_NAME_2] = name; _fieldData[FieldKeys.ADJ_ADD_ID_CARD_2] = idCard;
                    _fieldData[FieldKeys.ADJ_ADD_GENDER_2] = gender; _fieldData[FieldKeys.ADJ_ADD_RELATION_2] = relation;
                    _fieldData[FieldKeys.ADJ_ADD_HEALTH_2] = health; _fieldData[FieldKeys.ADJ_ADD_WORKPLACE_2] = workplace;
                    _fieldData[FieldKeys.ADJ_ADD_REASON_2] = reason; _fieldData[FieldKeys.ADJ_ADD_INCOME_2] = income;
                    break;
                case 3:
                    _fieldData[FieldKeys.ADJ_ADD_NAME_3] = name; _fieldData[FieldKeys.ADJ_ADD_ID_CARD_3] = idCard;
                    _fieldData[FieldKeys.ADJ_ADD_GENDER_3] = gender; _fieldData[FieldKeys.ADJ_ADD_RELATION_3] = relation;
                    _fieldData[FieldKeys.ADJ_ADD_HEALTH_3] = health; _fieldData[FieldKeys.ADJ_ADD_WORKPLACE_3] = workplace;
                    _fieldData[FieldKeys.ADJ_ADD_REASON_3] = reason; _fieldData[FieldKeys.ADJ_ADD_INCOME_3] = income;
                    break;
            }
            return;
        }

        switch (slot)
        {
            case 1:
                _fieldData[FieldKeys.ADJ_REMOVE_NAME_1] = name; _fieldData[FieldKeys.ADJ_REMOVE_ID_CARD_1] = idCard;
                _fieldData[FieldKeys.ADJ_REMOVE_GENDER_1] = gender; _fieldData[FieldKeys.ADJ_REMOVE_RELATION_1] = relation;
                _fieldData[FieldKeys.ADJ_REMOVE_HEALTH_1] = health; _fieldData[FieldKeys.ADJ_REMOVE_WORKPLACE_1] = workplace;
                _fieldData[FieldKeys.ADJ_REMOVE_REASON_1] = reason; _fieldData[FieldKeys.ADJ_REMOVE_INCOME_1] = income;
                break;
            case 2:
                _fieldData[FieldKeys.ADJ_REMOVE_NAME_2] = name; _fieldData[FieldKeys.ADJ_REMOVE_ID_CARD_2] = idCard;
                _fieldData[FieldKeys.ADJ_REMOVE_GENDER_2] = gender; _fieldData[FieldKeys.ADJ_REMOVE_RELATION_2] = relation;
                _fieldData[FieldKeys.ADJ_REMOVE_HEALTH_2] = health; _fieldData[FieldKeys.ADJ_REMOVE_WORKPLACE_2] = workplace;
                _fieldData[FieldKeys.ADJ_REMOVE_REASON_2] = reason; _fieldData[FieldKeys.ADJ_REMOVE_INCOME_2] = income;
                break;
            case 3:
                _fieldData[FieldKeys.ADJ_REMOVE_NAME_3] = name; _fieldData[FieldKeys.ADJ_REMOVE_ID_CARD_3] = idCard;
                _fieldData[FieldKeys.ADJ_REMOVE_GENDER_3] = gender; _fieldData[FieldKeys.ADJ_REMOVE_RELATION_3] = relation;
                _fieldData[FieldKeys.ADJ_REMOVE_HEALTH_3] = health; _fieldData[FieldKeys.ADJ_REMOVE_WORKPLACE_3] = workplace;
                _fieldData[FieldKeys.ADJ_REMOVE_REASON_3] = reason; _fieldData[FieldKeys.ADJ_REMOVE_INCOME_3] = income;
                break;
        }
    }

    /// <summary>增减员槽位短原因（格子仅 6 字）：优先逐人登记原因名，死亡类流程按变更类型兜底，其余留空。</summary>
    private static string ResolveAdjustShortReason(MemberAdjustEntry entry)
    {
        var reason = entry.ReasonName?.Trim() ?? "";
        if (reason.Length == 0)
        {
            reason = entry.ChangeType switch
            {
                DictionaryConstants.ChangeType.HOUSEHOLD_DEATH => "原户主死亡",
                DictionaryConstants.ChangeType.MEMBER_DEATH => "人员死亡",
                _ => ""
            };
        }
        return reason.Length > 6 ? reason[..6] : reason;
    }

    /// <summary>性别展示值：身份证号推导优先，无有效证件号时回退登记值。</summary>
    private static string ResolveGender(string? idCard, string? fallback)
    {
        var gender = AddressResolver.ExtractGenderFromIdCard(idCard);
        return gender == "-" ? (fallback ?? "") : gender;
    }
    private async Task<string> GetCivilAssistantNameAsync()
    {
        try
        {
            var userId = _userId;
            if (userId <= 0) return "未配";

            var userService = _serviceProvider.GetRequiredService<IUserService>();
            var userResult = await userService.GetByIdAsync(userId);
            if (userResult.HasValue)
                return userResult.Value.FullName ?? "未配";

            return "未配";
        }
        catch (Exception ex)
        {
            _logger.Warn($"获取民政助理姓名异常，文书该字段将显示「未配」: {ex.Message}");
            return "未配";
        }
    }

    /// <summary>
    /// 当前登录经办人的证件号与职务（档案 {经办身份证号}{经办人员职务} 数据源，取 users 表 IdentityCard/Position）。
    /// 无登录态 / 查询失败时返回空串——占位符按空替换，不把"未配"之类的兜底文案打到协议上。
    /// </summary>
    private async Task<(string IdCard, string Position)> GetOperatorIdentityAsync()
    {
        try
        {
            var userId = _userId;
            if (userId <= 0) return ("", "");

            var userService = _serviceProvider.GetRequiredService<IUserService>();
            var userResult = await userService.GetByIdAsync(userId);
            if (userResult.HasValue)
                return (userResult.Value.IdentityCard ?? "", userResult.Value.Position ?? "");

            return ("", "");
        }
        catch (Exception ex)
        {
            _logger.Warn($"获取经办人证件/职务异常，文书该字段将为空: {ex.Message}");
            return ("", "");
        }
    }

    private async Task<OrganizationInfoDto> GetOrganizationInfoAsync()
    {
        var orgId = _organizationId;
        if (orgId <= 0)
            return new OrganizationInfoDto("-", "-", "-", "-", "-", "-");

        try
        {
            var orgResult = await _organizationService.GetByIdAsync(orgId);
            if (orgResult.IsFailure || orgResult.Value == null)
                return new OrganizationInfoDto("-", "-", "-", "-", "-", "-");

            var org = orgResult.Value;
            var district = org.CountyName ?? "-";
            var town = org.TownName ?? "-";
            var unitName = org.Name ?? "-";
            var unitPhone = org.Phone ?? "-";
            var parentName = org.ParentName ?? "-";
            var parentPhone = "-";

            if (org.ParentId.HasValue)
            {
                var parentResult = await _organizationService.GetByIdAsync(org.ParentId.Value);
                if (parentResult.HasValue)
                    parentPhone = parentResult.Value.Phone ?? "-";
            }

            return new OrganizationInfoDto(district, town, parentName, parentPhone, unitName, unitPhone);
        }
        catch (Exception ex)
        {
            _logger.Warn($"获取机构信息异常，文书机构字段将以「-」占位: {ex.Message}");
            return new OrganizationInfoDto("-", "-", "-", "-", "-", "-");
        }
    }

    private string GenerateNoticeNumber()
    {
        var nextMonth = DateTime.Now.AddMonths(1);
        return $"{nextMonth.Year}-{nextMonth.Month}-1";
    }
    private string GetIdTypeDisplay(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return IdTypeConstants.DefaultIdType;
        return _dictCacheService.GetValue(DictionaryTypeCodes.IdTypes, code);
    }

    private string GetApplicationReasonDisplay(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return PickerConstants.ApplicationReason.OtherDisplay;
        return _dictCacheService.GetValue(DictionaryTypeCodes.ApplicationReasons, code);
    }

    /// <summary>
    /// 构建户主条目（用于 _tableData 第 1 位）
    /// </summary>
    private Dictionary<string, string> BuildHeadMemberEntry(string name, string idCard, string address)
    {
        return new Dictionary<string, string>
        {
            [FieldKeys.FAMILY_MEMBER_NAME] = name,
            [FieldKeys.FAMILY_MEMBER_ID_CARD] = idCard,
            [FieldKeys.FAMILY_MEMBER_CERT_TYPE] = "居民身份证",
            [FieldKeys.FAMILY_MEMBER_RELATION] = "本人/户主",
            [FieldKeys.FAMILY_MEMBER_ADDRESS] = address,
            [FieldKeys.HEAD_ID_CARD] = idCard
        };
    }

    /// <summary>
    /// 构建家庭成员条目
    /// </summary>
    private Dictionary<string, string> BuildMemberEntry(string name, string idCard, string relationship, string address, string headIdCard)
    {
        return new Dictionary<string, string>
        {
            [FieldKeys.FAMILY_MEMBER_NAME] = name,
            [FieldKeys.FAMILY_MEMBER_ID_CARD] = idCard,
            [FieldKeys.FAMILY_MEMBER_CERT_TYPE] = _dictCacheService.GetValue(DictionaryTypeCodes.IdTypes, "ResidentIdCard"),
            [FieldKeys.FAMILY_MEMBER_RELATION] = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, relationship),
            [FieldKeys.FAMILY_MEMBER_ADDRESS] = address,
            [FieldKeys.HEAD_ID_CARD] = headIdCard
        };
    }

    /// <summary>
    /// 格式化数值：始终输出带两位小数的格式
    /// </summary>
    private static string FormatDecimal(decimal value)
    {
        return value.ToString("N2");
    }

    /// <summary>
    /// 收入城乡口径输出（模板行文「农村年度纯收入（城镇月收入）」，2026-11 起统一走本函数）：
    /// 农村 = 年值原样；城市 = 年值÷12 的月值（一次舍入，与 INCOME_TOTAL 同写法，
    /// 禁止从已舍入月值×12 反推年值——AGENTS §9.1/§9.2）。
    /// 供给键：TOTAL_FAMILY_INCOME_ANNUAL / PER_CAPITA_INCOME_ANNUAL（键名沿用，口径以本注释为准）。
    /// </summary>
    private static string FormatIncomeByHukou(string? hukouType, decimal annualValue)
    {
        // 与既有 INCOME_TOTAL 口径一致：非 Urban（含 null/历史空值）一律按农村打年值
        var isRural = !string.Equals(hukouType, ClassificationConstants.HukouType.URBAN, StringComparison.Ordinal);
        return FormatDecimal(isRural ? annualValue : Math.Round(annualValue / 12m, 2));
    }

    /// <summary>
    /// 构建土地收入情况（复合字段）
    /// 格式：本人申请{享受类别}待遇，由{所在村屯}出具土地收入证明...
    /// includeLead=false 时跳过"本人申请…口人。"引言段（定期复核审批表专用，从"土地情况"开始）。
    /// </summary>
    private async Task<string> BuildLandIncomeSituationAsync(ApplicationEntity app, bool includeLead = true, CancellationToken ct = default)
    {
        // 「本人申请{享受类别}待遇」用文书基准分类（复核前旧分类）
        var classificationDesc = ClassificationConstants.ConvertFromCode(_docClassification);
        var village = app.Community ?? app.Town ?? "";
        var headName = app.ApplicantName;
        var familySize = app.FamilySize;

        // 土地面积
        var selfFarmedArea = app.SelfFarmedLandArea;
        var subleasedArea = app.SubleasedLandArea;
        var contractedArea = app.ContractedLandArea;

        // 土地作物收入：直接从数据库读取（已由经济明细核算）
        var cropIncome = app.LandIncomeTotal;

        // 补贴金额（从经济明细查询）
        decimal landFertilityAmount = 0;   // 地力补贴
        decimal soybeanAmount = 0;         // 大豆补贴
        decimal rotationAmount = 0;        // 轮作补贴
        decimal riceAmount = 0;            // 种植补贴
        List<Subsidy>? subsidies = null;   // 折算注记计算用（比例≠100% 时附条件说明）

        try
        {
            var detailResult = await _economicDetailService.LoadAllAsync(app.Id, ct);
            if (detailResult.IsSuccess && detailResult.Value?.Subsidies != null)
            {
                subsidies = detailResult.Value.Subsidies;
                foreach (var subsidy in detailResult.Value.Subsidies)
                {
                    switch (subsidy.SubsidyType)
                    {
                        case "地力补贴": landFertilityAmount += subsidy.Amount; break;
                        case "大豆补贴": soybeanAmount += subsidy.Amount; break;
                        case "轮作补贴": rotationAmount += subsidy.Amount; break;
                        case "地表水水稻":
                        case "地下水水稻":
                        case "玉米补贴": riceAmount += subsidy.Amount; break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"加载补贴明细失败（土地补贴将按 0 计）: {ex.Message}");
        }

        // 折算条件注记：补贴金额为 面积×单价×比例 折算后值，比例≠100% 时在补贴分项末尾附说明
        var subsidyRatioNote = SubsidyRatioHelper.BuildNote(subsidies);

        // 全家土地总计收入 = 作物收入（数据库）+ 补贴
        var totalLandIncome = cropIncome + landFertilityAmount + soybeanAmount + rotationAmount + riceAmount;

        var sb = new global::System.Text.StringBuilder();
        if (includeLead)
        {
            sb.Append($"本人申请{classificationDesc}待遇，由{village}（村/居民委员会）出具土地收入证明，");
            sb.Append($"户主{headName}申请享受{familySize}口人。");
            sb.AppendLine();
        }
        sb.Append($"土地情况：自种{selfFarmedArea:F2}亩；转包{subleasedArea:F2}亩；承包{contractedArea:F2}亩。");
        sb.AppendLine();
        sb.Append($"土地收入情况：土地作物收入：{FormatDecimal(cropIncome)}元；");
        sb.Append($"粮食补贴:{FormatDecimal(riceAmount)}元；");
        sb.Append($"土地轮作补贴：{FormatDecimal(rotationAmount)}元；");
        sb.Append($"高脂高油补贴：{FormatDecimal(soybeanAmount)}元；");
        sb.Append($"地力补贴：{FormatDecimal(landFertilityAmount)}元{subsidyRatioNote}。");
        sb.AppendLine();
        sb.Append($"全家土地总计收入为{FormatDecimal(totalLandIncome)}元。（标准亩666.7方）—特此证明。");

        return sb.ToString();
    }
    private async Task ApplyReviewGroupAsync(ApplicationEntity app, long applicationId, CancellationToken ct = default)
    {
        var reviewRes = await _changeService.GetLatestReviewChangeRecordAsync(applicationId, ct);
        if (reviewRes.HasValue)
        {
            var rv = reviewRes.Value;
            var (action, amountTail) = BuildReviewAmountChange(app, rv);
            _fieldData[FieldKeys.REVIEW_CLASSIFICATION_CHANGE] = action;
            _fieldData[FieldKeys.REVIEW_AMOUNT_CHANGE] = amountTail;
            _fieldData[FieldKeys.REVIEW_TIME] = rv.ChangeDate?.ToString("yyyy年M月d日") ?? "";

            // 定期复核情况 = 复核原因 + 变化内容（人口/月人均收入/类别，只列变化项）+ 核算过程
            _fieldData[FieldKeys.REVIEW_SITUATION] = await BuildReviewChangeDetailAsync(app, rv);
        }
        else if (reviewRes.IsFailure)
        {
            _logger.Warn($"定期复核审批表取复核记录失败: ApplicationId={applicationId}, {reviewRes.Message}");
        }
    }

    /// <summary>
    /// 待遇变化句：返回 {待遇变化分类} 动作词 + {待遇金额变化} 句尾（以「，」起头，2026-10 起仅含类别变化）。
    /// 金额句已整体删除（避免"停发待遇…停止发放"等同义重复）：原/现月保障金对比统一写入
    /// {定期复核情况} 变化情况段（BuildReviewChangeDetailAsync），决定句只表达「自X日起 + 动作 + 类别变化」。
    /// 户主死亡流程同理只留动作词；类别在「保障类型」里已有，死亡分支不再追加类别句（历史行为保持）。
    /// </summary>
    private (string Action, string AmountTail) BuildReviewAmountChange(ApplicationEntity app, ReviewChangeRecord rv)
    {
        var oldClsFull = ClassificationConstants.ConvertToFullName(rv.OldClassification ?? "");
        var newClsFull = ClassificationConstants.ConvertToFullName(rv.NewClassification ?? "");
        var oldAmt = rv.OldGuaranteeAmount;
        var newAmt = rv.NewGuaranteeAmount;

        if (rv.ChangeType == "HouseholdDeath" || rv.ChangeReasonType == "户主死亡")
        {
            return ("停发", "");
        }

        string action;
        if (ClassificationConstants.IsCodeStop(rv.NewClassification ?? ""))
        {
            action = "停发";
        }
        else if (oldAmt.HasValue && newAmt.HasValue && newAmt.Value > oldAmt.Value)
        {
            action = "增发";
        }
        else if (oldAmt.HasValue && newAmt.HasValue && newAmt.Value < oldAmt.Value)
        {
            action = "减发";
        }
        else if (oldAmt.HasValue && newAmt.HasValue)
        {
            action = "保持";
        }
        else if (newAmt.HasValue)
        {
            // 类别增类（停旧与建新各一条记录，本条只带新档金额）
            action = "认定";
        }
        else
        {
            _logger.Warn($"待遇变化句缺值降级: ApplicationId={app.Id}, ChangeType={rv.ChangeType}, OldAmt={(oldAmt.HasValue ? oldAmt.Value.ToString() : "null")}, NewAmt={(newAmt.HasValue ? newAmt.Value.ToString() : "null")}");
            action = "保持";
        }

        // 金额句已移至{定期复核情况}，此处只留类别变化
        var amountTail = "";

        if (!string.IsNullOrEmpty(oldClsFull) && !string.IsNullOrEmpty(newClsFull) && oldClsFull != newClsFull)
        {
            amountTail += $"，享受类别由{oldClsFull}调整为{newClsFull}";
        }
        else if (string.IsNullOrEmpty(oldClsFull) && !string.IsNullOrEmpty(newClsFull))
        {
            amountTail += $"，类别认定为{newClsFull}";
        }

        return (action, amountTail);
    }

    /// <summary>
    /// 读取变更快照 JSON 的整型键（缺键/非数字/坏 JSON 返回 null，不抛）。
    /// </summary>
    private static int? ReadSnapshotInt(string? json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(key, out var v)
                && v.ValueKind == JsonValueKind.Number
                && v.TryGetInt32(out var i))
            {
                return i;
            }
        }
        catch (JsonException ex)
        {
            Serilog.Log.Debug(ex, "[ArchiveProduction] 变更快照整型键解析失败（按缺失继续）: Key={Key}", key);
        }
        return null;
    }

    /// <summary>
    /// 读取变更快照 JSON 的字符串键（缺键/非字符串/坏 JSON 返回 null，不抛）。
    /// </summary>
    private static string? ReadSnapshotString(string? json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(key, out var v)
                && v.ValueKind == JsonValueKind.String)
            {
                return v.GetString();
            }
        }
        catch (JsonException ex)
        {
            Serilog.Log.Debug(ex, "[ArchiveProduction] 变更快照文本键解析失败（按缺失继续）: Key={Key}", key);
        }
        return null;
    }

    /// <summary>
    /// 户主户籍地址：优先取主表 HukouAddress 原文；为空时按户籍区域ID经 IRegionService 逐级取名拼「市+县+镇+村」
    /// （与既有数据格式一致，不含省）；ID 也为空返回 ""（打印端按占位符缺省显示 "-"）。
    /// 只补户籍侧、绝不回退现住地址成分；查询失败记 Warn 后返回 ""。
    /// </summary>
    private async Task<string> ResolveHukouAddressAsync(ApplicationEntity app)
    {
        var direct = app.HukouAddress?.Trim();
        if (!string.IsNullOrEmpty(direct)) return direct;

        var hasAnyId = app.HukouCityId is > 0 || app.HukouCountyId is > 0 || app.HukouTownId is > 0 || app.HukouVillageId is > 0;
        if (!hasAnyId) return "";

        try
        {
            var regionService = _serviceProvider.GetRequiredService<IRegionService>();
            var sb = new StringBuilder(64);

            if (app.HukouCityId is > 0)
            {
                var r = await regionService.GetCityByIdAsync(app.HukouCityId.Value);
                if (r.HasValue) sb.Append(r.Value.CityName);
                else if (r.IsFailure) _logger.Warn($"户籍地址-市级区域名查询失败（ApplicationId={app.Id}, CityId={app.HukouCityId}, {r.Message}）");
            }
            if (app.HukouCountyId is > 0)
            {
                var r = await regionService.GetCountyByIdAsync(app.HukouCountyId.Value);
                if (r.HasValue) sb.Append(r.Value.CountyName);
                else if (r.IsFailure) _logger.Warn($"户籍地址-县级区域名查询失败（ApplicationId={app.Id}, CountyId={app.HukouCountyId}, {r.Message}）");
            }
            if (app.HukouTownId is > 0)
            {
                var r = await regionService.GetTownByIdAsync(app.HukouTownId.Value);
                if (r.HasValue) sb.Append(r.Value.TownName);
                else if (r.IsFailure) _logger.Warn($"户籍地址-乡镇区域名查询失败（ApplicationId={app.Id}, TownId={app.HukouTownId}, {r.Message}）");
            }
            if (app.HukouVillageId is > 0)
            {
                var r = await regionService.GetVillageByIdAsync(app.HukouVillageId.Value);
                if (r.HasValue) sb.Append(r.Value.VillageName);
                else if (r.IsFailure) _logger.Warn($"户籍地址-村级区域名查询失败（ApplicationId={app.Id}, VillageId={app.HukouVillageId}, {r.Message}）");
            }

            return sb.ToString();
        }
        catch (Exception ex)
        {
            _logger.Warn($"户籍地址区域名拼接失败（ApplicationId={app.Id}）: {ex.Message}");
            return "";
        }
    }

    /// <summary>
    /// 户籍区域三段（县/镇/村）：公示“所在社区”、土地证明“所在区/镇/村”必须取户籍侧。
    /// 优先用 Hukou*Id 经 IRegionService 取名；缺失时从 HukouAddress 文本兜底；绝不回退现住 Community。
    /// 与桌面端 ArchiveProductionViewModel.ResolveHukouRegionPartsAsync 同口径（共享源唯一实现）。
    /// </summary>
    private async Task<(string District, string Town, string Village)> ResolveHukouRegionPartsAsync(
        ApplicationEntity app)
    {
        var district = string.Empty;
        var town = string.Empty;
        var village = string.Empty;

        try
        {
            var regionService = _serviceProvider.GetRequiredService<IRegionService>();

            if (app.HukouCountyId is > 0)
            {
                var r = await regionService.GetCountyByIdAsync(app.HukouCountyId.Value);
                if (r.HasValue) district = r.Value.CountyName;
                else if (r.IsFailure) _logger.Warn($"户籍区域-县名查询失败（ApplicationId={app.Id}, CountyId={app.HukouCountyId}, {r.Message}）");
            }
            if (app.HukouTownId is > 0)
            {
                var r = await regionService.GetTownByIdAsync(app.HukouTownId.Value);
                if (r.HasValue) town = r.Value.TownName;
                else if (r.IsFailure) _logger.Warn($"户籍区域-镇名查询失败（ApplicationId={app.Id}, TownId={app.HukouTownId}, {r.Message}）");
            }
            if (app.HukouVillageId is > 0)
            {
                var r = await regionService.GetVillageByIdAsync(app.HukouVillageId.Value);
                if (r.HasValue) village = r.Value.VillageName;
                else if (r.IsFailure) _logger.Warn($"户籍区域-村名查询失败（ApplicationId={app.Id}, VillageId={app.HukouVillageId}, {r.Message}）");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"户籍区域名解析异常（ApplicationId={app.Id}）: {ex.Message}");
        }

        // ID 缺失/查询失败时，用 HukouAddress 文本补齐缺的那一段；三段都拿不到才返回空。
        var address = app.HukouAddress?.Trim() ?? string.Empty;
        if (address.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(district))
                district = MatchOrEmpty(address, @"([\u4e00-\u9fa5]{2,10}(?:县|区|旗))");
            if (string.IsNullOrWhiteSpace(town))
                town = MatchOrEmpty(address, @"([\u4e00-\u9fa5]{2,10}(?:镇|乡|街道))");
            if (string.IsNullOrWhiteSpace(village))
                village = MatchOrEmpty(address,
                    @"([\u4e00-\u9fa5]{2,15}(?:村民委员会|村委会|社区居委会|社区))");
        }

        return (district, town, village);
    }

    private static string MatchOrEmpty(string input, string pattern)
    {
        var match = Regex.Match(input, pattern);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private async Task<string> BuildReviewChangeDetailAsync(ApplicationEntity app, ReviewChangeRecord review, CancellationToken ct = default)
    {
        var reason = string.IsNullOrWhiteSpace(review.ChangeReason) ? "定期复核" : review.ChangeReason;
        const string reasonEnding = "基本生活出现严重困难。";
        var reasonEndIdx = reason.IndexOf(reasonEnding, StringComparison.Ordinal);
        if (reasonEndIdx >= 0)
        {
            reason = reason.Substring(0, reasonEndIdx + reasonEnding.Length);
        }
        // 句号统一由 core 补一个（存量 change_reason 多以句号结尾，直接拼会得到"。。"）
        if (reason.EndsWith("。"))
        {
            reason = reason.Substring(0, reason.Length - 1);
        }
        var parts = new List<string>();
        string core;

        try
        {
            var snapOwner = app.OriginalApplicationId > 0 ? app.OriginalApplicationId : app.Id;
            var snapRes = await _changeService.GetLatestBeforeSnapshotAsync(snapOwner, ct);
            var snap = snapRes.IsSuccess ? snapRes.Value : null;
            if (snapRes.IsFailure)
            {
                LogBusiness("定期复核变化内容-快照查询失败降级", ("ApplicationId", app.Id.ToString()), ("ErrorCode", snapRes.ErrorCode ?? ""));
            }
            else if (snap != null && snap.OldFamilySize is > 0 && snap.OldFamilySize != app.FamilySize)
            {
                parts.Add($"家庭人口由{snap.OldFamilySize}人变为{app.FamilySize}人");
            }

            // Before/After 快照：家庭人口与死亡原因（死亡/成员变更链的快照无 Components 键，
            // GetLatestBeforeSnapshotAsync 取不到，须按 change_id 另取）
            var hasFamilySizePart = parts.Any(p => p.StartsWith("家庭人口"));
            var pairRes = await _changeService.GetChangeSnapshotsAsync(review.Id, ct);
            if (pairRes.IsFailure)
            {
                LogBusiness("定期复核变化内容-变更快照查询失败降级", ("ApplicationId", app.Id.ToString()), ("ErrorCode", pairRes.ErrorCode ?? ""));
            }
            else
            {
                if (pairRes.Value is null && app.OriginalApplicationId > 0)
                {
                    // 停旧建新链兜底：当前复核记录可能是无快照的 CategoryAdd（经济复核跨类行/Step5 跨类补写行），
                    // 死亡原因与家庭人口快照在链上发起记录（如户主死亡记录）——按本档案关联记录回退取一次
                    var linkedRes = await _changeService.GetLinkedChangeSnapshotsAsync(app.Id, ct);
                    if (linkedRes.IsFailure)
                        LogBusiness("定期复核变化内容-链上快照兜底查询失败降级", ("ApplicationId", app.Id.ToString()), ("ErrorCode", linkedRes.ErrorCode ?? ""));
                    else
                        pairRes = linkedRes;
                }

                if (pairRes.Value is { } pair)
                {
                    var beforeSize = ReadSnapshotInt(pair.BeforeJson, "FamilySize");
                    if (!hasFamilySizePart && beforeSize is > 0 && beforeSize != app.FamilySize)
                    {
                        parts.Add($"家庭人口由{beforeSize}人变为{app.FamilySize}人");
                    }

                    var deathReason = ReadSnapshotString(pair.AfterJson, "DeathReason");
                    if (!string.IsNullOrEmpty(deathReason))
                    {
                        parts.Add($"死亡原因：{deathReason}");
                    }
                }
            }

            // 过去收入：锚定本次复核记录，NULL=无历史收入记录按 0.00 元显示；新值取本档案人均月收入
            var oldIncome = review.OldPerCapitaIncome ?? 0m;
            if (app.PerCapitaIncome != oldIncome)
            {
                parts.Add($"月人均收入由{FormatDecimal(oldIncome)}元变为{FormatDecimal(app.PerCapitaIncome)}元");
            }

            // 月保障金对比（决定句已删金额句，原/现保障金信息统一在此承载）
            var oldGuarantee = review.OldGuaranteeAmount;
            var newGuarantee = review.NewGuaranteeAmount ?? app.HouseholdMonthlyGuaranteeAmount;
            if (oldGuarantee.HasValue && oldGuarantee.Value != newGuarantee)
            {
                parts.Add($"月保障金由{FormatDecimal(oldGuarantee.Value)}元变为{FormatDecimal(newGuarantee)}元");
            }

            var oldCls = ClassificationConstants.ConvertToFullName(review.OldClassification ?? "");
            var newCls = ClassificationConstants.ConvertToFullName(review.NewClassification ?? "");
            if (!string.IsNullOrEmpty(oldCls) && !string.IsNullOrEmpty(newCls) && oldCls != newCls)
            {
                parts.Add($"类别由{oldCls}变为{newCls}");
            }
            else if (!string.IsNullOrEmpty(oldCls) && string.IsNullOrEmpty(newCls))
            {
                // 死亡/停保链：新类别为空表示旧档待遇终止
                parts.Add($"原{oldCls}待遇停止");
            }

            core = parts.Count > 0
                ? $"{reason}。变化情况：{string.Join("；", parts)}。"
                : $"{reason}。家庭情况较上期无明显变化。";
        }
        catch (Exception ex)
        {
            _logger.Warn($"定期复核变化内容拼句降级: ApplicationId={app.Id}, {ex.Message}");
            core = reason;
        }

        return core + await BuildReviewCalculationAsync(app);
    }

    /// <summary>
    /// 定期复核审批表：核算过程只留结论句（2026-10 整改：删口径括号、等式推导与低保补差算式——
    /// 只展示不重算，保障金属审批结果，见 AGENTS §7.5）。
    /// 低保标准单点读 IStandardConfigService；缺失/无效时 LogWarn 并省略该子句，禁止硬编码回退值。
    /// </summary>
    private async Task<string> BuildReviewCalculationAsync(ApplicationEntity app)
    {
        try
        {
            var isRural = ClassificationConstants.HukouType.IsHukouRural(app.HukouType);
            var currentCls = ClassificationConstants.ConvertToFullName(app.ClassificationResult ?? "");
            var sb = new StringBuilder(160);

            sb.Append($"核算过程：家庭年收入{FormatDecimal(app.TotalAnnualIncome)}元，"
                + $"人均年收入{FormatDecimal(app.PerCapitaAnnualIncome)}元，"
                + $"人均月收入{FormatDecimal(app.PerCapitaIncome)}元；");

            var stdType = isRural ? "RuralSubsistenceStandard" : "UrbanSubsistenceStandard";
            var stdHukou = isRural ? "Rural" : "Urban";
            var stdResult = await _standardConfigService.GetStandardValueAsync(stdType, stdHukou);
            if (stdResult.IsSuccess && stdResult.Value > 0)
            {
                sb.Append($"{(isRural ? "农村" : "城市")}低保标准{FormatDecimal(stdResult.Value)}元/月；");
            }
            else
            {
                _logger.Warn($"定期复核核算过程-低保标准缺失或无效，省略标准子句（{stdType}/{stdHukou}）: {stdResult.Message}");
            }

            sb.Append($"该家庭现类别{currentCls}，家庭月总收入{FormatDecimal(app.TotalFamilyIncome)}元，"
                + $"月保障金{FormatDecimal(app.HouseholdMonthlyGuaranteeAmount)}元。");
            return " " + sb;
        }
        catch (Exception ex)
        {
            _logger.Warn($"定期复核核算过程拼句降级: ApplicationId={app.Id}, {ex.Message}");
            return "";
        }
    }

    /// <summary>
    /// 构建单人保情况
    /// </summary>
    private string BuildSingleRescueSituation(ApplicationEntity app)
    {
        if (_docClassification.Contains("Single", StringComparison.Ordinal))
        {
            var amount = FormatDecimal(app.HouseholdMonthlyGuaranteeAmount);
            return $"该家庭成员因存在重度残疾、重大疾病或三级智力/精神残疾等特殊情况，符合单人保相关政策，纳入单人保保障范围，月保障金额{amount}元。";
        }
        return "-";
    }

    /// <summary>
    /// 构建家庭财产豁免情况（列出具体豁免财产明细）
    /// </summary>
    private string BuildPropertyExemptionSituation(ApplicationEntity app, EconomicDetailData? economicDetail)
    {
        try
        {
            if (economicDetail == null)
                return "-";

            var exemptions = new List<string>();

            // 1. 车辆豁免
            if (economicDetail.Vehicles != null && economicDetail.Vehicles.Count > 0)
            {
                foreach (var v in economicDetail.Vehicles)
                {
                    var value = FormatDecimal(v.EstimatedValue);
                    exemptions.Add($"车辆：{v.Brand} {v.Model}（{v.LicensePlate}），估值{value}元，因生活必需用途予以豁免");
                }
            }

            // 2. 金融资产豁免
            if (economicDetail.FinancialAssets != null && economicDetail.FinancialAssets.Count > 0)
            {
                var fa = economicDetail.FinancialAssets[0];
                if (fa.HasBankDeposit && fa.BankDepositAmount > 0)
                {
                    exemptions.Add($"银行存款：{FormatDecimal(fa.BankDepositAmount)}元，因符合低保/低收入存款限额标准予以豁免");
                }
                if (fa.HasSecurities && fa.SecuritiesAmount > 0)
                {
                    exemptions.Add($"有价证券：{FormatDecimal(fa.SecuritiesAmount)}元，因符合低保/低收入证券限额标准予以豁免");
                }
            }

            // 3. 房产豁免
            if (economicDetail.FamilyProperties != null && economicDetail.FamilyProperties.Count > 0)
            {
                foreach (var p in economicDetail.FamilyProperties)
                {
                    var area = FormatDecimal(p.Area);
                    exemptions.Add($"房产：{p.Address}（{p.HousingStructure}，{area}㎡），因属唯一住房且面积符合标准予以豁免");
                }
            }

            if (exemptions.Count > 0)
            {
                return $"经核查，该家庭以下财产符合豁免条件：\n{string.Join("\n", exemptions.Select((e, i) => $"  {i + 1}. {e}"))}。";
            }

            return "-";
        }
        catch (Exception ex)
        {
            _logger.Warn($"构建财产豁免情况异常，文书该字段将以「-」占位: {ex.Message}");
            return "-";
        }
    }

    /// <summary>
    /// 构建近亲属备案情况
    /// </summary>
    private string BuildKinshipFilingSituation()
    {
        return "";
    }
    private async Task<string> ResolveDocumentClassificationAsync(ApplicationEntity app, CancellationToken ct)
    {
        var own = app.ClassificationResult ?? string.Empty;

        try
        {
            // ① 停旧建新链：原档分类即复核/变更前分类
            if (app.OriginalApplicationId > 0)
            {
                var oldRes = await _applicationService.GetByIdAsync(app.OriginalApplicationId, ct);
                var oldClassification = oldRes.Value?.ClassificationResult;
                if (oldRes.IsSuccess && !string.IsNullOrEmpty(oldClassification))
                {
                    if (!string.Equals(oldClassification, own, StringComparison.Ordinal))
                    {
                        LogBusiness("文书分类取复核前旧分类（停旧建新链）",
                            ("ApplicationId", app.Id.ToString()),
                            ("OriginalApplicationId", app.OriginalApplicationId.ToString()),
                            ("OldClassification", oldClassification),
                            ("NewClassification", own));
                    }
                    return oldClassification!;
                }

                _logger.Warn($"文书基准分类-原档分类缺失，回退档案自身分类: ApplicationId={app.Id}, "
                    + $"OriginalApplicationId={app.OriginalApplicationId}, ErrorCode={oldRes.ErrorCode ?? "-"}");
            }

            // ② 同档复核：变更记录 old_classification（覆盖经济复核/户主死亡/成员变更完整流程）
            var reviewRes = await _changeService.GetLatestReviewChangeRecordAsync(app.Id, ct);
            if (reviewRes.IsSuccess
                && reviewRes.Value is { } review
                && !string.IsNullOrEmpty(review.OldClassification)
                && !string.Equals(review.OldClassification, own, StringComparison.Ordinal))
            {
                LogBusiness("文书分类取复核前旧分类（变更记录）",
                    ("ApplicationId", app.Id.ToString()),
                    ("ChangeId", review.Id.ToString()),
                    ("OldClassification", review.OldClassification!),
                    ("NewClassification", own));
                return review.OldClassification!;
            }

            if (reviewRes.IsFailure)
            {
                _logger.Warn($"文书基准分类-复核记录查询失败，回退档案自身分类: ApplicationId={app.Id}, "
                    + $"ErrorCode={reviewRes.ErrorCode ?? "-"}");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"文书基准分类解析异常，回退档案自身分类: ApplicationId={app.Id}, {ex.Message}");
        }

        return own;
    }
    // ========================
    //  特困入户调查表专用字段构建方法
    // ========================

    /// <summary>
    /// 构建特困照料人情况
    /// </summary>
    private string BuildDestituteCaregiverSituation(ApplicationEntity app, List<Caregiver>? caregivers)
    {
        if (app.DestituteSupportType == "Centralized" || app.DestituteSupportType == ClassificationConstants.SupportMode.CENTRALIZED)
        {
            return "集中供养，由专业机构提供照料服务";
        }

        if (caregivers != null && caregivers.Count > 0)
        {
            var caregiverNames = string.Join("、", caregivers.Select(c => c.Name));
            return $"分散供养，由{caregiverNames}提供日常照料";
        }

        return "分散供养，由亲属提供日常照料";
    }

    /// <summary>
    /// 构建特困健康评估
    /// </summary>
    private string BuildDestituteHealthAssessment(ApplicationEntity app, List<FamilyMember>? members)
    {
        var sb = new global::System.Text.StringBuilder();

        // 户主健康状况
        sb.AppendLine($"户主自理能力: {BuildSelfCareAbility(app)}");
        sb.AppendLine($"健康状况: {app.HealthStatus ?? "未填写"}");

        if (!string.IsNullOrEmpty(app.DisabilityType))
        {
            sb.AppendLine($"残疾类型: {app.DisabilityType} {app.DisabilityLevel}");
        }

        if (!string.IsNullOrEmpty(app.DiseaseName))
        {
            sb.AppendLine($"疾病情况: {app.DiseaseName}");
        }

        // 家庭成员健康概况
        if (members != null && members.Count > 0)
        {
            var disabledCount = members.Count(m => m.IsDisabled);
            var diseasedCount = members.Count(m => !string.IsNullOrEmpty(m.DiseaseName));

            if (disabledCount > 0 || diseasedCount > 0)
            {
                sb.AppendLine($"家庭成员健康概况: 残疾{disabledCount}人, 患病{diseasedCount}人");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// 构建特困居住条件
    /// </summary>
    private string BuildDestituteLivingCondition(ApplicationEntity app, EconomicDetailData? economicDetail)
    {
        var sb = new global::System.Text.StringBuilder();

        if (economicDetail?.FamilyProperties != null && economicDetail.FamilyProperties.Count > 0)
        {
            var property = economicDetail.FamilyProperties[0];
            sb.AppendLine($"住房类型: {property.HousingStructure ?? "未知"}");
            sb.AppendLine($"住房面积: {FormatDecimal(property.Area)}㎡");
            sb.AppendLine($"住房性质: {property.HousingNature ?? "未知"}");
        }
        else
        {
            sb.AppendLine("住房情况: 未填写");
        }

        sb.AppendLine($"家庭地址: {app.Address ?? "未填写"}");

        return sb.ToString();
    }

    /// <summary>
    /// 构建特困日常照料情况
    /// </summary>
    private string BuildDestituteDailyCare(ApplicationEntity app, List<Caregiver>? caregivers)
    {
        if (app.DestituteSupportType == "Centralized" || app.DestituteSupportType == ClassificationConstants.SupportMode.CENTRALIZED)
        {
            return "由供养机构提供日常照料，包括饮食起居、清洁卫生、医疗护理等服务";
        }

        if (caregivers != null && caregivers.Count > 0)
        {
            var caregiverInfo = string.Join("；", caregivers.Select(c =>
                $"{c.Name}（{(string.IsNullOrWhiteSpace(c.Relationship) ? "亲属" : DictDisplayHelper.GetFamilyRelationshipDisplay(c.Relationship))}）"));
            return $"由{caregiverInfo}提供日常照料";
        }

        return "由亲属提供日常照料";
    }

    /// <summary>
    /// 构建特困医疗情况
    /// </summary>
    private string BuildDestituteMedicalSituation(ApplicationEntity app)
    {
        var sb = new global::System.Text.StringBuilder();

        if (!string.IsNullOrEmpty(app.DiseaseName))
        {
            sb.AppendLine($"主要疾病: {app.DiseaseName}");
        }

        if (!string.IsNullOrEmpty(app.DisabilityType))
        {
            sb.AppendLine($"残疾情况: {app.DisabilityType} {app.DisabilityLevel}");
        }

        sb.AppendLine("医疗保障: 城乡居民基本医疗保险");

        return sb.ToString();
    }

    /// <summary>
    /// 构建特困家庭状况
    /// </summary>
    private string BuildDestituteFamilyStatus(ApplicationEntity app, List<FamilyMember>? members)
    {
        var sb = new global::System.Text.StringBuilder();

        sb.AppendLine($"家庭人口: {app.FamilySize}人");
        sb.AppendLine($"户主姓名: {app.ApplicantName}");
        var hukouType = ClassificationConstants.HukouType.IsHukouRural(app.HukouType) ? "农村" : "城市";
        sb.AppendLine($"户籍性质: {hukouType}");

        if (members != null && members.Count > 0)
        {
            var ages = members.Select(m => m.Age).ToList();
            var avgAge = ages.Average();
            sb.AppendLine($"家庭成员平均年龄: {avgAge:F0}岁");

            var elderlyCount = ages.Count(a => a >= 60);
            if (elderlyCount > 0)
            {
                sb.AppendLine($"60岁以上成员: {elderlyCount}人");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// 构建特困财产状况
    /// </summary>
    private string BuildDestitutePropertySituation(ApplicationEntity app, EconomicDetailData? economicDetail)
    {
        var sb = new global::System.Text.StringBuilder();

        // 车辆
        if (economicDetail?.Vehicles != null && economicDetail.Vehicles.Count > 0)
        {
            var vehicles = string.Join("、", economicDetail.Vehicles.Select(v => $"{v.Brand} {v.Model}"));
            sb.AppendLine($"车辆: {vehicles}");
        }
        else
        {
            sb.AppendLine("车辆: 无");
        }

        // 金融资产
        if (economicDetail?.FinancialAssets != null && economicDetail.FinancialAssets.Count > 0)
        {
            var financial = economicDetail.FinancialAssets[0];
            sb.AppendLine($"银行存款: {FormatDecimal(financial.BankDepositAmount)}元");
        }
        else
        {
            sb.AppendLine("银行存款: 无");
        }

        return sb.ToString();
    }

    /// <summary>
    /// 构建特困调查结论
    /// </summary>
    private string BuildDestituteSurveyConclusion(ApplicationEntity app)
    {
        var supportType = app.DestituteSupportType == "Centralized" || app.DestituteSupportType == ClassificationConstants.SupportMode.CENTRALIZED
            ? "集中供养"
            : "分散供养";

        return $"经入户调查，{app.ApplicantName}符合特困人员认定条件，建议纳入{supportType}保障范围。";
    }

    /// <summary>
    /// 构建特困供养机构信息
    /// </summary>
    private string BuildDestituteInstitutionInfo(ApplicationEntity app)
    {
        if (app.DestituteSupportType != "Centralized" && app.DestituteSupportType != ClassificationConstants.SupportMode.CENTRALIZED)
        {
            return "非集中供养";
        }

        if (app.SupportInstitutionId > 0)
        {
            return $"供养机构ID: {app.SupportInstitutionId}";
        }

        return "待指定供养机构";
    }

    /// <summary>
    /// 构建自理能力评估（三档：自理/半自理/不能自理）。优先使用能力鉴定表结论。
    /// </summary>
    private string BuildSelfCareAbility(ApplicationEntity app, CapabilityAssessment? capability = null)
    {
        if (capability != null && !string.IsNullOrEmpty(capability.SelfCareLevel))
        {
            return DictionaryConstants.CapabilityLevel.ToSelfCareDisplay(capability.SelfCareLevel);
        }

        // 兜底：按健康状况和残疾情况判断
        var healthStatus = app.HealthStatus ?? "";
        var disabilityType = app.DisabilityType ?? "";

        if (!string.IsNullOrEmpty(disabilityType))
        {
            if (disabilityType.Contains("一级") || disabilityType.Contains("重度"))
                return "不能自理";
            if (disabilityType.Contains("二级") || disabilityType.Contains("中度"))
                return "半自理";
            return "自理";
        }

        if (healthStatus.Contains("较差"))
            return "半自理";

        return "自理";
    }

    /// <summary>
    /// 构建残疾类别（两行：第一行类别、第二行等级）
    /// </summary>
    private string BuildDisabilityDisplay(ApplicationEntity app)
    {
        var typeKey = app.DisabilityType ?? "";
        var levelKey = app.DisabilityLevel ?? "";
        if (string.IsNullOrEmpty(typeKey) && string.IsNullOrEmpty(levelKey)) return "无";

        var type = _dictCacheService.GetValue(DictionaryTypeCodes.DisabilityTypes, typeKey);
        var level = _dictCacheService.GetValue(DictionaryTypeCodes.DisabilityLevels, levelKey);
        if (string.IsNullOrEmpty(type)) type = typeKey;
        if (string.IsNullOrEmpty(level)) level = levelKey;

        var lines = new List<string>();
        if (!string.IsNullOrEmpty(type)) lines.Add(type);
        if (!string.IsNullOrEmpty(level)) lines.Add(level);
        return string.Join("\n", lines);
    }

    /// <summary>
    /// 构建照料等级（随自理能力三档）
    /// </summary>
    private string BuildCareLevel(ApplicationEntity app, CapabilityAssessment? capability = null)
    {
        var selfCare = BuildSelfCareAbility(app, capability);
        if (selfCare == "不能自理")
            return "特级照料";
        if (selfCare == "半自理")
            return "一级照料";
        return "自理";
    }

    /// <summary>
    /// 协议输出用照料护理费：特困分散供养且有能力鉴定时按当地最低工资公式实时计算
    /// （ClassificationService.CalculateCareAllowanceAsync，跟随最低工资配置更新），
    /// 其余情形（非特困/集中供养/无鉴定/计算失败）回退落库值 app.CaregiverSubsidyAmount。
    /// 仅用于文书输出，不写库——保障金列属审批结果（AGENTS §9.7 禁止自动重算）。
    /// </summary>
    private async Task<decimal> ResolveCareAllowanceForPrintAsync(ApplicationEntity app, CapabilityAssessment? capability, CancellationToken ct = default)
    {
        var stored = app.CaregiverSubsidyAmount;
        var isCentralized = app.DestituteSupportType == "Centralized"
                            || app.DestituteSupportType == ClassificationConstants.SupportMode.CENTRALIZED;

        if (!ClassificationConstants.IsCodeDestitute(app.ClassificationResult ?? "")
            || isCentralized
            || capability == null)
            return stored;

        try
        {
            var computed = await _classificationService.CalculateCareAllowanceAsync(app.Id, ct);
            return computed > 0 ? computed : stored;
        }
        catch (Exception ex)
        {
            _logger.Warn($"照料护理费实时计算失败，回退落库值 {stored}: {ex.Message}");
            return stored;
        }
    }

    /// <summary>
    /// 构建人员类别（可组合：老年人/残疾人/未成年人）
    /// </summary>
    private string BuildPersonCategory(ApplicationEntity app)
    {
        var parts = new List<string>();
        var ageText = AddressResolver.ExtractAgeFromIdCard(app.ApplicantIdCard);
        int.TryParse(ageText, out var age);
        if (age >= 60) parts.Add("老年人");
        if (!string.IsNullOrEmpty(app.DisabilityType)) parts.Add("残疾人");
        if (age >= 0 && age < 18) parts.Add("未成年人");
        return parts.Count > 0 ? string.Join("、", parts) : "-";
    }

    /// <summary>
    /// 构建保障类型（特困入户调查表勾选式：☑分散供养 □集中供养 / □分散供养 ☑集中供养）。
    /// 未确定时两框皆空，只保留"分散供养/集中供养"两个选项。
    /// </summary>
    private string BuildDestituteSupportTypeDisplay(ApplicationEntity app)
        => Services.Domain.SocialAssistance.DestitutePrintDataBuilder.BuildDestituteSupportTypeDisplay(app);

    /// <summary>
    /// 构建自理能力六项明细（逐项勾选式，数据源 = 能力鉴定六项考核指标）。
    /// 例：进食☑能□不能；穿衣☑能□不能；上下床☑能□不能；如厕□能☑不能；室内行走☑能□不能；洗澡□能☑不能
    /// 无能力鉴定记录时返回 "-"（与模板 config_json 既有 defaultValue 一致，不打印推测结果）。
    /// </summary>
    private string BuildSelfCareDetail(ApplicationEntity app, CapabilityAssessment? capability = null)
    {
        if (capability == null) return "-";

        static string Item(string label, int can) => $"{label}{(can == 1 ? "☑能□不能" : "□能☑不能")}";
        return string.Join("；",
            Item("进食", capability.Eating),
            Item("穿衣", capability.Dressing),
            Item("上下床", capability.GettingInOutOfBed),
            Item("如厕", capability.UsingToilet),
            Item("室内行走", capability.IndoorWalking),
            Item("洗澡", capability.Bathing));
    }

    /// <summary>
    /// 构建刚性支出扣减明细
    /// </summary>
    private string BuildRigidExpenditureDisplay(ApplicationEntity app, EconomicDetailData? economicDetail)
    {
        if (economicDetail?.RigidExpenditures == null || economicDetail.RigidExpenditures.Count == 0)
            return "-";

        var parts = new List<string>();
        foreach (var item in economicDetail.RigidExpenditures)
        {
            var typeName = RigidExpenditureConstants.GetDescription(item.ExpenditureType);
            // 2026-11-19 起刚性支出落户到人：优先显示成员姓名；旧数据回退自由文本 PersonDescription
            var person = !string.IsNullOrWhiteSpace(item.MemberName)
                ? $"（{item.MemberName}）"
                : item.PersonDescription;
            parts.Add($"{typeName}{person}{FormatDecimal(item.Amount * 12)}元{(!string.IsNullOrEmpty(item.Remark) ? $"（{item.Remark}）" : "")}");
        }
        return string.Join("；", parts) + "。";
    }

    /// <summary>
    /// 构建调查走访情况（入户调查表/特困入户调查表{调查走访情况}）——
    /// 分类取文书基准分类（复核前旧分类），否则复核后会打出「符合收入超标条件」
    /// </summary>
    private string BuildSurveyVisitSituation(ApplicationEntity app)
    {
        // 异地协助：按入户调查结论生成，不按分类
        if (string.Equals(app.ApplicationType, ApplicationTypeConstants.REMOTE_ASSISTANCE, StringComparison.OrdinalIgnoreCase))
        {
            var conclusion = _cachedHouseholdSurvey?.SurveyConclusion?.Trim();
            if (string.IsNullOrEmpty(conclusion)) conclusion = "属实";
            return $"经入户调查和邻里走访，该家庭情况{conclusion}。";
        }

        return $"经入户调查，该家庭确属困难家庭，符合{(ClassificationConstants.ConvertFromCode(_docClassification))}条件。";
    }

    /// <summary>
    /// 生成勾选框+标签："申请家庭（☑是 □否）xxx"
    /// </summary>
    private static string BuildCheckboxWithLabel(bool isChecked, string label)
    {
        var yes = isChecked ? "☑是" : "□是";
        var no = isChecked ? "□否" : "☑否";
        return $"申请家庭（{yes} {no}）{label}";
    }

    /// <summary>
    /// 生成简单勾选框："☑是 □否" 或 "□是 ☑否"
    /// </summary>
    private static string BuildYesNoCheckbox(bool value)
    {
        return value ? "☑是 □否" : "□是 ☑否";
    }

    /// <summary>
    /// 构建政府意见：根据入户调查结论输出
    /// </summary>
    private static string BuildGovernmentOpinion(HouseholdSurvey? survey)
    {
        if (survey == null) return "";
        var conclusion = survey.SurveyConclusion ?? "";
        if (conclusion == "属实") return "经入户调查，该家庭情况属实。";
        if (conclusion == "不属实" || conclusion == "部分属实")
        {
            var reason = survey.SurveyNotes ?? "";
            return string.IsNullOrEmpty(reason)
                ? $"经入户调查，{conclusion}。"
                : $"经入户调查，{conclusion}。{reason}";
        }
        return conclusion;
    }

    /// <summary>
    /// 入户调查日期（文书打印口径）：规则单点在 <see cref="SurveyDateResolver.Resolve"/>（2026-11-11 抽取），
    /// 此处只负责按本链路模板 config 的 format 输出（yyyy年M月d日，月/日不补零）。
    /// </summary>
    private static string ResolveSurveyDate(TimelineResult tl, DateTime? actualSurvey, DateTime applicationDate)
        => SurveyDateResolver.Resolve(tl, actualSurvey, applicationDate).ToString("yyyy年M月d日");

    /// <summary>
    /// 业务锚点（申请日期=调查日新口径）+ B 线时间轴：调查日期周期差 {0,+1} 生效
    /// （<see cref="ArchiveAnchorHelper.ResolveBusinessAnchorDate"/>），否则回退受理锚点。
    /// 两处字段构建器（主构建/缓存构建）统一从这里取，禁止各自重算。
    /// </summary>
    private (DateTime ApplicationDate, TimelineResult Timeline) ResolveBusinessAnchor(ApplicationEntity app, DateTime? surveyDate)
    {
        var applicationDate = ArchiveAnchorHelper.ResolveApplicationDate(app);
        var appCycle = _timelineService.GetTimelineForDate(applicationDate, TimelineType.BusinessProcess);
        var surveyCycle = (0, 0);
        if (surveyDate.HasValue && surveyDate.Value != default)
        {
            var s = _timelineService.GetTimelineForDate(surveyDate.Value.Date, TimelineType.BusinessProcess);
            surveyCycle = (s.Year, s.Month);
        }
        var businessDate = ArchiveAnchorHelper.ResolveBusinessAnchorDate(
            applicationDate, surveyDate, (appCycle.Year, appCycle.Month), surveyCycle);
        // 停旧建新复核归档（original_application_id > 0）按所在 B 线周期当月工单算（不改按会议日顺延）；
        // 普通申请仍走 GetTimelineForApplicationDate，与表单批次顺延校验同源。
        var tl = _timelineService.GetArchiveTimeline(businessDate, app.OriginalApplicationId > 0);
        return (businessDate, tl);
    }

    /// <summary>
    /// 公示起止合成文本（T182 档案_公示文件 {公示日期} 用）："{公示起} 至 {公示止}"（中文日期）。
    /// 与 PUBLICITY_START_DATE/PUBLICITY_END_DATE 同源拼装，补打不随打印当天漂移；
    /// 值为整串（含"至"），config format 留空（ApplyFormat 对非单一日期串直返原值）。
    /// </summary>
    private static string BuildPublicityRange(TimelineResult tl)
        => $"{tl.PublicityStartDate:yyyy年MM月dd日} 至 {tl.PublicityEndDate:yyyy年MM月dd日}";

    /// <summary>
    /// 将金额转换为中文大写（如 200.50 → "贰佰元伍角"）
    /// </summary>
    private static string ConvertToChineseAmount(decimal amount)
    {
        if (amount == 0) return "零元整";

        string[] cnDigits = { "零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖" };
        string[] cnIntUnits = { "", "拾", "佰", "仟" };
        string[] cnBigUnits = { "", "万", "亿", "兆" };

        var parts = amount.ToString("F2").Split('.');
        var intPart = long.Parse(parts[0]);
        var decPart = int.Parse(parts[1]);

        var result = "";

        if (intPart > 0)
        {
            var intStr = intPart.ToString();
            var len = intStr.Length;
            for (int i = 0; i < len; i++)
            {
                var n = intStr[i] - '0';
                var pos = len - i - 1;
                var bigUnit = pos / 4;
                var smallUnit = pos % 4;

                if (n == 0)
                {
                    if (result.Length > 0 && result[^1] != '零')
                        result += "零";
                }
                else
                {
                    result += cnDigits[n] + cnIntUnits[smallUnit];
                }

                if (smallUnit == 0 && bigUnit > 0 && result.Length > 0 && result[^1] != '零')
                    result += cnBigUnits[bigUnit];
            }
            result += "元";
        }

        var jiao = decPart / 10;
        var fen = decPart % 10;

        if (jiao > 0)
            result += cnDigits[jiao] + "角";
        if (fen > 0)
            result += cnDigits[fen] + "分";
        if (jiao == 0 && fen == 0)
            result += "整";

        return result;
    }

    /// <summary>
    /// 户主分类施保判定（权威口径：ClassificationService.CalculateClassifiedSubsidyAsync）
    /// 重病=主表重病标记或健康状态；重残=健康状态或残疾等级重度（一、二级任意类型；三级智力/精神）；高龄/未成年按身份证年龄
    /// </summary>
    private static (bool SevereIllness, bool SevereDisability, bool Elderly, bool Minor) EvaluateHeadFlags(ApplicationEntity app)
    {
        var headAge = IdCardValidator.ExtractAgeBasic(app.ApplicantIdCard ?? "") ?? 0;
        return (
            app.IsSevereDisease || DictionaryConstants.HealthStatus.HasSevereDisease(app.HealthStatus ?? ""),
            DictionaryConstants.HealthStatus.HasSevereDisability(app.HealthStatus ?? "")
                || ClassificationConstants.DisabilityLevel.IsSevereForAssistance(app.DisabilityLevel ?? "", app.DisabilityType),
            headAge >= AgeConstants.ELDERLY_THRESHOLD,
            headAge > 0 && headAge < AgeConstants.MINOR_THRESHOLD);
    }

    /// <summary>
    /// 成员分类施保判定（权威口径）：重病走 IsSevereDisease 标记 + 健康状态双通道；
    /// 重残走 IsSevereDisability + 健康状态 + 残疾等级（含三级智力/精神）
    /// </summary>
    private static (bool SevereIllness, bool SevereDisability, bool Elderly, bool Minor) EvaluateMemberFlags(FamilyMember m)
    {
        var age = m.Age ?? 0;
        return (
            m.IsSevereDisease || DictionaryConstants.HealthStatus.HasSevereDisease(m.HealthStatus ?? ""),
            m.IsSevereDisability
                || DictionaryConstants.HealthStatus.HasSevereDisability(m.HealthStatus ?? "")
                || ClassificationConstants.DisabilityLevel.IsSevereForAssistance(
                    m.DisabilityLevelKeyResolved, m.DisabilityType),
            age >= AgeConstants.ELDERLY_THRESHOLD,
            age > 0 && age < AgeConstants.MINOR_THRESHOLD);
    }

    private static bool IsClassifiedMember(FamilyMember m)
    {
        var flags = EvaluateMemberFlags(m);
        return flags.SevereIllness || flags.SevereDisability || flags.Elderly || flags.Minor;
    }

    /// <summary>
    /// 分类施保共计人数：判定集合 = 户主（主表）+ 共同生活成员（已排除赡养义务人/已死亡）。
    /// count 每人只计 1 次（与权威 count 语义一致）；分项可叠加展示（与权威 Types 叠加语义一致）。
    /// </summary>
    private static (string text, int count) BuildClassifiedCount(ApplicationEntity app, List<FamilyMember> members)
    {
        var head = EvaluateHeadFlags(app);
        bool headEligible = head.SevereIllness || head.SevereDisability || head.Elderly || head.Minor;
        var eligible = members.Where(IsClassifiedMember).ToList();
        int count = (headEligible ? 1 : 0) + eligible.Count;
        if (count == 0) return ("共计 0 人", 0);

        // 类型列表（去重，一人可同时符合多项；count 为去重后人数）
        var types = new List<string>();
        if (head.SevereIllness || eligible.Any(m => EvaluateMemberFlags(m).SevereIllness)) types.Add("重病");
        if (head.SevereDisability || eligible.Any(m => EvaluateMemberFlags(m).SevereDisability)) types.Add("重残");
        if (head.Elderly || eligible.Any(m => EvaluateMemberFlags(m).Elderly)) types.Add("60周岁以上老人");
        if (head.Minor || eligible.Any(m => EvaluateMemberFlags(m).Minor)) types.Add("18周岁以下未成年人");

        return ($"共计 {count} 人，其中 {string.Join("、", types)}", count);
    }

    /// <summary>
    /// 分类施保享受类型（复选框格式）：判定集合 = 户主 + 共同生活成员
    /// </summary>
    private static string BuildClassifiedSubsidyTypeDisplay(ApplicationEntity app, List<FamilyMember> members)
    {
        var head = EvaluateHeadFlags(app);
        bool hasSevereIllness = head.SevereIllness || members.Any(m => EvaluateMemberFlags(m).SevereIllness);
        bool hasSevereDisability = head.SevereDisability || members.Any(m => EvaluateMemberFlags(m).SevereDisability);
        bool hasElderly = head.Elderly || members.Any(m => EvaluateMemberFlags(m).Elderly);
        bool hasMinor = head.Minor || members.Any(m => EvaluateMemberFlags(m).Minor);

        return $"{(hasSevereIllness ? "☑" : "□")}重病 {(hasSevereDisability ? "☑" : "□")}重残 {(hasElderly ? "☑" : "□")}60周岁以上老人 {(hasMinor ? "☑" : "□")}18周岁以下未成年人";
    }

    /// <summary>
    /// 审核确认意见：户主 + 共同生活成员逐人列出符合的分类施保加发条件
    /// </summary>
    private static string BuildAuditOpinion(ApplicationEntity app, List<FamilyMember> members, OrganizationInfoDto orgInfo)
    {
        var lines = new List<string>();
        int seq = 0;

        var head = EvaluateHeadFlags(app);
        if (head.SevereIllness || head.SevereDisability || head.Elderly || head.Minor)
        {
            var headReasons = new List<string>();
            var headAge = IdCardValidator.ExtractAgeBasic(app.ApplicantIdCard ?? "") ?? 0;
            if (head.SevereIllness) headReasons.Add("重病");
            if (head.SevereDisability) headReasons.Add("重残");
            if (head.Elderly) headReasons.Add($"{headAge}周岁以上老人");
            if (head.Minor) headReasons.Add($"{headAge}周岁以下未成年人");
            var headReasonText = string.Join("、", headReasons);
            var headSuffix = headReasons.Count > 1 ? "（仅享受一项加发）" : "";
            lines.Add($"{++seq}. {app.ApplicantName}（户主）：{headReasonText}{headSuffix}；");
        }

        foreach (var m in members.Where(IsClassifiedMember))
        {
            var flags = EvaluateMemberFlags(m);
            var memberReasons = new List<string>();
            if (flags.SevereIllness) memberReasons.Add("重病");
            if (flags.SevereDisability) memberReasons.Add("重残");
            if (flags.Elderly) memberReasons.Add($"{m.Age}周岁以上老人");
            if (flags.Minor) memberReasons.Add($"{m.Age}周岁以下未成年人");

            var reasonText = string.Join("、", memberReasons);
            var suffix = memberReasons.Count > 1 ? "（仅享受一项加发）" : "";
            lines.Add($"{++seq}. {m.Name}：{reasonText}{suffix}；");
        }

        if (seq == 0) return "";
        var result = new List<string> { "经审核，以下家庭成员符合分类施保加发条件：" };
        result.AddRange(lines);
        return string.Join("\n", result);
    }

    /// <summary>
    /// 构建核实待遇文本
    /// </summary>
    private static string BuildLandStatusText(ApplicationEntity app)
    {
        var area = app.FamilyLandArea;
        if (area <= 0) return "";
        return $"{FormatDecimal(area)}亩";
    }

    /// <summary>
    /// 救助类别勾选框（选项名称采用标准法规长名称）
    /// </summary>
    private static string BuildClassificationCheckbox(string code)
    {
        var isSubsistence = ClassificationConstants.IsCodeSubsistence(code);
        var isLowIncome = ClassificationConstants.IsCodeLowIncome(code);
        var isDestitute = ClassificationConstants.IsCodeDestitute(code);
        var isRigid = ClassificationConstants.IsCodeRigidExpenditure(code);
        return $"{(isSubsistence ? "☑" : "□")}最低生活保障对象 {(isLowIncome ? "☑" : "□")}最低生活保障边缘家庭 {(isDestitute ? "☑" : "□")}特困人员 {(isRigid ? "☑" : "□")}刚性支出困难家庭";
    }
    private static string BuildLandStatusCheckbox(ApplicationEntity app)
    {
        var hasSelf = app.SelfFarmedLandArea > 0;
        var hasSublease = app.SubleasedLandArea > 0;
        var hasContract = app.ContractedLandArea > 0;
        if (!hasSelf && !hasSublease && !hasContract) return "";
        return $"{(hasSelf ? "☑" : "□")}自种 {(hasSublease ? "☑" : "□")}转包 {(hasContract ? "☑" : "□")}承包";
    }

    /// <summary>
    /// 土地亩数明细：自种X亩 转包X亩 承包X亩
    /// </summary>
    private static string BuildLandAreaDetail(ApplicationEntity app)
    {
        var parts = new List<string>();
        if (app.SelfFarmedLandArea > 0) parts.Add($"自种{FormatDecimal(app.SelfFarmedLandArea)}亩");
        if (app.SubleasedLandArea > 0) parts.Add($"转包{FormatDecimal(app.SubleasedLandArea)}亩");
        if (app.ContractedLandArea > 0) parts.Add($"承包{FormatDecimal(app.ContractedLandArea)}亩");
        return parts.Count > 0 ? string.Join(" ", parts) : "";
    }

    /// <summary>
    /// 村级土地说明：享受补贴类型与内容。
    /// 逐行完整算式：比例=100% 为「10亩×75.6元/亩=756.00元」；
    /// 折算后为「10亩×75.6元/亩×35.20%=266.11元」——避免"面积×单价"与实际金额不符的误解。
    /// </summary>
    private static string BuildSubsidyTypeContent(ApplicationEntity app, Services.Domain.SocialAssistance.EconomicDetailData? economicDetail)
    {
        if (economicDetail?.Subsidies == null || economicDetail.Subsidies.Count == 0)
            return "无补贴";

        var sb = new global::System.Text.StringBuilder();
        foreach (var subsidy in economicDetail.Subsidies)
        {
            if (sb.Length > 0) sb.Append("；");
            var percent = Math.Round(subsidy.RatioFactor * 100, 2);
            var ratioPart = percent >= 99.99m ? "" : $"×{percent:F2}%";
            // 金额型行（面积/单价均为 0，如「大豆品种补贴」无统一单价的分类）：无亩数与单价可写，
            // 直接给出金额算式，否则会打出「0亩×0元/亩=500元」这类自相矛盾文案。
            if (subsidy.Area == 0 && subsidy.UnitPrice == 0)
            {
                var baseAmount = subsidy.OriginalAmount > 0 ? subsidy.OriginalAmount : subsidy.Amount;
                sb.Append(percent >= 99.99m
                    ? $"{subsidy.SubsidyType}={FormatDecimal(baseAmount)}元"
                    : $"{subsidy.SubsidyType}原{FormatDecimal(baseAmount)}元{ratioPart}={FormatDecimal(subsidy.Amount)}元");
                continue;
            }
            sb.Append($"{subsidy.SubsidyType}{FormatDecimal(subsidy.Area)}亩×{FormatDecimal(subsidy.UnitPrice)}元/亩{ratioPart}={FormatDecimal(subsidy.Amount)}元");
        }
        return sb.ToString();
    }

    /// <summary>
    /// 村级土地说明：土地详细信息。
    /// 第一句直接使用主表折算面积（表单保存时已按家庭份额折算的现成结果，不再重复计算）；
    /// 第二句按台账全部登记人员口径实时汇总，分类说明死亡继承（点名继承人）/无土地权/外来土地人员，
    /// 分摊公式采用份额制（LandShareCalculator 权威算法，与申请表单 CalculateLandConfirmationArea 同源），
    /// 末值为乘积计算值，与第一句享有面积天然一致；不再读取主表 total_confirmed_land_area / confirmed_person_count 死列。
    /// </summary>
    private static string BuildLandDetailInfo(ApplicationEntity app, Services.Domain.SocialAssistance.EconomicDetailData? economicDetail, HashSet<string> familyNames)
    {
        var selfArea = app.SelfFarmedLandArea > 0 ? FormatDecimal(app.SelfFarmedLandArea) : "0";
        var subleaseArea = app.SubleasedLandArea > 0 ? FormatDecimal(app.SubleasedLandArea) : "0";
        var contractArea = app.ContractedLandArea > 0 ? FormatDecimal(app.ContractedLandArea) : "0";
        var totalArea = app.FamilyLandArea > 0 ? FormatDecimal(app.FamilyLandArea) : "0";

        var sb = new global::System.Text.StringBuilder();
        sb.Append($"该户享有土地{totalArea}亩，其中自种{selfArea}亩，转包{subleaseArea}亩，承包{contractArea}亩");

        // 土地台账人数 + 特殊状态说明 + 份额制分摊公式（口径与申请表单 CalculateLandConfirmationArea 一致）
        if (economicDetail?.LandConfirmationGroups is { Count: > 0 })
        {
            var groups = economicDetail.LandConfirmationGroups;
            // 登记总人数取全部台账人员（含死亡继承/无土地权等特殊状态，不静默过滤）
            var totalPersonCount = groups.Sum(g => g.Persons.Count);
            var totalConfirmedArea = (decimal)groups.Sum(g => g.TotalArea);

            // 特殊状态人员说明（仅非零项展示）：死亡继承逐人点名继承人
            var specialParts = new List<string>();
            foreach (var group in groups)
            {
                foreach (var p in group.Persons)
                {
                    if (p.LandStatus == LandStatusConstants.DECEASED_INHERITANCE)
                    {
                        specialParts.Add(string.IsNullOrWhiteSpace(p.LandInheritTo)
                            ? $"{p.Name}死亡（继承人未定）"
                            : $"{p.Name}死亡由{p.LandInheritTo}继承");
                    }
                }
            }
            var noRightCount = groups.Sum(g => g.Persons.Count(p => p.LandStatus == LandStatusConstants.NO_LAND_RIGHT));
            var externalCount = groups.Sum(g => g.Persons.Count(p => p.LandStatus == LandStatusConstants.EXTERNAL_LAND));
            if (noRightCount > 0) specialParts.Add($"无土地权{noRightCount}人");
            if (externalCount > 0) specialParts.Add($"外来土地{externalCount}人");

            // 份额制分摊：有效总份额为分母，本户命中份额为分子
            decimal totalShares = 0, familyShares = 0;
            int familyPersonCount = 0;
            foreach (var group in groups)
            {
                var gShares = (decimal)group.TotalShares;
                if (gShares <= 0) continue;

                totalShares += gShares;
                foreach (var kv in LandShareCalculator.ComputeEffectiveShares(group))
                {
                    if (!familyNames.Contains(kv.Key.Trim())) continue;
                    familyShares += kv.Value;
                    familyPersonCount++;
                }
            }

            if (totalPersonCount > 0 && totalShares > 0 && totalConfirmedArea > 0)
            {
                var ratio = familyShares / totalShares;
                var calcArea = Math.Round(totalConfirmedArea * ratio, 2);
                var specialText = specialParts.Count > 0 ? $"（{string.Join("，", specialParts)}）" : string.Empty;
                sb.Append($"。土地台账共登记{totalPersonCount}人{specialText}，参与分摊{totalShares:0.##}份，" +
                          $"本户家庭成员{familyPersonCount}人计{familyShares:0.##}份，占总份额{ratio * 100:0.#}%，" +
                          $"即总台账面积{FormatDecimal(totalConfirmedArea)}亩÷{totalShares:0.##}份×{familyShares:0.##}份≈{FormatDecimal(calcArea)}亩");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// 核实待遇文本：分类取文书基准分类（复核前旧分类），app 仅保留签名占位
    /// </summary>
    private string BuildVerifiedBenefitText(ApplicationEntity app)
    {
        var familyTypeName = ClassificationConstants.ConvertToFamilyTypeName(_docClassification);
        return $"经调查核实，该家庭符合{familyTypeName}条件，补助执行时间：";
    }

    /// <summary>
    /// 构建资产核查家庭成员名单文本（部省协查函）
    /// 格式：户主姓名；成员姓名（关系）、成员姓名（关系）…
    /// </summary>
    private string BuildAssetCheckFamilyMemberInfo(AssetVerificationDetail detail)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(detail.ApplicantName))
            parts.Add($"户主{detail.ApplicantName}");

        if (detail.FamilyMembers != null)
        {
            foreach (var m in detail.FamilyMembers)
            {
                if (m.IsHead || m.IdCard == detail.ApplicantIdCard || m.Name == detail.ApplicantName)
                    continue;

                var rel = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, m.Relationship ?? "");
                var relDisplay = string.IsNullOrEmpty(rel) ? m.Relationship ?? "" : rel;
                parts.Add($"{m.Name}（{relDisplay}）");
            }
        }

        return parts.Count > 0 ? string.Join("；", parts) : "-";
    }

    /// <summary>
    /// 构建户主及家庭成员状况文本（模板10：最低生活保障申请书）。
    /// 只拼接户主 + 共同生活成员（不含赡养人 Support）；每人固定输出
    /// 姓名、性别、年龄、身体状况、工作单位、婚姻状况、文化程度。
    /// </summary>
    private string BuildFamilyMemberInfoText(ApplicationEntity app, List<FamilyMember> members)
    {
        var parts = new List<string>();

        // 户主
        var headGender = AddressResolver.ExtractGenderFromIdCard(app.ApplicantIdCard);
        var headAge = AddressResolver.ExtractAgeFromIdCard(app.ApplicantIdCard);
        parts.Add(
            $"户主{app.ApplicantName}，{headGender}，{headAge}岁" +
            $"，身体状况{DisplayOrFallback(GetDictDisplay(DictionaryTypeCodes.HealthStatuses, app.HealthStatus))}" +
            $"，{WorkUnitText(app.WorkUnit)}" +
            $"，婚姻状况{DisplayOrFallback(GetDictDisplay(DictionaryTypeCodes.MaritalStatuses, app.MaritalStatus))}" +
            $"，文化程度{DisplayOrFallback(GetDictDisplay(DictionaryTypeCodes.EducationLevels, app.EducationLevel))}");

        // 共同生活成员（sharedMembers 已排除户主、赡养人、死亡成员；这里再兜底过滤一次）
        foreach (var m in members)
        {
            if (m.IsHouseholdHead
                || m.IdCard == app.ApplicantIdCard
                || string.Equals(
                    MemberCategoryHelper.Normalize(
                        m.MemberCategory, m.IsApplicant, m.RelationshipToHead),
                    MemberCategoryConstants.SUPPORT,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var gender = AddressResolver.ExtractGenderFromIdCard(m.IdCard);
            var age = AddressResolver.ExtractAgeFromIdCard(m.IdCard);
            var rel = _dictCacheService.GetValue(DictionaryTypeCodes.FamilyRelationships, m.RelationshipToHead);
            parts.Add(
                $"{rel}{m.Name}，{gender}，{age}岁" +
                $"，身体状况{DisplayOrFallback(GetDictDisplay(DictionaryTypeCodes.HealthStatuses, m.HealthStatus))}" +
                $"，{WorkUnitText(m.WorkUnit)}" +
                $"，婚姻状况{DisplayOrFallback(GetDictDisplay(DictionaryTypeCodes.MaritalStatuses, m.MaritalStatus))}" +
                $"，文化程度{DisplayOrFallback(GetDictDisplay(DictionaryTypeCodes.EducationLevels, m.EducationLevel))}");
        }

        return parts.Count > 0 ? string.Join("；", parts) : "-";
    }

    /// <summary>字典 key → 中文；空值返回空串，交给 DisplayOrFallback 兜底。</summary>
    private string GetDictDisplay(string category, string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : _dictCacheService.GetValue(category, value);

    /// <summary>性别显示：优先字典缓存，缓存未命中/仍是 key 时回退 DictValueMapper。</summary>
    private string DisplayGender(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var display = _dictCacheService.GetValue(DictionaryTypeCodes.Gender, value);
        if (!string.IsNullOrWhiteSpace(display) && !string.Equals(display, value, StringComparison.Ordinal))
        {
            return display;
        }

        // 缓存未命中/仍是 key 时的兜底（共享源不能依赖 Web 独有 DictValueMapper）。
        return value.Trim() switch
        {
            "Male" or "M" or "男" => "男",
            "Female" or "F" or "女" => "女",
            _ => value
        };
    }

    /// <summary>工作单位文案：空值显示“无工作单位”，非空显示“在X工作”。</summary>
    private static string WorkUnitText(string? workUnit)
        => string.IsNullOrWhiteSpace(workUnit)
            ? "无工作单位"
            : $"在{workUnit.Trim()}工作";

    /// <summary>空字段统一显示“未填写”，保证七项内容完整。</summary>
    private static string DisplayOrFallback(string? value)
        => string.IsNullOrWhiteSpace(value) ? "未填写" : value.Trim();

    /// <summary>
    /// 构建经济收入状况文本（模板10：最低生活保障申请书）
    /// </summary>
    private string BuildIncomeSituationText(ApplicationEntity app, EconomicDetailData? economicDetail)
    {
        var parts = new List<string>();

        // 户籍类型
        var hukouType = app.HukouType?.ToLowerInvariant() switch
        {
            "rural" => "农村",
            "urban" => "城市",
            _ => app.HukouType ?? ""
        };

        void AddMonthly(string label, decimal value)
        {
            if (value != 0)
                parts.Add($"{label}{FormatDecimal(value * 12)}元/年");
        }

        void AddAnnual(string label, decimal value, string note = "")
        {
            if (value != 0)
                parts.Add($"{label}{FormatDecimal(value)}元/年{note}");
        }

        // 收入构成（年值口径：月值项×12、年值项原样，构成之和 = 家庭年收入 TotalAnnualIncome）
        AddMonthly("务工收入", app.WorkIncomeTotal);
        AddMonthly("经营收入", app.BusinessIncomeTotal);
        AddMonthly("财产性收入", app.PropertyIncomeTotal);
        AddMonthly("转移性收入", app.TransferIncomeTotal);
        AddAnnual("赡养收入", app.AlimonyIncome);          // 赡养存储为年值
        AddMonthly("其他收入", app.OtherIncomeTotal);

        // 土地和补贴本身是年值（补贴为折算后值，比例≠100% 时附条件注记）
        AddAnnual("土地收入", app.LandIncomeTotal);
        AddAnnual("农业补贴", app.SubsidyTotal, SubsidyRatioHelper.BuildNote(economicDetail?.Subsidies));

        // 合计（年值为权威口径，月值 = 年值÷12 分解显示）
        var totalAnnual = app.TotalAnnualIncome;
        var totalMonthly = app.TotalFamilyIncome;
        var perCapitaAnnual = app.PerCapitaAnnualIncome;
        parts.Add($"家庭月收入{FormatDecimal(totalMonthly)}元，家庭年收入{FormatDecimal(totalAnnual)}元");
        parts.Add($"人均年收入{FormatDecimal(perCapitaAnnual)}元");
        AddMonthly("刚性支出", app.RigidExpenditure);

        var text = parts.Count > 0 ? string.Join("；", parts) : "-";

        // 前缀：户籍类型说明
        return $"本人为{hukouType}户口，{text}。";
    }

    // ========================
    //  模板8（邻里访问调查表）复合字段构建
    // ========================

    /// <summary>
    /// 构建收入来源详细说明（模板8：邻里访问调查表"主要收入来源"字段）
    /// 逐条列出具体来源与金额，如"养老金7.12元/月、务工收入30元/月、土地收入5748元/年"
    /// </summary>
    private string BuildIncomeSourceSummary(ApplicationEntity app, EconomicDetailData? economicDetail)
    {
        var items = new List<string>();

        if (economicDetail != null)
        {
            // 转移性收入：具体到收入类型（如"养老金"）
            if (economicDetail.TransferIncomes != null)
                foreach (var t in economicDetail.TransferIncomes)
                {
                    var type = string.IsNullOrEmpty(t.IncomeType)
                        ? "转移性收入"
                        : IncomeDetailTypeMapper.GetTransferSubTypeDisplay(t.IncomeType);
                    items.Add($"{type}{FormatDecimal((t.MonthlyAmount ?? 0) * 12)}元/年");
                }

            // 务工收入
            if (economicDetail.LaborIncomes != null)
                foreach (var l in economicDetail.LaborIncomes)
                    items.Add($"务工收入{FormatDecimal((l.MonthlyIncome ?? 0) * 12)}元/年");

            // 经营收入
            if (economicDetail.BusinessIncomes != null)
                foreach (var b in economicDetail.BusinessIncomes)
                    items.Add($"经营收入{FormatDecimal((b.MonthlyIncome ?? 0) * 12)}元/年");

            // 种植/养殖收入（年收入）
            if (economicDetail.BreedingIncomes != null)
                foreach (var br in economicDetail.BreedingIncomes)
                    items.Add($"{br.BreedingType ?? "种植"}收入{FormatDecimal(br.AnnualIncome)}元/年");

            // 其他收入
            if (economicDetail.OtherIncomes != null)
                foreach (var o in economicDetail.OtherIncomes)
                {
                    var type = string.IsNullOrEmpty(o.IncomeType) ? "其他收入" : o.IncomeType;
                    items.Add($"{type}{FormatDecimal(o.Amount * 12)}元/年");
                }
        }

        // 赡养费（年值）、土地收入（年值）、农业补贴（年值）来自申请汇总字段
        if (app.AlimonyIncome != 0)
            items.Add($"赡养费{FormatDecimal(app.AlimonyIncome)}元/年");
        if (app.LandIncomeTotal != 0)
            items.Add($"土地收入{FormatDecimal(app.LandIncomeTotal)}元/年");
        if (app.SubsidyTotal != 0)
            items.Add($"农业补贴{FormatDecimal(app.SubsidyTotal)}元/年{SubsidyRatioHelper.BuildNote(economicDetail?.Subsidies)}");

        return items.Count > 0 ? string.Join("、", items) : "-";
    }

    private string BuildBreedingIncomeDesc(EconomicDetailData? economicDetail)
    {
        if (economicDetail?.BreedingIncomes == null || economicDetail.BreedingIncomes.Count == 0)
            return "-";

        var items = economicDetail.BreedingIncomes.Select(b =>
            $"{b.BreedingType ?? "种植"}：数量{b.Quantity}，收入{FormatDecimal(b.AnnualIncome)}元");
        return $"有：{string.Join("；", items)}";
    }

    private string BuildBusinessIncomeDesc(EconomicDetailData? economicDetail)
    {
        if (economicDetail?.BusinessIncomes == null || economicDetail.BusinessIncomes.Count == 0)
            return "-";

        var items = economicDetail.BusinessIncomes.Select(b =>
        {
            var vendorType = IncomeDetailTypeMapper.GetBusinessSubTypeDisplay(b.VendorType);
            var entityType = IncomeDetailTypeMapper.GetBusinessEntityTypeDisplay(b.BusinessEntityType);
            var companyName = b.CompanyName ?? "";
            var businessKind = string.Join("·", new[] { entityType, vendorType }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            var namePart = (!string.IsNullOrEmpty(companyName), !string.IsNullOrEmpty(businessKind)) switch
            {
                (true, true) => $"{businessKind}（{companyName}）",
                (true, false) => companyName,
                (false, true) => businessKind,
                _ => "经营收入"
            };
            return $"经营{namePart}，月收入{FormatDecimal(b.MonthlyIncome ?? 0)}元";
        });
        return $"有：{string.Join("；", items)}";
    }

    /// <summary>
    /// 务工收入明细（档案_定期复核审批表{务工明细}、档案_邻里访问调查表{劳务收入}）。
    /// 2026-11 打印口径：{务工收入} 金额 = 务工明细 + 转移性（工资性）收入（见 INCOME_LABOR 供给行），
    /// 明细同步补一句来源，否则「金额2000元 / 明细"-"」自相矛盾（奚德芳：工资性收入2000元/月无务工录入行）。
    /// 务工与工资性收入均无时才返回 "-"。
    /// </summary>
    private string BuildLaborIncomeDesc(EconomicDetailData? economicDetail)
    {
        var items = new List<string>();

        if (economicDetail?.LaborIncomes is { Count: > 0 } laborIncomes)
        {
            items.AddRange(laborIncomes.Select(l =>
            {
                var workUnit = l.WorkUnit ?? "";
                var incomeType = IncomeDetailTypeMapper.GetLaborSubTypeDisplay(l.IncomeSubType);
                var desc = (!string.IsNullOrEmpty(workUnit), !string.IsNullOrEmpty(incomeType)) switch
                {
                    (true, true) => $"在{workUnit}从事{incomeType}工作",
                    (true, false) => $"在{workUnit}工作",
                    (false, true) => $"从事{incomeType}工作",
                    _ => "务工收入"
                };
                return $"{desc}，月收入{FormatDecimal(l.MonthlyIncome ?? 0)}元，工作{l.MonthsWorked ?? 0}个月/年";
            }));
        }

        // 并入务工口径的工资性（转移性）收入来源说明：与 {务工收入} 金额同源同范围
        if (economicDetail?.TransferIncomes is { Count: > 0 } transferIncomes)
        {
            items.AddRange(transferIncomes
                .Where(t => (t.MonthlyAmount ?? t.TotalAmount) > 0)
                .Select(t =>
                {
                    var source = string.IsNullOrWhiteSpace(t.IncomeType)
                        ? "转移性收入"
                        : IncomeDetailTypeMapper.GetTransferSubTypeDisplay(t.IncomeType);
                    var owner = string.IsNullOrWhiteSpace(t.MemberName) ? "" : $"{t.MemberName}的";
                    return $"{owner}{source}{FormatDecimal(t.MonthlyAmount ?? t.TotalAmount)}元/月（工资性收入并入务工收入）";
                }));
        }

        return items.Count > 0 ? $"有：{string.Join("；", items)}" : "-";
    }

    private string BuildFarmEquipmentDesc(EconomicDetailData? economicDetail)
    {
        if (economicDetail?.BreedingIncomes == null || economicDetail.BreedingIncomes.Count == 0)
            return "";

        var items = economicDetail.BreedingIncomes.Select(b =>
            $"{b.BreedingType ?? "种植"}，数量{b.Quantity}，年收入{FormatDecimal(b.AnnualIncome)}元");
        return string.Join("；", items);
    }

    private string BuildVehicleDesc(EconomicDetailData? economicDetail)
    {
        if (economicDetail?.Vehicles == null || economicDetail.Vehicles.Count == 0)
            return "";

        var items = economicDetail.Vehicles.Select(v =>
            $"{v.Brand} {v.Model}（{v.LicensePlate}），估值{FormatDecimal(v.EstimatedValue)}元");
        return string.Join("；", items);
    }

    private string BuildHouseDesc(EconomicDetailData? economicDetail)
    {
        if (economicDetail?.FamilyProperties == null || economicDetail.FamilyProperties.Count == 0)
            return "";

        var items = economicDetail.FamilyProperties.Select(p =>
            $"{p.HousingStructure ?? "未知"}结构，面积{FormatDecimal(p.Area)}㎡，{p.HousingNature ?? "未知"}");
        return string.Join("；", items);
    }

    private string BuildGuaranteeTypeDisplay(string classificationResult)
    {
        if (string.IsNullOrEmpty(classificationResult)) return "-";

        if (classificationResult.Contains("Subsistence"))
            return "保障金";
        if (classificationResult.Contains("Destitute"))
            return "供养金";
        if (classificationResult.Contains("LowIncome") || classificationResult.Contains("LowIncomeSingle"))
            return "-";

        return "-";
    }

    /// <summary>
    /// 渐退期审批表「退出渐退期情况」分型拼句（仅本户存在渐退记录才产出；仍在渐退留空）。
    /// 日期统一用复核日 change_date；句式 A–D 见 docs/20260924_业务节点文书直出规范.md 同类约定。
    /// 取数失败时返回空串（不阻断整表预览），业务日志已由服务层记录。
    /// </summary>
    private async Task<string> BuildGraceExitSituationAsync(
        ApplicationEntity app,
        GracePeriodRecord grace,
        CancellationToken ct = default)
    {
        // E：仍在渐退（记录有效且档案未停）→ 留空供后续手写
        if (grace.IsActive && app.Status != ApplicationStatusCodes.STOPPED)
            return "";

        try
        {
            var exitRes = await _changeService.GetLatestGraceExitChangeAsync(app.Id, ct);
            var exit = exitRes.IsSuccess ? exitRes.Value : null;

            // A：经济复核 + 触发停保 + 新分类属停保族
            if (exit != null
                && exit.ChangeReasonType == ChangeReasonTypeConstants.EconomicReview
                && exit.TriggeredStop == true
                && !string.IsNullOrEmpty(exit.NewClassification)
                && ClassificationConstants.IsCodeStop(exit.NewClassification))
            {
                var d = exit.ChangeDate?.ToString("yyyy年M月d日") ?? app.StopDate.ToString("yyyy年M月d日");
                return $"于{d}进行经济复核，经审核，家庭经济状况超过保障标准，依据相关规定，经批准，予以停止保障。";
            }

            // B：经济复核但未触发停保（换类/降档等退出渐退）
            if (exit != null && exit.ChangeReasonType == ChangeReasonTypeConstants.EconomicReview)
            {
                var d = exit.ChangeDate?.ToString("yyyy年M月d日") ?? app.StopDate.ToString("yyyy年M月d日");
                return $"于{d}进行经济复核，家庭经济状况发生变化，按规定退出渐退期。";
            }

            // C：户主死亡停保
            if ((exit != null && exit.ChangeReasonType == ChangeReasonTypeConstants.HeadDeceased)
                || app.StopReason == ChangeReasonTypeConstants.HeadDeceased)
            {
                var d = exit?.ChangeDate?.ToString("yyyy年M月d日")
                    ?? (app.StopDate != default ? app.StopDate.ToString("yyyy年M月d日") : "");
                if (string.IsNullOrEmpty(d)) return "";
                return $"于{d}原户主死亡，依据相关规定，经批准，予以停止保障。";
            }

            // D：其他停保（有 stop_reason）
            if (app.Status == ApplicationStatusCodes.STOPPED && !string.IsNullOrEmpty(app.StopReason))
            {
                var d = exit?.ChangeDate?.ToString("yyyy年M月d日")
                    ?? (app.StopDate != default ? app.StopDate.ToString("yyyy年M月d日") : "");
                if (string.IsNullOrEmpty(d)) return "";
                return $"于{d}因{app.StopReason}，经批准，予以停止保障。";
            }

            return "";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "生成退出渐退期情况失败");
            return "";
        }
    }

    /// <summary>
    /// 告知书方向③-次级子场景：**渐退封顶减发**（A2 口径，2026-11 拍板）。
    /// 无「保障金变更登记」（**登记优先**）且本档处于活跃渐退期、原额 &gt; 封顶现发 &gt; 0 时填 NOTICE_* 并返回 true；
    /// 不满足或单人保排除时返回 false，由调用方继续走落空护栏。
    /// 取数与清单门 <c>ChangeDocumentFacts.HasGrantReduce</c> 同源（<c>_gracePeriodService.GetActiveAsync</c>），两侧永不劈叉；
    /// 金额 = 户月保障金（不含分类施保），权威计算在 <c>ApplyGraceCapAsync</c>。
    /// 文案 = 方向③句式 + 渐退期上下文（月数/止期缺失时逐段降级，绝不出空括号）。
    /// </summary>
    private async Task<bool> TryFillGraceCapReduceNoticeAsync(
        ApplicationEntity app, OrganizationInfoDto orgInfo, long applicationId, CancellationToken ct = default)
    {
        // 单人保排除（与清单门 NoticeApplicable 同口径；2026-11 拍板：封顶减发单人保也不出告知书）
        if (ClassificationConstants.IsCodeSingleRescue(app.ClassificationResult ?? string.Empty))
            return false;

        var graceRes = await _gracePeriodService.GetActiveAsync(applicationId, ct);
        var grace = graceRes.IsSuccess ? graceRes.Value : null;
        if (grace is not { } g
            || g.OriginalGuaranteeAmount is not decimal orig
            || g.GraceGrantAmount is not decimal grant
            || orig <= grant
            || grant <= 0)
            return false;

        var reduce = orig - grant;

        // 渐退期上下文逐段降级（月数/止期任一缺失都不产生空括号）
        var periodParts = new List<string>(2);
        if (g.GracePeriodMonths is int months && months > 0)
            periodParts.Add($"{months}个月");
        if (g.EndDate is DateTime endDate)
            periodParts.Add($"至{endDate:yyyy年M月d日}");
        var periodText = periodParts.Count > 0 ? $"（{string.Join("，", periodParts)}）" : "";

        _fieldData[FieldKeys.NOTICE_BUSINESS_CATEGORY] = "变更";
        _fieldData[FieldKeys.COMMUNITY] = app.Community ?? "";
        _fieldData[FieldKeys.NOTICE_FAMILY_SIZE_TEXT] = $"{app.FamilySize}人";
        // 承办分类：渐退不改享受类别，取渐退登记的原分类（缺省回落档案自身分类）
        _fieldData[FieldKeys.NOTICE_HANDLING_CATEGORY] = ClassificationConstants.ConvertToFullName(
            string.IsNullOrEmpty(g.OriginalClassification)
                ? app.ClassificationResult ?? ""
                : g.OriginalClassification);
        _fieldData[FieldKeys.NOTICE_BENEFIT_TYPE] = "调整享受";
        _fieldData[FieldKeys.NOTICE_BENEFIT_RESULT] = "社会救助保障待遇";
        _fieldData[FieldKeys.NOTICE_DETAILED_REASON] =
            $"经审核，你户月保障金由{orig:F2}元调整为{grant:F2}元（减发{reduce:F2}元/月）"
            + $"，已进入渐退期{periodText}，期内按封顶标准发放";
        _fieldData[FieldKeys.NOTICE_CUSTOM_REASON] = "";
        _fieldData[FieldKeys.NOTICE_DELIVERER] = _operatorName ?? "";
        _fieldData[FieldKeys.NOTICE_ORG_UNIT] = orgInfo.OperatorUnitName ?? "";
        _fieldData[FieldKeys.NOTICE_DATE] = DateTime.Now.ToString("yyyy年MM月dd日");

        LogBusiness("渐退封顶减发告知书字段已装配",
            ("ApplicationId", applicationId.ToString()),
            ("OriginalAmount", orig.ToString("F2")),
            ("GrantAmount", grant.ToString("F2")),
            ("Reduce", reduce.ToString("F2")),
            ("Months", g.GracePeriodMonths?.ToString() ?? ""),
            ("EndDate", g.EndDate?.ToString("yyyy-MM-dd") ?? ""));
        return true;
    }

    /// <summary>
    /// 渐退期审批表「变动情况说明」分句拼装（家庭人员/收入/享受类别/保障金/财产状况，分号连接、句号收尾）。
    /// 停旧建新链（OriginalApplicationId>0）：人口与家庭年收入取旧档对比，括号内注明原户主停保原因；
    /// 经济复核同档：人口无变化省略该分句，月人均收入取变更记录新旧值；
    /// 旧档读取/变更查询失败仅跳过对应分句（LogWarn），类别/保障金/财产照常输出——不吞整段。
    /// </summary>
    private async Task<string> BuildGraceChangeDetailAsync(ApplicationEntity app, GracePeriodRecord grace, string subsidyRatioNote = "", CancellationToken ct = default)
    {
        var parts = new List<string>();
        decimal? chainOldClassified = null;

        if (app.OriginalApplicationId > 0)
        {
            var oldRes = await _applicationService.GetByIdAsync(app.OriginalApplicationId, ct);
            var old = oldRes.IsSuccess ? oldRes.Value : null;
            if (old == null)
            {
                LogBusiness("变动情况说明-旧档读取失败降级", ("ApplicationId", app.Id.ToString()), ("OriginalApplicationId", app.OriginalApplicationId.ToString()));
            }
            else
            {
                // 总额/分项/人口对比旧值：Before 快照优先（经济复核链旧档行已被表单覆写为新值，不可信）；
                // 死亡/户主变更链旧档未被编辑，无快照时旧档行即真旧值。
                BeforeSnapshotOldValues? snap = null;
                var snapRes = await _changeService.GetLatestBeforeSnapshotAsync(app.OriginalApplicationId, ct);
                if (snapRes.IsFailure)
                {
                    LogBusiness("变动情况说明-快照旧值查询失败降级", ("ApplicationId", app.Id.ToString()), ("ErrorCode", snapRes.ErrorCode ?? ""));
                }
                else
                {
                    snap = snapRes.Value;
                }

                var oldFamilySize = snap?.OldFamilySize ?? old.FamilySize;
                if (oldFamilySize != app.FamilySize)
                {
                    var stopDay = old.StopDate != default ? old.StopDate.ToString("yyyy年M月d日") : "";
                    string cause;
                    if (old.StopReason == ChangeReasonTypeConstants.HeadDeceased)
                    {
                        cause = string.IsNullOrEmpty(stopDay) ? "原户主死亡" : $"原户主{old.ApplicantName}于{stopDay}死亡";
                    }
                    else if (old.StopReason.Contains("经济复核"))
                    {
                        // 复核链户主未变，旧档停止仅是停旧建新，不能写"停止保障"
                        cause = "经济复核后重新认定";
                    }
                    else
                    {
                        cause = string.IsNullOrEmpty(stopDay) ? "原户主停止保障" : $"原户主{old.ApplicantName}于{stopDay}停止保障";
                    }
                    parts.Add($"家庭人口由{oldFamilySize}人变为{app.FamilySize}人（{cause}）");
                }

                var incomePart = BuildAnnualIncomeComparisonPart(snap, old, app, subsidyRatioNote);
                if (!string.IsNullOrEmpty(incomePart))
                {
                    parts.Add(incomePart);
                }

                // 分类施保原值：死亡/户主变更链旧档未被编辑，旧档行即真旧值（复核链为同档覆写，不取）
                chainOldClassified = old.ClassifiedSubsidyAmount;
            }
        }
        else
        {
            // 经济复核同档更新：旧人均收入仅存于变更记录
            var compRes = await _changeService.GetLatestIncomeComparisonAsync(app.Id, ct);
            if (compRes.IsFailure)
            {
                LogBusiness("变动情况说明-人均收入查询失败降级", ("ApplicationId", app.Id.ToString()), ("ErrorCode", compRes.ErrorCode ?? ""));
            }
            else if (compRes.Value is { } comp
                && comp.OldPerCapitaIncome.HasValue && comp.NewPerCapitaIncome.HasValue
                && comp.OldPerCapitaIncome.Value != comp.NewPerCapitaIncome.Value)
            {
                parts.Add($"月人均收入由{FormatDecimal(comp.OldPerCapitaIncome.Value)}元变为{FormatDecimal(comp.NewPerCapitaIncome.Value)}元");
            }
        }

        var oldClass = ClassificationConstants.ConvertFromCode(grace.OriginalClassification ?? "");
        var newClass = ClassificationConstants.ConvertFromCode(app.ClassificationResult ?? "");
        if (!string.IsNullOrEmpty(oldClass) && !string.IsNullOrEmpty(newClass))
        {
            parts.Add($"享受类别由{oldClass}调整为{newClass}");
        }

        if (grace.OriginalGuaranteeAmount is > 0)
        {
            var newAmt = grace.GraceGrantAmount ?? app.HouseholdMonthlyGuaranteeAmount;
            var oldAmt = grace.OriginalGuaranteeAmount.Value;
            // 渐退封顶未触发时原额=现额：输出"无变化"，而非"由X调整为X"（曾输出"由521调整为521"错例）
            if (oldAmt != newAmt)
                parts.Add($"月保障金由{FormatDecimal(oldAmt)}元调整为{FormatDecimal(newAmt)}元");
            else
                parts.Add($"月保障金{FormatDecimal(oldAmt)}元无变化");
        }

        // 分类施保：户主死亡进入渐退期减去死者享受份额（原=现不输出）
        if (chainOldClassified is decimal oldClassifiedAmt && oldClassifiedAmt != app.ClassifiedSubsidyAmount)
        {
            parts.Add($"分类施保由{FormatDecimal(oldClassifiedAmt)}元调整为{FormatDecimal(app.ClassifiedSubsidyAmount)}元");
        }

        parts.Add("财产状况无变化");
        return string.Join("；", parts) + "。";
    }

    /// <summary>
    /// 拼「家庭年收入由X变为Y，其中…（收入分项对比）」分句；总额与分项均无变化时返回 null。
    /// 旧值来源：Before 快照 Components（复核链真旧值）优先，回退旧档行分项（死亡/户主变更链真旧值）。
    /// 口径统一为年值：务工/经营/财产性/转移性/其他/刚性支出为月值×12，土地收入/农业补贴/赡养费收入为年值原样；
    /// 复核链历史记录（旧档已被覆写、无快照）旧源与新档全等且总额相等 → 不输出，避免误导性"无变化"。
    /// subsidyRatioNote：农业补贴折算条件注记（比例≠100% 非空），附在补贴分项尾部。
    /// </summary>
    private static string? BuildAnnualIncomeComparisonPart(BeforeSnapshotOldValues? snap, ApplicationEntity old, ApplicationEntity app, string subsidyRatioNote = "")
    {
        var oldAnnual = snap?.OldTotalAnnualIncome ?? old.TotalAnnualIncome;
        var totalChanged = oldAnnual != app.TotalAnnualIncome;

        var oldItems = snap?.Components ?? new IncomeComponentValues
        {
            WorkIncomeTotal = old.WorkIncomeTotal,
            BusinessIncomeTotal = old.BusinessIncomeTotal,
            PropertyIncomeTotal = old.PropertyIncomeTotal,
            TransferIncomeTotal = old.TransferIncomeTotal,
            OtherIncomeTotal = old.OtherIncomeTotal,
            RigidExpenditure = old.RigidExpenditure,
            AlimonyIncome = old.AlimonyIncome,
            LandIncomeTotal = old.LandIncomeTotal,
            SubsidyTotal = old.SubsidyTotal
        };
        var newItems = new IncomeComponentValues
        {
            WorkIncomeTotal = app.WorkIncomeTotal,
            BusinessIncomeTotal = app.BusinessIncomeTotal,
            PropertyIncomeTotal = app.PropertyIncomeTotal,
            TransferIncomeTotal = app.TransferIncomeTotal,
            OtherIncomeTotal = app.OtherIncomeTotal,
            RigidExpenditure = app.RigidExpenditure,
            AlimonyIncome = app.AlimonyIncome,
            LandIncomeTotal = app.LandIncomeTotal,
            SubsidyTotal = app.SubsidyTotal
        };

        (string Label, decimal Old, decimal New)[] defs =
        {
            ("务工收入", oldItems.WorkIncomeTotal * 12, newItems.WorkIncomeTotal * 12),
            ("经营收入", oldItems.BusinessIncomeTotal * 12, newItems.BusinessIncomeTotal * 12),
            ("财产性收入", oldItems.PropertyIncomeTotal * 12, newItems.PropertyIncomeTotal * 12),
            ("转移性收入", oldItems.TransferIncomeTotal * 12, newItems.TransferIncomeTotal * 12),
            ("其他收入", oldItems.OtherIncomeTotal * 12, newItems.OtherIncomeTotal * 12),
            ("土地收入", oldItems.LandIncomeTotal, newItems.LandIncomeTotal),
            ("农业补贴", oldItems.SubsidyTotal, newItems.SubsidyTotal),
            ("赡养费收入", oldItems.AlimonyIncome, newItems.AlimonyIncome),
            ("刚性支出", oldItems.RigidExpenditure * 12, newItems.RigidExpenditure * 12),
        };

        var changed = new List<string>();
        var unchanged = new List<string>();
        foreach (var (label, oldValue, newValue) in defs)
        {
            if (oldValue != newValue)
            {
                // 农业补贴为折算后年值，比例≠100% 时附注记避免误读为全额
                var note = label == "农业补贴" ? subsidyRatioNote : "";
                changed.Add($"{label}由{FormatDecimal(oldValue)}元变为{FormatDecimal(newValue)}元{note}");
            }
            else
            {
                unchanged.Add(label);
            }
        }

        if (!totalChanged && changed.Count == 0)
        {
            return null;
        }

        var detail = new List<string>();
        if (changed.Count > 0)
        {
            detail.Add(string.Join("，", changed));
            if (unchanged.Count > 0)
            {
                detail.Add($"其余分项（{string.Join("、", unchanged)}）无变化");
            }
        }

        if (totalChanged)
        {
            var head = $"家庭年收入由{FormatDecimal(oldAnnual)}元变为{FormatDecimal(app.TotalAnnualIncome)}元";
            if (detail.Count > 0)
            {
                return head + "，其中" + string.Join("，", detail);
            }
            return head + "，各收入分项无变化";
        }

        return "收入分项中" + string.Join("，", detail);
    }

    /// <summary>
    /// 生成收入超标停保的详细经济理由（H4：低保标准单点读 IStandardConfigService，
    /// 缺失/无效时抛 CONFIG_NOT_FOUND，禁止硬编码 632/832 回退值写入文书）。
    /// </summary>
    private async Task<string> BuildIncomeExceededReasonAsync(ApplicationEntity app, string? newClassification)
    {
        var sb = new global::System.Text.StringBuilder();
        var familySize = app.FamilySize;
        var totalIncome = app.TotalFamilyIncome;
        var perCapitaIncome = app.PerCapitaIncome;
        var rigidExpenditure = app.RigidExpenditure;
        var isRural = ClassificationConstants.HukouType.IsHukouRural(app.HukouType);

        sb.Append($"经核算，您家庭{familySize}口人，家庭月总收入{totalIncome:N2}元，");
        sb.Append($"人均月收入{perCapitaIncome:N2}元。");

        var stdType = isRural ? "RuralSubsistenceStandard" : "UrbanSubsistenceStandard";
        var stdHukou = isRural ? "Rural" : "Urban";
        var stdResult = await _standardConfigService.GetStandardValueAsync(stdType, stdHukou);
        if (!stdResult.IsSuccess || stdResult.Value <= 0)
        {
            _logger.Error($"停保告知书：最低生活保障标准配置缺失或无效（{stdType}/{stdHukou}），禁止使用硬编码回退值");
            return $"最低生活保障标准配置缺失或无效（{stdType}/{stdHukou}），请在「数据中心-标准配置管理」中维护有效标准后重新生成停保告知书。";
        }
        var standard = stdResult.Value;
        var threshold = standard * ClassificationConstants.LowIncomeMultiplier;

        sb.Append($"{(isRural ? "农村" : "城市")}最低生活保障标准为{standard:N0}元/月，");
        sb.Append($"最低生活保障边缘家庭标准上限为{threshold:N0}元/月（{standard:N0}×1.5）。");

        // 治本：按实际数值决定措辞，杜绝「未超限却写成已超过」的自相矛盾文书。
        // 历史缺陷：此处原为无条件写死「已超过」，致使人均713.92元/上限948元的档案
        // 被写成「已超过低收入标准上限」。即便上游分支已按分类正确分流，这里仍保留
        // 数值判断作为第二道防线——将来若有分支漏配，文案也不会与自身数字打架。
        if (perCapitaIncome >= threshold)
            sb.Append($"您家庭人均月收入{perCapitaIncome:N2}元已超过最低生活保障边缘家庭标准上限{threshold:N2}元，");
        else
            sb.Append($"您家庭人均月收入{perCapitaIncome:N2}元未超过最低生活保障边缘家庭标准上限{threshold:N2}元，");

        // 刚性支出分析（>0 才提：0 支出并非拒保理由，硬接一句反而画蛇添足）
        if (rigidExpenditure > 0)
        {
            // 占比与三条件走 RigidExpenditureRule 单点（与 ClassificationService 判定同口径，分母=毛收入；
            // 旧实现分母为净收入，与判定改版后会给出不同结论）
            var grossAnnual = _incomeCalculationService.CalculateGrossAnnualFamilyIncome(
                app.WorkIncomeTotal, app.BusinessIncomeTotal, app.PropertyIncomeTotal,
                app.TransferIncomeTotal, app.OtherIncomeTotal,
                app.AlimonyIncome, app.LandIncomeTotal, app.SubsidyTotal);
            var ev = RigidExpenditureRule.Evaluate(grossAnnual, app.TotalAnnualIncome, rigidExpenditure, familySize, standard);
            if (ev.ComponentsInconsistent)
                _logger.Warn($"停保告知书：申请{app.Id} 分项毛收入与净额+刚性不一致，占比按分项毛计算");

            // 明示基数为家庭总收入：本段只列净人均，不标基数则群众所列数字×占比对不上（事实性错误）
            sb.Append($"虽有刚性支出{rigidExpenditure:N2}元/月（占家庭总收入{ev.Ratio:P0}），");

            if (ev.RatioTooLow)
                sb.Append("但占比未超过50%，不满足刚性支出困难家庭条件。");
            else if (ev.RatioTooHigh)
                sb.Append("但占比已超过60%，不满足刚性支出困难家庭条件。");
            else if (ev.IncomeCapExceeded)
                sb.Append("但人均收入超过最低生活保障标准2倍，不满足刚性支出困难家庭条件。");
            else
                sb.Append($"扣除刚性支出后人均收入未超过最低生活保障边缘家庭标准（{threshold:N0}元/月），不满足刚性支出困难家庭条件。");
        }

        // 结尾不带句号：模板 241 正文「具体原因：{具体原因}。」自带收尾句号，
        // 生成文本再带句号会渲染成「。。」（装配端 TrimEnd('。') 为第二道防线）。
        sb.Append("根据《牡丹江市低收入人口认定实施细则》（牡民规〔2024〕2号）相关规定，不符合最低生活保障及最低生活保障边缘家庭认定条件");

        return sb.ToString();
    }

    /// <summary>
    /// 是否属「有劳动力且无重病重残」拒保（IneligibleWithLabor）。
    /// 该类拒保的真实原因是家庭成员状况而非收入水平，必须与「收入超标」分流，
    /// 否则告知书会写出与自身数字矛盾的事实性错误。
    /// IneligibleWithLabor 为全量码（非简化码，库内 classification_result 实存该值），直接等值比较。
    /// </summary>
    private static bool IsLaborIneligible(string? newClassification)
        => !string.IsNullOrEmpty(newClassification)
           && ClassificationConstants.IneligibleWithLabor.Equals(newClassification, StringComparison.Ordinal);

    /// <summary>
    /// 生成「有劳动力且无重病重残」拒保的详细经济理由（newClassification = IneligibleWithLabor）。
    ///
    /// 设计要点：
    /// ① 【按分类说，不提收入超标】该类拒保的真实原因是家庭成员状况，不是收入水平——
    ///    库内实例：人均月收入713.92元处于632~948元的低收入区间内，却被旧模板写成
    ///    「已超过低收入标准上限」，属事实性错误，群众一申诉即被推翻。此处必须显式点明
    ///    「收入并未超标」，把拒保理由归位到成员状况上。
    /// ② 【最低工资标准只作事实参照】黑政规〔2025〕1号的档位数值仅用于说明「劳动能力
    ///    对应的收入能力」与就业引导。最低工资标准在《牡丹江市低收入人口认定实施细则》
    ///    中只用于「就业必要成本扣减」（第十六条）与「特困照料护理标准」（第四十五条），
    ///    **严禁**写成「按最低工资标准核定您家收入应为X元」——那属于无法定依据的收入核定，
    ///    会连带动摇拒保决定本身（详见 WageStandardConstants 类注释）。
    /// ③ 【标准读配置，缺失显式失败】低保标准沿用 H4 惯例（缺 632/832 时抛 CONFIG_NOT_FOUND）；
    ///    工资标准属补充性内容，缺失时仅省略该段并记 Warn，不让文书生成整体中断——
    ///    两者有意区别对待。
    /// ④ 【救济告知不写入】模板《社会救助调整（终止）告知书》已含「如有异议，可自收到本
    ///    告知书之日起15日内向我乡镇（街道）提出复查申请或60日内向__申请行政复议或行政
    ///    诉讼」固定文本，此处再写会重复。
    /// ⑤ 【刚性支出 >0 才提】0 支出并非本类拒保理由。
    /// </summary>
    private async Task<string> BuildLaborIneligibleReasonAsync(ApplicationEntity app, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var familySize = app.FamilySize;
        var totalIncome = app.TotalFamilyIncome;
        var perCapitaIncome = app.PerCapitaIncome;
        var rigidExpenditure = app.RigidExpenditure;
        var isRural = ClassificationConstants.HukouType.IsHukouRural(app.HukouType);

        // ── 第一段：客观核算 + 显式澄清「收入未超标」──
        sb.Append($"经核算，您家庭共同生活成员{familySize}口人，家庭月总收入{totalIncome:N2}元，人均月收入{perCapitaIncome:N2}元。");

        var stdType = isRural ? "RuralSubsistenceStandard" : "UrbanSubsistenceStandard";
        var stdHukou = isRural ? "Rural" : "Urban";
        var stdResult = await _standardConfigService.GetStandardValueAsync(stdType, stdHukou, ct: ct);
        if (!stdResult.IsSuccess || stdResult.Value <= 0)
        {
            _logger.Error($"有劳动力拒保告知书：最低生活保障标准配置缺失或无效（{stdType}/{stdHukou}），禁止使用硬编码回退值");
            return $"最低生活保障标准配置缺失或无效（{stdType}/{stdHukou}），请在「数据中心-标准配置管理」中维护有效标准后重新生成告知书。";
        }
        var standard = stdResult.Value;
        var threshold = standard * ClassificationConstants.LowIncomeMultiplier;

        sb.Append($"本市{(isRural ? "农村" : "城市")}最低生活保障标准为{standard:N0}元/月，最低生活保障边缘家庭标准上限为{threshold:N0}元/月（{standard:N0}×{ClassificationConstants.LowIncomeMultiplier}）。");
        sb.Append(perCapitaIncome >= threshold
            ? $"经核对，您家庭人均月收入{perCapitaIncome:N2}元已超过最低生活保障边缘家庭标准上限{threshold:N2}元。"
            : $"经核对，您家庭人均月收入处于上述标准区间内，并未超过最低生活保障边缘家庭标准上限。");

        // ── 第二段：真实拒保理由归位到成员状况 ──
        sb.Append("本次不予认定的原因不在收入水平，而在家庭成员状况：经核查，您家庭共同生活成员中存在劳动年龄内具有劳动能力的人员，且家庭成员中无重病、重残人员。");
        sb.Append($"按照《牡丹江市低收入人口认定实施细则》（牡民规〔2024〕2号）关于{(isRural ? "农村" : "城市")}最低生活保障边缘家庭认定条件的相关规定，家庭虽处于边缘收入区间，但有劳动能力成员且无重病、重残情形的，不予认定为最低生活保障边缘家庭。");

        // 刚性支出 >0 才提（0 支出并非本类拒保理由）
        if (rigidExpenditure > 0)
        {
            // 同 H4：占比基数=家庭总收入（RigidExpenditureRule 单点，与判定同口径）
            var grossAnnual = _incomeCalculationService.CalculateGrossAnnualFamilyIncome(
                app.WorkIncomeTotal, app.BusinessIncomeTotal, app.PropertyIncomeTotal,
                app.TransferIncomeTotal, app.OtherIncomeTotal,
                app.AlimonyIncome, app.LandIncomeTotal, app.SubsidyTotal);
            var ev = RigidExpenditureRule.Evaluate(grossAnnual, app.TotalAnnualIncome, rigidExpenditure, familySize, standard);
            var perCapitaRigid = rigidExpenditure / familySize;
            sb.Append($"另经核算，您家庭刚性支出{rigidExpenditure:N2}元/月（人均{perCapitaRigid:N2}元/月，占家庭总收入{ev.Ratio:P0}），亦不满足刚性支出困难家庭的认定条件。");
        }

        // ── 第三段：最低工资标准（仅事实参照 + 就业引导）──
        // 配置缺失时省略本段并记 Warn：工资标准属补充性内容，不让文书生成整体中断。
        var levelType = WageStandardConstants.ResolveLevelType(app.District);
        var wageResult = await _standardConfigService.GetStandardValueAsync(levelType, ct: ct);
        if (wageResult.IsSuccess && wageResult.Value > 0)
        {
            var scopeText = string.IsNullOrWhiteSpace(app.District) ? "本市" : app.District.Trim();
            sb.Append($"另按照{WageStandardConstants.PolicyDocument}，{scopeText}执行月最低工资标准{wageResult.Value:N0}元（{WageStandardConstants.PolicyDocument}第{LevelOrdinal(levelType)}档，{WageStandardConstants.EffectiveDate}起执行）。");
            sb.Append("具有劳动能力的家庭成员具备通过就业取得相应劳动报酬的能力。建议配合人力资源社会保障部门的就业介绍，通过就业改善家庭生活状况。");
        }
        else
        {
            // 缺失/无效：省略该段，记 Warn 便于运维补配（区别于低保标准的显式失败）
            _logger.Warn($"有劳动力拒保告知书：最低工资标准配置缺失或无效（{levelType}），已省略工资标准段落。District={app.District}");
        }

        return sb.ToString();
    }

    /// <summary>档位序数（一/二/三），用于文书中「第X档」的中文表述</summary>
    private static string LevelOrdinal(string levelType) => levelType switch
    {
        WageStandardConstants.Level1Type => "一",
        WageStandardConstants.Level2Type => "二",
        _ => "三"
    };
    /// <summary>兼容桌面端 params (string, object)[] 日志上下文（共享源跨两端编译）。</summary>
    private void LogBusiness(string operation, params object[] context)
    {
        var pairs = new List<(string Key, object Value)>();
        foreach (var item in context)
        {
            if (item is null) continue;
            var type = item.GetType();
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTuple<,>))
            {
                var key = type.GetField("Item1")?.GetValue(item)?.ToString() ?? "Context";
                var value = type.GetField("Item2")?.GetValue(item) ?? string.Empty;
                pairs.Add((key, value));
            }
        }
        _logger.LogBusiness(operation, pairs.ToArray());
    }
    public sealed record OrganizationInfoDto(string District, string Town, string DistrictCivilBureau, string DistrictCivilBureauPhone, string OperatorUnitName, string OperatorUnitPhone);
}

/// <summary>一事一议申报字段（两端接口不同，由各端 Provider 适配）。</summary>
public sealed record ArchiveSpecialApprovalFields(
    string BasicSituation,
    string SpecialMatters,
    string AuditResult,
    string ReportUnit);

/// <summary>
/// 一事一议字段提供者：桌面端实现 ISpecialApprovalFormService，Web 端实现 ISpecialApprovalService。
/// 共享 Builder 不直接依赖任一端的接口。
/// </summary>
public interface IArchiveSpecialApprovalFieldsProvider
{
    Task<ArchiveSpecialApprovalFields?> GetByApplicationIdAsync(long applicationId, CancellationToken ct = default);
}

/// <summary>档案字段装配结果。</summary>
public sealed record ArchiveFieldBuildResult(
    Dictionary<string, string> Fields,
    List<Dictionary<string, string>> TableRows,
    List<Dictionary<string, string>> SupporterTableData,
    List<Dictionary<string, string>> NearRelativePairs,
    string DocClassification,
    string ApplicantName,
    string ApplicantIdCard)
{
    public static ArchiveFieldBuildResult Failed() => new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new List<Dictionary<string, string>>(),
        new List<Dictionary<string, string>>(),
        new List<Dictionary<string, string>>(),
        string.Empty,
        string.Empty,
        string.Empty);
}
