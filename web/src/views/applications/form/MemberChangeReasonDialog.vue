<script setup lang="ts">
import { computed, reactive, watch } from 'vue'
import { ElMessage } from 'element-plus'
import type { ChangeManagementFilters } from '@/types/changeManagement'

export /** 逐人增/减员原因登记结果（家庭成员变更模式，对齐桌面 MemberChangeReasonPopup）。 */
interface MemberChangeReasonPayload {
  reasonCode: string
  reasonName: string
  eventDate: string
  eventTime: string | null
  remark: string | null
}

const props = defineProps<{
  modelValue: boolean
  kind: 'add' | 'remove'
  filters: ChangeManagementFilters | null
  memberName?: string
}>()

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  confirm: [payload: MemberChangeReasonPayload]
  cancel: []
}>()

const visible = computed({
  get: () => props.modelValue,
  set: (value: boolean) => emit('update:modelValue', value),
})

function today(): string {
  const now = new Date()
  const pad = (value: number): string => String(value).padStart(2, '0')
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`
}

const form = reactive({
  reasonCode: '',
  eventDate: today(),
  eventTime: '',
  remark: '',
})

const options = computed(() =>
  props.kind === 'add'
    ? (props.filters?.memberAddReasons ?? [])
    : (props.filters?.memberRemoveReasons ?? []),
)

const isDeath = computed(() => props.kind === 'remove' && form.reasonCode === 'Death')

const title = computed(() =>
  props.kind === 'add'
    ? `新增成员原因登记${props.memberName ? ` · ${props.memberName}` : ''}`
    : `减员原因登记${props.memberName ? ` · ${props.memberName}` : ''}`,
)

watch(
  () => props.modelValue,
  (open) => {
    if (!open) return
    form.reasonCode = ''
    form.eventDate = today()
    form.eventTime = ''
    form.remark = ''
  },
)

function reasonChanged(): void {
  if (!isDeath.value) form.eventTime = ''
}

function handleConfirm(): void {
  const option = options.value.find((item) => item.code === form.reasonCode)
  if (!option) {
    ElMessage.warning(props.kind === 'add' ? '请选择增员原因' : '请选择减员原因')
    return
  }
  if (isDeath.value && !form.eventTime) {
    ElMessage.warning('减员原因为「人员死亡」时必须填写死亡确切时间')
    return
  }
  emit('confirm', {
    reasonCode: option.code,
    reasonName: option.name,
    eventDate: form.eventDate || today(),
    eventTime: isDeath.value ? form.eventTime : null,
    remark: form.remark.trim() || null,
  })
}

function handleCancel(): void {
  emit('cancel')
  visible.value = false
}
</script>

<template>
  <el-dialog
    v-model="visible"
    :title="title"
    width="min(520px, 94vw)"
    append-to-body
    destroy-on-close
    @closed="handleCancel"
  >
    <div class="reason-form">
      <div class="reason-row">
        <span class="reason-label">{{ kind === 'add' ? '增员原因' : '减员原因' }}</span>
        <el-select
          v-model="form.reasonCode"
          placeholder="请选择原因"
          filterable
          style="width: 100%"
          @change="reasonChanged"
        >
          <el-option
            v-for="item in options"
            :key="item.code"
            :label="item.name"
            :value="item.code"
          />
        </el-select>
      </div>
      <div class="reason-row">
        <span class="reason-label">事由日期</span>
        <el-date-picker
          v-model="form.eventDate"
          type="date"
          value-format="YYYY-MM-DD"
          placeholder="选择日期"
          style="width: 100%"
        />
      </div>
      <div v-if="isDeath" class="reason-row">
        <span class="reason-label">死亡确切时间</span>
        <el-time-picker
          v-model="form.eventTime"
          value-format="HH:mm"
          format="HH:mm"
          placeholder="选择时间"
          style="width: 100%"
        />
      </div>
      <div class="reason-row">
        <span class="reason-label">备注</span>
        <el-input
          v-model="form.remark"
          type="textarea"
          :rows="2"
          maxlength="200"
          show-word-limit
          placeholder="可选，写入逐人变更明细"
        />
      </div>
    </div>
    <template #footer>
      <el-button @click="handleCancel">取消</el-button>
      <el-button type="primary" @click="handleConfirm">确定</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.reason-form {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.reason-row {
  display: flex;
  flex-direction: column;
  gap: 5px;
}

.reason-label {
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}
</style>
