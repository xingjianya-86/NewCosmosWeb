<script setup lang="ts">
import { computed, onMounted, reactive, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Delete, Plus } from '@element-plus/icons-vue'
import NcCard from '@/components/NcCard.vue'
import AddressCascader from '@/components/AddressCascader.vue'
import { getIcd10 } from '@/api/icd10'
import { judgeSeverity, judgeSeverityByCost } from '@/api/aiJudge'
import type { AiSeverityResult } from '@/api/aiJudge'
import { formatMoney } from '../format'
import { createMember, createSupporter } from './formModel'
import {
  DISABILITY_LEVEL_OPTIONS,
  DISABILITY_TYPE_OPTIONS,
  DISEASE_CATEGORY_OPTIONS,
  EDUCATION_LEVEL_OPTIONS,
  EMPLOYMENT_STATUS_OPTIONS,
  ETHNICITY_OPTIONS,
  GENDER_OPTIONS,
  HEALTH_STATUS_OPTIONS,
  HUKOU_TYPE_OPTIONS,
  INCOME_SOURCE_OPTIONS,
  MARITAL_STATUS_OPTIONS,
  PERSON_TYPE_OPTIONS,
  POLITICAL_STATUS_OPTIONS,
  RELATION_OPTIONS,
  SUPPORT_RELATION_OPTIONS,
  type SelectOption,
} from './options'
import type {
  ApplicationFormMember,
  ApplicationFormModel,
  ApplicationFormSupporter,
} from './types'
import type { ChangeManagementFilters } from '@/types/changeManagement'
import MemberChangeReasonDialog from './MemberChangeReasonDialog.vue'
import { deriveHealthStatus, normalizeHealthStatus, parseDisabilityCertificate } from './healthStatus'
import { ageFromBirthDate, getIdCardError, normalizeIdCard, parseIdCard } from './validation'

/** 逐人增/减员原因登记结果（家庭成员变更模式，与 MemberChangeReasonDialog 载荷同构）。 */
interface MemberChangeReasonPayload {
  reasonCode: string
  reasonName: string
  eventDate: string
  eventTime: string | null
  remark: string | null
}

const props = defineProps<{
  form: ApplicationFormModel
  /** 查看/复核模式：即使状态仍为草稿（mode=review）也整步禁用。 */
  readonly?: boolean
  /**
   * 变更入口模式（家庭成员变更 / 家庭信息修正 / 编辑家庭信息）：档案已是已审批状态，
   * 但桌面 `IsStep2Editable` 对这些模式放行整步编辑——此时「非草稿」不再是禁用理由。
   */
  nonDraftEditable?: boolean
  /** 家庭成员变更模式：增/减成员先弹逐人原因登记（桌面 Add/Remove 命令的弹出分支）。 */
  memberChangeMode?: boolean
  /** 增/减员原因字典选项（家庭成员变更模式下由表单页加载传入）。 */
  changeFilters?: ChangeManagementFilters | null
}>()

const emit = defineEmits<{
  'member-added-with-reason': [payload: { member: ApplicationFormMember; reason: MemberChangeReasonPayload }]
  'member-removed-with-reason': [payload: { memberId: number; reason: MemberChangeReasonPayload }]
}>()

const reasonDialog = reactive<{
  visible: boolean
  kind: 'add' | 'remove'
  memberName: string
}>({
  visible: false,
  kind: 'add',
  memberName: '',
})
let reasonResolver: ((value: MemberChangeReasonPayload | null) => void) | null = null

function askMemberChangeReason(
  kind: 'add' | 'remove',
  memberName = '',
): Promise<MemberChangeReasonPayload | null> {
  return new Promise((resolve) => {
    reasonResolver = resolve
    reasonDialog.kind = kind
    reasonDialog.memberName = memberName
    reasonDialog.visible = true
  })
}

function handleReasonConfirm(payload: MemberChangeReasonPayload): void {
  const resolve = reasonResolver
  reasonResolver = null
  reasonDialog.visible = false
  resolve?.(payload)
}

function handleReasonCancel(): void {
  const resolve = reasonResolver
  reasonResolver = null
  reasonDialog.visible = false
  resolve?.(null)
}

/**
 * 赡养卡全量字段由后端 DTO 末尾追加（个人信息/地址/健康残疾/就业收入/自家人口），
 * 共享 types.ts 不在本次改动范围，这里做局部扩展读取。
 * 旧数据缺字段时运行时为 undefined，模板按空值展示，不报错。
 */
type SupporterRow = ApplicationFormSupporter & {
  personType: string
  phone: string
  ethnicity: string
  maritalStatus: string
  educationLevel: string
  politicalStatus: string
  hukouType: string
  healthStatus: string
  employmentStatus: string
  workUnit: string
  mainIncomeSource: string
  monthlyIncomeCapacity: number | null
  supportMonths: number | null
  supporterFamilySize: number | null
  address: string
  hukouProvince: string
  hukouCity: string
  hukouDistrict: string
  hukouTown: string
  homeProvince: string
  homeCity: string
  homeDistrict: string
  homeTown: string
  homeVillage: string
  homeAddress: string
  diseaseCode: string
  diseaseCategory: string
  secondaryDiseaseName: string
  isSevereDisease: boolean
  medicalSelfPaid12m: number | null
  disabilityType: string
  disabilityLevel: string
  disabilityCertificateNo: string
}

/** 新增赡养人时补齐全量默认值；已加载行由后端返回的字段覆盖。 */
function createSupporterRow(overrides: Partial<SupporterRow> = {}): SupporterRow {
  return {
    ...createSupporter(),
    personType: '赡养',
    phone: '',
    ethnicity: 'Han',
    maritalStatus: '',
    educationLevel: '',
    politicalStatus: '',
    hukouType: 'Rural',
    healthStatus: '健康或良好',
    employmentStatus: '',
    workUnit: '',
    mainIncomeSource: '',
    monthlyIncomeCapacity: null,
    supportMonths: 12,
    supporterFamilySize: null,
    address: '',
    hukouProvince: '',
    hukouCity: '',
    hukouDistrict: '',
    hukouTown: '',
    homeProvince: '',
    homeCity: '',
    homeDistrict: '',
    homeTown: '',
    homeVillage: '',
    homeAddress: '',
    diseaseCode: '',
    diseaseCategory: '',
    secondaryDiseaseName: '',
    isSevereDisease: false,
    medicalSelfPaid12m: null,
    disabilityType: '',
    disabilityLevel: '',
    disabilityCertificateNo: '',
    ...overrides,
  }
}

/**
 * 共同生活成员地址/疾病字段由后端 DTO 末尾追加，
 * 共享 types.ts 不在本次改动范围，这里做局部扩展读取。
 */
type MemberRow = ApplicationFormMember & {
  homeProvince: string
  homeCity: string
  homeDistrict: string
  homeTown: string
  homeVillage: string
  diseaseCode: string
}

const members = computed(() => props.form.members)
const supporters = computed(() => props.form.supporters as SupporterRow[])

