<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { Camera, Download, Search, Upload } from '@element-plus/icons-vue'
import { listPrinters } from '@/api/printers'
import {
  deletePhoto,
  exportPhotoZip,
  getPhotoPerson,
  listPendingPhotos,
  listPhotoBackfill,
  listPhotoCategories,
  listPhotos,
  printPhotos,
} from '@/api/photos'
import type {
  PhotoBackfillItem,
  PhotoBackfillStatus,
  PhotoCapturePerson,
  PhotoCategory,
  PhotoOwner,
  PhotoPrintResult,
  PhotoRecord,
} from '@/types/photos'
import type { PrinterBinding } from '@/types/api'
import NcCard from '@/components/NcCard.vue'
import { useMediaQuery } from '@/composables/useMediaQuery'
import PhotoAddDialog from './PhotoAddDialog.vue'
import PhotoBackfillDrawer from './PhotoBackfillDrawer.vue'
import PhotoPendingDrawer from './PhotoPendingDrawer.vue'
import PhotoPreviewDialog from './PhotoPreviewDialog.vue'
import PhotoPreviewPane from './PhotoPreviewPane.vue'
import PhotoScanDialog from './PhotoScanDialog.vue'
import PhotoThumb from './PhotoThumb.vue'
import {
  FALLBACK_PHOTO_CATEGORIES,
  PHOTO_PAGE_SIZE,
  buildPhotoLayoutOptions,
  categoryLabelFrom,
  displayPhotoName,
  domainLabel,
  formatDateTimeText,
  isIdCard,
  maskIdCard,
  normalizeDomain,
  photoActionError,
  saveBlob,
  timestampText,
} from './photoMeta'

type WorkspaceMode = 'idle' | 'person' | 'search'

function queryText(value: unknown): string {
  if (typeof value === 'string') return value.trim()
  if (Array.isArray(value) && typeof value[0] === 'string') return value[0].trim()
  return ''
}

function queryStatus(value: unknown): PhotoBackfillStatus {
  const text = queryText(value)
  return text === 'unuploaded' || text === 'partial' || text === 'uploaded' ? text : ''
}

const route = useRoute()
const router = useRouter()
const isNarrow = useMediaQuery('(max-width: 767px)')

const initialIdCard = queryText(route.query.idCard)
const initialName = queryText(route.query.name)
const initialDomain = normalizeDomain(queryText(route.query.domain))
const initialStatus = queryStatus(route.query.status)
const initialKeyword = queryText(route.query.keyword) || queryText(route.query.name)
const initialCategory = queryText(route.query.photoCategory) || queryText(route.query.category)
const initialTab = queryText(route.query.tab)
const returnTo = queryText(route.query.returnTo)

const categories = ref<PhotoCategory[]>([...FALLBACK_PHOTO_CATEGORIES])
const keyword = ref(initialIdCard || initialKeyword)
const categoryFilter = ref('')
const mode = ref<WorkspaceMode>('idle')
const owner = ref<PhotoOwner | null>(null)
const ownerUnregistered = ref(false)
const allPhotos = ref<PhotoRecord[]>([])
const missing = ref<PhotoCategory[]>([])
const candidates = ref<PhotoBackfillItem[]>([])
const loading = ref(false)
const listError = ref('')
const page = ref(1)
const selectedIds = ref<number[]>([])
const previewId = ref<number | null>(null)
const previewFullVisible = ref(false)
const lastQueryKeyword = ref('')

const pendingCount = ref(0)
const pendingVisible = ref(false)
const backfillVisible = ref(false)
const scanVisible = ref(false)

const addVisible = ref(false)
const addTargetIdCard = ref('')
const addTargetName = ref('')
const addBusinessId = ref<number | null>(null)
const addBusinessTypes = ref<string[]>([])
const addDefaultCategory = ref('')
const addAutoTrigger = ref<'camera' | 'files' | null>(null)
const routePresetCategory = initialCategory

const printers = ref<PrinterBinding[]>([])
const selectedPrinterId = ref<number | null>(null)
const printing = ref(false)
const exporting = ref(false)
const deletingId = ref<number | null>(null)

