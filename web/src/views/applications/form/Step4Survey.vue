<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { previewApplicationReason } from '@/api/applicationForm'
import { getErrorMessage } from '@/api/http'
import NcCard from '@/components/NcCard.vue'
import { APPLICATION_REASON_OPTIONS } from './options'
import type { ApplicationFormModel } from './types'

const props = defineProps<{
  form: ApplicationFormModel
  busy?: boolean
  /**
   * 数据补全模式：调查日期锁定为纳入时间（对齐桌面 `IsSurveyDateLocked`），
   * 只锁日期这一个控件，其余调查字段照常可填。
   */
  dateLocked?: boolean
  /**
   * 家庭成员变更模式：成员变更事务不落调查表，仅「原因详情」（提交时作为变更原因写入变更记录）
   * 可编辑，其余调查字段只读，避免界面可改但保存被丢弃。
   */
  reasonOnly?: boolean
}>()

const survey = computed(() => props.form.survey)

const dateLocked = computed(() => Boolean(props.dateLocked))
const formLocked = computed(() => Boolean(props.busy || props.reasonOnly))

const reasonOptions = APPLICATION_REASON_OPTIONS

/** 旧版入户调查结论严格三项（ApplicationFormViewModel.cs:763）。 */
const surveyConclusionOptions = [
  { label: '属实', value: '属实' },
  { label: '不属实', value: '不属实' },
  { label: '部分属实', value: '部分属实' },
]

/** 旧版字数统计文案：已输入: n/500 字。 */
const reasonDetailLength = computed(() => survey.value.applicationReasonDetail?.length ?? 0)

/**
 * 原因详情自动生成：与桌面 ApplicationFormViewModel.GenerateApplicationReasonDetail 同源，
 * 实际文案由服务端 Core FamilySituationTextBuilder 按当前表单数据生成，前端不重算收入。
 */
const generating = ref(false)
let generateSeq = 0
let generateController: AbortController | null = null

async function generateReasonDetail(silent = false): Promise<void> {
  const reason = (survey.value.applicationReason ?? '').trim()
  if (!reason || props.busy) return

  const seq = ++generateSeq
  generateController?.abort()
  const controller = new AbortController()
  generateController = controller
  generating.value = true

  try {
    const result = await previewApplicationReason(
      {
        id: props.form.id || null,
        basic: props.form.basic,
        members: props.form.members,
        supporters: props.form.supporters,
        economy: props.form.economy,
        economicDetails: props.form.economicDetails,
        survey: props.form.survey,
      },
      controller.signal,
    )
    // 快速切换理由时只认最后一次请求，旧结果直接丢弃。
    if (seq !== generateSeq) return

    const detail = (result.reasonDetail ?? '').trim()
    if (!detail) return

    survey.value.applicationReasonDetail = detail
    // 同步 basic：保存链路/打印字段都读主表 application_reason_detail。
    props.form.basic.applicationReasonDetail = detail
  } catch (error) {
    if (seq !== generateSeq) return
    if (!silent) {
      ElMessage.warning(`原因详情自动生成失败：${getErrorMessage(error, '请手动填写')}`)
    }
  } finally {
    if (seq === generateSeq) generating.value = false
  }
}

/**
 * 申请理由变化即重新生成（与桌面 OnSelectedApplicationReasonObjChanged 同口径）：
 * - watch 不 immediate，打开旧档案（数据在挂载前已就位）不会自动覆盖手工详情；
 * - 下拉切换与右侧「来源数据」填充都走同一入口，避免两个入口口径分叉；
 * - 生成中再次切换由 generateReasonDetail 的序号/Abort 保证只认最后一次。
 */
watch(
  () => survey.value.applicationReason,
  (value) => {
    const reason = (value ?? '').trim()
    if (!reason || props.busy) return
    // 主表 application_reason 的 Web 编辑入口在 Step4：镜像 basic 才能同步保存/打印。
    props.form.basic.applicationReason = reason
    void generateReasonDetail()
  },
)

onMounted(() => {
  // 历史档案已选理由但详情为空：编辑态进入 Step4 时自动补一次，只读查看不动数据。
  if (props.busy) return
  if (!survey.value.applicationReason.trim()) return
  if (survey.value.applicationReasonDetail.trim()) return
  void generateReasonDetail(true)
})

onBeforeUnmount(() => {
  generateSeq += 1
  generateController?.abort()
})

function setSurveyDate(value: string | number | Date | null): void {
  props.form.survey.surveyDate = value == null ? '' : String(value)
}
</script>