/** 疾病编码变更：共享 ICD-10 查询回填病名/一级分类；只填空值，不覆盖手工修改。 */
async function handleMemberDiseaseCodeChange(member: MemberRow): Promise<void> {
  const code = member.diseaseCode.trim()
  if (!code) return
  try {
    const result = await getIcd10(code)
    if (member.diseaseCode.trim().toLowerCase() !== code.toLowerCase()) return
    if (!member.diseaseName?.trim() && result.name) member.diseaseName = result.name
    if (!member.diseaseCategory && result.category) {
      member.diseaseCategory = result.category
      deriveRowHealth(member) // 程序化回填一级疾病：@change 不触发，函数直调派生
    }
    // 名称为空 = ICD-10 字典未命中：名称不可信，不判定。
    if (!result.name?.trim() || isReadonly.value) return
    void requestRowAiJudgment(member, code, result.name, () => member.diseaseCode)
  } catch {
    // 字典查询失败不阻断手工录入。
  }
}

async function handleSupporterDiseaseCodeChange(supporter: SupporterRow): Promise<void> {
  const code = supporter.diseaseCode.trim()
  if (!code) return
  try {
    const result = await getIcd10(code)
    if (supporter.diseaseCode.trim().toLowerCase() !== code.toLowerCase()) return
    if (!supporter.secondaryDiseaseName?.trim() && result.name) {
      supporter.secondaryDiseaseName = result.name
    }
    if (!supporter.diseaseCategory && result.category) {
      supporter.diseaseCategory = result.category
      deriveRowHealth(supporter) // 程序化回填一级疾病：@change 不触发，函数直调派生
    }
    if (!result.name?.trim() || isReadonly.value) return
    void requestRowAiJudgment(supporter, code, result.name, () => supporter.diseaseCode)
  } catch {
    // 字典查询失败不阻断手工录入。
  }
}

/**
 * 计赡养费人口（年赡养费乘数，独立于申请表家庭人口）：
 * 默认取后端返回的 alimonyFamilySize（为空回退申请表家庭人口），可按依法应赡养人口人工修改。
 * 共同生活成员可能是赡养人无赡养义务的同辈亲属，因此成员增减不会自动改写本值。
 * 旧响应缺字段时按共同生活成员数兜底（含户主）。
 */
const alimonyFamilySizeValue = computed(() => {
  const declared = Number(props.form.alimonyFamilySize)
  if (Number.isFinite(declared) && declared > 0) {
    return Math.trunc(declared)
  }

  const list = members.value
  if (list.length === 0) return 1
  const hasHouseholdHead = list.some((item) => item.isHouseholdHead || item.isApplicant)
  return hasHouseholdHead ? list.length : list.length + 1
})

/** 修改计赡养费人口：正整数，最小 1；清空/非法值回退 1。 */
function handleAlimonyFamilySizeChange(value: number | null | undefined): void {
  const next = Number(value)
  props.form.alimonyFamilySize = Number.isFinite(next) && next > 0 ? Math.trunc(next) : 1
}

/** 月数缺省 12（旧版默认口径）。 */
function supportMonthsOf(supporter: SupporterRow): number {
  const value = Number(supporter.supportMonths)
  return Number.isFinite(value) && value > 0 ? Math.trunc(value) : 12
}

/** 年赡养费只读派生：round(月费 × 月数 × 计赡养费人口, 2)，与 Core Supporter 同口径。 */
function annualSupportFeeOf(supporter: SupporterRow): number {
  const monthly = Number(supporter.monthlySupportFee ?? 0)
  if (!Number.isFinite(monthly) || monthly <= 0) return 0
  return Math.round(monthly * supportMonthsOf(supporter) * alimonyFamilySizeValue.value * 100) / 100
}

/** 记录关闭赡养能力前的月费，重新打开时恢复（不覆盖用户重填值）。 */
const supportFeeBackup = new WeakMap<object, number>()

function syncSupporterFees(supporter: SupporterRow): void {
  // 旧数据兼容：没有月数字段且年费>0、月费=0 → 月费=round(年费/12,2)、月数=12。
  if (!(Number(supporter.supportMonths) > 0)) {
    if (
      Number(supporter.monthlySupportFee ?? 0) <= 0
      && Number(supporter.annualSupportFee ?? 0) > 0
    ) {
      supporter.monthlySupportFee =
        Math.round((Number(supporter.annualSupportFee) / 12) * 100) / 100
    }
    supporter.supportMonths = 12
  }

  const annual = annualSupportFeeOf(supporter)
  if (supporter.annualSupportFee !== annual) supporter.annualSupportFee = annual
}

function handleMonthlySupportFeeChange(
  supporter: SupporterRow,
  value: number | null | undefined,
): void {
  supporter.monthlySupportFee = value ?? null
  syncSupporterFees(supporter)
}

function handleSupportMonthsChange(
  supporter: SupporterRow,
  value: number | null | undefined,
): void {
  supporter.supportMonths = value !== null && value !== undefined && value > 0 ? Math.trunc(value) : 12
  syncSupporterFees(supporter)
}

function handleSupportAbilityChange(
  supporter: SupporterRow,
  value: boolean | string | number,
): void {
  const enabled = value === true
  supporter.isSupportAbility = enabled

  if (enabled) {
    if (Number(supporter.monthlySupportFee ?? 0) <= 0) {
      const backup = supportFeeBackup.get(supporter)
      if (backup !== undefined) supporter.monthlySupportFee = backup
    }
    supportFeeBackup.delete(supporter)
  } else {
    const monthly = Number(supporter.monthlySupportFee ?? 0)
    if (monthly > 0) supportFeeBackup.set(supporter, monthly)
    supporter.monthlySupportFee = 0
  }

  syncSupporterFees(supporter)
}

/** 户主（申请人）信息只在第 1 步维护，旧版共同生活成员列表排除户主。 */
const visibleMembers = computed<MemberRow[]>(() =>
  members.value.filter((item) => !item.isHouseholdHead && !item.isApplicant) as MemberRow[],
)

/** 非草稿（已提交/审批中/已通过等）或查看/复核模式只读，禁用全部输入。 */
const isReadonly = computed(
  () => (props.form.status !== 'Draft' && !props.nonDraftEditable) || Boolean(props.readonly),
)

/**
 * 结构操作（成员 / 赡养人增减）的悬浮提示：只读态无提示（禁用由 `isReadonly` 承担）；
 * 变更入口模式下按钮已放行，保存时由 ApplicationFormView 的接管链处理——检出增减即弹
 * 「家庭成员变更」确认并停旧建新、写变更记录（桌面 TryTakeOverMemberChangeAsync 同款语义）。
 */
const structuralHintTitle = computed(() =>
  props.nonDraftEditable
    ? '在保档案：保存时检测到成员增减将确认转入家庭成员变更（停止旧档案并建立新档案）'
    : undefined,
)

/**
 * 赡养抚养扶养人的增减：与共同生活成员同一套锁定/提示（2026-11 赡养增减接管链放开）。
 *
 * 曾单独禁用（`supporterStructuralLocked`）：成员变更端点拒绝赡养行、增员固定落 SharedLiving，
 * 放行会把结构变更原地写进在保档案且不留变更记录。现已扩展
 * `MemberChangeRequest` 元素的 `memberCategory` 维度（增员显式声明 Support、减员与库内类别比对）
 * 并同步服务端守卫 `ApplicationFormService.DetectRosterStructuralChangeAsync` 的检测口径——
 * 保存时检出赡养增减同样弹「家庭成员变更」确认并停旧建新、写变更记录，三侧（桌面/服务端/前端）
 * 同口径。禁用只剩只读态（`isReadonly`），提示复用 `structuralHintTitle`。
 */

