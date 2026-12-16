<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { ArrowLeft, Delete, Document, Printer, Refresh } from '@element-plus/icons-vue'
import {
  classifyApplication,
  createApplicationForm,
  deleteApplication,
  getApplicationForm,
  isFullApplicationForm,
  previewMemberChangeClassification,
  previewReviewClassification,
  updateApplicationForm,
  type ApplicationFormMode,
} from '@/api/applicationForm'
import { getErrorMessage } from '@/api/http'
import { completeRemoteAssistance } from '@/api/remoteAssistance'
import { useAuthStore } from '@/stores/auth'
import {
  getChangeManagementFilters,
  getEconomicReviewSnapshot,
  submitEconomicReview as submitEconomicReviewApi,
  submitMemberChange,
} from '@/api/changeManagement'
import type {
  ChangeManagementFilters,
  EconomicReviewSnapshot,
  MemberAddRequest,
  MemberChangeRequest,
  MemberRemoveRequest,
} from '@/types/changeManagement'
import SourceFieldPanel from './form/SourceFieldPanel.vue'
import Step1Basic from './form/Step1Basic.vue'
import Step2Members from './form/Step2Members.vue'
import Step3Economy from './form/Step3Economy.vue'
import Step4Survey from './form/Step4Survey.vue'
import Step5Classification from './form/Step5Classification.vue'
import VisitRecords from './form/VisitRecords.vue'
import { cloneForm, createHeadMember, normalizeForm } from './form/formModel'
import {
  createEmptyForm,
  type ApplicationFormMember,
  type ApplicationFormModel,
  type ApplicationFormSupporter,
} from './form/types'
import { normalizeIdCard, validateBasic } from './form/validation'

interface FormStep {
  value: number
  label: string
}

const STEPS: FormStep[] = [
  { value: 1, label: '基本信息' },
  { value: 2, label: '家庭成员' },
  { value: 3, label: '经济状况' },
  { value: 4, label: '入户调查' },
  { value: 5, label: '分类认定' },
]

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

const form = ref<ApplicationFormModel>(createEmptyForm())
const loading = ref(false)
const loadError = ref('')
const saving = ref(false)
const classifying = ref(false)
const submitting = ref(false)
/** 异地协助办结中（终态不可回退）。 */
const completing = ref(false)
/**
 * 本次保存是否完成了数据补全（服务端同事务推进状态为已审批在保 + 删导入库源行）。
 * 补全完成后必须回动态管理页、**不进档案制作**——补全是把历史在享档案补进当前库，不是新办业务。
 */
const completionCompleted = ref(false)
const actionError = ref('')

/**
 * 名册加载快照（按身份证，共同生活块与赡养块分开）——桌面 `_loadedMemberEntities` 同口径。
 * 变更入口模式保存前用它检出增员/减员/身份类型变更，决定是否接管为家庭成员变更；
 * 每次加载表单与每次保存成功后刷新（保存后表单即库内状态）。
 */
const rosterSnapshot = ref<RosterSnapshot>({
  shared: new Map(),
  support: new Map(),
  hasBaseline: false,
})

/** 家庭成员变更模式：逐人增/减员原因登记（桌面 _addedMemberReasons / _removedMemberEntries）。 */
interface MemberChangeReasonDraft {
  reasonCode: string
  reasonName: string
  eventDate: string
  eventTime?: string | null
  remark?: string | null
}
let addedMemberReasons = new WeakMap<object, MemberChangeReasonDraft>()
const removedMemberReasons = new Map<number, MemberChangeReasonDraft>()
const memberChangeFilters = ref<ChangeManagementFilters | null>(null)

function resetMemberChangeReasons(): void {
  addedMemberReasons = new WeakMap<object, MemberChangeReasonDraft>()
  removedMemberReasons.clear()
}

function handleMemberAddedWithReason(payload: {
  member: object
  reason: MemberChangeReasonDraft
}): void {
  addedMemberReasons.set(payload.member, payload.reason)
}

function handleMemberRemovedWithReason(payload: {
  memberId: number
  reason: MemberChangeReasonDraft
}): void {
  removedMemberReasons.set(payload.memberId, payload.reason)
}

async function loadMemberChangeFilters(): Promise<void> {
  if (!isMemberChangeRequest.value) return
  try {
    memberChangeFilters.value = await getChangeManagementFilters()
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '成员变更原因选项加载失败'))
  }
}

let loadTicket = 0
/** 新建保存后跳编辑地址时，跳过路由监听触发的一次重新加载，避免覆盖后续分类结果。 */
let skipNextRouteLoad = false

const rawId = computed(() => {
  const value = route.params.id
  return Array.isArray(value) ? (value[0] ?? '') : (value ?? '')
})

const isNew = computed(
  () => !rawId.value || rawId.value === 'new' || route.path.replace(/\/+$/, '').endsWith('/new'),
)

const applicationId = computed(() => (isNew.value ? 0 : Number(rawId.value) || 0))

/** 异地协助列表路径（新增/编辑/返回都落在这里，不走业务申请工作流）。 */
const REMOTE_LIST_PATH = '/social-assistance/remote-assistance'

/**
 * 异地协助模式：路由 `meta.applicationType === 'RemoteAssistance'`。
 * 复用同一套五步表单（与桌面复用 `ApplicationFormPage` + `FormOperationMode.RemoteAssistance` 对称），
 * 仅出口不同——「提交归档」换成「办结」，并强制保存 applicationType。
 */
const isRemoteAssistance = computed(
  () => String(route.meta.applicationType ?? '') === 'RemoteAssistance',
)

const assetCheckId = computed(() => {
  const value = route.query.assetCheckId
  const text = Array.isArray(value) ? (value[0] ?? '') : (value ?? '')
  return text.trim()
})

/**
 * 来源页返回地址（如动态管理 `/social-assistance/change-management`）。
 * 只接受站内绝对路径，避免被当成开放重定向；缺失或非法时回落业务申请工作流。
 */
const returnTo = computed(() => {
  const value = route.query.returnTo
  const text = Array.isArray(value) ? (value[0] ?? '') : (value ?? '')
  return text.startsWith('/') ? text : ''
})

/** 动态管理/渐退期「经济复核」入口：Web 端 Review 模式尚未开放，页面显式提示，避免静默只读。 */
const isReviewRequest = computed(() => {
  const value = route.query.mode
  const text = Array.isArray(value) ? (value[0] ?? '') : (value ?? '')
  return text === 'review'
})

/** 动态管理「家庭信息修正」入口（桌面 `FormOperationMode.ReviewWithFamilyCorrection`）。 */
const isFamilyCorrectionRequest = computed(() => {
  const value = route.query.mode
  const text = Array.isArray(value) ? (value[0] ?? '') : (value ?? '')
  return text === 'family-correction'
})

/** 动态管理「编辑家庭信息」入口（桌面 `FormOperationMode.EditFamilyInfo`）。 */
const isEditFamilyInfoRequest = computed(() => {
  const value = route.query.mode
  const text = Array.isArray(value) ? (value[0] ?? '') : (value ?? '')
  return text === 'edit-family-info'
})

/** 动态管理「家庭成员变更」入口（桌面 `FormOperationMode.MemberChange`）。 */
const isMemberChangeRequest = computed(() => {
  const value = route.query.mode
  const text = Array.isArray(value) ? (value[0] ?? '') : (value ?? '')
  return text === 'member-change'
})

/**
 * 随请求带给服务端的入口模式（GET / 保存 / 分类判定共用；普通编辑为 undefined）。
 * 服务端按白名单校验，并据此放行「已审批档案直接保存 / 判定」与家庭信息修正的周期准入。
 */
const requestMode = computed<ApplicationFormMode | undefined>(() => {
  if (isReviewRequest.value) return 'review'
  if (isFamilyCorrectionRequest.value) return 'family-correction'
  if (isEditFamilyInfoRequest.value) return 'edit-family-info'
  if (isMemberChangeRequest.value) return 'member-change'
  return undefined
})

const currentStep = computed(() => form.value.currentStep)
const basicIssues = computed(() => validateBasic(form.value.basic))
const step1Valid = computed(() => basicIssues.value.length === 0)
/** 编辑模式下必须等 GET 成功后再允许保存，避免把空表单 POST 成新申请。 */
const formReady = computed(
  () => isNew.value || (form.value.id > 0 && form.value.id === applicationId.value),
)

/** 草稿可编辑；已提交等状态按旧版“查看”模式处理，仅隐藏编辑动作，步骤仍可回看。 */
const isViewMode = computed(() => {
  if (isNew.value) return false
  // 异地协助：RemoteAssistanceDraft 可编辑，RemoteAssistanceCompleted 才是终态只读。
  if (isRemoteAssistance.value) return form.value.status === 'RemoteAssistanceCompleted'
  return !!form.value.status && form.value.status !== 'Draft'
})
/**
 * 数据补全模式（导入建档且未补全）：分类与保障金是建档时带过来的历史在享值，
 * **不因经济数据变动而重算**。服务端 ClassifyAsync 也会拒一次，前端只负责禁用与提示。
 */
const completionRequired = computed(() => Boolean(form.value.completionRequired))

/**
 * 家庭信息修正 / 编辑家庭信息（两个变更入口模式）共用同一套锁定矩阵，
 * 差别只有服务端准入（是否限当前经济复核周期）与横幅文案。
 *
 * ⚠️ 桌面 `ChangeViewModel.ResolveChangeEntryModeAsync`：导入建档且未补全的档案
 * 走变更入口时会被换成 **Completion 补全模式**，故 `completionRequired` 为真时本标记必须为假
 * ——横幅、锁定矩阵与保存文案全部回落补全分支。
 * 另：新建页（`/applications/new`）带 mode 参数没有意义，直接忽略，避免锁死空白表单。
 */
const isChangeEntryRequest = computed(
  () =>
    !isNew.value &&
    (isFamilyCorrectionRequest.value ||
      isEditFamilyInfoRequest.value ||
      isMemberChangeRequest.value) &&
    !completionRequired.value,
)

