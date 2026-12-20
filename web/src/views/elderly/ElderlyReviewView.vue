<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { ArrowLeft, Refresh } from '@element-plus/icons-vue'
import {
  confirmElderlyReview,
  ensureElderlyReviewHistoryArchive,
  getElderlyReviewCompletion,
  getElderlyReviewEvaluation,
} from '@/api/elderly'
import { getErrorMessage } from '@/api/http'
import NcCard from '@/components/NcCard.vue'
import NcPageHeader from '@/components/NcPageHeader.vue'
import type {
  ElderlyReviewCompletionInfo,
  ElderlyReviewEvaluation,
  ElderlyReviewTarget,
} from '@/types/elderly'
import { formatDate, formatMoney, formatMonth } from './display'

const route = useRoute()
const router = useRouter()

const loading = ref(false)
const confirming = ref(false)
const loadError = ref('')
const evaluation = ref<ElderlyReviewEvaluation | null>(null)
const completion = ref<ElderlyReviewCompletionInfo | null>(null)
const opinion = ref('')

const readonly = computed(() => route.query.readonly === '1')

const target = computed<ElderlyReviewTarget>(() => {
  const rawId = route.params.id
  const idText = Array.isArray(rawId) ? rawId[0] : rawId
  const reviewId = Number(idText) || 0
  const applicationId = Number(readQuery('applicationId')) || 0
  const historyId = Number(readQuery('historyId')) || 0
  const idCard = readQuery('idCard')
  return {
    reviewId: reviewId > 0 ? reviewId : undefined,
    applicationId: applicationId > 0 ? applicationId : undefined,
    historyId: historyId > 0 ? historyId : undefined,
    idCard: idCard || undefined,
  }
})

const changeSummary = computed(() => {
  const current = evaluation.value
  if (!current) return ''
  if (!current.hasChange) return '类别无变化'
  return `${current.oldCategoryName || current.oldCategory || '—'} → ${
    current.newCategoryName || current.newCategory || '—'
  }（${current.isUpgrade ? '升档' : '降档'}）`
})

const adjustReasonText = computed(() => {
  const code = evaluation.value?.adjustReasonCode ?? ''
  if (code === 'AGE') return '年龄档次变化'
  if (code === 'IDENTITY') return '身份变动（低保/边缘/特困/低收入）'
  return '其他政策规定'
})

const completionNeeded = computed(() => {
  const current = evaluation.value
  if (!current?.hasChange) return false
  if (current.isHistoryOnly) return true
  const info = completion.value
  return Boolean(info && info.sourceType && (info.missingFields?.length ?? 0) > 0)
})

const completionHint = computed(() => {
  const current = evaluation.value
  if (!current?.hasChange) return ''
  if (current.isHistoryOnly) return '历史名册尚未建立当前库档案，需先补全历史档案信息'
  const info = completion.value
  if (info?.sourceType && (info.missingFields?.length ?? 0) > 0) {
    return `档案缺少：${info.missingFields.join('、')}，请先补全后再确认复核`
  }
  return ''
})

const adjustAmountText = computed(() => {
  const current = evaluation.value
  if (!current) return '—'
  return `${formatMoney(current.oldMonthlyAmount)} → ${formatMoney(current.newMonthlyAmount)} 元/月`
})

function readQuery(key: string): string {
  const raw = route.query[key]
  const value = Array.isArray(raw) ? raw[0] : raw
  return typeof value === 'string' ? value.trim() : ''
}

async function load(): Promise<void> {
  loading.value = true
  loadError.value = ''
  completion.value = null
  try {
    const result = await getElderlyReviewEvaluation(target.value)
    evaluation.value = result
    if (result.hasChange && !result.isHistoryOnly && result.applicationId) {
      completion.value = await getElderlyReviewCompletion(result.applicationId)
    }
  } catch (error) {
    evaluation.value = null
    loadError.value = getErrorMessage(error, '复核评估加载失败')
  } finally {
    loading.value = false
  }
}

async function goCompletion(): Promise<void> {
  const current = evaluation.value
  if (!current) return
  let applicationId = current.applicationId ?? 0
  if (current.isHistoryOnly || applicationId <= 0) {
    try {
      const created = await ensureElderlyReviewHistoryArchive(target.value)
      applicationId = created.id
    } catch (error) {
      ElMessage.error(getErrorMessage(error, '历史档案建档失败'))
      return
    }
  }
  if (applicationId <= 0) {
    ElMessage.error('未返回档案编号，无法进入数据补全')
    return
  }
  await router.push({
    path: `/elderly/applications/${applicationId}/edit`,
    query: { returnTo: route.fullPath },
  })
}