// ── 主要收入来源下拉（成员 / 赡养人共用）──────────────────────────────
// 选项词表见 options.INCOME_SOURCE_OPTIONS（value=字典 item_key）；
// 服务端 GET 已过 DictValueMapper.ToFormIncomeSource 转中文，与 key 选项对不上，
// 历史自由文本（务农/务工/养老金…）更是永不在词表里——两种情况都靠这里追加原值兜底，
// 保证回显不是裸值、且 allow-create 能继续编辑（与 CaregiverList 关系字段同法）。
function incomeSourceOptions(current?: string): SelectOption[] {
  const value = (current ?? '').trim()
  if (!value || INCOME_SOURCE_OPTIONS.some((item) => item.value === value)) {
    return INCOME_SOURCE_OPTIONS
  }
  return [...INCOME_SOURCE_OPTIONS, { label: value, value }]
}

// ── 身体状况即时派生（残疾证号 / 疾病分类 / 重病勾选 / 年龄）────────
// 成员与赡养人同构：程序化赋值必须函数直调，@change 只覆盖用户手选；
// 与 Core HealthStatusDeriver 同口径（见 healthStatus.ts）；
// 只读态不派生（展示后端已派生的值）；历史值由覆盖守卫保留。

/** 行级派生输入：成员/赡养人/AI 判定行结构上都满足（字段均可选，运行时取真实行值）。 */
type HealthDeriveRow = {
  diseaseCategory?: string | null
  disabilityType?: string | null
  disabilityLevel?: string | null
  age?: number | null
  idCard?: string | null
  isSevereDisease?: boolean | null
  healthStatus?: string | null
  hasDisability?: boolean
}

/** 年龄兜底：优先行上已有 age，为空再从身份证解析（失败按 <60 处理）。 */
function rowAge(row: HealthDeriveRow): number | null {
  if (typeof row.age === 'number' && Number.isFinite(row.age)) return row.age
  return parseIdCard(row.idCard)?.age ?? null
}

/** 重算本行身体状况并写回 row.healthStatus；成员行同步 hasDisability（徽标用）。 */
function deriveRowHealth(row: HealthDeriveRow): void {
  if (isReadonly.value) return
  row.healthStatus = deriveHealthStatus({
    diseaseCategory: row.diseaseCategory,
    disabilityType: row.disabilityType,
    disabilityLevel: row.disabilityLevel,
    age: rowAge(row),
    isSevereDisease: row.isSevereDisease,
    currentHealthStatus: row.healthStatus,
  })
  // 赡养人行没有 hasDisability 字段，不写（避免提交多余字段）。
  if ('hasDisability' in row) row.hasDisability = Boolean((row.disabilityType ?? '').trim())
}

/** 成员残疾证号变化：解析类型/等级后重算（清空证号 → 类型等级清空 → 身体状况回落）。 */
function handleMemberDisabilityCertChange(member: MemberRow): void {
  if (isReadonly.value) return
  const parsed = parseDisabilityCertificate(member.disabilityCertificateNo)
  member.disabilityType = parsed.type
  member.disabilityLevel = parsed.level
  deriveRowHealth(member)
}

/** 赡养人残疾证号变化：同成员（对齐桌面 OnDisabilityCertificateChanged）。 */
function handleSupporterDisabilityCertChange(supporter: SupporterRow): void {
  if (isReadonly.value) return
  const parsed = parseDisabilityCertificate(supporter.disabilityCertificateNo)
  supporter.disabilityType = parsed.type
  supporter.disabilityLevel = parsed.level
  deriveRowHealth(supporter)
}

// ── AI 重病判定接线（P0，2026-11-27）────────────────────────────
// 成员卡与赡养卡共用一套逻辑；口径唯一权威在 Core（ShouldAutoCheck 闸门 /
// AiJudgeConstants.FormatSuggestion / SevereDiseaseByCostRule），前端只负责触发与竞态丢弃。

/** 具备「是否重病」勾选的行（成员与赡养人同构）。 */
type SevereRow = { isSevereDisease: boolean }

/**
 * 行级人工否决态：true→false 只能来自用户点击，否决后本会话内 AI 只出建议、不再自动勾。
 * 按行对象弱引用（同 supportFeeBackup 先例），行删除后自动回收，不落库。
 */
const severeRejected = new WeakSet<object>()

/** 行级 AI 建议文案（组件内展示用，不落库）。 */
const aiSuggestions = reactive(new Map<object, string>())

function handleMemberSevereChange(member: MemberRow, value: boolean | string | number): void {
  if (value === false) severeRejected.add(member)
  deriveRowHealth(member)
}

function handleSupporterSevereChange(supporter: SupporterRow, value: boolean | string | number): void {
  if (value === false) severeRejected.add(supporter)
  deriveRowHealth(supporter)
}

function suggestionOf(row: object): string {
  return aiSuggestions.get(row) ?? ''
}

/** 建议条可见性：只读模式不展示；@close 只隐藏、不动勾选。 */
function dismissSuggestion(row: object): void {
  aiSuggestions.delete(row)
}

/** 病种口径判定：失败=无建议，静默降级（不弹提示、不阻塞保存）。 */
async function requestRowAiJudgment(
  row: SevereRow,
  code: string,
  name: string,
  readCode: () => string,
): Promise<void> {
  const sentCode = code.trim().toLowerCase()
  const sentRejected = severeRejected.has(row)
  aiSuggestions.delete(row) // 换输入即失效旧建议

  try {
    const result = await judgeSeverity({ name, code, userRejected: sentRejected })
    // 竞态丢弃（apply 时再读一次）：编码已变，或用户在此期间取消过勾选。
    if (readCode().trim().toLowerCase() !== sentCode) return
    if (severeRejected.has(row) !== sentRejected) return
    applyRowAiJudgment(row, result)
  } catch {
    // 失败=无建议（断网/未配置地址/超时）：静默，不影响表单保存。
  }
}

function applyRowAiJudgment(row: SevereRow, result: AiSeverityResult): void {
  if (result.verdict !== 'severe') {
    aiSuggestions.delete(row)
    return
  }
  // 只勾不取消：AI 永不把勾选改为 false。
  if (result.autoChecked && !row.isSevereDisease) {
    row.isSevereDisease = true
    deriveRowHealth(row) // 程序化勾选：@change 不触发，函数直调派生
  }
  if (result.suggestion) aiSuggestions.set(row, result.suggestion)
  else aiSuggestions.delete(row)
}

/** 费用口径判定（自付字段失焦/回车触发）；阈值缺失由服务端静默降级为不判定。 */
async function evaluateRowCost(row: SevereRow, readPaid: () => number | null): Promise<void> {
  if (isReadonly.value) return
  const paid = readPaid()
  if (paid === null || paid === undefined || paid <= 0) return

  const sentRejected = severeRejected.has(row)
  // 城乡档与表单其它判定同口径：HukouType 非 Urban 即农村档。
  const isRural = props.form.basic.hukouType !== 'Urban'
  try {
    const result = await judgeSeverityByCost({ selfPaid12m: paid, isRural, userRejected: sentRejected })
    if (severeRejected.has(row) !== sentRejected) return // 用户已否决，丢弃过期结果
    if (!result.severe || !result.suggestion) return
    if (result.autoChecked && !row.isSevereDisease) {
      row.isSevereDisease = true // 只勾不取消
      deriveRowHealth(row) // 程序化勾选：@change 不触发，函数直调派生
    }
    aiSuggestions.set(row, result.suggestion)
  } catch {
    // 失败=无建议：静默降级，不阻塞保存。
  }
}

