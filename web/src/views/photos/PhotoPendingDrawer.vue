<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Check, Delete, Refresh, Upload, View } from '@element-plus/icons-vue'
import { getErrorMessage } from '@/api/http'
import {
  assignPendingPhoto,
  deletePendingPhoto,
  listPendingPhotos,
  listPhotoBackfill,
  uploadPendingPhoto,
} from '@/api/photos'
import type { PhotoPendingItem, PhotoRecord } from '@/types/photos'
import { compressImageFile } from './imageCompress'
import PhotoPreviewDialog from './PhotoPreviewDialog.vue'
import PhotoThumb from './PhotoThumb.vue'
import {
  FALLBACK_PHOTO_CATEGORIES,
  PHOTO_PAGE_SIZE,
  categoryLabelFrom,
  domainLabel,
  formatDateTimeText,
  formatFileSize,
  isIdCard,
  photoActionError,
} from './photoMeta'

const props = defineProps<{
  modelValue: boolean
}>()

const emit = defineEmits<{
  (event: 'update:modelValue', value: boolean): void
  (event: 'changed', payload: { idCard?: string }): void
}>()

const visible = computed({
  get: () => props.modelValue,
  set: (value: boolean) => emit('update:modelValue', value),
})

const items = ref<PhotoPendingItem[]>([])
const page = ref(1)
const total = ref(0)
const loading = ref(false)
const loadError = ref('')
const deletingId = ref<number | null>(null)
const uploading = ref(false)
const uploadCategory = ref('ID_CARD')
const uploadInput = ref<HTMLInputElement | null>(null)

const previewVisible = ref(false)
const previewPhoto = ref<PhotoRecord | null>(null)

const assignVisible = ref(false)
const assignTarget = ref<PhotoPendingItem | null>(null)
const assignIdCard = ref('')
const assignName = ref('')
const assignHint = ref('')
const assignHintType = ref<'success' | 'warning' | 'info'>('info')
const matching = ref(false)
const assigning = ref(false)

let listTicket = 0
let matchTicket = 0

const totalPages = computed(() => Math.max(1, Math.ceil(total.value / PHOTO_PAGE_SIZE)))

function categoryText(item: PhotoPendingItem): string {
  return categoryLabelFrom(FALLBACK_PHOTO_CATEGORIES, item.category, item.categoryLabel)
}

function displayName(item: PhotoPendingItem): string {
  return item.recognizedName || item.photoName || `待归属照片 #${item.id}`
}

function toPreviewRecord(item: PhotoPendingItem): PhotoRecord {
  return {
    id: item.id,
    applicantIdCard: item.recognizedIdCard || '—',
    applicationId: null,
    category: item.category,
    categoryLabel: categoryText(item),
    photoName: displayName(item),
    fileSize: item.fileSize,
    imageFormat: item.imageFormat,
    createdAt: item.createdAt,
    hasData: true,
    personName: item.recognizedName,
  }
}

async function loadList(): Promise<void> {
  const ticket = ++listTicket
  loading.value = true
  loadError.value = ''
  try {
    const response = await listPendingPhotos({ page: page.value, pageSize: PHOTO_PAGE_SIZE })
    if (ticket !== listTicket) return
    items.value = response.items
    total.value = response.total
    if (response.page > 0) page.value = response.page
  } catch (error) {
    if (ticket !== listTicket) return
    items.value = []
    total.value = 0
    loadError.value = photoActionError(error, '待归属照片加载失败', '查询待归属照片', 'ARCHIVE_VIEW')
  } finally {
    if (ticket === listTicket) loading.value = false
  }
}

function goPage(next: number): void {
  if (next < 1 || next > totalPages.value || next === page.value) return
  page.value = next
  void loadList()
}

function openPreview(item: PhotoPendingItem): void {
  previewPhoto.value = toPreviewRecord(item)
  previewVisible.value = true
}

function pickUpload(): void {
  uploadInput.value?.click()
}

