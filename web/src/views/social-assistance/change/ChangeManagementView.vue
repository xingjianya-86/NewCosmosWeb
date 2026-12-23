<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Refresh, Search } from '@element-plus/icons-vue'
import {
  getChangeManagementDetail,
  getChangeManagementFilters,
  getChangeManagementHistory,
  listChangeManagement,
  migrateImportedArchive,
  searchImportedArchives,
  submitHouseholdMoveOutStop,
  submitResumeGuarantee,
  submitVerifyStop,
} from '@/api/changeManagement'
import { listDeathLinkageTasks } from '@/api/deathStatement'
import { getErrorMessage } from '@/api/http'
import { getMyPermissions } from '@/api/users'
import NcCard from '@/components/NcCard.vue'
import NcPageHeader from '@/components/NcPageHeader.vue'
import NcStat from '@/components/NcStat.vue'
import { useMediaQuery } from '@/composables/useMediaQuery'
import type {
  ChangeHistoryItem,
  ChangeManagementDetail,
  ChangeManagementFilters,
  ChangeManagementListItem,
  ImportedArchiveItem,
} from '@/types/changeManagement'
import type { DeathStatementLinkageTask } from '@/types/deathStatement'
import ChangeDetailPanel from './ChangeDetailPanel.vue'
import { formatMoney, graceDaysText } from './format'

const LIST_PATH = '/social-assistance/change-management'

/**
 * 死亡待变更只承接户主 / 成员两域（同桌面 ChangeViewModel.LoadDeathChangeTasksAsync）：
 * 户主 → 户主死亡变更页；成员 → 本页载入档案走既有减员。
 */
const DEATH_CHANGE_DOMAINS: readonly string[] = ['ArchiveHead', 'ArchiveMember']

const router = useRouter()
const route = useRoute()
const isNarrow = useMediaQuery('(max-width: 1080px)')

const keyword = ref('')
const town = ref('')
const classification = ref('')
const page = ref(1)
/**
 * 列表作用域标签页：在享（默认）/ 已停保。
 * 「已停保」是恢复保障（核验停止、整户停保的逆操作）的唯一入口 ——
 * 默认列表只列 Approved/Completed，停保档进不来，功能做了也无处可点。
 */
const listScope = ref<'active' | 'stopped'>('active')

function handleScopeChange(): void {
  page.value = 1
  selectedId.value = null
  closeDetail()
  void load()
  void loadImported()
}
const pageSize = ref(20)

const items = ref<ChangeManagementListItem[]>([])
const totalCount = ref(0)
const totalPages = ref(0)
const loading = ref(false)
const loadError = ref('')

const filters = ref<ChangeManagementFilters | null>(null)
const filtersError = ref('')

const importedItems = ref<ImportedArchiveItem[]>([])
const importedLoading = ref(false)
const importedError = ref('')
const importingKey = ref('')

const selectedId = ref<number | null>(null)
const detail = ref<ChangeManagementDetail | null>(null)
const detailLoading = ref(false)
const detailError = ref('')
const history = ref<ChangeHistoryItem[]>([])
const historyLoading = ref(false)
const detailDrawerVisible = ref(false)
const actionBusy = ref(false)

// ── 死亡变更待办（死亡联动待办 ArchiveHead/ArchiveMember 承接面，对齐桌面 ChangePage 任务卡片） ──
const deathTasks = ref<DeathStatementLinkageTask[]>([])

let requestTicket = 0
let detailTicket = 0

const hasFilters = computed(
  () => Boolean(keyword.value.trim() || town.value || classification.value),
)
const hasKeyword = computed(() => Boolean(keyword.value.trim()))

/** 列表合并行：当前库在享对象 + 历史导入库记录（同一张表展示，口径同桌面版变更页）。 */
interface DisplayRow extends ChangeManagementListItem {
  isImported: boolean
  imported?: ImportedArchiveItem
}

/** 已建档的导入库行：覆盖在享列表的当前库行或已停保对象不再作为“待建档”展示。 */
const HIDDEN_IMPORTED_STATUSES = new Set(['Approved', 'Completed', 'Stopped'])

/** 在享页实际展示的导入库行：已停保从在享隐藏（只在「已停保」标签展示），在享/已完成由当前库列表展示。 */
const visibleImportedItems = computed<ImportedArchiveItem[]>(() => {
  if (listScope.value === 'stopped') return []
  return importedItems.value.filter(
    (item) => !HIDDEN_IMPORTED_STATUSES.has(item.existingApplicationStatus ?? ''),
  )
})

const hiddenStoppedImportedCount = computed(() => {
  if (listScope.value === 'stopped') return 0
  // 同一人可能残留在多个导入库，按身份证/来源行去重后按户提示
  return new Set(
    importedItems.value
      .filter((item) => item.existingApplicationStatus === 'Stopped')
      .map((item) => item.applicantIdCardMasked || `${item.sourceTable}#${item.sourceId}`),
  ).size
})

const hiddenStoppedHint = computed(() => {
  if (hiddenStoppedImportedCount.value === 0) return ''
  return `匹配到 ${hiddenStoppedImportedCount.value} 户已停保对象，已从「在享对象」隐藏，请切换到「已停保」查看。`
})

