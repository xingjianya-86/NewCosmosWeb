import { nextTick, ref } from 'vue'
import { previewElderlyRecoverAmount } from '@/api/elderly'
import { getErrorMessage } from '@/api/http'
import { monthTextOfDate } from './display'

export interface ElderlyRecoverAmountFormState {
  isRecover: boolean
  recoverStartMonth: string
  recoverEndMonth: string
  recoverAmount: number
}

export interface ElderlyRecoverAmountContext {
  idCard: string
  identityEffectiveMonth?: string
  /** 仅停发原因为去世时传死亡日期（yyyy-MM-dd），其余传空串。 */
  deathDate?: string
}

/**
 * 高龄多发追缴金额自动试算：
 * - 起止月变化/勾选追缴时调用服务端按年龄档逐月分段试算；
 * - 自动填充金额，经办手工改过后保留手改值；重新修改起止月则重置手改并重算；
 * - 去世人员死亡当月不计算。
 */
export function useElderlyRecoverAmount(
  form: ElderlyRecoverAmountFormState,
  getContext: () => ElderlyRecoverAmountContext,
) {
  const loading = ref(false)
  const hint = ref('')
  const error = ref('')
  let ticket = 0
  let manualOverride = false
  let applyingAuto = false

  function markManual(): void {
    if (applyingAuto) return
    manualOverride = true
  }

  function resetManual(): void {
    manualOverride = false
  }

  function cancel(): void {
    ticket++
    loading.value = false
  }

  async function setAutoAmount(value: number): Promise<void> {
    if (manualOverride) return
    applyingAuto = true
    form.recoverAmount = Math.round(value * 100) / 100
    await nextTick()
    applyingAuto = false
  }

  async function recalculate(resetOverride = true): Promise<void> {
    const currentTicket = ++ticket
    if (resetOverride) manualOverride = false
    error.value = ''

    if (!form.isRecover || !form.recoverStartMonth || !form.recoverEndMonth) {
      hint.value = ''
      loading.value = false
      return
    }

    const context = getContext()
    if (!context.idCard) {
      hint.value = ''
      loading.value = false
      return
    }

    const deathMonth = context.deathDate ? monthTextOfDate(context.deathDate) : ''
    if (deathMonth && form.recoverEndMonth <= deathMonth) {
      hint.value = '死亡当月不计算，暂无多发月份'
      loading.value = false
      await setAutoAmount(0)
      return
    }

    if (form.recoverStartMonth > form.recoverEndMonth) {
      hint.value = '追缴止算月不能早于起算月'
      loading.value = false
      return
    }

    loading.value = true
    try {
      const result = await previewElderlyRecoverAmount({
        idCard: context.idCard,
        startMonth: form.recoverStartMonth,
        endMonth: form.recoverEndMonth,
        deathDate: context.deathDate || undefined,
        identityEffectiveMonth: context.identityEffectiveMonth || undefined,
      })
      if (currentTicket !== ticket) return

      if (result.startMonth && result.startMonth !== form.recoverStartMonth) {
        form.recoverStartMonth = result.startMonth
      }

      if (!result.startMonth || !result.endMonth || Number(result.totalMonths) <= 0) {
        hint.value = '死亡当月不计算，暂无多发月份'
        await setAutoAmount(0)
        return
      }

      await setAutoAmount(Number(result.totalAmount) || 0)
      hint.value = `自动计算：${result.startMonth} 至 ${result.endMonth}，共 ${result.totalMonths} 个月（按年龄档分段），可手工修改`
    } catch (err) {
      if (currentTicket !== ticket) return
      hint.value = ''
      error.value = getErrorMessage(err, '自动计算失败，请手工填写追缴金额')
    } finally {
      if (currentTicket === ticket) loading.value = false
    }
  }

  return { loading, hint, error, markManual, resetManual, recalculate, cancel }
}