/**
 * 骨架只读（顶栏按钮、来源面板、放弃/提交等）：非草稿或复核入口。
 * ⚠️ 经济复核 / 家庭信息修正 / 编辑家庭信息的档案本身就是「已审批」→ isViewMode 恒为 true，
 * 因此**不能**用本值一刀切判步骤只读，步骤必须走 isStepReadonly 按步豁免：
 * 复核只放行「保存 / 提交复核」（骨架仍只读），两个变更入口模式整表可编辑（桌面 IsEditable=true）。
 */
const isReadonly = computed(
  () => (isViewMode.value && !isChangeEntryRequest.value) || isReviewRequest.value,
)

/** 非复核、非变更入口的只读：查看模式才禁用 Step3 经济 / Step4 调查。 */
const isPlainReadonly = computed(
  () => isViewMode.value && !isReviewRequest.value && !isChangeEntryRequest.value,
)

/**
 * 保存按钮文案 / 提示。
 *
 * 桌面 `IsSaveDraftVisible = !IsCompletionMode && …` 在补全模式下是**隐藏**该按钮的，
 * Web 端不照抄：`nextStep()` 不自动保存，`persist()` 只有「保存草稿 / 分类判定 / 提交归档 /
 * 提交复核」四个调用点，而补全模式的分类判定又被锁死 —— 隐藏后补全过程将**没有任何保存路径**，
 * 刷新一次就丢进度。故改为降级文案：补全模式叫「保存」（补的是进度，不是草稿）。
 *
 * 两个变更入口模式同理：桌面隐藏「保存草稿」、只在「提交」时整单落库，Web 端按经济复核的
 * 先例降级为「保存」——Step5 分类判定与提交都会先 persist，且用户中途刷新需要可保存。
 */
const saveButtonLabel = computed(() =>
  isRemoteAssistance.value ||
  isReviewRequest.value ||
  isChangeEntryRequest.value ||
  completionRequired.value
    ? '保存'
    : '保存草稿',
)

const saveButtonTitle = computed(() => {
  if (isRemoteAssistance.value) return '保存异地协助进度（办结前必须保存）'
  if (isReviewRequest.value) return '保存经济数据（提交复核前必须保存）'
  if (completionRequired.value) return '保存补全进度'
  if (isChangeEntryRequest.value) {
    if (isMemberChangeRequest.value) {
      return '提交家庭成员变更：先在第 2 步增删成员、第 3 步调整经济，由服务端重算收入并重新认定'
    }
    return isFamilyCorrectionRequest.value
      ? '保存家庭信息修正进度（状态保持已审批，不降级为草稿）'
      : '保存编辑进度（状态保持已审批，不降级为草稿）'
  }
  return '保存草稿'
})

/**
 * 某一步在当前模式下是否只读 —— 对齐桌面 `ApplicationFormViewModel`：
 * - 经济复核（Review）：**锁 Step1 户主 / Step2 家庭成员**，放行 Step3 经济 / Step4 调查 / Step5 认定
 *   （`IsStep1Editable` / `IsStep2Editable`；`IsEconomyEditable` 含 Review）
 * - 家庭信息修正 / 编辑家庭信息：**五步全放行**（桌面 `IsStep1Editable` / `IsStep2Editable` /
 *   `IsEconomyEditable` 对这两个模式恒为 true，`IsClassificationLocked` 因 IsChangeMode 解锁），
 *   仅 Step1 的申请人姓名 / 身份证号单独锁（`IsApplicantIdentityLocked`，见下传给 Step1 的 prop）
 * - 其余：查看模式整表只读，草稿可编辑。
 *
 * ⚠️ Step5 在复核中可判定，会覆写 classification_result + total_guarantee_amount；
 * 因此「覆写前旧值」必须在服务端持久化（见 economic-review/snapshot），否则刷新页面后
 * 重抓到的已是覆写后值，needRebuild 恒判「无变化」→ 该停旧建新的不停。
 */
function isStepReadonly(step: number): boolean {
  if (isReviewRequest.value) return step <= 2
  if (isMemberChangeRequest.value && !completionRequired.value) return step === 1
  if (isChangeEntryRequest.value) return false
  return isViewMode.value
}

/** 变更入口横幅文案：家庭成员变更逐字对齐桌面 ModeBannerText，其余两个同前。 */
const changeEntryNoticeTitle = computed(() => {
  if (isMemberChangeRequest.value) return '家庭成员变更模式'
  return isFamilyCorrectionRequest.value ? '家庭信息修正模式' : '编辑家庭信息模式'
})

const changeEntryNoticeText = computed(() => {
  if (isMemberChangeRequest.value) {
    return '可增减家庭成员并调整经济，重新认定后旧档案停用、生成新档案'
  }
  return isFamilyCorrectionRequest.value
    ? '可修正家庭信息并重新认定（户主姓名/身份证锁定）'
    : '可编辑家庭信息（户主姓名/身份证锁定）'
})

/** 复核横幅状态（el-alert 的 description 会被 #default 覆盖，故统一走 computed）。 */
const reviewNoticeType = computed<'warning' | 'error'>(() =>
  reviewSnapshot.value || reviewLoading.value ? 'warning' : 'error',
)

const reviewNoticeTitle = computed(() =>
  reviewLoading.value
    ? '经济复核：正在固化覆写前旧值快照…'
    : reviewSnapshot.value
      ? '经济复核（停旧建新）'
      : '经济复核旧值快照加载失败',
)

const reviewNoticeText = computed(() => {
  if (reviewLoading.value) {
    return '快照必须在分类判定落库之前取，加载完成前请勿操作。'
  }
  if (!reviewSnapshot.value) {
    return '无法取得覆写前旧值，继续操作会导致复核误判「无变化」。请刷新重试。'
  }
  return (
    '第 1/2 步（户主、家庭成员）只读；第 3 经济、第 4 调查、第 5 认定可编辑——与 PC 端一致。' +
    '分类在提交时由服务端统一重算：分类、保障金或停保任一变化即停旧建新生成新档案。'
  )
})

const modeLabel = computed(() => {
  if (isRemoteAssistance.value) return isReadonly.value ? '已办结' : '办理中'
  if (isReviewRequest.value) return '经济复核'
  if (isChangeEntryRequest.value) {
    if (isMemberChangeRequest.value) return '家庭成员变更'
    return isFamilyCorrectionRequest.value ? '家庭信息修正' : '编辑家庭信息'
  }
  return isReadonly.value ? '查看' : '编辑'
})
const statusLabel = computed(() => {
  if (isRemoteAssistance.value) {
    if (form.value.status === 'RemoteAssistanceCompleted') return '异地协助已办结'
    if (form.value.status === 'RemoteAssistanceDraft') return '异地协助办理中'
    // 新建未保存：与列表口径一致，不显示「草稿」。
    if (isNew.value) return '异地协助办理中'
  }
  if (form.value.statusText) return form.value.statusText
  if (!form.value.status || form.value.status === 'Draft') return '草稿'
  return form.value.status
})
const canDelete = computed(
  () =>
    !isNew.value &&
    form.value.id > 0 &&
    !isReadonly.value &&
    (form.value.status === 'Draft' ||
      form.value.status === 'RemoteAssistanceDraft' ||
      !form.value.status),
)

/** 提交前置：必须已有分类判定结果。 */
const hasClassification = computed(
  () =>
    Boolean(
      (form.value.classification.classificationResult ?? '').trim() ||
        (form.value.classification.classificationText ?? '').trim(),
    ),
)

/** 已完成的步骤可回看；向前切换要求第 1 步基本信息通过校验。 */
function canEnterStep(step: number): boolean {
  if (step === 1) return true
  if (step <= currentStep.value) return true
  return step1Valid.value
}

function applyForm(data: ApplicationFormModel): void {
  const normalized = normalizeForm(data)
  if (!normalized.id && form.value.id) normalized.id = form.value.id
  if (!normalized.applicationNo && form.value.applicationNo) {
    normalized.applicationNo = form.value.applicationNo
  }
  form.value = normalized
  // 加载/分类回填即刷新名册快照：接管链的增减检测必须以最新库内状态为基准。
  refreshRosterSnapshot()
  resetMemberChangeReasons()
}

async function loadForm(): Promise<void> {
  const ticket = ++loadTicket
  actionError.value = ''
  loadError.value = ''

  if (isNew.value) {
    const empty = createEmptyForm()
    if (isRemoteAssistance.value) {
      // 异地协助：业务类型与状态从一开始就按远程口径，避免保存前显示「草稿」。
      empty.applicationType = 'RemoteAssistance'
      empty.status = 'RemoteAssistanceDraft'
      empty.statusText = '异地协助办理中'
      // 默认值对齐桌面 SetDefaultValues：调查日=今天、调查人=当前登录人、机构=所属机构。
      empty.survey.surveyDate = todayString()
      empty.survey.surveyorName = auth.displayName === '未登录' ? '' : auth.displayName
      empty.survey.surveyorOrganization = auth.user?.organizationName ?? ''
    }
    empty.members = [createHeadMember(empty.basic)]
    form.value = empty
    // 新建页清空名册基准：残留上一份档案的快照会在后续保存里误判增减。
    refreshRosterSnapshot()
    loading.value = false
    return
  }

  if (!applicationId.value) {
    loading.value = false
    loadError.value = '缺少申请编号，无法加载表单'
    return
  }

  loading.value = true
  try {
    const data = await getApplicationForm(applicationId.value, requestMode.value)
    if (ticket !== loadTicket) return
    applyForm(data)
    if (!form.value.id) form.value.id = applicationId.value
    // 补全模式：初始步骤直奔第 5 步分类认定（桌面 `CurrentStep = Completion ? 5`）——
    // 补全的主要工作就是核对导入数据后确认分类，服务端已锁判定，这里只是省掉逐级点过去。
    if (form.value.completionRequired && !isReviewRequest.value) {
      form.value.currentStep = 5
    }
    // 家庭成员变更模式：桌面 Initialization 把 UI 归位到第 2 步（从家庭成员开始）。
    if (isMemberChangeRequest.value && !completionRequired.value) {
      form.value.currentStep = 2
    } else if (isChangeEntryRequest.value) {
      // 变更入口模式（家庭信息修正 / 编辑家庭信息）：桌面 Initialization 把 UI 归位到第 1 步
      // （从户主信息开始）；数据库 current_step 保持原值，由 persist() 写回时省略该列。
      form.value.currentStep = 1
    }
    // 复核模式：表单加载成功即固化旧值快照（必须早于任何分类判定/经济覆写）
    if (isReviewRequest.value) void loadReviewSnapshot()
  } catch (error) {
    if (ticket !== loadTicket) return
    loadError.value = getErrorMessage(error, '表单加载失败')
  } finally {
    if (ticket === loadTicket) loading.value = false
  }
}

