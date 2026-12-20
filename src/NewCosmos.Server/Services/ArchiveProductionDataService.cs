using System.Globalization;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Enums;
using NewCosmos.Models.Results;
using NewCosmos.Server.Contracts;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.ChangeManagement;
using NewCosmos.Services.Domain.ElderlyBenefits;
using NewCosmos.Services.Domain.NearRelative;
using NewCosmos.Services.Domain.Recovery;
using NewCosmos.Services.Domain.SocialAssistance;
using NewCosmos.Services.Domain.TempRelief;
using NewCosmos.Services.Domain.UserManagement;
using NewCosmos.Services.Utilities;

namespace NewCosmos.Server.Services;

/// <summary>
/// 档案制作中心 + 档案输出（Server 端）。
/// <para>
/// 职责：
/// ① 档案制作页只读数据装配（FamilyApplication / AssetVerification / TempRelief / Recovery）；
/// ② 按业务分类列出可输出模板（分类解析唯一走 <see cref="ArchiveCategoryResolver"/>）；
/// ③ 生成 TemplateBatch 打印任务（字段装配复用各业务既有 Builder/DataService）；
/// ④ 完成归档（各业务域幂等 CompleteArchive）。
/// </para>
/// <para>
/// 本服务不重算收入/分类/保障金公式，不生成 PDF，只做“取数 → 装配 → 入队”。
/// 模板适用性分两层，均在此接线（2026-11-28 补齐，原为 TODO）：
///   ① 变动文书事实门 <see cref="IChangeDocumentApplicabilityService"/>——按档案事实判定
///      告知书/增减员表/渐退审批/定期复核等变动文书出不出；
///   ② 字段事实门 <see cref="TemplateApplicability"/>——按打印字段快照判定
///      无土地证明/村级土地说明/一事一议三表/近亲属两表出不出。
/// 两层任一查询失败即**降级放行**（宁多打不漏打，DB 抖动不得误杀适用文书）。
/// </para>
/// </summary>
public sealed partial class ArchiveProductionDataService(
    ApplicationFormService forms,
    IApplicationService applications,
    IUserService users,
    ArchivePrintDataService archivePrintData,
    AssetCheckPrintDataService assetChecks,
    ITempReliefService tempRelief,
    IRecoveryService recovery,
    RecoveryPrintDataService recoveryPrintData,
    IElderlyApplicationService elderly,
    INearRelativeService nearRelative,
    IBusinessTimelineService timeline,
    IHouseholdSurveyService householdSurveys,
    IChangeService changes,
    IChangeDocumentApplicabilityService changeDocs,
    ILoggerService logger,
    ArchivePrintQueueService queue,
    PrinterBindingService printers,
    IDatabaseService database)
{
    private static readonly string[] OutputModes = ["preview", "print", "save"];

    // ───────────────────────────── 1. 档案制作数据 ─────────────────────────────

    public async Task<Result<ArchiveProductionResponse>> GetProductionAsync(
        string businessType,
        long businessId,
        int userId,
        CancellationToken ct = default,
        string? businessTitle = null)
    {
        if (businessId <= 0)
        {
            return Result.Failure<ArchiveProductionResponse>(
                ErrorCodes.VALIDATION_FAILED, "businessId 必须为正整数");
        }

        return NormalizeBusinessType(businessType) switch
        {
            PrintBusinessTypes.FamilyApplication => await BuildFamilyProductionAsync(businessId, userId, ct),
            // 停旧建新后的复核归档（经济复核 / 成员变更 / 户主变更）：档案数据与 FamilyApplication
            // **完全同源**（桌面 InitializeFromApplicationReviewAsync 也是同一套 LoadApplicationDataAsync），
            // 差别只在 businessType —— 模板分类走 GetRecordCategories("EconomicReview", …)
            // → [分类代码, 经济复核] + 变动分类集，打印权限走 PrintPermissionMap["EconomicReview"]
            // = PRINT_ECONOMICREVIEW。对齐桌面 L252-255。
            PrintBusinessTypes.EconomicReview =>
                await BuildFamilyProductionAsync(
                    businessId, userId, ct, PrintBusinessTypes.EconomicReview, businessTitle),
            PrintBusinessTypes.AssetVerification => await BuildAssetProductionAsync(businessId, ct),
            PrintBusinessTypes.TempRelief => await BuildTempReliefProductionAsync(businessId, ct),
            PrintBusinessTypes.Recovery => await BuildRecoveryProductionAsync(businessId, ct),
            PrintBusinessTypes.NearRelative => await BuildNearRelativeProductionAsync(businessId, ct),
            _ => Result.Failure<ArchiveProductionResponse>(
                ErrorCodes.VALIDATION_FAILED, $"不支持的业务类型: {businessType}")
        };
    }

    private async Task<Result<ArchiveProductionResponse>> BuildNearRelativeProductionAsync(
        long staffId,
        CancellationToken ct)
    {
        var entryResult = await nearRelative.GetByIdAsync(staffId, ct);
        if (entryResult.IsFailure || entryResult.Value is null)
        {
            return Result.Failure<ArchiveProductionResponse>(
                entryResult.ErrorCode ?? ErrorCodes.RECORD_NOT_FOUND,
                entryResult.Message ?? "近亲属备案不存在");
        }

        var entry = entryResult.Value;
        var staff = entry.Staff;
        var summary = new List<ArchiveProductionSummaryItem>
        {
            new("业务类型", "近亲属备案"),
            new("备案人员", staff.StaffName ?? string.Empty),
            new("身份证号", staff.StaffIdCard ?? string.Empty),
            new("工作单位", staff.WorkUnit ?? string.Empty),
            new("职务职级", staff.Position ?? string.Empty),
            new("备案近亲属", $"{entry.Links.Count} 人")
        };
        var groups = new List<ArchiveProductionSidebarGroup>
        {
            CreateGroup("备案人员信息",
                ("姓名", staff.StaffName ?? string.Empty),
                ("身份证号", staff.StaffIdCard ?? string.Empty),
                ("联系电话", staff.StaffPhone ?? string.Empty),
                ("工作单位", staff.WorkUnit ?? string.Empty),
                ("职务职级", staff.Position ?? string.Empty),
                ("乡镇（街道）", staff.Town ?? string.Empty)),
            CreateGroup("备案近亲属",
                entry.Links.Select((link, index) => (
                    Label: $"近亲属 {index + 1}",
                    Value: (string?)$"{link.Name}（{link.Relation}，{link.IdCard}）")).ToArray())
        };

        return Result.Success(new ArchiveProductionResponse(
            PrintBusinessTypes.NearRelative,
            staffId,
            "近亲属备案",
            string.Empty,
            summary,
            groups,
            string.Empty,
            string.Empty,
            staff.StaffIdCard ?? string.Empty));
    }

    private async Task<Result<BusinessOutputContext>> BuildNearRelativeOutputContextAsync(
        long staffId,
        CancellationToken ct)
    {
        var entryResult = await nearRelative.GetByIdAsync(staffId, ct);
        if (entryResult.IsFailure || entryResult.Value is null)
        {
            return Result.Failure<BusinessOutputContext>(
                entryResult.ErrorCode ?? ErrorCodes.RECORD_NOT_FOUND,
                entryResult.Message ?? "近亲属备案不存在");
        }

        var entry = entryResult.Value;
        var pairs = NearRelativePrintDataBuilder.FlattenPairs([entry]);
        if (pairs.Count == 0)
        {
            return Result.Failure<BusinessOutputContext>(
                ErrorCodes.VALIDATION_FAILED, "该备案没有近亲属，无法输出归档");
        }

        var auditTime = timeline
            .GetTimelineForDate(DateTime.Today, TimelineType.BusinessProcess)
            .AuditDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var tableRows = pairs
            .Select(pair => NearRelativePrintDataBuilder.BuildArchivePairFields(pair, auditTime))
            .ToList();
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [FieldKeys.NEAR_RELATIVE_HAS_DATA] = "1",
            [FieldKeys.APPLICANT_NAME] = entry.Staff.StaffName ?? string.Empty,
            [FieldKeys.APPLICANT_ID_CARD] = entry.Staff.StaffIdCard ?? string.Empty,
        };

        return Result.Success(new BusinessOutputContext(
            fields,
            tableRows,
            entry.Staff.StaffName ?? string.Empty,
            entry.Staff.StaffIdCard ?? string.Empty,
            string.Empty,
            PrintBusinessTypes.NearRelative));
    }

    private async Task<Result<ArchiveProductionResponse>> BuildFamilyProductionAsync(
        long applicationId,
        int userId,
        CancellationToken ct,
        string? businessType = null,
        string? businessTitle = null)
    {
        // GetFormAsync 先过数据范围（越权/不存在统一 404），再读主表做摘要。
        var formResult = await forms.GetFormAsync(applicationId, userId, ct);
        if (formResult.IsFailure || formResult.Value is null)
        {
            return Result.Failure<ArchiveProductionResponse>(
                formResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                formResult.Message ?? "加载申请表单失败");
        }

        var appResult = await applications.GetByIdAsync(applicationId, ct);
        if (appResult.IsFailure || appResult.Value is null)
        {
            return Result.Failure<ArchiveProductionResponse>(
                appResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                appResult.Message ?? "申请不存在");
        }

        var form = formResult.Value;
        var app = appResult.Value;
        var classification = app.ClassificationResult ?? string.Empty;

        var summary = new List<ArchiveProductionSummaryItem>
        {
            new("业务类型", businessTitle ?? "社会救助申请"),
            new("申请人", app.ApplicantName ?? string.Empty),
            new("身份证", app.ApplicantIdCard ?? string.Empty),
            new("家庭人口", app.FamilySize.ToString(CultureInfo.InvariantCulture)),
            new("分类", DisplayClassification(classification))
        };

        var basic = form.Basic;
        var economy = form.Economy;
        var familyAddress = AddressResolver.BuildAddressFromText(
            app.District, app.Town, app.Community, app.Address);
        var hukouAddress = FirstNonEmpty(
            app.HukouAddress,
            JoinParts(
                basic?.HukouProvince, basic?.HukouCity, basic?.HukouDistrict,
                basic?.HukouTown, basic?.HukouVillage, basic?.HukouDetailAddress));

        var groups = new List<ArchiveProductionSidebarGroup>
        {
            CreateGroup("基本信息",
                ("申请人姓名", FirstNonEmpty(basic?.ApplicantName, app.ApplicantName)),
                ("身份证号", FirstNonEmpty(basic?.ApplicantIdCard, app.ApplicantIdCard)),
                ("联系电话", FirstNonEmpty(basic?.Phone, app.ApplicantPhone)),
                ("申请原因", DictValueMapper.ToFormApplicationReason(
                    FirstNonEmpty(basic?.ApplicationReason, app.ApplicationReason))),
                ("户籍类型", DictValueMapper.ToFormHukouType(
                    FirstNonEmpty(basic?.HukouType, app.HukouType))),
                ("性别", DictValueMapper.ToFormGender(FirstNonEmpty(basic?.Gender, app.Gender))),
                ("民族", DictValueMapper.ToFormEthnicity(FirstNonEmpty(basic?.Ethnicity, app.Ethnicity))),
                ("婚姻状况", DictValueMapper.ToFormMaritalStatus(
                    FirstNonEmpty(basic?.MaritalStatus, app.MaritalStatus))),
                ("文化程度", DictValueMapper.ToFormEducationLevel(
                    FirstNonEmpty(basic?.EducationLevel, app.EducationLevel))),
                ("申请状态", FirstNonEmpty(form.StatusText, app.Status))),

            CreateGroup("地址信息",
                ("家庭地址", familyAddress),
                ("社区", app.Community),
                ("乡镇", app.Town),
                ("区县", app.District),
                ("户籍地址", hukouAddress)),

            CreateGroup("经济信息",
                ("家庭人数", app.FamilySize.ToString(CultureInfo.InvariantCulture)),
                ("家庭总收入", FormatAmount(economy?.TotalAnnualIncome ?? app.TotalAnnualIncome)),
                ("人均收入", FormatAmount(economy?.PerCapitaAnnualIncome ?? app.PerCapitaAnnualIncome)),
                ("务工收入", FormatAmount(economy?.WorkIncome ?? app.WorkIncomeTotal)),
                ("经营收入", FormatAmount(economy?.BusinessIncome ?? app.BusinessIncomeTotal)),
                ("财产性收入", FormatAmount(economy?.PropertyIncome ?? app.PropertyIncomeTotal)),
                ("转移性收入", FormatAmount(economy?.TransferIncome ?? app.TransferIncomeTotal)),
                ("农业补贴", FormatAmount(economy?.SubsidyTotal ?? app.SubsidyTotal)),
                ("刚性支出", FormatAmount(economy?.RigidExpenditure ?? app.RigidExpenditure)),
                ("赡养费收入", FormatAmount(economy?.AlimonyIncome ?? app.AlimonyIncome))),

            CreateGroup("经办人信息",
                ("经办人", app.UpdatedBy),
                ("区县", app.District),
                ("乡镇", app.Town))
        };

        // 分类结果组：仅主表已有分类结果时展示（与旧版一致）。
        if (!string.IsNullOrWhiteSpace(classification))
        {
            groups.Insert(3, CreateGroup("分类结果",
                ("分类结果", DisplayClassification(classification)),
                ("补贴类型", app.ClassifiedSubsidyType),
                ("补贴金额", FormatAmount(app.ClassifiedSubsidyAmount)),
                ("保障金总额", FormatAmount(app.TotalGuaranteeAmount))));
        }

        return Result.Success(new ArchiveProductionResponse(
            businessType ?? PrintBusinessTypes.FamilyApplication,
            applicationId,
            businessTitle ?? "社会救助申请",
            FirstNonEmpty(form.StatusText, app.Status),
            summary,
            groups,
            classification,
            string.Empty,
            app.ApplicantIdCard ?? string.Empty));
    }

    private async Task<Result<ArchiveProductionResponse>> BuildAssetProductionAsync(
        long checkId,
        CancellationToken ct)
    {
        var payloadResult = await assetChecks.BuildAsync(checkId, ct);
        if (payloadResult.IsFailure || payloadResult.Value is null)
        {
            return Result.Failure<ArchiveProductionResponse>(
                payloadResult.ErrorCode ?? ErrorCodes.RECORD_NOT_FOUND,
                payloadResult.Message ?? "核对记录不存在");
        }

        var payload = payloadResult.Value;
        var fields = payload.Fields;
        var statusResult = await database.ExecuteScalarAsync<string?>(
            "SELECT status FROM nc_biz_asset_checks WHERE id = $1 AND deleted_at IS NULL",
            ct,
            checkId);
        var status = statusResult.IsSuccess ? statusResult.Value : null;
        var statusText = string.IsNullOrWhiteSpace(status)
            ? string.Empty
            : AssetCheckStatusConstants.GetDescription(status);

        var summary = new List<ArchiveProductionSummaryItem>
        {
            new("业务类型", "家庭经济状况核对"),
            new("申请人", GetField(fields, FieldKeys.APPLICANT_NAME)),
            new("身份证", GetField(fields, FieldKeys.APPLICANT_ID_CARD)),
            new("核查状态", statusText)
        };

        var groups = new List<ArchiveProductionSidebarGroup>
        {
            CreateGroup("基本信息",
                ("申请人姓名", GetField(fields, FieldKeys.APPLICANT_NAME)),
                ("身份证号", GetField(fields, FieldKeys.APPLICANT_ID_CARD)),
                ("证件类型", GetField(fields, FieldKeys.APPLICANT_ID_TYPE)),
                ("联系电话", GetField(fields, FieldKeys.CONTACT_PHONE)),
                ("申请原因", GetField(fields, FieldKeys.APPLICATION_REASON)),
                ("申请日期", GetField(fields, FieldKeys.APPLICATION_DATE)),
                ("核查状态", statusText)),

            CreateGroup("地址信息",
                ("家庭地址", GetField(fields, FieldKeys.FAMILY_ADDRESS)),
                ("详细地址", GetField(fields, FieldKeys.FAMILY_DETAIL_ADDRESS)),
                ("社区", GetField(fields, FieldKeys.COMMUNITY)),
                ("区县", GetField(fields, FieldKeys.DISTRICT)),
                ("乡镇", GetField(fields, FieldKeys.TOWN))),

            CreateGroup("经办人信息",
                ("经办人", GetField(fields, FieldKeys.OPERATOR_NAME)),
                ("经办单位", GetField(fields, FieldKeys.OPERATOR_UNIT)),
                ("经办单位电话", GetField(fields, FieldKeys.OPERATOR_UNIT_PHONE)),
                ("民政助理", GetField(fields, FieldKeys.CIVIL_ASSISTANT_NAME)),
                ("区县民政局", GetField(fields, FieldKeys.DISTRICT_CIVIL_BUREAU)),
                ("区县民政局电话", GetField(fields, FieldKeys.DISTRICT_CIVIL_BUREAU_PHONE)))
        };

        // 代理人组：仅确实存在代理关系时展示。
        if (string.Equals(GetField(fields, FieldKeys.IS_AGENT), "是", StringComparison.Ordinal))
        {
            groups.Insert(2, CreateGroup("代理人信息",
                ("是否委托代理", GetField(fields, FieldKeys.IS_AGENT)),
                ("代理人姓名", GetField(fields, FieldKeys.AGENT_NAME)),
                ("代理人身份证", GetField(fields, FieldKeys.AGENT_ID_CARD)),
                ("代理人证件类型", FirstNonEmpty(
                    GetField(fields, FieldKeys.AGENT_CERT_TYPE),
                    GetField(fields, FieldKeys.AGENT_ID_TYPE))),
                ("代理关系", GetField(fields, FieldKeys.AGENT_RELATION))));
        }

        // 其他字段（人数/日期/编号等）按语义无法归入上面的组，统一放入“其他信息”，不丢字段。
        var knownKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            FieldKeys.APPLICANT_NAME, FieldKeys.APPLICANT_ID_CARD, FieldKeys.APPLICANT_ID_TYPE,
            FieldKeys.CONTACT_PHONE, FieldKeys.APPLICATION_REASON, FieldKeys.APPLICATION_DATE,
            FieldKeys.FAMILY_ADDRESS, FieldKeys.FAMILY_DETAIL_ADDRESS, FieldKeys.COMMUNITY,
            FieldKeys.DISTRICT, FieldKeys.TOWN, FieldKeys.OPERATOR_NAME, FieldKeys.OPERATOR_UNIT,
            FieldKeys.OPERATOR_UNIT_PHONE, FieldKeys.CIVIL_ASSISTANT_NAME,
            FieldKeys.DISTRICT_CIVIL_BUREAU, FieldKeys.DISTRICT_CIVIL_BUREAU_PHONE,
            FieldKeys.IS_AGENT, FieldKeys.AGENT_NAME, FieldKeys.AGENT_ID_CARD,
            FieldKeys.AGENT_CERT_TYPE, FieldKeys.AGENT_ID_TYPE, FieldKeys.AGENT_RELATION
        };
        var otherFields = fields
            .Where(pair => !knownKeys.Contains(pair.Key))
            .Select(pair => (Label: pair.Key, Value: (string?)pair.Value))
            .ToArray();
        if (otherFields.Length > 0)
        {
            groups.Add(CreateGroup("其他信息", otherFields));
        }

        return Result.Success(new ArchiveProductionResponse(
            PrintBusinessTypes.AssetVerification,
            checkId,
            "家庭经济状况核对",
            statusText,
            summary,
            groups,
            ClassificationConstants.AssetVerification,
            string.Empty,
            GetField(fields, FieldKeys.APPLICANT_ID_CARD)));
    }

    private async Task<Result<ArchiveProductionResponse>> BuildTempReliefProductionAsync(
        long applicationId,
        CancellationToken ct)
    {
        var appResult = await tempRelief.GetByIdAsync(applicationId, ct);
        if (appResult.IsFailure || appResult.Value is null)
        {
            return Result.Failure<ArchiveProductionResponse>(
                appResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                appResult.Message ?? "临时救助申请不存在");
        }

        var app = appResult.Value;
        var statusText = TempReliefConstants.GetStatusName(app.Status);
        var categoryText = TempReliefConstants.GetCategoryDisplayName(
            app.ReliefType, app.PopulationStatus, app.PaymentChannel);

        var summary = new List<ArchiveProductionSummaryItem>
        {
            new("业务类型", "临时救助"),
            new("申请人", app.ApplicantName ?? string.Empty),
            new("身份证", app.ApplicantIdCard ?? string.Empty),
            new("家庭人口", app.FamilySize?.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            new("分类", categoryText)
        };

        var groups = new List<ArchiveProductionSidebarGroup>
        {
            CreateGroup("基本信息",
                ("申请编号", app.ApplicationNo),
                ("申请人姓名", app.ApplicantName),
                ("身份证号", app.ApplicantIdCard),
                ("性别", app.Gender),
                ("年龄", app.Age?.ToString(CultureInfo.InvariantCulture)),
                ("联系电话", app.Phone),
                ("救助类型", TempReliefConstants.GetReliefTypeName(app.ReliefType)),
                ("人员状态", TempReliefConstants.GetPopulationStatusName(app.PopulationStatus)),
                ("支付渠道", TempReliefConstants.GetPaymentChannelName(
                    TempReliefConstants.ResolvePaymentChannel(app.ReliefType, app.PaymentChannel))),
                ("申请状态", statusText)),

            CreateGroup("地址信息",
                ("家庭地址", app.FamilyAddress),
                ("户籍地址", app.HukouAddress),
                ("乡镇", app.Town),
                ("村", app.Village)),

            CreateGroup("救助信息",
                ("家庭人口", app.FamilySize?.ToString(CultureInfo.InvariantCulture)),
                ("家庭类别", app.FamilyCategory),
                ("政策享受", app.PolicyEnjoyed),
                ("困难类型", app.DifficultyType),
                ("困难原因", app.DifficultyReason),
                ("确认金额", FormatAmount(app.ConfirmAmount)),
                ("公示开始", FormatDate(app.PublicizeStartDate)),
                ("公示结束", FormatDate(app.PublicizeEndDate)),
                ("上报单位", app.ReportUnit),
                ("上报时间", FormatDate(app.ReportTime))),

            CreateGroup("经办人信息",
                ("受理人", app.AcceptancePerson),
                ("上报单位", app.ReportUnit))
        };

        return Result.Success(new ArchiveProductionResponse(
            PrintBusinessTypes.TempRelief,
            applicationId,
            "临时救助",
            statusText,
            summary,
            groups,
            app.ReliefType,
            string.Empty,
            app.ApplicantIdCard ?? string.Empty));
    }

    private async Task<Result<ArchiveProductionResponse>> BuildRecoveryProductionAsync(
        long recordId,
        CancellationToken ct)
    {
        var recordResult = await recovery.GetRecoveryRecordByIdAsync(recordId, ct);
        if (recordResult.IsFailure || recordResult.Value is null)
        {
            return Result.Failure<ArchiveProductionResponse>(
                recordResult.ErrorCode ?? ErrorCodes.RECORD_NOT_FOUND,
                recordResult.Message ?? "追缴记录不存在");
        }

        var record = recordResult.Value;
        var statusText = record.StatusDisplay;

        var summary = new List<ArchiveProductionSummaryItem>
        {
            new("业务类型", "后补追缴"),
            new("追缴人员", record.PersonName ?? string.Empty),
            new("身份证", record.IdCard ?? string.Empty),
            new("应追缴金额", FormatAmount(record.RecoveryAmount)),
            new("状态", statusText)
        };

        var groups = new List<ArchiveProductionSidebarGroup>
        {
            CreateGroup("追缴人员",
                ("姓名", record.PersonName),
                ("身份证", record.IdCard),
                ("来源类型", RecoveryConstants.GetSourceTypeDisplayName(record.SourceType ?? string.Empty)),
                ("追缴理由", record.RecoveryReason)),

            CreateGroup("追缴信息",
                ("应追缴金额", FormatAmount(record.RecoveryAmount)),
                ("已追缴金额", FormatAmount(record.RecoveredAmount)),
                ("追缴月数", record.RecoveryMonths.ToString(CultureInfo.InvariantCulture)),
                ("起始月", record.StartMonth),
                ("终止月", record.EndMonth),
                ("金额来源", RecoveryConstants.GetAmountSourceDisplayName(record.AmountSource)),
                ("金额说明", record.AmountNote)),

            CreateGroup("状态信息",
                ("状态", statusText),
                ("录入模式", string.Equals(record.InputMode, RecoveryConstants.INPUT_MODE_MANUAL, StringComparison.Ordinal)
                    ? "手工录入"
                    : "搜索录入"),
                ("创建人", record.CreatedBy),
                ("创建时间", FormatDateTime(record.CreatedAt)))
        };

        return Result.Success(new ArchiveProductionResponse(
            PrintBusinessTypes.Recovery,
            recordId,
            "后补追缴",
            statusText,
            summary,
            groups,
            RecoveryPrintDataService.Category,
            string.Empty,
            record.IdCard ?? string.Empty));
    }

    // ───────────────────────────── 2. 输出模板 ─────────────────────────────

    public async Task<Result<List<ArchiveOutputTemplateResponse>>> GetOutputTemplatesAsync(
        string businessType,
        long? businessId,
        string? classification,
        string? operationOverride,
        UserDto user,
        CancellationToken ct = default)
    {
        var rowsResult = await GetApplicableTemplateRowsAsync(
            businessType, businessId, classification, operationOverride, user, ct);
        if (rowsResult.IsFailure)
        {
            return Result.Failure<List<ArchiveOutputTemplateResponse>>(
                rowsResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                rowsResult.Message ?? "加载模板失败");
        }

        var rows = rowsResult.Value ?? [];

        // 模板默认份数：与桌面 BaseCopies 同口径（config_json 的
        // copiesByClassification[分类] → copies → 1）。查不到/解析失败降级 1 份，不阻断清单。
        var effectiveClassification = classification;
        if (string.IsNullOrWhiteSpace(effectiveClassification) && businessId is > 0)
        {
            effectiveClassification = await TryResolveClassificationAsync(
                NormalizeBusinessType(businessType), businessId.Value, ct);
        }
        var copiesByTemplateId = await LoadTemplateDefaultCopiesAsync(
            rows.Select(template => template.Id).ToArray(), effectiveClassification, ct);

        var templates = rows
            .Select(template => new ArchiveOutputTemplateResponse(
                template.Id,
                template.Name,
                NormalizeFileType(template.FileType),
                template.DocType ?? string.Empty,
                template.SortOrder,
                copiesByTemplateId.GetValueOrDefault(template.Id, 1),
                // 清单里只剩适用模板，全选即「按分类与流程该打的都打」。
                DefaultSelected: true))
            .ToList();

        return Result.Success(templates);
    }

    /// <summary>
    /// 批量读取模板默认份数（config_json 的 copiesByClassification → copies → 1）。
    /// 解析失败/查不到一律按 1 份降级，不影响模板清单加载。
    /// </summary>
    private async Task<Dictionary<long, int>> LoadTemplateDefaultCopiesAsync(
        long[] templateIds,
        string? classification,
        CancellationToken ct)
    {
        var copies = new Dictionary<long, int>();
        if (templateIds.Length == 0) return copies;

        var configsResult = await database.QueryAsync<PrintTemplateMetaRow>(
            "SELECT id, config_json FROM nc_biz_templates WHERE id = ANY($1::bigint[])",
            ct,
            templateIds);
        if (configsResult.IsFailure)
        {
            logger.Warn($"读取模板默认份数失败，按 1 份降级: {configsResult.Message}");
            return copies;
        }

        foreach (var row in configsResult.Value ?? [])
        {
            copies[row.Id] = ReadDirectoryTemplateConfig(row.ConfigJson, classification).Copies;
        }

        return copies;
    }

    /// <summary>
    /// 按记录取“真正适用”的模板行（分类命中 + 变动事实门 + 字段事实门 + 封面/目录排序）。
    /// 供档案输出与单条补打共用；批量模板库仍走域并集查询，不复用本方法。
    /// </summary>
    public async Task<Result<List<PrintTemplateMetaRow>>> GetApplicableTemplateRowsAsync(
        string businessType,
        long? businessId,
        string? classification,
        string? operationOverride,
        int userId,
        CancellationToken ct = default)
    {
        var userResult = await users.GetByIdAsync(userId, ct);
        if (userResult.IsFailure || userResult.Value is null)
        {
            return Result.Failure<List<PrintTemplateMetaRow>>(
                userResult.ErrorCode ?? ErrorCodes.USER_NOT_FOUND,
                userResult.Message ?? "当前登录用户不存在");
        }

        var user = userResult.Value;
        return await GetApplicableTemplateRowsAsync(
            businessType,
            businessId,
            classification,
            operationOverride,
            new UserDto(
                user.Id,
                user.Username,
                user.FullName,
                user.Phone,
                user.OrganizationId,
                user.OrganizationName),
            ct);
    }

    /// <summary>
    /// 按记录取“真正适用”的模板行（已解析用户版本）。
    /// </summary>
    public async Task<Result<List<PrintTemplateMetaRow>>> GetApplicableTemplateRowsAsync(
        string businessType,
        long? businessId,
        string? classification,
        string? operationOverride,
        UserDto user,
        CancellationToken ct = default)
        => await GetApplicableTemplateRowsCoreAsync(
            businessType, businessId, classification, operationOverride, user, ct);

    /// <summary>
    /// 补打中心统一适用模板清单：一次取「整档材料 + 变动文书 + 状态专项」三组并集，
    /// 去重后过变动事实门 + 字段事实门，再按模板分类归组并计算默认勾选。
    /// <para>
    /// 取代原 documentOperationOnly 特殊路径：停保特困的《特困供养人员取消备案表》等状态专项文书
    /// 与变动文书同列返回，不再依赖用户切换“输出分类”才能看到。
    /// </para>
    /// </summary>
    public async Task<Result<List<ApplicableTemplateRow>>> GetUnifiedTemplateCatalogAsync(
        string businessType,
        long applicationId,
        string? classification,
        string profile,
        int userId,
        CancellationToken ct = default)
    {
        if (applicationId <= 0)
        {
            return Result.Failure<List<ApplicableTemplateRow>>(
                ErrorCodes.VALIDATION_FAILED, "applicationId 必须为正整数");
        }

        var userResult = await users.GetByIdAsync(userId, ct);
        if (userResult.IsFailure || userResult.Value is null)
        {
            return Result.Failure<List<ApplicableTemplateRow>>(
                userResult.ErrorCode ?? ErrorCodes.USER_NOT_FOUND,
                userResult.Message ?? "当前登录用户不存在");
        }

        var user = userResult.Value;
        return await GetUnifiedTemplateCatalogCoreAsync(
            businessType,
            applicationId,
            classification,
            profile,
            new UserDto(
                user.Id,
                user.Username,
                user.FullName,
                user.Phone,
                user.OrganizationId,
                user.OrganizationName),
            ct);
    }

    private async Task<Result<List<ApplicableTemplateRow>>> GetUnifiedTemplateCatalogCoreAsync(
        string businessType,
        long businessId,
        string? classification,
        string profile,
        UserDto user,
        CancellationToken ct)
    {
        var normalized = NormalizeBusinessType(businessType);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Result.Failure<List<ApplicableTemplateRow>>(
                ErrorCodes.VALIDATION_FAILED, "businessType 不能为空");
        }

        var resolvedClassification = classification;
        if (string.IsNullOrWhiteSpace(resolvedClassification) && businessId > 0)
        {
            resolvedClassification = await TryResolveClassificationAsync(normalized, businessId, ct);
        }

        var resolvedStatus = normalized == PrintBusinessTypes.FamilyApplication && businessId > 0
            ? await TryResolveApplicationStatusAsync(businessId, ct)
            : null;

        var groups = ArchiveTemplateCatalog.ResolveGroups(
            normalized, resolvedClassification, operationOverride: null, resolvedStatus);

        var templatesResult = normalized == PrintBusinessTypes.NearRelative
            ? await queue.ListTemplatesByDocTypeAsync(TemplateDocTypes.NearRelative, ct)
            : await queue.ListTemplatesAsync(groups.All, ct);
        if (templatesResult.IsFailure)
        {
            return Result.Failure<List<ApplicableTemplateRow>>(
                templatesResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                templatesResult.Message ?? "加载模板失败");
        }

        var applicable = await FilterApplicableTemplatesAsync(
            normalized, businessId, resolvedClassification, operationOverride: null, user,
            templatesResult.Value ?? [], ct);
        applicable = await AppendChangeNoticeIfApplicableAsync(
            normalized, businessId, resolvedClassification, applicable, ct);

        var rows = applicable
            .Select(template =>
            {
                var groupKey = ArchiveTemplateCatalog.ResolveGroup(template.Categories, groups);
                return new ApplicableTemplateRow(
                    template,
                    groupKey,
                    ArchiveTemplateCatalog.GetGroupLabel(groupKey),
                    ArchiveTemplateCatalog.GetGroupSort(profile, groupKey),
                    ArchiveTemplateCatalog.IsDefaultSelected(
                        profile, groupKey, template.Categories, groups, template.DocType));
            })
            .OrderBy(row => row.GroupSort)
            .ThenBy(row => GetDocTypeRank(row.Template.DocType))
            .ThenBy(row => row.Template.SortOrder)
            .ThenBy(row => row.Template.Name, StringComparer.Ordinal)
            .ToList();

        return Result.Success(rows);
    }

    private async Task<Result<List<PrintTemplateMetaRow>>> GetApplicableTemplateRowsCoreAsync(
        string businessType,
        long? businessId,
        string? classification,
        string? operationOverride,
        UserDto user,
        CancellationToken ct)
    {
        var normalized = NormalizeBusinessType(businessType);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Result.Failure<List<PrintTemplateMetaRow>>(
                ErrorCodes.VALIDATION_FAILED, "businessType 不能为空");
        }

        // 未显式传分类时按业务主键补一次（FamilyApplication 的停保/新增、TempRelief 的大额/小额
        // 都决定分类集，前端漏传时不至于退化成错误模板集）。
        var resolvedClassification = classification;
        if (string.IsNullOrWhiteSpace(resolvedClassification) && businessId is > 0)
        {
            resolvedClassification = await TryResolveClassificationAsync(normalized, businessId.Value, ct);
        }

        // 停保特困档案按库中当前状态补挂《特困供养人员取消备案表》唯一叶子（与 ArchiveFieldBuilder
        // 的字段装配条件同口径：Stopped 且分类为特困）；在享特困不挂，防整档误选。
        var resolvedStatus = normalized == PrintBusinessTypes.FamilyApplication && businessId is > 0
            ? await TryResolveApplicationStatusAsync(businessId.Value, ct)
            : null;

        var categories = ArchiveCategoryResolver.GetRecordCategories(
            normalized, resolvedClassification, operationOverride, resolvedStatus);

        // 分类命中集合 → 再过两层适用性（变动文书事实门 + 字段事实门）。
        // 任一层查询失败即该层降级放行，宁多打不漏打。
        var templatesResult = normalized == PrintBusinessTypes.NearRelative
            ? await queue.ListTemplatesByDocTypeAsync(TemplateDocTypes.NearRelative, ct)
            : await queue.ListTemplatesAsync(categories, ct);
        if (templatesResult.IsFailure)
        {
            return Result.Failure<List<PrintTemplateMetaRow>>(
                templatesResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                templatesResult.Message ?? "加载模板失败");
        }

        var applicable = await FilterApplicableTemplatesAsync(
            normalized, businessId, resolvedClassification, operationOverride, user,
            templatesResult.Value ?? [], ct);
        applicable = await AppendChangeNoticeIfApplicableAsync(
            normalized, businessId, resolvedClassification, applicable, ct);

        return Result.Success(SortTemplates(applicable));
    }

    /// <summary>
    /// 变动事实命中后补挂《档案_变更告知书》（模板全库按 doc_type 定位，不依赖分类命中）。
    /// 口径对齐桌面端 ArchiveOutputViewModel：仅 FamilyApplication / EconomicReview；
    /// 基础分类已带出则去重跳过；事实查询失败不追加（沿用降级语义，清单不误杀）。
    /// 典型场景：低保户主死亡整户停保，档案分类仍为 UrbanSubsistence，分类集不含变动叶子，
    /// 但 ChangeDocumentFacts.NoticeApplicable 为 true，必须补挂 241 号模板。
    /// </summary>
    private async Task<List<PrintTemplateMetaRow>> AppendChangeNoticeIfApplicableAsync(
        string businessType,
        long? businessId,
        string? classification,
        IReadOnlyCollection<PrintTemplateMetaRow> templates,
        CancellationToken ct)
    {
        var list = templates.ToList();
        if (list.Count > 0
            && list.Any(template => string.Equals(
                template.DocType, TemplateDocTypes.ChangeNotice, StringComparison.Ordinal)))
        {
            return list;
        }

        if (businessId is not > 0
            || (businessType != PrintBusinessTypes.FamilyApplication
                && businessType != PrintBusinessTypes.EconomicReview))
        {
            return list;
        }

        var factsResult = await changeDocs.GetFactsAsync(businessId.Value, classification, ct);
        if (factsResult.IsFailure)
        {
            logger.Warn($"变动文书事实查询失败，不追加变更告知书: Id={businessId}, {factsResult.Message}");
            return list;
        }

        if (!factsResult.Value.NoticeApplicable)
        {
            return list;
        }

        var noticeResult = await queue.ListTemplatesByDocTypeAsync(TemplateDocTypes.ChangeNotice, ct);
        if (noticeResult.IsFailure)
        {
            logger.Warn($"读取变更告知书模板失败，清单不追加: Id={businessId}, {noticeResult.Message}");
            return list;
        }

        var notice = noticeResult.Value?.FirstOrDefault();
        if (notice is null)
        {
            logger.Warn($"模板不存在，告知书无法追加: doc_type={TemplateDocTypes.ChangeNotice}");
            return list;
        }

        // 与桌面端追加口径一致：追加的告知书排在整档材料之后（sort_order=800），
        // 避免模板库 sort_order=0 让它跑到登记表/须知之前。
        notice.SortOrder = 800;
        list.Add(notice);
        logger.LogBusiness("告知书已追加入输出清单",
            ("ApplicationId", businessId.Value),
            ("BusinessType", businessType));
        return list;
    }

    /// <summary>
    /// ① 变动文书事实门 <see cref="IChangeDocumentApplicabilityService.IsTemplateApplicable"/>：
    /// 按档案事实判定告知书/增减员表/渐退审批/定期复核等变动文书出不出。
    /// 降级：无业务主键、非 FamilyApplication/EconomicReview、或事实查询失败 → **放行**（宁多打不漏打）。
    /// </summary>
    private async Task<List<PrintTemplateMetaRow>> FilterByChangeFactsAsync(
        string businessType,
        long? businessId,
        string? classification,
        IReadOnlyCollection<PrintTemplateMetaRow> templates,
        CancellationToken ct)
    {
        if (templates.Count == 0
            || businessId is not > 0
            || (businessType != PrintBusinessTypes.FamilyApplication
                && businessType != PrintBusinessTypes.EconomicReview))
        {
            return templates.ToList();
        }

        var factsResult = await changeDocs.GetFactsAsync(businessId.Value, classification, ct);
        if (factsResult.IsFailure)
        {
            logger.Warn($"变动文书事实查询失败，清单不做过滤: Id={businessId}, {factsResult.Message}");
            return templates.ToList();
        }

        var facts = factsResult.Value;
        return templates
            .Where(template => changeDocs.IsTemplateApplicable(template.Categories, facts))
            .ToList();
    }

    /// <summary>
    /// ② 字段事实门 <see cref="TemplateApplicability.IsApplicable"/>：
    /// 按打印字段快照判定无土地证明/村级土地说明/一事一议三表/近亲属两表出不出（纯函数）。
    /// </summary>
    private static List<PrintTemplateMetaRow> FilterByFieldFacts(
        IReadOnlyCollection<PrintTemplateMetaRow> templates,
        Dictionary<string, string>? fieldData)
        => templates
            .Where(template => TemplateApplicability.IsApplicable(template.DocType, fieldData))
            .ToList();

    /// <summary>
    /// 两层适用性过滤（清单接口用：内部自行装配字段快照）。
    /// 字段快照装配失败 → 跳过 ② 层放行，不拿 null 冒充「无土地」把村级说明过滤掉。
    /// </summary>
    private async Task<List<PrintTemplateMetaRow>> FilterApplicableTemplatesAsync(
        string businessType,
        long? businessId,
        string? classification,
        string? operationOverride,
        UserDto user,
        IReadOnlyCollection<PrintTemplateMetaRow> templates,
        CancellationToken ct)
    {
        var list = await FilterByChangeFactsAsync(
            businessType, businessId, classification, templates, ct);
        if (list.Count == 0 || businessId is not > 0)
        {
            return list;
        }

        var contextResult = await BuildOutputContextAsync(
            businessType, businessId.Value, classification, operationOverride, user, ct);
        if (contextResult.IsFailure || contextResult.Value is null)
        {
            logger.Warn($"打印字段快照装配失败，字段事实门放行: Id={businessId}, {contextResult.Message}");
            return list;
        }

        return FilterByFieldFacts(list, contextResult.Value.Fields);
    }

    // ───────────────────────────── 3. 生成输出任务 ─────────────────────────────

    public async Task<Result<ArchiveOutputJobResponse>> CreateOutputJobAsync(
        ArchiveOutputJobRequest request,
        UserDto user,
        CancellationToken ct = default)
    {
        var normalized = NormalizeBusinessType(request.BusinessType);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                ErrorCodes.VALIDATION_FAILED, "businessType 不能为空");
        }

        if (request.BusinessId is not > 0)
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                ErrorCodes.VALIDATION_FAILED, "businessId 必须为正整数");
        }

        var mode = (request.Mode ?? string.Empty).Trim().ToLowerInvariant();
        if (!OutputModes.Contains(mode, StringComparer.Ordinal))
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                ErrorCodes.VALIDATION_FAILED, "mode 只能是 preview / print / save");
        }

        var templateIds = (request.TemplateIds ?? [])
            .Where(id => id > 0)
            .Distinct()
            .ToList();
        if (templateIds.Count == 0)
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                ErrorCodes.VALIDATION_FAILED, "至少选择一个模板");
        }

        var templatesResult = await LoadTemplatesByIdsAsync(templateIds, ct);
        if (templatesResult.IsFailure || templatesResult.Value is null)
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                templatesResult.ErrorCode ?? ErrorCodes.VALIDATION_FAILED,
                templatesResult.Message ?? "模板不存在");
        }

        var contextResult = await BuildOutputContextAsync(
            normalized,
            request.BusinessId.Value,
            request.Classification,
            request.OperationOverride,
            user,
            ct);
        if (contextResult.IsFailure || contextResult.Value is null)
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                contextResult.ErrorCode ?? ErrorCodes.VALIDATION_FAILED,
                contextResult.Message ?? "业务数据装配失败");
        }

        // 服务端二次适用性校验：不信任前端传来的 templateIds（页面停留过久或被改包时
        // 可能带上清单里已被过滤掉的变动文书/土地文书），与清单接口同一套两层口径。
        // 明确报错而非静默丢弃——静默丢弃会让经办人漏打文书而无从发现。
        var applicable = await FilterByChangeFactsAsync(
            normalized,
            request.BusinessId,
            FirstNonEmpty(request.Classification, contextResult.Value.Classification),
            templatesResult.Value,
            ct);
        applicable = FilterByFieldFacts(applicable, contextResult.Value.Fields);

        var applicableIds = applicable.Select(t => t.Id).ToHashSet();
        var rejected = templatesResult.Value.Where(t => !applicableIds.Contains(t.Id)).ToList();
        if (rejected.Count > 0)
        {
            logger.Warn(
                $"输出任务被适用性校验拒绝: Business={normalized}/{request.BusinessId}, " +
                $"拒绝模板={string.Join(",", rejected.Select(t => t.Name))}");

            return Result.Failure<ArchiveOutputJobResponse>(
                ErrorCodes.VALIDATION_FAILED,
                $"以下模板不适用于当前档案的分类与流程，请刷新页面后重新选择：{string.Join("、", rejected.Select(t => t.Name))}");
        }

        // 目标打印机：优先前端选择的绑定，其次默认绑定；与证明打印一致，任务必须固化目标。
        var targetResult = await printers.ResolveTargetAsync(
            user.Id, request.PrinterBindingId, request.PrinterName, ct);
        if (targetResult.IsFailure)
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                targetResult.ErrorCode ?? ErrorCodes.VALIDATION_FAILED,
                targetResult.Message ?? "解析打印机失败");
        }

        var target = targetResult.Value;
        if (target is null || target.DeviceId <= 0 || string.IsNullOrWhiteSpace(target.PrinterName))
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                ErrorCodes.VALIDATION_FAILED,
                "当前账号未绑定打印机，请先在「我的打印机」中生成绑定码并完成绑定");
        }

        var context = contextResult.Value;
        var period = DateTime.Now.ToString("yyyyMM", CultureInfo.InvariantCulture);
        var orderedTemplates = SortTemplates(templatesResult.Value);
        var jobCopies = Math.Clamp(request.Copies ?? 1, 1, 99);
        var defaultDuplex = request.IsDuplex ?? true;
        var templateDuplexById = (request.TemplateOptions ?? [])
            .Where(option => option.TemplateId > 0)
            .GroupBy(option => option.TemplateId)
            .ToDictionary(group => group.Key, group => group.Last().IsDuplex);

        // 目录行需要本次勾选的模板清单（名称/排序/日期字段/份数），
        // 与旧版 BuildDirectoryRows 的 Templates 集合同口径。
        var directoryTemplates = orderedTemplates
            .Select(template =>
            {
                var (dateField, copies) = ReadDirectoryTemplateConfig(
                    template.ConfigJson, context.Classification);
                return new ArchiveDirectoryTemplate(
                    template.Id,
                    template.Name,
                    template.DocType ?? string.Empty,
                    template.SortOrder,
                    dateField,
                    copies);
            })
            .ToList();

        // 模板配置份数（copiesByClassification → copies → 1）与本次任务份数相乘，
        // 与桌面端 file.BaseCopies * Copies 同口径；Agent 按 part.Copies 逐模板打印。
        var copiesByTemplateId = directoryTemplates.ToDictionary(
            template => template.Id, template => template.Copies);

        var batch = new PrintBatchDefinition
        {
            Mode = mode,
            Category = context.Category,
            Period = period
        };

        foreach (var template in orderedTemplates)
        {
            var (_, extension) = ResolveFileType(template.FileType);

            // 封面/目录按 docType 装配专属字段；其余模板保持业务主字段与行数据不变。
            var baseFields = new Dictionary<string, string>(context.Fields, StringComparer.Ordinal);
            if (string.Equals(template.DocType, TemplateDocTypes.Directory, StringComparison.Ordinal))
            {
                // 目录「组卷单位」在旧版取当前用户机构名；业务主字段无此键时在此补入。
                var operatorUnit = FirstNonEmpty(user.OrganizationName, user.Username);
                if (!string.IsNullOrWhiteSpace(operatorUnit)
                    && !baseFields.ContainsKey(FieldKeys.OPERATOR_UNIT))
                {
                    baseFields[FieldKeys.OPERATOR_UNIT] = operatorUnit;
                }
            }

            var (fields, tableRows) = await BuildForTemplateAsync(
                normalized,
                request.BusinessId.Value,
                context.Classification,
                template.DocType,
                baseFields,
                ct,
                directoryTemplates);

            var isDirectory = string.Equals(
                template.DocType, TemplateDocTypes.Directory, StringComparison.Ordinal);
            var partRows = (isDirectory || TemplateDocTypes.IsCover(template.DocType))
                ? tableRows
                : context.TableRows
                    .Select(row => new Dictionary<string, string>(row, StringComparer.Ordinal))
                    .ToList();
            var partCopies = Math.Clamp(
                copiesByTemplateId.GetValueOrDefault(template.Id, 1) * jobCopies, 1, 99);

            // CopiesBySupporter 模板按人展开成逐 part（批量渲染器一个 part 只出一份文书，
            // 不会自己按人迭代；与桌面 ArchiveOutput 把 SupporterTableData 当 tableRows 同口径）。
            // 其余模板原样单 part，文件名/份数/行数据行为不变。
            var expandedParts = SupporterPartExpander.Expand(
                template.ConfigJson, fields, context.SupporterTableData);

            foreach (var expanded in expandedParts)
            {
                batch.Parts.Add(new PrintBatchPart
                {
                    TemplateId = template.Id,
                    TemplateName = template.Name,
                    FileName = expanded.NameSuffix is null
                        ? BuildFileName(template.Name, extension)
                        : BuildFileName($"{template.Name}_{expanded.NameSuffix}", extension),
                    Copies = partCopies,
                    IsDuplex = templateDuplexById.GetValueOrDefault(template.Id, defaultDuplex),
                    Fields = expanded.Fields,
                    TableRows = expanded.NameSuffix is null ? partRows : []
                });
            }
        }

        var jobRequest = new PrintJobRequest
        {
            // 档案输出批次号：预览/保存/打印回传的留痕按它归组，供 Web 预览与输出文件列表查询。
            BatchNo = $"ARC{DateTime.Now:yyyyMMddHHmmssfff}{Random.Shared.Next(100, 1000)}",
            BusinessType = normalized,
            BusinessId = request.BusinessId.Value,
            Classification = context.Classification,
            TemplateId = null,
            TemplateName = null,
            ApplicantName = context.ApplicantName,
            ApplicantIdCard = context.ApplicantIdCard,
            PrinterName = target.PrinterName,
            TargetUserId = target.UserId,
            TargetDeviceId = target.DeviceId,
            TargetPrinter = target.PrinterName,
            Copies = jobCopies,
            IsDuplex = defaultDuplex,
            Fields = new Dictionary<string, string>(StringComparer.Ordinal),
            TableRows = [],
            RequestedBy = user.Id,
            RequestedByName = OperatorName(user),
            JobKind = PrintJobConstants.JobKindTemplateBatch,
            Batch = batch
        };

        var enqueueResult = await queue.EnqueueAsync(jobRequest, ct);
        if (enqueueResult.IsFailure || enqueueResult.Value is null)
        {
            return Result.Failure<ArchiveOutputJobResponse>(
                enqueueResult.ErrorCode ?? ErrorCodes.UNKNOWN_ERROR,
                enqueueResult.Message ?? "打印任务入队失败");
        }

        var job = enqueueResult.Value;
        return Result.Success(new ArchiveOutputJobResponse(
            job.Id,
            job.JobNo,
            job.Status,
            job.JobKind,
            orderedTemplates
                .Select(template => new ArchiveOutputJobTemplate(template.Id, template.Name))
                .ToList()));
    }

    // ───────────────────────────── 4. Web 预览 / 输出文件 ─────────────────────────────

    /// <summary>
    /// 读取档案输出任务的预览 PDF（Agent 回传 status=Preview 的留痕）。
    /// 仅任务发起人可读；无预览记录时返回 NOT_FOUND。
    /// </summary>
    public async Task<Result<byte[]>> GetOutputPreviewAsync(
        long jobId,
        int userId,
        CancellationToken ct = default)
    {
        var jobResult = await queue.GetByIdAsync(jobId, ct);
        if (jobResult.IsFailure || jobResult.Value is null)
        {
            return Result.Failure<byte[]>(
                jobResult.ErrorCode ?? ErrorCodes.NOT_FOUND,
                jobResult.Message ?? "输出任务不存在");
        }

        var job = jobResult.Value;
        if (job.RequestedBy is int owner && owner != userId)
        {
            return Result.Failure<byte[]>(ErrorCodes.PERMISSION_DENIED, "无权查看该输出任务");
        }

        var batchNo = FirstNonEmpty(job.BatchNo, job.JobNo);
        if (string.IsNullOrWhiteSpace(batchNo))
        {
            batchNo = string.Empty;
        }

        // 按 job id（remark 编码）+ batch_no 兜底读取预览；status=Preview 不进留痕历史。
        var previewResult = await database.ExecuteScalarAsync<byte[]>(
            @"SELECT pdf_data FROM nc_biz_print_records
              WHERE status = 'Preview' AND pdf_data IS NOT NULL
                AND (
                      remark LIKE '补打留痕|job=' || $1::text || '|%'
                      OR remark = '补打留痕|job=' || $1::text
                      OR ($2 <> '' AND batch_no = $2)
                )
              ORDER BY created_at DESC, id DESC LIMIT 1",
            ct,
            job.Id,
            batchNo);
        if (previewResult.IsFailure)
        {
            return Result.Failure<byte[]>(
                previewResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                previewResult.Message ?? "读取预览失败");
        }

        return previewResult.Value is { Length: > 0 }
            ? Result.Success(previewResult.Value)
            : Result.Failure<byte[]>(ErrorCodes.NOT_FOUND, "预览尚未生成或已清理");
    }

    /// <summary>列出档案输出任务已回传的输出文件（排除预览留痕）。</summary>
    public async Task<Result<List<ArchiveOutputFileDto>>> GetOutputFilesAsync(
        long jobId,
        int userId,
        CancellationToken ct = default)
    {
        var jobResult = await queue.GetByIdAsync(jobId, ct);
        if (jobResult.IsFailure || jobResult.Value is null)
        {
            return Result.Failure<List<ArchiveOutputFileDto>>(
                jobResult.ErrorCode ?? ErrorCodes.NOT_FOUND,
                jobResult.Message ?? "输出任务不存在");
        }

        var job = jobResult.Value;
        if (job.RequestedBy is int owner && owner != userId)
        {
            return Result.Failure<List<ArchiveOutputFileDto>>(
                ErrorCodes.PERMISSION_DENIED, "无权查看该输出任务");
        }

        var batchNo = FirstNonEmpty(job.BatchNo, job.JobNo);
        if (string.IsNullOrWhiteSpace(batchNo))
        {
            return Result.Success(new List<ArchiveOutputFileDto>());
        }

        var rowsResult = await database.QueryAsync<ArchiveOutputFileRow>(
            @"SELECT id,
                     COALESCE(template_name, '') AS TemplateName,
                     COALESCE(remark, '') AS Remark,
                     COALESCE(source_type, '') AS SourceType,
                     COALESCE(OCTET_LENGTH(pdf_data), 0) AS PdfSize,
                     COALESCE(OCTET_LENGTH(source_data), 0) AS SourceSize,
                     created_at AS CreatedAt
              FROM nc_biz_print_records
              WHERE batch_no = $1 AND COALESCE(status, '') <> 'Preview'
              ORDER BY created_at ASC, id ASC",
            ct,
            batchNo);
        if (rowsResult.IsFailure)
        {
            return Result.Failure<List<ArchiveOutputFileDto>>(
                rowsResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                rowsResult.Message ?? "输出文件查询失败");
        }

        var files = (rowsResult.Value ?? [])
            .Select(row => new ArchiveOutputFileDto(
                row.Id,
                row.TemplateName,
                ResolveOutputFileName(row.TemplateName, row.Remark, row.SourceType, "pdf"),
                row.PdfSize,
                row.SourceSize,
                row.CreatedAt,
                row.PdfSize > 0,
                row.SourceSize > 0))
            .ToList();

        return Result.Success(files);
    }

    /// <summary>下载单条输出文件（type=pdf/source）。仅留痕经办人可读。</summary>
    public async Task<Result<ArchiveOutputFileBytes>> GetOutputFileAsync(
        long recordId,
        int userId,
        string? type,
        CancellationToken ct = default)
    {
        var rowResult = await database.QuerySingleAsync<ArchiveOutputFileBytesRow>(
            @"SELECT id,
                     COALESCE(template_name, '') AS TemplateName,
                     COALESCE(remark, '') AS Remark,
                     COALESCE(source_type, '') AS SourceType,
                     pdf_data AS PdfData,
                     source_data AS SourceData
              FROM nc_biz_print_records
              WHERE id = $1 AND operator_id = $2 AND COALESCE(status, '') <> 'Preview'",
            ct,
            recordId,
            userId);
        if (rowResult.IsFailure || rowResult.Value is null)
        {
            return Result.Failure<ArchiveOutputFileBytes>(
                rowResult.ErrorCode ?? ErrorCodes.NOT_FOUND,
                rowResult.Message ?? "输出文件不存在");
        }

        var row = rowResult.Value;
        var isSource = string.Equals(type, "source", StringComparison.OrdinalIgnoreCase);
        var data = isSource ? row.SourceData : row.PdfData;
        if (data is not { Length: > 0 })
        {
            return Result.Failure<ArchiveOutputFileBytes>(
                ErrorCodes.NOT_FOUND,
                isSource ? "该记录没有源文件" : "该记录没有 PDF");
        }

        var extension = isSource
            ? (string.IsNullOrWhiteSpace(row.SourceType) ? "bin" : row.SourceType.Trim().ToLowerInvariant())
            : "pdf";
        var fileName = ResolveOutputFileName(row.TemplateName, row.Remark, row.SourceType, extension);

        return Result.Success(new ArchiveOutputFileBytes(
            data,
            fileName,
            isSource ? "application/octet-stream" : "application/pdf"));
    }

    private static string ResolveOutputFileName(
        string? templateName,
        string? remark,
        string? sourceType,
        string extension)
    {
        if (!string.IsNullOrWhiteSpace(remark))
        {
            var marker = remark.IndexOf("|file=", StringComparison.Ordinal);
            if (marker >= 0)
            {
                var name = remark[(marker + "|file=".Length)..].Trim();
                if (name.Length > 0) return name;
            }
        }

        var baseName = string.IsNullOrWhiteSpace(templateName) ? "output" : templateName.Trim();
        var ext = string.IsNullOrWhiteSpace(extension) ? sourceType : extension;
        return string.IsNullOrWhiteSpace(ext) ? baseName : $"{baseName}.{ext.TrimStart('.')}";
    }

    private async Task<Result<List<PrintTemplateMetaRow>>> LoadTemplatesByIdsAsync(
        IReadOnlyCollection<long> templateIds,
        CancellationToken ct)
    {
        var ids = templateIds.Distinct().ToArray();
        var result = await database.QueryAsync<PrintTemplateMetaRow>(
            @"SELECT id, name, doc_type, file_type, sort_order, config_json, categories
              FROM nc_biz_templates
              WHERE id = ANY($1::bigint[])",
            ct,
            ids);

        if (result.IsFailure)
        {
            return Result.Failure<List<PrintTemplateMetaRow>>(
                result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                result.Message ?? "加载模板失败");
        }

        var byId = (result.Value ?? []).ToDictionary(template => template.Id);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToArray();
        if (missing.Length > 0)
        {
            return Result.Failure<List<PrintTemplateMetaRow>>(
                ErrorCodes.VALIDATION_FAILED,
                $"模板不存在: {string.Join(", ", missing)}");
        }

        return Result.Success(ids.Select(id => byId[id]).ToList());
    }

    private async Task<Result<BusinessOutputContext>> BuildOutputContextAsync(
        string businessType,
        long businessId,
        string? classification,
        string? operationOverride,
        UserDto user,
        CancellationToken ct)
    {
        return businessType switch
        {
            PrintBusinessTypes.FamilyApplication =>
                await BuildFamilyOutputContextAsync(businessId, classification, user.Id, ct),
            PrintBusinessTypes.AssetVerification =>
                await BuildAssetOutputContextAsync(businessId, classification, ct),
            PrintBusinessTypes.TempRelief =>
                await BuildTempReliefOutputContextAsync(businessId, classification, operationOverride, ct),
            PrintBusinessTypes.Recovery =>
                await BuildRecoveryOutputContextAsync(businessId, classification, user, ct),
            // 复核归档：档案数据与 FamilyApplication 同源（BusinessOutputContext 不含 businessType，
            // businessType 由 PrintNavigationData 单独承载并驱动模板分类/打印权限）
            PrintBusinessTypes.EconomicReview =>
                await BuildFamilyOutputContextAsync(businessId, classification, user.Id, ct),
            PrintBusinessTypes.ElderlyBenefits =>
                await BuildElderlyOutputContextAsync(businessId, classification, operationOverride, ct),
            PrintBusinessTypes.NearRelative =>
                await BuildNearRelativeOutputContextAsync(businessId, ct),
            _ => Result.Failure<BusinessOutputContext>(
                ErrorCodes.VALIDATION_FAILED, $"不支持的业务类型: {businessType}")
        };
    }

    private async Task<Result<BusinessOutputContext>> BuildFamilyOutputContextAsync(
        long applicationId,
        string? classification,
        int userId,
        CancellationToken ct)
    {
        var printResult = await archivePrintData.BuildAsync(applicationId, userId, ct);
        if (printResult.IsFailure || printResult.Value is null)
        {
            return Result.Failure<BusinessOutputContext>(
                printResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                printResult.Message ?? "申请数据装配失败");
        }

        var data = printResult.Value;
        var resolvedClassification = FirstNonEmpty(classification, data.Classification);
        return Result.Success(new BusinessOutputContext(
            data.Fields,
            data.TableRows,
            data.ApplicantName,
            data.ApplicantIdCard,
            resolvedClassification,
            resolvedClassification,
            data.SupporterTableData));
    }

    private async Task<Result<BusinessOutputContext>> BuildAssetOutputContextAsync(
        long checkId,
        string? classification,
        CancellationToken ct)
    {
        var payloadResult = await assetChecks.BuildAsync(checkId, ct);
        if (payloadResult.IsFailure || payloadResult.Value is null)
        {
            return Result.Failure<BusinessOutputContext>(
                payloadResult.ErrorCode ?? ErrorCodes.RECORD_NOT_FOUND,
                payloadResult.Message ?? "核对记录不存在");
        }

        var payload = payloadResult.Value;
        return Result.Success(new BusinessOutputContext(
            payload.Fields,
            payload.TableRows,
            GetField(payload.Fields, FieldKeys.APPLICANT_NAME),
            GetField(payload.Fields, FieldKeys.APPLICANT_ID_CARD),
            FirstNonEmpty(classification, ClassificationConstants.AssetVerification),
            ClassificationConstants.AssetVerification));
    }

    private async Task<Result<BusinessOutputContext>> BuildTempReliefOutputContextAsync(
        long applicationId,
        string? classification,
        string? operationOverride,
        CancellationToken ct)
    {
        var appResult = await tempRelief.GetByIdAsync(applicationId, ct);
        if (appResult.IsFailure || appResult.Value is null)
        {
            return Result.Failure<BusinessOutputContext>(
                appResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                appResult.Message ?? "临时救助申请不存在");
        }

        var app = appResult.Value;
        var membersResult = await tempRelief.GetMembersByApplicationIdAsync(applicationId, ct);
        if (membersResult.IsFailure)
        {
            return Result.Failure<BusinessOutputContext>(
                membersResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                membersResult.Message ?? "加载家庭成员失败");
        }

        var members = membersResult.Value ?? [];
        var (acceptanceDate, investigationDate) =
            await TempReliefPrintDataBuilder.ResolveScheduleAsync(timeline, app);

        var phoneResult = await tempRelief.GetReportUnitPhoneAsync(app.ReportUnit, ct);
        var contactPhone = phoneResult.IsSuccess ? phoneResult.Value ?? string.Empty : string.Empty;

        var fields = TempReliefPrintDataBuilder.BuildSingleFields(
            app, members, contactPhone, acceptanceDate, investigationDate);

        var resolvedClassification = FirstNonEmpty(classification, app.ReliefType);
        var category = ArchiveCategoryResolver
            .GetRecordCategories(PrintBusinessTypes.TempRelief, resolvedClassification, operationOverride)
            .FirstOrDefault() ?? resolvedClassification;

        var tableRows = members
            .Where(member => !string.IsNullOrWhiteSpace(member.MemberName))
            .Select(member =>
            {
                var row = new Dictionary<string, string>(StringComparer.Ordinal);
                Put(row, FieldKeys.FAMILY_MEMBER_NAME, member.MemberName);
                Put(row, FieldKeys.FAMILY_MEMBER_ID_CARD, member.IdCard);
                Put(row, FieldKeys.FAMILY_MEMBER_RELATION, member.Relation);
                return row;
            })
            .Where(row => row.Count > 0)
            .ToList();

        return Result.Success(new BusinessOutputContext(
            fields,
            tableRows,
            app.ApplicantName ?? string.Empty,
            app.ApplicantIdCard ?? string.Empty,
            resolvedClassification,
            category));
    }

    private async Task<Result<BusinessOutputContext>> BuildRecoveryOutputContextAsync(
        long recordId,
        string? classification,
        UserDto user,
        CancellationToken ct)
    {
        var printResult = await recoveryPrintData.BuildAsync(
            recordId,
            user.OrganizationId,
            FirstNonEmpty(user.FullName, user.Username),
            ct);
        if (printResult.IsFailure || printResult.Value is null)
        {
            return Result.Failure<BusinessOutputContext>(
                printResult.ErrorCode ?? ErrorCodes.RECORD_NOT_FOUND,
                printResult.Message ?? "追缴数据装配失败");
        }

        var data = printResult.Value;
        return Result.Success(new BusinessOutputContext(
            data.Fields,
            [],
            data.PersonName,
            data.IdCard ?? string.Empty,
            FirstNonEmpty(classification, RecoveryPrintDataService.Category),
            RecoveryPrintDataService.Category));
    }

    private async Task<Result<BusinessOutputContext>> BuildElderlyOutputContextAsync(
        long applicationId,
        string? classification,
        string? operationOverride,
        CancellationToken ct)
    {
        var appResult = await elderly.GetByIdAsync(applicationId, ct);
        if (appResult.IsFailure || appResult.Value is null)
        {
            return Result.Failure<BusinessOutputContext>(
                appResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                appResult.Message ?? "普惠高龄登记不存在");
        }

        var app = appResult.Value;
        var fields = ElderlyPrintDataBuilder.BuildSingleFields(app);
        var defaultClassification = string.Equals(
            app.Status, ElderlyBenefitConstants.StatusStopped, StringComparison.Ordinal)
            ? "Stop"
            : "新增";
        var resolvedClassification = FirstNonEmpty(classification, defaultClassification);
        var category = ArchiveCategoryResolver
            .GetRecordCategories(PrintBusinessTypes.ElderlyBenefits, resolvedClassification, operationOverride)
            .FirstOrDefault() ?? resolvedClassification;

        return Result.Success(new BusinessOutputContext(
            fields,
            [],
            app.Name,
            app.IdCard,
            resolvedClassification,
            category));
    }

    // ───────────────────────────── 4. 完成归档 ─────────────────────────────

    public async Task<Result> CompleteArchiveAsync(
        string businessType,
        long businessId,
        UserDto user,
        CancellationToken ct = default)
    {
        if (businessId <= 0)
        {
            return Result.Failure(ErrorCodes.VALIDATION_FAILED, "businessId 必须为正整数");
        }

        switch (NormalizeBusinessType(businessType))
        {
            // 停旧建新复核归档（经济复核 / 成员变更 / 户主变更）：新档是 Draft 待归档档案，
            // 归档动作与普通家庭申请完全同源（写 Approved / current_step=6 / 归档日志）。
            // 2026-12-17 补：此前漏了 EconomicReview 分支，档案制作页点「完成归档」报“不支持的业务类型”。
            case PrintBusinessTypes.FamilyApplication:
            case PrintBusinessTypes.EconomicReview:
                return await applications.CompleteArchiveAsync(
                    businessId, OperatorName(user), ct);

            case PrintBusinessTypes.TempRelief:
                return await tempRelief.CompleteArchiveAsync(businessId, ct);

            case PrintBusinessTypes.ElderlyBenefits:
                return await elderly.CompleteArchiveAsync(businessId, ct);

            case PrintBusinessTypes.Recovery:
                var recoveryResult = await recovery.UpdateRecoveryRecordStatusAsync(
                    businessId, RecoveryConstants.STATUS_PRINTED, ct);
                return recoveryResult.IsFailure
                    ? Result.Failure(
                        recoveryResult.ErrorCode ?? ErrorCodes.UNKNOWN_ERROR,
                        recoveryResult.Message ?? "追缴记录状态更新失败")
                    : Result.Success();

            case PrintBusinessTypes.AssetVerification:
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, "家庭经济状况核对无归档语义，不支持完成归档");

            default:
                return Result.Failure(
                    ErrorCodes.VALIDATION_FAILED, $"不支持的业务类型: {businessType}");
        }
    }

    // ───────────────────────────── 工具 ─────────────────────────────

    /// <summary>取申请主表当前状态（停保特困补挂取消备案表分类用；失败返回 null → 不补挂，不阻断清单）。</summary>
    private async Task<string?> TryResolveApplicationStatusAsync(long businessId, CancellationToken ct)
    {
        var appResult = await applications.GetByIdAsync(businessId, ct);
        return appResult.IsSuccess ? appResult.Value?.Status : null;
    }

    private async Task<string?> TryResolveClassificationAsync(
        string businessType,
        long businessId,
        CancellationToken ct)
    {
        switch (businessType)
        {
            case PrintBusinessTypes.FamilyApplication:
            case PrintBusinessTypes.EconomicReview:
                var appResult = await applications.GetByIdAsync(businessId, ct);
                return appResult.IsSuccess ? appResult.Value?.ClassificationResult : null;

            case PrintBusinessTypes.TempRelief:
                var tempResult = await tempRelief.GetByIdAsync(businessId, ct);
                return tempResult.IsSuccess ? tempResult.Value?.ReliefType : null;

            case PrintBusinessTypes.Recovery:
                return RecoveryPrintDataService.Category;

            case PrintBusinessTypes.AssetVerification:
                return ClassificationConstants.AssetVerification;

            case PrintBusinessTypes.ElderlyBenefits:
                var elderlyResult = await elderly.GetByIdAsync(businessId, ct);
                if (!elderlyResult.IsSuccess || elderlyResult.Value is null)
                {
                    return null;
                }

                return string.Equals(
                    elderlyResult.Value.Status,
                    ElderlyBenefitConstants.StatusStopped,
                    StringComparison.Ordinal)
                    ? "Stop"
                    : "新增";

            default:
                return null;
        }
    }

    private static List<PrintTemplateMetaRow> SortTemplates(IEnumerable<PrintTemplateMetaRow> templates)
        => templates
            .OrderBy(template => GetDocTypeRank(template.DocType))
            .ThenBy(template => template.SortOrder)
            .ThenBy(template => template.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>排序位：封面 → 目录 → 其他（同组内按 sort_order、名称）。</summary>
    private static int GetDocTypeRank(string? docType)
    {
        if (string.Equals(docType, TemplateDocTypes.Cover, StringComparison.Ordinal))
        {
            return 0;
        }

        return string.Equals(docType, TemplateDocTypes.Directory, StringComparison.Ordinal)
            ? 1
            : 2;
    }

    private static string NormalizeBusinessType(string? businessType)
    {
        var trimmed = businessType?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        if (string.Equals(trimmed, PrintBusinessTypes.FamilyApplication, StringComparison.OrdinalIgnoreCase))
        {
            return PrintBusinessTypes.FamilyApplication;
        }

        if (string.Equals(trimmed, PrintBusinessTypes.AssetVerification, StringComparison.OrdinalIgnoreCase))
        {
            return PrintBusinessTypes.AssetVerification;
        }

        if (string.Equals(trimmed, PrintBusinessTypes.TempRelief, StringComparison.OrdinalIgnoreCase))
        {
            return PrintBusinessTypes.TempRelief;
        }

        if (string.Equals(trimmed, PrintBusinessTypes.Recovery, StringComparison.OrdinalIgnoreCase))
        {
            return PrintBusinessTypes.Recovery;
        }

        if (string.Equals(trimmed, PrintBusinessTypes.EconomicReview, StringComparison.OrdinalIgnoreCase))
        {
            return PrintBusinessTypes.EconomicReview;
        }

        if (string.Equals(trimmed, PrintBusinessTypes.ElderlyBenefits, StringComparison.OrdinalIgnoreCase))
        {
            return PrintBusinessTypes.ElderlyBenefits;
        }

        return trimmed;
    }

    private static string DisplayClassification(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        var fullName = ClassificationConstants.ConvertToFullName(code.Trim());
        return string.IsNullOrWhiteSpace(fullName) ? code.Trim() : fullName;
    }

    private static string GetField(Dictionary<string, string> fields, string key)
        => fields.TryGetValue(key, out var value) ? value ?? string.Empty : string.Empty;

    private static void Put(Dictionary<string, string> target, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            target[key] = value.Trim();
        }
    }

    private static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    private static string JoinParts(params string?[] parts)
        => string.Concat(parts
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!.Trim()));

    private static string FormatAmount(decimal? value)
        => value?.ToString("N2", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string FormatAmount(decimal value)
        => value.ToString("N2", CultureInfo.InvariantCulture);

    private static string FormatDate(DateTime? value)
        => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string FormatDateTime(DateTime? value)
        => value?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

    private static ArchiveProductionSidebarGroup CreateGroup(
        string title,
        params (string Label, string? Value)[] fields)
        => new(
            title,
            fields.Select(field => new ArchiveProductionSidebarField(
                field.Label,
                field.Value ?? string.Empty,
                !string.IsNullOrWhiteSpace(field.Value))).ToList());

    private static (string FileType, string Extension) ResolveFileType(string? fileType)
    {
        try
        {
            var normalized = TemplateFileTypes.Normalize(fileType);
            return (normalized, TemplateFileTypes.ToExtension(normalized));
        }
        catch (NotSupportedException)
        {
            var fallback = string.IsNullOrWhiteSpace(fileType)
                ? TemplateFileTypes.Word
                : fileType.Trim().ToLowerInvariant();
            return (fallback, ".docx");
        }
    }

    private static string NormalizeFileType(string? fileType)
    {
        try
        {
            return TemplateFileTypes.Normalize(fileType);
        }
        catch (NotSupportedException)
        {
            return fileType?.Trim().ToLowerInvariant() ?? string.Empty;
        }
    }

    private static string BuildFileName(string? name, string extension)
    {
        var safe = string.IsNullOrWhiteSpace(name) ? "档案文书" : name.Trim();
        if (safe.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
            || safe.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            safe = Path.GetFileNameWithoutExtension(safe);
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            safe = safe.Replace(invalid, '_');
        }

        return safe + extension;
    }

    private static string OperatorName(UserDto user)
        => string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName!;

    /// <summary>一次输出任务装配完成后的业务主字段快照。</summary>
    /// <param name="SupporterTableData">
    /// 赡养抚养扶养人按人行（CopiesBySupporter 模板展开用；其余业务为 null/空）。
    /// </param>
    private sealed record BusinessOutputContext(
        Dictionary<string, string> Fields,
        List<Dictionary<string, string>> TableRows,
        string ApplicantName,
        string ApplicantIdCard,
        string Classification,
        string Category,
        List<Dictionary<string, string>>? SupporterTableData = null);
}