async function handleUploadPicked(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const files = Array.from(input.files ?? [])
  input.value = ''
  if (files.length === 0) return
  uploading.value = true
  let ok = 0
  let firstError = ''
  for (const file of files) {
    try {
      const compressed = await compressImageFile(file)
      await uploadPendingPhoto(compressed, uploadCategory.value)
      ok += 1
    } catch (error) {
      if (!firstError) firstError = getErrorMessage(error, '上传待归属照片失败')
    }
  }
  uploading.value = false
  if (ok > 0) {
    ElMessage.success(`已上传 ${ok} 张到待归属池`)
    page.value = 1
    await loadList()
    emit('changed', {})
  } else {
    ElMessage.error(firstError || '上传待归属照片失败')
  }
}

async function removeItem(item: PhotoPendingItem): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `确定删除待归属照片「${displayName(item)}」吗？\n删除后不可恢复。`,
      '删除待归属照片',
      { confirmButtonText: '删除', cancelButtonText: '取消', type: 'warning' },
    )
  } catch {
    return
  }
  deletingId.value = item.id
  try {
    await deletePendingPhoto(item.id)
    ElMessage.success('待归属照片已删除')
    if (items.value.length <= 1 && page.value > 1) page.value -= 1
    await loadList()
    emit('changed', {})
  } catch (error) {
    ElMessage.error(photoActionError(error, '删除待归属照片失败', '删除照片'))
  } finally {
    deletingId.value = null
  }
}

async function lookupPerson(): Promise<void> {
  const idCard = assignIdCard.value.trim().toUpperCase()
  assignHint.value = ''
  if (!idCard) {
    assignHintType.value = 'info'
    assignName.value = ''
    return
  }
  if (!isIdCard(idCard)) {
    assignHintType.value = 'warning'
    assignHint.value = '身份证号格式不正确（需 18 位）'
    return
  }
  const ticket = ++matchTicket
  matching.value = true
  try {
    const result = await listPhotoBackfill({ keyword: idCard, page: 1, pageSize: 10 })
    if (ticket !== matchTicket) return
    const hit = result.items.find((person) => person.idCard.toUpperCase() === idCard)
    if (hit) {
      if (hit.personName && hit.personName !== '—') assignName.value = hit.personName
      const domains = hit.businessTypes.map(domainLabel).filter(Boolean).join(' · ')
      assignHintType.value = 'success'
      assignHint.value = `已匹配档案人员：${assignName.value || '（姓名为空）'}${domains ? `（${domains}）` : ''}`
    } else {
      assignName.value = ''
      assignHintType.value = 'warning'
      assignHint.value = '未在低收入/高龄/临时救助/资产核查档案中匹配到该身份证，需先建立档案后再归属'
    }
  } catch (error) {
    if (ticket !== matchTicket) return
    assignHintType.value = 'warning'
    assignHint.value = photoActionError(error, '人员匹配失败', '查询人员', 'ARCHIVE_VIEW')
  } finally {
    if (ticket === matchTicket) matching.value = false
  }
}

function openAssign(item: PhotoPendingItem): void {
  assignTarget.value = item
  assignIdCard.value = (item.recognizedIdCard || '').trim().toUpperCase()
  assignName.value = item.recognizedName || ''
  assignHint.value = ''
  assignHintType.value = 'info'
  assignVisible.value = true
  if (isIdCard(assignIdCard.value)) void lookupPerson()
}

async function confirmAssign(): Promise<void> {
  const item = assignTarget.value
  if (!item) return
  const idCard = assignIdCard.value.trim().toUpperCase()
  if (!isIdCard(idCard)) {
    ElMessage.warning('请输入正确的 18 位身份证号')
    return
  }
  assigning.value = true
  try {
    await assignPendingPhoto(item.id, {
      idCard,
      name: assignName.value.trim() || undefined,
    })
    ElMessage.success(`已归属「${displayName(item)}」到档案照片`)
    assignVisible.value = false
    if (items.value.length <= 1 && page.value > 1) page.value -= 1
    await loadList()
    emit('changed', { idCard })
  } catch (error) {
    ElMessage.error(photoActionError(error, '照片归属失败', '归属照片'))
  } finally {
    assigning.value = false
  }
}

