<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import NcCard from '@/components/NcCard.vue'
import NcStat from '@/components/NcStat.vue'
import CaregiverList from './CaregiverList.vue'
import { formatDate } from '../format'
import { apiHttp, getErrorMessage } from '@/api/http'
import {
  getCapabilityAssessment,
  saveCapabilityAssessment,
  type ApplicationFormMode,
  type CapabilityAssessmentSavePayload,
} from '@/api/applicationForm'
import type {
  ApplicationFormClassification,
  ApplicationFormModel,
} from './types'

const props = defineProps<{
  form: ApplicationFormModel
  busy?: boolean
  /** 查看/复核模式：禁用判定与供养方式编辑。 */
  readonly?: boolean
  /**
   * 数据补全模式（导入建档且未补全）：**只锁分类认定与一事一议**，供养方式/照料人等
   * 补录字段照常可编辑——对齐桌面 `IsClassificationLocked` / `IsCompletionMode` 守卫
   * （分类是建档时带过来的历史在享值，不因经济数据变动而重算）。
   */
  classifyLocked?: boolean
  /**
   * 表单入口模式（query `mode`）：家庭信息修正 / 编辑家庭信息下档案已是已审批状态，
   * 服务端据此放行「供养方式写回 + 重新判定」（桌面 allowNonEditable 同口径）。
   */
  mode?: ApplicationFormMode
}>()

const emit = defineEmits<{ (e: 'classify'): void }>()

const router = useRouter()

const classification = computed(() => props.form.classification)

/** 忙碌或查看/复核模式都不允许修改判定输入。 */
const locked = computed(() => Boolean(props.busy) || Boolean(props.readonly))

/** 分类认定与一事一议的独立锁（补全模式）。 */
const classifyLocked = computed(() => Boolean(props.classifyLocked))

function goSpecialApproval(): void {
  if (classifyLocked.value) {
    ElMessage.warning('数据补全模式下不可发起一事一议，请完成数据补全后再办理')
    return
  }
  if (props.form.id <= 0) {
    ElMessage.warning('请先保存草稿生成申请编号，再发起一事一议')
    return
  }
  router.push({ path: '/special-approvals/new', query: { applicationId: props.form.id } })
}

/**
 * 服务端 classification 契约在 2026-11 已补齐：渐退期（独立表）、能力鉴定（独立表）、
 * 判定明细、分类施保明细、单人保、特困供养方式。为避免改动共享 types.ts，
 * 这里按可选字段只读读取；有值才展示，没有值统一显示“—”，不伪造数据。
 */
interface ClassificationExtras {
  originalGuaranteeAmount?: number | null
  gracePeriodStartDate?: string | null
  gracePeriodStatusText?: string | null
  graceGrantAmount?: number | null
  determinationDetails?: string[] | null
  classifiedSubsidyTypes?: string | null
  classifiedSubsidyCount?: number | null
  classifiedSubsidyPerPersonAmount?: number | null
  needsSingleRescueDraft?: boolean | null
  singleRescueMembers?: { name?: string | null }[] | null
  capabilityEating?: boolean | null
  capabilityDressing?: boolean | null
  capabilityGettingInOutOfBed?: boolean | null
  capabilityUsingToilet?: boolean | null
  capabilityIndoorWalking?: boolean | null
  capabilityBathing?: boolean | null
  capabilityCompletedItems?: number | null
  capabilitySelfCareLevel?: string | null
  destituteSupportType?: string | null
  supportInstitutionId?: number | null
  supportInstitutionName?: string | null
}

interface SupportInstitutionOption {
  id: number
  name: string
  address?: string
  phone?: string
}

const extras = computed(
  () => props.form.classification as unknown as ClassificationExtras,
)

/** 分类代码 → 中文名称；服务端 classificationText 优先，未命中保留原值。 */
const CLASSIFICATION_NAMES: Record<string, string> = {
  RuralSubsistence: '最低生活保障对象',
  UrbanSubsistence: '最低生活保障对象',
  RuralLowIncome: '最低生活保障边缘家庭',
  UrbanLowIncome: '最低生活保障边缘家庭',
  RuralLowIncomeSingle: '最低生活保障对象（单人）',
  UrbanLowIncomeSingle: '最低生活保障对象（单人）',
  RuralDestituteCentralized: '特困人员（集中供养）',
  UrbanDestituteCentralized: '特困人员（集中供养）',
  RuralDestituteScattered: '特困人员（分散供养）',
  UrbanDestituteScattered: '特困人员（分散供养）',
  RuralRigidExpenditure: '刚性支出困难家庭',
  UrbanRigidExpenditure: '刚性支出困难家庭',
  RuralIncomeExceeded: '收入超标',
  UrbanIncomeExceeded: '收入超标',
  IneligibleWithLabor: '不符合认定条件（有劳动力）',
  Ineligible: '不符合认定条件',
  IneligibleOther: '不符合认定条件（其他）',
  LowIncome: '最低生活保障边缘家庭',
  Destitute: '特困人员',
  RigidExpenditure: '刚性支出困难家庭',
  IncomeExceeded: '收入超标',
  AssetVerification: '资产核查',
}

