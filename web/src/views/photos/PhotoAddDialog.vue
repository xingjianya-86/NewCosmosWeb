<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import { Camera, Delete, Upload } from '@element-plus/icons-vue'
import { getErrorMessage } from '@/api/http'
import { recognizePhotoIdCard, uploadPersonPhoto } from '@/api/photos'
import type { PhotoCategory } from '@/types/photos'
import { compressImageFile } from './imageCompress'
import {
  formatFileSize,
  isIdCard,
  photoActionError,
} from './photoMeta'

interface LocalItem {
  key: string
  url: string
  name: string
  size: number
  category: string
  status: 'uploading' | 'done' | 'error'
  message: string
}

const props = withDefaults(
  defineProps<{
    modelValue: boolean
    idCard: string
    personName?: string
    businessId?: number | null
    businessTypes?: string[]
    categories: PhotoCategory[]
    defaultCategory?: string
    autoTrigger?: 'camera' | 'files' | null
  }>(),
  {
    personName: '',
    businessId: null,
    businessTypes: () => [],
    defaultCategory: '',
    autoTrigger: null,
  },
)

const emit = defineEmits<{
  (event: 'update:modelValue', value: boolean): void
  (event: 'uploaded', payload: { idCard: string; photoId: number }): void
}>()

const visible = computed({
  get: () => props.modelValue,
  set: (value: boolean) => emit('update:modelValue', value),
})

const targetIdCard = ref('')
const selectedCategory = ref('ID_CARD')
const items = ref<LocalItem[]>([])
const busy = ref(false)
const uploadedCount = ref(0)
const ocrText = ref('')
const ocrType = ref<'success' | 'warning' | 'info'>('info')

const cameraInput = ref<HTMLInputElement | null>(null)
const fileInput = ref<HTMLInputElement | null>(null)

let seq = 0

const normalizedTarget = computed(() => targetIdCard.value.trim().toUpperCase())
const targetValid = computed(() => isIdCard(normalizedTarget.value))
const categoryOptions = computed(() => props.categories)
const dialogTitle = computed(() =>
  props.personName ? `添加照片 · ${props.personName}` : '添加照片',
)

function categoryLabel(code: string): string {
  return props.categories.find((item) => item.code === code)?.label ?? code
}

function clearItems(): void {
  for (const item of items.value) URL.revokeObjectURL(item.url)
  items.value = []
}

function resetState(): void {
  clearItems()
  targetIdCard.value = props.idCard.trim().toUpperCase()
  const preset = props.defaultCategory
  selectedCategory.value =
    (preset && props.categories.some((item) => item.code === preset) ? preset : '') ||
    props.categories.find((item) => item.code === 'ID_CARD')?.code ||
    props.categories[0]?.code ||
    'ID_CARD'
  uploadedCount.value = 0
  ocrText.value = ''
  ocrType.value = 'info'
}

function triggerInput(kind: 'camera' | 'files' | null): void {
  if (!kind || !targetValid.value) return
  if (kind === 'camera') cameraInput.value?.click()
  else fileInput.value?.click()
}

function onFilesPicked(event: Event): void {
  const input = event.target as HTMLInputElement
  const files = input.files ? Array.from(input.files) : []
  input.value = ''
  if (files.length > 0) void addFiles(files)
}

async function runOcr(file: File, idCard: string): Promise<void> {
  try {
    const result = await recognizePhotoIdCard(file)
    if (!result.idCard && !result.name) {
      ocrText.value = '身份证 OCR：未识别出姓名或身份证号（不影响照片保存）'
      ocrType.value = 'info'
      return
    }
    const idMatch = !result.idCard || result.idCard.toUpperCase() === idCard
    const nameMismatch =
      Boolean(result.name) && Boolean(props.personName) && result.name !== props.personName
    if (idMatch && !nameMismatch) {
      ocrText.value = `身份证 OCR：${result.name || '—'} ${result.idCard || '—'}（与归属人一致）`
      ocrType.value = 'success'
    } else {
      ocrText.value = `身份证 OCR：${result.name || '—'} ${result.idCard || '—'}（与归属人信息不一致，请核对）`
      ocrType.value = 'warning'
    }
  } catch (error) {
    ocrText.value = `身份证 OCR 未完成：${getErrorMessage(error, '识别失败')}（不影响照片保存）`
    ocrType.value = 'info'
  }
}

function updateItem(key: string, patch: Partial<LocalItem>): void {
  items.value = items.value.map((item) => (item.key === key ? { ...item, ...patch } : item))
}