/** 新建后切到编辑地址，避免刷新时回到空白表单。 */
function moveToEditRoute(id: number): void {
  if (!id) return
  const registered = router.getRoutes().some((record) => record.path.includes('/:id/edit'))
  if (!registered) return
  skipNextRouteLoad = true
  void router.replace(
    isRemoteAssistance.value ? `${REMOTE_LIST_PATH}/${id}/edit` : `/applications/${id}/edit`,
  )
}

/** 保存结果：memberChangeTakeover=true 表示本次已转入成员变更接管链（提示与收尾导航在其内部完成）。 */
interface PersistResult {
  id: number
  memberChangeTakeover: boolean
}

/**
 * 补全模式的关键字段未补全提醒 —— 桌面 `BuildCompletionReminder` 同款
 * （`ValidationAndSubmit.cs:841-862`）：只看「值为空」，**导入库已带出的默认值不算缺失**。
 * 返回 null 表示已补全、不弹。
 */
function buildCompletionReminder(): string | null {
  const missing: string[] = []
  const basic = form.value.basic
  if (!String(basic.ethnicity ?? '').trim()) missing.push('民族')
  if (!String(basic.healthStatus ?? '').trim()) missing.push('健康状况')

  const economy = form.value.economy
  const hasIncome = [
    economy.workIncome,
    economy.businessIncome,
    economy.transferIncome,
    economy.otherIncome,
  ].some((value) => Number(value ?? 0) > 0)
  if (!hasIncome) missing.push('经济分项收入')

  if (!String(basic.town ?? '').trim() || !String(basic.village ?? '').trim()) {
    missing.push('地区（乡镇/村）')
  }

  if (missing.length === 0) return null
  return `以下关键信息尚未补全：${missing.join('、')}。\n\n可点击「返回补全」继续完善，或「继续保存」暂时保留当前数据。`
}

/** 保存草稿，返回结果对象；updateRoute=false 时由调用方接管跳转。 */
async function persist(options: { updateRoute?: boolean } = {}): Promise<PersistResult> {
  if (!formReady.value) {
    throw new Error('表单尚未加载完成，请刷新后重试')
  }

  completionCompleted.value = false

  const creating = form.value.id <= 0

  // 补全模式：保存**前**提醒仍未补全的关键字段 —— 桌面 ValidationAndSubmit.cs:478-488
  // 「不阻断，仅提醒」：点「继续保存」照常保存，点「返回补全」中止且**不写任何数据**。
  // 放在 persist 单一收口点，保存草稿 / 分类判定 / 提交 / 提交复核四条路径都覆盖。
  if (completionRequired.value && !creating) {
    const reminder = buildCompletionReminder()
    if (reminder) {
      try {
        await ElMessageBox.confirm(reminder, '数据补全提醒', {
          confirmButtonText: '继续保存',
          cancelButtonText: '返回补全',
          type: 'warning',
        })
      } catch {
        throw new CompletionReminderCancelledError()
      }
    }
  }

  const payload = cloneForm(form.value)
  // 异地协助：新建必须带业务类型，服务端据此置 RemoteAssistanceDraft；
  // 更新时服务端忽略该列，带上无害（与旧 RemoteAssistanceFormView 口径一致）。
  if (isRemoteAssistance.value) payload.applicationType = 'RemoteAssistance'
  // 变更入口模式：第 1 步的 UI 归位只是导航（桌面 Initialization 同款），
  // current_step 是归档口径列（5=待归档 / 6=已归档），桌面「数据库 current_step 保持原值由保存时写回」
  // ——省略该字段即不写这一列，避免把已审批档案的步骤进度改写成 1。
  if (isChangeEntryRequest.value) Reflect.deleteProperty(payload, 'currentStep')

  // 变更入口模式：名册结构变化 → 接管为家庭成员变更（对齐桌面 TryTakeOverMemberChangeAsync，
  // 桌面在 ExecuteSaveAsync L503 于普通保存前调用）。二次确认/调用/新档落单/导航全在此完成；
  // 用户取消则抛 MemberChangeCancelledError 中止本次保存（不写任何数据）。
  // 仅已进入保障（Approved/Completed）的档案才接管：草稿/异地协助没有旧档案可停
  //（状态机禁止 Draft→Stopped），成员增减属于普通编辑——与服务端守卫（草稿不接管）
  // 及桌面 MemberChangeTakeoverPolicy 三侧同口径。
  const inForceStatus = form.value.status === 'Approved' || form.value.status === 'Completed'
  if (isChangeEntryRequest.value && !creating && inForceStatus) {
    // 用未克隆的响应式表单做检测：新增成员的逐人原因挂在原始行对象上（WeakMap）。
    const structural = detectRosterStructuralChange(form.value)
    if (structural) {
      await executeMemberChangeTakeover(structural, payload)
      return { id: form.value.id, memberChangeTakeover: true }
    }
    if (isMemberChangeRequest.value) {
      // 桌面 ExecuteMemberChangeSaveAsync 首道校验：成员变更模式必须检出结构变化。
      throw new Error('未检测到家庭成员变化（增员、减员或身份类型变更），无需执行成员变更')
    }
  }

  const result = creating
    ? await createApplicationForm(payload)
    : await updateApplicationForm(form.value.id, payload, requestMode.value)

  if (result.id) form.value.id = result.id
  if (result.applicationNo) form.value.applicationNo = result.applicationNo
  if (result.status) form.value.status = result.status
  if (result.statusText) form.value.statusText = result.statusText
  if (result.updatedAt) form.value.updatedAt = result.updatedAt
  completionCompleted.value = Boolean(result.completionCompleted)
  if (creating && !result.status) {
    form.value.status = isRemoteAssistance.value ? 'RemoteAssistanceDraft' : 'Draft'
    form.value.statusText = isRemoteAssistance.value ? '异地协助办理中' : '草稿'
  }

  if (creating && options.updateRoute !== false) moveToEditRoute(form.value.id)
  // 保存成功 = 表单已与库内一致：刷新名册快照（草稿态的成员/赡养人增减走这里——
  // 草稿不接管；变更入口模式的结构增减已在上方转入接管链，不会走到这里）。
  refreshRosterSnapshot()
  return { id: form.value.id, memberChangeTakeover: false }
}

/**
 * 补全完成后的去向：回动态管理页（桌面补全分支 PopAsync 返回变更页，
 * **不进档案制作**）——补全是把历史在享档案补进当前库，不是新办业务。
 * `returnTo` 优先（建档时从动态管理带过来），否则回落动态管理列表。
 */
async function backAfterCompletion(): Promise<void> {
  const target = returnTo.value || '/social-assistance/change-management'
  await router.replace(target)
}

async function saveDraft(): Promise<void> {
  if (saving.value) return
  saving.value = true
  actionError.value = ''
  try {
    const saved = await persist()
    if (saved.memberChangeTakeover) return
    if (completionCompleted.value) {
      ElMessage.success('数据补全完成：档案已转为在保，纳入时间保持原值，导入库数据已清理')
      await backAfterCompletion()
      return
    }
    ElMessage.success(saveButtonLabel.value === '保存' ? '已保存' : '草稿已保存')
  } catch (error) {
    if (error instanceof MemberChangeCancelledError || error instanceof CompletionReminderCancelledError) {
      ElMessage.warning(error.message)
      return
    }
    actionError.value = getErrorMessage(error, `${saveButtonLabel.value}失败`)
    ElMessage.error(actionError.value)
  } finally {
    saving.value = false
  }
}

function goToStep(step: number): void {
  if (step === currentStep.value) return
  if (!canEnterStep(step)) {
    ElMessage.warning(basicIssues.value[0]?.message ?? '请先完善第 1 步基本信息')
    if (currentStep.value !== 1) form.value.currentStep = 1
    return
  }
  form.value.currentStep = step
}

function prevStep(): void {
  if (currentStep.value <= 1) return
  form.value.currentStep -= 1
}

function nextStep(): void {
  if (currentStep.value >= 5) return
  if (currentStep.value === 1 && !step1Valid.value) {
    ElMessage.warning(basicIssues.value[0]?.message ?? '请先完善基本信息')
    return
  }
  form.value.currentStep += 1
}

/** 先保存再分类认定，兼容接口返回完整表单或仅 classification。 */
async function handleClassify(): Promise<void> {
  // 复核模式 Step5 为只读（分类改由提交复核时 Core 统一重算，避免把旧值快照冲掉），
  // 因此这里仍按 isReadonly 闸门；查看模式同样禁用。
  if (isReadonly.value || classifying.value || submitting.value) return
  classifying.value = true
  actionError.value = ''
  try {
    if (isMemberChangeRequest.value && !completionRequired.value) {
      // 成员变更模式（桌面 DetermineClassificationAsync 内存判定同语义）：
      // 只按表单当前成员/赡养人/经济试算并回填界面，不落库、不写旧档。
      if (form.value.id <= 0) throw new Error('表单尚未加载完成，无法分类判定')
      const payload = cloneForm(form.value)
      Reflect.deleteProperty(payload, 'currentStep')
      const preview = await previewMemberChangeClassification(form.value.id, payload)
      form.value.classification = preview.classification
      if (preview.economy) form.value.economy = preview.economy
      form.value.currentStep = 5
      ElMessage.success('分类判定试算完成（未落库，提交家庭成员变更时统一生效）')
      return
    }

    if (isReviewRequest.value) {
      // 复核模式 Step5 分类判定：事务内试算后回滚，不修改旧档（最终提交复核时才生成新档并停旧档）
      if (form.value.id <= 0) throw new Error('表单尚未加载完成，无法分类判定')
      const payload = cloneForm(form.value)
      Reflect.deleteProperty(payload, 'currentStep')
      const preview = await previewReviewClassification(form.value.id, payload)
      form.value.classification = preview.classification
      if (preview.economy) form.value.economy = preview.economy
      form.value.currentStep = 5
      ElMessage.success('分类判定试算完成（未落库，提交经济复核时统一生效）')
      return
    }

    const saved = await persist()
    if (saved.memberChangeTakeover) return
    if (form.value.id <= 0) throw new Error('保存后未取得申请编号，无法分类认定')

    const result = await classifyApplication(form.value.id, cloneForm(form.value), requestMode.value)
    if (isFullApplicationForm(result)) {
      applyForm(result)
    } else {
      form.value.classification = { ...form.value.classification, ...result }
    }
    form.value.currentStep = 5
    ElMessage.success('分类认定已完成')
  } catch (error) {
    if (error instanceof MemberChangeCancelledError || error instanceof CompletionReminderCancelledError) {
      ElMessage.warning(error.message)
      return
    }
    actionError.value = getErrorMessage(error, '分类认定失败')
    ElMessage.error(actionError.value)
  } finally {
    classifying.value = false
  }
}