function classificationName(value: string | null | undefined): string {
  const text = (value ?? '').trim()
  if (!text) return ''
  return CLASSIFICATION_NAMES[text] ?? text
}

const hasResult = computed(
  () =>
    Boolean(
      (classification.value.classificationResult ?? '').trim() ||
        (classification.value.classificationText ?? '').trim(),
    ) || classification.value.isEligible,
)

const classificationLabel = computed(() => {
  const label =
    classificationName(classification.value.classificationText) ||
    classificationName(classification.value.classificationResult)
  return label || '未识别分类'
})

const eligibilityLabel = computed(() =>
  classification.value.isEligible ? '符合' : '不符合',
)

/** 特困判定：分类代码或中文名包含“特困 / Destitute”。 */
const isDestitute = computed(() =>
  /特困|destitute/i.test(
    `${classification.value.classificationResult ?? ''} ${
      classification.value.classificationText ?? ''
    }`,
  ),
)

const amountFormatter = new Intl.NumberFormat('zh-CN', {
  minimumFractionDigits: 0,
  maximumFractionDigits: 0,
})

function amountText(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—'
  return `${amountFormatter.format(value)} 元`
}

const graceMonthsText = computed(() => {
  const months = classification.value.gracePeriodMonths
  return months === null || months === undefined ? '—' : `${months} 个月`
})

const graceOriginalAmountText = computed(() =>
  amountText(extras.value.originalGuaranteeAmount),
)

const graceStartDateText = computed(() =>
  extras.value.gracePeriodStartDate
    ? formatDate(extras.value.gracePeriodStartDate)
    : '—',
)

const graceEndDateText = computed(() =>
  formatDate(classification.value.gracePeriodEndDate),
)

/** 旧版口径：剩余 N 天（至 yyyy-MM-dd）/ 已结束（yyyy-MM-dd）/ 渐退期中。 */
function dateOnly(value: string): Date | null {
  const matched = /^(\d{4})-(\d{2})-(\d{2})/.exec(value)
  if (matched) {
    return new Date(Number(matched[1]), Number(matched[2]) - 1, Number(matched[3]))
  }
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? null : date
}

const graceStatusText = computed(() => {
  const serverText = extras.value.gracePeriodStatusText?.trim()
  if (serverText) return serverText
  if (!classification.value.isInGracePeriod) return '—'
  const endDate = dateOnly(classification.value.gracePeriodEndDate)
  if (!endDate) return '渐退期中'
  const today = new Date()
  today.setHours(0, 0, 0, 0)
  const daysLeft = Math.round((endDate.getTime() - today.getTime()) / 86_400_000)
  return daysLeft >= 0
    ? `剩余 ${daysLeft} 天（至 ${formatDate(classification.value.gracePeriodEndDate)}）`
    : `已结束（${formatDate(classification.value.gracePeriodEndDate)}）`
})

const graceGrantAmountText = computed(() =>
  extras.value.graceGrantAmount === null ||
  extras.value.graceGrantAmount === undefined
    ? ''
    : amountText(extras.value.graceGrantAmount),
)

const classifiedSubsidy = computed(() => {
  const count = extras.value.classifiedSubsidyCount
  return {
    types: extras.value.classifiedSubsidyTypes?.trim() || '—',
    count: count === null || count === undefined ? '—' : `${count} 人`,
    perPerson: amountText(extras.value.classifiedSubsidyPerPersonAmount),
  }
})

const singleRescueNames = computed(() =>
  (extras.value.singleRescueMembers ?? [])
    .map((member) => (member.name ?? '').trim())
    .filter((name) => name.length > 0),
)

const showSingleRescueHint = computed(
  () => extras.value.needsSingleRescueDraft === true,
)

const determinationDetails = computed<string[]>(() => {
  const value = extras.value.determinationDetails
  if (!Array.isArray(value)) return []
  return value.filter(
    (item): item is string => typeof item === 'string' && item.trim() !== '',
  )
})

