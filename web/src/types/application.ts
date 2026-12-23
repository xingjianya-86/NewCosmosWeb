/** 社会救助申请：字段与 docs/API_CONTRACT_APPLICATIONS.md 保持一致。 */

export type ApplicationStatus =
  | 'Draft'
  | 'Submitted'
  | 'Approved'
  | 'Completed'
  | 'Stopped'
  | 'RemoteAssistanceDraft'
  | 'RemoteAssistanceCompleted'

export interface ApplicationListItem {
  id: number
  applicationNo: string
  applicantName: string
  applicantIdCardMasked: string
  applicantPhone: string
  status: ApplicationStatus
  statusText: string
  currentStep: number
  familySize: number
  classificationResult: string
  totalAnnualIncome: number
  perCapitaAnnualIncome: number
  town: string
  village: string
  address: string
  createdAt: string
  updatedAt: string
  /** 异地协助标记（HukouMovedOut=户籍迁出） */
  remoteMarker?: string | null
  /** 异地协助标记显示名 */
  remoteMarkerText?: string | null
}

export interface ApplicationListResponse {
  items: ApplicationListItem[]
  pageIndex: number
  pageSize: number
  totalCount: number
  totalPages: number
}

export interface ApplicationMember {
  id: number
  name: string
  idCard: string
  relation: string
  gender: string
  birthDate: string
  age: number
  healthStatus: string
  employmentStatus: string
  monthlyIncome: number
}

export interface ApplicationDetail {
  id: number
  applicationNo: string
  status: ApplicationStatus
  statusText: string
  currentStep: number
  applicantName: string
  applicantIdCard: string
  applicantPhone: string
  hukouType: string
  gender: string
  ethnicity: string
  hukouAddress: string
  townId: number
  villageId: number
  town: string
  village: string
  address: string
  familySize: number
  classificationResult: string
  totalAnnualIncome: number
  perCapitaAnnualIncome: number
  totalFamilyIncome: number
  perCapitaIncome: number
  householdMonthlyGuaranteeAmount: number
  applicationReason: string
  applicationReasonDetail: string
  submitAt: string | null
  createdAt: string
  updatedAt: string
  /** 实际停保日期（原业务日期，补报时不改）。 */
  stopDate?: string | null
  stopReason?: string
  /** 月报补报归属日期（仅调整月报归集周期；null = 按实际业务日期）。 */
  reportDate?: string | null
  /** 户主实际死亡日期（不变，用于补报对照展示）。 */
  deathDate?: string | null
  members: ApplicationMember[]
}