/** 提交（旧版语义）：仅保存草稿，随后进入档案制作，由档案制作页完成归档。 */
async function handleGoArchive(): Promise<void> {
  if (isReadonly.value || submitting.value || classifying.value) return

  // 家庭成员变更模式由成员变更链路统一重新认定，不要求先做 Step5 分类判定（桌面同款跳过 ValidateStep5）。
  if (!hasClassification.value && !isMemberChangeRequest.value) {
    ElMessage.warning('请先完成分类判定')
    return
  }

  // 成员变更模式（桌面 ExecuteMemberChangeSaveAsync 首道校验）：变更原因必填（独立字段）。
  if (
    isMemberChangeRequest.value &&
    !completionRequired.value &&
    !memberChangeReason.value.trim()
  ) {
    ElMessage.warning('请填写本次变更原因')
    return
  }

  submitting.value = true
  actionError.value = ''
  try {
    const saved = await persist({ updateRoute: false })
    if (saved.memberChangeTakeover) return
    if (completionCompleted.value) {
      // 补全完成：回动态管理，不进档案制作（桌面补全分支同款，ValidationAndSubmit.cs:545-564）
      ElMessage.success('数据补全完成：档案已转为在保，纳入时间保持原值，导入库数据已清理')
      await backAfterCompletion()
      return
    }
    if (form.value.id <= 0) throw new Error('保存后未取得申请编号，无法进入档案制作')
    ElMessage.success('已保存，正在进入档案制作')
    await router.push({
      path: '/archives/production',
      query: {
        applicationId: String(form.value.id),
        // 透传来源页，档案制作中心的「返回」才能一路回到动态管理
        ...(returnTo.value ? { returnTo: returnTo.value } : {}),
      },
    })
  } catch (error) {
    if (error instanceof MemberChangeCancelledError || error instanceof CompletionReminderCancelledError) {
      ElMessage.warning(error.message)
      return
    }
    actionError.value = getErrorMessage(error, '保存申请失败')
    ElMessage.error(actionError.value)
  } finally {
    submitting.value = false
  }
}

/* ───────────── 异地协助：办结 / 出文书（替代「提交 → 档案制作」） ───────────── */

/**
 * 办结异地协助：先保存（办结前必须落库），再置终态 RemoteAssistanceCompleted。
 * 与桌面 `CompleteRemoteAssistanceCommand` 同口径；办结后整表只读，仅可出文书。
 */
async function handleCompleteRemote(): Promise<void> {
  if (completing.value || saving.value || isReadonly.value) return

  if (!formReady.value) {
    ElMessage.warning('表单尚未加载完成，请刷新后重试')
    return
  }

  const label = form.value.basic.applicantName || form.value.applicationNo || form.value.id
  try {
    await ElMessageBox.confirm(
      `确定办结「${label}」的异地协助吗？办结后不可再编辑。`,
      '确认办结',
      { type: 'warning', confirmButtonText: '确认办结', cancelButtonText: '取消' },
    )
  } catch {
    return
  }

  completing.value = true
  actionError.value = ''
  try {
    const saved = await persist({ updateRoute: false })
    if (saved.memberChangeTakeover) return
    if (form.value.id <= 0) throw new Error('保存后未取得申请编号，无法办结')

    const result = await completeRemoteAssistance(form.value.id)
    form.value.status = result.status || 'RemoteAssistanceCompleted'
    form.value.statusText = '异地协助已办结'
    ElMessage.success('异地协助已办结')
  } catch (error) {
    if (
      error instanceof MemberChangeCancelledError ||
      error instanceof CompletionReminderCancelledError
    ) {
      ElMessage.warning(error.message)
      return
    }
    actionError.value = getErrorMessage(error, '办结失败')
    ElMessage.error(actionError.value)
  } finally {
    completing.value = false
  }
}

/** 出文书：只出《入户调查表》《邻里访问调查表》两张异地协助文书（与桌面 TemplateDocTypeFilter 一致）。 */
function openRemoteDocuments(): void {
  if (form.value.id <= 0) {
    ElMessage.warning('请先保存记录后再出文书')
    return
  }
  void router.push({
    path: '/archives/output',
    query: {
      businessType: 'FamilyApplication',
      businessId: String(form.value.id),
      docTypes: '入户调查,邻里访问',
    },
  })
}

async function handleDelete(): Promise<void> {
  if (form.value.id <= 0) return

  try {
    await ElMessageBox.confirm(
      isRemoteAssistance.value
        ? `确定删除异地协助记录「${form.value.applicationNo || form.value.id}」吗？删除后不可恢复。`
        : `确定删除申请「${form.value.applicationNo || form.value.id}」吗？删除后不可恢复。`,
      isRemoteAssistance.value ? '删除记录' : '删除申请',
      {
        type: 'error',
        confirmButtonText: '删除',
        cancelButtonText: '取消',
        confirmButtonClass: 'el-button--danger',
      },
    )
  } catch {
    return
  }

  try {
    await deleteApplication(form.value.id)
    ElMessage.success(isRemoteAssistance.value ? '记录已删除' : '申请已删除')
    await router.push(isRemoteAssistance.value ? REMOTE_LIST_PATH : '/applications')
  } catch (error) {
    actionError.value = getErrorMessage(error, '删除申请失败')
    ElMessage.error(actionError.value)
  }
}

function backToWorkflow(): void {
  // 异地协助固定回协助列表；其余入口优先 returnTo（动态管理等），否则回落业务申请工作流。
  if (isRemoteAssistance.value) {
    void router.push(REMOTE_LIST_PATH)
    return
  }
  void router.push(returnTo.value || '/applications')
}

/** 旧版 Head 返回键与底部“放弃申请”同义：确认后离开，未保存内容丢弃。 */
async function handleAbandon(): Promise<void> {
  // 查看/复核模式没有可丢弃的录入内容，直接返回，避免出现“放弃办理”误导确认。
  if (isReadonly.value) {
    backToWorkflow()
    return
  }
  try {
    await ElMessageBox.confirm(
      '确定要放弃本次办理吗？已录入但未保存的信息将会丢失。',
      '放弃办理',
      {
        type: 'warning',
        confirmButtonText: '放弃办理',
        cancelButtonText: '继续填写',
      },
    )
  } catch {
    return
  }
  backToWorkflow()
}

function reload(): void {
  void loadForm()
}

/* ───────────────── 经济复核（Review 模式 · 停旧建新） ───────────────── */

/**
 * 加载时刻固化的「覆写前旧值」快照。
 * 必须在任何分类判定/经济覆写之前取——Web 的 classify 是独立端点且会先落库，
 * 提交时再读库拿到的「旧值」已是覆写后值（见 EconomicReviewContext.Old* 注释）。
 */
const reviewSnapshot = ref<EconomicReviewSnapshot | null>(null)
const reviewLoading = ref(false)
/** 复核事由（写入 change_records.change_reason）。 */
const reviewReason = ref('')
/** 家庭成员变更模式独立「本次变更原因」（不再复用 Step4 原因详情，避免覆盖/污染调查表）。 */
const memberChangeReason = ref('')

async function loadReviewSnapshot(): Promise<void> {
  if (!applicationId.value || !isReviewRequest.value) return
  reviewLoading.value = true
  try {
    reviewSnapshot.value = await getEconomicReviewSnapshot(applicationId.value)
  } catch (error) {
    actionError.value = getErrorMessage(error, '经济复核旧值快照加载失败')
    ElMessage.error(actionError.value)
  } finally {
    reviewLoading.value = false
  }
}

/**
 * 提交经济复核：先把 Step3 经济写回档案（服务端 New* 读的是档案现值），
 * 再回传加载时刻的旧值快照，由 Core 判定分类/保障金/停保是否变化 → 停旧建新。
 */
async function submitEconomicReview(): Promise<void> {
  if (submitting.value || saving.value || classifying.value) return

  if (!reviewSnapshot.value) {
    ElMessage.warning('复核旧值快照尚未加载，请刷新页面后重试')
    return
  }
  if (!formReady.value) {
    ElMessage.warning('表单尚未加载完成，请刷新后重试')
    return
  }

  submitting.value = true
  actionError.value = ''
  try {
    // 先把当前经济数据写回档案——服务端 New* 从档案现值读，不由前端传
    await persist({ updateRoute: false })

    const result = await submitEconomicReviewApi(form.value.id, {
      reviewReason: reviewReason.value.trim() || null,
      old: reviewSnapshot.value,
    })

    if (result.rebuilt && result.newApplicationId > 0) {
      ElMessage.success(
        `经济复核完成：${result.oldClassificationName} → ${result.newClassificationName}，已停旧建新生成新档案`,
      )
      // 对齐桌面 ExecuteReviewSaveAsync:1023-1029：重建后直接进档案制作（标题「经济复核」）
      await router.push({
        path: '/archives/production',
        query: {
          businessType: 'EconomicReview',
          businessId: String(result.newApplicationId),
          title: '经济复核',
          ...(returnTo.value ? { returnTo: returnTo.value } : {}),
        },
      })
      return
    }

    // 对齐桌面 L989-993：未生成新档案 → 提示后返回动态管理变更页
    ElMessage.success('经济复核完成：分类与保障金无变化，未生成新档案')
    if (returnTo.value) {
      await router.push(returnTo.value)
    } else {
      await loadForm()
    }
  } catch (error) {
    actionError.value = getErrorMessage(error, '经济复核失败')
    ElMessage.error(actionError.value)
  } finally {
    submitting.value = false
  }
}