function handleMemberSelfPaidChange(member: MemberRow): void {
  void evaluateRowCost(member, () => member.medicalSelfPaid12m)
}

function handleSupporterSelfPaidChange(supporter: SupporterRow): void {
  void evaluateRowCost(supporter, () => supporter.medicalSelfPaid12m)
}

/** 只读展示值：空值统一显示“—”。 */
function displayText(value: string | null | undefined): string {
  const text = (value ?? '').trim()
  return text || '—'
}

/** 选项值 → 中文文案；字典外的值原样显示。 */
function optionText(options: { label: string; value: string }[], value: string | null | undefined): string {
  const raw = (value ?? '').trim()
  if (!raw) return '—'
  return options.find((item) => item.value === raw)?.label ?? raw
}

/** 赡养卡「性别+年龄」只读展示（与 legacy GenderAgeDisplay 同口径）。 */
function supporterGenderAgeText(supporter: SupporterRow): string {
  const gender = (supporter.gender ?? '').trim()
  const age = supporter.age
  const hasAge = typeof age === 'number' && Number.isFinite(age)
  if (gender && hasAge) return `${gender} ${age}岁`
  if (gender) return gender
  if (hasAge) return `${age}岁`
  return '—'
}

/** 身份证 blur：规范化并自动解析性别/年龄（赡养卡无出生日期字段）。 */
function handleSupporterIdBlur(supporter: SupporterRow): void {
  supporter.idCard = normalizeIdCard(supporter.idCard)
  const info = parseIdCard(supporter.idCard)
  if (info) {
    supporter.gender = info.gender
    supporter.age = info.age
  }
  const issue = getIdCardError(supporter.idCard, false)
  if (issue) ElMessage.warning(issue)
  deriveRowHealth(supporter) // 年龄变化 → 身体状况重算（年龄≥60 档）
}

const duplicateIdCards = computed<Set<string>>(() => {
  const counts = new Map<string, number>()
  for (const member of members.value) {
    const idCard = normalizeIdCard(member.idCard)
    if (!idCard) continue
    counts.set(idCard, (counts.get(idCard) ?? 0) + 1)
  }
  const duplicates = new Set<string>()
  counts.forEach((count, idCard) => {
    if (count > 1) duplicates.add(idCard)
  })
  return duplicates
})

/* 行 key：避免新增/删除时复用错误输入框；WeakMap 保证同一成员稳定。 */
let keySeed = 0
const keyMap = new WeakMap<object, number>()
function rowKey(row: object): number {
  let key = keyMap.get(row)
  if (key === undefined) {
    keySeed += 1
    key = keySeed
    keyMap.set(row, key)
  }
  return key
}

/** 记录每个户主上次从第 1 步自动同步的值；页面内切步骤时不覆盖手工修改。 */
const headSyncState = new WeakMap<object, { name: string; idCard: string }>()

function syncIdentityFromIdCard(member: ApplicationFormMember): boolean {
  const info = parseIdCard(member.idCard)
  if (!info) return false
  member.gender = info.gender
  member.birthDate = info.birthDate
  member.age = info.age
  return true
}

function handleMemberIdBlur(member: ApplicationFormMember): void {
  member.idCard = normalizeIdCard(member.idCard)
  syncIdentityFromIdCard(member)
  const issue = memberIdIssue(member)
  if (issue) ElMessage.warning(issue)
  deriveRowHealth(member) // 年龄变化 → 身体状况重算（年龄≥60 档）
}

function handleBirthDateChange(member: ApplicationFormMember): void {
  const age = ageFromBirthDate(member.birthDate)
  if (age !== null) member.age = age
  deriveRowHealth(member) // 程序化写年龄 → 身体状况重算
}

function memberIdIssue(member: ApplicationFormMember): string {
  const idCard = normalizeIdCard(member.idCard)
  if (!idCard) return ''
  const error = getIdCardError(idCard, false)
  if (error) return error
  if (duplicateIdCards.value.has(idCard)) return '身份证号与家庭其他成员重复'
  return ''
}

async function addMember(): Promise<void> {
  if (isReadonly.value) return
  let reason: MemberChangeReasonPayload | null = null
  if (props.memberChangeMode) {
    // 家庭成员变更模式：先登记增员原因与事由日期（桌面 AddSharedLivingMemberAsync 同款，取消则不新增）
    reason = await askMemberChangeReason('add')
    if (!reason) return
  }
  members.value.push(createMember({ relation: '其他' }))
  if (reason) {
    emit('member-added-with-reason', {
      member: members.value[members.value.length - 1],
      reason,
    })
  }
}

async function removeMember(member: ApplicationFormMember): Promise<void> {
  if (isReadonly.value) return
  if (member.isHouseholdHead || member.isApplicant) {
    ElMessage.warning('户主信息请在第 1 步修改，不能在此删除')
    return
  }

  let reason: MemberChangeReasonPayload | null = null
  if (props.memberChangeMode) {
    // 家庭成员变更模式（桌面 RemoveFamilyMemberAsync 同款）：只弹减员原因登记，取消即不减员，
    // 不再叠加通用删除确认框（原因登记弹窗本身即确认步骤）。
    reason = await askMemberChangeReason('remove', member.name || '未命名')
    if (!reason) return
  } else {
    try {
      await ElMessageBox.confirm(
        `确定删除成员「${member.name || '未命名'}」吗？删除后需重新保存草稿。`,
        '删除成员',
        {
          type: 'warning',
          confirmButtonText: '删除',
          cancelButtonText: '取消',
          confirmButtonClass: 'el-button--danger',
        },
      )
    } catch {
      return
    }
  }

  const index = members.value.indexOf(member)
  if (index < 0) return

  members.value.splice(index, 1)
  if (reason) {
    emit('member-removed-with-reason', { memberId: member.id, reason })
  }
}

/** 自动/手动把第 1 步申请人同步到户主。 */
function syncHeadFromApplicant(): void {
  const basic = props.form.basic
  const name = basic.applicantName.trim()
  const idCard = normalizeIdCard(basic.applicantIdCard)

  for (const member of members.value) {
    if (!member.isHouseholdHead && !member.isApplicant) continue
    const previous = headSyncState.get(member) ?? { name: '', idCard: '' }
    /** 申请人成员以第 1 步为准；普通户主仅在未被手工改名时跟随。 */
    const followApplicant = member.isApplicant

    if (followApplicant || !member.name || member.name === previous.name) {
      member.name = name
    }
    if (followApplicant || !member.idCard || member.idCard === previous.idCard) {
      member.idCard = idCard
      syncIdentityFromIdCard(member)
    }
    if (!member.gender && basic.gender) member.gender = basic.gender
    if (!member.phone && basic.phone) member.phone = basic.phone

    headSyncState.set(member, { name: member.name, idCard: member.idCard })
  }
}

