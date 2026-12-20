<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { ArrowLeft, Camera, Picture, Refresh } from '@element-plus/icons-vue'
import AddressCascader from '@/components/AddressCascader.vue'
import NcCard from '@/components/NcCard.vue'
import NcPageHeader from '@/components/NcPageHeader.vue'
import {
  checkElderlyIdCard,
  confirmElderlyApplication,
  createElderlyApplication,
  evaluateElderly,
  evaluateElderlySpecial,
  getElderlyApplicationForm,
  getElderlyImportedByIdCard,
  getElderlyOperatorAddress,
  ocrElderlyIdCard,
  updateElderlyApplication,
} from '@/api/elderly'
import { getCertificationTask } from '@/api/elderlyCertification'
import { createTaskInfoChange, listTaskInfoChanges } from '@/api/elderlyInfoChange'
import { getErrorMessage } from '@/api/http'
import type {
  ElderlyApplicationFormRequest,
  ElderlyEvaluateResult,
  ElderlyIdCardCheckResult,
  ElderlyOperatorAddress,
  ElderlyPaybackSegment,
} from '@/types/elderly'
import type { CertificationTaskDetail } from '@/types/elderlyCertification'
import type {
  InfoChangeCreateDetail,
  InfoChangeCreateRequest,
  InfoChangeFieldKey,
  InfoChangeRecord,
} from '@/types/elderlyInfoChange'
import { INFO_CHANGE_FIELD_MAP } from '@/types/elderlyInfoChange'
import ElderlyChip from './ElderlyChip.vue'
import { infoChangeStatusText, infoChangeStatusTone, nextMonthValue } from './infoChangeDisplay'

type FormMode = 'create' | 'edit' | 'view'

interface FormState {
  name: string
  idCard: string
  gender: string
  birthDate: string | null
  phone: string
  hukouProvince: string
  hukouCity: string
  hukouCounty: string
  hukouTown: string
  hukouVillage: string
  hukouDetailAddress: string
  familyProvince: string
  familyCity: string
  familyCounty: string
  familyTown: string
  familyVillage: string
  detailAddress: string
  bankName: string
  bankAccount: string
  agentName: string
  agentRelation: string
  agentReceiveName: string
  agentReceiveRelation: string
  agentReceiveBankName: string
  agentReceiveBankAccount: string
  agentReceiveReason: string
  category: string
  isCategoryManual: boolean
  identityFlag: string
  identitySource: string
  identityEffectiveMonth: string
  issueStartMonth: string
  issueAmount: number
  paybackStartMonth: string
  paybackEndMonth: string
  paybackMonths: number
  paybackAmount: number
  paybackReason: string
  isSpecialCase: boolean
  specialReason: string
  applyDate: string | null
  status: string
}

const route = useRoute()
const router = useRouter()

const categoryOptions = [
  { value: 'CAT1', label: '80-89周岁最低生活保障/边缘/特困人员' },
  { value: 'CAT2', label: '80-89周岁其他老年人' },
  { value: 'CAT3', label: '90-99周岁老年人' },
  { value: 'CAT4', label: '100周岁以上老年人' },
]

const paybackReasonOptions = [
  { value: 'MISSED_REGISTRATION', label: '未及时登记' },
  { value: 'NOT_LOCATED', label: '查找不到本人' },
  { value: 'LOST_CONTACT', label: '短暂失联' },
  { value: 'OTHER', label: '其他' },
]

const sectionTabsBase = [
  { label: '基本信息', value: 0 },
  { label: '代办代领', value: 1 },
  { label: '判定认证', value: 2 },
]

const today = formatDate(new Date())
const mode = computed<FormMode>(() => {
  if (route.name === 'elderly-application-new') return 'create'
  if (route.name === 'elderly-application-edit') return 'edit'
  return 'view'
})
const isView = computed(() => mode.value === 'view')
const isCreate = computed(() => mode.value === 'create')
const applicationId = computed(() => {
  const raw = route.params.id
  const value = Array.isArray(raw) ? raw[0] : raw
  return value ? String(value) : ''
})

// 表单状态先于下方信息变更 computed 声明：infoTouchedKeys/composeFamilyAddress 会读它
const form = reactive<FormState>(createEmptyForm())

/* ── 信息变更模式（合同 §1 白名单 11 项） ───────────────────────────
 * 入口：年度认证名单「信息变更」→ 本页带 mode=info-change&taskId=…。
 * 只放行白名单字段可编辑，保存时不写申请主表，改为比对差异提交 Pending 变更单。 */
const isInfoChange = computed(() => route.query.mode === 'info-change')
/** 档案补全模式（导入名册「建档并停发」入口）：补全保存后进入停发登记。 */
const isStopCompletion = computed(() => route.query.mode === 'stop-completion')
const infoChangeTaskId = computed(() => {
  const raw = route.query.taskId
  const value = Array.isArray(raw) ? raw[0] : raw
  return typeof value === 'string' && value.trim() ? value.trim() : ''
})
const returnTo = computed(() => {
  const raw = route.query.returnTo
  const value = Array.isArray(raw) ? raw[0] : raw
  return typeof value === 'string' && value.trim() ? value.trim() : ''
})

/** 读单个字符串 query（数组取首项，去空白）。 */
function readQueryString(key: string): string {
  const raw = route.query[key]
  const value = Array.isArray(raw) ? raw[0] : raw
  return typeof value === 'string' ? value.trim() : ''
}

/** 信息变更模式下可编辑的表单键（其余字段一律只读）。 */
const INFO_CHANGE_EDITABLE_KEYS = new Set<string>([
  'phone',
  'familyProvince',
  'familyCity',
  'familyCounty',
  'familyTown',
  'familyVillage',
  'detailAddress',
  'bankName',
  'bankAccount',
  'agentName',
  'agentRelation',
  'agentReceiveName',
  'agentReceiveRelation',
  'agentReceiveBankName',
  'agentReceiveBankAccount',
])

/** 字段只读判定：查看模式全只读；信息变更模式只放行白名单键。 */
function fieldReadonly(key: string): boolean {
  if (isView.value) return true
  if (!isInfoChange.value) return false
  return !INFO_CHANGE_EDITABLE_KEYS.has(key)
}

/** 五级区划选择器的 disabled：查看模式全锁；信息变更模式锁户籍、放行家庭住址；其余沿用原逻辑。 */
function cascaderDisabled(kind: 'hukou' | 'family'): boolean {
  if (isView.value) return true
  if (isInfoChange.value) return kind === 'hukou'
  return addressUnavailable.value
}

/** 信息变更模式隐藏「判定认证」整节：类别/补发/受理日期都不走信息变更（合同 §1）。 */
const sectionTabs = computed(() =>
  isInfoChange.value ? sectionTabsBase.filter((tab) => tab.value !== 2) : sectionTabsBase,
)

/** 当前模式下最后一节的 value（信息变更模式只有 0/1 两节）。 */
const lastSectionValue = computed(() =>
  sectionTabs.value[sectionTabs.value.length - 1]?.value ?? 0,
)

const infoTask = ref<CertificationTaskDetail | null>(null)
const pendingChanges = ref<InfoChangeRecord[]>([])
const infoReason = ref('')
const infoEffectiveMonth = ref(nextMonthValue())
/** 加载时的白名单字段原始值，提交时据此 diff（不预填新值，避免误提交未改字段）。 */
const infoOriginal = reactive<Record<string, string>>({})

