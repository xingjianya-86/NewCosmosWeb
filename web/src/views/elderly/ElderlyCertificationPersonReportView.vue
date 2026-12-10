<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { ArrowLeft, Download, Refresh, Search } from '@element-plus/icons-vue'
import { getErrorMessage } from '@/api/http'
import {
  downloadCertificationPersonReport,
  downloadCertificationPersonReportsZip,
  listCertificationCampaigns,
  listCertificationTasks,
} from '@/api/elderlyCertification'
import NcCard from '@/components/NcCard.vue'
import NcPageHeader from '@/components/NcPageHeader.vue'
import type { CertificationCampaign, CertificationTaskListItem } from '@/types/elderlyCertification'
import { campaignOptionLabel, certStatusTone } from './certificationDisplay'
import ElderlyChip from './ElderlyChip.vue'

const route = useRoute()
const router = useRouter()

const campaigns = ref<CertificationCampaign[]>([])
const selectedCampaignId = ref<number | null>(null)
const keyword = ref('')
const items = ref<CertificationTaskListItem[]>([])
const total = ref(0)
const page = ref(1)
const pageSize = 50
const loading = ref(false)
const exporting = ref(false)
const error = ref('')

const selectedCampaign = computed(
  () => campaigns.value.find((item) => item.id === selectedCampaignId.value) ?? null,
)

const totalPages = computed(() => Math.max(1, Math.ceil(total.value / pageSize)))

async function loadCampaigns(): Promise<void> {
  try {
    const list = await listCertificationCampaigns()
    campaigns.value = list
    const requested = Number(route.query.campaignId)
    selectedCampaignId.value =
      Number.isFinite(requested) && list.some((item) => item.id === requested)
        ? requested
        : list[0]?.id ?? null
    await loadTasks()
  } catch (ex) {
    error.value = getErrorMessage(ex, '认证批次加载失败')
  }
}

async function loadTasks(): Promise<void> {
  if (selectedCampaignId.value === null) return
  loading.value = true
  error.value = ''
  try {
    const data = await listCertificationTasks(selectedCampaignId.value, {
      page: page.value,
      pageSize,
      keyword: keyword.value.trim() || undefined,
    })
    items.value = data.items
    total.value = data.totalCount
  } catch (ex) {
    items.value = []
    total.value = 0
    error.value = getErrorMessage(ex, '认证人员加载失败')
  } finally {
    loading.value = false
  }
}

function saveBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob)
  const anchor = document.createElement('a')
  anchor.href = url
  anchor.download = fileName
  document.body.appendChild(anchor)
  anchor.click()
  anchor.remove()
  window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
}

async function downloadOne(row: CertificationTaskListItem | Record<string, unknown>): Promise<void> {
  const item = row as CertificationTaskListItem
  try {
    const blob = await downloadCertificationPersonReport(item.id)
    saveBlob(blob, `${item.name || '未命名'}_认证报告单.pdf`)
  } catch (ex) {
    ElMessage.error(getErrorMessage(ex, '报告单生成失败'))
  }
}

async function previewOne(row: CertificationTaskListItem | Record<string, unknown>): Promise<void> {
  const item = row as CertificationTaskListItem
  try {
    const blob = await downloadCertificationPersonReport(item.id)
    const url = URL.createObjectURL(new Blob([blob], { type: 'application/pdf' }))
    window.open(url, '_blank')
    window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
  } catch (ex) {
    ElMessage.error(getErrorMessage(ex, '报告单预览失败'))
  }
}

async function exportAll(): Promise<void> {
  if (selectedCampaignId.value === null) return
  exporting.value = true
  try {
    const blob = await downloadCertificationPersonReportsZip(selectedCampaignId.value)
    saveBlob(blob, `${selectedCampaign.value?.campaignNo ?? '认证'}_认证报告单.zip`)
    ElMessage.success('报告单已打包下载')
  } catch (ex) {
    ElMessage.error(getErrorMessage(ex, '全量导出失败'))
  } finally {
    exporting.value = false
  }
}