<template>
  <div class="step-survey">
    <!-- 调查基本信息：调查日期 / 调查员 / 所属机构 / 受访人（只读） -->
    <NcCard title="📋 调查基本信息">
      <div class="field-grid">
        <div class="field">
          <label class="field-label" for="survey-date">调查日期</label>
          <el-date-picker
            id="survey-date"
            class="nc-control"
            type="date"
            format="YYYY-MM-DD"
            value-format="YYYY-MM-DD"
            placeholder="选择调查日期"
            :model-value="survey.surveyDate"
            :disabled="formLocked || dateLocked"
            aria-label="调查日期"
            @update:model-value="setSurveyDate"
          />
          <span v-if="dateLocked" class="lock-hint">已锁定为纳入时间，不可修改</span>
        </div>

        <div class="field">
          <label class="field-label" for="surveyor-name">调查员</label>
          <el-input
            id="surveyor-name"
            v-model="survey.surveyorName"
            class="nc-control"
            maxlength="40"
            placeholder="姓名"
            :disabled="formLocked"
          />
        </div>

        <div class="field">
          <label class="field-label" for="surveyor-organization">所属机构</label>
          <el-input
            id="surveyor-organization"
            v-model="survey.surveyorOrganization"
            class="nc-control"
            maxlength="120"
            placeholder="民政机构名称"
            :disabled="formLocked"
          />
        </div>

        <div class="field">
          <span class="field-label">受访人</span>
          <div class="static-value">{{ form.basic.applicantName || '—' }}</div>
        </div>
      </div>
    </NcCard>

    <!-- 申请原因：申请理由 / 原因详情 -->
    <NcCard title="📝 申请原因">
      <div class="field-grid">
        <div class="field">
          <label class="field-label" for="survey-reason">申请理由</label>
          <el-select
            id="survey-reason"
            v-model="survey.applicationReason"
            class="nc-control"
            placeholder="选择申请理由"
            :disabled="formLocked"
            aria-label="申请理由"
          >
            <el-option
              v-for="reason in reasonOptions"
              :key="reason.value"
              :label="reason.label"
              :value="reason.value"
            />
          </el-select>
        </div>

        <div class="field field--full">
          <div class="field-head">
            <label class="field-label" for="survey-reason-detail">原因详情</label>
            <el-button
              size="small"
              text
              :loading="generating"
              :disabled="busy || !survey.applicationReason"
              @click="generateReasonDetail()"
            >
              按当前表单重新生成
            </el-button>
          </div>
          <el-input
            id="survey-reason-detail"
            v-model="survey.applicationReasonDetail"
            class="nc-control"
            type="textarea"
            :rows="5"
            maxlength="500"
            resize="vertical"
            :placeholder="
              generating
                ? '正在按当前表单生成原因详情…'
                : '选择申请理由后自动生成，可编辑修改...'
            "
            :disabled="busy"
          />
          <div class="word-count">
            <span>已输入: {{ reasonDetailLength }}/500 字</span>
            <span v-if="generating"> · 正在生成…</span>
          </div>
        </div>
      </div>
    </NcCard>

    <!-- 调查结论：结论 / 备注 -->
    <NcCard title="✅ 调查结论">
      <div class="field-grid">
        <div class="field">
          <label class="field-label" for="survey-conclusion">结论</label>
          <el-select
            id="survey-conclusion"
            v-model="survey.surveyConclusion"
            class="nc-control"
            placeholder="选择调查结论"
            :disabled="formLocked"
            aria-label="调查结论"
          >
            <el-option
              v-for="item in surveyConclusionOptions"
              :key="item.value"
              :label="item.label"
              :value="item.value"
            />
          </el-select>
        </div>

        <div class="field field--full">
          <label class="field-label" for="survey-notes">备注</label>
          <el-input
            id="survey-notes"
            v-model="survey.surveyNotes"
            class="nc-control"
            type="textarea"
            :rows="3"
            resize="vertical"
            placeholder="补充说明（选填）"
            :disabled="formLocked"
          />
        </div>
      </div>
    </NcCard>
  </div>
</template>

<style scoped>
.step-survey {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-width: 0;
}

.field-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 14px 18px;
}

.field {
  display: flex;
  flex-direction: column;
  gap: 6px;
  min-width: 0;
}

.field--full {
  grid-column: 1 / -1;
}

.field-label {
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
  font-weight: 600;
  letter-spacing: 0.02em;
  line-height: 1.45;
}

/* 原因详情标题行：左侧标签 + 右侧「按当前表单重新生成」 */
.field-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px 12px;
}

.field-head .el-button {
  flex: none;
  padding: 0;
}

/* 补全模式：调查日期锁定提示（桌面 IsSurveyDateLocked 同语义） */
.lock-hint {
  color: var(--nc-ink-3, #8a8f99);
  font-size: var(--nc-text-xs, 12px);
  line-height: 1.4;
}

.static-value {
  display: flex;
  align-items: center;
  min-height: 32px;
  color: var(--nc-ink);
  font-size: 15px;
  line-height: 1.5;
  word-break: break-word;
}

.word-count {
  align-self: flex-end;
  color: var(--nc-muted);
  font-size: 12px;
  line-height: 1.5;
}

.nc-control {
  width: 100%;
}

.nc-control :deep(.el-input__wrapper) {
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-paper-soft);
  box-shadow: 0 0 0 1px var(--nc-line) inset;
}

.nc-control :deep(.el-input__wrapper.is-focus) {
  box-shadow: 0 0 0 1px var(--nc-seal) inset;
}

.nc-control :deep(.el-input__inner) {
  color: var(--nc-ink);
  font-size: 13px;
}

.nc-control :deep(.el-textarea__inner) {
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-paper-soft);
  box-shadow: 0 0 0 1px var(--nc-line) inset;
  color: var(--nc-ink);
  font-family: var(--nc-font-sans);
  font-size: 13px;
  line-height: 1.7;
}

.nc-control :deep(.el-textarea__inner:focus) {
  box-shadow: 0 0 0 1px var(--nc-seal) inset;
}

.nc-control :deep(.el-select__wrapper) {
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-paper-soft);
  box-shadow: 0 0 0 1px var(--nc-line) inset;
}

.nc-control :deep(.el-select__wrapper.is-focused) {
  box-shadow: 0 0 0 1px var(--nc-seal) inset;
}

@media (max-width: 767px) {
  .field-grid {
    grid-template-columns: minmax(0, 1fr);
    gap: 13px;
  }

  .field--full {
    grid-column: auto;
  }
}
</style>