const filteredPhotos = computed(() =>
  categoryFilter.value
    ? allPhotos.value.filter((photo) => photo.category === categoryFilter.value)
    : allPhotos.value,
)
const visibleTotal = computed(() => filteredPhotos.value.length)
const totalPages = computed(() => Math.max(1, Math.ceil(visibleTotal.value / PHOTO_PAGE_SIZE)))
const pagedPhotos = computed(() =>
  filteredPhotos.value.slice((page.value - 1) * PHOTO_PAGE_SIZE, page.value * PHOTO_PAGE_SIZE),
)
const categoryChips = computed(() => {
  const counts = new Map<string, number>()
  for (const photo of allPhotos.value) {
    const code = photo.category || 'OTHER_CERT'
    counts.set(code, (counts.get(code) ?? 0) + 1)
  }
  const order = categories.value.map((item) => item.code)
  return [...counts.entries()]
    .sort((left, right) => {
      const li = order.indexOf(left[0])
      const ri = order.indexOf(right[0])
      return (li === -1 ? Number.MAX_SAFE_INTEGER : li) - (ri === -1 ? Number.MAX_SAFE_INTEGER : ri)
    })
    .map(([code, count]) => ({
      code,
      label: categoryLabelFrom(categories.value, code),
      count,
    }))
})
const previewPhoto = computed<PhotoRecord | null>(() => {
  const list = filteredPhotos.value
  if (list.length === 0) return null
  return list.find((photo) => photo.id === previewId.value) ?? list[0]
})
const previewIndex = computed(() => {
  const current = previewPhoto.value
  return current ? filteredPhotos.value.findIndex((photo) => photo.id === current.id) : -1
})
const hasPrev = computed(() => previewIndex.value > 0)
const hasNext = computed(
  () => previewIndex.value >= 0 && previewIndex.value < filteredPhotos.value.length - 1,
)
const selectedCount = computed(() => selectedIds.value.length)
const allSelected = computed(
  () =>
    pagedPhotos.value.length > 0 &&
    pagedPhotos.value.every((photo) => selectedIds.value.includes(photo.id)),
)
const selectedPhotos = computed(() =>
  allPhotos.value.filter((photo) => selectedIds.value.includes(photo.id)),
)
const allowCornerPrint = computed(
  () =>
    selectedCount.value > 0 &&
    selectedPhotos.value.length === selectedCount.value &&
    selectedPhotos.value.every((photo) => photo.category.toUpperCase() === 'PERSON_PHOTO'),
)
const selectedPrinter = computed(
  () => printers.value.find((printer) => printer.id === selectedPrinterId.value) ?? null,
)
const layoutOptions = computed(() => buildPhotoLayoutOptions(allowCornerPrint.value))
const emptyDescription = computed(() => {
  if (mode.value === 'idle') {
    return '输入身份证号或姓名查询，或直接点击「拍照 / 选择照片」按身份证归档'
  }
  if (mode.value === 'search') return '未找到匹配的照片'
  const name = owner.value?.personName || '该人员'
  return categoryFilter.value ? `${name}暂无此类别照片` : `${name}暂无照片`
})

/* ───────────────────────── 加载基础数据 ───────────────────────── */

async function loadCategories(): Promise<void> {
  try {
    const list = await listPhotoCategories()
    categories.value = list.length > 0 ? list : [...FALLBACK_PHOTO_CATEGORIES]
  } catch {
    categories.value = [...FALLBACK_PHOTO_CATEGORIES]
  }
}

function pickPreferredPrinter(): number | null {
  const list = printers.value
  const preferred =
    list.find((printer) => printer.isDefault && printer.online) ??
    list.find((printer) => printer.isDefault) ??
    list.find((printer) => printer.online) ??
    list[0]
  return preferred?.id ?? null
}

async function loadPrinters(): Promise<void> {
  try {
    printers.value = await listPrinters()
    if (
      selectedPrinterId.value === null ||
      !printers.value.some((printer) => printer.id === selectedPrinterId.value)
    ) {
      selectedPrinterId.value = pickPreferredPrinter()
    }
  } catch {
    printers.value = []
    selectedPrinterId.value = null
  }
}

async function refreshPendingCount(): Promise<void> {
  try {
    const response = await listPendingPhotos({ page: 1, pageSize: 1 })
    pendingCount.value = response.total
  } catch {
    // 待归属数量只是角标，读取失败不打断主流程
  }
}

/* ───────────────────────── 查询人员 / 照片 ───────────────────────── */

interface LoadPersonOptions {
  keepView?: boolean
  preferPhotoId?: number
  suppressUnregisteredNotice?: boolean
}

async function loadPerson(
  idCard: string,
  fallbackName = '',
  options: LoadPersonOptions = {},
): Promise<void> {
  const id = idCard.trim().toUpperCase()
  if (!isIdCard(id)) {
    ElMessage.warning('请输入正确的 18 位身份证号')
    return
  }

  const previousMode = mode.value
  loading.value = true
  listError.value = ''
  candidates.value = []
  mode.value = 'person'

  try {
    let person: { owner: PhotoOwner; photos: PhotoRecord[]; missing: PhotoCategory[] } | null = null
    try {
      const loaded = await getPhotoPerson(id)
      person = { owner: loaded.owner, photos: loaded.photos, missing: loaded.missing }
    } catch (personError) {
      // 未建档人员：按身份证在库内找已归档照片，并允许继续按身份证直接归档
      let fallbackPhotos: PhotoRecord[] | null = null
      try {
        const response = await listPhotos({ keyword: id, page: 1, pageSize: 100 })
        fallbackPhotos = response.items.filter(
          (photo) => photo.applicantIdCard.trim().toUpperCase() === id,
        )
      } catch {
        fallbackPhotos = null
      }
      if (fallbackPhotos === null) throw personError

      owner.value = {
        idCard: id,
        personName: fallbackName || fallbackPhotos[0]?.personName || '',
        businessTypes: [],
        businessId: null,
        photoCount: fallbackPhotos.length,
        hasPhoto: fallbackPhotos.length > 0,
      }
      allPhotos.value = fallbackPhotos
      missing.value = []
      ownerUnregistered.value = true
      keyword.value = id
      lastQueryKeyword.value = id
      if (!options.keepView) {
        categoryFilter.value = ''
        page.value = 1
        selectedIds.value = []
      } else {
        if (
          categoryFilter.value &&
          !fallbackPhotos.some((photo) => photo.category === categoryFilter.value)
        ) {
          categoryFilter.value = ''
        }
        selectedIds.value = selectedIds.value.filter((value) =>
          fallbackPhotos!.some((photo) => photo.id === value),
        )
      }
      const preferred = options.preferPhotoId
        ? fallbackPhotos.find((photo) => photo.id === options.preferPhotoId)
        : null
      previewId.value =
        preferred?.id ??
        (fallbackPhotos.some((photo) => photo.id === previewId.value)
          ? previewId.value
          : fallbackPhotos[0]?.id ?? null)
      if (!options.suppressUnregisteredNotice) {
        ElMessage.info('未在四类业务档案中匹配到该身份证，可按身份证直接归档照片')
      }
      return
    }

    owner.value = person.owner
    allPhotos.value = person.photos
    missing.value = person.missing
    ownerUnregistered.value = false
    keyword.value = person.owner.idCard || id
    lastQueryKeyword.value = person.owner.idCard || id

    if (!options.keepView) {
      categoryFilter.value = ''
      page.value = 1
      selectedIds.value = []
    } else {
      if (
        categoryFilter.value &&
        !person.photos.some((photo) => photo.category === categoryFilter.value)
      ) {
        categoryFilter.value = ''
      }
      selectedIds.value = selectedIds.value.filter((value) =>
        person.photos.some((photo) => photo.id === value),
      )
    }

    if (page.value > totalPages.value) page.value = 1
    const preferred = options.preferPhotoId
      ? person.photos.find((photo) => photo.id === options.preferPhotoId)
      : null
    const keepCurrent = person.photos.some((photo) => photo.id === previewId.value)
    previewId.value =
      preferred?.id ?? (keepCurrent ? previewId.value : person.photos[0]?.id ?? null)
  } catch (error) {
    mode.value = previousMode
    listError.value = photoActionError(error, '人员照片加载失败', '查询照片', 'ARCHIVE_VIEW')
    ElMessage.error(listError.value)
  } finally {
    loading.value = false
  }
}