function changeCampaign(): void {
  page.value = 1
  void loadTasks()
}

function search(): void {
  page.value = 1
  void loadTasks()
}

function goBack(): void {
  void router.push({
    path: '/elderly/certifications',
    query: selectedCampaignId.value === null ? {} : { campaignId: String(selectedCampaignId.value) },
  })
}

onMounted(() => {
  void loadCampaigns()
})
</script>

<template>
  <div class="nc-page certification-person-report-page">
    <NcPageHeader
      title="认证报告单"
      description="每人一份 PDF（含手持身份证照片）· 支持单人下载/预览与全量打包"
      kicker="高龄津贴 · 年度认证"
    >
      <template #actions>
        <el-button :icon="ArrowLeft" @click="goBack">返回认证名单</el-button>
        <el-button
          type="primary"
          :icon="Download"
          :loading="exporting"
          @click="exportAll"
        >
          全量导出（花名册 + 报告单）
        </el-button>
      </template>
    </NcPageHeader>

    <NcCard>
      <div class="toolbar">
        <el-select
          v-model="selectedCampaignId"
          class="campaign-select"
          placeholder="选择认证批次"
          @change="changeCampaign"
        >
          <el-option
            v-for="item in campaigns"
            :key="item.id"
            :value="item.id"
            :label="campaignOptionLabel(item.displayName || item.name, item.year, item.round)"
          />
        </el-select>
        <el-input
          v-model="keyword"
          class="keyword-input"
          placeholder="姓名 / 身份证"
          clearable
          @keyup.enter="search"
        />
        <el-button :icon="Search" @click="search">查询</el-button>
        <el-button :icon="Refresh" :loading="loading" @click="loadTasks">刷新</el-button>
      </div>
    </NcCard>

    <el-alert v-if="error" type="error" :title="error" :closable="false" show-icon />

    <NcCard :title="`报告单列表（${total} 人）`" subtitle="照片缺失时报告单会显示“无照片”，建议先补认证">
      <el-table v-loading="loading" :data="items" row-key="id">
        <el-table-column prop="idCard" label="身份证号" width="185" />
        <el-table-column prop="name" label="姓名" width="110" />
        <el-table-column prop="hukouVillage" label="村居" min-width="120" />
        <el-table-column label="认证结果" width="110">
          <template #default="{ row }">
            <ElderlyChip :text="row.certStatusText" :tone="certStatusTone(row.certStatus)" />
          </template>
        </el-table-column>
        <el-table-column label="凭证" width="100">
          <template #default="{ row }">
            <ElderlyChip :text="row.evidenceStatusText" :tone="row.evidenceCount > 0 ? 'pine' : 'seal'" />
          </template>
        </el-table-column>
        <el-table-column prop="verifiedAt" label="认证日期" width="120" />
        <el-table-column label="报告单" width="170" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" @click="previewOne(row)">预览</el-button>
            <el-button link type="primary" @click="downloadOne(row)">下载</el-button>
          </template>
        </el-table-column>
      </el-table>

      <div class="pager">
        <el-button :disabled="page <= 1" @click="page--; loadTasks()">上一页</el-button>
        <span class="muted">第 {{ page }} / {{ totalPages }} 页</span>
        <el-button :disabled="page >= totalPages" @click="page++; loadTasks()">下一页</el-button>
      </div>
    </NcCard>
  </div>
</template>

<style scoped>
.certification-person-report-page {
  display: flex;
  flex-direction: column;
  gap: 15px;
}

.toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
  align-items: center;
}

.campaign-select {
  width: 320px;
}

.keyword-input {
  width: 220px;
}

.pager {
  display: flex;
  justify-content: flex-end;
  align-items: center;
  gap: 10px;
  margin-top: 12px;
}

.muted {
  color: var(--el-text-color-secondary);
}

@media (max-width: 760px) {
  .campaign-select,
  .keyword-input {
    width: 100%;
  }
}
</style>