async function addFiles(files: File[]): Promise<void> {
  if (busy.value) {
    ElMessage.warning('照片正在上传中，请稍候')
    return
  }
  const idCard = normalizedTarget.value
  if (!isIdCard(idCard)) {
    ElMessage.warning('请先填写正确的 18 位归属身份证号')
    return
  }
  const category = selectedCategory.value
  if (!category) {
    ElMessage.warning('请先选择照片类别')
    return
  }

  busy.value = true
  let ok = 0
  let failed = 0
  let firstError = ''

  for (const file of files) {
    seq += 1
    const key = `item-${seq}`
    try {
      const compressed = await compressImageFile(file)
      const url = URL.createObjectURL(compressed)
      items.value = [
        ...items.value,
        {
          key,
          url,
          name: compressed.name,
          size: compressed.size,
          category,
          status: 'uploading',
          message: '上传中…',
        },
      ]

      try {
        const uploaded = await uploadPersonPhoto(idCard, {
          file: compressed,
          category,
          applicationId: props.businessId ?? undefined,
          businessType: props.businessTypes[0],
        })
        updateItem(key, { status: 'done', message: '已保存' })
        uploadedCount.value += 1
        ok += 1
        emit('uploaded', { idCard, photoId: uploaded.id })
        if (category === 'ID_CARD') void runOcr(compressed, idCard)
      } catch (error) {
        const message = photoActionError(error, '照片上传失败', '上传照片')
        updateItem(key, { status: 'error', message })
        failed += 1
        if (!firstError) firstError = message
      }
    } catch (error) {
      failed += 1
      if (!firstError) firstError = getErrorMessage(error, '图片处理失败')
    }
  }

  busy.value = false
  if (ok > 0 && failed === 0) {
    ElMessage.success(`已保存 ${ok} 张照片`)
  } else if (ok > 0) {
    ElMessage.warning(`已保存 ${ok} 张，${failed} 张失败${firstError ? `：${firstError}` : ''}`)
  } else {
    ElMessage.error(firstError || '照片上传失败')
  }
}

function removeLocal(item: LocalItem): void {
  if (item.status === 'uploading') return
  URL.revokeObjectURL(item.url)
  if (item.status === 'done') {
    uploadedCount.value = Math.max(0, uploadedCount.value - 1)
  }
  items.value = items.value.filter((entry) => entry.key !== item.key)
}

function pickCamera(): void {
  if (!targetValid.value) {
    ElMessage.warning('请先填写正确的 18 位归属身份证号')
    return
  }
  cameraInput.value?.click()
}

function pickFiles(): void {
  if (!targetValid.value) {
    ElMessage.warning('请先填写正确的 18 位归属身份证号')
    return
  }
  fileInput.value?.click()
}

function handlePaste(event: ClipboardEvent): void {
  if (!props.modelValue) return
  const target = event.target as HTMLElement | null
  if (target && ['INPUT', 'TEXTAREA'].includes(target.tagName)) return
  const files: File[] = []
  const data = event.clipboardData
  if (!data) return
  for (const file of Array.from(data.files)) {
    if (file.type.startsWith('image/')) files.push(file)
  }
  if (files.length > 0) {
    event.preventDefault()
    void addFiles(files)
  }
}

function handleBeforeClose(done: () => void): void {
  if (busy.value) {
    ElMessage.warning('照片正在上传中，请稍候再关闭')
    return
  }
  done()
}

watch(
  () => props.modelValue,
  (open) => {
    if (open) {
      resetState()
      const trigger = props.autoTrigger
      void nextTick(() => {
        window.setTimeout(() => triggerInput(trigger), 140)
      })
    } else {
      clearItems()
    }
  },
)

if (typeof window !== 'undefined') {
  window.addEventListener('paste', handlePaste)
}

onBeforeUnmount(() => {
  if (typeof window !== 'undefined') window.removeEventListener('paste', handlePaste)
  clearItems()
})
</script>

