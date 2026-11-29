import 'vue-router'

declare module 'vue-router' {
  interface RouteMeta {
    title?: string
    /** 无需登录即可访问 */
    public?: boolean
    /** 业务类型（如 RemoteAssistance）：表单页据此切换异地协助模式。 */
    applicationType?: 'LowIncome' | 'RemoteAssistance'
  }
}