async function searchLibrary(text: string): Promise<void> {
  loading.value = true
  listError.value = ''
  const previousMode = mode.value
  try {
    const response = await listPhotos({ keyword: text, page: 1, pageSize: 100 })
    mode.value = 'search'
    owner.value = null
    ownerUnregistered.value = false
    allPhotos.value = response.items
    missing.value = []
    categoryFilter.value = ''
    page.value = 1
    selectedIds.value = []
    previewId.value = response.items[0]?.id ?? null
    lastQueryKeyword.value = text
    if (response.items.length === 0) {
      ElMessage.info('未找到匹配的人员或照片，请核对姓名/身份证号')
    }
  } catch (error) {
    mode.value = previousMode
    listError.value = photoActionError(error, '照片检索失败', '查询照片', 'ARCHIVE_VIEW')
    ElMessage.error(listError.value)
  } finally {
    loading.value = false
  }
}

async function searchByName(text: string): Promise<void> {
  loading.value = true
  listError.value = ''
  candidates.value = []
  try {
    const response = await listPhotoBackfill({ keyword: text, page: 1, pageSize: 20 })
    const hits = response.items
    if (hits.length === 1) {
      await loadPerson(hits[0].idCard, hits[0].personName === '—' ? '' : hits[0].personName)
      return
    }
    if (hits.length > 1) {
      candidates.value = hits.slice(0, 12)
      return
    }
  } catch (error) {
    listError.value = photoActionError(error, '人员查询失败', '查询人员', 'ARCHIVE_VIEW')
    ElMessage.error(listError.value)
    return
  } finally {
    loading.value = false
  }
  await searchLibrary(text)
}

async function submitSearch(): Promise<void> {
  const text = keyword.value.trim()
  if (!text) {
    ElMessage.warning('请输入身份证号或姓名')
    return
  }
  candidates.value = []
  if (isIdCard(text)) {
    await loadPerson(text.toUpperCase())
  } else {
    await searchByName(text)
  }
}

function selectCandidate(item: PhotoBackfillItem): void {
  candidates.value = []
  void loadPerson(item.idCard, item.personName === '—' ? '' : item.personName)
}

function goBack(): void {
  if (returnTo && returnTo.startsWith('/')) {
    void router.push(returnTo)
    return
  }
  if (window.history.length > 1) router.back()
  else void router.push('/')
}

/* ───────────────────────── 筛选 / 勾选 / 分页 ───────────────────────── */

function setCategory(code: string): void {
  categoryFilter.value = code
  page.value = 1
  selectedIds.value = []
  const first = filteredPhotos.value[0]
  previewId.value = first?.id ?? null
}

function handleCategorySelect(): void {
  setCategory(categoryFilter.value)
}

function goPage(next: number): void {
  if (next < 1 || next > totalPages.value || next === page.value) return
  page.value = next
  selectedIds.value = []
  const first = filteredPhotos.value[(next - 1) * PHOTO_PAGE_SIZE]
  if (first) previewId.value = first.id
}

function toggleSelect(id: number): void {
  selectedIds.value = selectedIds.value.includes(id)
    ? selectedIds.value.filter((value) => value !== id)
    : [...selectedIds.value, id]
}

function toggleSelectAll(): void {
  if (allSelected.value) {
    selectedIds.value = []
    return
  }
  selectedIds.value = pagedPhotos.value.map((photo) => photo.id)
}

function openPreview(photo: PhotoRecord): void {
  previewId.value = photo.id
  if (isNarrow.value) previewFullVisible.value = true
}

function movePreview(delta: number): void {
  const list = filteredPhotos.value
  const next = previewIndex.value + delta
  if (next < 0 || next >= list.length) return
  previewId.value = list[next].id
}

/* ───────────────────────── 添加 / 扫描 / 抽屉 ───────────────────────── */

const firstMissingCode = computed(() => missing.value[0]?.code ?? '')