function capabilityText(value: boolean | null | undefined): string {
  if (value === true) return '✓ 能'
  if (value === false) return '✗ 不能'
  return '—'
}

const capabilityItems = computed(() => [
  { label: '进食', value: capabilityText(extras.value.capabilityEating) },
  { label: '穿衣', value: capabilityText(extras.value.capabilityDressing) },
  {
    label: '上下床',
    value: capabilityText(extras.value.capabilityGettingInOutOfBed),
  },
  { label: '如厕', value: capabilityText(extras.value.capabilityUsingToilet) },
  {
    label: '室内行走',
    value: capabilityText(extras.value.capabilityIndoorWalking),
  },
  { label: '洗澡', value: capabilityText(extras.value.capabilityBathing) },
])

const capabilityCompletedText = computed(() => {
  const count = extras.value.capabilityCompletedItems
  return count === null || count === undefined ? '—' : `${count}/6 项`
})

const capabilityLevelText = computed(
  () => extras.value.capabilitySelfCareLevel?.trim() || '—',
)

function openGraceDocuments(): void {
  if (props.form.id <= 0) {
    ElMessage.warning('请先保存申请，再输出变动文书')
    return
  }
  void router.push({
    path: '/archives/production',
    query: {
      businessType: 'FamilyApplication',
      businessId: String(props.form.id),
      operationOverride: '人员变动',
      docTypes: '变更告知书,渐退期审批表,增员减员调整表',
    },
  })
}

/* ── 生活自理能力评估（Step5 供养信息） ───────────────────────────── */