/** 载入的旧表单若没有户主，则把申请人或第一位成员补为户主。 */
function ensureHouseholdHead(): void {
  if (members.value.length === 0) return
  if (members.value.some((item) => item.isHouseholdHead)) return
  const head = members.value.find((item) => item.isApplicant) ?? members.value[0]
  head.isHouseholdHead = true
  // 关系值统一为字典显示值「本人/户主」（与 RELATION_OPTIONS 的 value 一致）；
  // 空值、'其他' 以及旧词表的 '户主' 都归一，否则下拉选不中、同表单两种写法并存。
  if (!head.relation || head.relation === '其他' || head.relation === '户主') {
    head.relation = '本人/户主'
  }
}

function addSupporter(): void {
  if (isReadonly.value) return
  supporters.value.push(
    createSupporterRow({
      // 赡养人独立户籍：默认带出申请人户籍，用户可改。
      hukouProvince: props.form.basic.hukouProvince,
      hukouCity: props.form.basic.hukouCity,
      hukouDistrict: props.form.basic.hukouDistrict,
      hukouTown: props.form.basic.hukouTown,
    }),
  )
}

async function removeSupporter(supporter: SupporterRow): Promise<void> {
  if (isReadonly.value) return
  let reason: MemberChangeReasonPayload | null = null
  if (props.memberChangeMode) {
    // 赡养人删除同属减员，成员变更模式只弹原因登记（桌面 RemoveFamilyMemberAsync 同款）
    reason = await askMemberChangeReason('remove', supporter.name || '未命名')
    if (!reason) return
  } else {
    try {
      await ElMessageBox.confirm(
        `确定删除赡养人「${supporter.name || '未命名'}」吗？`,
        '删除赡养人',
        {
          type: 'warning',
          confirmButtonText: '删除',
          cancelButtonText: '取消',
          confirmButtonClass: 'el-button--danger',
        },
      )
    } catch {
      return
    }
  }

  const index = supporters.value.indexOf(supporter)
  if (index >= 0) supporters.value.splice(index, 1)
  if (reason) {
    emit('member-removed-with-reason', { memberId: supporter.id, reason })
  }
}

/** 月费/月数/计赡养费人口任一变化都重算年费；外部换表单（加载/分类回填）也走同一入口。 */
watch(
  [supporters, () => props.form.alimonyFamilySize],
  () => {
    for (const supporter of supporters.value) syncSupporterFees(supporter)
  },
  { deep: true, immediate: true },
)

watch(
  () => [props.form.basic.applicantName, props.form.basic.applicantIdCard],
  () => syncHeadFromApplicant(),
)

onMounted(() => {
  ensureHouseholdHead()
  syncHeadFromApplicant()
})
</script>

