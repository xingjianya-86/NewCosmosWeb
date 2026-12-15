<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import type { Component } from 'vue'
import { useRouter } from 'vue-router'
import {
  ArrowLeft,
  ArrowRight,
  Calendar,
  Clock,
  DataBoard,
  DocumentAdd,
  Notebook,
  Plus,
  Reading,
  Refresh,
  Search,
  Star,
  SwitchButton,
  UserFilled,
  Connection,
} from '@element-plus/icons-vue'
import { getErrorMessage } from '@/api/http'
import { getSocialAssistanceSummary } from '@/api/socialAssistance'
import NcPageHeader from '@/components/NcPageHeader.vue'
import NcStat from '@/components/NcStat.vue'
import type { SocialAssistanceModuleSummary } from '@/types/socialAssistance'

interface StatCapsule {
  label: string
  value: number | null
  tone: 'ink' | 'seal' | 'pine' | 'amber'
  icon: Component
}

interface FeatureCard {
  title: string
  description: string
  icon: Component
  to: string
}

const router = useRouter()

const summary = ref<SocialAssistanceModuleSummary | null>(null)
const loading = ref(false)
const loadError = ref('')
let loadTicket = 0

const stats = computed<StatCapsule[]>(() => [
  { label: '在享保障对象（户）', value: summary.value?.activeCount ?? null, tone: 'seal', icon: UserFilled },
  { label: '本月新增（户）', value: summary.value?.monthlyNewAdditions ?? null, tone: 'pine', icon: Plus },
  { label: '本月退出（户）', value: summary.value?.monthlyExits ?? null, tone: 'amber', icon: SwitchButton },
  { label: '渐退期临期（户）', value: summary.value?.gracePeriodExpiring ?? null, tone: 'amber', icon: Clock },
])

/* 文案与旧版 Pages/SocialAssistance/SocialAssistanceHomePage.xaml 一致。 */
const featureCards: FeatureCard[] = [
  {
    title: '业务申请',
    description: '五步工作流录入救助申请',
    icon: DocumentAdd,
    to: '/applications',
  },
  {
    title: '保障对象动态管理',
    description: '户主变更、成员增减、死亡减员',
    icon: UserFilled,
    to: '/social-assistance/change-management',
  },
  {
    title: '临时救助',
    description: '急难型与支出型临时救助办理',
    icon: Star,
    to: '/social-assistance/temp-relief',
  },
  {
    title: '救助月报表',
    description: '按月生成、导出救助统计报表',
    icon: DataBoard,
    to: '/social-assistance/monthly-report',
  },
  {
    title: '渐退期管理',
    description: '进行中与已到期统一管理',
    icon: Calendar,
    to: '/social-assistance/grace-period',
  },
  {
    title: '大学生管理',
    description: '18-23周岁家庭成员大学生档案关联与毕业管理',
    icon: Reading,
    to: '/social-assistance/college-students',
  },
  {
    title: '近亲属备案',
    description: '工作人员近亲属享受救助备案名册维护',
    icon: Notebook,
    to: '/social-assistance/near-relatives',
  },
  {
    title: '快速核验·模拟测算',
    description: '身份证一键核验土地/补贴/保障身份，收入与标准试算',
    icon: Search,
    to: '/social-assistance/quick-verify',
  },
  {
    title: '异地协助',
    description: '入户调查与邻里走访，本地留存不纳入月报',
    icon: Connection,
    to: '/social-assistance/remote-assistance',
  },
]

function statText(value: number | null): string {
  if (value === null) return '—'
  return value.toLocaleString('zh-CN')
}

async function load(): Promise<void> {
  const ticket = ++loadTicket
  loading.value = true
  loadError.value = ''

  try {
    const response = await getSocialAssistanceSummary()
    if (ticket !== loadTicket) return
    summary.value = response
    if (
      response.activeCount === null &&
      response.monthlyNewAdditions === null &&
      response.monthlyExits === null &&
      response.gracePeriodExpiring === null
    ) {
      loadError.value = '数据加载失败'
    }
  } catch (error) {
    if (ticket !== loadTicket) return
    summary.value = null
    loadError.value = getErrorMessage(error, '模块统计加载失败')
  } finally {
    if (ticket === loadTicket) loading.value = false
  }
}