function openAdd(
  trigger: 'camera' | 'files' | null = null,
  options: { category?: string; person?: PhotoCapturePerson } = {},
): void {
  const person = options.person
  if (person) {
    addTargetIdCard.value = person.idCard
    addTargetName.value = person.name
    addBusinessId.value = person.businessId
    addBusinessTypes.value = person.businessTypes
    addDefaultCategory.value = options.category || routePresetCategory || 'ID_CARD'
  } else if (owner.value) {
    addTargetIdCard.value = owner.value.idCard
    addTargetName.value = owner.value.personName
    addBusinessId.value = owner.value.businessId
    addBusinessTypes.value = owner.value.businessTypes
    addDefaultCategory.value =
      options.category || routePresetCategory || firstMissingCode.value || 'ID_CARD'
  } else {
    addTargetIdCard.value = isIdCard(keyword.value) ? keyword.value.toUpperCase() : ''
    addTargetName.value = ''
    addBusinessId.value = null
    addBusinessTypes.value = []
    addDefaultCategory.value = options.category || routePresetCategory || 'ID_CARD'
  }
  addAutoTrigger.value = trigger && isIdCard(addTargetIdCard.value) ? trigger : null
  addVisible.value = true
}

let uploadedRefreshTimer: number | undefined
let pendingUploadRefresh: { idCard: string; photoId: number } | null = null

function handleUploaded(payload: { idCard: string; photoId: number }): void {
  pendingUploadRefresh = payload
  if (uploadedRefreshTimer !== undefined) window.clearTimeout(uploadedRefreshTimer)
  uploadedRefreshTimer = window.setTimeout(() => {
    uploadedRefreshTimer = undefined
    const latest = pendingUploadRefresh
    pendingUploadRefresh = null
    if (!latest) return
    const id = latest.idCard.toUpperCase()
    const sameOwner = owner.value?.idCard.toUpperCase() === id
    const name = sameOwner ? owner.value?.personName ?? '' : addTargetName.value
    void loadPerson(id, name, {
      preferPhotoId: latest.photoId,
      suppressUnregisteredNotice: true,
    })
  }, 220)
}

function handleScanFound(payload: { idCard: string; name: string }): void {
  candidates.value = []
  keyword.value = payload.idCard
  void loadPerson(payload.idCard, payload.name)
}

function selectFromBackfill(person: PhotoCapturePerson): void {
  keyword.value = person.idCard
  void loadPerson(person.idCard, person.name === '—' ? '' : person.name)
}

function addFromBackfill(person: PhotoCapturePerson): void {
  openAdd(null, { person })
}

function handlePendingChanged(payload: { idCard?: string }): void {
  void refreshPendingCount()
  const id = payload.idCard?.trim().toUpperCase()
  if (id && owner.value && owner.value.idCard.toUpperCase() === id) {
    void loadPerson(owner.value.idCard, owner.value.personName, {
      keepView: true,
      suppressUnregisteredNotice: true,
    })
  }
}

/* ───────────────────────── 打印 / 导出 / 删除 ───────────────────────── */

function layoutFromCommand(value: unknown): '' | 'FULL_PAGE' | 'HALF_PAGE' | 'ID_CARD' | 'CORNER' {
  const text = typeof value === 'string' ? value : ''
  return text === 'FULL_PAGE' || text === 'HALF_PAGE' || text === 'ID_CARD' || text === 'CORNER'
    ? text
    : ''
}

function reportPrintResult(result: PhotoPrintResult): void {
  if (result.failures.length === 0) {
    ElMessage.success(
      result.jobNo
        ? `打印任务 ${result.jobNo} 已推送（${result.successCount} 张）`
        : `打印任务已推送（${result.successCount} 张）`,
    )
    return
  }
  const reason = result.failures.map((item) => item.message).join('；')
  if (result.successCount > 0) {
    ElMessage.warning(`成功 ${result.successCount} 张，失败 ${result.failures.length} 项：${reason}`)
  } else {
    ElMessage.error(`照片打印失败：${reason || result.message || '未知原因'}`)
  }
}

async function sendPrint(ids: number[], layoutValue: unknown): Promise<void> {
  if (ids.length === 0) {
    ElMessage.warning('请先勾选要打印的照片')
    return
  }
  printing.value = true
  try {
    const bindingId =
      typeof selectedPrinterId.value === 'number' ? selectedPrinterId.value : null
    const result = await printPhotos({
      photoIds: ids,
      layout: layoutFromCommand(layoutValue),
      bindingId,
      printerName: selectedPrinter.value?.printerName,
    })
    reportPrintResult(result)
  } catch (error) {
    ElMessage.error(
      photoActionError(error, '照片打印失败', '打印照片', 'PRINT_FAMILYAPPLICATION'),
    )
  } finally {
    printing.value = false
  }
}

function quickPrint(layoutValue: unknown = ''): void {
  if (selectedIds.value.length === 0) {
    ElMessage.warning('请先勾选要打印的照片')
    return
  }
  void sendPrint([...selectedIds.value], layoutValue)
}

function printPreview(): void {
  if (previewPhoto.value) void sendPrint([previewPhoto.value.id], '')
}

function exportBlob(blob: Blob, filename: string): void {
  saveBlob(blob, filename)
  ElMessage.success('导出文件已开始下载')
}

async function exportSelected(): Promise<void> {
  const ids = [...selectedIds.value]
  if (ids.length === 0) {
    ElMessage.warning('请先勾选要导出的照片')
    return
  }
  exporting.value = true
  try {
    const blob = await exportPhotoZip(ids)
    exportBlob(blob, `照片_选中${ids.length}张_${timestampText()}.zip`)
  } catch (error) {
    ElMessage.error(photoActionError(error, '导出照片失败', '导出照片', 'ARCHIVE_VIEW'))
  } finally {
    exporting.value = false
  }
}

