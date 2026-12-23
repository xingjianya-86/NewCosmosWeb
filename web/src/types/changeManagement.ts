/** 保障对象动态管理：字段与 server/Contracts/ChangeManagementContracts.cs 对齐。 */
import type {
  ApplicationFormEconomicDetails,
  ApplicationFormEconomy,
  ApplicationFormMember,
  ApplicationFormSupporter,
  ApplicationFormSurvey,
} from '@/views/applications/form/types'

export interface ChangeManagementListResponse {
  items: ChangeManagementListItem[]
  pageIndex: number
  pageSize: number
  totalCount: number
  totalPages: number
}

export interface ChangeManagementListItem {
  applicationId: number
  applicationNo: string
  applicantName: string
  applicantIdCardMasked: string
  town: string
  village: string
  classification: string
  classificationName: string
  familySize: number
  householdMonthlyGuaranteeAmount: number
  totalGuaranteeAmount: number
  perCapitaAnnualIncome: number
  status: string
  statusText: string
  gracePeriodEndDate: string | null
  gracePeriodMonths: number | null
  graceDaysLeft: number | null
}

export interface ChangeDictOption {
  code: string
  name: string
}

export interface ChangeClassificationOption {
  code: string
  name: string
}

export interface ChangeManagementFilters {
  towns: string[]
  classifications: ChangeClassificationOption[]
  deathReasons: ChangeDictOption[]
  memberAddReasons: ChangeDictOption[]
  memberRemoveReasons: ChangeDictOption[]
  relationships: ChangeDictOption[]
  healthStatuses: ChangeDictOption[]
  employmentStatuses: ChangeDictOption[]
  educationLevels: ChangeDictOption[]
  maritalStatuses: ChangeDictOption[]
  politicalStatuses: ChangeDictOption[]
  laborAbilities: ChangeDictOption[]
  hukouTypes: ChangeDictOption[]
  memberCategories: ChangeDictOption[]
  genders: ChangeDictOption[]
}

export interface ChangeMonthlyFlags {
  economicReviewDone: boolean
  memberChangeDone: boolean
  headChangeDone: boolean
  headDeathDone: boolean
}

export interface ChangeGraceInfo {
  id: number
  months: number | null
  startDate: string | null
  endDate: string | null
  originalClassification: string
  originalClassificationName: string
  originalGuaranteeAmount: number | null
  graceGrantAmount: number | null
  daysLeft: number | null
  isActive: boolean
}

export interface ChangeHeadInfo {
  memberId: number
  name: string
  idCard: string
  idCardMasked: string
  isVirtual: boolean
}

export interface ChangeMember {
  id: number
  name: string
  idCard: string
  idCardMasked: string
  relationship: string
  relationshipText: string
  gender: string
  /** 性别显示名（男/女）；服务端 DictValueMapper 生成，前端禁止直接渲染裸 gender。 */
  genderText: string
  age: number | null
  birthDate: string | null
  healthStatus: string
  healthStatusText: string
  employmentStatus: string
  employmentStatusText: string
  workCapacity: string
  workCapacityText: string
  phone: string
  workUnit: string
  educationLevel: string
  educationLevelText: string
  maritalStatus: string
  maritalStatusText: string
  politicalStatus: string
  politicalStatusText: string
  memberCategory: string
  memberCategoryText: string
  isHouseholdHead: boolean
  isApplicant: boolean
  isSupport: boolean
}

export interface ChangeManagementDetail {
  applicationId: number
  applicationNo: string
  applicantName: string
  applicantIdCard: string
  applicantIdCardMasked: string
  applicantPhone: string
  gender: string
  hukouType: string
  hukouTypeName: string
  town: string
  village: string
  address: string
  classification: string
  classificationName: string
  status: string
  statusText: string
  isStopped: boolean
  familySize: number
  householdMonthlyGuaranteeAmount: number
  classifiedSubsidyAmount: number
  caregiverSubsidyAmount: number
  totalGuaranteeAmount: number
  totalAnnualIncome: number
  perCapitaAnnualIncome: number
  totalFamilyIncome: number
  perCapitaIncome: number
  subsistenceStandard: number | null
  firstApprovedAt: string | null
  createdAt: string | null
  canManage: boolean
  canChangeMember: boolean
  canChangeHead: boolean
  canHouseholdDeath: boolean
  canGraceConfirm: boolean
  canVerifyStop: boolean
  /** 导入库建档未补全（须先完成数据补全再办变更/停保） */
  completionRequired: boolean
  monthly: ChangeMonthlyFlags
  grace: ChangeGraceInfo | null
  head: ChangeHeadInfo
  members: ChangeMember[]
}