function openCard(card: FeatureCard): void {
  void router.push(card.to)
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="nc-page social-home">
    <NcPageHeader
      title="低收入人口救助帮扶"
      description="低收入人口认定审核确认 · 保障对象动态管理 · 临时救助"
    >
      <template #actions>
        <el-button :icon="ArrowLeft" @click="router.push('/')">返回工作台</el-button>
        <el-button :icon="Refresh" :loading="loading" @click="load">刷新数据</el-button>
      </template>
    </NcPageHeader>

    <div class="module-stats">
      <NcStat
        v-for="item in stats"
        :key="item.label"
        :label="item.label"
        :value="statText(item.value)"
        :tone="item.tone"
        :icon="item.icon"
      />
    </div>

    <el-alert
      v-if="loadError"
      class="load-error"
      type="error"
      :title="`数据加载失败：${loadError}`"
      :closable="false"
      show-icon
    >
      <el-button link type="primary" @click="load">重试</el-button>
    </el-alert>

    <section class="feature-section" aria-label="业务办理">
      <h2 class="section-title">业务办理</h2>

      <div class="feature-grid">
        <article
          v-for="card in featureCards"
          :key="card.title"
          class="feature-card"
          role="button"
          tabindex="0"
          @click="openCard(card)"
          @keydown.enter="openCard(card)"
        >
          <header class="feature-head">
            <span class="feature-icon">
              <el-icon :size="22"><component :is="card.icon" /></el-icon>
            </span>
            <span class="feature-heading">
              <strong class="feature-title">{{ card.title }}</strong>
              <small class="feature-desc">{{ card.description }}</small>
            </span>
          </header>
          <span class="feature-foot">
            进入办理
            <el-icon :size="14"><ArrowRight /></el-icon>
          </span>
        </article>
      </div>
    </section>
  </div>
</template>

<style scoped>
.social-home {
  display: flex;
  flex-direction: column;
  gap: 18px;
}

.module-stats {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 16px;
}

.load-error {
  margin: 0;
}

.section-title {
  display: flex;
  align-items: center;
  gap: 10px;
  margin: 4px 0 12px;
  color: var(--nc-ink);
  font-family: var(--nc-font-sans);
  font-size: 18px;
  font-weight: 700;
  line-height: 1.4;
  letter-spacing: 0;
}

.seal-dash {
  flex: none;
  width: 14px;
  height: 2px;
  background-color: var(--nc-seal);
}

.feature-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 14px;
}

.feature-card {
  display: flex;
  flex-direction: row;
  align-items: center;
  gap: 14px;
  min-width: 0;
  padding: 18px 20px;
  border: 1px solid var(--nc-line);
  border-radius: var(--nc-radius-md);
  background-color: var(--nc-paper-2);
  box-shadow: var(--nc-shadow-xs);
  cursor: pointer;
  transition:
    border-color var(--nc-transition),
    box-shadow var(--nc-transition),
    transform var(--nc-transition);
}

.feature-card:hover {
  border-color: var(--nc-line-strong);
  box-shadow: var(--nc-shadow);
  transform: translateY(-1px);
}

.feature-card:focus-visible {
  outline: 2px solid var(--nc-seal);
  outline-offset: 1px;
}

.feature-head {
  display: flex;
  align-items: center;
  gap: 12px;
  min-width: 0;
}

.feature-icon {
  display: grid;
  flex: none;
  place-items: center;
  width: 42px;
  height: 42px;
  border-radius: 12px;
  background-color: var(--nc-seal-soft);
  color: var(--nc-seal);
}

.feature-heading {
  display: flex;
  flex-direction: column;
  gap: 3px;
  min-width: 0;
}

.feature-title {
  color: var(--nc-ink);
  font-family: var(--nc-font-sans);
  font-size: 16px;
  font-weight: 700;
  line-height: 1.4;
  letter-spacing: 0;
}

.feature-desc {
  color: var(--nc-muted-2);
  font-size: 13px;
  line-height: 1.55;
}

.feature-foot {
  display: flex;
  flex: none;
  align-items: center;
  gap: 5px;
  margin-left: auto;
  color: var(--nc-seal);
  font-size: 13px;
  font-weight: 600;
  white-space: nowrap;
}

@media (max-width: 1023px) {
  .module-stats {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (max-width: 767px) {
  .social-home {
    gap: 14px;
  }

  .feature-grid {
    grid-template-columns: 1fr;
  }

  .feature-card {
    padding: 15px 16px;
  }

  .module-stats {
    gap: 8px;
  }
}

@media (max-width: 340px) {
  .module-stats {
    grid-template-columns: 1fr;
  }
}
</style>