<template>
  <div class="step-members">
    <NcCard title="共同生活成员">
      <template #actions>
        <el-button type="primary" :icon="Plus" :disabled="isReadonly" :title="structuralHintTitle" @click="addMember">新增人员</el-button>
      </template>

      <el-empty v-if="visibleMembers.length === 0" description="暂无共同生活成员，点击右上角“新增人员”添加">
        <el-button type="primary" :icon="Plus" :disabled="isReadonly" :title="structuralHintTitle" @click="addMember">新增人员</el-button>
      </el-empty>

      <div v-else class="member-list">
        <article
          v-for="(member, index) in visibleMembers"
          :key="rowKey(member)"
          class="member-card"
        >
          <header class="member-card__head">
            <div class="member-card__title">
              <span class="member-index">成员 {{ index + 1 }}</span>
              <span v-if="member.hasDisability" class="badge badge--warn">残疾</span>
              <span v-if="member.isSevereDisease" class="badge badge--warn">重病</span>
              <strong class="member-name">{{ member.name || '未命名成员' }}</strong>
            </div>

            <div class="member-card__actions">
              <el-button
                size="small"
                text
                type="danger"
                :icon="Delete"
                :disabled="isReadonly"
                :title="structuralHintTitle"
                @click="removeMember(member)"
              >
                删除
              </el-button>
            </div>
          </header>

          <!-- AI 重病建议条：仅 severe 时显示；关闭只隐藏，不动勾选。 -->
          <el-alert
            v-if="!isReadonly && suggestionOf(member)"
            :title="suggestionOf(member)"
            type="warning"
            show-icon
            :closable="true"
            class="ai-suggestion"
            @close="dismissSuggestion(member)"
          />

          <section class="member-section">
            <h4 class="member-section__title">个人信息</h4>
            <div class="member-grid">
              <label class="field">
                <span class="field__label">姓名 <i>*</i></span>
                <el-input v-model="member.name" maxlength="30" placeholder="请输入成员姓名" clearable :disabled="isReadonly" />
              </label>

              <label class="field" :class="{ 'field--error': Boolean(memberIdIssue(member)) }">
                <span class="field__label">身份证号</span>
                <el-input
                  v-model="member.idCard"
                  maxlength="18"
                  placeholder="请输入 18 位身份证号"
                  clearable
                  :disabled="isReadonly"
                  @blur="handleMemberIdBlur(member)"
                />
              </label>

              <label class="field">
                <span class="field__label">家庭关系</span>
                <el-select v-model="member.relation" filterable allow-create default-first-option :disabled="isReadonly">
                  <el-option
                    v-for="item in RELATION_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">性别</span>
                <el-select v-model="member.gender" clearable placeholder="身份证自动带出" :disabled="isReadonly">
                  <el-option
                    v-for="item in GENDER_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">出生日期</span>
                <el-date-picker
                  v-model="member.birthDate"
                  type="date"
                  value-format="YYYY-MM-DD"
                  placeholder="请选择出生日期"
                  :disabled="isReadonly"
                  @change="handleBirthDateChange(member)"
                />
              </label>

              <label class="field">
                <span class="field__label">年龄</span>
                <el-input-number
                  :model-value="member.age"
                  :min="0"
                  :max="130"
                  :controls="false"
                  placeholder="岁"
                  :disabled="isReadonly"
                  @update:model-value="member.age = $event ?? null"
                  @change="deriveRowHealth(member)"
                />
              </label>

              <label class="field">
                <span class="field__label">民族</span>
                <el-select v-model="member.ethnicity" filterable allow-create default-first-option clearable :disabled="isReadonly">
                  <el-option
                    v-for="item in ETHNICITY_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">文化程度</span>
                <el-select
                  v-model="member.educationLevel"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入文化程度"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in EDUCATION_LEVEL_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">婚姻状况</span>
                <el-select
                  v-model="member.maritalStatus"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入婚姻状况"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in MARITAL_STATUS_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">政治面貌</span>
                <el-select
                  v-model="member.politicalStatus"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入政治面貌"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in POLITICAL_STATUS_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">联系电话</span>
                <el-input v-model="member.phone" maxlength="20" placeholder="请输入手机号或固定电话" clearable :disabled="isReadonly" />
              </label>

              <label class="field">
                <span class="field__label">户口性质</span>
                <el-select v-model="member.hukouType" placeholder="请选择户口性质" :disabled="isReadonly">
                  <el-option
                    v-for="item in HUKOU_TYPE_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>
            </div>
            <p v-if="memberIdIssue(member)" class="field-error">{{ memberIdIssue(member) }}</p>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">家庭住址</h4>
            <div class="member-grid">
              <div class="field field--full">
                <AddressCascader
                  :province="member.homeProvince ?? ''"
                  :city="member.homeCity ?? ''"
                  :district="member.homeDistrict ?? ''"
                  :town="member.homeTown ?? ''"
                  :village="member.homeVillage ?? ''"
                  :disabled="isReadonly"
                  @update:province="member.homeProvince = $event"
                  @update:city="member.homeCity = $event"
                  @update:district="member.homeDistrict = $event"
                  @update:town="member.homeTown = $event"
                  @update:village="member.homeVillage = $event"
                />
              </div>

              <label class="field field--full">
                <span class="field__label">详细地址</span>
                <el-input
                  v-model="member.homeAddress"
                  maxlength="120"
                  placeholder="请输入详细地址（门牌号、楼栋等）"
                  clearable
                  :disabled="isReadonly"
                />
              </label>
            </div>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">户籍地址</h4>
            <div class="member-grid">
              <label class="field">
                <span class="field__label">省份</span>
                <el-input
                  :model-value="displayText(props.form.basic.hukouProvince)"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">城市</span>
                <el-input
                  :model-value="displayText(props.form.basic.hukouCity)"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">区县</span>
                <el-input
                  :model-value="displayText(props.form.basic.hukouDistrict)"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">乡镇</span>
                <el-input
                  :model-value="displayText(props.form.basic.hukouTown)"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>
            </div>
            <p class="field-note">户籍地址与户主一致，请在第 1 步修改。</p>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">健康与残疾信息</h4>
            <div class="member-grid">
              <label class="field">
                <span class="field__label">健康状态</span>
                <el-input
                  :model-value="optionText(HEALTH_STATUS_OPTIONS, normalizeHealthStatus(member.healthStatus))"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">残疾类型</span>
                <el-input
                  :model-value="optionText(DISABILITY_TYPE_OPTIONS, member.disabilityType)"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">残疾等级</span>
                <el-input
                  :model-value="optionText(DISABILITY_LEVEL_OPTIONS, member.disabilityLevel)"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">残疾证号</span>
                <el-input
                  v-model="member.disabilityCertificateNo"
                  maxlength="30"
                  placeholder="无残疾可留空"
                  clearable
                  :disabled="isReadonly"
                  @change="handleMemberDisabilityCertChange(member)"
                />
              </label>

              <label class="field field--switch">
                <span class="field__label">是否重病</span>
                <el-checkbox
                  v-model="member.isSevereDisease"
                  :disabled="isReadonly"
                  @change="handleMemberSevereChange(member, $event)"
                />
              </label>

              <label class="field">
                <span class="field__label">疾病编码（ICD-10）</span>
                <el-input
                  v-model="member.diseaseCode"
                  maxlength="20"
                  placeholder="如 A00.900"
                  clearable
                  :disabled="isReadonly"
                  @change="handleMemberDiseaseCodeChange(member)"
                />
              </label>

              <label class="field">
                <span class="field__label">一级疾病</span>
                <el-select
                  v-model="member.diseaseCategory"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入一级疾病"
                  :disabled="isReadonly"
                  @change="deriveRowHealth(member)"
                >
                  <el-option
                    v-for="item in DISEASE_CATEGORY_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">二级疾病</span>
                <el-input
                  v-model="member.diseaseName"
                  maxlength="60"
                  placeholder="输入疾病编码自动带出，可手工修改"
                  clearable
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">前 12 个月个人医疗自付累计（元）</span>
                <el-input-number
                  :model-value="member.medicalSelfPaid12m"
                  :min="0"
                  :precision="2"
                  :controls="false"
                  placeholder="0.00"
                  :disabled="isReadonly"
                  @update:model-value="member.medicalSelfPaid12m = $event ?? null"
                  @change="handleMemberSelfPaidChange(member)"
                />
              </label>

              <div class="field field--full">
                <el-checkbox v-model="member.isLaborExempt" :disabled="isReadonly">
                  因照顾重病重残亲属，免于劳动力判定
                </el-checkbox>
              </div>
            </div>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">就业与收入</h4>
            <div class="member-grid">
              <label class="field">
                <span class="field__label">就业状态</span>
                <el-select
                  v-model="member.employmentStatus"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入就业状态"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in EMPLOYMENT_STATUS_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">工作单位</span>
                <el-input
                  v-model="member.workUnit"
                  maxlength="60"
                  placeholder="无工作单位可留空"
                  clearable
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">主要收入来源</span>
                <el-select
                  v-model="member.mainIncomeSource"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入主要收入来源"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in incomeSourceOptions(member.mainIncomeSource)"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">月收入（元）</span>
                <el-input-number
                  :model-value="member.monthlyIncomeCapacity"
                  :min="0"
                  :precision="2"
                  :controls="false"
                  placeholder="0.00"
                  :disabled="isReadonly"
                  @update:model-value="member.monthlyIncomeCapacity = $event ?? null"
                />
              </label>
            </div>
          </section>
        </article>
      </div>
    </NcCard>

    <NcCard title="赡养抚养扶养">
      <template #actions>
        <el-button type="primary" :icon="Plus" :disabled="isReadonly" :title="structuralHintTitle" @click="addSupporter">新增人员</el-button>
      </template>

      <el-empty v-if="supporters.length === 0" description="暂无赡养抚养扶养人员，点击右上角“新增人员”添加">
        <el-button type="primary" :icon="Plus" :disabled="isReadonly" :title="structuralHintTitle" @click="addSupporter">新增人员</el-button>
      </el-empty>

      <div v-else class="supporter-list">
        <article
          v-for="(supporter, index) in supporters"
          :key="rowKey(supporter)"
          class="supporter-card"
        >
          <header class="member-card__head">
            <div class="member-card__title">
              <span class="member-index">赡养人 {{ index + 1 }}</span>
              <span v-if="supporter.isSevereDisease" class="badge badge--warn">重病</span>
              <span v-if="supporter.disabilityType || supporter.disabilityLevel" class="badge badge--warn">残疾</span>
              <strong class="member-name">{{ supporter.name || '未命名' }}</strong>
            </div>
            <el-button
              size="small"
              text
              type="danger"
              :icon="Delete"
              :disabled="isReadonly"
              :title="structuralHintTitle"
              @click="removeSupporter(supporter)"
            >
              删除
            </el-button>
          </header>

          <!-- AI 重病建议条：仅 severe 时显示；关闭只隐藏，不动勾选。 -->
          <el-alert
            v-if="!isReadonly && suggestionOf(supporter)"
            :title="suggestionOf(supporter)"
            type="warning"
            show-icon
            :closable="true"
            class="ai-suggestion"
            @close="dismissSuggestion(supporter)"
          />

          <section class="member-section">
            <h4 class="member-section__title">个人信息</h4>
            <div class="supporter-grid">
              <label class="field">
                <span class="field__label">家庭关系</span>
                <el-select
                  v-model="supporter.relation"
                  filterable
                  allow-create
                  default-first-option
                  placeholder="请选择家庭关系"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in SUPPORT_RELATION_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">姓名</span>
                <el-input
                  v-model="supporter.name"
                  maxlength="30"
                  placeholder="请输入姓名"
                  clearable
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">身份证号</span>
                <el-input
                  v-model="supporter.idCard"
                  maxlength="18"
                  placeholder="请输入 18 位身份证号"
                  clearable
                  :disabled="isReadonly"
                  @blur="handleSupporterIdBlur(supporter)"
                />
              </label>

              <label class="field">
                <span class="field__label">性别+年龄</span>
                <el-input
                  :model-value="supporterGenderAgeText(supporter)"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">联系方式</span>
                <el-input
                  v-model="supporter.phone"
                  maxlength="20"
                  placeholder="请输入手机号或固定电话"
                  clearable
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">民族</span>
                <el-select
                  v-model="supporter.ethnicity"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入民族"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in ETHNICITY_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">婚姻状况</span>
                <el-select
                  v-model="supporter.maritalStatus"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入婚姻状况"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in MARITAL_STATUS_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">户口性质</span>
                <el-select
                  v-model="supporter.hukouType"
                  placeholder="请选择户口性质"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in HUKOU_TYPE_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">文化程度</span>
                <el-select
                  v-model="supporter.educationLevel"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入文化程度"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in EDUCATION_LEVEL_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">政治面貌</span>
                <el-select
                  v-model="supporter.politicalStatus"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入政治面貌"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in POLITICAL_STATUS_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">残疾证号</span>
                <el-input
                  v-model="supporter.disabilityCertificateNo"
                  maxlength="30"
                  placeholder="无残疾可留空"
                  clearable
                  :disabled="isReadonly"
                  @change="handleSupporterDisabilityCertChange(supporter)"
                />
              </label>
            </div>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">家庭住址</h4>
            <div class="supporter-grid">
              <div class="field field--full">
                <AddressCascader
                  :province="supporter.homeProvince ?? ''"
                  :city="supporter.homeCity ?? ''"
                  :district="supporter.homeDistrict ?? ''"
                  :town="supporter.homeTown ?? ''"
                  :village="supporter.homeVillage ?? ''"
                  :disabled="isReadonly"
                  @update:province="supporter.homeProvince = $event"
                  @update:city="supporter.homeCity = $event"
                  @update:district="supporter.homeDistrict = $event"
                  @update:town="supporter.homeTown = $event"
                  @update:village="supporter.homeVillage = $event"
                />
              </div>

              <label class="field field--full">
                <span class="field__label">详细地址</span>
                <el-input
                  v-model="supporter.homeAddress"
                  maxlength="120"
                  placeholder="请输入详细地址（门牌号、楼栋等）"
                  clearable
                  :disabled="isReadonly"
                />
              </label>
            </div>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">户籍地址</h4>
            <div class="supporter-grid">
              <!-- 赡养人独立户籍：省/市/区县/乡镇四级；成员表无 hukou_village 列，第 5 级隐藏。 -->
              <div class="field field--full hukou-cascader">
                <AddressCascader
                  :province="supporter.hukouProvince ?? ''"
                  :city="supporter.hukouCity ?? ''"
                  :district="supporter.hukouDistrict ?? ''"
                  :town="supporter.hukouTown ?? ''"
                  village=""
                  :disabled="isReadonly"
                  @update:province="supporter.hukouProvince = $event"
                  @update:city="supporter.hukouCity = $event"
                  @update:district="supporter.hukouDistrict = $event"
                  @update:town="supporter.hukouTown = $event"
                />
              </div>
            </div>
            <p class="field-note">赡养人独立户籍，可与户主不一致。</p>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">健康与残疾信息</h4>
            <div class="supporter-grid">
              <label class="field">
                <span class="field__label">健康状况</span>
                <el-input
                  :model-value="optionText(HEALTH_STATUS_OPTIONS, normalizeHealthStatus(supporter.healthStatus))"
                  readonly
                  class="field--readonly"
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">残疾类型</span>
                <el-select
                  v-model="supporter.disabilityType"
                  clearable
                  placeholder="无残疾可留空"
                  :disabled="isReadonly"
                  @change="deriveRowHealth(supporter)"
                >
                  <el-option
                    v-for="item in DISABILITY_TYPE_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">残疾等级</span>
                <el-select
                  v-model="supporter.disabilityLevel"
                  clearable
                  placeholder="无残疾可留空"
                  :disabled="isReadonly"
                  @change="deriveRowHealth(supporter)"
                >
                  <el-option
                    v-for="item in DISABILITY_LEVEL_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field field--switch">
                <span class="field__label">是否重病</span>
                <el-checkbox
                  v-model="supporter.isSevereDisease"
                  :disabled="isReadonly"
                  @change="handleSupporterSevereChange(supporter, $event)"
                />
              </label>

              <label class="field">
                <span class="field__label">疾病编码（ICD-10）</span>
                <el-input
                  v-model="supporter.diseaseCode"
                  maxlength="20"
                  placeholder="如 A00.900"
                  clearable
                  :disabled="isReadonly"
                  @change="handleSupporterDiseaseCodeChange(supporter)"
                />
              </label>

              <label class="field">
                <span class="field__label">一级疾病</span>
                <el-select
                  v-model="supporter.diseaseCategory"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入一级疾病"
                  :disabled="isReadonly"
                  @change="deriveRowHealth(supporter)"
                >
                  <el-option
                    v-for="item in DISEASE_CATEGORY_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">二级疾病</span>
                <el-input
                  v-model="supporter.secondaryDiseaseName"
                  maxlength="60"
                  placeholder="可手工填写具体疾病名称"
                  clearable
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">前 12 个月个人医疗自付累计（元）</span>
                <el-input-number
                  :model-value="supporter.medicalSelfPaid12m"
                  :min="0"
                  :precision="2"
                  :controls="false"
                  placeholder="0.00"
                  :disabled="isReadonly"
                  @update:model-value="supporter.medicalSelfPaid12m = $event ?? null"
                  @change="handleSupporterSelfPaidChange(supporter)"
                />
              </label>
            </div>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">就业与收入</h4>
            <div class="supporter-grid">
              <label class="field">
                <span class="field__label">就业状况</span>
                <el-select
                  v-model="supporter.employmentStatus"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入就业状况"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in EMPLOYMENT_STATUS_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">工作单位</span>
                <el-input
                  v-model="supporter.workUnit"
                  maxlength="60"
                  placeholder="无工作单位可留空"
                  clearable
                  :disabled="isReadonly"
                />
              </label>

              <label class="field">
                <span class="field__label">主要收入来源</span>
                <el-select
                  v-model="supporter.mainIncomeSource"
                  filterable
                  allow-create
                  default-first-option
                  clearable
                  placeholder="请选择或输入主要收入来源"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in incomeSourceOptions(supporter.mainIncomeSource)"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">月收入（元）</span>
                <el-input-number
                  :model-value="supporter.monthlyIncomeCapacity"
                  :min="0"
                  :precision="2"
                  :controls="false"
                  placeholder="0.00"
                  :disabled="isReadonly"
                  @update:model-value="supporter.monthlyIncomeCapacity = $event ?? null"
                />
              </label>

              <label class="field">
                <span class="field__label">赡养人家庭人口</span>
                <el-input-number
                  :model-value="supporter.supporterFamilySize"
                  :min="1"
                  :precision="0"
                  :controls="false"
                  placeholder="1"
                  :disabled="isReadonly"
                  @update:model-value="supporter.supporterFamilySize = $event ?? null"
                />
              </label>
            </div>
            <p class="field-note">赡养人家庭人口是赡养人自家人口，不参与年赡养费计算。</p>
          </section>

          <section class="member-section">
            <h4 class="member-section__title">赡养费用</h4>
            <div class="supporter-grid">
              <label class="field">
                <span class="field__label">人员类型</span>
                <el-select
                  v-model="supporter.personType"
                  filterable
                  allow-create
                  default-first-option
                  placeholder="请选择人员类型"
                  :disabled="isReadonly"
                >
                  <el-option
                    v-for="item in PERSON_TYPE_OPTIONS"
                    :key="item.value"
                    :label="item.label"
                    :value="item.value"
                  />
                </el-select>
              </label>

              <label class="field">
                <span class="field__label">月赡养费（元）</span>
                <el-input-number
                  :model-value="supporter.monthlySupportFee"
                  :min="0"
                  :precision="2"
                  :controls="false"
                  placeholder="0.00"
                  :disabled="isReadonly"
                  @update:model-value="handleMonthlySupportFeeChange(supporter, $event)"
                />
              </label>

              <label class="field">
                <span class="field__label">月数</span>
                <el-input-number
                  :model-value="supportMonthsOf(supporter)"
                  :min="1"
                  :max="12"
                  :precision="0"
                  :controls="false"
                  placeholder="12"
                  :disabled="isReadonly"
                  @update:model-value="handleSupportMonthsChange(supporter, $event)"
                />
              </label>

              <label class="field">
                <span class="field__label">计赡养费人口</span>
                <el-input-number
                  :model-value="alimonyFamilySizeValue"
                  :min="1"
                  :precision="0"
                  :controls="false"
                  placeholder="1"
                  :disabled="isReadonly"
                  @update:model-value="handleAlimonyFamilySizeChange($event)"
                />
              </label>

              <label class="field">
                <span class="field__label">年赡养费（元，自动计算）</span>
                <el-input :model-value="formatMoney(annualSupportFeeOf(supporter))" readonly />
              </label>

              <label class="field field--switch">
                <span class="field__label">是否有赡养能力</span>
                <el-switch
                  :model-value="supporter.isSupportAbility"
                  active-text="有"
                  inactive-text="无"
                  inline-prompt
                  :disabled="isReadonly"
                  @change="handleSupportAbilityChange(supporter, $event)"
                />
              </label>
            </div>
            <p class="field-note">
              计赡养费人口默认取申请表家庭人口，可按依法应赡养人口修改；仅用于年赡养费计算（月赡养费 × 月数 × 本值），不改变申请表家庭人口与人均收入。
            </p>
            <p v-if="!supporter.isSupportAbility" class="support-note">
              无赡养能力：月费已清零，不计入赡养收入；重新打开能力开关会恢复关闭前的月费。
            </p>
          </section>
        </article>
      </div>
    </NcCard>
  </div>

  <MemberChangeReasonDialog
    v-if="memberChangeMode"
    v-model="reasonDialog.visible"
    :kind="reasonDialog.kind"
    :filters="changeFilters ?? null"
    :member-name="reasonDialog.memberName"
    @confirm="handleReasonConfirm"
    @cancel="handleReasonCancel"
  />