/* ───────────── 成员增减接管（对齐桌面 TryTakeOverMemberChangeAsync） ───────────── */

/** 名册快照行引用（以身份证为键的比对基准）。 */
interface RosterRowRef {
  id: number
  name: string
}

interface RosterSnapshot {
  shared: Map<string, RosterRowRef>
  support: Map<string, RosterRowRef>
  /**
   * 加载基准是否存在：库内至少一行成员/赡养行（含户主行）——桌面
   * `_loadedMemberEntities.Count > 0` 同口径。户主单人户**有**基准（户主行不入
   * 比对集合但计入行数），否则单人户新增成员/赡养人会被普通保存原地写进在保档案。
   */
  hasBaseline: boolean
}

/**
 * 赡养人行全量字段：types.ts 的 ApplicationFormSupporter 只建模展示子集，
 * 费用/人员类型等由后端 DTO 追加（与 Step2Members.SupporterRow 同构）。
 * 接管链构造赡养增员请求时按此局部类型读取；旧数据缺字段为 undefined，按空值处理。
 */
type SupporterAddRow = ApplicationFormSupporter & {
  personType?: string | null
  phone?: string | null
  healthStatus?: string | null
  supportMonths?: number | null
  supporterFamilySize?: number | null
}

/**
 * 结构变化检测结果：只含名册增减与身份类型变更——既有成员的属性修改（婚姻/健康状况等）
 * 不接管，否则任何小改动都会造出新档案（桌面同口径注释见 TryTakeOverMemberChangeAsync）。
 * 共同生活块与赡养块（Support 行）一起判：赡养行的增/减同样必须走接管链，
 * 不允许原地写进在保档案（服务端 ApplicationFormService.DetectRosterStructuralChangeAsync
 * 与桌面 TryTakeOverMemberChangeAsync 三侧同步修改）。
 */
interface RosterStructuralChange {
  /** 新增共同生活成员（身份证不在加载快照内；不含"赡养→共同生活"跨块移动）。 */
  added: ApplicationFormMember[]
  /** 纯减员（不含"共同生活→赡养"跨块移动）。 */
  removed: RosterRowRef[]
  /** 身份类型变更：共同生活→赡养（接管时按减员登记，弹窗按桌面文案单列一类）。 */
  categoryOut: RosterRowRef[]
  /** 身份类型变更：赡养抚养扶养→共同生活（同为身份变更，单事务可办理）。 */
  categoryIn: RosterRowRef[]
  /** 新增赡养人（身份证不在加载快照两条名册内；含未填身份证的新行——交必填校验拦截）。 */
  addedSupport: SupporterAddRow[]
  /** 纯减员赡养人（不含“赡养→共同生活”身份变更，那类进 categoryIn）。 */
  removedSupport: RosterRowRef[]
}

/** 用户在接管确认框点「取消」：中止本次保存且不写任何数据（桌面返回"已取消：普通档案未保存"）。 */
class MemberChangeCancelledError extends Error {
  constructor() {
    super('已取消：普通档案未保存')
  }
}

/** 用户在补全提醒框点「返回补全」：中止本次保存且不写任何数据（桌面返回"用户取消保存，返回继续补全"）。 */
class CompletionReminderCancelledError extends Error {
  constructor() {
    super('已取消保存，返回继续补全')
  }
}

/** 建立加载快照：身份证统一大写作键；户主行与空身份证行不参与比对（与服务端守卫同口径）。 */
function buildRosterSnapshot(source: ApplicationFormModel): RosterSnapshot {
  const shared = new Map<string, RosterRowRef>()
  const support = new Map<string, RosterRowRef>()
  for (const member of source.members) {
    const idCard = (member.idCard ?? '').trim()
    if (!idCard || member.isHouseholdHead || member.isApplicant) continue
    const key = idCard.toUpperCase()
    if (!shared.has(key)) shared.set(key, { id: member.id, name: member.name })
  }
  for (const supporter of source.supporters) {
    const idCard = (supporter.idCard ?? '').trim()
    if (!idCard) continue
    const key = idCard.toUpperCase()
    if (!support.has(key)) support.set(key, { id: supporter.id, name: supporter.name })
  }
  // 基准 = 库内至少一行成员/赡养行（含户主行，桌面 _loadedMemberEntities.Count > 0 同口径）
  return {
    shared,
    support,
    hasBaseline: source.members.length > 0 || source.supporters.length > 0,
  }
}

function refreshRosterSnapshot(): void {
  rosterSnapshot.value = buildRosterSnapshot(form.value)
}

/**
 * 按加载快照检出本次保存的名册结构变化。
 * 口径与桌面 TryTakeOverMemberChangeAsync（ValidationAndSubmit.cs:1057）及服务端
 * ApplicationFormService.DetectRosterStructuralChangeAsync 一致——三侧必须同步修改：
 * 身份证集合比对、只判增减与身份类型变更（跨块移动），不比属性修改；
 * 无加载基准（库内一行成员/赡养行都没有）不接管。
 * 共同生活块与赡养块一起判：赡养行的增/减同样触发接管（2026-11 赡养增减接管链）。
 * 注：Web 表单的 members 只含户主 + 共同生活成员（服务端 LoadAsync 过滤赡养行），
 * 前端把 members 整块当共同生活名册、与服务端按 member_category 分流结果等价。
 */
function detectRosterStructuralChange(payload: ApplicationFormModel): RosterStructuralChange | null {
  const loaded = rosterSnapshot.value
  if (!loaded.hasBaseline) return null

  const added: ApplicationFormMember[] = []
  const currentShared = new Map<string, ApplicationFormMember>()
  for (const member of payload.members) {
    if (member.isHouseholdHead || member.isApplicant) continue
    const idCard = (member.idCard ?? '').trim()
    if (!idCard) {
      // 新增且未填身份证：计入增员，交由接管链的必填校验拦截——否则保存会静默跳过该行、增员丢失。
      // 既有空身份证行（id>0）两端都不参与比对，避免历史空行永远判成"减员"卡死保存。
      if (member.id <= 0) added.push(member)
      continue
    }
    const key = idCard.toUpperCase()
    if (!currentShared.has(key)) currentShared.set(key, member)
  }

  // 赡养块：键 → 整行（构造赡养增员请求需要全字段）；空身份证新行同样计入增员交必填校验拦截
  const currentSupport = new Map<string, SupporterAddRow>()
  const addedSupport: SupporterAddRow[] = []
  for (const raw of payload.supporters) {
    const supporter = raw as SupporterAddRow
    const idCard = (supporter.idCard ?? '').trim()
    if (!idCard) {
      if (supporter.id <= 0) addedSupport.push(supporter)
      continue
    }
    const key = idCard.toUpperCase()
    if (!currentSupport.has(key)) currentSupport.set(key, supporter)
  }

  for (const [key, member] of currentShared) {
    if (!loaded.shared.has(key) && !loaded.support.has(key)) added.push(member)
  }

  // 赡养增员：不在加载快照任一名册、且本次不同时是共同生活成员（跨块重复按共同生活增员计）
  for (const [key, supporter] of currentSupport) {
    if (loaded.support.has(key) || loaded.shared.has(key)) continue
    if (currentShared.has(key)) continue
    addedSupport.push(supporter)
  }

  const removed: RosterRowRef[] = []
  const categoryOut: RosterRowRef[] = []
  for (const [key, ref] of loaded.shared) {
    if (currentShared.has(key)) continue
    const moved = currentSupport.get(key)
    if (moved) categoryOut.push({ id: ref.id, name: moved.name })
    else removed.push(ref)
  }

  // 赡养减员：加载快照赡养名册里、本次两条名册都没有的身份证；
  // 去了共同生活名册的属身份类型变更（赡养→共同生活）→ 进 categoryIn，不在此计。
  const removedSupport: RosterRowRef[] = []
  for (const [key, ref] of loaded.support) {
    if (currentSupport.has(key) || currentShared.has(key)) continue
    removedSupport.push(ref)
  }

  const categoryIn: RosterRowRef[] = []
  for (const [key, ref] of loaded.support) {
    if (currentSupport.has(key)) continue
    const moved = currentShared.get(key)
    if (moved) categoryIn.push({ id: ref.id, name: moved.name })
  }

  if (
    added.length === 0 &&
    removed.length === 0 &&
    categoryOut.length === 0 &&
    categoryIn.length === 0 &&
    addedSupport.length === 0 &&
    removedSupport.length === 0
  ) {
    return null
  }
  return { added, removed, categoryOut, categoryIn, addedSupport, removedSupport }
}

/**
 * 弹窗正文：逐字对齐桌面 TryTakeOverMemberChangeAsync L1113-1127（只报有变化的项）。
 * 赡养行与共同生活行合并计数——桌面 addedMembers/removedMembers 本就含赡养行
 * （FamilyMembers 单集合按身份证比对），不单列赡养小计。
 */
function buildMemberChangeConfirmText(change: RosterStructuralChange): string {
  const parts: string[] = []
  const addedCount = change.added.length + change.addedSupport.length
  const removedCount = change.removed.length + change.removedSupport.length
  if (addedCount > 0) parts.push(`新增 ${addedCount} 人`)
  if (removedCount > 0) parts.push(`减少 ${removedCount} 人`)
  if (change.categoryOut.length > 0) {
    const transitions = change.categoryOut.map(
      (item) => `${item.name || '未命名'}（共同生活成员→赡养抚养扶养）`,
    )
    parts.push(`身份类型变更 ${change.categoryOut.length} 人：${transitions.join('、')}`)
  }
  if (change.categoryIn.length > 0) {
    const transitions = change.categoryIn.map(
      (item) => `${item.name || '未命名'}（赡养抚养扶养→共同生活成员）`,
    )
    parts.push(`身份类型变更 ${change.categoryIn.length} 人：${transitions.join('、')}`)
  }
  return (
    `检测到家庭成员变化（${parts.join('、')}）。` +
    '\n该操作将停止旧档案并建立新档案，是否继续？'
  )
}