interface CapabilityFormState {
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

type CapabilityKey =
  | 'eating'
  | 'dressing'
  | 'gettingInOutOfBed'
  | 'usingToilet'
  | 'indoorWalking'
  | 'bathing'

const CAPABILITY_ITEMS: { key: CapabilityKey; label: string }[] = [
  { key: 'eating', label: '进食' },
  { key: 'dressing', label: '穿衣' },
  { key: 'gettingInOutOfBed', label: '上下床' },
  { key: 'usingToilet', label: '如厕' },
  { key: 'indoorWalking', label: '室内行走' },
  { key: 'bathing', label: '洗澡' },
]

const capabilityDialogVisible = ref(false)
const capabilityLoading = ref(false)
const capabilitySaving = ref(false)
const capabilityError = ref('')
const capabilityForm = reactive<CapabilityFormState>({
  assessmentDate: '',
  assessorName: '',
  eating: true,
  dressing: true,
  gettingInOutOfBed: true,
  usingToilet: true,
  indoorWalking: true,
  bathing: true,
  remark: '',
})

const capabilityDialogDisabled = computed(
  () => locked.value || props.form.id <= 0,
)

const capabilityDialogCount = computed(
  () => CAPABILITY_ITEMS.filter((item) => capabilityForm[item.key]).length,
)

const capabilityDialogLevel = computed(() => {
  switch (capabilityDialogCount.value) {
    case 6:
      return '完全自理'
    case 5:
      return '轻度失能'
    case 3:
    case 4:
      return '中度失能'
    case 1:
    case 2:
      return '重度失能'
    default:
      return '完全失能'
  }
})

function localTodayString(): string {
  const date = new Date()
  const pad = (value: number): string => String(value).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

async function openCapabilityDialog(): Promise<void> {
  if (props.form.id <= 0) {
    ElMessage.warning('请先保存申请，再维护能力评估')
    return
  }
  capabilityDialogVisible.value = true
  capabilityLoading.value = true
  capabilityError.value = ''
  try {
    const data = await getCapabilityAssessment(props.form.id)
    capabilityForm.assessmentDate = data.assessmentDate || localTodayString()
    capabilityForm.assessorName = data.assessorName ?? ''
    capabilityForm.eating = data.eating
    capabilityForm.dressing = data.dressing
    capabilityForm.gettingInOutOfBed = data.gettingInOutOfBed
    capabilityForm.usingToilet = data.usingToilet
    capabilityForm.indoorWalking = data.indoorWalking
    capabilityForm.bathing = data.bathing
    capabilityForm.remark = data.remark ?? ''
  } catch (error) {
    capabilityError.value = getErrorMessage(error, '读取能力评估失败')
  } finally {
    capabilityLoading.value = false
  }
}

async function saveCapability(): Promise<void> {
  if (capabilitySaving.value) return
  if (!capabilityForm.assessmentDate) {
    ElMessage.warning('请选择评估日期')
    return
  }
  capabilitySaving.value = true
  capabilityError.value = ''
  try {
    const payload: CapabilityAssessmentSavePayload = {
      assessmentDate: capabilityForm.assessmentDate,
      assessorName: capabilityForm.assessorName.trim(),
      eating: capabilityForm.eating,
      dressing: capabilityForm.dressing,
      gettingInOutOfBed: capabilityForm.gettingInOutOfBed,
      usingToilet: capabilityForm.usingToilet,
      indoorWalking: capabilityForm.indoorWalking,
      bathing: capabilityForm.bathing,
      remark: capabilityForm.remark.trim(),
    }
    const saved = await saveCapabilityAssessment(props.form.id, payload)
    Object.assign(props.form.classification, {
      capabilityEating: saved.eating,
      capabilityDressing: saved.dressing,
      capabilityGettingInOutOfBed: saved.gettingInOutOfBed,
      capabilityUsingToilet: saved.usingToilet,
      capabilityIndoorWalking: saved.indoorWalking,
      capabilityBathing: saved.bathing,
      capabilityCompletedItems: saved.completedItems,
      capabilitySelfCareLevel: saved.selfCareLevel,
    })
    capabilityDialogVisible.value = false
    ElMessage.success('能力评估已保存')
  } catch (error) {
    capabilityError.value = getErrorMessage(error, '保存能力评估失败')
  } finally {
    capabilitySaving.value = false
  }
}

/* ── 特困供养方式（Step5 可编辑，保存后重新判定） ───────────────── */

const SUPPORT_MODE_OPTIONS = [
  { label: '集中供养', value: 'Centralized' },
  { label: '分散供养', value: 'Scattered' },
]

const supportType = ref('')
const supportInstitutionId = ref<number | null>(null)
const supportInstitutions = ref<SupportInstitutionOption[]>([])
const institutionsLoaded = ref(false)
const savingSupportMode = ref(false)

watch(
  () => extras.value.destituteSupportType,
  (value) => {
    supportType.value = (value ?? '').trim()
  },
  { immediate: true },
)

watch(
  () => extras.value.supportInstitutionId,
  (value) => {
    supportInstitutionId.value = value ?? null
  },
  { immediate: true },
)

const isCentralizedSupport = computed(() => supportType.value === 'Centralized')

const selectedInstitution = computed(() =>
  supportInstitutions.value.find((item) => item.id === supportInstitutionId.value),
)

const institutionNameText = computed(() => {
  const name = selectedInstitution.value?.name ?? extras.value.supportInstitutionName
  return (name ?? '').trim() || '—'
})

const institutionDetailText = computed(() => {
  const institution = selectedInstitution.value
  if (!institution) return ''
  return [institution.address, institution.phone]
    .map((item) => (item ?? '').trim())
    .filter((item) => item.length > 0)
    .join(' · ')
})

/** 机构数据源：机构管理页勾选「特困供养机构」的机构；加载失败保持空列表并显示“暂无机构”，不硬编码。 */
async function loadSupportInstitutions(): Promise<void> {
  if (institutionsLoaded.value) return
  try {
    const { data } = await apiHttp.get<SupportInstitutionOption[]>(
      '/applications/support-institutions',
    )
    supportInstitutions.value = Array.isArray(data) ? data : []
  } catch {
    // 只读选项加载失败不阻断表单；保持空列表，页面显示“暂无机构”。
    supportInstitutions.value = []
  } finally {
    institutionsLoaded.value = true
  }
}

watch(
  isDestitute,
  (value) => {
    if (value) void loadSupportInstitutions()
  },
  { immediate: true },
)

onMounted(() => {
  if (isDestitute.value) void loadSupportInstitutions()
})

/** 保存供养方式 → 服务端重新判定 → 用最新 classification 覆盖当前块。 */
async function saveSupportMode(): Promise<void> {
  if (savingSupportMode.value || locked.value) return
  if (props.form.id <= 0) {
    ElMessage.warning('请先保存申请，再设置供养方式')
    return
  }
  if (!supportType.value) {
    ElMessage.warning('请选择集中供养或分散供养')
    return
  }

  savingSupportMode.value = true
  try {
    const modeQuery = props.mode ? `?mode=${encodeURIComponent(props.mode)}` : ''
    const { data } = await apiHttp.post<ApplicationFormClassification>(
      `/applications/${props.form.id}/support-mode${modeQuery}`,
      {
        supportType: supportType.value,
        institutionId: isCentralizedSupport.value
          ? (supportInstitutionId.value ?? undefined)
          : undefined,
      },
    )
    props.form.classification = { ...props.form.classification, ...data }
    ElMessage.success('供养方式已保存并重新判定')
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '供养方式保存失败'))
  } finally {
    savingSupportMode.value = false
  }
}
</script>

