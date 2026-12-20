import type {
  ElderlyApplicationCreated,
  ElderlyApplicationDetail,
  ElderlyApplicationFormRequest,
  ElderlyApplicationFormResponse,
  ElderlyApplicationListResponse,
  ElderlyEvaluateResult,
  ElderlyIdCardCheckResult,
  ElderlyIdCardOcrResult,
  ElderlyImportedItem,
  ElderlyMonthlyReport,
  ElderlyOperatorAddress,
  ElderlyPendingResponse,
  ElderlyRecoverAmountPreviewRequest,
  ElderlyRecoverAmountPreviewResult,
  ElderlyReportJobInput,
  ElderlyReportJobResult,
  ElderlyReviewCompletionInfo,
  ElderlyReviewConfirmPayload,
  ElderlyReviewConfirmResponse,
  ElderlyReviewEvaluation,
  ElderlyReviewListResponse,
  ElderlyReviewTarget,
  ElderlyStopRequest,
  ElderlyStopStats,
  ElderlySummary,
} from '@/types/elderly'
import { apiHttp } from './http'

export interface ListElderlyApplicationsParams {
  page?: number
  pageSize?: number
  /** 空 = 全部（Draft/Confirmed/Stopped）。 */
  status?: string
  keyword?: string
}

export interface ListElderlyReviewsParams {
  page?: number
  pageSize?: number
  /** 空 = 全部（Pending/Completed）。 */
  status?: string
  keyword?: string
}

/** 高龄模块概览（业务 API .2）。 */
export function getElderlySummary(): Promise<ElderlySummary> {
  return apiHttp
    .get<ElderlySummary>('/elderly/summary')
    .then((response) => response.data)
}

/** 高龄津贴登记分页列表。 */
export function listElderlyApplications(
  params: ListElderlyApplicationsParams = {},
): Promise<ElderlyApplicationListResponse> {
  return apiHttp
    .get<ElderlyApplicationListResponse>('/elderly/applications', { params })
    .then((response) => response.data)
}

/** 高龄津贴登记详情（只读）。 */
export function getElderlyApplication(id: number | string): Promise<ElderlyApplicationDetail> {
  return apiHttp
    .get<ElderlyApplicationDetail>(`/elderly/applications/${encodeURIComponent(String(id))}`)
    .then((response) => response.data)
}

/** 下月待办（待新增 / 需停旧增新）。 */
export function getElderlyPending(): Promise<ElderlyPendingResponse> {
  return apiHttp
    .get<ElderlyPendingResponse>('/elderly/pending')
    .then((response) => response.data)
}

/** 高龄津贴类别复核分页列表。 */
export function listElderlyReviews(
  params: ListElderlyReviewsParams = {},
): Promise<ElderlyReviewListResponse> {
  return apiHttp
    .get<ElderlyReviewListResponse>('/elderly/reviews', { params })
    .then((response) => response.data)
}

/** 登记表单全字段（编辑/查看）。 */
export function getElderlyApplicationForm(
  id: number | string,
): Promise<ElderlyApplicationFormResponse> {
  return apiHttp
    .get<ElderlyApplicationFormResponse>(
      `/elderly/applications/${encodeURIComponent(String(id))}/form`,
    )
    .then((response) => response.data)
}

/** 判类 + 补发评估。 */
export function evaluateElderly(
  idCard: string,
  applyDate: string,
): Promise<ElderlyEvaluateResult> {
  return apiHttp
    .get<ElderlyEvaluateResult>('/elderly/evaluate', { params: { idCard, applyDate } })
    .then((response) => response.data)
}

/** 特殊补发区间重算（手动起止月 + 可选身份生效月）。 */
export function evaluateElderlySpecial(
  idCard: string,
  startMonth: string,
  endMonth: string,
  identityEffectiveMonth?: string,
): Promise<ElderlyEvaluateResult['payback']> {
  return apiHttp
    .post<ElderlyEvaluateResult['payback']>('/elderly/evaluate/special', {
      idCard,
      startMonth,
      endMonth,
      identityEffectiveMonth: identityEffectiveMonth || null,
    })
    .then((response) => response.data)
}