/** HTML 转义（确认框走 HTML 渲染换行，姓名等用户数据必须转义，防注入）。 */
function escapeHtml(text: string): string {
  return text.replace(
    /[&<>"']/g,
    (ch) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[ch] ?? ch,
  )
}

/** 自动接管的合成理由（桌面同款 AUTO/家庭成员变更；Remark 标注来源供审计区分人工登记）。 */
const AUTO_REASON_CODE = 'AUTO'
const AUTO_REASON_NAME = '家庭成员变更'
const AUTO_REASON_REMARK = '普通保存检测到家庭成员增减，系统自动转入成员变更流程'

function todayString(): string {
  const now = new Date()
  const pad = (value: number): string => String(value).padStart(2, '0')
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`
}

/**
 * 成员增减接管执行（桌面 ExecuteMemberChangeSaveAsync 的 Web 对应）：
 * 二次确认 → 调成员变更端点（CHANGE_MANAGE 权限/数据范围/单事务全在服务端）：
 * 服务端同一事务内落整单表单（成员/赡养人/经济明细，按表单现值重算收入）→ Core 以重算后的
 * New* 重新认定分类并停旧建新 + 写逐人变更明细 → 直接进入档案制作（桌面 L1421-1431 的去向）。
 * 逐人增/减员原因：家庭成员变更模式取表单弹窗登记值，其余入口沿用桌面自动接管合成 AUTO。
 * 取消确认抛 MemberChangeCancelledError 中止保存；任何一步失败都整体回滚，不留半成品。
 */
async function executeMemberChangeTakeover(
  change: RosterStructuralChange,
  payload: ApplicationFormModel,
): Promise<void> {
  // 新增行必须填全姓名/身份证号：否则服务端会静默跳过，增员登记与人数都会丢（桌面同款兜底）。
  const blankAdded = change.added.filter(
    (member) => !member.name.trim() || !normalizeIdCard(member.idCard),
  )
  if (blankAdded.length > 0) {
    throw new Error(`有 ${blankAdded.length} 名新增成员未填写姓名或身份证号，请补全后再提交`)
  }
  const blankAddedSupport = change.addedSupport.filter(
    (row) => !(row.name ?? '').trim() || !normalizeIdCard(row.idCard),
  )
  if (blankAddedSupport.length > 0) {
    throw new Error(
      `有 ${blankAddedSupport.length} 名新增赡养人未填写姓名或身份证号，请补全后再提交`,
    )
  }

  // 二次确认仅用于「家庭信息修正 / 编辑家庭信息」的自动接管（桌面 TryTakeOverMemberChangeAsync）；
  // 家庭成员变更模式已在增删成员时逐人登记原因，提交时直接执行不再全局确认（桌面同款）。
  if (!isMemberChangeRequest.value) {
    try {
      await ElMessageBox.confirm(
        escapeHtml(buildMemberChangeConfirmText(change)).replace(/\n/g, '<br/>'),
        '家庭成员变更',
        {
          type: 'warning',
          dangerouslyUseHTMLString: true,
          confirmButtonText: '继续',
          cancelButtonText: '取消',
        },
      )
    } catch {
      throw new MemberChangeCancelledError()
    }
  }

  const autoReason = (): MemberChangeReasonDraft => ({
    reasonCode: AUTO_REASON_CODE,
    reasonName: AUTO_REASON_NAME,
    eventDate: todayString(),
    eventTime: null,
    remark: AUTO_REASON_REMARK,
  })
  const reasonForRemoved = (memberId: number): MemberChangeReasonDraft =>
    removedMemberReasons.get(memberId) ?? autoReason()
  const removalRequest = (
    item: RosterRowRef,
    memberCategory: string,
  ): MemberRemoveRequest => {
    const reason = reasonForRemoved(item.id)
    return {
      memberId: item.id,
      memberCategory,
      reasonCode: reason.reasonCode,
      reasonName: reason.reasonName,
      eventDate: reason.eventDate || todayString(),
      eventTime: reason.eventTime ?? null,
      remark: reason.remark ?? null,
    }
  }

  // 减员：共同生活行（含共同生活→赡养身份变更的旧身份行）声明 SharedLiving；
  // 赡养行（含赡养→共同生活身份变更的旧身份行）声明 Support——
  // 服务端以库内实际类别为准并与该声明比对，不符即拒。原因列表仅用于提供逐人原因，
  // 实际增/减/身份变更由服务端按名册权威推导。
  const removals: MemberRemoveRequest[] = [
    ...[...change.removed, ...change.categoryOut].map((item) =>
      removalRequest(item, 'SharedLiving'),
    ),
    ...[...change.removedSupport, ...change.categoryIn].map((item) =>
      removalRequest(item, 'Support'),
    ),
  ]
  const additions: MemberAddRequest[] = [
    ...change.added.map((member): MemberAddRequest => {
      const reason = addedMemberReasons.get(member) ?? autoReason()
      return {
        name: member.name.trim(),
        idCard: normalizeIdCard(member.idCard),
        relationshipToHead: member.relation,
        gender: member.gender || null,
        age: member.age ?? null,
        birthDate: member.birthDate || null,
        healthStatus: member.healthStatus || null,
        phone: member.phone || null,
        memberCategory: 'SharedLiving',
        reasonCode: reason.reasonCode,
        reasonName: reason.reasonName,
        eventDate: reason.eventDate || todayString(),
        remark: reason.remark ?? null,
      }
    }),
    // 赡养增员：类别显式声明 Support（服务端据此落 member_category='Support' 并写赡养列）。
    // 赡养卡无出生日期字段 → birthDate 传空，服务端按身份证回推；
    // 理由照发 AUTO（桌面自动接管同样给赡养增员合成理由，服务端 SUPPORT 侧只是豁免必填）。
    ...change.addedSupport.map(
      (row): MemberAddRequest => ({
        name: (row.name ?? '').trim(),
        idCard: normalizeIdCard(row.idCard),
        relationshipToHead: row.relation,
        gender: row.gender || null,
        age: row.age ?? null,
        birthDate: null,
        healthStatus: row.healthStatus || null,
        phone: row.phone || null,
        memberCategory: 'Support',
        personType: row.personType || null,
        monthlySupportFee: row.monthlySupportFee ?? null,
        supportMonths: row.supportMonths ?? null,
        supporterFamilySize: row.supporterFamilySize ?? null,
        isSupportAbility: row.isSupportAbility ?? true,
        reasonCode: AUTO_REASON_CODE,
        reasonName: AUTO_REASON_NAME,
        eventDate: todayString(),
        remark: AUTO_REASON_REMARK,
      }),
    ),
  ]

  // 变更原因：复用表单「原因详情」（桌面 ApplicationReasonDetail = Step4 入户调查），
  // 为空时给桌面同款默认值。
  const changeReason = isMemberChangeRequest.value
    ? memberChangeReason.value.trim()
    : (form.value.survey.applicationReasonDetail.trim() ||
       form.value.basic.applicationReasonDetail.trim() ||
       '家庭成员变更')

  const request: MemberChangeRequest = {
    changeReason,
    additions,
    removals,
    modifications: [],
    entryVersion: form.value.updatedAt ?? null,
    // 整单表单块随成员变更同事务落库并重算收入（桌面 ExecuteMemberChangeSaveAsync 同顺序）。
    // 不携带 survey：桌面成员变更事务不落入户调查表（原因本身已随 changeReason 写入变更记录）。
    form: {
      members: payload.members,
      supporters: payload.supporters,
      economy: payload.economy,
      economicDetails: payload.economicDetails,
      alimonyFamilySize: payload.alimonyFamilySize ?? null,
    },
  }
  const oldId = form.value.id
  const result = await submitMemberChange(oldId, request)
  if (!result.rebuilt || !(result.newApplicationId > 0)) {
    throw new Error('家庭成员变更未生成新档案，请稍后重试，或到动态管理的「家庭成员变更」办理')
  }
  const newId = result.newApplicationId

  ElMessage.success(`家庭成员变更已完成：旧档案已停止，新档案 #${newId} 已建立，正在进入档案制作`)
  await router.push({
    path: '/archives/production',
    query: {
      // 停旧建新后的归档必须走 EconomicReview：模板分类要含「经济复核」操作位、
      // 打印权限走 PRINT_ECONOMICREVIEW（PrintExecuteService.PrintPermissionMap 按 businessType 查）。
      // 对齐桌面 ApplicationReviewArchiveParameter(newId, 旧ID, "成员变更")
      // → ArchiveProductionViewModel.InitializeFromApplicationReviewAsync L252-255。
      // 旧档 ID 不用传：桌面那个参数本就没被消费，两边一律从 DB 的 original_application_id 读。
      businessType: 'EconomicReview',
      businessId: String(newId),
      title: '成员变更',
      ...(returnTo.value ? { returnTo: returnTo.value } : {}),
    },
  })
}

watch(
  () => route.params.id,
  (value, previous) => {
    if (value === previous) return
    if (skipNextRouteLoad) {
      skipNextRouteLoad = false
      return
    }
    void loadForm()
  },
)

onMounted(() => {
  void loadForm()
  void loadMemberChangeFilters()
})
</script>

<template>
  <div class="form-page">
    <!-- 顶部标题栏：旧版 Primary 横条 + 返回 + 图标 + 标题/副标题 + 模式状态 -->
    <header class="form-hero">
      <div class="form-hero__main">
        <el-button
          class="hero-back"
          :icon="ArrowLeft"
          circle
          :aria-label="isRemoteAssistance ? '返回异地协助列表' : returnTo ? '返回来源页' : '返回工作流'"
          :title="isRemoteAssistance ? '返回异地协助列表' : returnTo ? '返回来源页' : '返回工作流'"
          @click="handleAbandon"
        />
        <el-icon class="hero-icon" :size="34"><Document /></el-icon>
        <div class="hero-text">
          <h1 class="hero-title">
            {{ isRemoteAssistance ? '异地协助' : '低收入人口认定申请' }}
          </h1>
          <p class="hero-subtitle">
            {{
              isRemoteAssistance
                ? '入户调查 · 邻里走访 · 本地留存'
                : '家庭申请 · 信息录入 · 分类认定'
            }}
          </p>
        </div>
      </div>

      <div class="form-hero__meta">
        <span v-if="!isNew" class="hero-no">{{ form.applicationNo || `#${form.id}` }}</span>
        <span class="hero-chip">{{ statusLabel }}</span>
        <span v-if="isRemoteAssistance && form.remoteMarkerText" class="hero-chip hero-chip--marker">
          {{ form.remoteMarkerText }}
        </span>
        <span class="hero-chip hero-chip--mode">{{ modeLabel }}</span>
        <el-button
          v-if="!isNew"
          class="hero-action"
          :icon="Refresh"
          circle
          :loading="loading"
          aria-label="刷新"
          title="刷新"
          @click="reload"
        />
        <el-button
          v-if="canDelete"
          class="hero-action"
          :icon="Delete"
          circle
          aria-label="删除申请"
          title="删除申请"
          @click="handleDelete"
        />
      </div>
    </header>

    <el-alert
      v-if="isReviewRequest"
      class="review-notice"
      :type="reviewNoticeType"
      :closable="false"
      show-icon
      :title="reviewNoticeTitle"
    >
      <!-- 注意：el-alert 的 #default 会覆盖 description，状态文案必须放在插槽里 -->
      <template #default>
        <p class="review-desc">{{ reviewNoticeText }}</p>
        <div v-if="reviewSnapshot && !reviewLoading" class="review-actions">
          <el-input
            v-model="reviewReason"
            class="review-reason"
            maxlength="100"
            placeholder="复核事由（可空，默认：经济复核）"
            clearable
          />
        </div>
      </template>
    </el-alert>

    <!-- 数据补全模式：分类与保障金是建档时的历史在享值，不因经济数据变动而重算 -->
    <el-alert
      v-if="completionRequired && !isReviewRequest"
      class="review-notice"
      type="info"
      :closable="false"
      show-icon
      title="数据补全模式"
      description="本档案由导入库建档，分类与保障金为建档时的历史在享值，不因经济数据变动而重算；第 5 步分类认定与一事一议已锁定。完成数据补全后方可重新认定。"
    />

    <!-- 变更入口模式横幅（家庭成员变更 / 家庭信息修正 / 编辑家庭信息）：文案对齐桌面 ModeBannerText -->
    <el-alert
      v-if="isChangeEntryRequest"
      class="review-notice"
      type="warning"
      :closable="false"
      show-icon
      :title="changeEntryNoticeTitle"
    >
      <template #default>
        <div v-if="isMemberChangeRequest" class="review-desc">
          {{ changeEntryNoticeText }}
          <el-input
            v-model="memberChangeReason"
            maxlength="500"
            show-word-limit
            type="textarea"
            :rows="2"
            placeholder="本次变更原因（必填，写入变更记录；不改动原调查表内容）"
            style="margin-top: 8px"
          />
        </div>
        <p v-else class="review-desc">
          {{ changeEntryNoticeText }}。五步全部可编辑，第 5 步可重新认定；保存不会把档案降级为草稿，
          也不会新建档案（直接更新原档）。检测到家庭成员增减（含共同生活成员与赡养抚养扶养人、身份类型变更）时，
          保存会弹出「家庭成员变更」确认：继续即停止旧档案并建立新档案（与桌面同款接管，收入按表单现值重算后重新认定）。
        </p>
      </template>
    </el-alert>

    <!-- 步骤卡片条：旧版横向 5 卡 + 连接线 -->
    <section class="form-steps" aria-label="办理步骤">
      <div class="step-scroll">
        <div class="step-track">
          <template v-for="(step, index) in STEPS" :key="step.value">
            <button
              type="button"
              class="step-card"
              :class="{
                'is-active': currentStep === step.value,
                'is-done': currentStep > step.value,
                'is-locked': !canEnterStep(step.value),
              }"
              :aria-current="currentStep === step.value ? 'step' : undefined"
              @click="goToStep(step.value)"
            >
              <span class="step-card__no">{{ step.value }}</span>
              <span class="step-card__label">{{ step.label }}</span>
            </button>
            <span
              v-if="index < STEPS.length - 1"
              class="step-link"
              :class="{ 'is-done': currentStep > step.value }"
              aria-hidden="true"
            />
          </template>
        </div>
      </div>
    </section>

    <!-- 回访记录独立区：旧版位于五步卡之后、内容区之前，所有步骤可见；新申请不显示 -->
    <section v-if="form.id > 0 && !isRemoteAssistance" class="form-visit" aria-label="回访记录">
      <VisitRecords
        :form="form"
        :busy="saving || classifying || submitting || isReadonly"
      />
    </section>

    <!-- 内容区：左侧当前步骤 + 右侧 320px 来源数据栏 -->
    <div class="form-body" :class="{ 'form-body--remote': isRemoteAssistance }">
      <section class="form-main" aria-live="polite">
        <el-alert
          v-if="assetCheckId && isNew"
          class="asset-alert"
          type="info"
          :closable="false"
          show-icon
          :title="`本次申请关联资产核对记录 #${assetCheckId}`"
        >
          资产核对数据不会自动写入本表单，请据实录入家庭成员与经济状况。
        </el-alert>

        <el-alert
          v-if="loadError"
          class="form-alert"
          type="error"
          :title="loadError"
          :closable="false"
          show-icon
        >
          <el-button link type="primary" @click="reload">重新加载</el-button>
        </el-alert>

        <el-alert
          v-if="actionError"
          class="form-alert"
          type="error"
          :title="actionError"
          show-icon
          @close="actionError = ''"
        />

        <div v-if="loading" class="loading-card">
          <el-skeleton :rows="8" animated />
        </div>

        <template v-else>
          <Step1Basic
            v-if="currentStep === 1"
            :form="form"
            :readonly="isStepReadonly(1)"
            :non-draft-editable="isChangeEntryRequest"
            :identity-locked="isChangeEntryRequest"
            @reload="reload"
          />
          <Step2Members
            v-else-if="currentStep === 2"
            :form="form"
            :readonly="isStepReadonly(2)"
            :non-draft-editable="isChangeEntryRequest"
            :member-change-mode="isMemberChangeRequest && !completionRequired"
            :change-filters="memberChangeFilters"
            @member-added-with-reason="handleMemberAddedWithReason"
            @member-removed-with-reason="handleMemberRemovedWithReason"
          />
          <Step3Economy
            v-else-if="currentStep === 3"
            :form="form"
            :busy="saving || classifying || submitting || isPlainReadonly"
          />
          <Step4Survey
            v-else-if="currentStep === 4"
            :form="form"
            :busy="
              saving ||
              classifying ||
              submitting ||
              isPlainReadonly ||
              (isMemberChangeRequest && !completionRequired)
            "
            :date-locked="completionRequired"
          />
          <!-- 异地协助：不走分类认定，隐藏判定入口，出口是底部「办结」（与桌面 Step5 提示同口径） -->
          <el-alert
            v-else-if="isRemoteAssistance"
            type="warning"
            :closable="false"
            show-icon
            title="异地协助不走分类认定"
            description="请填写基本信息与入户调查，完成后点击底部「办结」。"
          />
          <Step5Classification
            v-else
            :form="form"
            :busy="saving || classifying || submitting"
            :readonly="isStepReadonly(5)"
            :classify-locked="completionRequired"
            :mode="requestMode"
            @classify="handleClassify"
          />
        </template>
      </section>

      <SourceFieldPanel
        v-if="!isRemoteAssistance"
        :asset-check-id="assetCheckId"
        :form="form"
        :disabled="isReadonly || loading || isChangeEntryRequest"
        @goto-step="goToStep"
      />
    </div>

    <!-- 底部按钮栏：放弃申请 / 保存 / 上一步 / 下一步 / 提交
         复核模式（mode=review）：隐藏放弃、保存改为「保存」、提交改为「提交经济复核」
         （对齐桌面 FormOperationMode.Review：锁 Step1/2，放行 Step3/4/5）
         家庭信息修正 / 编辑家庭信息：放弃照常显示（桌面 IsEditable=true）、保存降级文案为「保存」
         （桌面隐藏保存草稿，Web 需要中途保存路径）、提交走普通「提交 → 档案制作」
         （桌面 ExecuteSaveAsync 对这两个模式走普通保存，不走经济复核停旧建新） -->
    <footer class="form-actions">
      <div class="form-actions__cell">
        <el-button v-if="!isReadonly" class="action-abandon" plain @click="handleAbandon">
          {{ isRemoteAssistance ? '返回列表' : '放弃申请' }}
        </el-button>
      </div>
      <div class="form-actions__cell">
        <!-- 复核模式必须能保存：提交复核前要把 Step3 经济写回档案（服务端 New* 读档案现值） -->
        <el-button
          v-if="(!isReadonly || isReviewRequest) && !isMemberChangeRequest"
          :loading="saving"
          :disabled="classifying || submitting || completing || !formReady"
          :title="saveButtonTitle"
          @click="saveDraft"
        >
          {{ saveButtonLabel }}
        </el-button>
        <el-button
          v-if="isRemoteAssistance"
          :icon="Printer"
          :disabled="form.id <= 0 || loading"
          title="出《入户调查表》《邻里访问调查表》"
          @click="openRemoteDocuments"
        >
          出文书
        </el-button>
      </div>
      <div class="form-actions__cell">
        <el-button
          v-if="currentStep > 1"
          :disabled="saving || classifying || submitting"
          @click="prevStep"
        >
          ← 上一步
        </el-button>
      </div>
      <div class="form-actions__cell">
        <el-button
          v-if="currentStep < 5"
          type="primary"
          :disabled="saving || classifying || submitting"
          @click="nextStep"
        >
          下一步 →
        </el-button>
      </div>
      <div class="form-actions__cell form-actions__cell--submit">
        <!-- 异地协助：不走分类认定与归档，出口是「办结」；办结后仅可出文书 -->
        <template v-if="isRemoteAssistance">
          <span v-if="isReadonly" class="submit-hint readonly-note">已办结，仅可查看与出文书</span>
          <el-button
            v-else
            class="action-submit"
            type="success"
            :loading="completing"
            :disabled="saving || classifying || !formReady"
            title="保存并办结异地协助（办结后不可再编辑）"
            @click="handleCompleteRemote"
          >
            办结
          </el-button>
        </template>
        <!-- 经济复核：提交给 Core 判定是否停旧建新；与普通「提交 → 档案制作」互斥 -->
        <template v-else-if="isReviewRequest">
          <span v-if="!reviewSnapshot" class="submit-hint">
            {{ reviewLoading ? '正在固化复核旧值快照…' : '复核旧值快照未就绪，请刷新页面' }}
          </span>
          <el-button
            v-else
            class="action-submit"
            :loading="submitting"
            :disabled="saving || classifying || !formReady"
            title="保存经济数据并提交复核：分类 / 保障金 / 停保任一变化即停旧建新"
            @click="submitEconomicReview"
          >
            提交经济复核
          </el-button>
        </template>
        <template v-else>
          <span
            v-if="currentStep >= 5 && !isReadonly && !hasClassification && !isMemberChangeRequest"
            class="submit-hint"
          >
            请先完成分类判定
          </span>
          <el-button
            v-if="currentStep >= 5 && !isReadonly"
            class="action-submit"
            :loading="submitting"
            :disabled="
              saving || classifying || !formReady || (!hasClassification && !isMemberChangeRequest)
            "
            :title="
              isMemberChangeRequest
                ? '提交家庭成员变更：同一事务重算收入、重新认定并停旧建新'
                : hasClassification
                  ? '保存并进入档案制作'
                  : '请先完成分类判定'
            "
            @click="handleGoArchive"
          >
            {{ isMemberChangeRequest ? '提交家庭成员变更' : '提交' }}
          </el-button>
        </template>
      </div>
    </footer>
  </div>