<template>
  <div class="step-classification">
    <!-- 卡1：分类判定 -->
    <NcCard title="🔍 分类判定">
      <template #actions>
        <el-button
          v-if="hasResult"
          :loading="busy"
          :disabled="locked || classifyLocked"
          @click="emit('classify')"
        >
          重新判定
        </el-button>
        <el-button
          v-else
          type="primary"
          :loading="busy"
          :disabled="locked || classifyLocked"
          @click="emit('classify')"
        >
          执行判定
        </el-button>
      </template>
      <el-alert
        v-if="classifyLocked"
        type="info"
        :closable="false"
        show-icon
        title="数据补全模式：分类与保障金保持建档时的原值"
        description="导入建档的档案是已在享对象，分类与保障金为历史值，不因经济数据变动而重算。完成数据补全后方可重新认定。"
      />
    </NcCard>

    <!-- 卡2：特困供养信息（仅特困分类显示） -->
    <NcCard v-if="isDestitute" title="🏠 特困供养信息">
      <div class="support-form">
        <label class="support-field">
          <span class="support-field__label">供养方式</span>
          <el-select
            v-model="supportType"
            placeholder="请选择供养方式"
            :disabled="locked || savingSupportMode"
          >
            <el-option
              v-for="item in SUPPORT_MODE_OPTIONS"
              :key="item.value"
              :label="item.label"
              :value="item.value"
            />
          </el-select>
        </label>

        <label class="support-field">
          <span class="support-field__label">供养机构</span>
          <el-select
            v-model="supportInstitutionId"
            placeholder="请选择供养机构"
            clearable
            :disabled="
              locked || savingSupportMode || !isCentralizedSupport || supportInstitutions.length === 0
            "
          >
            <el-option
              v-for="item in supportInstitutions"
              :key="item.id"
              :label="item.name"
              :value="item.id"
            />
          </el-select>
          <span v-if="supportInstitutions.length === 0" class="support-hint">暂无机构</span>
        </label>

        <div class="support-actions">
          <el-button
            type="primary"
            :loading="savingSupportMode"
            :disabled="locked || savingSupportMode"
            @click="saveSupportMode"
          >
            保存并重新判定
          </el-button>
        </div>
      </div>

      <dl class="detail-grid support-summary">
        <div class="detail-item">
          <dt>当前供养方式</dt>
          <dd class="detail-value" :class="{ 'is-empty': !supportType }">
            {{
              SUPPORT_MODE_OPTIONS.find((item) => item.value === supportType)?.label || '—'
            }}
          </dd>
        </div>
        <div class="detail-item">
          <dt>当前供养机构</dt>
          <dd :class="{ 'is-empty': institutionNameText === '—' }">
            {{ institutionNameText }}
          </dd>
        </div>
        <div v-if="institutionDetailText" class="detail-item detail-item--wide">
          <dt>机构详情</dt>
          <dd>{{ institutionDetailText }}</dd>
        </div>
      </dl>

      <div class="section-divider" />

      <CaregiverList :form="form" :busy="locked" />
    </NcCard>

    <!-- 卡3：判定结果（仅已判定显示） -->
    <NcCard v-if="hasResult" title="📊 判定结果">
      <dl class="detail-grid">
        <div class="detail-item">
          <dt>分类结果</dt>
          <dd class="detail-value detail-value--name">{{ classificationLabel }}</dd>
        </div>
        <div class="detail-item">
          <dt>是否符合</dt>
          <dd
            class="detail-value"
            :class="classification.isEligible ? 'is-eligible' : 'is-ineligible'"
          >
            {{ eligibilityLabel }}
          </dd>
        </div>
        <div
          v-if="!classification.isEligible"
          class="detail-item detail-item--wide"
        >
          <dt>不符合原因</dt>
          <dd class="is-ineligible">
            {{ classification.ineligibleReason || '—' }}
          </dd>
        </div>
      </dl>

      <div v-if="!classification.isEligible" class="special-approval-entry">
        <el-button plain @click="goSpecialApproval">发起一事一议</el-button>
        <span>不符合常规认定条件时，可提交一事一议审议。</span>
      </div>

      <!-- 保障金额子卡 -->
      <section class="amount-card">
        <h3 class="sub-title">💰 保障金额</h3>
        <div class="amount-grid">
          <NcStat
            label="月保障金额"
            :value="amountText(classification.householdMonthlyGuaranteeAmount)"
            tone="ink"
            compact
          />
          <NcStat
            label="照料护理费"
            :value="amountText(classification.caregiverSubsidyAmount)"
            tone="amber"
            compact
          />
          <NcStat
            label="分类施保"
            :value="amountText(classification.classifiedSubsidyAmount)"
            tone="pine"
            compact
          />
          <NcStat
            label="合计保障"
            :value="amountText(classification.totalGuaranteeAmount)"
            tone="seal"
            compact
          />
        </div>
      </section>

      <!-- 分类施保详情：服务端未提供时全部显示“—” -->
      <section class="subsidy-detail">
        <h3 class="sub-title">分类施保详情</h3>
        <dl class="detail-grid">
          <div class="detail-item">
            <dt>符合条件类型</dt>
            <dd :class="{ 'is-empty': classifiedSubsidy.types === '—' }">
              {{ classifiedSubsidy.types }}
            </dd>
          </div>
          <div class="detail-item">
            <dt>符合条件人数</dt>
            <dd :class="{ 'is-empty': classifiedSubsidy.count === '—' }">
              {{ classifiedSubsidy.count }}
            </dd>
          </div>
          <div class="detail-item detail-item--wide">
            <dt>每人标准</dt>
            <dd :class="{ 'is-empty': classifiedSubsidy.perPerson === '—' }">
              {{ classifiedSubsidy.perPerson }}
            </dd>
          </div>
        </dl>
      </section>
    </NcCard>

    <!-- 卡4：渐退期（仅渐退期内显示） -->
    <NcCard
      v-if="classification.isInGracePeriod"
      title="🔄 渐退期"
    >
      <dl class="detail-grid">
        <div class="detail-item">
          <dt>渐退期月数</dt>
          <dd class="detail-value">{{ graceMonthsText }}</dd>
        </div>
        <div class="detail-item">
          <dt>原保障金额</dt>
          <dd
            class="detail-value"
            :class="{ 'is-empty': graceOriginalAmountText === '—' }"
          >
            {{ graceOriginalAmountText }}
          </dd>
        </div>
        <div class="detail-item">
          <dt>渐退开始</dt>
          <dd :class="{ 'is-empty': graceStartDateText === '—' }">
            {{ graceStartDateText }}
          </dd>
        </div>
        <div class="detail-item">
          <dt>渐退结束</dt>
          <dd :class="{ 'is-empty': graceEndDateText === '—' }">
            {{ graceEndDateText }}
          </dd>
        </div>
        <div class="detail-item detail-item--wide">
          <dt>状态</dt>
          <dd class="grace-status">{{ graceStatusText }}</dd>
        </div>
        <div v-if="graceGrantAmountText" class="detail-item detail-item--wide">
          <dt>渐退期应发金额</dt>
          <dd class="detail-value">{{ graceGrantAmountText }}</dd>
        </div>
      </dl>

      <!-- 变动文书输出：进入档案制作/输出页，仅预印告知书/渐退期审批表/增员减员调整表。 -->
      <el-button
        class="grace-document"
        :disabled="props.form.id <= 0"
        :title="props.form.id <= 0 ? '请先保存申请，再输出文书' : '前往档案制作页输出变动文书'"
        @click="openGraceDocuments"
      >
        输出文书（增减员表 / 渐退审批表）
      </el-button>
    </NcCard>

    <!-- 卡5：判定依据（仅已判定显示） -->
    <NcCard v-if="hasResult" title="📋 判定依据">
      <dl class="detail-grid">
        <div class="detail-item detail-item--wide">
          <dt>判定依据</dt>
          <dd
            class="basis-text"
            :class="{ 'is-empty': !classification.determinationBasis }"
          >
            {{ classification.determinationBasis || '—' }}
          </dd>
        </div>
      </dl>

      <div class="section-divider" />

      <h3 class="sub-title">判定明细</h3>
      <ul v-if="determinationDetails.length > 0" class="detail-list">
        <li
          v-for="(detail, index) in determinationDetails"
          :key="`${index}-${detail}`"
        >
          {{ detail }}
        </li>
      </ul>
      <p v-else class="empty-detail">暂无判定明细</p>

      <div v-if="showSingleRescueHint" class="single-rescue-hint">
        <strong>⚠️ 单人保提示</strong>
        <span>
          {{
            singleRescueNames.length > 0
              ? `户主/家庭成员 ${singleRescueNames.join('、')} 符合单人保政策，建议创建单人保申请`
              : '存在符合单人保条件的成员，建议创建单人保申请'
          }}
        </span>
      </div>
    </NcCard>

    <!-- 卡6：能力鉴定（仅特困显示） -->
    <NcCard v-if="isDestitute" title="📋 能力鉴定">
      <template #actions>
        <el-button
          :disabled="capabilityDialogDisabled"
          :title="
            props.form.id <= 0
              ? '请先保存申请，再维护能力评估'
              : locked
                ? '当前为只读状态，不可编辑'
                : '编辑生活自理能力评估'
          "
          @click="openCapabilityDialog"
        >
          编辑
        </el-button>
      </template>
      <div class="capability-grid">
        <div
          v-for="item in capabilityItems"
          :key="item.label"
          class="capability-item"
        >
          <span>{{ item.label }}</span>
          <strong :class="{ 'is-empty': item.value === '—' }">
            {{ item.value }}
          </strong>
        </div>
      </div>

      <div class="capability-summary">
        <div class="capability-summary__item">
          <span>能完成项目数</span>
          <strong :class="{ 'is-empty': capabilityCompletedText === '—' }">
            {{ capabilityCompletedText }}
          </strong>
        </div>
        <div class="capability-summary__item">
          <span>自理能力等级</span>
          <strong :class="{ 'is-empty': capabilityLevelText === '—' }">
            {{ capabilityLevelText }}
          </strong>
        </div>
      </div>
    </NcCard>

    <el-dialog
      v-model="capabilityDialogVisible"
      title="生活自理能力评估"
      width="560px"
      :close-on-click-modal="false"
      append-to-body
    >
      <div v-loading="capabilityLoading" class="capability-dialog">
        <el-alert
          v-if="capabilityError"
          class="capability-alert"
          type="error"
          :title="capabilityError"
          :closable="false"
          show-icon
        />

        <div class="capability-dialog__grid">
          <label class="capability-field">
            <span class="capability-field__label">评估日期</span>
            <el-date-picker
              v-model="capabilityForm.assessmentDate"
              type="date"
              value-format="YYYY-MM-DD"
              placeholder="选择评估日期"
              :disabled="capabilitySaving"
              style="width: 100%"
            />
          </label>
          <label class="capability-field">
            <span class="capability-field__label">评估人</span>
            <el-input
              v-model="capabilityForm.assessorName"
              maxlength="100"
              clearable
              placeholder="可填写评估人姓名"
              :disabled="capabilitySaving"
            />
          </label>
        </div>

        <div class="capability-dialog__section">
          <span class="capability-field__label">生活自理能力（勾选能独立完成的项）</span>
          <div class="capability-dialog__checks">
            <label
              v-for="item in CAPABILITY_ITEMS"
              :key="item.key"
              class="capability-check"
            >
              <el-checkbox
                v-model="capabilityForm[item.key]"
                :disabled="capabilitySaving"
              />
              <span>{{ item.label }}</span>
            </label>
          </div>
        </div>

        <div class="capability-dialog__summary">
          <span>已完成项目：<strong>{{ capabilityDialogCount }}/6 项</strong></span>
          <span>生活自理等级：<strong>{{ capabilityDialogLevel }}</strong></span>
        </div>

        <label class="capability-field">
          <span class="capability-field__label">备注</span>
          <el-input
            v-model="capabilityForm.remark"
            type="textarea"
            :rows="3"
            maxlength="500"
            show-word-limit
            placeholder="可填写评估说明或特殊情况"
            :disabled="capabilitySaving"
          />
        </label>
      </div>

      <template #footer>
        <el-button :disabled="capabilitySaving" @click="capabilityDialogVisible = false">
          取消
        </el-button>
        <el-button
          type="primary"
          :loading="capabilitySaving"
          :disabled="capabilityLoading || capabilitySaving"
          @click="saveCapability"
        >
          保存
        </el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.step-classification {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-width: 0;
}