const displayRows = computed<DisplayRow[]>(() => {
  // 「已停保」标签页只列停保档：待建档/已建档的导入库行与本页语义无关，
  // 混进来会让经办人误以为停保档还能从导入库建档。
  const importedRows: DisplayRow[] =
    listScope.value === 'stopped'
      ? []
      : visibleImportedItems.value.map((item) => {
          const existing = Boolean(item.existingApplicationId)
          const isDraft = existing && item.existingApplicationStatus === 'Draft'
          return {
            applicationId: item.existingApplicationId ?? 0,
            applicationNo: '',
            applicantName: item.applicantName,
            applicantIdCardMasked: item.applicantIdCardMasked,
            town: '',
            village: item.address,
            classification: item.derivedClassificationCode,
            classificationName: item.derivedClassificationName || item.sourceDisplay,
            familySize: item.familySize,
            householdMonthlyGuaranteeAmount: 0,
            totalGuaranteeAmount: item.totalAmount,
            perCapitaAnnualIncome: 0,
            status: !existing ? 'ImportedPending' : isDraft ? 'ImportedDraft' : 'ImportedArchived',
            statusText: !existing ? '待建档' : '已建档',
            gracePeriodEndDate: null,
            gracePeriodMonths: null,
            graceDaysLeft: null,
            isImported: true,
            imported: item,
          }
        })

  return [...items.value.map((row) => ({ ...row, isImported: false })), ...importedRows]
})

const importedCount = computed(() => visibleImportedItems.value.length)

function rowKeyFor(row: DisplayRow): string {
  return row.isImported && row.imported
    ? `imported:${row.imported.sourceTable}:${row.imported.sourceId}`
    : `application:${row.applicationId}`
}

const displayTotalPages = computed(() => Math.max(totalPages.value, 1))
const paginationLayout = computed(() =>
  isNarrow.value ? 'prev, pager, next' : 'total, sizes, prev, pager, next, jumper',
)

const pageGraceCount = computed(
  () => items.value.filter((row) => row.gracePeriodEndDate).length,
)

const listSubtitle = computed(() => {
  if (loadError.value) return '数据加载失败'
  const stopped = listScope.value === 'stopped'
  if (loading.value && items.value.length === 0) {
    return stopped ? '正在读取已停保对象…' : '正在读取在享保障对象…'
  }
  const suffix = hasFilters.value ? ' · 已应用筛选' : ''
  const importedText =
    !stopped && importedCount.value > 0 ? ` · 导入库 ${importedCount.value} 户` : ''
  const stoppedHiddenText =
    !stopped && hiddenStoppedImportedCount.value > 0
      ? ` · 另有 ${hiddenStoppedImportedCount.value} 户已停保（请切换「已停保」查看）`
      : ''
  return stopped
    ? `共 ${totalCount.value} 户已停保对象${suffix}`
    : `共 ${totalCount.value} 户在享对象${importedText}${stoppedHiddenText}${suffix}`
})

const emptyDescription = computed(() => {
  if (importedError.value) return '历史导入库检索失败，可点「重新检索」重试'
  if (importedLoading.value) return '正在检索历史导入库…'
  if (hiddenStoppedHint.value) return hiddenStoppedHint.value
  return hasFilters.value
    ? '没有找到匹配的在享保障对象或历史导入库记录'
    : '暂无已审批/已完成的在享保障对象'
})

const deathTaskTitle = computed(() => `死亡变更（${deathTasks.value.length} 项）`)

/**
 * 加载死亡待变更任务（桌面 ChangeViewModel.LoadDeathChangeTasksAsync 同口径）：
 * 无 CHANGE_MANAGE → 区块隐藏；加载失败/无权限一律静默降级为不显示
 * （与服务端 linkage-count「失败按 0 不显示」一致，不弹错误打扰经办人）。
 */
async function loadDeathChangeTasks(): Promise<void> {
  deathTasks.value = []
  try {
    const mine = await getMyPermissions()
    const canManage =
      Boolean(mine.isSuperAdmin) || (mine.permissions ?? []).includes('CHANGE_MANAGE')
    if (!canManage) return

    const tasks = await listDeathLinkageTasks(DEATH_CHANGE_DOMAINS)
    deathTasks.value = tasks.filter((task) => !task.isDone)
  } catch {
    deathTasks.value = []
  }
}

/** 去办理：户主 → 户主死亡变更页；成员 → 本页载入该档案走既有减员流程。 */
function handleDeathChange(task: DeathStatementLinkageTask): void {
  if (!task.refApplicationId) {
    ElMessage.warning('任务缺少关联档案ID，请到死亡情况说明页处理。')
    return
  }

  if (task.domain === 'ArchiveHead') {
    void router.push(`${LIST_PATH}/death/${task.refApplicationId}?linkage=1`)
    return
  }

  if (isNarrow.value) detailDrawerVisible.value = true
  void loadDetail(task.refApplicationId)
}

function rowClassName({ row }: { row: DisplayRow }): string {
  return !row.isImported && row.applicationId > 0 && row.applicationId === selectedId.value
    ? 'is-selected'
    : ''
}

async function loadFilters(): Promise<void> {
  filtersError.value = ''
  try {
    filters.value = await getChangeManagementFilters()
  } catch (error) {
    filters.value = null
    filtersError.value = getErrorMessage(error, '筛选选项加载失败')
  }
}

async function load(): Promise<void> {
  const ticket = ++requestTicket
  loading.value = true
  loadError.value = ''

  try {
    const response = await listChangeManagement({
      page: page.value,
      pageSize: pageSize.value,
      keyword: keyword.value.trim() || undefined,
      town: town.value || undefined,
      classification: classification.value || undefined,
      scope: listScope.value === 'stopped' ? 'stopped' : undefined,
    })
    if (ticket !== requestTicket) return

    items.value = response.items ?? []
    page.value = response.pageIndex || page.value
    pageSize.value = response.pageSize || pageSize.value
    totalCount.value = response.totalCount ?? 0
    totalPages.value = response.totalPages ?? 0

    if (selectedId.value && !items.value.some((row) => row.applicationId === selectedId.value)) {
      // 选中户已停保/移出在享范围：保留详情可见，但提示列表已不再包含该户。
      detailDrawerVisible.value = false
    }
  } catch (error) {
    if (ticket !== requestTicket) return
    items.value = []
    totalCount.value = 0
    totalPages.value = 0
    loadError.value = getErrorMessage(error, '在享保障对象列表加载失败')
  } finally {
    if (ticket === requestTicket) loading.value = false
  }
}