</template>

<style scoped>
.step-members {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.member-list,
.supporter-list {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.member-card,
.supporter-card {
  padding: 14px 15px;
  border: 1px solid var(--nc-line);
  border-left: 3px solid var(--nc-line-strong);
  background-color: var(--nc-paper-soft);
}

.member-card.is-head {
  border-left-color: var(--nc-seal);
}

.member-card__head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 12px;
  padding-bottom: 10px;
  border-bottom: 1px solid var(--nc-line-faint);
}

.ai-suggestion {
  width: 100%;
  margin-top: 10px;
}

.member-card__title {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  min-width: 0;
}

.member-index {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: var(--nc-text-xs);
  letter-spacing: 0.1em;
}

.member-name {
  overflow: hidden;
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-md);
  font-weight: 700;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.badge {
  display: inline-flex;
  align-items: center;
  padding: 1px 7px;
  border: 1px solid var(--nc-line);
  background-color: var(--nc-paper-3);
  color: var(--nc-ink-2);
  font-size: var(--nc-text-xs);
  font-weight: 600;
  line-height: 1.6;
  white-space: nowrap;
}

.badge--head {
  border-color: rgba(37, 99, 235, 0.32);
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal-dark);
}

.badge--warn {
  border-color: rgba(245, 158, 11, 0.3);
  background-color: var(--nc-amber-soft);
  color: var(--nc-amber-dark);
}

