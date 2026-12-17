<script setup lang="ts">
import { computed } from 'vue'
import { Download, Loading, Refresh, View } from '@element-plus/icons-vue'
import {
  closePrintPreview,
  downloadPreviewPdf,
  openPreviewInNewWindow,
  retryPrintPreview,
  usePrintPreview,
} from '@/composables/usePrintPreview'

const { state } = usePrintPreview()

const dialogVisible = computed({
  get: () => state.visible,
  set: (value: boolean) => {
    if (!value) closePrintPreview()
  },
})

const subtitle = computed(() => {
  const parts: string[] = []
  if (state.jobNo) parts.push(`任务号 ${state.jobNo}`)
  parts.push('预览文件由本机 Agent 生成并回传到当前设备浏览器')
  return parts.join(' · ')
})

const canShowPdf = computed(() => Boolean(state.pdfUrl))
</script>

<template>
  <el-dialog
    v-model="dialogVisible"
    :title="state.title"
    width="min(1080px, 96vw)"
    top="3vh"
    append-to-body
    destroy-on-close
    class="print-preview-dialog"
  >
    <div class="print-preview">
      <p class="print-preview__subtitle">{{ subtitle }}</p>

      <div
        v-if="state.waiting || (state.loading && !state.pdfUrl)"
        class="print-preview__state"
      >
        <el-icon class="is-loading" :size="26"><Loading /></el-icon>
        <p>{{ state.statusText || '正在加载预览…' }}</p>
      </div>

      <el-alert
        v-else-if="state.error"
        type="warning"
        :title="state.error"
        :closable="false"
        show-icon
      >
        <el-button link type="primary" :icon="Refresh" @click="retryPrintPreview()">
          重新加载
        </el-button>
      </el-alert>

      <iframe
        v-else-if="state.pdfUrl"
        :src="state.pdfUrl"
        class="print-preview__frame"
        title="PDF 预览"
      />

      <el-empty v-else description="暂无预览内容" :image-size="72" />
    </div>

    <template #footer>
      <div class="print-preview__footer">
        <span class="print-preview__hint">
          若浏览器无法内嵌显示 PDF，可新窗口打开或下载查看。
        </span>
        <div class="print-preview__actions">
          <el-button
            :disabled="!canShowPdf"
            :icon="View"
            @click="openPreviewInNewWindow()"
          >
            新窗口打开
          </el-button>
          <el-button
            :disabled="!canShowPdf"
            :icon="Download"
            @click="downloadPreviewPdf()"
          >
            下载 PDF
          </el-button>
          <el-button type="primary" @click="closePrintPreview()">关闭</el-button>
        </div>
      </div>
    </template>
  </el-dialog>
</template>

<style scoped>
.print-preview {
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-width: 0;
}

.print-preview__subtitle {
  margin: 0;
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
  line-height: 1.6;
}

.print-preview__state {
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 10px;
  min-height: 260px;
  padding: 24px;
  border: 1px dashed var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-3);
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
}

.print-preview__state p {
  margin: 0;
}

.print-preview__frame {
  width: 100%;
  height: min(76vh, 900px);
  min-height: 360px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-sm);
  background-color: #fff;
}

.print-preview__footer {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
}

.print-preview__hint {
  color: var(--nc-muted);
  font-size: var(--nc-text-xs);
  line-height: 1.5;
}

.print-preview__actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-left: auto;
}

@media (max-width: 640px) {
  .print-preview__frame {
    height: 68vh;
    min-height: 300px;
  }

  .print-preview__actions {
    width: 100%;
    justify-content: flex-end;
  }
}
</style>