.detail-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 14px 24px;
  margin: 0;
}

.detail-item {
  min-width: 0;
}

.detail-item--wide {
  grid-column: 1 / -1;
}

.detail-item dt {
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
  font-weight: 600;
  letter-spacing: 0.02em;
}

.detail-item dd {
  margin: 4px 0 0;
  color: var(--nc-ink-2);
  font-size: 13px;
  line-height: 1.7;
  word-break: break-word;
}

.detail-item dd.is-empty {
  color: var(--nc-disabled);
}

.detail-item dd.detail-value {
  font-size: var(--nc-text-base);
  font-weight: 600;
}

.detail-item dd.detail-value--name {
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-lg);
  font-weight: 700;
  letter-spacing: 0.03em;
}

.detail-item dd.detail-value.is-eligible {
  color: var(--nc-pine-dark);
}

.detail-item dd.detail-value.is-ineligible,
.detail-item dd.is-ineligible {
  color: var(--nc-seal-dark);
}

.section-divider {
  height: 1px;
  margin: 16px 0;
  background-color: var(--nc-line-faint);
}

.support-form {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1fr) auto;
  gap: 12px;
  align-items: end;
}

.support-field {
  display: flex;
  flex-direction: column;
  gap: 5px;
  min-width: 0;
}

.support-field__label {
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
  font-weight: 600;
}