.member-card__actions {
  display: flex;
  flex: none;
  flex-wrap: wrap;
  justify-content: flex-end;
  gap: 2px;
}

.member-section {
  padding-top: 12px;
}

.member-section + .member-section {
  margin-top: 4px;
  border-top: 1px dashed var(--nc-line-faint);
}

.member-section__title {
  margin-bottom: 10px;
  color: var(--nc-muted-2);
  font-size: var(--nc-text-xs);
  font-weight: 700;
  letter-spacing: 0.08em;
}

.member-grid,
.supporter-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 13px 15px;
}

.field {
  display: flex;
  flex-direction: column;
  gap: 5px;
  min-width: 0;
}

.field--full {
  grid-column: 1 / -1;
}

.field__label {
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
  font-weight: 600;
  letter-spacing: 0.02em;
}

.field__label i {
  color: var(--nc-seal);
  font-style: normal;
}

.field--error :deep(.el-input__wrapper) {
  box-shadow: 0 0 0 1px var(--nc-danger) inset;
}

.field--switch {
  justify-content: flex-end;
}

/** 户籍地址/健康状态等只读展示：与旧版灰色只读输入框一致。 */
.field--readonly :deep(.el-input__wrapper) {
  background-color: var(--nc-paper-3);
}

/** 赡养人户籍四级：隐藏 AddressCascader 的第 5 级村社区（成员表无 hukou_village 列）。 */
.hukou-cascader :deep(.address-cascader__field:nth-child(5)) {
  display: none;
}

.field--readonly :deep(.el-input__inner) {
  color: var(--nc-ink-2);
  -webkit-text-fill-color: var(--nc-ink-2);
}

.field-note {
  margin: 9px 0 0;
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
  line-height: 1.6;
}

.field :deep(.el-select),
.field :deep(.el-date-editor),
.field :deep(.el-input-number) {
  width: 100%;
}

.field-error {
  margin-top: 9px;
  color: var(--nc-danger);
  font-size: var(--nc-text-xs);
  line-height: 1.5;
}

.support-note {
  margin: 9px 0 0;
  padding: 7px 10px;
  border-left: 2px solid var(--nc-amber);
  background-color: var(--nc-amber-soft);
  color: var(--nc-amber-dark);
  font-size: var(--nc-text-xs);
  line-height: 1.6;
}

@media (min-width: 1440px) {
  .member-grid,
  .supporter-grid {
    grid-template-columns: repeat(3, minmax(0, 1fr));
  }
}

@media (max-width: 767px) {
  .member-grid,
  .supporter-grid {
    grid-template-columns: minmax(0, 1fr);
  }

  .member-card__head {
    flex-direction: column;
  }

  .member-card__actions {
    justify-content: flex-start;
    margin-left: -6px;
  }
}
</style>