async function loadImported(): Promise<void> {
  if (!hasKeyword.value) {
    importedItems.value = []
    importedError.value = ''
    return
  }

  importedLoading.value = true
  importedError.value = ''
  try {
    const response = await searchImportedArchives(keyword.value.trim())
    importedItems.value = response.items ?? []
  } catch (error) {
    importedItems.value = []
    importedError.value = getErrorMessage(error, '历史导入库检索失败')
  } finally {
    importedLoading.value = false
  }
}

/** 导入库建档并进入变更流程：未建档 → 建档后去五步表单补全；已建档 → 直接打开详情。 */
async function handleMigrateImported(item: ImportedArchiveItem): Promise<void> {
  const key = `${item.sourceTable}#${item.sourceId}`
  importingKey.value = key
  try {
    const result = await migrateImportedArchive(
      item.sourceTable,
      item.sourceId,
      item.derivedClassificationCode || undefined,
    )
    importedItems.value = importedItems.value.map((row) =>
      row.sourceTable === item.sourceTable && row.sourceId === item.sourceId
        ? {
            ...row,
            existingApplicationId: result.applicationId,
            existingApplicationStatus: row.existingApplicationStatus ?? 'Draft',
            existingApplicationStatusText: row.existingApplicationStatusText ?? '草稿',
          }
        : row,
    )

    if (result.alreadyExisted) {
      ElMessage.success('该导入库档案此前已建档，已打开档案详情')
      await load()
      await loadDetail(result.applicationId)
      if (isNarrow.value) detailDrawerVisible.value = true
    } else {
      ElMessage.success('建档成功，请补全并归档后再办理变更')
      // 记录来源页：补全表单 → 档案制作中心 → 返回时可一路回到动态管理
      //（否则「返回」只能退回补表单，表单返回键又硬编码去业务申请工作流，永远回不到本页）。
      void router.push({
        path: `/applications/${result.applicationId}/edit`,
        query: { returnTo: '/social-assistance/change-management' },
      })
    }
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '建档失败'))
  } finally {
    importingKey.value = ''
  }
}

/** 已建档的导入库来源行：直接加载当前库档案详情。 */
async function openImportedExisting(applicationId: number): Promise<void> {
  await loadDetail(applicationId)
  if (isNarrow.value) detailDrawerVisible.value = true
}

async function loadDetail(applicationId: number): Promise<void> {
  const ticket = ++detailTicket
  selectedId.value = applicationId
  detailLoading.value = true
  detailError.value = ''
  history.value = []
  try {
    const response = await getChangeManagementDetail(applicationId)
    if (ticket !== detailTicket) return
    detail.value = response
    void loadHistory(applicationId, ticket)
  } catch (error) {
    if (ticket !== detailTicket) return
    detail.value = null
    detailError.value = getErrorMessage(error, '选中户详情加载失败')
  } finally {
    if (ticket === detailTicket) detailLoading.value = false
  }
}

async function loadHistory(applicationId: number, ticket: number): Promise<void> {
  historyLoading.value = true
  try {
    const response = await getChangeManagementHistory(applicationId)
    if (ticket !== detailTicket) return
    history.value = response.items ?? []
  } catch (error) {
    if (ticket !== detailTicket) return
    history.value = []
    ElMessage.error(getErrorMessage(error, '变更历史加载失败'))
  } finally {
    if (ticket === detailTicket) historyLoading.value = false
  }
}

/** 导入库已建档草稿：继续五步表单补全，不再重复建档。 */
function continueImportedDraft(applicationId: number): void {
  void router.push({
    path: `/applications/${applicationId}/edit`,
    query: { returnTo: LIST_PATH },
  })
}

/** 导入库行点击：草稿 → 继续补全；其他已建档 → 看档案；未建档 → 确认后建档并引导五步表单补全。 */
async function handleImportedRow(item: ImportedArchiveItem): Promise<void> {
  if (item.existingApplicationId) {
    if (item.existingApplicationStatus === 'Draft') {
      continueImportedDraft(item.existingApplicationId)
      return
    }
    await openImportedExisting(item.existingApplicationId)
    return
  }

  const sourceLabel = item.sourceDisplay || '历史导入库'
  try {
    await ElMessageBox.confirm(
      `「${item.applicantName}」在当前档案库中尚未建档（来源：${sourceLabel}）。` +
        '将先创建一份草稿档案并进入五步表单，补全并归档后才能办理变更；取消不会产生档案。',
      '导入库建档',
      {
        type: 'warning',
        confirmButtonText: '建档并去补全',
        cancelButtonText: '暂不建档',
      },
    )
  } catch {
    return
  }

  await handleMigrateImported(item)
}

function selectRow(row: DisplayRow): void {
  if (row.isImported && row.imported) {
    void handleImportedRow(row.imported)
    return
  }
  if (isNarrow.value) detailDrawerVisible.value = true
  void loadDetail(row.applicationId)
}

function handleSearch(): void {
  page.value = 1
  void load()
  void loadImported()
}

function handleReset(): void {
  keyword.value = ''
  town.value = ''
  classification.value = ''
  page.value = 1
  importedItems.value = []
  importedError.value = ''
  void load()
}

function handlePageChange(value: number): void {
  page.value = value
  void load()
}

function handleSizeChange(value: number): void {
  pageSize.value = value
  page.value = 1
  void load()
}

function closeDetail(): void {
  detailDrawerVisible.value = false
  selectedId.value = null
  detail.value = null
  history.value = []
  detailError.value = ''
}

function requireDetail(): ChangeManagementDetail | null {
  if (!detail.value) {
    ElMessage.warning('请先选择一户在享保障对象')
    return null
  }
  return detail.value
}