</template>

<style scoped>
.form-page {
  display: flex;
  flex-direction: column;
  width: 100%;
  max-width: none;
  min-height: 100%;
  margin: 0;
  padding: 0;
  background-color: var(--nc-paper);
}

/* ── 顶部标题栏（旧版 Primary 横条） ─────────────────────────── */
.form-hero {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  padding: 12px 20px;
  border-bottom: 1px solid var(--nc-line);
  background-color: var(--nc-paper-2);
  color: var(--nc-ink);
}

.form-hero__main {
  display: flex;
  align-items: center;
  gap: 16px;
  min-width: 0;
}

.form-hero__meta {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: flex-end;
  gap: 8px;
  margin-left: auto;
}

.form-hero :deep(.hero-back.el-button) {
  flex: none;
  width: 36px;
  height: 36px;
  margin: 0;
  border-color: var(--nc-line);
  background-color: transparent;
  color: var(--nc-ink-2);
}

.form-hero :deep(.hero-back.el-button:hover) {
  border-color: var(--nc-line-strong);
  background-color: var(--nc-paper-3);
  color: var(--nc-seal);
}

.hero-icon {
  display: grid;
  flex: none;
  place-items: center;
  width: 38px;
  height: 38px;
  border-radius: 10px;
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal);
} 