.support-field :deep(.el-select) {
  width: 100%;
}

.support-hint {
  color: var(--nc-disabled);
  font-size: var(--nc-text-xs);
}

.support-actions {
  display: flex;
  align-items: flex-end;
}

.support-summary {
  margin-top: 16px;
  padding: 14px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-soft);
}

.grace-document {
  width: 100%;
  margin-top: 14px;
}

.single-rescue-hint {
  display: flex;
  flex-direction: column;
  gap: 4px;
  margin-top: 14px;
  padding: 12px;
  border: 1px solid var(--nc-amber);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-amber-wash, var(--nc-paper-soft));
  color: var(--nc-amber-dark, var(--nc-ink-2));
  font-size: 13px;
  line-height: 1.7;
}

.sub-title {
  margin: 0 0 10px;
  color: var(--nc-ink-2);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-sm);
  font-weight: 700;
  letter-spacing: 0.04em;
}

.amount-card {
  margin-top: 16px;
  padding: 14px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-soft);
}

.amount-grid {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 10px;
}

.subsidy-detail {
  margin-top: 16px;
  padding: 14px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-soft);
}

.basis-text {
  white-space: pre-wrap;
}

.grace-status {
  color: var(--nc-amber-dark, var(--nc-ink-2));
  font-weight: 600;
}