async function exportCurrentAll(): Promise<void> {
  const ids = allPhotos.value.map((photo) => photo.id)
  if (ids.length === 0) {
    ElMessage.warning('当前没有可导出的照片')
    return
  }
  exporting.value = true
  try {
    const blob = await exportPhotoZip(ids)
    const name = (owner.value?.personName || '当前结果').replace(/[\\/:*?"<>|]/g, '_')
    exportBlob(blob, `照片_${name}_${timestampText()}.zip`)
  } catch (error) {
    ElMessage.error(photoActionError(error, '导出照片失败', '导出照片', 'ARCHIVE_VIEW'))
  } finally {
    exporting.value = false
  }
}

function handleExportCommand(command: string | number | object): void {
  if (command === 'selected') void exportSelected()
  else if (command === 'current') void exportCurrentAll()
}

async function exportPreview(): Promise<void> {
  const photo = previewPhoto.value
  if (!photo) return
  exporting.value = true
  try {
    const blob = await exportPhotoZip([photo.id])
    exportBlob(blob, `照片_${displayPhotoName(photo)}_${timestampText()}.zip`)
  } catch (error) {
    ElMessage.error(photoActionError(error, '导出照片失败', '导出照片', 'ARCHIVE_VIEW'))
  } finally {
    exporting.value = false
  }
}

async function removePhoto(photo: PhotoRecord): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `确定删除照片「${displayPhotoName(photo)}」吗？\n删除后不可恢复。`,
      '确认删除',
      { confirmButtonText: '删除', cancelButtonText: '取消', type: 'warning' },
    )
  } catch {
    return
  }
  deletingId.value = photo.id
  try {
    await deletePhoto(photo.id)
    ElMessage.success('照片已删除')
    selectedIds.value = selectedIds.value.filter((id) => id !== photo.id)
    if (mode.value === 'person' && owner.value) {
      if (previewId.value === photo.id) previewId.value = null
      await loadPerson(owner.value.idCard, owner.value.personName, { keepView: true })
    } else {
      allPhotos.value = allPhotos.value.filter((item) => item.id !== photo.id)
      if (previewId.value === photo.id) previewId.value = null
      if (
        categoryFilter.value &&
        !allPhotos.value.some((item) => item.category === categoryFilter.value)
      ) {
        categoryFilter.value = ''
      }
      if (page.value > totalPages.value) page.value = totalPages.value
    }
  } catch (error) {
    ElMessage.error(photoActionError(error, '删除照片失败', '删除照片'))
  } finally {
    deletingId.value = null
  }
}

function removePreview(): void {
  if (previewPhoto.value) void removePhoto(previewPhoto.value)
}

/* ───────────────────────── 初始化 ───────────────────────── */

onMounted(async () => {
  void loadCategories()
  void loadPrinters()
  void refreshPendingCount()

  if (initialIdCard) {
    if (!isIdCard(initialIdCard)) {
      ElMessage.warning('入口身份证号格式不正确，已按关键字查询')
      await submitSearch()
      return
    }
    keyword.value = initialIdCard.toUpperCase()
    await loadPerson(initialIdCard, initialName)
    if (initialCategory && allPhotos.value.some((photo) => photo.category === initialCategory)) {
      setCategory(initialCategory)
    }
    return
  }

  if (initialTab === 'pending') {
    pendingVisible.value = true
    return
  }
  if (initialTab === 'backfill') {
    backfillVisible.value = true
    return
  }
  if (initialKeyword) {
    keyword.value = initialKeyword
    await submitSearch()
    if (initialCategory && allPhotos.value.some((photo) => photo.category === initialCategory)) {
      setCategory(initialCategory)
    }
  }
})

onBeforeUnmount(() => {
  if (uploadedRefreshTimer !== undefined) window.clearTimeout(uploadedRefreshTimer)
})
</script>

