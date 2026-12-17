<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Camera, Refresh, Search, View } from '@element-plus/icons-vue'
import { listPhotoBackfill } from '@/api/photos'
import type { PhotoBackfillItem, PhotoBackfillStatus, PhotoCapturePerson, PhotoDomain } from '@/types/photos'
import {
  PHOTO_DOMAIN_OPTIONS,
  PHOTO_PAGE_SIZE,
  PHOTO_STATUS_OPTIONS,
  backfillStatusMeta,
  domainLabel,
  missingCountFor,
  normalizeDomain,
  photoActionError,
  toCapturePerson,
  uploadPercent,
} from './photoMeta'

const props = withDefaults(
  defineProps<{
    modelValue: boolean
    initialKeyword?: string
    initialDomain?: string
    initialStatus?: PhotoBackfillStatus
  }>(),
  {
    initialKeyword: '',
    initialDomain: '',
    initialStatus: '',
  },
)

const emit = defineEmits<{
  (event: 'update:modelValue', value: boolean): void
  (event: 'select-person', person: PhotoCapturePerson): void
  (event: 'add-person', person: PhotoCapturePerson): void
}>()

const visible = computed({
  get: () => props.modelValue,
  set: (value: boolean) => emit('update:modelValue', value),
})

const keyword = ref('')
const domain = ref<PhotoDomain>('')
const status = ref<PhotoBackfillStatus>('')
const page = ref(1)
const total = ref(0)
const items = ref<PhotoBackfillItem[]>([])
const loading = ref(false)
const loadError = ref('')
const scopeNote = ref('')

let ticket = 0
const totalPages = computed(() => Math.max(1, Math.ceil(total.value / PHOTO_PAGE_SIZE)))

function statusText(item: PhotoBackfillItem): string {
  return backfillStatusMeta(item).label
}

function statusClass(item: PhotoBackfillItem): string {
  return `is-${backfillStatusMeta(item).type}`
}

function missingText(item: PhotoBackfillItem): string {
  const missing = missingCountFor(item)
  return missing === null ? '—' : `${missing} 张`
}

async function loadList(): Promise<void> {
  const current = ++ticket
  loading.value = true
  loadError.value = ''
  try {
    const response = await listPhotoBackfill({
      domain: domain.value,
      keyword: keyword.value,
      status: status.value,
      page: page.value,
      pageSize: PHOTO_PAGE_SIZE,
    })
    if (current !== ticket) return
    items.value = response.items
    total.value = response.total
    scopeNote.value = response.scopeNote ?? ''
    if (response.page > 0) page.value = response.page
  } catch (error) {
    if (current !== ticket) return
    items.value = []
    total.value = 0
    scopeNote.value = ''
    loadError.value = photoActionError(error, '补传名单加载失败', '查询照片补全人员', 'ARCHIVE_VIEW')
  } finally {
    if (current === ticket) loading.value = false
  }
}

function search(): void {
  page.value = 1
  void loadList()
}

function reset(): void {
  keyword.value = ''
  domain.value = ''
  status.value = ''
  page.value = 1
  void loadList()
}

function handleFilterChange(): void {
  page.value = 1
  void loadList()
}

function goPage(next: number): void {
  if (next < 1 || next > totalPages.value || next === page.value) return
  page.value = next
  void loadList()
}

function selectPerson(item: PhotoBackfillItem): void {
  emit('select-person', toCapturePerson(item))
  visible.value = false
}

function addPerson(item: PhotoBackfillItem): void {
  emit('add-person', toCapturePerson(item))
  visible.value = false
}

watch(
  () => props.modelValue,
  (open) => {
    if (!open) return
    keyword.value = props.initialKeyword.trim()
    domain.value = normalizeDomain(props.initialDomain)
    status.value = props.initialStatus
    page.value = 1
    void loadList()
  },
)
</script>