/** 合同 4.5：已停发 / 已去世 / 停发申请已通过的任务不允许再建信息变更。 */
const infoBlockedReason = computed(() => {
  const current = infoTask.value
  if (!isInfoChange.value || !current) return ''
  if (current.certStatus === 'Stopped' || current.certStatus === 'Deceased') {
    return '该任务已停发或已去世，不能新建信息变更；请先处理停发业务。'
  }
  if (current.stopDecision === 'Approved') {
    return '该任务停发申请已通过，不能新建信息变更。'
  }
  return ''
})

/** 变更单里出现的银行类字段需要填生效月（合同 §4.3 默认下月）。 */
const infoHasBankField = computed(() =>
  ['bank_name', 'bank_account', 'agent_receive_bank_name', 'agent_receive_bank_account'].some(
    (key) => infoTouchedKeys.value.includes(key),
  ),
)

/** 按服务端 JoinRegionText(city, county, town, village, detail) 口径拼 family_address。 */
function composeFamilyAddress(): string {
  return [form.familyCity, form.familyCounty, form.familyTown, form.familyVillage, form.detailAddress]
    .map((part) => (part ?? '').trim())
    .filter((part) => part.length > 0)
    .join('')
}

/** 已改动字段的中文标签（提交前的自检提示）。 */
const touchedFieldLabels = computed(() =>
  infoTouchedKeys.value
    .map((key) => INFO_CHANGE_FIELD_MAP[key as InfoChangeFieldKey]?.fieldLabel ?? key)
    .join('、'),
)

/** 当前与原始值有差异的白名单字段 key（即本次要提交的明细）。 */
const infoTouchedKeys = computed<string[]>(() => {
  const diff: string[] = []
  const compare = (fieldKey: string, current: string, original: string | undefined) => {
    const nowValue = (current ?? '').trim()
    const oldValue = (original ?? '').trim()
    if (!nowValue) return
    if (nowValue === oldValue) return
    diff.push(fieldKey)
  }

  compare('phone', form.phone, infoOriginal.phone)
  compare('detail_address', form.detailAddress, infoOriginal.detail_address)
  compare('bank_name', form.bankName, infoOriginal.bank_name)
  compare('bank_account', form.bankAccount, infoOriginal.bank_account)
  compare('agent_name', form.agentName, infoOriginal.agent_name)
  compare('agent_relation', form.agentRelation, infoOriginal.agent_relation)
  compare('agent_receive_name', form.agentReceiveName, infoOriginal.agent_receive_name)
  compare('agent_receive_relation', form.agentReceiveRelation, infoOriginal.agent_receive_relation)
  compare(
    'agent_receive_bank_name',
    form.agentReceiveBankName,
    infoOriginal.agent_receive_bank_name,
  )
  compare(
    'agent_receive_bank_account',
    form.agentReceiveBankAccount,
    infoOriginal.agent_receive_bank_account,
  )

  // 家庭住址：五级 picker 任一级或门牌变化都算改了，新值按服务端 JoinRegionText 口径拼接。
  const composed = composeFamilyAddress()
  if (composed && composed !== (infoOriginal.family_address ?? '').trim()) {
    diff.push('family_address')
  }

  return diff
})

const applicationNo = ref('')
const activeSection = ref(0)
const loading = ref(false)
const saving = ref(false)
const evaluating = ref(false)
const loadError = ref('')
const evaluation = ref<ElderlyEvaluateResult | null>(null)
const segments = ref<ElderlyPaybackSegment[]>([])
const evaluated = ref(false)
const idCardChecking = ref(false)
/** 输入身份证后提前查重的命中结果；非空即阻止保存/评估，修改身份证后自动清除。 */
const idCardDuplicate = ref<ElderlyIdCardCheckResult | null>(null)
let idCardCheckSeq = 0
let idCardPendingTarget = ''
let idCardDuplicateTarget = ''
const ocrInputRef = ref<HTMLInputElement | null>(null)
const ocrRunning = ref(false)
const addressScope = ref<ElderlyOperatorAddress | null>(null)
const addressScopeLoading = ref(false)
const addressScopeError = ref('')

const addressUnavailable = computed(
  () => isCreate.value && addressScope.value !== null && addressScope.value.lockLevel === 0,
)

const age = computed(() => calculateAge(form.birthDate))
const categoryText = computed(
  () =>
    evaluation.value?.categoryName
    || categoryOptions.find((option) => option.value === form.category)?.label
    || '',
)
const monthlyAmount = computed(() => evaluation.value?.monthlyAmount ?? 0)
const isSavable = computed(() => !isView.value && form.status !== 'Stopped')
const showSaveAndConfirm = computed(
  () => isSavable.value && activeSection.value === 2 && !isStopCompletion.value,
)

function createEmptyForm(): FormState {
  return {
    name: '',
    idCard: '',
    gender: '',
    birthDate: null,
    phone: '',
    hukouProvince: '黑龙江省',
    hukouCity: '',
    hukouCounty: '',
    hukouTown: '',
    hukouVillage: '',
    hukouDetailAddress: '',
    familyProvince: '黑龙江省',
    familyCity: '',
    familyCounty: '',
    familyTown: '',
    familyVillage: '',
    detailAddress: '',
    bankName: '',
    bankAccount: '',
    agentName: '',
    agentRelation: '',
    agentReceiveName: '',
    agentReceiveRelation: '',
    agentReceiveBankName: '',
    agentReceiveBankAccount: '',
    agentReceiveReason: '',
    category: '',
    isCategoryManual: false,
    identityFlag: '',
    identitySource: '',
    identityEffectiveMonth: '',
    issueStartMonth: '',
    issueAmount: 0,
    paybackStartMonth: '',
    paybackEndMonth: '',
    paybackMonths: 0,
    paybackAmount: 0,
    paybackReason: '',
    isSpecialCase: false,
    specialReason: '',
    applyDate: today,
    status: 'Draft',
  }
}

function formatDate(date: Date): string {
  const y = date.getFullYear()
  const m = String(date.getMonth() + 1).padStart(2, '0')
  const d = String(date.getDate()).padStart(2, '0')
  return `${y}-${m}-${d}`
}

function calculateAge(birthDate: string | null): number | null {
  if (!birthDate) return null
  const birth = new Date(`${birthDate}T00:00:00`)
  if (Number.isNaN(birth.getTime())) return null
  const now = new Date()
  let value = now.getFullYear() - birth.getFullYear()
  const beforeBirthday =
    now.getMonth() < birth.getMonth()
    || (now.getMonth() === birth.getMonth() && now.getDate() < birth.getDate())
  if (beforeBirthday) value -= 1
  return value >= 0 ? value : null
}

function formatMoney(value: number): string {
  return Number.isFinite(value) ? value.toFixed(2) : '0.00'
}

function genderFromIdCard(idCard: string): string {
  if (idCard.length !== 18) return ''
  const digit = Number(idCard[16])
  return Number.isFinite(digit) ? (digit % 2 === 1 ? '男' : '女') : ''
}

function birthDateFromIdCard(idCard: string): string | null {
  if (idCard.length !== 18) return null
  const year = idCard.slice(6, 10)
  const month = idCard.slice(10, 12)
  const day = idCard.slice(12, 14)
  if (!/^\d{4}$/.test(year) || !/^\d{2}$/.test(month) || !/^\d{2}$/.test(day)) return null
  return `${year}-${month}-${day}`
}

function normalizeIdCard(value: string): string {
  const trimmed = (value ?? '').trim()
  return trimmed.length === 18 ? `${trimmed.slice(0, 17)}${trimmed[17].toUpperCase()}` : trimmed
}