watch(
  () => props.modelValue,
  (open) => {
    if (open) {
      page.value = 1
      void loadList()
    }
  },
)
</script>

<template>
  <el-drawer
    v-model="visible"
    direction="rtl"
    size="min(820px, 96vw)"
    append-to-body
    class="photo-pending-drawer"
  >
    <template #header>
      <div class="drawer-head">
        <h2>待归属照片</h2>
        <span class="drawer-head__sub">共 {{ total }} 张 · 未带身份证采集的照片在此归属到档案人员</span>
      </div>
    </template>

    <div class="drawer-body">
      <div class="pending-toolbar">
        <el-select v-model="uploadCategory" class="upload-category" size="small">
          <el-option
            v-for="item in FALLBACK_PHOTO_CATEGORIES"
            :key="item.code"
            :label="item.label"
            :value="item.code"
          />
        </el-select>
        <el-button :icon="Upload" :loading="uploading" size="small" @click="pickUpload">
          上传到待归属池
        </el-button>
        <el-button :icon="Refresh" :loading="loading" text size="small" @click="loadList">刷新</el-button>
        <input
          ref="uploadInput"
          type="file"
          accept="image/*"
          multiple
          class="hidden-input"
          @change="handleUploadPicked"
        />
      </div>

      <el-alert
        v-if="loadError"
        type="error"
        :title="loadError"
        :closable="false"
        show-icon
        class="drawer-alert"
      >
        <el-button link type="primary" @click="loadList">重新加载</el-button>
      </el-alert>

      <div v-loading="loading && items.length > 0" class="grid-area">
        <el-skeleton v-if="loading && items.length === 0" :rows="6" animated />
        <div v-else-if="items.length > 0" class="pending-grid">
          <article v-for="item in items" :key="item.id" class="pending-card">
            <div class="pending-card__thumb">
              <PhotoThumb
                :photo-id="item.id"
                source="pending"
                :alt="displayName(item)"
                @open="openPreview(item)"
              />
              <span class="pending-card__badge">{{ categoryText(item) }}</span>
            </div>
            <div class="pending-card__body">
              <strong :title="displayName(item)">{{ displayName(item) }}</strong>
              <span class="mono pending-card__id">{{ item.recognizedIdCard || '未识别身份证' }}</span>
              <span class="pending-card__meta">
                {{ formatFileSize(item.fileSize) }} · {{ formatDateTimeText(item.createdAt) }}
              </span>
            </div>
            <div class="pending-card__actions">
              <el-button link type="primary" :icon="View" @click="openPreview(item)">预览</el-button>
              <el-button link type="primary" :icon="Check" @click="openAssign(item)">归属</el-button>
              <el-button
                link
                type="danger"
                :icon="Delete"
                :loading="deletingId === item.id"
                @click="removeItem(item)"
              >
                删除
              </el-button>
            </div>
          </article>
        </div>
        <el-empty
          v-else-if="!loading && !loadError"
          description="暂无待归属照片"
          :image-size="64"
        />
      </div>
    </div>

    <template #footer>
      <div class="drawer-footer">
        <span class="pager-note">第 {{ page }} / {{ totalPages }} 页 · 共 {{ total }} 张</span>
        <el-pagination
          v-if="total > PHOTO_PAGE_SIZE"
          small
          background
          layout="prev, pager, next"
          :current-page="page"
          :page-size="PHOTO_PAGE_SIZE"
          :total="total"
          @current-change="goPage"
        />
      </div>
    </template>
  </el-drawer>

  <PhotoPreviewDialog v-model="previewVisible" :photo="previewPhoto" source="pending" />

  <el-dialog
    v-model="assignVisible"
    title="归属到档案人员"
    width="min(520px, 92vw)"
    append-to-body
    destroy-on-close
  >
    <div v-if="assignTarget" class="assign-body">
      <div class="assign-photo">
        <div class="assign-photo__thumb">
          <PhotoThumb
            :photo-id="assignTarget.id"
            source="pending"
            :alt="displayName(assignTarget)"
          />
        </div>
        <div class="assign-photo__meta">
          <strong>{{ displayName(assignTarget) }}</strong>
          <span>{{ categoryText(assignTarget) }} · {{ formatFileSize(assignTarget.fileSize) }}</span>
          <span>{{ formatDateTimeText(assignTarget.createdAt) }}</span>
        </div>
      </div>
      <el-form label-position="top" @submit.prevent="confirmAssign">
        <el-form-item label="身份证号（须已在业务档案中）" required>
          <el-input
            v-model="assignIdCard"
            maxlength="18"
            clearable
            placeholder="请输入 18 位身份证号"
            @blur="lookupPerson"
            @keyup.enter="lookupPerson"
          >
            <template #append>
              <el-button :loading="matching" @click="lookupPerson">匹配</el-button>
            </template>
          </el-input>
        </el-form-item>
        <el-form-item label="姓名">
          <el-input v-model="assignName" maxlength="30" placeholder="匹配到人员后自动带出，可修改" />
        </el-form-item>
        <el-alert
          v-if="assignHint"
          :type="assignHintType"
          :title="assignHint"
          :closable="false"
          show-icon
        />
      </el-form>
    </div>
    <template #footer>
      <el-button @click="assignVisible = false">取消</el-button>
      <el-button
        type="primary"
        :loading="assigning"
        :disabled="!isIdCard(assignIdCard.trim())"
        @click="confirmAssign"
      >
        确认归属
      </el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.drawer-head {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.drawer-head h2 {
  margin: 0;
  color: var(--nc-ink);
  font-family: var(--nc-font-sans);
  font-size: var(--nc-text-lg);
  font-weight: 700;
}

.drawer-head__sub {
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.drawer-body {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.pending-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.upload-category {
  width: 130px;
}

.hidden-input {
  display: none;
}

.drawer-alert {
  margin: 0;
}

.grid-area {
  min-height: 200px;
}

.pending-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(190px, 1fr));
  gap: 10px;
}

.pending-card {
  display: flex;
  flex-direction: column;
  overflow: hidden;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-2);
}