/** 高龄多发追缴金额试算（按年龄档逐月分段；去世人员死亡当月不计算）。 */
export function previewElderlyRecoverAmount(
  request: ElderlyRecoverAmountPreviewRequest,
): Promise<ElderlyRecoverAmountPreviewResult> {
  return apiHttp
    .post<ElderlyRecoverAmountPreviewResult>('/elderly/recover-amount/preview', request)
    .then((response) => response.data)
}

/** 高龄登记身份证查重（输入身份证失焦/保存前提前提示；编辑时传 excludeId 排除自身）。 */
export function checkElderlyIdCard(
  idCard: string,
  excludeId?: number,
): Promise<ElderlyIdCardCheckResult> {
  return apiHttp
    .get<ElderlyIdCardCheckResult>('/elderly/applications/idcard-check', {
      params: { idCard, excludeId },
    })
    .then((response) => response.data)
}

/** 身份证精确查导入名册。 */
export function getElderlyImportedByIdCard(
  idCard: string,
): Promise<ElderlyImportedItem | null> {
  return apiHttp
    .get<ElderlyImportedItem | null>('/elderly/imported', { params: { idCard } })
    .then((response) => response.data ?? null)
}

/** 姓名/身份证检索导入名册。 */
export function searchElderlyImported(keyword: string): Promise<ElderlyImportedItem[]> {
  return apiHttp
    .get<ElderlyImportedItem[]>('/elderly/imported/search', { params: { keyword } })
    .then((response) => response.data ?? [])
}

/** 新增登记。 */
export function createElderlyApplication(
  request: ElderlyApplicationFormRequest,
): Promise<ElderlyApplicationCreated> {
  return apiHttp
    .post<ElderlyApplicationCreated>('/elderly/applications', request)
    .then((response) => response.data)
}

/** 更新登记/补全。 */
export function updateElderlyApplication(
  id: number | string,
  request: ElderlyApplicationFormRequest,
): Promise<void> {
  return apiHttp
    .put(`/elderly/applications/${encodeURIComponent(String(id))}`, request)
    .then(() => undefined)
}

/** 确认登记生效。 */
export function confirmElderlyApplication(id: number | string): Promise<void> {
  return apiHttp
    .post(`/elderly/applications/${encodeURIComponent(String(id))}/confirm`)
    .then(() => undefined)
}

/** 删除草稿。 */
export function deleteElderlyApplication(id: number | string): Promise<void> {
  return apiHttp
    .delete(`/elderly/applications/${encodeURIComponent(String(id))}`)
    .then(() => undefined)
}

/** 当前账号经办机构区划（高龄表单默认地址与户籍锁定）。 */
export function getElderlyOperatorAddress(): Promise<ElderlyOperatorAddress> {
  return apiHttp
    .get<ElderlyOperatorAddress>('/elderly/operator-address')
    .then((response) => response.data)
}

/** 停发办理页头统计（在享人数 / 本月停发人次）。 */
export function getElderlyStopStats(): Promise<ElderlyStopStats> {
  return apiHttp.get<ElderlyStopStats>('/elderly/stops/stats').then((response) => response.data)
}

/** 当前库在享人员停发。 */
export function stopElderlyApplication(
  id: number | string,
  request: ElderlyStopRequest,
): Promise<void> {
  return apiHttp
    .post(`/elderly/applications/${encodeURIComponent(String(id))}/stop`, request)
    .then(() => undefined)
}

/**
 * 导入名册「建档并停发」第一步：仅建档（幂等，已建档返回现有档案 id），不停发；
 * 成功后进入档案补全模式，补全保存后再进停发表单。
 */