function validateIdCard(value: string): boolean {
  const id = value.trim()
  if (!/^\d{17}[\dXx]$/.test(id)) return false
  const weights = [7, 9, 10, 5, 8, 4, 2, 1, 6, 3, 7, 9, 10, 5, 8, 4, 2]
  const checks = ['1', '0', 'X', '9', '8', '7', '6', '5', '4', '3', '2']
  let sum = 0
  for (let index = 0; index < 17; index += 1) sum += Number(id[index]) * weights[index]
  return checks[sum % 11] === id[17].toUpperCase()
}

function excludeCurrentApplicationId(): number | undefined {
  if (isCreate.value) return undefined
  const value = Number(applicationId.value)
  return Number.isFinite(value) && value > 0 ? value : undefined
}

function clearIdCardDuplicate(): void {
  idCardDuplicate.value = null
  idCardDuplicateTarget = ''
}

function idCardDuplicateMessage(result: ElderlyIdCardCheckResult): string {
  const first = result.items[0]
  if (!first) return '该身份证号已存在高龄津贴档案（不在当前经办范围），不能重复登记'
  return `该身份证号已存在高龄津贴档案：${first.name}（${first.applicationNo}，${first.statusText}），不能重复登记`
}

/**
 * 提前查重：未删除的高龄登记都算已存在（编辑时传 excludeId 排除自身）。
 * 返回 stale=true 表示请求期间身份证已变化，调用方应放弃后续流程。
 */
async function checkIdCardDuplicate(
  idCard: string,
): Promise<{ stale: boolean; duplicate: ElderlyIdCardCheckResult | null }> {
  const seq = ++idCardCheckSeq
  idCardPendingTarget = idCard
  idCardChecking.value = true
  try {
    const result = await checkElderlyIdCard(idCard, excludeCurrentApplicationId())
    if (seq !== idCardCheckSeq) return { stale: true, duplicate: null }
    if (result?.exists) {
      const normalizedResult: ElderlyIdCardCheckResult = {
        exists: true,
        items: result.items ?? [],
      }
      idCardDuplicate.value = normalizedResult
      idCardDuplicateTarget = idCard
      return { stale: false, duplicate: normalizedResult }
    }
    clearIdCardDuplicate()
    return { stale: false, duplicate: null }
  } catch {
    // 查重失败不阻断手工录入，保存时由服务端兜底。
    if (seq !== idCardCheckSeq) return { stale: true, duplicate: null }
    clearIdCardDuplicate()
    return { stale: false, duplicate: null }
  } finally {
    if (seq === idCardCheckSeq) {
      idCardChecking.value = false
      idCardPendingTarget = ''
    }
  }
}

const idCardDuplicateTitle = computed(() => {
  const current = idCardDuplicate.value
  if (!current?.exists) return ''
  return current.items.length > 0
    ? '该身份证号已存在高龄津贴档案，不能重复登记'
    : '该身份证号已存在高龄津贴档案（不在当前经办范围），不能重复登记'
})

function openExistingApplication(id: number): void {
  if (!id || id <= 0) return
  const href = router.resolve({ name: 'elderly-application-detail', params: { id } }).href
  window.open(href, '_blank', 'noopener')
}

watch(
  () => form.idCard,
  (value) => {
    const normalized = normalizeIdCard(value)
    if (idCardChecking.value && normalized !== idCardPendingTarget) {
      idCardCheckSeq += 1
      idCardChecking.value = false
      idCardPendingTarget = ''
    }
    if (idCardDuplicate.value && normalized !== idCardDuplicateTarget) {
      clearIdCardDuplicate()
    }
  },
)

function normalizeMonth(value: string): string {
  return (value ?? '').trim()
}

async function runEvaluation(showMessage = true): Promise<void> {
  const idCard = normalizeIdCard(form.idCard)
  if (!validateIdCard(idCard)) {
    if (showMessage) ElMessage.warning('身份证号码无效')
    return
  }
  if (idCardDuplicate.value?.exists && idCardDuplicateTarget === idCard) {
    if (showMessage) ElMessage.warning(idCardDuplicateMessage(idCardDuplicate.value))
    return
  }

  evaluating.value = true
  try {
    const result = await evaluateElderly(idCard, form.applyDate || today)
    evaluation.value = result
    evaluated.value = true
    form.gender = result.gender || form.gender
    form.birthDate = result.birthDate?.slice(0, 10) ?? form.birthDate
    form.category = result.category
    form.identityFlag = result.identityFlag
    form.identitySource = result.identitySource
    form.identityEffectiveMonth = result.identityEffectiveMonth
    form.issueStartMonth = result.issueStartMonth
    form.issueAmount = result.issueAmount
    form.paybackStartMonth = result.payback.startMonth
    form.paybackEndMonth = result.payback.endMonth
    form.paybackMonths = result.payback.totalMonths
    form.paybackAmount = result.payback.totalAmount
    segments.value = result.payback.segments ?? []
    form.isCategoryManual = false
  } catch (error) {
    evaluated.value = false
    if (showMessage) ElMessage.error(getErrorMessage(error, '判定失败'))
  } finally {
    evaluating.value = false
  }
}

async function loadOperatorAddress(): Promise<void> {
  addressScopeLoading.value = true
  addressScopeError.value = ''
  try {
    const scope = await getElderlyOperatorAddress()
    addressScope.value = scope
    if (isCreate.value) {
      applyOperatorScope(scope)
    }
  } catch (error) {
    addressScope.value = null
    addressScopeError.value = getErrorMessage(error, '读取经办机构区划失败')
  } finally {
    addressScopeLoading.value = false
  }
}

function applyOperatorScope(scope: ElderlyOperatorAddress): void {
  const province = scope.provinceName || '黑龙江省'
  const village = scope.villageName || scope.villages[0]?.name || ''

  form.hukouProvince = province
  form.hukouCity = scope.cityName
  form.hukouCounty = scope.countyName
  form.hukouTown = scope.townName
  form.hukouVillage = village
  form.hukouDetailAddress = ''

  form.familyProvince = province
  form.familyCity = scope.cityName
  form.familyCounty = scope.countyName
  form.familyTown = scope.townName
  form.familyVillage = village
}

async function handleIdCardBlur(): Promise<void> {
  if (isView.value || isInfoChange.value) return
  const idCard = normalizeIdCard(form.idCard)
  if (!validateIdCard(idCard)) {
    idCardCheckSeq += 1
    idCardChecking.value = false
    idCardPendingTarget = ''
    clearIdCardDuplicate()
    return
  }

  form.gender = genderFromIdCard(idCard) || form.gender
  form.birthDate = birthDateFromIdCard(idCard) ?? form.birthDate

  const check = await checkIdCardDuplicate(idCard)
  if (check.stale) return
  if (check.duplicate?.exists) {
    evaluated.value = false
    return
  }
  const checkSeq = idCardCheckSeq

  if (!form.name.trim()) {
    try {
      const imported = await getElderlyImportedByIdCard(idCard)
      if (idCardCheckSeq !== checkSeq) return
      if (imported) {
        form.name = imported.name || form.name
        form.phone = form.phone || imported.phone || ''
        form.gender = form.gender || imported.gender || ''
        form.birthDate = form.birthDate || imported.birthDate?.slice(0, 10) || null
      }
    } catch {
      // 导入名册查询失败不阻断手工录入。
    }
  }
  if (idCardCheckSeq !== checkSeq) return

  await runEvaluation(false)
}

