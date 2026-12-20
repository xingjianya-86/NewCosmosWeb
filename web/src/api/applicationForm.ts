import type { AssetTaskDetail } from '@/types/assetVerification'
import type {
  ApplicationFormClassification,
  ApplicationFormModel,
} from '@/views/applications/form/types'
import { apiHttp } from './http'

/** 保存草稿返回；status/statusText 为可选，后端未返回时由前端保持原值。 */
export interface SaveApplicationFormResult {
  id: number
  applicationNo: string
  status?: string
  statusText?: string
  /**
   * 本次保存是否**完成了数据补全**（导入建档档案的首次补全落库）。
   * 服务端同事务做了两件事：状态推进为已审批在保（first_approved_at=建档时写的纳入时间，
   * 保持过去式）+ 删除导入库源行。前端据此提示并返回动态管理页——
   * 补全是「把历史在享档案补进当前库」，不是新办业务，不进档案制作。
   */
  completionCompleted?: boolean
  /** 保存后的入口版本（updated_at），前端据此刷新，避免连续保存误报并发冲突 */
  updatedAt?: string | null
}

/** 完成认定返回。 */
export interface CompleteApplicationResult {
  status: string
  currentStep: number
}

/** 分类认定可能返回完整表单，也可能只返回 classification。 */
export type ClassifyApplicationResult = ApplicationFormModel | ApplicationFormClassification

/** 判断分类认定接口返回的是完整表单还是单段 classification。 */
export function isFullApplicationForm(
  value: ClassifyApplicationResult,
): value is ApplicationFormModel {
  return (
    typeof value === 'object' &&
    value !== null &&
    'basic' in value &&
    'members' in value &&
    'classification' in value
  )
}

function formUrl(id: number | string): string {
  return `/applications/${encodeURIComponent(String(id))}/form`
}

/**
 * 表单入口模式（query `mode`），与桌面 `FormOperationMode` 对齐：
 * - `review`：经济复核，锁 Step1/2；
 * - `family-correction`：家庭信息修正，全步骤可编辑、仅锁申请人姓名/身份证，限当前复核周期；
 * - `edit-family-info`：编辑家庭信息，与家庭信息修正同一锁定矩阵，无周期限制；
 * - `member-change`：家庭成员变更（桌面 `FormOperationMode.MemberChange`），锁 Step1 户主，
 *   Step2 增删成员、Step3 经济可调，提交时走 member-change 单事务链路（重算经济→重新认定→停旧建新）。
 *
 * 服务端按白名单校验（未知值 400），并据此放行「已审批档案直接保存/判定」。
 */
export type ApplicationFormMode =
  | 'review'
  | 'family-correction'
  | 'edit-family-info'
  | 'member-change'

function modeQuery(mode?: ApplicationFormMode): string {
  return mode ? `?mode=${encodeURIComponent(mode)}` : ''
}

/** 读取五步表单（编辑模式）。 */
export function getApplicationForm(
  id: number | string,
  mode?: ApplicationFormMode,
): Promise<ApplicationFormModel> {
  return apiHttp
    .get<ApplicationFormModel>(`${formUrl(id)}${modeQuery(mode)}`)
    .then((response) => response.data)
}

/**
 * 五步表单右侧「来源数据」：按资产核对记录 ID 取详情（含同批次家庭成员）。
 * 与核对模块的 /asset-verification/tasks/{id} 同构，但走表单侧 INCOME_VIEW 端点
 * （表单用户无 ASSET_VIEW）。
 */
export function getAssetSource(assetCheckId: number | string): Promise<AssetTaskDetail> {
  const url = `/applications/asset-source/${encodeURIComponent(String(assetCheckId))}`
  return apiHttp.get<AssetTaskDetail>(url).then((response) => response.data)
}

/** 新建草稿（id=0 时走此接口）。 */
export function createApplicationForm(
  form: ApplicationFormModel,
): Promise<SaveApplicationFormResult> {
  return apiHttp
    .post<SaveApplicationFormResult>('/applications/form', form)
    .then((response) => response.data)
}

/** 更新草稿；变更入口模式（家庭信息修正/编辑家庭信息）下放行已审批档案，状态保持原值。 */
export function updateApplicationForm(
  id: number | string,
  form: ApplicationFormModel,
  mode?: ApplicationFormMode,
): Promise<SaveApplicationFormResult> {
  return apiHttp
    .put<SaveApplicationFormResult>(`${formUrl(id)}${modeQuery(mode)}`, form)
    .then((response) => response.data)
}

/** 收入核算实时预览返回（只读、不落库）。 */
export interface ApplicationIncomePreview {
  totalAnnualIncome: number
  totalFamilyIncome: number
  perCapitaAnnualIncome: number
  perCapitaIncome: number
}

/** 收入核算实时预览入参：只取当前表单里的成员/赡养人/经济明细，不提交分类。 */
export interface ApplicationIncomePreviewRequest {
  id?: number | null
  basic: ApplicationFormModel['basic']
  members: ApplicationFormModel['members']
  supporters: ApplicationFormModel['supporters']
  economy: ApplicationFormModel['economy']
  economicDetails: ApplicationFormModel['economicDetails']
}

/**
 * 收入核算实时预览：服务端按 Core 保存链路同口径计算，不写库。
 * Step3 编辑时防抖调用；保存后仍以落库值为准。
 */
