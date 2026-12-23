import type {
  ApplicationDetail,
  ApplicationListResponse,
  ApplicationStatus,
} from '@/types/application'
import { apiHttp } from './http'

export interface ListApplicationsParams {
  page?: number
  pageSize?: number
  keyword?: string
  status?: ApplicationStatus
}

/** 社会救助申请列表（业务 API .2）。 */
export function listApplications(
  params: ListApplicationsParams = {},
): Promise<ApplicationListResponse> {
  return apiHttp
    .get<ApplicationListResponse>('/applications', { params })
    .then((response) => response.data)
}

/** 社会救助申请详情。 */
export function getApplication(id: number | string): Promise<ApplicationDetail> {
  return apiHttp
    .get<ApplicationDetail>(`/applications/${encodeURIComponent(String(id))}`)
    .then((response) => response.data)
}

export interface ReportAttributionResponse {
  applicationId: number
  reportDate: string | null
  stopDate: string | null
  deathDate: string | null
  status: string
}

/**
 * 设置/清除月报补报归属（report_date）；year/month 为空表示恢复按实际业务日期归属。
 * 仅调整月报归集周期，不改真实死亡/停保/变更日期。需 CHANGE_MANAGE 权限。
 */
export function updateReportAttribution(
  id: number | string,
  payload: { year?: number | null; month?: number | null },
): Promise<ReportAttributionResponse> {
  return apiHttp
    .post<ReportAttributionResponse>(
      `/applications/${encodeURIComponent(String(id))}/report-attribution`,
      payload,
    )
    .then((response) => response.data)
}