<template>
  <div class="nc-page photo-center">
    <header class="photo-top">
      <button type="button" class="back-btn" @click="goBack">← 返回</button>
      <div class="photo-top__title">
        <h1>档案照片</h1>
        <p>查询 / 采集 / 补传 / 打印，一屏完成</p>
      </div>
    </header>

    <section class="toolbar-card">
      <form class="search-row" @submit.prevent="submitSearch">
        <el-input
          v-model="keyword"
          class="search-input"
          size="large"
          clearable
          :prefix-icon="Search"
          placeholder="身份证号 / 姓名，回车查询"
        />
        <el-select
          v-model="categoryFilter"
          class="search-category"
          size="large"
          placeholder="全部类别"
          @change="handleCategorySelect"
        >
          <el-option label="全部类别" value="" />
          <el-option
            v-for="item in categories"
            :key="item.code"
            :label="item.label"
            :value="item.code"
          />
        </el-select>
        <el-button type="primary" size="large" native-type="submit" :loading="loading">
          查询
        </el-button>
        <el-button size="large" :icon="Camera" @click="scanVisible = true">扫描识别</el-button>
        <el-dropdown @command="handleExportCommand">
          <el-button size="large" :icon="Download" :loading="exporting">导出 ▾</el-button>
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item command="selected" :disabled="selectedCount === 0">
                导出选中（{{ selectedCount }}）
              </el-dropdown-item>
              <el-dropdown-item command="current" :disabled="allPhotos.length === 0">
                导出{{ owner ? '当前人全部' : '当前结果' }}（{{ allPhotos.length }}）
              </el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
      </form>

      <div v-if="candidates.length > 0" class="candidate-row">
        <span class="candidate-label">匹配到 {{ candidates.length }} 人，请选择：</span>
        <button
          v-for="item in candidates"
          :key="item.idCard"
          type="button"
          class="candidate-chip"
          @click="selectCandidate(item)"
        >
          <strong>{{ item.personName }}</strong>
          <span class="mono">{{ maskIdCard(item.idCard) }}</span>
          <span class="candidate-domains">
            {{ item.businessTypes.map((code) => domainLabel(code)).join(' / ') || '未归类' }}
          </span>
        </button>
      </div>

      <div class="owner-row">
        <template v-if="owner">
          <span class="owner-label">当前归属：</span>
          <strong class="owner-name">{{ owner.personName || '未建档人员' }}</strong>
          <span class="mono owner-id">{{ maskIdCard(owner.idCard) }}</span>
          <span v-for="code in owner.businessTypes" :key="code" class="domain-tag">
            {{ domainLabel(code) }}
          </span>
          <el-tag v-if="ownerUnregistered" size="small" type="info" effect="plain">
            未在档案中，可按身份证归档
          </el-tag>
          <span v-if="missing.length > 0" class="missing-group">
            <span class="missing-label">缺：</span>
            <button
              v-for="item in missing"
              :key="item.code"
              type="button"
              class="missing-chip"
              title="点击添加该类别照片"
              @click="openAdd(null, { category: item.code })"
            >
              {{ item.label }}
            </button>
          </span>
          <span v-else-if="owner.businessTypes.length > 0" class="complete-hint">
            常用证件已齐全
          </span>
        </template>
        <template v-else-if="mode === 'search'">
          <span class="owner-label">库内搜索：</span>
          <strong class="owner-name">{{ lastQueryKeyword }}</strong>
          <span class="owner-meta">共 {{ allPhotos.length }} 张照片</span>
        </template>
        <template v-else>
          <span class="owner-hint">
            输入身份证号或姓名查询；不在档案人员也可按身份证直接归档照片。
          </span>
        </template>
      </div>

      <div class="action-row">
        <el-button type="primary" :icon="Camera" @click="openAdd('camera')">拍照</el-button>
        <el-button :icon="Upload" @click="openAdd('files')">选择照片</el-button>
        <el-button @click="backfillVisible = true">照片补传</el-button>
        <el-button @click="pendingVisible = true">
          待归属
          <span v-if="pendingCount > 0" class="count-badge">{{ pendingCount }}</span>
        </el-button>

        <span class="action-divider" />

        <el-button link :disabled="pagedPhotos.length === 0" @click="toggleSelectAll">
          {{ allSelected ? '清空勾选' : '全选本页' }}
        </el-button>
        <span class="selection-info">
          已选 <strong>{{ selectedCount }}</strong> 张
        </span>

        <span class="action-spacer" />

        <el-select
          v-model="selectedPrinterId"
          class="printer-select"
          placeholder="默认打印机"
          clearable
        >
          <el-option
            v-for="printer in printers"
            :key="printer.id"
            :label="`${printer.deviceName} · ${printer.printerName}${printer.online ? '' : '（离线）'}`"
            :value="printer.id"
          />
        </el-select>
        <el-dropdown
          split-button
          type="primary"
          :disabled="selectedCount === 0 || printing"
          @click="quickPrint()"
          @command="quickPrint"
        >
          {{ printing ? '推送中…' : '推送打印' }}
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item
                v-for="option in layoutOptions"
                :key="option.value || 'default'"
                :command="option.value"
              >
                {{ option.label }}
              </el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
      </div>
    </section>

    <div class="workspace" :class="{ 'is-narrow': isNarrow }">
      <NcCard title="照片清单" padding="none" class="list-card">
        <template #actions>
          <span class="list-count">共 {{ visibleTotal }} 张</span>
        </template>

        <div class="chips-row">
          <button
            type="button"
            class="cat-chip"
            :class="{ 'is-active': !categoryFilter }"
            @click="setCategory('')"
          >
            全部 <em>{{ allPhotos.length }}</em>
          </button>
          <button
            v-for="chip in categoryChips"
            :key="chip.code"
            type="button"
            class="cat-chip"
            :class="{ 'is-active': categoryFilter === chip.code }"
            @click="setCategory(chip.code)"
          >
            {{ chip.label }} <em>{{ chip.count }}</em>
          </button>
        </div>

        <el-alert
          v-if="listError"
          type="error"
          :title="listError"
          :closable="false"
          show-icon
          class="list-alert"
        >
          <el-button link type="primary" @click="submitSearch">重新查询</el-button>
        </el-alert>

        <div v-loading="loading && allPhotos.length > 0" class="grid-area">
          <el-skeleton
            v-if="loading && allPhotos.length === 0"
            :rows="6"
            animated
            class="grid-skeleton"
          />
          <div v-else-if="pagedPhotos.length > 0" class="photo-grid">
            <article
              v-for="photo in pagedPhotos"
              :key="photo.id"
              class="photo-card"
              :class="{
                'is-selected': selectedIds.includes(photo.id),
                'is-preview': previewPhoto?.id === photo.id,
              }"
              @click="openPreview(photo)"
            >
              <div class="photo-card__check" @click.stop>
                <el-checkbox
                  :model-value="selectedIds.includes(photo.id)"
                  @change="toggleSelect(photo.id)"
                />
              </div>
              <div class="photo-card__thumb">
                <PhotoThumb :photo-id="photo.id" :alt="displayPhotoName(photo)" />
              </div>
              <div class="photo-card__body">
                <strong :title="displayPhotoName(photo)">{{ displayPhotoName(photo) }}</strong>
                <div class="photo-card__meta">
                  <span class="chip">
                    {{ categoryLabelFrom(categories, photo.category, photo.categoryLabel) }}
                  </span>
                  <span>{{ formatDateTimeText(photo.createdAt) }}</span>
                </div>
              </div>
              <div class="photo-card__status">
                <span v-if="deletingId === photo.id">删除中…</span>
              </div>
            </article>
          </div>
          <div v-else-if="!loading" class="empty-wrap">
            <el-empty :description="emptyDescription" :image-size="72">
              <div v-if="owner" class="empty-actions">
                <el-button type="primary" :icon="Camera" @click="openAdd('camera')">拍照</el-button>
                <el-button :icon="Upload" @click="openAdd('files')">选择照片</el-button>
              </div>
            </el-empty>
          </div>
        </div>

        <template #footer>
          <div class="footer-bar">
            <span class="pager-note">
              第 {{ page }} / {{ totalPages }} 页 · 每页 {{ PHOTO_PAGE_SIZE }} 张 · 共
              {{ visibleTotal }} 张
            </span>
            <el-pagination
              v-if="visibleTotal > PHOTO_PAGE_SIZE"
              small
              background
              layout="prev, pager, next"
              :current-page="page"
              :page-size="PHOTO_PAGE_SIZE"
              :total="visibleTotal"
              @current-change="goPage"
            />
          </div>
        </template>
      </NcCard>

      <NcCard v-if="!isNarrow" padding="none" class="preview-card">
        <PhotoPreviewPane
          :photo="previewPhoto"
          :index="Math.max(0, previewIndex)"
          :total="filteredPhotos.length"
          :has-prev="hasPrev"
          :has-next="hasNext"
          @print="printPreview"
          @export="exportPreview"
          @delete="removePreview"
          @open-full="previewFullVisible = true"
          @prev="movePreview(-1)"
          @next="movePreview(1)"
        />
      </NcCard>
    </div>

    <PhotoAddDialog
      v-model="addVisible"
      :id-card="addTargetIdCard"
      :person-name="addTargetName"
      :business-id="addBusinessId"
      :business-types="addBusinessTypes"
      :categories="categories"
      :default-category="addDefaultCategory"
      :auto-trigger="addAutoTrigger"
      @uploaded="handleUploaded"
    />

    <PhotoScanDialog v-model="scanVisible" @found="handleScanFound" />

    <PhotoBackfillDrawer
      v-model="backfillVisible"
      :initial-keyword="initialKeyword"
      :initial-domain="initialDomain"
      :initial-status="initialStatus"
      @select-person="selectFromBackfill"
      @add-person="addFromBackfill"
    />

    <PhotoPendingDrawer v-model="pendingVisible" @changed="handlePendingChanged" />

    <PhotoPreviewDialog v-model="previewFullVisible" :photo="previewPhoto" />
  </div>
