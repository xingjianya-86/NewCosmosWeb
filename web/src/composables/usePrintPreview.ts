import { reactive } from 'vue'
import { getPrintJobPreview, listPrintJobs } from '@/api/archivePrint'
import { getErrorMessage } from '@/api/http'

/**
 * 打印预览推送到请求设备（当前浏览器）：
 * 本机 Agent 只负责渲染并回传预览 PDF；提交端在任务完成后通过
 * GET /api/print/jobs/{id}/preview 取回 Blob，在全局弹窗 iframe 内展示。
 */
export interface PrintPreviewOptions {
  title?: string
  fileName?: string
  jobNo?: string
  /** true = 任务仍在排队/处理中：弹窗内轮询任务状态，完成后自动取 PDF 展示。 */
  waitForJob?: boolean
}

const POLL_INTERVAL_MS = 2_500
const WAIT_TIMEOUT_MS = 5 * 60 * 1000
const MAX_MISSING_POLLS = 5

const state = reactive({
  visible: false,
  jobId: 0,
  jobNo: '',
  title: '打印预览',
  fileName: '预览.pdf',
  loading: false,
  waiting: false,
  statusText: '',
  error: '',
  pdfUrl: '',
})

let previewTicket = 0
let lastOptions: PrintPreviewOptions = {}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => window.setTimeout(resolve, ms))
}

function revokePdfUrl(): void {
  if (state.pdfUrl) {
    URL.revokeObjectURL(state.pdfUrl)
    state.pdfUrl = ''
  }
}

function resetState(): void {
  state.jobId = 0
  state.jobNo = ''
  state.loading = false
  state.waiting = false
  state.statusText = ''
  state.error = ''
  state.pdfUrl = ''
}

async function fetchPreview(jobId: number, ticket: number): Promise<void> {
  state.loading = true
  try {
    const blob = await getPrintJobPreview(jobId)
    if (ticket !== previewTicket) return
    if (!(blob instanceof Blob) || blob.size === 0) {
      state.error = '预览文件为空，请重新预览'
      return
    }
    state.pdfUrl = URL.createObjectURL(blob)
  } catch (error) {
    if (ticket !== previewTicket) return
    state.error = getErrorMessage(error, '预览文件加载失败，请稍后重试或检查本机 Agent 是否在线')
  } finally {
    if (ticket === previewTicket) state.loading = false
  }
}

/** 按任务 id 直接读取 Agent 已回传的预览 PDF 并在弹窗内展示。 */
export async function openPrintPreview(
  jobId: number,
  options: PrintPreviewOptions = {},
): Promise<void> {
  if (!Number.isFinite(jobId) || jobId <= 0) return
  lastOptions = { ...options }
  const ticket = ++previewTicket
  revokePdfUrl()
  state.visible = true
  state.jobId = jobId
  state.jobNo = options.jobNo || ''
  state.title = options.title || '打印预览'
  state.fileName = options.fileName || `预览_${jobId}.pdf`
  state.error = ''
  state.waiting = false
  state.statusText = ''
  state.loading = true
  await fetchPreview(jobId, ticket)
}

/** 提交预览任务后调用：弹窗内等待 Agent 完成，再读取 PDF 到当前浏览器展示。 */
export async function waitForPrintPreview(
  jobId: number,
  options: PrintPreviewOptions = {},
): Promise<void> {
  if (!Number.isFinite(jobId) || jobId <= 0) return
  lastOptions = { ...options, waitForJob: true }
  const ticket = ++previewTicket
  revokePdfUrl()
  state.visible = true
  state.jobId = jobId
  state.jobNo = options.jobNo || ''
  state.title = options.title || '打印预览'
  state.fileName = options.fileName || `预览_${jobId}.pdf`
  state.error = ''
  state.pdfUrl = ''
  state.loading = false
  state.waiting = true
  state.statusText = '正在等待本机 Agent 生成预览…'

  const deadline = Date.now() + WAIT_TIMEOUT_MS
  let missingPolls = 0
  try {
    while (ticket === previewTicket) {
      const page = await listPrintJobs({ pageIndex: 1, pageSize: 50 })
      if (ticket !== previewTicket) return

      const found = page.items.find(
        (item) => item.id === jobId || (options.jobNo && item.jobNo === options.jobNo),
      )
      if (found) {
        missingPolls = 0
        if (found.jobNo) state.jobNo = found.jobNo
        if (found.status === 'Completed' || found.status === 'Succeeded') {
          state.waiting = false
          state.statusText = '预览已生成，正在加载…'
          await fetchPreview(found.id || jobId, ticket)
          return
        }
        if (found.status === 'Failed' || found.status === 'Cancelled') {
          state.waiting = false
          state.statusText = ''
          state.error = found.errorMessage?.trim() || '预览任务失败，请重试'
          return
        }
        state.statusText = found.status === 'Pending'
          ? '任务排队中，等待本机 Agent 领取…'
          : '本机 Agent 正在生成预览…'
      } else {
        missingPolls += 1
        if (missingPolls >= MAX_MISSING_POLLS) {
          state.waiting = false
          state.statusText = ''
          state.error = '未找到预览任务，请在打印任务列表确认任务状态后重试'
          return
        }
      }

      if (Date.now() > deadline) {
        state.waiting = false
        state.statusText = ''
        state.error = '等待预览超时，请稍后在打印任务列表确认任务状态后重试'
        return
      }
      await sleep(POLL_INTERVAL_MS)
    }
  } catch (error) {
    if (ticket !== previewTicket) return
    state.waiting = false
    state.statusText = ''
    state.error = getErrorMessage(error, '预览任务状态查询失败，请稍后重试')
  }
}

/** 统一入口：已在终态的任务直接读取预览，未完成任务在弹窗内等待。 */
export function showPrintPreview(
  jobId: number,
  options: PrintPreviewOptions = {},
): Promise<void> {
  return options.waitForJob
    ? waitForPrintPreview(jobId, options)
    : openPrintPreview(jobId, options)
}

/** 失败重试：等待型任务重新轮询状态，已检查的任务重新读取预览。 */
export async function retryPrintPreview(): Promise<void> {
  const jobId = state.jobId
  if (!jobId) return
  if (lastOptions.waitForJob) {
    await waitForPrintPreview(jobId, lastOptions)
    return
  }
  const ticket = ++previewTicket
  revokePdfUrl()
  state.error = ''
  state.loading = true
  await fetchPreview(jobId, ticket)
}

/** 关闭弹窗并取消等待/释放 Blob URL。 */
export function closePrintPreview(): void {
  previewTicket += 1
  revokePdfUrl()
  state.visible = false
  resetState()
}

export function usePrintPreview() {
  return {
    state,
    closePrintPreview,
    openPrintPreview,
    waitForPrintPreview,
    showPrintPreview,
    retryPrintPreview,
  }
}

export function openPreviewInNewWindow(): void {
  if (!state.pdfUrl) return
  window.open(state.pdfUrl, '_blank')
}

export function downloadPreviewPdf(): void {
  if (!state.pdfUrl) return
  const anchor = document.createElement('a')
  anchor.href = state.pdfUrl
  anchor.download = state.fileName
  anchor.style.display = 'none'
  document.body.appendChild(anchor)
  anchor.click()
  anchor.remove()
}