async function recalcSpecialPayback(): Promise<void> {
  if (!form.isSpecialCase) return
  const start = normalizeMonth(form.paybackStartMonth)
  const end = normalizeMonth(form.paybackEndMonth)
  if (!start && !end) {
    segments.value = []
    form.paybackMonths = 0
    form.paybackAmount = 0
    return
  }
  if (!start || !end) {
    ElMessage.warning('特殊情况：补发起算月与止算月需同时填写，或同时留空表示无补发')
    return
  }
  if (!validateIdCard(form.idCard.trim())) {
    ElMessage.warning('身份证号码无效')
    return
  }
  try {
    const result = await evaluateElderlySpecial(
      form.idCard.trim(),
      start,
      end,
      form.identityEffectiveMonth?.trim() || undefined,
    )
    segments.value = result.segments ?? []
    form.paybackMonths = result.totalMonths
    form.paybackAmount = result.totalAmount
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '特殊补发计算失败'))
  }
}

function handleCategoryChange(): void {
  form.isCategoryManual = true
}

function triggerOcr(): void {
  if (isView.value || isInfoChange.value) return
  ocrInputRef.value?.click()
}

/** 档案照片：与低收入/临时救助同口径，进入统一照片页并按身份证自动检索。 */
function openArchivePhotos(): void {
  const idCard = form.idCard?.trim()
  if (!idCard) {
    ElMessage.warning('请先填写身份证号码，再查看或采集照片')
    return
  }
  void router.push({
    path: '/archives/photos',
    query: { idCard, auto: '1', returnTo: route.fullPath },
  })
}

async function handleOcrFile(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  ocrRunning.value = true
  try {
    const result = await ocrElderlyIdCard(file)
    if (result.name) form.name = result.name
    if (result.idCard) form.idCard = result.idCard
    if (result.gender) form.gender = result.gender
    if (result.birthDate) form.birthDate = result.birthDate.slice(0, 10)
    ElMessage.success('身份证识别完成')
    await handleIdCardBlur()
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '身份证识别失败'))
  } finally {
    ocrRunning.value = false
  }
}

function validateForm(): string | null {
  if (!form.name.trim()) return '请填写申请人姓名'
  if (!form.idCard.trim()) return '请填写身份证号码'
  if (!validateIdCard(form.idCard)) return '身份证号码无效'
  if (idCardDuplicate.value?.exists && normalizeIdCard(form.idCard) === idCardDuplicateTarget) {
    return idCardDuplicateMessage(idCardDuplicate.value)
  }
  if (!form.phone.trim()) return '请填写联系电话'
  if (!form.hukouCity) return '请选择户籍城市'
  if (!form.hukouCounty) return '请选择户籍区县'
  if (!form.hukouTown) return '请选择户籍乡镇'
  if (!form.hukouVillage) return '请选择户籍村/社区'
  if (!form.bankName.trim()) return '请填写社保卡开户行'
  if (!form.bankAccount.trim()) return '请填写社保卡账号'
  if (form.identityEffectiveMonth && !/^\d{4}-\d{2}$/.test(form.identityEffectiveMonth.trim())) {
    return '身份生效月格式应为 yyyy-MM（如 2026-12）'
  }
  if (!evaluated.value) return '请先通过身份证评估享受类别与补发金额'
  if (form.isSpecialCase && !form.specialReason.trim()) return '请填写特殊情况原因说明'
  if (form.isSpecialCase) {
    const start = normalizeMonth(form.paybackStartMonth)
    const end = normalizeMonth(form.paybackEndMonth)
    if (Boolean(start) !== Boolean(end)) {
      return '特殊情况：补发起算月与止算月需同时填写，或同时留空表示无补发'
    }
    if (start && end) {
      if (!/^\d{4}-\d{2}$/.test(start) || !/^\d{4}-\d{2}$/.test(end)) {
        return '补发起止月格式应为 yyyy-MM（如 2026-03）'
      }
      if (start > end) return '补发起算月不能晚于止算月'
    }
  }
  return null
}

function buildRequest(): ElderlyApplicationFormRequest {
  return {
    name: form.name.trim(),
    idCard: normalizeIdCard(form.idCard),
    gender: form.gender,
    birthDate: form.birthDate,
    phone: form.phone.trim(),
    hukouProvince: form.hukouProvince,
    hukouCity: form.hukouCity,
    hukouCounty: form.hukouCounty,
    hukouTown: form.hukouTown,
    hukouVillage: form.hukouVillage,
    hukouDetailAddress: '',
    familyProvince: form.familyProvince,
    familyCity: form.familyCity,
    familyCounty: form.familyCounty,
    familyTown: form.familyTown,
    familyVillage: form.familyVillage,
    detailAddress: form.detailAddress.trim(),
    bankName: form.bankName.trim(),
    bankAccount: form.bankAccount.trim(),
    agentName: form.agentName.trim(),
    agentRelation: form.agentRelation,
    agentReceiveName: form.agentReceiveName.trim(),
    agentReceiveRelation: form.agentReceiveRelation,
    agentReceiveBankName: form.agentReceiveBankName.trim(),
    agentReceiveBankAccount: form.agentReceiveBankAccount.trim(),
    agentReceiveReason: form.agentReceiveReason.trim(),
    category: form.category,
    isCategoryManual: form.isCategoryManual,
    paybackStartMonth: form.paybackStartMonth,
    paybackEndMonth: form.paybackEndMonth,
    identityEffectiveMonth: form.identityEffectiveMonth,
    paybackReason: form.paybackReason,
    isSpecialCase: form.isSpecialCase,
    specialReason: form.specialReason.trim(),
    applyDate: form.applyDate,
  }
}

/** 保存前再查一次（防止查重后到保存之间被他人新建同证档案）；命中返回提示，未命中/不适用返回 null。 */
async function checkIdCardBeforeSave(): Promise<string | null> {
  if (isView.value || isInfoChange.value) return null
  const idCard = normalizeIdCard(form.idCard)
  if (!validateIdCard(idCard)) return null
  const check = await checkIdCardDuplicate(idCard)
  if (check.stale) return null
  if (check.duplicate?.exists) return idCardDuplicateMessage(check.duplicate)
  return null
}

async function save(confirm: boolean): Promise<void> {
  if (isInfoChange.value) {
    await submitInfoChange()
    return
  }
  if (!isSavable.value) return
  const duplicateError = await checkIdCardBeforeSave()
  if (duplicateError) {
    ElMessage.warning(duplicateError)
    return
  }
  const validation = validateForm()
  if (validation) {
    ElMessage.warning(validation)
    return
  }

  saving.value = true
  try {
    let id = applicationId.value
    if (isCreate.value) {
      const created = await createElderlyApplication(buildRequest())
      id = String(created.id)
      applicationNo.value = created.applicationNo
    } else {
      await updateElderlyApplication(id, buildRequest())
    }

    // 档案补全模式（建档并停发入口）：保存后自动进入该档案的停发办理页（对齐桌面端 NavigateToStopAfterSave）；
    // 仅草稿档需补一次确认（迁移建档/正常档案已是 Confirmed，不重复确认）。
    if (isStopCompletion.value) {
      if (form.status !== 'Confirmed') {
        await confirmElderlyApplication(id)
      }
      ElMessage.success('保存成功，正在进入停发登记')
      await router.push({ name: 'elderly-stop', params: { id } })
      return
    }

    if (confirm) {
      await confirmElderlyApplication(id)
      ElMessage.success('保存并确认成功')
    } else {
      ElMessage.success('保存成功')
    }

    await goBack()
  } catch (error) {
    ElMessage.error(getErrorMessage(error, confirm ? '保存并确认失败' : '保存失败'))
  } finally {
    saving.value = false
  }
}