</template>

<style scoped>
.photo-center {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.photo-top {
  display: flex;
  align-items: center;
  gap: 14px;
}

.back-btn {
  flex: none;
  padding: 4px 8px;
  border: none;
  border-radius: var(--nc-radius-xs);
  background: transparent;
  color: var(--nc-seal-dark);
  font-size: var(--nc-text-sm);
  font-weight: 600;
  cursor: pointer;
}

.back-btn:hover {
  background-color: var(--nc-seal-soft);
}

.photo-top__title {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.photo-top__title h1 {
  margin: 0;
  color: var(--nc-ink);
  font-family: var(--nc-font-sans);
  font-size: var(--nc-text-2xl);
  font-weight: 700;
  line-height: 1.25;
}

.photo-top__title p {
  margin: 0;
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.toolbar-card {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 12px 14px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-md);
  background-color: var(--nc-paper-2);
  box-shadow: var(--nc-shadow-xs);
}

.search-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.search-input {
  flex: 1 1 280px;
  max-width: 460px;
}

.search-category {
  width: 150px;
}

.search-row :deep(.el-button + .el-button) {
  margin-left: 0;
}

.candidate-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  padding: 8px 10px;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-3);
}

.candidate-label {
  color: var(--nc-muted-2);
  font-size: var(--nc-text-xs);
}

.candidate-chip {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 4px 10px;
  border: 1px solid var(--nc-line);
  border-radius: 999px;
  background-color: var(--nc-paper-2);
  color: var(--nc-ink-2);
  font-size: var(--nc-text-xs);
  cursor: pointer;
}

.candidate-chip:hover {
  border-color: var(--nc-seal);
  color: var(--nc-seal-dark);
}

.candidate-domains {
  color: var(--nc-muted);
  font-size: 10px;
}

.owner-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 8px;
  padding: 8px 10px;
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-3);
  font-size: var(--nc-text-sm);
}

.owner-label {
  color: var(--nc-muted-2);
}

.owner-name {
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-md);
}

.owner-id {
  color: var(--nc-muted-2);
  font-size: var(--nc-text-xs);
}

.owner-meta,
.owner-hint {
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.domain-tag {
  padding: 1px 6px;
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal-dark);
  font-size: 10px;
  font-weight: 600;
}

.missing-group {
  display: inline-flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px;
  margin-left: 4px;
}

.missing-label {
  color: var(--nc-amber-dark);
  font-size: var(--nc-text-xs);
  font-weight: 600;
}

.missing-chip {
  padding: 1px 8px;
  border: 1px solid rgba(180, 83, 9, 0.35);
  border-radius: 999px;
  background-color: var(--nc-amber-soft);
  color: var(--nc-amber-dark);
  font-size: 11px;
  cursor: pointer;
}

.missing-chip:hover {
  border-color: var(--nc-amber-dark);
}

.complete-hint {
  color: var(--nc-pine-dark);
  font-size: var(--nc-text-xs);
}

.action-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.action-row :deep(.el-button + .el-button) {
  margin-left: 0;
}