<template>
  <el-dialog
    v-model="visible"
    :title="dialogTitle"
    width="min(760px, 96vw)"
    append-to-body
    :close-on-click-modal="false"
    :before-close="handleBeforeClose"
    class="photo-add-dialog"
  >
    <div class="add-body">
      <div class="target-row">
        <label class="field-label" for="photo-add-idcard">归属身份证号</label>
        <el-input
          id="photo-add-idcard"
          v-model="targetIdCard"
          class="target-input mono"
          maxlength="18"
          :disabled="busy"
          placeholder="18 位身份证号（不在档案人员也可直接归档）"
          clearable
        />
        <span v-if="personName" class="target-name">{{ personName }}</span>
      </div>

      <div class="category-row">
        <span class="field-label">照片类别</span>
        <div class="category-chips">
          <button
            v-for="item in categoryOptions"
            :key="item.code"
            type="button"
            class="cat-chip"
            :class="{ 'is-active': selectedCategory === item.code }"
            :disabled="busy"
            @click="selectedCategory = item.code"
          >
            {{ item.label }}
          </button>
        </div>
      </div>

      <div class="add-actions">
        <el-button type="primary" :icon="Camera" :disabled="busy" @click="pickCamera">
          拍照
        </el-button>
        <el-button :icon="Upload" :disabled="busy" @click="pickFiles">
          选择照片
        </el-button>
        <span class="add-hint">可多选，也可直接 Ctrl+V 粘贴图片；上传前自动压缩</span>
      </div>

      <el-alert
        v-if="ocrText"
        :type="ocrType"
        :title="ocrText"
        :closable="false"
        show-icon
        class="ocr-line"
      />

      <div v-if="items.length > 0" class="uploaded-grid">
        <figure v-for="item in items" :key="item.key" class="uploaded-card">
          <div class="uploaded-card__image">
            <img :src="item.url" :alt="item.name" />
          </div>
          <figcaption class="uploaded-card__body">
            <span class="uploaded-card__cat">{{ categoryLabel(item.category) }}</span>
            <span
              class="uploaded-card__status"
              :class="`is-${item.status}`"
              :title="item.message"
            >
              {{ item.message }}
            </span>
            <span class="uploaded-card__meta">{{ formatFileSize(item.size) }}</span>
            <el-button
              v-if="item.status !== 'uploading'"
              link
              type="danger"
              size="small"
              :icon="Delete"
              @click="removeLocal(item)"
            >
              移除
            </el-button>
          </figcaption>
        </figure>
      </div>
      <div v-else class="add-empty">
        选择类别后点击「拍照」或「选择照片」，照片会立即上传并出现在左侧清单中。
      </div>
    </div>

    <template #footer>
      <span class="footer-count">本次已上传 {{ uploadedCount }} 张</span>
      <el-button type="primary" :disabled="busy" @click="visible = false">完成</el-button>
    </template>

    <input
      ref="cameraInput"
      class="hidden-input"
      type="file"
      accept="image/*"
      capture="environment"
      @change="onFilesPicked"
    />
    <input
      ref="fileInput"
      class="hidden-input"
      type="file"
      accept="image/*"
      multiple
      @change="onFilesPicked"
    />
  </el-dialog>
</template>

<style scoped>
.photo-add-dialog :deep(.el-dialog__body) {
  max-height: 72vh;
  overflow-y: auto;
}

.add-body {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.target-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 10px;
}

.field-label {
  flex: none;
  color: var(--nc-muted-2);
  font-size: var(--nc-text-sm);
  font-weight: 600;
}

.target-input {
  flex: 1 1 300px;
  max-width: 380px;
}

.target-name {
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-weight: 700;
}

.category-row {
  display: flex;
  align-items: flex-start;
  gap: 10px;
}

.category-chips {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.cat-chip {
  padding: 4px 12px;
  border: 1px solid var(--nc-line);
  border-radius: 999px;
  background-color: var(--nc-paper-2);
  color: var(--nc-ink-2);
  font-size: var(--nc-text-xs);
  cursor: pointer;
  transition:
    background-color var(--nc-transition),
    border-color var(--nc-transition),
    color var(--nc-transition);
}

.cat-chip:hover:not(:disabled) {
  border-color: var(--nc-seal);
  color: var(--nc-seal-dark);
}

.cat-chip.is-active {
  border-color: var(--nc-seal);
  background-color: var(--nc-seal);
  color: #fff;
  font-weight: 600;
}

.cat-chip:disabled {
  opacity: 0.55;
  cursor: not-allowed;
}

.add-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.add-actions :deep(.el-button + .el-button) {
  margin-left: 0;
}

.add-hint {
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.ocr-line {
  margin: 0;
}

.uploaded-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(150px, 1fr));
  gap: 10px;
}

.uploaded-card {
  margin: 0;
  overflow: hidden;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-paper);
}

.uploaded-card__image {
  height: 104px;
  overflow: hidden;
  background-color: var(--nc-paper-3);
}

.uploaded-card__image img {
  width: 100%;
  height: 100%;
  object-fit: cover;
}

.uploaded-card__body {
  display: flex;
  flex-direction: column;
  gap: 2px;
  padding: 6px 8px;
}

.uploaded-card__cat {
  color: var(--nc-ink-2);
  font-size: 11px;
  font-weight: 600;
}

.uploaded-card__status {
  font-size: 11px;
}

.uploaded-card__status.is-uploading {
  color: var(--nc-amber-dark);
}

.uploaded-card__status.is-done {
  color: var(--nc-pine-dark);
}

.uploaded-card__status.is-error {
  color: var(--nc-danger);
}

.uploaded-card__meta {
  color: var(--nc-muted);
  font-size: 10px;
}

.add-empty {
  padding: 20px 12px;
  border: 1px dashed var(--nc-line);
  border-radius: var(--nc-radius-sm);
  color: var(--nc-muted);
  font-size: var(--nc-text-sm);
  text-align: center;
}

.footer-count {
  margin-right: auto;
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.hidden-input {
  display: none;
}

.mono {
  font-family: var(--nc-font-mono);
}
</style>