/**
 * 导入库未补全档案前置：不允许直接办理成员/户主/停保变更，先引导到补全表单。
 * 与桌面 ChangeViewModel.NeedsCompletionAsync 同口径（服务端已返回 completionRequired 并兜底拒绝）。
 */
function ensureCompletionDone(current: ChangeManagementDetail): boolean {
  if (!current.completionRequired) return true
  ElMessage.warning('该档案为导入库未补全档案，请先完成数据补全后再办理变更')
  void router.push({
    path: `/applications/${current.applicationId}/edit`,
    query: { returnTo: LIST_PATH },
  })
  return false
}

function goHeadChange(): void {
  const current = requireDetail()
  if (!current || !ensureCompletionDone(current)) return
  void router.push(`${LIST_PATH}/head/${current.applicationId}`)
}

function goHouseholdDeath(): void {
  const current = requireDetail()
  if (!current || !ensureCompletionDone(current)) return
  void router.push(`${LIST_PATH}/death/${current.applicationId}`)
}

function goGraceConfirm(): void {
  const current = requireDetail()
  if (!current) return
  void router.push(`${LIST_PATH}/grace/${current.applicationId}`)
}

/**
 * 家庭成员变更（桌面 NavigateToMemberChangeAsync）：复用五步申请表单 `mode=member-change`，
 * 锁 Step1 户主、Step2 增删成员、Step3 经济可调，提交时由服务端单事务重算经济并重新认定、
 * 停旧建新。准入（在保、家庭人数 > 1、CHANGE_MANAGE）由表单页 GET ?mode= 服务端判定。
 */
function openMemberChange(): void {
  const current = requireDetail()
  if (!current) return
  if (!ensureCompletionDone(current)) return
  if (!current.canManage) {
    ElMessage.warning('当前账号无「办理信息变更」权限（CHANGE_MANAGE），不能办理家庭成员变更')
    return
  }
  void router.push({
    path: `/applications/${current.applicationId}/edit`,
    query: { mode: 'member-change', returnTo: LIST_PATH },
  })
}