/**
 * 信息变更模式提交：不写申请主表，只把与加载原值的差异落成 Pending 变更单
 * （合同 §5 POST /tasks/{taskId}/info-changes），审批通过后才写回档案。
 */
async function submitInfoChange(): Promise<void> {
  if (!infoChangeTaskId.value) {
    ElMessage.warning('缺少认证任务编号（taskId），请从年度认证名单重新进入')
    return
  }
  if (infoBlockedReason.value) {
    ElMessage.warning(infoBlockedReason.value)
    return
  }
  if (!infoReason.value.trim()) {
    ElMessage.warning('请填写变更原因')
    return
  }

  const touched = infoTouchedKeys.value
  if (touched.length === 0) {
    ElMessage.warning('没有检测到修改内容，请修改白名单字段后再提交')
    return
  }

  // 字段 key → 表单当前值；family_address 用五级 picker + 门牌按服务端口径现拼。
  const currentValues: Record<string, string> = {
    phone: form.phone.trim(),
    family_address: composeFamilyAddress(),
    detail_address: form.detailAddress.trim(),
    bank_name: form.bankName.trim(),
    bank_account: form.bankAccount.trim(),
    agent_name: form.agentName.trim(),
    agent_relation: form.agentRelation.trim(),
    agent_receive_name: form.agentReceiveName.trim(),
    agent_receive_relation: form.agentReceiveRelation.trim(),
    agent_receive_bank_name: form.agentReceiveBankName.trim(),
    agent_receive_bank_account: form.agentReceiveBankAccount.trim(),
  }

  const details: InfoChangeCreateDetail[] = touched.map((fieldKey) => ({
    fieldKey,
    oldValue: infoOriginal[fieldKey] ?? '',
    newValue: currentValues[fieldKey] ?? '',
  }))

  saving.value = true
  try {
    const request: InfoChangeCreateRequest = {
      reason: infoReason.value.trim(),
      sourceType: 'Manual',
      details,
    }
    if (infoHasBankField.value && infoEffectiveMonth.value) {
      request.effectiveMonth = infoEffectiveMonth.value
    }

    await createTaskInfoChange(infoChangeTaskId.value, request)
    ElMessage.success('信息变更已提交，等待审批')
    await goBack()
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '信息变更提交失败'))
  } finally {
    saving.value = false
  }
}

/** 信息变更模式返回：回年度认证名单（带 campaignId），否则回档案列表。 */
async function goBack(): Promise<void> {
  if (returnTo.value) {
    await router.push(returnTo.value)
    return
  }
  if (isInfoChange.value) {
    await router.push({ name: 'elderly-certifications' })
    return
  }
  await router.push({ name: 'elderly-applications' })
}

function goPrevious(): void {
  if (activeSection.value > 0) activeSection.value -= 1
}

function goNext(): void {
  if (activeSection.value < lastSectionValue.value) activeSection.value += 1
}

function backToList(): void {
  void goBack()
}

async function load(): Promise<void> {
  if (isCreate.value) {
    form.applyDate = today
    // 建档入口预填（年度认证「未建档 → 去建档」带入身份证/姓名，保存后可继续办业务）
    const queryIdCard = readQueryString('idCard')
    const queryName = readQueryString('name')
    if (queryIdCard) form.idCard = queryIdCard
    if (queryName) form.name = queryName
    await loadOperatorAddress()
    if (queryIdCard) await handleIdCardBlur()
    return
  }
  if (!applicationId.value) {
    loadError.value = '缺少档案编号'
    return
  }

  await loadOperatorAddress()
  loading.value = true
  loadError.value = ''
  try {
    const response = await getElderlyApplicationForm(applicationId.value)
    const app = response.application
    applicationNo.value = app.applicationNo
    Object.assign(form, {
      name: app.name,
      idCard: app.idCard,
      gender: app.gender,
      birthDate: app.birthDate?.slice(0, 10) ?? null,
      phone: app.phone,
      hukouProvince: response.hukouProvince || '黑龙江省',
      hukouCity: response.hukouCity,
      hukouCounty: response.hukouCounty,
      hukouTown: response.hukouTown,
      hukouVillage: response.hukouVillage,
      hukouDetailAddress: app.hukouDetailAddress,
      familyProvince: response.familyProvince || '黑龙江省',
      familyCity: response.familyCity,
      familyCounty: response.familyCounty,
      familyTown: response.familyTown,
      familyVillage: response.familyVillage,
      detailAddress: app.detailAddress,
      bankName: app.bankName,
      bankAccount: app.bankAccount,
      agentName: app.agentName,
      agentRelation: app.agentRelation,
      agentReceiveName: app.agentReceiveName,
      agentReceiveRelation: app.agentReceiveRelation,
      agentReceiveBankName: app.agentReceiveBankName,
      agentReceiveBankAccount: app.agentReceiveBankAccount,
      agentReceiveReason: app.agentReceiveReason,
      category: app.category,
      isCategoryManual: app.isCategoryManual,
      identityFlag: app.identityFlag,
      identitySource: app.identitySource,
      identityEffectiveMonth: app.identityEffectiveMonth,
      issueStartMonth: app.issueStartMonth,
      issueAmount: app.issueAmount,
      paybackStartMonth: app.paybackStartMonth,
      paybackEndMonth: app.paybackEndMonth,
      paybackMonths: app.paybackMonths,
      paybackAmount: app.paybackAmount,
      paybackReason: app.paybackReason,
      isSpecialCase: app.isSpecialCase,
      specialReason: app.specialReason,
      applyDate: app.applyDate?.slice(0, 10) ?? today,
      status: app.status,
    })
    segments.value = response.segments ?? []
    evaluated.value = Boolean(app.category)

    if (isInfoChange.value) {
      captureInfoOriginal(app)
      await loadInfoChangeContext()
    }
  } catch (error) {
    loadError.value = getErrorMessage(error, '高龄津贴档案加载失败')
  } finally {
    loading.value = false
  }
}

/** 记录白名单字段的加载原值，提交时据此 diff（只读基线，不参与渲染）。 */
function captureInfoOriginal(app: {
  phone: string
  familyAddress: string
  detailAddress: string
  bankName: string
  bankAccount: string
  agentName: string
  agentRelation: string
  agentReceiveName: string
  agentReceiveRelation: string
  agentReceiveBankName: string
  agentReceiveBankAccount: string
}): void {
  Object.assign(infoOriginal, {
    phone: app.phone?.trim() ?? '',
    family_address: app.familyAddress?.trim() ?? '',
    detail_address: app.detailAddress?.trim() ?? '',
    bank_name: app.bankName?.trim() ?? '',
    bank_account: app.bankAccount?.trim() ?? '',
    agent_name: app.agentName?.trim() ?? '',
    agent_relation: app.agentRelation?.trim() ?? '',
    agent_receive_name: app.agentReceiveName?.trim() ?? '',
    agent_receive_relation: app.agentReceiveRelation?.trim() ?? '',
    agent_receive_bank_name: app.agentReceiveBankName?.trim() ?? '',
    agent_receive_bank_account: app.agentReceiveBankAccount?.trim() ?? '',
  })
}

