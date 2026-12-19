/** 历史补打中心 · 前后端契约类型（GET/POST /api/reprint/*）。 */

/** 补打业务域模式：archive=档案集逐户 / asset=资产核查逐户 / dynamic=动态管理合并。 */
export interface ReprintDomain {
  key: string
  name: string
  /** 后端返回的模式标识数组（大小写不敏感，前端按关键字识别）。 */
  modes: string[]
}

export interface ReprintPersonQuery {
  keyword?: string
  year?: number
  /** 0 或缺省表示全部月份。 */
  month?: number
  domain?: string
  /** 普惠高龄业务方向：New=新增 / Stop=停发；其他域忽略。 */
  direction?: string
  /** 人员上限（默认 20，最大 500；批量「全部月份」与提交口径对齐时传 500）。 */
  limit?: number
}

export interface ReprintPerson {
  key: string
  name: string
  idCard: string
  domainNames: string[]
  latestTime: string
  count: number
}

export interface ReprintPersonList {
  items: ReprintPerson[]
}

export interface ReprintPersonDomainQuery {
  year?: number
  month?: number
  direction?: string
}

/** 人员名下域分支（点击后查询该域记录）。 */
export interface ReprintPersonDomain {
  domain: string
  name: string
  count: number
  latestTime: string
}

export interface ReprintRecordQuery {
  domain: string
  /** 按人查询时必填；批量预览可缺省。 */
  idCard?: string
  year?: number
  month?: number
  /** 普惠高龄业务方向：New=新增 / Stop=停发；其他域忽略。 */
  direction?: string
}

export interface ReprintRecord {
  /** 业务记录 ID（用于 /records/{domain}/{id} 路径）。 */
  id: string
  name: string
  idCard: string
  businessDate: string
  classification: string
  status: string
  versionLabel: string
  extra: string
  no: string
  /** 普惠高龄业务方向：New=新增 / Stop=停发；其他域为空串。 */
  direction: string
}

/** 详情接口在列表字段之外保留原始载荷；页面当前用于摘要兜底。 */
export interface ReprintRecordDetail extends ReprintRecord {
  fields: Record<string, string>
  payload: Record<string, unknown>
}

export interface ReprintTemplate {
  id: number
  name: string
  fileType: string
  docType: string
  /** 后端预选状态。 */
  isSelected: boolean
  /** 模板默认份数。 */
  copies: number
  /** 不适用于当前记录时禁用勾选。 */
  isApplicable: boolean
  /** 统一清单分组键：main/change/status/archive/default。 */
  groupKey: string
  /** 统一清单分组显示名。 */
  groupLabel: string
}

export interface ReprintHistoryItem {
  templateName: string
  printerName: string
  operatorName: string
  createdAt: string
  status: string
}

export type ReprintJobMode = 'preview' | 'print' | 'save'
export type ReprintJobSource = 'original' | 'template'
export type ReprintBatchMode = 'print' | 'save'

export interface CreateReprintJobInput {
  domain: string
  id: string
  mode: ReprintJobMode
  source: ReprintJobSource
  templateIds: number[]
  copies: number
  isDuplex: boolean
  /** 逐模板双面；未传的模板回退 isDuplex。 */
  templateOptions?: { templateId: number; isDuplex: boolean }[]
  printerBindingId?: number
  printerName?: string
  /** 普惠高龄业务方向：New=新增 / Stop=停发；其他域不传。 */
  direction?: string
}

export interface ReprintJobItem {
  jobNo: string
  businessId: string
  name: string
  status: string
  templateName: string
  /** 失败原因（仅失败任务有值；创建响应通常为空，轮询列表接口返回）。 */
  errorMessage?: string
}

export interface ReprintJobCreated {
  jobNo: string
  status: string
  jobs: ReprintJobItem[]
}

export interface CreateReprintBatchInput {
  domain: string
  year: number
  month: number
  templateIds: number[]
  mode: ReprintBatchMode
  copies: number
  isDuplex: boolean
  /** 逐模板双面；未传的模板回退 isDuplex。 */
  templateOptions?: { templateId: number; isDuplex: boolean }[]
  /**
   * 关键词（契约外可选）：后端支持时用于收窄批量范围；不支持时忽略。
   * 未传时按域 + 年月执行整批。
   */
  keyword?: string
  /** 普惠高龄业务方向：New=新增 / Stop=停发；其他域不传。 */
  direction?: string
}

export interface ReprintBatchJob {
  jobNo: string
  businessId: string
  name: string
}

export interface ReprintBatchCreated {
  batchNo: string
  total: number
  jobs: ReprintBatchJob[]
}

export interface ReprintBatchItem {
  jobNo: string
  businessId: string
  name: string
  status: string
  error: string
}

export interface ReprintBatchStatus {
  total: number
  completed: number
  failed: number
  items: ReprintBatchItem[]
  done: boolean
}
