<script setup lang="ts">
import { computed } from 'vue'
import type { PhotoRecord } from '@/types/photos'
import { usePhotoContent } from './usePhotoContent'
import {
  displayPhotoName,
  formatDateTimeText,
  formatFileSize,
} from './photoMeta'

const props = withDefaults(
  defineProps<{
    photo: PhotoRecord | null
    index?: number
    total?: number
    hasPrev?: boolean
    hasNext?: boolean
  }>(),
  {
    index: 0,
    total: 0,
    hasPrev: false,
    hasNext: false,
  },
)

const emit = defineEmits<{
  (event: 'print'): void
  (event: 'export'): void
  (event: 'delete'): void
  (event: 'open-full'): void
  (event: 'prev'): void
  (event: 'next'): void
}>()

const { src, loading, error, reload } = usePhotoContent(
  () => (props.photo ? props.photo.id : null),
)

const title = computed(() => (props.photo ? displayPhotoName(props.photo) : ''))

function onImageClick(): void {
  if (props.photo) emit('open-full')
}
</script>

<template>
  <section class="preview-pane">
    <header class="preview-head">
      <div class="preview-head__title">
        <h2>预览</h2>
        <span v-if="photo" class="preview-head__index">
          {{ index + 1 }} / {{ total }}
        </span>
      </div>
      <div v-if="photo && total > 1" class="preview-head__nav">
        <el-button size="small" :disabled="!hasPrev" @click="emit('prev')">上一张</el-button>
        <el-button size="small" :disabled="!hasNext" @click="emit('next')">下一张</el-button>
      </div>
    </header>

    <div v-if="photo" class="preview-body">
      <div class="preview-frame">
        <el-skeleton v-if="loading && !src" :rows="5" animated class="preview-skeleton" />
        <img
          v-else-if="src"
          :src="src"
          :alt="title"
          class="preview-image"
          title="点击查看大图"
          @click="onImageClick"
        />
        <div v-else class="preview-fail">
          <p>{{ error || '照片不可用（可能已被删除）' }}</p>
          <el-button size="small" @click="reload">重新加载</el-button>
        </div>
      </div>

      <div class="preview-info">
        <div class="preview-info__title">
          <strong :title="title">{{ title }}</strong>
          <span class="chip">{{ photo.categoryLabel || photo.category || '未分类' }}</span>
        </div>
        <dl class="preview-meta">
          <div>
            <dt>身份证</dt>
            <dd class="mono">{{ photo.applicantIdCard || '—' }}</dd>
          </div>
          <div>
            <dt>文件大小</dt>
            <dd>{{ formatFileSize(photo.fileSize) }}</dd>
          </div>
          <div>
            <dt>采集时间</dt>
            <dd>{{ formatDateTimeText(photo.createdAt) }}</dd>
          </div>
          <div>
            <dt>照片编号</dt>
            <dd class="mono">#{{ photo.id }}</dd>
          </div>
        </dl>
      </div>

      <div class="preview-actions">
        <el-button type="primary" plain size="small" @click="emit('print')">打印这张</el-button>
        <el-button size="small" @click="emit('export')">导出</el-button>
        <el-button size="small" @click="emit('open-full')">大图</el-button>
        <el-button size="small" type="danger" plain @click="emit('delete')">删除</el-button>
      </div>
    </div>

    <div v-else class="preview-empty">
      <p>选择左侧照片查看预览</p>
    </div>
  </section>
</template>

<style scoped>
.preview-pane {
  display: flex;
  flex-direction: column;
  min-height: 100%;
  padding: 14px 16px 16px;
}

.preview-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding-bottom: 10px;
  border-bottom: 1px solid var(--nc-line-faint);
}

.preview-head__title {
  display: flex;
  align-items: baseline;
  gap: 8px;
}

.preview-head__title h2 {
  margin: 0;
  color: var(--nc-ink);
  font-family: var(--nc-font-sans);
  font-size: var(--nc-text-lg);
  font-weight: 700;
}

.preview-head__index {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: var(--nc-text-xs);
}

.preview-head__nav {
  display: flex;
  gap: 6px;
}

.preview-head__nav :deep(.el-button + .el-button) {
  margin-left: 0;
}

.preview-body {
  display: flex;
  flex-direction: column;
  gap: 12px;
  padding-top: 12px;
}

.preview-frame {
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: 260px;
  max-height: 52vh;
  overflow: hidden;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-3);
}

.preview-skeleton {
  width: 100%;
  padding: 16px;
}

.preview-image {
  display: block;
  max-width: 100%;
  max-height: 52vh;
  object-fit: contain;
  cursor: zoom-in;
}

.preview-fail {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 10px;
  padding: 24px 16px;
  color: var(--nc-muted);
  font-size: var(--nc-text-sm);
  text-align: center;
}

.preview-fail p {
  margin: 0;
}

.preview-info {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 10px 12px;
  border: 1px solid var(--nc-line-faint);
  border-radius: var(--nc-radius-sm);
  background-color: var(--nc-paper-3);
}

.preview-info__title {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  min-width: 0;
}

.preview-info__title strong {
  overflow: hidden;
  color: var(--nc-ink);
  font-family: var(--nc-font-serif);
  font-size: var(--nc-text-md);
  text-overflow: ellipsis;
  white-space: nowrap;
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

.preview-meta {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px 14px;
  margin: 0;
}

.preview-meta div {
  min-width: 0;
}

.preview-meta dt {
  color: var(--nc-muted);
  font-family: var(--nc-font-mono);
  font-size: 10px;
  letter-spacing: 0.06em;
}

.preview-meta dd {
  margin: 2px 0 0;
  overflow: hidden;
  color: var(--nc-ink-2);
  font-size: var(--nc-text-sm);
  font-weight: 600;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.preview-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.preview-actions :deep(.el-button + .el-button) {
  margin-left: 0;
}

.preview-empty {
  display: flex;
  flex: 1;
  align-items: center;
  justify-content: center;
  min-height: 320px;
  color: var(--nc-muted);
  font-size: var(--nc-text-sm);
}

.mono {
  font-family: var(--nc-font-mono);
}
</style>