<template>
  <el-drawer
    v-model="visible"
    direction="rtl"
    size="min(780px, 96vw)"
    append-to-body
    class="photo-backfill-drawer"
  >
    <template #header>
      <div class="drawer-head">
        <h2>照片补传名单</h2>
        <span class="drawer-head__sub">共 {{ total }} 人 · 点击人员即可在主页查看并补传</span>
      </div>
    </template>

    <div class="drawer-body">
      <form class="filter-bar" @submit.prevent="search">
        <el-input
          v-model="keyword"
          class="filter-keyword"
          clearable
          :prefix-icon="Search"
          placeholder="姓名 / 身份证号"
          @clear="search"
        />
        <el-select v-model="domain" class="filter-select" @change="handleFilterChange">
          <el-option
            v-for="option in PHOTO_DOMAIN_OPTIONS"
            :key="option.value || 'all'"
            :label="option.value ? option.label : '全部业务域'"
            :value="option.value"
          />
        </el-select>
        <el-select v-model="status" class="filter-select" @change="handleFilterChange">
          <el-option
            v-for="option in PHOTO_STATUS_OPTIONS"
            :key="option.value || 'all'"
            :label="option.label"
            :value="option.value"
          />
        </el-select>
        <el-button type="primary" :icon="Search" native-type="submit" :loading="loading">查询</el-button>
        <el-button text @click="reset">重置</el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadList">刷新</el-button>
      </form>

      <el-alert
        v-if="scopeNote && !loadError"
        type="info"
        :title="scopeNote"
        :closable="false"
        show-icon
        class="drawer-alert"
      />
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

      <div v-loading="loading && items.length > 0" class="list-area">
        <el-skeleton v-if="loading && items.length === 0" :rows="6" animated />
        <template v-else-if="items.length > 0">
          <article
            v-for="item in items"
            :key="item.idCard"
            class="person-row"
            role="button"
            tabindex="0"
            @click="selectPerson(item)"
            @keydown.enter.prevent="selectPerson(item)"
          >
            <div class="person-row__main">
              <div class="person-row__title">
                <strong>{{ item.personName || '未命名' }}</strong>
                <span class="mono person-row__id">{{ item.idCard }}</span>
                <span class="state-chip" :class="statusClass(item)">{{ statusText(item) }}</span>
              </div>
              <div class="person-row__meta">
                <span v-for="code in item.businessTypes" :key="code" class="domain-tag">
                  {{ domainLabel(code) }}
                </span>
                <span>已传 {{ item.uploadedCount }} 张 · 缺 {{ missingText(item) }}</span>
              </div>
              <div class="progress">
                <i :style="{ width: `${uploadPercent(item)}%` }" />
              </div>
            </div>
            <div class="person-row__actions" @click.stop>
              <el-button link type="primary" :icon="View" @click="selectPerson(item)">查看</el-button>
              <el-button link type="primary" :icon="Camera" @click="addPerson(item)">补传</el-button>
            </div>
          </article>
        </template>
        <el-empty v-else-if="!loading && !loadError" description="暂无需要补传的人员" :image-size="64" />
      </div>
    </div>

    <template #footer>
      <div class="drawer-footer">
        <span class="pager-note">第 {{ page }} / {{ totalPages }} 页 · 共 {{ total }} 人</span>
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

.filter-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.filter-keyword {
  flex: 1 1 180px;
}

.filter-select {
  width: 130px;
}

.drawer-alert {
  margin: 0;
}

.list-area {
  min-height: 200px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.person-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 10px 12px;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-2);
  cursor: pointer;
  transition: border-color var(--nc-transition);
}

.person-row:hover {
  border-color: var(--nc-seal);
}

.person-row__main {
  display: flex;
  flex-direction: column;
  gap: 5px;
  min-width: 0;
  flex: 1;
}

.person-row__title {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.person-row__title strong {
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-md);
}

.person-row__id {
  color: var(--nc-muted-2);
  font-size: var(--nc-text-xs);
}

.state-chip {
  padding: 1px 7px;
  border-radius: var(--nc-radius-xs);
  font-size: 10px;
  font-weight: 600;
}

.state-chip.is-success {
  background-color: var(--nc-pine-soft);
  color: var(--nc-pine-dark);
}

.state-chip.is-warning {
  background-color: var(--nc-amber-soft);
  color: var(--nc-amber-dark);
}

.state-chip.is-info {
  background-color: var(--nc-paper-3);
  color: var(--nc-muted-2);
}

.person-row__meta {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
}

.domain-tag {
  padding: 0 6px;
  border-radius: var(--nc-radius-xs);
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal-dark);
  font-size: 10px;
}

.progress {
  height: 3px;
  overflow: hidden;
  border-radius: 99px;
  background-color: var(--nc-paper-4);
}

.progress i {
  display: block;
  height: 100%;
  background-color: var(--nc-seal);
}

.person-row__actions {
  display: flex;
  flex: none;
  flex-direction: column;
  align-items: flex-end;
  gap: 2px;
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

.mono {
  font-family: var(--nc-font-mono);
}

@media (max-width: 640px) {
  .filter-select {
    flex: 1 1 120px;
    width: auto;
  }
}
</style>