async function handleEconomicReview(): Promise<void> {
  const current = requireDetail()
  if (!current) return

  try {
    await ElMessageBox.confirm(
      '经济状况复核将在五步申请表单中完成：第 1/2 步锁定，第 3 经济、第 4 调查、第 5 认定可编辑。' +
        '提交后由服务端比对旧值判定分类/保障金/停保是否变化 → 停旧建新。是否前往？',
      '经济状况复核',
      {
        type: 'warning',
        confirmButtonText: '前往复核',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  void router.push({
    path: `/applications/${current.applicationId}/edit`,
    query: { mode: 'review', returnTo: LIST_PATH },
  })
}

/**
 * 两个变更入口模式（桌面 NavigateToFamilyCorrectionAsync / NavigateToEditFamilyInfoAsync）。
 * 不做前端预检：准入（状态闸 + 家庭信息修正的「当前复核周期」校验）在表单页 GET ?mode= 由
 * 服务端判定并回显桌面同款文案，避免这里再抄一份规则、两处口径漂移。
 */
function goToChangeEntryMode(mode: 'family-correction' | 'edit-family-info'): void {
  const current = requireDetail()
  if (!current) return

  void router.push({
    path: `/applications/${current.applicationId}/edit`,
    query: { mode, returnTo: LIST_PATH },
  })
}

function handleFamilyCorrection(): void {
  goToChangeEntryMode('family-correction')
}

function handleEditFamilyInfo(): void {
  goToChangeEntryMode('edit-family-info')
}

/**
 * 整户停保（户籍迁出）：全家迁出本县 → 只停旧档、不建新档。
 * 与核验停止**同一条服务端链路**，理由 / change_type / reason_type 由服务端参数化；
 * `change_category=NULL`（不入《增减员调整表》——整户停保是档案级事件，人随档案一起退出，
 * 月报走「停保汇总表」）。停保后由「恢复保障」无损逆向。
 */
async function handleHouseholdMoveOutStop(): Promise<void> {
  const current = requireDetail()
  if (!current || !ensureCompletionDone(current)) return

  try {
    await ElMessageBox.confirm(
      `确定以「户籍迁出本县」为由停止 ${current.applicantName} 的整户保障？` +
        '停止后档案转为已停保，分类与保障金不变，可通过「恢复保障」恢复。',
      '整户停保（户籍迁出）',
      {
        type: 'warning',
        confirmButtonText: '停止保障',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  actionBusy.value = true
  try {
    const result = await submitHouseholdMoveOutStop(current.applicationId, { stopDate: null })
    ElMessage.success(
      result.triggeredStop
        ? '整户停保完成（户籍迁出），本户已停止保障'
        : '整户停保已登记，请查看变更历史确认结果',
    )
    closeDetail()
    await Promise.all([load(), loadImported()])
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '整户停保（户籍迁出）失败'))
  } finally {
    actionBusy.value = false
  }
}

async function handleVerifyStop(): Promise<void> {
  const current = requireDetail()
  if (!current || !ensureCompletionDone(current)) return

  try {
    await ElMessageBox.confirm(
      `确定以「拒绝配合核验工作」为由停止 ${current.applicantName} 的保障？停止后档案转为已停保，分类与保障金不变，本次不会建立新档案。`,
      '核验停止',
      {
        type: 'warning',
        confirmButtonText: '停止保障',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  actionBusy.value = true
  try {
    const result = await submitVerifyStop(current.applicationId, { stopDate: null })
    ElMessage.success(
      result.triggeredStop
        ? '已停止保障（拒绝配合核验工作）。'
        : '核验停止已办理，请查看变更历史确认结果。',
    )
    closeDetail()
    await Promise.all([load(), loadImported()])
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '核验停止失败'))
  } finally {
    actionBusy.value = false
  }
}

/** 恢复保障：核验停止的逆操作，仅对已停保档案开放（面板按钮已按 isStopped 门控）。 */
async function handleResumeGuarantee(): Promise<void> {
  const current = requireDetail()
  if (!current) return

  if (!current.isStopped) {
    ElMessage.warning('该档案当前非已停保状态，无需恢复保障')
    return
  }

  try {
    await ElMessageBox.confirm(
      '确定将该档案恢复为在保？恢复后可继续办理变更业务。',
      '恢复保障',
      {
        type: 'warning',
        confirmButtonText: '确定',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  actionBusy.value = true
  try {
    const resumed = await submitResumeGuarantee(current.applicationId)
    // 分类护栏（桌面 ChangeViewModel.cs:1163-1168）：归档终结停保的档案恢复后分类仍是停保类，
    // 不重新认定会出现「在保但分类为停保类」的脏口径 → 明确引导先办经济状况复核。
    ElMessage.success(
      resumed.needEconomicReview
        ? '恢复成功。该档案原判定不合格，请接着办理「经济状况复核」重新认定分类后再调整待遇。'
        : '恢复保障成功，档案已恢复为在保，可继续办理变更业务。',
    )
    // 与核验停止不同：恢复后档案重新回到在享列表，详情保持打开并刷新状态徽标
    await Promise.all([load(), loadImported()])
    const id = selectedId.value
    if (id) {
      await loadDetail(id)
    }
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '恢复保障失败'))
  } finally {
    actionBusy.value = false
  }
}

onMounted(() => {
  const rawKeyword = Array.isArray(route.query.keyword)
    ? route.query.keyword[0]
    : route.query.keyword
  if (typeof rawKeyword === 'string' && rawKeyword.trim()) {
    keyword.value = rawKeyword.trim()
  }
  void loadFilters()
  void load()
  void loadDeathChangeTasks()
  const rawId = Array.isArray(route.query.applicationId)
    ? route.query.applicationId[0]
    : route.query.applicationId
  const applicationId = Number(rawId)
  if (Number.isFinite(applicationId) && applicationId > 0) {
    void loadDetail(applicationId)
  }
})

/** 刷新：列表与死亡待变更任务一起重取。 */
function handleRefresh(): void {
  void load()
  void loadImported()
  void loadDeathChangeTasks()
}
</script>

<template>
  <div class="nc-page change-page">
    <NcPageHeader
      title="保障对象动态管理"
      description="在享保障对象检索、家庭成员增减、户主变更、户主死亡、渐退确认与核验停止。所有写操作均由服务端 Core 判定并落库。"
    >
      <template #actions>
        <el-button :icon="Refresh" :loading="loading" @click="handleRefresh()">刷新</el-button>
      </template>
    </NcPageHeader>

    <div class="summary">
      <NcStat label="在享保障对象" :value="totalCount" tone="ink" compact />
      <NcStat label="本页户数" :value="displayRows.length" tone="pine" compact />
      <NcStat label="本页渐退期户" :value="pageGraceCount" tone="amber" compact />
      <NcStat label="当前页" :value="`${page} / ${displayTotalPages}`" tone="seal" compact />
    </div>

    <!-- 死亡变更待办（对齐桌面 ChangePage 任务卡片）：无任务 / 无 CHANGE_MANAGE / 加载失败均不显示 -->
    <NcCard
      v-if="deathTasks.length > 0"
      class="death-task-card"
      :title="deathTaskTitle"
      subtitle="户主→死亡变更；成员→本页减员"
    >
      <ul class="death-task-list">
        <li v-for="task in deathTasks" :key="task.id" class="death-task">
          <div class="death-task__main">
            <strong>死者：{{ task.deceasedName || '—' }}</strong>
            <span class="death-task__domain">{{ task.domainLabel || task.domain }}</span>
            <small class="death-task__id">{{ task.deceasedIdCard || '—' }}</small>
          </div>
          <el-button
            size="small"
            type="primary"
            plain
            :disabled="actionBusy"
            @click="handleDeathChange(task)"
          >
            去处理
          </el-button>
        </li>
      </ul>
    </NcCard>

    <NcCard padding="none" class="filter-card">
      <form class="filter-bar" @submit.prevent="handleSearch">
        <el-input
          v-model="keyword"
          class="filter-search"
          clearable
          :prefix-icon="Search"
          placeholder="搜索户主姓名 / 身份证号"
          @clear="handleSearch"
        />
        <el-select v-model="town" class="filter-select" clearable placeholder="乡镇（街道）">
          <el-option
            v-for="option in filters?.towns ?? []"
            :key="option"
            :label="option"
            :value="option"
          />
        </el-select>
        <el-select
          v-model="classification"
          class="filter-select filter-select--wide"
          clearable
          placeholder="保障分类"
        >
          <el-option
            v-for="option in filters?.classifications ?? []"
            :key="option.code"
            :label="option.name"
            :value="option.code"
          />
        </el-select>
        <div class="filter-actions">
          <el-button type="primary" :icon="Search" native-type="submit" :loading="loading">
            查询
          </el-button>
          <el-button v-if="hasFilters" text native-type="button" @click="handleReset">
            重置
          </el-button>
        </div>
      </form>
    </NcCard>

    <el-alert
      v-if="filtersError"
      class="load-error"
      type="warning"
      :title="filtersError"
      :closable="false"
      show-icon
    >
      <el-button link type="primary" @click="loadFilters()">重新加载选项</el-button>
    </el-alert>

    <el-alert
      v-if="loadError"
      class="load-error"
      type="error"
      :title="loadError"
      :closable="false"
      show-icon
    >
      <el-button link type="primary" @click="load()">重新加载</el-button>
    </el-alert>

    <div class="workspace" :class="{ 'is-narrow': isNarrow }">
      <NcCard
        :title="listScope === 'stopped' ? '已停保对象' : '在享对象'"
        :subtitle="listSubtitle"
        padding="none"
        class="list-card"
      >
        <template #actions>
          <!-- 「已停保」是恢复保障（核验停止 / 整户停保的逆操作）的唯一入口：
               默认列表只列 Approved/Completed，停保档进不来。 -->
          <el-radio-group v-model="listScope" size="small" @change="handleScopeChange">
            <el-radio-button value="active">在享</el-radio-button>
            <el-radio-button value="stopped">已停保</el-radio-button>
          </el-radio-group>
        </template>
        <div v-loading="(loading && items.length > 0) || importedLoading" class="list-area">
          <el-skeleton
            v-if="(loading || importedLoading) && displayRows.length === 0"
            :rows="6"
            animated
            class="list-skeleton"
          />

          <template v-else-if="displayRows.length > 0">
            <el-alert
              v-if="importedError"
              class="imported-error"
              type="warning"
              :title="importedError"
              :closable="false"
              show-icon
            >
              <el-button link type="primary" @click="loadImported()">重新检索</el-button>
            </el-alert>

            <el-alert
              v-if="hiddenStoppedHint"
              class="imported-error"
              type="info"
              :title="hiddenStoppedHint"
              :closable="false"
              show-icon
            />

            <el-table
              v-if="!isNarrow"
              :data="displayRows"
              :row-key="rowKeyFor"
              class="change-table"
              :row-class-name="rowClassName"
              @row-click="selectRow"
            >
              <!-- 列宽合计 810px：1920 屏下左列约 960px 可完整放下；
                   更窄的屏由 fixed="right" 保证「操作」列始终可见，不被 overflow:hidden 裁掉。 -->
              <el-table-column label="户主" min-width="104">
                <template #default="{ row }">
                  <div class="person-cell">
                    <strong>{{ row.applicantName || '—' }}</strong>
                    <small v-if="row.isImported">
                      {{ row.imported?.sourceDisplay }} · {{ row.statusText }}
                    </small>
                    <small v-else>{{ row.applicationNo || '—' }}</small>
                  </div>
                </template>
              </el-table-column>

              <el-table-column label="身份证（脱敏）" min-width="126">
                <template #default="{ row }">
                  <span class="mono">{{ row.applicantIdCardMasked || '—' }}</span>
                </template>
              </el-table-column>

              <el-table-column label="保障分类" min-width="132">
                <template #default="{ row }">
                  <span class="classification">{{ row.classificationName || '—' }}</span>
                </template>
              </el-table-column>

              <el-table-column label="乡镇 / 村" min-width="120">
                <template #default="{ row }">
                  <span
                    v-if="row.isImported"
                    class="ellipsis"
                    :title="row.imported?.address"
                  >
                    {{ row.imported?.address || '—' }}
                  </span>
                  <span
                    v-else
                    class="ellipsis"
                    :title="[row.town, row.village].filter(Boolean).join(' / ')"
                  >
                    {{ [row.town, row.village].filter(Boolean).join(' / ') || '—' }}
                  </span>
                </template>
              </el-table-column>

              <el-table-column label="人数" width="58" align="right">
                <template #default="{ row }">{{ row.familySize || '—' }}</template>
              </el-table-column>

              <el-table-column label="保障金（元/月）" width="106" align="right">
                <template #default="{ row }">
                  <span class="mono">
                    {{ row.isImported
                      ? (row.totalGuaranteeAmount ? formatMoney(row.totalGuaranteeAmount) : '—')
                      : formatMoney(row.totalGuaranteeAmount) }}
                  </span>
                </template>
              </el-table-column>

              <el-table-column label="渐退期" width="92">
                <template #default="{ row }">
                  <span
                    v-if="!row.isImported && row.gracePeriodEndDate"
                    class="grace"
                    :class="{ 'is-expired': (row.graceDaysLeft ?? 0) < 0 }"
                  >
                    {{ graceDaysText(row.graceDaysLeft) }}
                  </span>
                  <span v-else class="muted">—</span>
                </template>
              </el-table-column>

              <el-table-column label="状态" width="76">
                <template #default="{ row }">
                  <span
                    class="status"
                    :class="{ 'is-pending': row.status === 'ImportedPending' }"
                  >
                    {{ row.statusText || row.status }}
                  </span>
                </template>
              </el-table-column>

              <!-- fixed="right"：窄屏下列宽合计超出左栏时，操作列钉在右侧不被裁掉 -->
              <el-table-column label="操作" width="96" align="right" fixed="right">
                <template #default="{ row }">
                  <el-button
                    v-if="row.isImported && !row.imported?.existingApplicationId"
                    link
                    type="primary"
                    :loading="importingKey === `${row.imported?.sourceTable}#${row.imported?.sourceId}`"
                    @click.stop="handleImportedRow(row.imported as ImportedArchiveItem)"
                  >
                    建档并补全
                  </el-button>
                  <el-button
                    v-else-if="
                      row.isImported && row.imported?.existingApplicationStatus === 'Draft'
                    "
                    link
                    type="primary"
                    @click.stop="handleImportedRow(row.imported as ImportedArchiveItem)"
                  >
                    继续补全
                  </el-button>
                  <el-button v-else link type="primary" @click.stop="selectRow(row as DisplayRow)">
                    查看
                  </el-button>
                </template>
              </el-table-column>
            </el-table>

            <div v-else class="change-cards">
              <article
                v-for="row in displayRows"
                :key="rowKeyFor(row)"
                class="change-card"
                role="button"
                tabindex="0"
                @click="selectRow(row)"
                @keydown.enter="selectRow(row)"
              >
                <header class="change-card__head">
                  <div>
                    <strong>{{ row.applicantName || '—' }}</strong>
                    <span v-if="row.isImported">{{ row.imported?.sourceDisplay }}</span>
                    <span v-else>{{ row.applicationNo || '—' }}</span>
                  </div>
                  <span class="status" :class="{ 'is-pending': row.status === 'ImportedPending' }">
                    {{ row.statusText || row.status }}
                  </span>
                </header>
                <p class="change-card__id">{{ row.applicantIdCardMasked || '—' }}</p>
                <p class="change-card__class">{{ row.classificationName || '—' }}</p>
                <div class="change-card__grid">
                  <div>
                    <span>家庭人数</span>
                    <strong>{{ row.familySize || '—' }} 人</strong>
                  </div>
                  <div>
                    <span>保障金（元/月）</span>
                    <strong class="mono">{{ formatMoney(row.totalGuaranteeAmount) }}</strong>
                  </div>
                  <div>
                    <span>渐退期</span>
                    <strong v-if="!row.isImported && row.gracePeriodEndDate" class="grace">
                      {{ graceDaysText(row.graceDaysLeft) }}
                    </strong>
                    <strong v-else class="muted">—</strong>
                  </div>
                  <div>
                    <span>{{ row.isImported ? '地址' : '乡镇 / 村' }}</span>
                    <strong class="ellipsis">
                      {{ row.isImported
                        ? (row.imported?.address || '—')
                        : ([row.town, row.village].filter(Boolean).join(' / ') || '—') }}
                    </strong>
                  </div>
                </div>
                <div
                  v-if="
                    row.isImported &&
                    (!row.imported?.existingApplicationId ||
                      row.imported?.existingApplicationStatus === 'Draft')
                  "
                  class="change-card__action"
                >
                  <el-button
                    size="small"
                    type="primary"
                    :loading="importingKey === `${row.imported?.sourceTable}#${row.imported?.sourceId}`"
                    @click.stop="handleImportedRow(row.imported as ImportedArchiveItem)"
                  >
                    {{ row.imported?.existingApplicationId ? '继续补全' : '建档并补全' }}
                  </el-button>
                </div>
              </article>
            </div>
          </template>

          <div v-else-if="!loading && !importedLoading && !loadError" class="empty-wrap">
            <el-empty :description="emptyDescription">
              <el-button v-if="hasFilters" :icon="Refresh" @click="handleReset">清除筛选</el-button>
            </el-empty>
          </div>
        </div>

        <template #footer>
          <div v-if="items.length > 0" class="pagination">
            <span class="pagination-note">第 {{ page }} / {{ displayTotalPages }} 页 · 共 {{ totalCount }} 户</span>
            <el-pagination
              :current-page="page"
              :page-size="pageSize"
              :page-sizes="[10, 20, 50]"
              :total="totalCount"
              :layout="paginationLayout"
              :pager-count="isNarrow ? 5 : 7"
              :small="isNarrow"
              background
              @current-change="handlePageChange"
              @size-change="handleSizeChange"
            />
          </div>
        </template>
      </NcCard>

      <div v-if="!isNarrow" class="detail-column">
        <NcCard title="选中户详情" padding="md" class="detail-card">
          <el-skeleton v-if="detailLoading && !detail" :rows="8" animated />
          <el-alert
            v-else-if="detailError"
            type="error"
            :title="detailError"
            :closable="false"
            show-icon
          >
            <el-button
              v-if="selectedId"
              link
              type="primary"
              @click="selectedId && loadDetail(selectedId)"
            >
              重新加载
            </el-button>
          </el-alert>
          <ChangeDetailPanel
            v-else-if="detail"
            :detail="detail"
            :history="history"
            :history-loading="historyLoading"
            :busy="actionBusy"
            @economic-review="handleEconomicReview"
            @family-correction="handleFamilyCorrection"
            @edit-family-info="handleEditFamilyInfo"
            @member-change="openMemberChange"
            @head-change="goHeadChange"
            @household-death="goHouseholdDeath"
            @grace-confirm="goGraceConfirm"
            @verify-stop="handleVerifyStop"
            @household-move-out-stop="handleHouseholdMoveOutStop"
            @resume-guarantee="handleResumeGuarantee"
            @close="closeDetail"
          />
          <el-empty v-else :image-size="60" description="选择左侧一户查看成员、分类、保障金与本月办理情况" />
        </NcCard>
      </div>
    </div>

    <el-drawer
      v-model="detailDrawerVisible"
      title="选中户详情"
      size="94%"
      append-to-body
      destroy-on-close
    >
      <el-skeleton v-if="detailLoading && !detail" :rows="9" animated />
      <el-alert
        v-else-if="detailError"
        type="error"
        :title="detailError"
        :closable="false"
        show-icon
      />
      <ChangeDetailPanel
        v-else-if="detail"
        :detail="detail"
        :history="history"
        :history-loading="historyLoading"
        :busy="actionBusy"
        show-close
        @economic-review="handleEconomicReview"
        @family-correction="handleFamilyCorrection"
        @edit-family-info="handleEditFamilyInfo"
        @member-change="openMemberChange"
        @head-change="goHeadChange"
        @household-death="goHouseholdDeath"
        @grace-confirm="goGraceConfirm"
        @verify-stop="handleVerifyStop"
        @household-move-out-stop="handleHouseholdMoveOutStop"
        @resume-guarantee="handleResumeGuarantee"
        @close="detailDrawerVisible = false"
      />
    </el-drawer>

  </div>
</template>

<style scoped>
.change-page {
  display: flex;
  flex-direction: column;
  gap: 15px;
  min-height: 100%;
}

.summary {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 10px;
}

.filter-card {
  overflow: hidden;
}

.imported-error {
  margin-bottom: 10px;
}

/* ── 死亡变更待办卡片（桌面 ChangePage 任务卡同构） ───────────── */
.death-task-card :deep(.nc-card__body) {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.death-task-list {
  display: flex;
  flex-direction: column;
  gap: 7px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.death-task {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 9px 11px;
  border: 1px solid var(--nc-line-faint);
  background-color: var(--nc-paper-soft);
}

.death-task__main {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 4px 10px;
  min-width: 0;
}

.death-task__main strong {
  color: var(--nc-ink);
  font-size: var(--nc-text-sm);
  font-weight: 600;
}

.death-task__domain {
  color: var(--nc-seal);
  font-size: var(--nc-text-xs);
  font-weight: 600;
}

.death-task__id {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: 10px;
}

.death-task .el-button {
  flex: none;
}

.status.is-pending {
  color: var(--nc-amber, #9a6b00);
}

.change-card__action {
  margin-top: 10px;
  display: flex;
  justify-content: flex-end;
}

.filter-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
  padding: 14px 16px;
}

.filter-search {
  flex: 1 1 260px;
  max-width: 400px;
}

.filter-select {
  flex: 0 1 180px;
}

.filter-select--wide {
  flex-basis: 220px;
}

.filter-actions {
  display: flex;
  flex: none;
  gap: 8px;
  margin-left: auto;
}

.load-error {
  margin: 0;
}

.workspace {
  display: grid;
  grid-template-columns: minmax(0, 1.45fr) minmax(360px, 1fr);
  grid-template-rows: minmax(0, 1fr);
  align-items: stretch;
  gap: 15px;
  flex: 1;
  min-height: 0;
}

.workspace.is-narrow {
  grid-template-columns: minmax(0, 1fr);
}

.list-card {
  overflow: hidden;
  display: flex;
  flex-direction: column;
  min-height: 0;
}

.list-card :deep(.nc-card__body) {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-height: 0;
}

.list-card :deep(.nc-card__foot) {
  margin-top: 0;
  padding-top: 0;
  border-top: none;
}

.list-area {
  min-height: 220px;
  flex: 1;
  min-width: 0;
}

.list-skeleton {
  padding: 22px;
}

.change-table {
  width: 100%;
}

.change-table :deep(.el-table__row) {
  cursor: pointer;
}

.change-table :deep(.el-table__row.is-selected) {
  background-color: var(--nc-amber-soft);
}

.person-cell {
  display: flex;
  flex-direction: column;
  gap: 1px;
  min-width: 0;
}

.person-cell strong {
  color: var(--nc-ink);
  font-size: 13px;
  font-weight: 600;
}

.person-cell small {
  overflow: hidden;
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: 10px;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mono {
  color: var(--nc-ink-2);
  font-family: var(--nc-font-mono);
  font-size: var(--nc-text-sm);
  white-space: nowrap;
}

.classification {
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
}

.ellipsis {
  display: block;
  overflow: hidden;
  color: var(--nc-muted);
  font-size: var(--nc-text-sm);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.grace {
  color: var(--nc-amber);
  font-family: var(--nc-font-mono);
  font-size: var(--nc-text-sm);
  font-weight: 600;
  white-space: nowrap;
}

.grace.is-expired {
  color: var(--nc-seal);
}

.muted {
  color: var(--nc-muted);
}

.status {
  display: inline-flex;
  padding: 1px 7px;
  border: 1px solid rgba(16, 185, 129, 0.3);
  background-color: var(--nc-pine-soft);
  color: var(--nc-pine-dark);
  font-size: var(--nc-text-xs);
  font-weight: 600;
  white-space: nowrap;
}

.change-cards {
  display: grid;
  gap: 10px;
  padding: 10px;
}

.change-card {
  padding: 13px 14px;
  border: 1px solid var(--nc-line);
  background-color: var(--nc-paper-soft);
  cursor: pointer;
  transition:
    border-color var(--nc-transition),
    box-shadow var(--nc-transition);
}

.change-card:hover {
  border-color: var(--nc-line-strong);
  box-shadow: var(--nc-shadow-sm);
}

.change-card:focus-visible {
  outline: 2px solid var(--nc-seal);
  outline-offset: 1px;
}

.change-card__head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
}

.change-card__head > div {
  display: flex;
  align-items: baseline;
  gap: 8px;
  min-width: 0;
}

.change-card__head strong {
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-lg);
  font-weight: 700;
}

.change-card__head span {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: 10px;
}

.change-card__id,
.change-card__class {
  margin-top: 3px;
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.change-card__class {
  color: rgb(33, 89, 138);
  font-weight: 600;
}

.change-card__grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px 12px;
  margin-top: 10px;
  padding-top: 9px;
  border-top: 1px solid var(--nc-line-faint);
}

.change-card__grid div {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.change-card__grid span {
  color: var(--nc-muted);
  font-size: 10px;
}

.change-card__grid strong {
  overflow: hidden;
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.detail-column {
  min-width: 0;
  min-height: 0;
}

.detail-card {
  position: sticky;
  top: 16px;
  max-height: calc(100vh - 120px);
  overflow-y: auto;
}

.empty-wrap {
  padding: 10px 8px;
}

.pagination {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 12px 16px;
  border-top: 1px solid var(--nc-line-faint);
}

.pagination-note {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: var(--nc-text-xs);
}

@media (max-width: 1240px) {
  .summary {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (max-width: 767px) {
  .filter-bar {
    padding: 12px;
  }

  .filter-search,
  .filter-select,
  .filter-select--wide {
    flex: 1 1 100%;
    max-width: none;
  }

  .filter-actions {
    flex: 1 1 100%;
    margin-left: 0;
  }

  .filter-actions .el-button {
    flex: 1;
  }

  .pagination {
    justify-content: center;
    padding: 12px;
  }

  .pagination-note {
    width: 100%;
    text-align: center;
  }
}
</style>
