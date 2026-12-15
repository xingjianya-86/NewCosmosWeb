<script setup lang="ts">
import type { Component } from 'vue'

withDefaults(
  defineProps<{
    label: string
    value: string | number
    hint?: string
    tone?: 'ink' | 'seal' | 'pine' | 'amber'
    icon?: Component
    compact?: boolean
  }>(),
  {
    hint: '',
    tone: 'ink',
    compact: false,
  },
)
</script>

<template>
  <article class="nc-stat" :class="[`nc-stat--${tone}`, { 'is-compact': compact }]">
    <span v-if="icon" class="nc-stat__icon">
      <el-icon><component :is="icon" /></el-icon>
    </span>
    <span class="nc-stat__label">{{ label }}</span>
    <strong class="nc-stat__value" :title="String(value)">{{ value }}</strong>
    <span v-if="hint" class="nc-stat__hint">{{ hint }}</span>
  </article>
</template>

<style scoped>
.nc-stat {
  --stat-tone: var(--nc-ink-2);
  --stat-tone-soft: var(--nc-paper-3);

  display: flex;
  flex-direction: column;
  gap: 3px;
  min-width: 0;
  padding: 14px 16px 15px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-md);
  background-color: var(--nc-paper-2);
  box-shadow: var(--nc-shadow-xs);
}

.nc-stat--seal {
  --stat-tone: var(--nc-seal);
  --stat-tone-soft: var(--nc-seal-soft);
}

.nc-stat--pine {
  --stat-tone: var(--nc-pine);
  --stat-tone-soft: var(--nc-pine-soft);
}

.nc-stat--amber {
  --stat-tone: var(--nc-amber);
  --stat-tone-soft: var(--nc-amber-soft);
}

.nc-stat--ink {
  --stat-tone: var(--nc-ink-2);
  --stat-tone-soft: var(--nc-paper-3);
}

.nc-stat__icon {
  display: grid;
  flex: none;
  place-items: center;
  width: 34px;
  height: 34px;
  margin-bottom: 3px;
  border-radius: 10px;
  background-color: var(--stat-tone-soft);
  color: var(--stat-tone);
  font-size: 17px;
}

.nc-stat__label {
  font-family: var(--nc-font-sans);
  font-size: var(--nc-text-sm);
  font-weight: 600;
  letter-spacing: 0;
  color: var(--nc-text-muted);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.nc-stat__value {
  overflow: hidden;
  font-family: var(--nc-font-sans);
  font-size: 28px;
  font-weight: 700;
  line-height: 1.15;
  letter-spacing: 0;
  color: var(--nc-ink);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.nc-stat__hint {
  overflow: hidden;
  font-size: var(--nc-text-xs);
  color: var(--nc-muted);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.nc-stat.is-compact {
  justify-content: center;
}

.nc-stat.is-compact .nc-stat__value {
  font-family: var(--nc-font-sans);
  font-size: var(--nc-text-md);
  font-weight: 600;
  letter-spacing: 0.01em;
  color: var(--nc-ink);
}
@media (max-width: 767px) {
  .nc-stat {
    gap: 2px;
    padding: 12px 13px 13px;
  }

  .nc-stat__icon {
    width: 30px;
    height: 30px;
    font-size: 15px;
  }

  .nc-stat__value {
    font-size: 24px;
  }

  .nc-stat__label {
    font-size: 12px;
  }
}
</style>