export interface ChangeHistoryItem {
  id: number
  changeNo: string
  changeType: string
  changeTypeDisplay: string
  changeReason: string
  changeReasonType: string | null
  changeDate: string
  operatorName: string
  changedAt: string
}

export interface ChangeHistoryResponse {
  items: ChangeHistoryItem[]
}

/** 历史导入库待建档项（变更页双源搜索的导入库半边）。 */
export interface ImportedArchiveItem {
  source: number
  sourceDisplay: string
  sourceTable: string
  sourceId: number
  applicantName: string
  applicantIdCardMasked: string
  address: string
  familySize: number
  totalAmount: number
  hukouType: string
  matchedPersonInfo: string
  derivedClassificationCode: string
  derivedClassificationName: string
  /** 已建档（来源行或同身份证命中）则为当前库档案 ID。 */
  existingApplicationId: number | null
  /** 匹配到的当前库档案状态码（Draft/Approved/Completed/Stopped/Refused 等）；未建档为 null。 */
  existingApplicationStatus: string | null
  /** 匹配到的当前库档案状态中文。 */
  existingApplicationStatusText: string | null
}

export interface ImportedArchiveSearchResponse {
  items: ImportedArchiveItem[]
}

export interface MigrateImportedArchiveResponse {
  applicationId: number
  alreadyExisted: boolean
  migratedMemberCount: number
}

export interface HeadChangeRequest {
  newHeadMemberId: number
  changeReason: string
}

export interface HouseholdDeathRequest {
  deceasedHeadMemberId: number | null
  newHeadMemberId: number | null
  deathDate: string
  deathTime: string
  deathReason: string
  deathCertificateNo: string
}

export interface GraceConfirmRequest {
  months: number
}

export interface VerifyStopRequest {
  stopDate?: string | null
}

/** 经济复核「覆写前收入分项」快照（主表口径：前六项月值、后三项年值）。 */
export interface EconomicReviewIncomeSnapshot {
  workIncomeTotal: number
  businessIncomeTotal: number
  propertyIncomeTotal: number
  transferIncomeTotal: number
  otherIncomeTotal: number
  rigidExpenditure: number
  alimonyIncome: number
  landIncomeTotal: number
  subsidyTotal: number
}

/**
 * 经济复核「覆写前旧值」快照：进入 Review 模式时由服务端按**表单加载时刻**固化。
 * 必须在 Step5 分类判定落库之前取，否则 needRebuild 恒判「无变化」、
 * change_records.old_* 记假旧值——因此只能由服务端在加载时返回，不能提交时再读库。
 */
export interface EconomicReviewSnapshot {
  familySize: number
  totalFamilyIncome: number
  perCapitaIncome: number
  totalAnnualIncome: number
  perCapitaAnnualIncome: number
  rigidExpenditure: number
  totalGuaranteeAmount: number
  householdMonthlyGuaranteeAmount: number
  classifiedSubsidyAmount: number
  caregiverSubsidyAmount: number
  classification: string
  isEligible: boolean
  income: EconomicReviewIncomeSnapshot
}

/** 提交经济复核：New* 由服务端读档案现值；old 仅作服务端快照缺失时的兜底（服务端优先）。 */
export interface EconomicReviewRequest {
  reviewReason?: string | null
  isFamilyCorrection?: boolean
  old?: EconomicReviewSnapshot
}