/** 信息变更上下文：任务详情（停发/去世阻断）+ 该任务已有的待审批变更单。 */
async function loadInfoChangeContext(): Promise<void> {
  const taskId = infoChangeTaskId.value
  if (!taskId) {
    loadError.value = '缺少认证任务编号（taskId），请从年度认证名单的「信息变更」入口进入。'
    return
  }

  const [task, changes] = await Promise.all([
    getCertificationTask(taskId),
    listTaskInfoChanges(taskId).catch(() => [] as InfoChangeRecord[]),
  ])
  infoTask.value = task
  pendingChanges.value = changes.filter((item) => item.status === 'Pending')
}

watch(
  () => route.name,
  () => {
    if (route.name === 'elderly-application-new') {
      Object.assign(form, createEmptyForm())
      applicationNo.value = ''
      evaluation.value = null
      segments.value = []
      evaluated.value = false
      activeSection.value = 0
      void load()
    } else {
      void load()
    }
  },
)

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="nc-page elderly-form-page">
    <NcPageHeader
      :title="
        isInfoChange ? '信息变更登记' : isStopCompletion ? '高龄津贴档案补全' : '高龄津贴申请登记'
      "
      :description="
        isInfoChange
          ? '在档案表单中修改白名单字段；提交后生成待审批变更单，审批通过才写入申请档案'
          : isStopCompletion
            ? '数据补全模式：补全建档缺失信息，保存后进入停发登记'
            : '输入身份证自动评估享受类别与补发金额'
      "
    >
      <template #actions>
        <el-button :icon="ArrowLeft" @click="backToList">
          {{ isInfoChange ? '返回认证名单' : '返回列表' }}
        </el-button>
        <el-button
          v-if="!isCreate"
          :icon="Refresh"
          :loading="loading"
          @click="load()"
        >
          刷新
        </el-button>
      </template>
    </NcPageHeader>

    <el-alert
      v-if="isInfoChange && infoBlockedReason"
      class="load-error"
      type="error"
      :title="infoBlockedReason"
      :closable="false"
      show-icon
    />

    <el-alert
      v-if="isInfoChange && pendingChanges.length > 0"
      class="load-error"
      type="warning"
      :closable="false"
      show-icon
      :title="`该任务已有 ${pendingChanges.length} 条待审批变更，同一字段再次提交会覆盖旧单。`"
    >
      <div class="pending-list">
        <span v-for="record in pendingChanges" :key="record.id" class="pending-item">
          <span class="mono">{{ record.changeNo || '—' }}</span>
          {{ record.details.map((detail) => detail.fieldLabel).join('、') || '—' }}
          <ElderlyChip
            :text="infoChangeStatusText(record.status, record.statusText)"
            :tone="infoChangeStatusTone(record.status)"
          />
        </span>
      </div>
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

    <NcCard v-if="loading" padding="lg">
      <el-skeleton :rows="10" animated />
    </NcCard>

    <template v-else>
      <div
        v-if="!isCreate && applicationNo"
        class="mode-banner"
        :class="{ 'is-info-change': isInfoChange, 'is-stop-completion': isStopCompletion }"
      >
        <span>{{
          isInfoChange
            ? '信息变更模式'
            : isStopCompletion
              ? '数据补全模式'
              : isView
                ? '查看模式'
                : '编辑模式'
        }}</span>
        <strong>{{ applicationNo }}</strong>
        <span v-if="form.status === 'Confirmed'">已确认</span>
        <span v-else-if="form.status === 'Stopped'">已停发</span>
        <span v-else>草稿</span>
        <span v-if="isInfoChange && infoTask" class="mono">任务 #{{ infoTask.id }}</span>
      </div>

      <div v-if="isStopCompletion" class="info-change-note">
        数据补全模式：请补全建档缺失信息，点击「保存并进入停发」后自动进入停发登记；停发完成后进入档案输出。
      </div>

      <div v-if="isInfoChange" class="info-change-note">
        仅可修改：联系电话、家庭住址（五级区划 + 门牌）、社保卡、代办人 / 代领人。
        姓名、身份证、户籍、享受类别与身份比对结果不能通过信息变更修改；请走人工核实、
        迁出 / 停旧建新或高龄复核流程。提交后为待审批状态，不会立即改档案。
      </div>

      <div class="section-tabs" role="tablist" aria-label="申请登记分节">
        <button
          v-for="tab in sectionTabs"
          :key="tab.value"
          type="button"
          class="section-tab"
          :class="{ 'is-active': activeSection === tab.value }"
          @click="activeSection = tab.value"
        >
          {{ tab.label }}
        </button>
      </div>

      <!-- ── 基本信息（申请人 + 户籍住址 + 社保卡） ───────────────── -->
      <div v-show="activeSection === 0" class="section-stack">
        <NcCard title="申请人信息">
          <div class="form-grid">
            <label class="field">
              <span class="field-label">申请人姓名 *</span>
              <el-input v-model="form.name" :readonly="fieldReadonly('name')" maxlength="50" />
            </label>
            <label class="field">
              <span class="field-label">身份证号码 *</span>
              <div class="inline-field">
                <el-input
                  v-model="form.idCard"
                  :readonly="fieldReadonly('idCard')"
                  maxlength="18"
                  @blur="handleIdCardBlur"
                />
                <el-button :icon="Picture" @click="openArchivePhotos">档案照片</el-button>
                <el-button
                  v-if="!fieldReadonly('idCard')"
                  :icon="Camera"
                  :loading="ocrRunning"
                  @click="triggerOcr"
                >
                  识别
                </el-button>
              </div>
              <input
                ref="ocrInputRef"
                type="file"
                accept="image/*"
                class="hidden-file"
                @change="handleOcrFile"
              />
            </label>
            <label class="field">
              <span class="field-label">联系电话 *</span>
              <el-input v-model="form.phone" :readonly="fieldReadonly('phone')" maxlength="30" />
            </label>
            <label class="field">
              <span class="field-label">性别（自动）</span>
              <el-input :model-value="form.gender" readonly />
            </label>
            <label class="field">
              <span class="field-label">出生日期（自动）</span>
              <el-input :model-value="form.birthDate || ''" readonly />
            </label>
            <label class="field">
              <span class="field-label">当前年龄（自动）</span>
              <el-input :model-value="age === null ? '' : `${age} 周岁`" readonly />
            </label>
          </div>

          <el-alert
            v-if="idCardDuplicate?.exists"
            class="idcard-duplicate-alert"
            type="warning"
            :title="idCardDuplicateTitle"
            :closable="false"
            show-icon
          >
            <div v-if="idCardDuplicate.items.length > 0" class="idcard-duplicate-list">
              <div
                v-for="item in idCardDuplicate.items"
                :key="item.id"
                class="idcard-duplicate-item"
              >
                <span>{{ item.name }}（{{ item.applicationNo }}，{{ item.statusText }}）</span>
                <el-button link type="primary" @click="openExistingApplication(item.id)">
                  查看档案
                </el-button>
              </div>
            </div>
          </el-alert>
        </NcCard>

        <NcCard title="户籍与住址">
          <p v-if="addressScopeLoading" class="section-note">正在读取经办机构区划…</p>
          <p v-else-if="addressScopeError" class="section-note scope-warning">
            {{ addressScopeError }}
          </p>
          <p v-else-if="addressUnavailable" class="section-note scope-warning">
            当前账号未绑定任何区划，地址不可选择。请先到「用户与权限管理 → 经办机构管理」为本单位补齐省/市/县/镇/村后再录入。
          </p>
          <p v-else-if="addressScope" class="section-note">
            {{ addressScope.scopeDescription }}
          </p>

          <p class="section-note">户籍地址（限本单位管辖范围）</p>
          <div class="address-block">
            <AddressCascader
              v-model:province="form.hukouProvince"
              v-model:city="form.hukouCity"
              v-model:district="form.hukouCounty"
              v-model:town="form.hukouTown"
              v-model:village="form.hukouVillage"
              :disabled="cascaderDisabled('hukou')"
              :locked-level="addressScope?.lockLevel ?? 0"
            />
          </div>

          <p class="section-note section-note--spaced">家庭住址（独立区划 · 全国可选）</p>
          <div class="address-block">
            <AddressCascader
              v-model:province="form.familyProvince"
              v-model:city="form.familyCity"
              v-model:district="form.familyCounty"
              v-model:town="form.familyTown"
              v-model:village="form.familyVillage"
              :disabled="cascaderDisabled('family')"
              :locked-level="0"
            />
            <label class="field">
              <span class="field-label">家庭详细地址（门牌号）</span>
              <el-input
                v-model="form.detailAddress"
                :readonly="fieldReadonly('detailAddress')"
                placeholder="如：柳树村99号"
              />
            </label>
          </div>
        </NcCard>

        <NcCard title="社保卡信息">
          <div class="form-grid">
            <label class="field">
              <span class="field-label">社保卡开户行 *</span>
              <el-input v-model="form.bankName" :readonly="fieldReadonly('bankName')" maxlength="100" />
            </label>
            <label class="field">
              <span class="field-label">社保卡账号 *</span>
              <el-input v-model="form.bankAccount" :readonly="fieldReadonly('bankAccount')" maxlength="50" />
            </label>
          </div>
        </NcCard>
      </div>

      <!-- ── 代办代领 ─────────────────────────────────────────────── -->
      <div v-show="activeSection === 1" class="section-stack">
        <NcCard title="代办人 / 代领人">
          <p class="group-title">代办人（代为申请办理）</p>
          <div class="form-grid">
            <label class="field">
              <span class="field-label">代办人姓名</span>
              <el-input v-model="form.agentName" :readonly="fieldReadonly('agentName')" maxlength="50" />
            </label>
            <label class="field">
              <span class="field-label">与申请人关系</span>
              <el-input v-model="form.agentRelation" :readonly="fieldReadonly('agentRelation')" maxlength="50" />
            </label>
          </div>

          <p class="group-title group-title--spaced">代领人（代领补贴款项）</p>
          <div class="form-grid">
            <label class="field">
              <span class="field-label">代领人姓名</span>
              <el-input v-model="form.agentReceiveName" :readonly="fieldReadonly('agentReceiveName')" maxlength="50" />
            </label>
            <label class="field">
              <span class="field-label">与申请人关系</span>
              <el-input
                v-model="form.agentReceiveRelation"
                :readonly="fieldReadonly('agentReceiveRelation')"
                maxlength="50"
              />
            </label>
            <label class="field field--wide">
              <span class="field-label">代领原因</span>
              <el-input v-model="form.agentReceiveReason" :readonly="fieldReadonly('agentReceiveReason')" maxlength="200" />
            </label>
            <label class="field">
              <span class="field-label">代领人社保卡开户行</span>
              <el-input
                v-model="form.agentReceiveBankName"
                :readonly="fieldReadonly('agentReceiveBankName')"
                maxlength="100"
              />
            </label>
            <label class="field">
              <span class="field-label">代领人社保卡账号</span>
              <el-input
                v-model="form.agentReceiveBankAccount"
                :readonly="fieldReadonly('agentReceiveBankAccount')"
                maxlength="50"
              />
            </label>
          </div>
        </NcCard>
      </div>

      <!-- ── 判定认证 ─────────────────────────────────────────────── -->
      <div v-show="activeSection === 2" class="section-stack">
        <NcCard title="享受类别与补发计算">
          <div class="evaluate-bar">
            <el-button
              type="primary"
              :loading="evaluating"
              :disabled="isView"
              @click="runEvaluation(true)"
            >
              判定
            </el-button>
            <span v-if="evaluated" class="evaluate-message">
              判定完成：{{ categoryText }}，月标准 {{ formatMoney(monthlyAmount) }} 元/月
            </span>
          </div>

          <div class="form-grid">
            <label class="field">
              <span class="field-label">享受类别判定</span>
              <el-select
                v-model="form.category"
                :disabled="isView"
                @change="handleCategoryChange"
              >
                <el-option
                  v-for="option in categoryOptions"
                  :key="option.value"
                  :label="option.label"
                  :value="option.value"
                />
              </el-select>
            </label>
            <label class="field">
              <span class="field-label">月补贴标准</span>
              <el-input :model-value="`${formatMoney(monthlyAmount)} 元/月`" readonly />
            </label>
            <label class="field">
              <span class="field-label">身份比对结果</span>
              <el-input :model-value="form.identityFlag" readonly />
            </label>
            <label class="field">
              <span class="field-label">身份生效月</span>
              <el-date-picker
                v-model="form.identityEffectiveMonth"
                type="month"
                value-format="YYYY-MM"
                :disabled="isView || !form.isSpecialCase"
                placeholder="该月起按高补贴档"
                style="width: 100%"
                @change="recalcSpecialPayback"
              />
            </label>
            <label class="field">
              <span class="field-label">受理日期</span>
              <el-date-picker
                v-model="form.applyDate"
                type="date"
                value-format="YYYY-MM-DD"
                :disabled="isView"
                style="width: 100%"
                @change="runEvaluation(false)"
              />
            </label>
            <label class="field">
              <span class="field-label">补发起算月</span>
              <el-date-picker
                v-model="form.paybackStartMonth"
                type="month"
                value-format="YYYY-MM"
                :disabled="isView || !form.isSpecialCase"
                style="width: 100%"
                @change="recalcSpecialPayback"
              />
            </label>
            <label class="field">
              <span class="field-label">补发止算月</span>
              <el-date-picker
                v-model="form.paybackEndMonth"
                type="month"
                value-format="YYYY-MM"
                :disabled="isView || !form.isSpecialCase"
                style="width: 100%"
                @change="recalcSpecialPayback"
              />
            </label>
            <label class="field">
              <span class="field-label">补发月数</span>
              <el-input :model-value="`${form.paybackMonths || 0} 个月`" readonly />
            </label>
            <label class="field">
              <span class="field-label">补发金额</span>
              <el-input :model-value="`${formatMoney(form.paybackAmount)} 元`" readonly />
            </label>
            <label class="field">
              <span class="field-label">计发年月（受理次月）</span>
              <el-input :model-value="form.issueStartMonth" readonly />
            </label>
            <label class="field">
              <span class="field-label">计发金额</span>
              <el-input :model-value="`${formatMoney(form.issueAmount)} 元/月`" readonly />
            </label>
          </div>

          <p class="group-title group-title--spaced">补发分段明细</p>
          <el-table v-if="segments.length > 0" :data="segments" size="small" border>
            <el-table-column label="类别" prop="categoryName" min-width="180" />
            <el-table-column label="起算月" prop="segmentStartMonth" width="110" />
            <el-table-column label="止算月" prop="segmentEndMonth" width="110" />
            <el-table-column label="月数" width="80">
              <template #default="{ row }">{{ row.months }} 个月</template>
            </el-table-column>
            <el-table-column label="金额" width="110" align="right">
              <template #default="{ row }">{{ formatMoney(row.segmentAmount) }} 元</template>
            </el-table-column>
          </el-table>
          <p v-else class="empty-segments">暂无补发分段</p>

          <div class="form-grid form-grid--single">
            <label class="field">
              <span class="field-label">补发原因（可选）</span>
              <el-select v-model="form.paybackReason" :disabled="isView" clearable>
                <el-option
                  v-for="option in paybackReasonOptions"
                  :key="option.value"
                  :label="option.label"
                  :value="option.value"
                />
              </el-select>
            </label>
          </div>

          <div class="special-case">
            <el-checkbox v-model="form.isSpecialCase" :disabled="isView">
              特殊情况处理（手动调整补发起止月份）
            </el-checkbox>
            <template v-if="form.isSpecialCase">
              <label class="field">
                <span class="field-label">特殊情况原因说明 *</span>
                <el-input
                  v-model="form.specialReason"
                  type="textarea"
                  :rows="3"
                  :readonly="isView"
                  placeholder="如：因身份登记信息纠错、材料延迟申报等，需手动调整补发起止月份"
                />
              </label>
              <p class="section-note">
                提示：补发起算月与止算月都留空 = 无补发；填写后补发月数/金额/分段按该区间立即重算，须与原因说明一致
              </p>
            </template>
          </div>
        </NcCard>
      </div>

      <!-- ── 信息变更：变更原因 / 银行卡生效月 ─────────────────────── -->
      <NcCard
        v-if="isInfoChange"
        class="info-change-card"
        title="变更说明"
        subtitle="提交后生成待审批变更单；电话 / 地址审批通过后立即生效，社保卡 / 代办人需复核。"
      >
        <label class="field">
          <span class="field-label">变更原因 *</span>
          <el-input
            v-model="infoReason"
            type="textarea"
            :rows="3"
            maxlength="500"
            show-word-limit
            placeholder="如：老人更换社保卡 / 联系电话已停用"
          />
        </label>

        <label v-if="infoHasBankField" class="field info-change-month">
          <span class="field-label">银行卡生效月</span>
          <el-date-picker
            v-model="infoEffectiveMonth"
            type="month"
            value-format="YYYY-MM"
            placeholder="选择生效月份"
            style="width: 100%"
          />
          <span class="section-note">默认下月生效；审批人可在审批时调整。</span>
        </label>

        <el-alert
          v-if="infoTouchedKeys.length > 0"
          class="info-change-touched"
          type="info"
          :closable="false"
          show-icon
          :title="`本次将提交 ${infoTouchedKeys.length} 项变更：${touchedFieldLabels}`"
        />
      </NcCard>

      <div class="bottom-bar">
        <div class="bottom-nav">
          <el-button :disabled="activeSection === 0" @click="goPrevious">上一页</el-button>
          <el-button
            :disabled="activeSection === lastSectionValue"
            @click="goNext"
          >
            下一页
          </el-button>
        </div>
        <div class="bottom-actions">
          <template v-if="isInfoChange">
            <el-button @click="backToList">取消</el-button>
            <el-button
              type="primary"
              :loading="saving"
              :disabled="Boolean(infoBlockedReason)"
              @click="save(false)"
            >
              提交变更
            </el-button>
          </template>
          <template v-else>
            <el-button v-if="isView" @click="backToList">返回列表</el-button>
            <template v-if="isStopCompletion">
              <el-button @click="backToList">取消</el-button>
              <el-button
                type="primary"
                :loading="saving"
                :disabled="!isSavable"
                @click="save(false)"
              >
                保存并进入停发
              </el-button>
            </template>
            <template v-else>
              <el-button
                v-if="isSavable"
                :loading="saving"
                @click="save(false)"
              >
                保存草稿
              </el-button>
              <el-button
                v-if="showSaveAndConfirm"
                type="primary"
                :loading="saving"
                @click="save(true)"
              >
                保存并确认
              </el-button>
            </template>
          </template>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.elderly-form-page {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.load-error {
  margin: 0;
}

.mode-banner {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
  padding: 10px 14px;
  border-left: 3px solid var(--nc-seal);
  border-radius: var(--nc-radius-sm);
  background: var(--nc-seal-soft);
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
}

.mode-banner strong {
  font-family: var(--nc-font-mono);
  color: var(--nc-ink);
}

/* 信息变更模式：改用赭金，与编辑模式的朱砂区分 */
.mode-banner.is-info-change {
  border-left-color: var(--nc-amber);
  background: var(--nc-amber-soft);
}

.info-change-note {
  padding: 10px 14px;
  border: 1px dashed var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background: var(--nc-paper-2);
  color: var(--nc-muted);
  font-size: var(--nc-text-sm);
  line-height: 1.7;
}

.pending-list {
  display: flex;
  flex-direction: column;
  gap: 4px;
  margin-top: 6px;
}

.pending-item {
  display: inline-flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  font-size: var(--nc-text-sm);
}

.mono {
  font-family: var(--nc-font-mono);
}

.info-change-card :deep(.field + .field) {
  margin-top: 14px;
}

.info-change-month {
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.info-change-touched {
  margin-top: 14px;
}

.section-tabs {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(0, 1fr));
  gap: 10px;
}

.section-tab {
  padding: 11px 12px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background: var(--nc-paper);
  color: var(--nc-ink-2);
  font-size: var(--nc-text-base);
  cursor: pointer;
}

.section-tab.is-active {
  border-color: var(--nc-seal);
  background: var(--nc-seal-soft);
  color: var(--nc-seal);
  font-weight: 700;
}

.section-stack {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.form-grid {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 12px 14px;
}

.form-grid--single {
  grid-template-columns: minmax(0, 1fr);
  margin-top: 14px;
}

.field {
  display: flex;
  flex-direction: column;
  gap: 6px;
  min-width: 0;
}

.field--wide {
  grid-column: span 2;
}

.field-label {
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
}

.inline-field {
  display: flex;
  gap: 8px;
}

.inline-field :deep(.el-input) {
  flex: 1;
}

.hidden-file {
  display: none;
}

.section-note {
  margin: 0 0 10px;
  color: var(--nc-muted);
  font-size: var(--nc-text-sm);
  line-height: 1.6;
}

.section-note--spaced {
  margin-top: 18px;
}

.scope-warning {
  color: var(--el-color-danger);
}

.address-block {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.group-title {
  margin: 0 0 10px;
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-md);
  font-weight: 700;
}

.group-title--spaced {
  margin-top: 18px;
}

.evaluate-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
  margin-bottom: 14px;
}

.evaluate-message {
  color: var(--nc-seal);
  font-size: var(--nc-text-sm);
}

.empty-segments {
  margin: 0;
  padding: 14px;
  border: 1px dashed var(--nc-line-faint);
  border-radius: var(--nc-radius-sm);
  color: var(--nc-muted);
  font-size: var(--nc-text-sm);
  text-align: center;
}

.special-case {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin-top: 18px;
  padding-top: 14px;
  border-top: 1px dashed var(--nc-line-faint);
}

.bottom-bar {
  position: sticky;
  bottom: 0;
  z-index: 10;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 12px 16px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background: var(--nc-paper);
  box-shadow: 0 -2px 8px rgba(0, 0, 0, 0.06);
}

.bottom-nav,
.bottom-actions {
  display: flex;
  gap: 10px;
}

@media (max-width: 1100px) {
  .form-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

.idcard-duplicate-alert {
  margin-top: 12px;
}

.idcard-duplicate-list {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.idcard-duplicate-item {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}

@media (max-width: 700px) {
  .section-tabs,
  .form-grid {
    grid-template-columns: minmax(0, 1fr);
  }

  .field--wide {
    grid-column: auto;
  }

  .bottom-bar {
    flex-direction: column;
    align-items: stretch;
  }

  .bottom-nav,
  .bottom-actions {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
</style>
