/** 低收入人口认定表单共享模型；前端五个步骤组件共用同一份 reactive form。 */

export interface ApplicationFormBasic {
  hukouType: string
  applicantName: string
  applicantIdCard: string
  gender: string
  ethnicity: string
  phone: string
  hukouProvince: string
  hukouCity: string
  hukouDistrict: string
  hukouTown: string
  hukouVillage: string
  hukouDetailAddress: string
  province: string
  city: string
  district: string
  town: string
  village: string
  address: string
  bankName: string
  bankAccount: string
  disabilityCardNo: string
  applicationReason: string
  applicationReasonDetail: string
  remark: string
  educationLevel: string
  maritalStatus: string
  politicalStatus: string
  healthStatus: string
  diseaseName: string
  disabilityType: string
  disabilityLevel: string
  medicalSelfPaid12m: number | null
}

export interface ApplicationFormMember {
  id: number
  name: string
  idCard: string
  relation: string
  gender: string
  birthDate: string
  age: number | null
  ethnicity: string
  phone: string
  hukouType: string
  healthStatus: string
  employmentStatus: string
  workUnit: string
  mainIncomeSource: string
  annualIncome: number | null
  monthlyIncomeCapacity: number | null
  isHouseholdHead: boolean
  isApplicant: boolean
  memberCategory: string
  hasDisability: boolean
  disabilityType: string
  disabilityLevel: string
  diseaseName: string
  isSevereDisease: boolean
  isLaborExempt: boolean
  educationLevel: string
  maritalStatus: string
  politicalStatus: string
  hukouAddress: string
  homeAddress: string
  diseaseCategory: string
  medicalSelfPaid12m: number | null
  disabilityCertificateNo: string
  personType: string
  isSingleRescue: boolean
  selfCareAbility: string
}

export interface ApplicationFormSupporter {
  id: number
  name: string
  idCard: string
  relation: string
  gender: string
  age: number | null
  annualSupportFee: number | null
  monthlySupportFee: number | null
  isSupportAbility: boolean
}

export interface ApplicationFormEconomy {
  workIncome: number | null
  businessIncome: number | null
  propertyIncome: number | null
  transferIncome: number | null
  otherIncome: number | null
  alimonyIncome: number | null
  landIncome: number | null
  subsidyTotal: number | null
  rigidExpenditure: number | null
  familyLandArea: number | null
  selfFarmedLandArea: number | null
  subleasedLandArea: number | null
  contractedLandArea: number | null
  totalAnnualIncome: number
  totalFamilyIncome: number
  perCapitaAnnualIncome: number
  perCapitaIncome: number
}

export interface ApplicationFormSurvey {
  surveyDate: string
  surveyorName: string
  surveyorOrganization: string
  respondentName: string
  respondentRelation: string
  applicationReason: string
  applicationReasonDetail: string
  surveyConclusion: string
  surveyNotes: string
}

export interface ApplicationFormClassification {
  classificationResult: string
  classificationText: string
  isEligible: boolean
  ineligibleReason: string
  determinationBasis: string
  householdMonthlyGuaranteeAmount: number | null
  classifiedSubsidyAmount: number | null
  caregiverSubsidyAmount: number | null
  totalGuaranteeAmount: number | null
  isInGracePeriod: boolean
  gracePeriodMonths: number | null
  gracePeriodEndDate: string
}

export interface ApplicationFormEconomicDetails {
  laborIncomes: Record<string, unknown>[]
  businessIncomes: Record<string, unknown>[]
  propertyIncomes: Record<string, unknown>[]
  transferIncomes: Record<string, unknown>[]
  otherIncomes: Record<string, unknown>[]
  subsidies: Record<string, unknown>[]
  breedingIncomes: Record<string, unknown>[]
  rigidExpenditures: Record<string, unknown>[]
  familyProperties: Record<string, unknown>[]
  vehicles: Record<string, unknown>[]
  machineries: Record<string, unknown>[]
  financialAssets: Record<string, unknown>[]
  landRegistrations: Record<string, unknown>[]
  landConfirmationGroups: Record<string, unknown>[]
}

export interface ApplicationFormCaregiver {
  id: number
  caredMemberId: number
  name: string
  idCard: string
  phone: string
  relationship: string
  gender: string
  age: number | null
  ethnicity: string
  maritalStatus: string
  hukouType: string
  educationLevel: string
  politicalStatus: string
  healthStatus: string
  employmentStatus: string
  mainIncomeSource: string
  workUnit: string
  position: string
  address: string
  bankName: string
  bankAccount: string
}

export interface ApplicationFormVisit {
  id: number
  applicationId: number
  applicantIdCard: string
  visitAt: string
  visitBy: string
  visitResult: string
  visitRemark: string
}