.count-badge {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: 18px;
  height: 18px;
  margin-left: 5px;
  padding: 0 5px;
  border-radius: 999px;
  background-color: var(--nc-seal);
  color: #fff;
  font-family: var(--nc-font-mono);
  font-size: 10px;
  line-height: 1;
}

.action-divider {
  width: 1px;
  height: 22px;
  margin: 0 2px;
  background-color: var(--nc-line);
}

.selection-info {
  color: var(--nc-muted-2);
  font-size: var(--nc-text-sm);
}

.selection-info strong {
  color: var(--nc-seal-dark);
  font-family: var(--nc-font-mono);
}

.action-spacer {
  flex: 1 1 auto;
}

.printer-select {
  width: 190px;
}

.workspace {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(300px, 0.42fr);
  gap: 12px;
  align-items: start;
}

.workspace.is-narrow {
  grid-template-columns: minmax(0, 1fr);
}

.list-card,
.preview-card {
  overflow: hidden;
}

.preview-card {
  position: sticky;
  top: 12px;
}

.chips-row {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  padding: 10px 14px;
}

.cat-chip {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 4px 10px;
  border: 1px solid var(--nc-line);
  border-radius: 999px;
  background-color: var(--nc-paper-2);
  color: var(--nc-ink-2);
  font-size: var(--nc-text-xs);
  cursor: pointer;
  transition:
    border-color var(--nc-transition),
    background-color var(--nc-transition),
    color var(--nc-transition);
}

.cat-chip em {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: 10px;
  font-style: normal;
}

.cat-chip:hover {
  border-color: var(--nc-seal);
  color: var(--nc-seal-dark);
}

.cat-chip.is-active {
  border-color: var(--nc-seal);
  background-color: var(--nc-seal);
  color: #fff;
  font-weight: 600;
}

.cat-chip.is-active em {
  color: rgba(255, 255, 255, 0.82);
}

.list-count {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: var(--nc-text-xs);
}

.list-alert {
  margin: 0 14px 10px;
  width: auto;
}

.grid-area {
  min-height: 320px;
  padding: 0 14px 12px;
}

.grid-skeleton {
  padding: 8px;
}

.photo-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(168px, 1fr));
  gap: 10px;
}

.photo-card {
  position: relative;
  display: flex;
  flex-direction: column;
  min-width: 0;
  overflow: hidden;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-2);
  cursor: pointer;
  transition:
    border-color var(--nc-transition),
    box-shadow var(--nc-transition);
}

.photo-card:hover {
  box-shadow: var(--nc-shadow-sm);
}

.photo-card.is-preview {
  box-shadow: inset 0 0 0 1px var(--nc-seal);
}

.photo-card.is-selected {
  border-color: var(--nc-seal);
  box-shadow: inset 0 0 0 1px var(--nc-seal);
}

.photo-card__check {
  position: absolute;
  top: 5px;
  left: 5px;
  z-index: 2;
  display: flex;
  align-items: center;
  justify-content: center;
  width: 28px;
  height: 28px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-xs);
  background-color: rgba(248, 243, 233, 0.9);
}

.photo-card__thumb {
  height: 130px;
  overflow: hidden;
  background-color: var(--nc-paper-3);
}

.photo-card__body {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 8px 9px 9px;
  min-width: 0;
}

.photo-card__body strong {
  overflow: hidden;
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-sm);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.photo-card__meta {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px 6px;
  color: var(--nc-muted);
  font-size: 10px;
}

.chip {
  flex: none;
  padding: 1px 6px;
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal-dark);
  font-size: 10px;
  font-weight: 600;
  white-space: nowrap;
}

.photo-card__status {
  min-height: 0;
  color: var(--nc-danger);
  font-size: 10px;
  padding: 0 9px;
}

.photo-card__status:empty {
  display: none;
}

.empty-wrap {
  padding: 14px 8px;
}

.empty-actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 8px;
}

.empty-actions :deep(.el-button + .el-button) {
  margin-left: 0;
}

.list-card :deep(.nc-card__foot) {
  margin-top: 0;
  padding: 10px 14px;
}

.footer-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 14px;
}

.pager-note {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: var(--nc-text-xs);
}

.footer-bar :deep(.el-pagination) {
  margin-left: auto;
}

.mono {
  font-family: var(--nc-font-mono);
}

@media (max-width: 1200px) {
  .action-spacer {
    flex-basis: 100%;
    height: 0;
  }
}

@media (max-width: 900px) {
  .workspace {
    grid-template-columns: minmax(0, 1fr);
  }
}

@media (max-width: 767px) {
  .photo-top__title h1 {
    font-size: var(--nc-text-xl);
  }

  .toolbar-card {
    padding: 10px 12px;
  }

  .search-input {
    flex-basis: 100%;
    max-width: none;
  }

  .search-category {
    flex: 1 1 130px;
    width: auto;
  }

  .action-divider {
    display: none;
  }

  .printer-select {
    flex: 1 1 150px;
    width: auto;
  }

  .grid-area {
    padding: 0 10px 10px;
  }

  .chips-row {
    flex-wrap: nowrap;
    overflow-x: auto;
    padding: 8px 10px 10px;
    -webkit-overflow-scrolling: touch;
  }

  .cat-chip {
    flex: none;
    min-height: 34px;
  }

  .search-row :deep(.el-button),
  .action-row :deep(.el-button) {
    min-height: 40px;
  }

  .photo-card__check {
    width: 32px;
    height: 32px;
  }

  .photo-grid {
    grid-template-columns: repeat(auto-fill, minmax(140px, 1fr));
    gap: 8px;
  }

  .photo-card__thumb {
    height: 112px;
  }

  .footer-bar :deep(.el-pagination) {
    margin-left: 0;
  }
}
</style>
