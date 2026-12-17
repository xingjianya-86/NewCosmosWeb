<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { Camera, Refresh, Upload } from '@element-plus/icons-vue'
import { getErrorMessage } from '@/api/http'
import { recognizePhotoIdCard, uploadPersonPhoto } from '@/api/photos'
import { compressImageFile } from './imageCompress'
import { isIdCard, photoActionError } from './photoMeta'

const props = defineProps<{
  modelValue: boolean
}>()

const emit = defineEmits<{
  (event: 'update:modelValue', value: boolean): void
  (event: 'found', payload: { idCard: string; name: string }): void
}>()

const visible = computed({
  get: () => props.modelValue,
  set: (value: boolean) => emit('update:modelValue', value),
})

const cameraInput = ref<HTMLInputElement | null>(null)
const fileInput = ref<HTMLInputElement | null>(null)
const busy = ref(false)
const saving = ref(false)
const previewUrl = ref('')
const file = ref<File | null>(null)
const recognized = ref<{ name: string; idCard: string } | null>(null)
const errorText = ref('')
const saveAsPhoto = ref(true)

function releasePreview(): void {
  if (previewUrl.value) {
    URL.revokeObjectURL(previewUrl.value)
    previewUrl.value = ''
  }
}

function reset(): void {
  releasePreview()
  file.value = null
  recognized.value = null
  errorText.value = ''
  busy.value = false
  saving.value = false
  saveAsPhoto.value = true
}

function onPicked(event: Event): void {
  const input = event.target as HTMLInputElement
  const picked = input.files?.[0] ?? null
  input.value = ''
  if (picked) void run(picked)
}

async function run(picked: File): Promise<void> {
  reset()
  busy.value = true
  try {
    const compressed = await compressImageFile(picked)
    file.value = compressed
    previewUrl.value = URL.createObjectURL(compressed)
    const result = await recognizePhotoIdCard(compressed)
    const idCard = result.idCard.trim().toUpperCase()
    if (!isIdCard(idCard)) {
      errorText.value = '未识别到有效的 18 位身份证号，请重新拍摄清晰、完整的身份证正面，或直接手动输入查询。'
      return
    }
    recognized.value = { idCard, name: result.name.trim() }
  } catch (error) {
    errorText.value = getErrorMessage(error, '身份证识别失败，请重试')
  } finally {
    busy.value = false
  }
}

async function confirm(): Promise<void> {
  const info = recognized.value
  if (!info) return
  if (saveAsPhoto.value && file.value) {
    saving.value = true
    try {
      await uploadPersonPhoto(info.idCard, { file: file.value, category: 'ID_CARD' })
      ElMessage.success('证件照已保存为「身份证」')
    } catch (error) {
      ElMessage.warning(photoActionError(error, '证件照保存失败，仍为您定位到该人员', '上传照片'))
    } finally {
      saving.value = false
    }
  }
  emit('found', info)
  visible.value = false
}

function retry(): void {
  reset()
}

watch(
  () => props.modelValue,
  (open) => {
    if (!open) reset()
  },
)

onBeforeUnmount(releasePreview)
</script>

<template>
  <el-dialog
    v-model="visible"
    title="扫描 / 拍照识别身份证"
    width="min(560px, 94vw)"
    append-to-body
    destroy-on-close
    class="photo-scan-dialog"
  >
    <div class="scan-body">
      <p class="scan-tip">
        拍摄或选择身份证正面照片，自动识别姓名与身份证号，并定位到该人员的照片清单。
      </p>

      <div v-if="previewUrl" class="scan-preview">
        <img :src="previewUrl" alt="待识别身份证" />
      </div>

      <div class="scan-actions">
        <el-button type="primary" :icon="Camera" :disabled="busy || saving" @click="cameraInput?.click()">
          拍照
        </el-button>
        <el-button :icon="Upload" :disabled="busy || saving" @click="fileInput?.click()">
          选择图片
        </el-button>
        <el-button v-if="previewUrl" :icon="Refresh" :disabled="busy || saving" @click="retry">
          重新选择
        </el-button>
      </div>

      <div v-if="busy" class="scan-state">正在识别身份证，请稍候…</div>

      <el-alert
        v-if="errorText"
        type="warning"
        :title="errorText"
        :closable="false"
        show-icon
      />

      <div v-if="recognized" class="scan-result">
        <div class="scan-result__row">
          <span>姓名</span>
          <strong>{{ recognized.name || '—' }}</strong>
        </div>
        <div class="scan-result__row">
          <span>身份证号</span>
          <strong class="mono">{{ recognized.idCard }}</strong>
        </div>
        <el-checkbox v-model="saveAsPhoto" :disabled="saving">
          同时把这张证件照保存到「身份证」类别
        </el-checkbox>
      </div>
    </div>

    <template #footer>
      <el-button :disabled="saving" @click="visible = false">取消</el-button>
      <el-button
        v-if="recognized"
        type="primary"
        :loading="saving"
        @click="confirm"
      >
        确认并查看照片
      </el-button>
    </template>

    <input
      ref="cameraInput"
      class="hidden-input"
      type="file"
      accept="image/*"
      capture="environment"
      @change="onPicked"
    />
    <input
      ref="fileInput"
      class="hidden-input"
      type="file"
      accept="image/*"
      @change="onPicked"
    />
  </el-dialog>
</template>

<style scoped>
.scan-body {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.scan-tip {
  margin: 0;
  color: var(--nc-muted-2);
  font-size: var(--nc-text-sm);
  line-height: 1.65;
}

.scan-preview {
  display: flex;
  align-items: center;
  justify-content: center;
  max-height: 240px;
  overflow: hidden;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-3);
}

.scan-preview img {
  display: block;
  max-width: 100%;
  max-height: 240px;
  object-fit: contain;
}

.scan-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.scan-actions :deep(.el-button + .el-button) {
  margin-left: 0;
}

.scan-state {
  padding: 8px 10px;
  border-left: 3px solid var(--nc-amber);
  background-color: var(--nc-amber-soft);
  color: var(--nc-amber-dark);
  font-size: var(--nc-text-xs);
}

.scan-result {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 12px 14px;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-3);
}

.scan-result__row {
  display: flex;
  align-items: baseline;
  gap: 12px;
}

.scan-result__row span {
  flex: none;
  width: 70px;
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.scan-result__row strong {
  color: var(--nc-ink);
  font-size: var(--nc-text-md);
}

.hidden-input {
  display: none;
}

.mono {
  font-family: var(--nc-font-mono);
}
</style>