.detail-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.detail-list li {
  padding: 8px 12px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-paper-soft);
  color: var(--nc-ink-2);
  font-size: 13px;
  line-height: 1.7;
}

.empty-detail {
  margin: 0;
  color: var(--nc-disabled);
  font-size: 13px;
}

.capability-grid {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px;
}

.capability-item {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  min-width: 0;
  padding: 9px 12px;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-paper-soft);
  color: var(--nc-ink-2);
  font-size: 13px;
}

.capability-item strong {
  color: var(--nc-ink);
  font-weight: 700;
  white-space: nowrap;
}

.capability-summary {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px;
  margin-top: 12px;
}

.capability-summary__item {
  display: flex;
  flex-direction: column;
  gap: 3px;
  padding: 10px 12px;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-paper-2);
}

.capability-summary__item span {
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.capability-summary__item strong {
  color: var(--nc-ink);
  font-size: var(--nc-text-md);
  font-weight: 700;
}

.is-empty {
  color: var(--nc-disabled);
}

@media (max-width: 1099px) {
  .amount-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (max-width: 767px) {
  .detail-grid {
    grid-template-columns: minmax(0, 1fr);
    gap: 12px;
  }

  .detail-item--wide {
    grid-column: auto;
  }

  .amount-grid,
  .capability-grid,
  .capability-summary {
    grid-template-columns: minmax(0, 1fr);
  }

  .support-form {
    grid-template-columns: minmax(0, 1fr);
    align-items: stretch;
  }
}

.special-approval-entry {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
  margin: 14px 0 4px;
}

.special-approval-entry span {
  color: var(--nc-muted);
  font-size: var(--nc-text-sm);
}

.capability-alert {
  margin-bottom: 12px;
}

.capability-dialog {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.capability-dialog__grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px;
}

.capability-field {
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.capability-field__label {
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
  font-weight: 600;
}

.capability-dialog__checks {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px 12px;
  margin-top: 8px;
}

.capability-check {
  display: flex;
  align-items: center;
  gap: 2px;
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
}

.capability-dialog__summary {
  display: flex;
  flex-wrap: wrap;
  gap: 16px;
  padding: 10px 12px;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-paper-2);
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
}

@media (max-width: 767px) {
  .capability-dialog__grid,
  .capability-dialog__checks {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