/// <summary>补打中心统一适用模板清单行：模板元数据 + 分组 + 默认勾选。</summary>
public sealed record ApplicableTemplateRow(
    PrintTemplateMetaRow Template,
    string GroupKey,
    string GroupLabel,
    int GroupSort,
    bool IsDefaultSelected);

#region 档案制作 / 输出契约

/// <summary>GET /api/archives/production 响应。</summary>
public sealed record ArchiveProductionResponse(
    string BusinessType,
    long BusinessId,
    string Title,
    string StatusText,
    IReadOnlyList<ArchiveProductionSummaryItem> Summary,
    IReadOnlyList<ArchiveProductionSidebarGroup> SidebarGroups,
    string Classification,
    string OperationOverride,
    /// <summary>申请人身份证号（档案输出页按人加载照片用）。</summary>
    string ApplicantIdCard);

/// <summary>制作页顶部摘要项。</summary>
public sealed record ArchiveProductionSummaryItem(string Label, string Value);

/// <summary>制作页右侧分组。</summary>
public sealed record ArchiveProductionSidebarGroup(
    string Title,
    IReadOnlyList<ArchiveProductionSidebarField> Fields);

/// <summary>制作页右侧字段（autoFilled = 该字段由业务数据自动带出）。</summary>
public sealed record ArchiveProductionSidebarField(string Label, string Value, bool AutoFilled);