async function confirmReview(): Promise<void> {
  const current = evaluation.value
  if (!current || confirming.value || readonly.value) return
  if (completionNeeded.value) {
    ElMessage.warning(completionHint.value || '请先补全档案信息后再确认复核')
    return
  }

  const message = current.hasChange
    ? `确认将「${current.name}」的类别由「${current.oldCategoryName}」调整为「${current.newCategoryName}」？\n` +
      `将停用旧档并生成新档，新档自 ${formatMonth(current.issueStartMonth)} 起计发。`
    : `确认「${current.name}」的复核结果为类别无变化？`

  try {
    await ElMessageBox.confirm(message, '确认复核', {
      confirmButtonText: '确认',
      cancelButtonText: '取消',
      type: 'warning',
    })
  } catch {
    return
  }

  confirming.value = true
  try {
    const result = await confirmElderlyReview({
      ...target.value,
      reviewOpinion: opinion.value.trim(),
    })
    if (result.hasChange && result.newApplicationId > 0) {
      ElMessage.success('复核完成，正在进入档案输出')
      await router.push({
        name: 'archive-output',
        query: {
          businessType: 'ElderlyBenefits',
          businessId: String(result.newApplicationId),
          classification: 'Review',
          returnTo: '/elderly/reviews',
        },
      })
      return
    }
    ElMessage.success(result.hasChange ? '复核完成，新档已生成' : '复核完成')
    await router.push('/elderly/reviews')
  } catch (error) {
    ElMessage.error(getErrorMessage(error, '确认复核失败'))
  } finally {
    confirming.value = false
  }
}

function goBack(): void {
  void router.push('/elderly/reviews')
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="nc-page elderly-review-page">
    <NcPageHeader
      title="高龄津贴类别复核"
      :description="readonly ? '查看已完成复核记录' : '重评身份与年龄，按结果停旧建新或保持原档'"
    >
      <template #actions>
        <el-button :icon="ArrowLeft" @click="goBack">返回复核记录</el-button>
        <el-button :icon="Refresh" :loading="loading" @click="load()">刷新</el-button>
      </template>
    </NcPageHeader>

    <el-alert v-if="loadError" :title="loadError" type="error" :closable="false" show-icon class="load-error" />

    <div v-loading="loading" class="review-body">
      <template v-if="evaluation">
        <NcCard title="人员信息">
          <div class="review-grid">
            <div><span>姓名</span><strong>{{ evaluation.name || '—' }}</strong></div>
            <div><span>身份证号</span><strong class="mono">{{ evaluation.idCard || '—' }}</strong></div>
            <div><span>性别 / 年龄</span><strong>{{ evaluation.gender || '—' }} · {{ evaluation.age }} 岁</strong></div>
            <div><span>出生日期</span><strong>{{ formatDate(evaluation.birthDate) }}</strong></div>
            <div><span>当前档案</span><strong>{{ evaluation.isHistoryOnly ? '历史名册（未建档）' : evaluation.applicationNo || '—' }}</strong></div>
            <div><span>身份比对</span><strong>{{ evaluation.identityFlag || '无' }}（{{ evaluation.identitySource || '—' }}）</strong></div>
          </div>
        </NcCard>

        <NcCard title="复核评估">
          <div class="review-grid">
            <div><span>原类别</span><strong>{{ evaluation.oldCategoryName || evaluation.oldCategory || '—' }}</strong></div>
            <div><span>重评类别</span><strong>{{ evaluation.newCategoryName || evaluation.newCategory || '—' }}</strong></div>
            <div><span>评估结果</span><strong>{{ changeSummary }}</strong></div>
            <div><span>月标准变化</span><strong>{{ adjustAmountText }}</strong></div>
            <div><span>调整原因</span><strong>{{ adjustReasonText }}</strong></div>
            <div><span>应生效月</span><strong>{{ formatMonth(evaluation.effectiveMonth) }}</strong></div>
            <div><span>新档计发起始月</span><strong>{{ formatMonth(evaluation.issueStartMonth) }}</strong></div>
            <div><span>身份生效月</span><strong>{{ formatMonth(evaluation.identityEffectiveMonth) }}</strong></div>
          </div>
        </NcCard>

        <el-alert
          v-if="completionNeeded"
          type="warning"
          :closable="false"
          show-icon
          :title="completionHint"
          class="completion-alert"
        >
          <div class="completion-action">
            <el-button type="warning" @click="goCompletion">
              {{ evaluation.isHistoryOnly ? '先补全历史档案' : '去补全档案' }}
            </el-button>
          </div>
        </el-alert>

        <NcCard v-if="!readonly" title="复核意见与确认">
          <el-input
            v-model="opinion"
            type="textarea"
            :rows="3"
            maxlength="500"
            show-word-limit
            placeholder="可填写复核意见（选填）"
          />
          <div class="review-actions">
            <el-button @click="goBack">取消</el-button>
            <el-button
              type="primary"
              :loading="confirming"
              :disabled="loading || completionNeeded"
              @click="confirmReview()"
            >
              确认复核
            </el-button>
          </div>
        </NcCard>
      </template>
    </div>
  </div>
</template>

<style scoped>
.elderly-review-page {
  display: flex;
  flex-direction: column;
  gap: 16px;
}
.review-body {
  display: flex;
  flex-direction: column;
  gap: 16px;
  min-height: 160px;
}
.review-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px 24px;
}
.review-grid > div {
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.review-grid span {
  color: var(--el-text-color-secondary);
  font-size: 13px;
}
.review-grid strong {
  color: var(--el-text-color-primary);
  font-weight: 600;
  word-break: break-all;
}
.review-actions {
  display: flex;
  justify-content: flex-end;
  gap: 12px;
  margin-top: 16px;
}
.completion-action {
  margin-top: 10px;
}
.load-error {
  margin-bottom: 12px;
}
@media (max-width: 760px) {
  .review-grid {
    grid-template-columns: 1fr;
  }
}
</style>