export interface MemberAddRequest {
  name: string
  idCard: string
  relationshipToHead: string
  gender?: string | null
  age?: number | null
  birthDate?: string | null
  healthStatus?: string | null
  phone?: string | null
  reasonCode: string
  reasonName: string
  eventDate?: string | null
  remark?: string | null
  /**
   * 成员类别声明（增员没有库内行可比对，服务端按此落 member_category，不靠前端隐式映射）：
   * 缺省/空 = SharedLiving（共同生活成员）；'Support' = 赡养抚养扶养行。
   * 取值经 MemberCategoryHelper.Normalize 归一，只放行 SharedLiving / Support。
   * SUPPORT 增员的逐人理由豁免（桌面 L1212-1213）也按此字段判定。
   */
  memberCategory?: string | null
  /** 赡养行：人员类型（赡养/抚养/扶养）。 */
  personType?: string | null
  /** 赡养行：月赡养费（元）。年费由服务端按 Core 口径派生，前端年费一律忽略。 */
  monthlySupportFee?: number | null
  /** 赡养行：赡养月数（缺省 12）。 */
  supportMonths?: number | null
  /** 赡养行：赡养人自家人口（缺省 1）。 */
  supporterFamilySize?: number | null
  /** 赡养行：是否有赡养能力（分类特困「无义务人」判定输入；缺省 true）。 */
  isSupportAbility?: boolean | null
}

export interface MemberRemoveRequest {
  memberId: number
  reasonCode: string
  reasonName: string
  eventDate?: string | null
  eventTime?: string | null
  remark?: string | null
  /**
   * 成员类别声明：缺省/空 = SharedLiving。减员以库内行实际类别为准并与本声明比对——
   * 赡养行必须显式声明 'Support' 才放行，声明与实际不符一律拒绝（防批量减员误删赡养行）。
   */
  memberCategory?: string | null
}

export interface MemberModifyRequest {
  memberId: number
  relationshipToHead?: string | null
  healthStatus?: string | null
  employmentStatus?: string | null
  workCapacity?: string | null
  phone?: string | null
  workUnit?: string | null
  educationLevel?: string | null
  maritalStatus?: string | null
  politicalStatus?: string | null
  reason: string
  remark?: string | null
}

export interface MemberChangeFormPayload {
  members: ApplicationFormMember[]
  supporters: ApplicationFormSupporter[]
  economy: ApplicationFormEconomy
  economicDetails: ApplicationFormEconomicDetails
  survey?: ApplicationFormSurvey
  alimonyFamilySize?: number | null
}

export interface MemberChangeRequest {
  changeReason: string
  additions: MemberAddRequest[]
  removals: MemberRemoveRequest[]
  modifications: MemberModifyRequest[]
  /** 入口版本（GET /form 返回的 updatedAt 原值）：服务端做乐观并发校验。 */
  entryVersion?: string | null
  /**
   * 整单表单块：服务端与成员变更同一事务落成员/赡养人/经济明细、按表单现值重算收入，
   * 再以重算后的 New* 重新认定并停旧建新（桌面 ExecuteMemberChangeSaveAsync 同款）。
   */
  form?: MemberChangeFormPayload
}

export interface ChangeOperationResult {
  changeId: number
  isSuccess: boolean
  oldClassification: string
  oldClassificationName: string
  newClassification: string
  newClassificationName: string
  oldGuaranteeAmount: number
  newGuaranteeAmount: number
  triggeredGracePeriod: boolean
  triggeredStop: boolean
  rebuilt: boolean
  newApplicationId: number
}

export interface GraceConfirmResult {
  success: boolean
  months: number
  startDate: string | null
  endDate: string | null
}

/**
 * 恢复保障结果（POST …/{id}/resume）：已停保档案 → 在保。
 * 状态机校验、stop_reason/stop_date 清空、审计与联动撤回全在 Core
 * `IApplicationStatusService.ResumeAsync`，前端只展示提示。
 */
export interface ResumeGuaranteeResponse {
  success: boolean
  applicationId: number
  /**
   * 恢复后分类仍属停保族（归档终结停保：判定不合格 / 分类为停保类）。
   * 不重新认定会出现「在保但分类为停保类」的脏口径 → 提示改引导先办经济状况复核
   * （对齐桌面 `ChangeViewModel.cs:1163-1168` 的分类护栏）。
   */
  needEconomicReview?: boolean
}
