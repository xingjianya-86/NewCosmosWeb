import type {
  ChangeHistoryResponse,
  ChangeManagementDetail,
  ChangeManagementFilters,
  ChangeManagementListResponse,
  ChangeOperationResult,
  EconomicReviewRequest,
  EconomicReviewSnapshot,
  GraceConfirmRequest,
  GraceConfirmResult,
  HeadChangeRequest,
  HouseholdDeathRequest,
  ImportedArchiveSearchResponse,
  MemberChangeRequest,
  MigrateImportedArchiveResponse,
  ResumeGuaranteeResponse,
  VerifyStopRequest,
} from '@/types/changeManagement'
import { apiHttp } from './http'

const BASE = '/social-assistance/change-management'

export interface ListChangeManagementParams {
  page?: number
  pageSize?: number
  keyword?: string
  town?: string
  classification?: string
  /**
   * 列表作用域：缺省 = 在享（Approved/Completed）；`stopped` = 已停保（Stopped）。
   * 已停保是「恢复保障」的唯一入口 —— 默认列表只列在享，停保档进不来，
   * 功能做了也无处可点，故用显式标签页对齐桌面「搜索全状态可见」的可达性。
   */
  scope?: 'active' | 'stopped'
}

/** 在享对象分页列表（CHANGE_VIEW + 申请数据范围）。 */
export function listChangeManagement(
  params: ListChangeManagementParams = {},
): Promise<ChangeManagementListResponse> {
  return apiHttp
    .get<ChangeManagementListResponse>(BASE, { params })
    .then((response) => response.data)
}

/** 筛选与表单字典选项（乡镇/分类来自当前数据范围；原因字来自 nc_dict_items）。 */
export function getChangeManagementFilters(): Promise<ChangeManagementFilters> {
  return apiHttp
    .get<ChangeManagementFilters>(`${BASE}/filters`)
    .then((response) => response.data)
}

/** 历史导入库待建档检索（当前库无结果时的第二来源，权限 CHANGE_VIEW）。 */
export function searchImportedArchives(keyword: string): Promise<ImportedArchiveSearchResponse> {
  return apiHttp
    .get<ImportedArchiveSearchResponse>(`${BASE}/imported-search`, {
      params: { keyword },
    })
    .then((response) => response.data)
}

/** 导入库建档迁移（幂等；权限 CHANGE_MANAGE）。 */
export function migrateImportedArchive(
  sourceTable: string,
  sourceId: number | string,
  classificationCode?: string,
): Promise<MigrateImportedArchiveResponse> {
  return apiHttp
    .post<MigrateImportedArchiveResponse>(
      `${BASE}/imported/${encodeURIComponent(sourceTable)}/${encodeURIComponent(String(sourceId))}/migrate`,
      { classificationCode: classificationCode ?? null },
    )
    .then((response) => response.data)
}

/** 选中户详情（成员、分类、保障金、渐退期、本月已办提示）。 */export function getChangeManagementDetail(
  applicationId: number | string,
): Promise<ChangeManagementDetail> {
  return apiHttp
    .get<ChangeManagementDetail>(`${BASE}/${encodeURIComponent(String(applicationId))}`)
    .then((response) => response.data)
}

/** 变更历史（按变更时间倒序，最多 200 条）。 */
export function getChangeManagementHistory(
  applicationId: number | string,
): Promise<ChangeHistoryResponse> {
  return apiHttp
    .get<ChangeHistoryResponse>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/history`,
    )
    .then((response) => response.data)
}

/** 户主变更（停旧建新）。 */
export function submitHeadChange(
  applicationId: number | string,
  request: HeadChangeRequest,
): Promise<ChangeOperationResult> {
  return apiHttp
    .post<ChangeOperationResult>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/head-change`,
      request,
    )
    .then((response) => response.data)
}

/**
 * 家庭成员变更（新增/减员/属性变更，逐人原因；SUPPORT 增员豁免逐人理由）。
 * 元素的 `memberCategory` 显式声明共同生活/赡养行：增员按其落 member_category，
 * 减员与库内实际类别比对（详见 types/changeManagement.ts）。
 */
export function submitMemberChange(
  applicationId: number | string,
  request: MemberChangeRequest,
): Promise<ChangeOperationResult> {
  return apiHttp
    .post<ChangeOperationResult>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/member-change`,
      request,
    )
    .then((response) => response.data)
}

/** 户主死亡变更（单人户由服务端按实际成员自动走整户停止）。 */
export function submitHouseholdDeath(
  applicationId: number | string,
  request: HouseholdDeathRequest,
): Promise<ChangeOperationResult> {
  return apiHttp
    .post<ChangeOperationResult>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/household-death`,
      request,
    )
    .then((response) => response.data)
}

/** 渐退期确认/调整月数（仅对当前在效渐退期）。 */
export function submitGraceConfirm(
  applicationId: number | string,
  request: GraceConfirmRequest,
): Promise<GraceConfirmResult> {
  return apiHttp
    .post<GraceConfirmResult>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/grace-confirm`,
      request,
    )
    .then((response) => response.data)
}

/** 核验停止（拒绝配合核验工作，只停不建新档）。 */
export function submitVerifyStop(
  applicationId: number | string,
  request: VerifyStopRequest = {},
): Promise<ChangeOperationResult> {
  return apiHttp
    .post<ChangeOperationResult>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/verify-stop`,
      request,
    )
    .then((response) => response.data)
}

/**
 * 整户停保（户籍迁出）：全家迁出本县 → 只停旧档、不建新档，与核验停止**同一条服务端链路**
 * （Core `ExecuteVerifyStopAsync`），差别只有理由 / change_type / reason_type 三个参数。
 * `change_category=NULL`（不入《增减员调整表》——整户停保是**档案级**事件，人随档案一起退出，
 * 月报走「停保汇总表」）；停保后可用 `submitResumeGuarantee` 无损恢复。
 */
export function submitHouseholdMoveOutStop(
  applicationId: number | string,
  request: VerifyStopRequest = {},
): Promise<ChangeOperationResult> {
  return apiHttp
    .post<ChangeOperationResult>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/household-move-out-stop`,
      request,
    )
    .then((response) => response.data)
}

/** 恢复保障（核验停止的逆操作）：已停保档案 → 在保，Core 校验状态机与停旧建新链守卫。 */
export function submitResumeGuarantee(
  applicationId: number | string,
): Promise<ResumeGuaranteeResponse> {
  return apiHttp
    .post<ResumeGuaranteeResponse>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/resume`,
    )
    .then((response) => response.data)
}

/**
 * 经济复核「覆写前旧值」快照：进入 Review 模式（`?mode=review`）时调用一次并缓存在页面内。
 * 必须早于 Step5 分类判定落库，否则 needRebuild 恒判「无变化」——见 EconomicReviewSnapshot 注释。
 */
export function getEconomicReviewSnapshot(
  applicationId: number | string,
): Promise<EconomicReviewSnapshot> {
  return apiHttp
    .get<EconomicReviewSnapshot>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/economic-review/snapshot`,
    )
    .then((response) => response.data)
}

/**
 * 提交经济复核（停旧建新）：New* 由服务端读档案现值，客户端只回传加载时刻的旧值快照。
 * 分类 / 保障金 / 停保任一变化即生成新档案（rebuilt=true + newApplicationId）。
 */
export function submitEconomicReview(
  applicationId: number | string,
  request: EconomicReviewRequest,
): Promise<ChangeOperationResult> {
  return apiHttp
    .post<ChangeOperationResult>(
      `${BASE}/${encodeURIComponent(String(applicationId))}/economic-review`,
      request,
    )
    .then((response) => response.data)
}