export function previewApplicationIncome(
  request: ApplicationIncomePreviewRequest,
  signal?: AbortSignal,
): Promise<ApplicationIncomePreview> {
  return apiHttp
    .post<ApplicationIncomePreview>('/applications/income-preview', request, { signal })
    .then((response) => response.data)
}

/** 原因详情实时预览返回（只读、不落库）。 */
export interface ApplicationReasonPreview {
  reasonDetail: string
}

/**
 * 原因详情实时预览入参：与收入预览同一批经济数据 + 本次 Step4 的申请理由，
 * 不提交分类/回访等无关块（服务端只读，绝不落库）。
 */
export interface ApplicationReasonPreviewRequest extends ApplicationIncomePreviewRequest {
  survey: ApplicationFormModel['survey']
}

/**
 * 原因详情实时预览：按当前表单生成「家庭情况说明」，不写库。
 * Step4 选择申请理由后自动填充原因详情；生成逻辑只在服务端 Core。
 */
export function previewApplicationReason(
  request: ApplicationReasonPreviewRequest,
  signal?: AbortSignal,
): Promise<ApplicationReasonPreview> {
  return apiHttp
    .post<ApplicationReasonPreview>('/applications/reason-preview', request, { signal })
    .then((response) => response.data)
}

/** 分类认定；body 可选，外壳会先保存再调用。 */
export function classifyApplication(
  id: number | string,
  form?: ApplicationFormModel,
  mode?: ApplicationFormMode,
): Promise<ClassifyApplicationResult> {
  const url = `/applications/${encodeURIComponent(String(id))}/classify${modeQuery(mode)}`
  return apiHttp
    .post<ClassifyApplicationResult>(url, form)
    .then((response) => response.data)
}

/**
 * 家庭成员变更模式 Step5「分类判定」试算：按表单当前成员/赡养人/经济判定并返回结果，
 * 服务端事务内试算后回滚，不落库（真正落库在提交成员变更时一次完成）。
 */
export function previewMemberChangeClassification(
  id: number | string,
  form: ApplicationFormModel,
): Promise<ApplicationFormModel> {
  const url = `/applications/${encodeURIComponent(String(id))}/member-change-classify-preview`
  return apiHttp.post<ApplicationFormModel>(url, form).then((response) => response.data)
}

/** 复核模式 Step5 分类判定试算：事务内试算后回滚，不修改旧档。 */
export function previewReviewClassification(
  id: number | string,
  form: ApplicationFormModel,
): Promise<ApplicationFormModel> {
  const url = `/applications/${encodeURIComponent(String(id))}/review-classify-preview`
  return apiHttp.post<ApplicationFormModel>(url, form).then((response) => response.data)
}

/** 完成认定并生成档案。 */
export function completeApplication(id: number | string): Promise<CompleteApplicationResult> {
  return apiHttp
    .post<CompleteApplicationResult>(`/applications/${encodeURIComponent(String(id))}/complete`)
    .then((response) => response.data)
}

/** 删除申请。 */
export function deleteApplication(id: number | string): Promise<void> {
  return apiHttp
    .delete(`/applications/${encodeURIComponent(String(id))}`)
    .then(() => undefined)
}

/** 修改申请日期返回：新申请编号与联动后的入户调查日期（未联动时为 null）。 */
export interface ChangeApplicationDateResult {
  applicationNo: string
  surveyDate: string | null
}

/** 修改申请日期（仅草稿；后端同改编号日期段与创建时间）。 */
export function changeApplicationDate(
  id: number | string,
  newDate: string,
): Promise<ChangeApplicationDateResult> {
  const url = `/applications/${encodeURIComponent(String(id))}/application-date`
  return apiHttp
    .post<ChangeApplicationDateResult>(url, { newDate })
    .then((response) => response.data)
}

/** 生活自理能力评估（Step5 供养信息）。 */
export interface CapabilityAssessment {
  id: number
  applicationId: number
  assessmentDate: string
  assessorName: string
  eating: boolean
  dressing: boolean
  gettingInOutOfBed: boolean
  usingToilet: boolean
  indoorWalking: boolean
  bathing: boolean
  completedItems: number
  selfCareLevel: string
  careLevel: string
  remark: string
}

export interface CapabilityAssessmentSavePayload {
  assessmentDate: string
  assessorName: string
  eating: boolean
  dressing: boolean
  gettingInOutOfBed: boolean
  usingToilet: boolean
  indoorWalking: boolean
  bathing: boolean
  remark: string
}

/** 读取申请人的生活自理能力评估；无记录时返回默认值。 */
export function getCapabilityAssessment(
  id: number | string,
): Promise<CapabilityAssessment> {
  const url = `/applications/${encodeURIComponent(String(id))}/capability-assessment`
  return apiHttp.get<CapabilityAssessment>(url).then((response) => response.data)
}

/** 保存申请人的生活自理能力评估。 */
export function saveCapabilityAssessment(
  id: number | string,
  payload: CapabilityAssessmentSavePayload,
): Promise<CapabilityAssessment> {
  const url = `/applications/${encodeURIComponent(String(id))}/capability-assessment`
  return apiHttp
    .put<CapabilityAssessment>(url, payload)
    .then((response) => response.data)
}