export interface ApplicationFormModel {
  id: number
  applicationNo: string
  status: string
  statusText: string
  currentStep: number
  /** 业务类型：LowIncome=低收入认定（默认）/ RemoteAssistance=异地协助 */
  applicationType?: string
  /** 异地协助标记（HukouMovedOut=户籍迁出，仅异地协助使用） */
  remoteMarker?: string | null
  /** 异地协助标记显示名 */
  remoteMarkerText?: string | null
  /**
   * 数据补全模式（导入建档且 data_completed_at 为空）：分类与保障金是建档时带过来的
   * 历史在享值，**不因经济数据变动而重算** → 前端禁用 Step5 分类认定并给出提示。
   */
  completionRequired?: boolean
  /**
   * 计赡养费人口（年赡养费乘数：月赡养费 × 月数 × 本值；独立于申请表家庭人口）。
   * 0 = 未单独核定（展示/计算回退申请表家庭人口）；修改后为人工核定的正整数，不随成员增减自动改写。
   */
  alimonyFamilySize: number
  basic: ApplicationFormBasic
  members: ApplicationFormMember[]
  supporters: ApplicationFormSupporter[]
  caregivers: ApplicationFormCaregiver[]
  economy: ApplicationFormEconomy
  economicDetails: ApplicationFormEconomicDetails
  survey: ApplicationFormSurvey
  visitRecords: ApplicationFormVisit[]
  classification: ApplicationFormClassification
  /** 服务端返回的旧档版本（GET /form）：变更入口提交时回传做乐观并发校验。 */
  updatedAt?: string | null
}

export function createEmptyForm(): ApplicationFormModel {
  return {
    id: 0,
    applicationNo: '',
    status: 'Draft',
    statusText: '草稿',
    currentStep: 1,
    applicationType: 'LowIncome',
    completionRequired: false,
    alimonyFamilySize: 0,
    basic: {
      hukouType: 'Rural',
      applicantName: '',
      applicantIdCard: '',
      gender: '',
      ethnicity: 'Han',
      phone: '',
      hukouProvince: '黑龙江省',
      hukouCity: '牡丹江市',
      hukouDistrict: '林口县',
      hukouTown: '',
      hukouVillage: '',
      hukouDetailAddress: '',
      province: '黑龙江省',
      city: '牡丹江市',
      district: '林口县',
      town: '',
      village: '',
      address: '',
      bankName: '',
      bankAccount: '',
      disabilityCardNo: '',
      applicationReason: '',
      applicationReasonDetail: '',
      remark: '',
      educationLevel: '',
      maritalStatus: '',
      politicalStatus: '',
      healthStatus: '',
      diseaseName: '',
      disabilityType: '',
      disabilityLevel: '',
      medicalSelfPaid12m: null,
    },
    members: [],
    supporters: [],
    caregivers: [],
    economicDetails: {
      laborIncomes: [],
      businessIncomes: [],
      propertyIncomes: [],
      transferIncomes: [],
      otherIncomes: [],
      subsidies: [],
      breedingIncomes: [],
      rigidExpenditures: [],
      familyProperties: [],
      vehicles: [],
      machineries: [],
      financialAssets: [],
      landRegistrations: [],
      landConfirmationGroups: [],
    },
    economy: {
      workIncome: 0,
      businessIncome: 0,
      propertyIncome: 0,
      transferIncome: 0,
      otherIncome: 0,
      alimonyIncome: 0,
      landIncome: 0,
      subsidyTotal: 0,
      rigidExpenditure: 0,
      familyLandArea: 0,
      selfFarmedLandArea: 0,
      subleasedLandArea: 0,
      contractedLandArea: 0,
      totalAnnualIncome: 0,
      totalFamilyIncome: 0,
      perCapitaAnnualIncome: 0,
      perCapitaIncome: 0,
    },
    survey: {
      surveyDate: '',
      surveyorName: '',
      surveyorOrganization: '',
      respondentName: '',
      respondentRelation: '',
      applicationReason: '',
      applicationReasonDetail: '',
      surveyConclusion: '属实',
      surveyNotes: '',
    },
    visitRecords: [],
    classification: {
      classificationResult: '',
      classificationText: '',
      isEligible: false,
      ineligibleReason: '',
      determinationBasis: '',
      householdMonthlyGuaranteeAmount: 0,
      classifiedSubsidyAmount: 0,
      caregiverSubsidyAmount: 0,
      totalGuaranteeAmount: 0,
      isInGracePeriod: false,
      gracePeriodMonths: null,
      gracePeriodEndDate: '',
    },
  }
}