/// <summary>GET /api/archives/output/templates 列表项。</summary>
public sealed record ArchiveOutputTemplateResponse(
    long Id,
    string Name,
    string FileType,
    string DocType,
    int SortOrder,
    /// <summary>模板默认份数（config_json 的 copiesByClassification → copies → 1）。</summary>
    int Copies,
    bool DefaultSelected);

/// <summary>逐模板打印选项（模板级双面；未传时回退整单 IsDuplex）。</summary>
public sealed record ArchiveOutputTemplateOption(long TemplateId, bool IsDuplex);

/// <summary>POST /api/archives/output/jobs 请求体。</summary>
public sealed record ArchiveOutputJobRequest(
    string? BusinessType,
    long? BusinessId,
    string? Classification,
    string? OperationOverride,
    List<long>? TemplateIds,
    string? Mode,
    int? Copies,
    bool? IsDuplex,
    List<ArchiveOutputTemplateOption>? TemplateOptions,
    long? PrinterBindingId,
    string? PrinterName);

/// <summary>POST /api/archives/output/jobs 响应中的模板项。</summary>
public sealed record ArchiveOutputJobTemplate(long Id, string Name);

/// <summary>POST /api/archives/output/jobs 响应。</summary>
public sealed record ArchiveOutputJobResponse(
    long Id,
    string JobNo,
    string Status,
    string JobKind,
    IReadOnlyList<ArchiveOutputJobTemplate> Templates);

/// <summary>档案输出任务已回传的输出文件。</summary>
public sealed record ArchiveOutputFileDto(
    long Id,
    string TemplateName,
    string FileName,
    long PdfSize,
    long SourceSize,
    DateTime CreatedAt,
    bool HasPdf,
    bool HasSource);

/// <summary>输出文件下载内容。</summary>
public sealed record ArchiveOutputFileBytes(byte[] Data, string FileName, string ContentType);

/// <summary>输出文件清单原始行。</summary>
public sealed class ArchiveOutputFileRow
{
    public long Id { get; set; }
    public string TemplateName { get; set; } = string.Empty;
    public string Remark { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public long PdfSize { get; set; }
    public long SourceSize { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>输出文件下载原始行。</summary>
public sealed class ArchiveOutputFileBytesRow
{
    public long Id { get; set; }
    public string TemplateName { get; set; } = string.Empty;
    public string Remark { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public byte[]? PdfData { get; set; }
    public byte[]? SourceData { get; set; }
}

/// <summary>POST /api/archives/output/complete 请求体。</summary>
public sealed record ArchiveOutputCompleteRequest(string? BusinessType, long? BusinessId);

#endregion