.pending-card__thumb {
  position: relative;
  height: 130px;
  overflow: hidden;
  background-color: var(--nc-paper-3);
}

.pending-card__badge {
  position: absolute;
  left: 6px;
  top: 6px;
  padding: 1px 6px;
  border-radius: var(--nc-radius-xs);
  background-color: rgba(248, 243, 233, 0.92);
  color: var(--nc-seal-dark);
  font-size: 10px;
  font-weight: 600;
}

.pending-card__body {
  display: flex;
  flex-direction: column;
  gap: 2px;
  padding: 8px 10px;
  min-width: 0;
}

.pending-card__body strong {
  overflow: hidden;
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-sm);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.pending-card__id {
  overflow: hidden;
  color: var(--nc-muted-2);
  font-size: 11px;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.pending-card__meta {
  color: var(--nc-muted);
  font-size: 10px;
}

.pending-card__actions {
  display: flex;
  gap: 4px;
  padding: 0 8px 8px;
}

.pending-card__actions :deep(.el-button + .el-button) {
  margin-left: 0;
}

.drawer-footer {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.pager-note {
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.assign-body {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.assign-photo {
  display: flex;
  gap: 12px;
  align-items: center;
}

.assign-photo__thumb {
  width: 96px;
  height: 72px;
  flex: none;
  overflow: hidden;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-xs);
}

.assign-photo__meta {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.assign-photo__meta strong {
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-md);
}

.mono {
  font-family: var(--nc-font-mono);
}
</style>