export function ensureElderlyArchiveFromHistory(
  historyId: number | string,
): Promise<{ id: number; status: string }> {
  return apiHttp
    .post<{ id: number; status?: string }>(
      `/elderly/imported/${encodeURIComponent(String(historyId))}/archive`,
    )
    .then((response) => ({
      id: Number(response.data?.id) || 0,
      status: response.data?.status ?? '',
    }))
}

/** 高龄类别复核评估（复核记录/档案/名册/身份证任一）。 */
export function getElderlyReviewEvaluation(
  target: ElderlyReviewTarget,
): Promise<ElderlyReviewEvaluation> {
  return apiHttp
    .get<ElderlyReviewEvaluation>('/elderly/reviews/evaluate', {
      params: cleanupParams(target),
    })
    .then((response) => response.data)
}

function cleanupParams(target: ElderlyReviewTarget): Record<string, string | number> {
  const params: Record<string, string | number> = {}
  if (target.reviewId && target.reviewId > 0) params.reviewId = target.reviewId
  if (target.applicationId && target.applicationId > 0) {
    params.applicationId = target.applicationId
  }
  if (target.historyId && target.historyId > 0) params.historyId = target.historyId
  if (target.idCard?.trim()) params.idCard = target.idCard.trim()
  return params
}

export function getElderlyReviewCompletion(
  applicationId: number,
): Promise<ElderlyReviewCompletionInfo> {
  return apiHttp
    .get<ElderlyReviewCompletionInfo>('/elderly/reviews/completion', {
      params: { applicationId },
    })
    .then((response) => response.data)
}

export function ensureElderlyReviewHistoryArchive(
  target: ElderlyReviewTarget,
): Promise<{ id: number }> {
  return apiHttp
    .post<{ id: number }>('/elderly/reviews/history-archive', target)
    .then((response) => ({ id: Number(response.data?.id) || 0 }))
}

export function confirmElderlyReview(
  payload: ElderlyReviewConfirmPayload,
): Promise<ElderlyReviewConfirmResponse> {
  return apiHttp
    .post<ElderlyReviewConfirmResponse>('/elderly/reviews/confirm', payload)
    .then((response) => ({
      newApplicationId: Number(response.data?.newApplicationId) || 0,
      hasChange: Boolean(response.data?.hasChange),
    }))
}

/** 导入名册建档并停发（旧一步式接口，保留兼容；Web 列表入口已改为先建档补全再停发）。 */
export function stopElderlyFromHistory(
  historyId: number | string,
  request: ElderlyStopRequest,
): Promise<{ id: number }> {
  return apiHttp
    .post<{ id: number }>(
      `/elderly/stops/from-history/${encodeURIComponent(String(historyId))}`,
      request,
    )
    .then((response) => response.data)
}

/** 身份证 OCR。 */
export function ocrElderlyIdCard(file: File): Promise<ElderlyIdCardOcrResult> {
  const form = new FormData()
  form.append('file', file)
  return apiHttp
    .post<ElderlyIdCardOcrResult>('/elderly/ocr/idcard', form, { timeout: 120_000 })
    .then((response) => response.data)
}

/** 高龄津贴月报统计（自然月新增/停止与明细表清单）。 */
export function getElderlyMonthlyReport(
  year: number,
  month: number,
): Promise<ElderlyMonthlyReport> {
  return apiHttp
    .get<ElderlyMonthlyReport>('/elderly/reports', { params: { year, month } })
    .then((response) => response.data)
}

/**
 * 创建月报任务（预览 / 打印 / 保存 / 打开输出目录）。
 *
 * 预览与打印由 PC Agent 领取并打开/发送到本机设备；Web 不内嵌 PDF。
 */
export function createElderlyReportJob(
  input: ElderlyReportJobInput,
): Promise<ElderlyReportJobResult> {
  return apiHttp
    .post<ElderlyReportJobResult>('/elderly/reports/jobs', input)
    .then((response) => response.data)
}