.hero-text {
  min-width: 0;
}

.hero-title {
  margin: 0;
  color: var(--nc-ink);
  font-family: var(--nc-font-sans);
  font-size: 20px;
  font-weight: 700;
  line-height: 1.35;
  letter-spacing: 0;
}

.hero-subtitle {
  margin: 2px 0 0;
  color: var(--nc-muted);
  font-size: 13px;
  line-height: 1.5;
}

.hero-no {
  padding-right: 8px;
  border-right: 1px solid var(--nc-line);
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: 12px;
  line-height: 1.5;
  white-space: nowrap;
}

.hero-chip {
  flex: none;
  padding: 5px 12px;
  border: 0;
  border-radius: 999px;
  background-color: var(--nc-paper-3);
  color: var(--nc-ink-2);
  font-size: 12px;
  font-weight: 600;
  line-height: 1.5;
  white-space: nowrap;
}

.hero-chip--mode {
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal-dark);
  font-weight: 700;
}

/* 异地协助标记（如「户籍迁出」）：与列表页 tone-amber 同色系 */
.hero-chip--marker {
  background-color: var(--nc-amber-soft);
  color: var(--nc-amber-dark);
  font-weight: 700;
}

.form-hero :deep(.hero-action.el-button) {
  width: 32px;
  height: 32px;
  margin: 0;
  border-color: var(--nc-line);
  background-color: transparent;
  color: var(--nc-ink-2);
}

.form-hero :deep(.hero-action.el-button:hover) {
  border-color: var(--nc-line-strong);
  background-color: var(--nc-paper-3);
  color: var(--nc-seal);
}

/* ── 步骤卡片条 ───────────────────────────────────────────────── */
.review-notice {
  margin: 10px 20px 0;
}

/* 经济复核横幅：状态文案 + 事由/周期开关操作区 */
.review-desc {
  margin: 0;
  color: var(--nc-ink);
  font-size: 13px;
  line-height: 1.6;
}

.review-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
  margin-top: 10px;
  padding-top: 10px;
  border-top: 1px dashed rgba(17, 24, 39, 0.16);
}

.review-actions :deep(.review-reason) {
  flex: 1 1 260px;
  min-width: 200px;
  max-width: 420px;
}

.review-actions :deep(.el-checkbox) {
  margin-right: 0;
  color: var(--nc-ink);
  font-size: 13px;
  white-space: nowrap;
}

.form-steps {
  padding: 12px 20px;
  border-bottom: 1px solid var(--nc-line-faint);
  background-color: #fff;
  box-shadow: 0 1px 3px rgba(17, 24, 39, 0.03);
}

.step-scroll {
  width: 100%;
  overflow-x: auto;
  scrollbar-width: thin;
}

.step-track {
  display: flex;
  align-items: stretch;
  width: 100%;
}

.step-card {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 2px;
  min-width: 0;
  margin: 0;
  padding: 10px 16px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-md);
  background-color: #fff;
  color: var(--nc-muted-2);
  font-family: inherit;
  cursor: pointer;
  transition:
    background-color var(--nc-transition),
    border-color var(--nc-transition),
    color var(--nc-transition),
    box-shadow var(--nc-transition);
}

.step-card:hover {
  border-color: var(--nc-seal-light);
}

.step-card.is-done {
  border-color: var(--nc-seal);
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal-dark);
}

.step-card.is-active {
  border-color: var(--nc-seal);
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal-dark);
  font-weight: 700;
}

.step-card.is-locked {
  opacity: 0.55;
  cursor: not-allowed;
}

.step-card.is-locked:hover {
  border-color: var(--nc-line);
}

.step-card__no {
  font-family: var(--nc-font-mono);
  font-size: 18px;
  font-weight: 700;
  line-height: 1.2;
}

.step-card__label {
  font-size: 17px;
  font-weight: 600;
  line-height: 1.35;
  letter-spacing: 0.02em;
  white-space: nowrap;
}

.step-link {
  flex: 0 0 24px;
  align-self: center;
  height: 2px;
  margin: 0 4px;
  background-color: var(--nc-line-strong);
}

.step-link.is-done {
  background-color: var(--nc-seal);
}

/* ── 回访记录区（五步卡之后、内容区之前） ─────────────────────── */
.form-visit {
  padding: 12px 16px 0;
}

/* ── 内容区 ───────────────────────────────────────────────────── */
.form-body {
  display: grid;
  flex: 1 1 auto;
  grid-template-columns: minmax(0, 1fr) 320px;
  align-items: stretch;
  min-height: 0;
}

.form-main {
  display: flex;
  flex-direction: column;
  gap: 12px;
  min-width: 0;
  padding: 16px;
}

.asset-alert,
.form-alert {
  margin: 0;
}

.loading-card {
  padding: 22px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-2);
}

/* ── 右侧来源数据栏：内容与样式在 form/SourceFieldPanel.vue（栅格位由 .form-body 提供） ── */

/* ── 底部按钮栏 ───────────────────────────────────────────────── */
.form-actions {
  position: sticky;
  bottom: 0;
  z-index: 8;
  display: grid;
  grid-template-columns: repeat(5, minmax(0, 1fr));
  gap: 12px;
  padding: 12px 20px;
  background-color: #fff;
  box-shadow: 0 -2px 4px rgba(17, 24, 39, 0.1);
}

.form-actions__cell {
  display: flex;
  min-width: 0;
}

.form-actions__cell :deep(.el-button) {
  width: 100%;
  min-width: 100px;
  margin-left: 0;
}

.form-actions__cell--submit {
  flex-wrap: wrap;
}

.submit-hint {
  flex: 1 1 100%;
  color: var(--nc-amber-dark);
  font-size: 12px;
  line-height: 1.5;
  text-align: center;
}

/* 异地协助：无来源数据侧栏，内容区占满整行 */
.form-body--remote {
  grid-template-columns: minmax(0, 1fr);
}

.readonly-note {
  color: var(--nc-muted);
}

.form-actions :deep(.action-abandon) {
  border-color: rgba(220, 38, 38, 0.45);
  color: var(--nc-seal-dark);
}

.form-actions :deep(.action-abandon:hover) {
  border-color: var(--nc-seal);
  background-color: var(--nc-seal-wash);
  color: var(--nc-seal-dark);
}

.form-actions :deep(.action-submit) {
  border-color: var(--nc-pine);
  background-color: var(--nc-pine);
  color: #fff;
}

.form-actions :deep(.action-submit:hover) {
  border-color: var(--nc-pine-light);
  background-color: var(--nc-pine-light);
  color: #fff;
}

/* ── 响应式 ───────────────────────────────────────────────────── */
@media (max-width: 1100px) {
  /* 单列时来源数据栏显示在内容下方（样式与滚动见 SourceFieldPanel.vue）。 */
  .form-body {
    grid-template-columns: minmax(0, 1fr);
  }
}

@media (max-width: 900px) {
  .step-track {
    min-width: 760px;
  }

  .step-card {
    flex: 0 0 136px;
  }
}

@media (max-width: 767px) {
  .form-hero {
    align-items: flex-start;
    padding: 14px 12px;
  }

  .form-hero__main {
    gap: 12px;
  }

  .hero-title {
    font-size: 18px;
  }

  .hero-subtitle {
    font-size: 13px;
  }

  .form-hero__meta {
    justify-content: flex-start;
    width: 100%;
    margin-left: 0;
  }

  .hero-no {
    display: none;
  }

  .form-steps {
    padding: 12px;
  }

  .form-visit {
    padding: 12px 12px 0;
  }

  .form-main {
    padding: 12px;
  }

  .form-actions {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 8px;
    padding: 10px 12px;
  }

  .form-actions__cell:empty {
    display: none;
  }

  .form-actions__cell--submit {
    grid-column: 1 / -1;
  }
}
</style>
