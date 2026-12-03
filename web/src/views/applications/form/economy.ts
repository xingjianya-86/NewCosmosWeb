import type {
  LandConfirmationImportRecord,
  SubsidyImportRecord,
} from '@/api/applicationImports'
import type { SelectOption } from './options'
import type { ApplicationFormEconomicDetails } from './types'

/** 可在第 3 步逐项编辑的经济明细台账；土地确权组使用独立卡片，不进入平表台账。 */
export type EditableLedgerKey = Exclude<
  keyof ApplicationFormEconomicDetails,
  'landConfirmationGroups'
>

export type LedgerColumnType = 'text' | 'number' | 'money' | 'member' | 'switch'

export interface LedgerColumn {
  /** Core 实体字段名（camelCase，与接口 JSON 一致）。 */
  key: string
  label: string
  type?: LedgerColumnType
  /** 列标题中的单位提示。 */
  unit?: string
  width?: number
  placeholder?: string
  precision?: number
  step?: number
  min?: number
  max?: number
  /** 清空时写 null 而不是 0；仅用于 Core 中可空的数值字段。 */
  nullable?: boolean
  /** 旧数据里英文枚举 key → 中文显示（只影响显示，不回写存储值）。 */
  labels?: Record<string, string>
  /** 成员选择列写入的成员字段（不配置则不写）。 */
  memberIdKey?: string
  memberIdCardKey?: string
  memberAgeKey?: string
  /** 下拉选项；配置后该列渲染为 el-select。 */
  options?: { label: string; value: string }[]
  /** 只读列（自动计算金额等）。 */
  readonly?: boolean
  /** 单元格值变化后的联动（补贴类型带价、金额重算等）。 */
  onChange?: (row: Record<string, unknown>, value: unknown) => void
}

export interface LedgerConfig {
  key: EditableLedgerKey
  title: string
  hint?: string
  addLabel?: string
  /** 首次进入第 3 步时是否展开。 */
  defaultOpen?: boolean
  columns: LedgerColumn[]
  create: () => Record<string, unknown>
}

export interface LedgerGroup {
  key: string
  title: string
  subtitle: string
  ledgers: LedgerConfig[]
}

const text = (
  key: string,
  label: string,
  extra: Partial<LedgerColumn> = {},
): LedgerColumn => ({ key, label, type: 'text', ...extra })

const number = (
  key: string,
  label: string,
  extra: Partial<LedgerColumn> = {},
): LedgerColumn => ({ key, label, type: 'number', precision: 0, step: 1, ...extra })

const money = (
  key: string,
  label: string,
  extra: Partial<LedgerColumn> = {},
): LedgerColumn => ({ key, label, type: 'money', precision: 2, step: 100, ...extra })

const member = (extra: Partial<LedgerColumn> = {}): LedgerColumn => ({
  key: 'memberName',
  label: '成员',
  type: 'member',
  width: 180,
  memberIdCardKey: 'memberIdCard',
  ...extra,
})

const flag = (key: string, label: string): LedgerColumn => ({
  key,
  label,
  type: 'switch',
  width: 100,
})

/**
 * 收入明细枚举选项：value = Core 英文 key（落库口径），label = 中文展示。
 * 与 Core `IncomeTypeConstants` / `IncomeDetailTypeMapper` 必须同步。
 */
export const LABOR_INCOME_SUBTYPE_OPTIONS: SelectOption[] = [
  { label: '工资', value: 'Wage' },
  { label: '奖金', value: 'Bonus' },
  { label: '津贴', value: 'Allowance' },
  { label: '临时务工', value: 'TemporaryWork' },
]

export const BUSINESS_VENDOR_TYPE_OPTIONS: SelectOption[] = [
  { label: '农业经营', value: 'Agriculture' },
  { label: '商业经营', value: 'Commerce' },
]

export const BUSINESS_ENTITY_TYPE_OPTIONS: SelectOption[] = [
  { label: '个体工商户', value: 'IndividualBusiness' },
  { label: '企业', value: 'Enterprise' },
  { label: '农民专业合作社', value: 'Cooperative' },
  { label: '其他', value: 'Other' },
]

export const PROPERTY_INCOME_TYPE_OPTIONS: SelectOption[] = [
  { label: '存款利息', value: 'DepositInterest' },
  { label: '房屋出租', value: 'HouseRent' },
  { label: '股息红利', value: 'Dividend' },
  { label: '无形资产收益', value: 'IntangibleAsset' },
  { label: '其他', value: 'Other' },
]

export const TRANSFER_INCOME_TYPE_OPTIONS: SelectOption[] = [
  { label: '养老金', value: 'Pension' },
  { label: '低保金', value: 'LowIncomeSubsidy' },
  { label: '残疾人补贴', value: 'DisabilitySubsidy' },
  { label: '其他补贴', value: 'OtherSubsidy' },
  { label: '政策性补贴', value: 'PolicySubsidy' },
]

export const RIGID_EXPENDITURE_TYPE_OPTIONS: SelectOption[] = [
  { label: '医疗', value: 'Medical' },
  { label: '教育', value: 'Education' },
  { label: '残疾康复', value: 'DisabilityRehab' },
  { label: '生活', value: 'Living' },
]

/* 历史中文值 / 别名 → Core key；与 Core IncomeDetailTypeMapper 同口径。 */
const LABOR_SUBTYPE_ALIASES: Record<string, string> = {
  工资: 'Wage',
  奖金: 'Bonus',
  津贴: 'Allowance',
  临时务工: 'TemporaryWork',
}

const BUSINESS_SUBTYPE_ALIASES: Record<string, string> = {
  农业经营: 'Agriculture',
  商业经营: 'Commerce',
}

const BUSINESS_ENTITY_ALIASES: Record<string, string> = {
  个体工商户: 'IndividualBusiness',
  企业: 'Enterprise',
  农民专业合作社: 'Cooperative',
  合作社: 'Cooperative',
  其他: 'Other',
}

const PROPERTY_INCOME_ALIASES: Record<string, string> = {
  存款利息: 'DepositInterest',
  房产租金: 'HouseRent',
  房屋出租: 'HouseRent',
  股息红利: 'Dividend',
  无形资产收益: 'IntangibleAsset',
  其他: 'Other',
}

const TRANSFER_INCOME_ALIASES: Record<string, string> = {
  养老金: 'Pension',
  低保金: 'LowIncomeSubsidy',
  残疾人补贴: 'DisabilitySubsidy',
  其他补贴: 'OtherSubsidy',
  政策性补贴: 'PolicySubsidy',
}

const RIGID_EXPENDITURE_ALIASES: Record<string, string> = {
  医疗: 'Medical',
  教育: 'Education',
  残疾康复: 'DisabilityRehab',
  生活: 'Living',
  居住: 'Living',
}

function normalizeDetailRows(
  rows: Record<string, unknown>[] | undefined,
  key: string,
  aliases: Record<string, string>,
): void {
  if (!Array.isArray(rows)) return
  for (const row of rows) {
    const raw = typeof row[key] === 'string' ? row[key].trim() : ''
    if (raw && aliases[raw]) row[key] = aliases[raw]
  }
}

/** 载入表单时把历史中文/别名的收入明细值归一为 Core key。 */
export function normalizeIncomeDetailKeys(details: ApplicationFormEconomicDetails): void {
  normalizeDetailRows(details.laborIncomes, 'incomeSubType', LABOR_SUBTYPE_ALIASES)
  normalizeDetailRows(details.businessIncomes, 'vendorType', BUSINESS_SUBTYPE_ALIASES)
  normalizeDetailRows(details.businessIncomes, 'businessEntityType', BUSINESS_ENTITY_ALIASES)
  normalizeDetailRows(details.propertyIncomes, 'incomeType', PROPERTY_INCOME_ALIASES)
  normalizeDetailRows(details.transferIncomes, 'incomeType', TRANSFER_INCOME_ALIASES)
  normalizeDetailRows(details.rigidExpenditures, 'expenditureType', RIGID_EXPENDITURE_ALIASES)

  // 转移收入：Core 月收入体系下「计入收入」恒等于「月发放额」。
  // 历史数据 total_amount 可能为 0（旧 Web 没回算），载入时先按 Core 口径显示。
  if (Array.isArray(details.transferIncomes)) {
    for (const row of details.transferIncomes) {
      const total = Number(row.totalAmount)
      if (!Number.isFinite(total) || total === 0) {
        row.totalAmount = Number(row.monthlyAmount) || 0
      }
    }
  }
}

export const LABOR_INCOME_LEDGER: LedgerConfig = {
  key: 'laborIncomes',
  title: '工资性收入',
  hint: '按成员逐条登记工资、奖金、津贴；月收入为 Core 汇总口径。',
  defaultOpen: true,
  columns: [
    member({
      memberIdKey: 'memberId',
      memberAgeKey: 'memberAge',
    }),
    number('memberAge', '年龄', { unit: '岁', width: 90, max: 130 }),
    text('incomeSubType', '收入子类', {
      options: LABOR_INCOME_SUBTYPE_OPTIONS,
      width: 150,
    }),
    text('workUnit', '工作单位', { placeholder: '单位或务工地点', width: 170 }),
    money('monthlyIncome', '月收入', { unit: '元/月', width: 120, nullable: true }),
    number('monthsWorked', '工作月数', { unit: '月', width: 100, nullable: true, max: 12 }),
    money('annualIncome', '计入收入', {
      unit: '元/月',
      width: 130,
      placeholder: '按 Core 口径',
    }),
    text('remark', '备注', { width: 180 }),
  ],
  create: () => ({
    memberId: 0,
    memberName: '',
    memberIdCard: '',
    memberAge: 0,
    incomeSubType: 'Wage',
    workUnit: '',
    monthlyIncome: null,
    monthsWorked: null,
    annualIncome: 0,
    remark: '',
  }),
}

export const BUSINESS_INCOME_LEDGER: LedgerConfig = {
  key: 'businessIncomes',
  title: '经营净收入',
  hint: '登记家庭成员从事农业、商业等经营活动的月净收入。',
  columns: [
    member({
      memberIdKey: 'memberId',
      memberAgeKey: 'memberAge',
    }),
    number('memberAge', '年龄', { unit: '岁', width: 90, max: 130 }),
    text('businessEntityType', '经营主体类型', {
      options: BUSINESS_ENTITY_TYPE_OPTIONS,
      width: 150,
    }),
    text('companyName', '经营主体名称', { placeholder: '公司 / 店铺 / 项目名称', width: 180 }),
    text('vendorType', '经营类型', {
      options: BUSINESS_VENDOR_TYPE_OPTIONS,
      width: 140,
    }),
    money('monthlyIncome', '月净收入', { unit: '元/月', width: 130, nullable: true }),
  ],
  create: () => ({
    memberId: 0,
    memberName: '',
    memberIdCard: '',
    memberAge: 0,
    businessEntityType: 'IndividualBusiness',
    companyName: '',
    vendorType: 'Agriculture',
    monthlyIncome: null,
  }),
}

export const PROPERTY_INCOME_LEDGER: LedgerConfig = {
  key: 'propertyIncomes',
  title: '财产净收入',
  hint: '登记房屋出租、土地流转、利息等财产性月收入。',
  columns: [
    member({
      memberIdKey: 'memberId',
      memberAgeKey: 'memberAge',
    }),
    number('memberAge', '年龄', { unit: '岁', width: 90, max: 130 }),
    text('incomeType', '收入类型', {
      options: PROPERTY_INCOME_TYPE_OPTIONS,
      width: 150,
    }),
    text('propertyDescription', '财产说明', { placeholder: '财产名称、位置或来源', width: 210 }),
    money('amount', '月收入', { unit: '元/月', width: 120 }),
  ],
  create: () => ({
    memberId: 0,
    memberName: '',
    memberIdCard: '',
    memberAge: 0,
    incomeType: 'DepositInterest',
    propertyDescription: '',
    amount: 0,
  }),
}

export const TRANSFER_INCOME_LEDGER: LedgerConfig = {
  key: 'transferIncomes',
  title: '转移净收入',
  hint: '登记养老金、低保金、残疾人补贴等转移性收入；计入收入 = 月发放额，发放次数仅供参考。',
  columns: [
    member({
      memberIdKey: 'memberId',
      memberAgeKey: 'memberAge',
    }),
    number('memberAge', '年龄', { unit: '岁', width: 90, max: 130 }),
    text('incomeType', '收入类型', {
      options: TRANSFER_INCOME_TYPE_OPTIONS,
      width: 160,
      placeholder: '请选择收入类型',
    }),
    money('monthlyAmount', '月发放额', {
      unit: '元/月',
      width: 130,
      nullable: true,
      // Core 月收入体系：计入收入 = 月发放额，发放次数只是参考字段，不参与计算。
      onChange: (row) => {
        row.totalAmount = Number(row.monthlyAmount) || 0
      },
    }),
    number('monthsOrTimes', '发放次数', { unit: '次', width: 110, nullable: true, max: 12 }),
    money('totalAmount', '计入收入', { unit: '元/月', width: 130, readonly: true }),
  ],
  create: () => ({
    memberId: 0,
    memberName: '',
    memberIdCard: '',
    memberAge: 0,
    incomeType: 'Pension',
    monthlyAmount: null,
    monthsOrTimes: null,
    totalAmount: 0,
  }),
}

export const OTHER_INCOME_LEDGER: LedgerConfig = {
  key: 'otherIncomes',
  title: '其他收入',
  hint: '登记上述分类之外的零星、临时性收入。',
  columns: [
    text('incomeType', '收入类型', { placeholder: '其他收入名称', width: 180 }),
    money('amount', '月收入', { unit: '元/月', width: 130 }),
  ],
  create: () => ({
    incomeType: '',
    amount: 0,
  }),
}

/** 与 Core SubsidyPriceConstants 同步：2026-10-15 起执行新价，之前执行旧价。 */
export const SUBSIDY_PRICE_DATE = '2026-10-15'

export const SUBSIDY_TYPE_OPTIONS = [
  { label: '地力补贴', value: '地力补贴' },
  { label: '大豆补贴', value: '大豆补贴' },
  { label: '玉米补贴', value: '玉米补贴' },
  { label: '轮作补贴', value: '轮作补贴' },
  { label: '地表水水稻', value: '地表水水稻' },
  { label: '地下水水稻', value: '地下水水稻' },
  { label: '大豆品种补贴', value: '大豆品种补贴' },
]

const SUBSIDY_PRICES: Record<string, { legacy: number; current: number }> = {
  地力补贴: { legacy: 75.6, current: 75.73 },
  大豆补贴: { legacy: 350.73, current: 388.34 },
  玉米补贴: { legacy: 16.73, current: 47.34 },
  轮作补贴: { legacy: 150, current: 150 },
  地表水水稻: { legacy: 156.53, current: 156.75 },
  地下水水稻: { legacy: 106.53, current: 106.75 },
  大豆品种补贴: { legacy: 0, current: 0 },
}

/** 按补贴类型和判价日期取标准单价；未登记类型返回 0。 */
export function subsidyPrice(type: string, asOf: Date = new Date()): number {
  const price = SUBSIDY_PRICES[type.trim()]
  if (!price) return 0
  return asOf >= new Date(`${SUBSIDY_PRICE_DATE}T00:00:00`) ? price.current : price.legacy
}

/**
 * 与 Core Subsidy.CalculateAmount 同口径：
 * 面积型：原始金额 = 面积 × 单价 × 数量；实际金额 = 原始金额 × 比例。
 * 金额型：面积=0 且 单价=0 且 原始金额>0 时，实际金额 = 原始金额 × 比例。
 */
export function recalcSubsidyRow(row: Record<string, unknown>): void {
  const area = numberOf(row.area)
  const unitPrice = numberOf(row.unitPrice)
  const count = Math.max(1, Math.trunc(numberOf(row.count)) || 1)
  const ratioRaw = row.ratioFactor
  const ratio =
    ratioRaw === null || ratioRaw === undefined || ratioRaw === ''
      ? 1
      : numberOf(ratioRaw)
  const original = numberOf(row.originalAmount)

  if (area === 0 && unitPrice === 0 && original > 0) {
    row.amount = round2(original * ratio)
    return
  }

  const computed = round2(area * unitPrice * count)
  row.originalAmount = computed
  row.amount = round2(computed * ratio)
}

export const SUBSIDY_LEDGER: LedgerConfig = {
  key: 'subsidies',
  title: '农业补贴',
  hint: '按补贴类型逐条登记面积、单价与折算比例；实际金额由 Core 口径计算，可从补贴库按成员一键导入。',
  defaultOpen: true,
  columns: [
    text('subsidyType', '补贴类型', {
      width: 150,
      options: SUBSIDY_TYPE_OPTIONS,
      onChange: (row, value) => {
        row.unitPrice = subsidyPrice(String(value ?? ''))
        recalcSubsidyRow(row)
      },
    }),
    number('area', '面积', {
      unit: '亩',
      precision: 2,
      step: 0.1,
      width: 100,
      onChange: recalcSubsidyRow,
    }),
    money('unitPrice', '单价', {
      unit: '元/亩',
      width: 110,
      onChange: recalcSubsidyRow,
    }),
    money('amount', '实际金额', { unit: '元', width: 110, readonly: true }),
    number('count', '数量', { unit: '份', width: 80, onChange: recalcSubsidyRow }),
    number('ratioFactor', '比例系数', {
      unit: '0–1',
      precision: 4,
      step: 0.01,
      max: 1,
      width: 110,
      onChange: recalcSubsidyRow,
    }),
    money('originalAmount', '原始金额', { unit: '元', width: 110, readonly: true }),
    member({ label: '关联成员', memberIdCardKey: 'memberIdCard', width: 180 }),
  ],
  create: () => ({
    subsidyType: '',
    area: 0,
    unitPrice: 0,
    count: 1,
    ratioFactor: 1,
    originalAmount: 0,
    amount: 0,
    memberName: '',
    memberIdCard: '',
  }),
}

export const BREEDING_INCOME_LEDGER: LedgerConfig = {
  key: 'breedingIncomes',
  title: '养殖业收入',
  hint: '登记家庭养殖项目的年收入，按年度口径填报。',
  columns: [
    text('breedingType', '养殖类型', { placeholder: '牛 / 羊 / 禽类等', width: 160 }),
    number('quantity', '数量', { unit: '头/只', width: 110 }),
    money('annualIncome', '年收入', { unit: '元/年', width: 130 }),
    text('remark', '备注', { width: 220 }),
  ],
  create: () => ({
    breedingType: '',
    quantity: 0,
    annualIncome: 0,
    remark: '',
  }),
}

export const RIGID_EXPENDITURE_LEDGER: LedgerConfig = {
  key: 'rigidExpenditures',
  title: '刚性支出',
  hint: '按支出人员逐条登记医疗、教育、残疾康复、居住等刚性支出，月支出口径。',
  defaultOpen: true,
  columns: [
    member({
      memberIdKey: 'memberId',
      memberIdCardKey: 'memberIdCard',
    }),
    text('expenditureType', '支出类型', {
      options: RIGID_EXPENDITURE_TYPE_OPTIONS,
      width: 150,
    }),
    money('amount', '月支出', { unit: '元/月', width: 130 }),
    text('remark', '备注', { width: 220 }),
  ],
  create: () => ({
    memberId: 0,
    memberName: '',
    memberIdCard: '',
    personDescription: '',
    expenditureType: 'Medical',
    amount: 0,
    remark: '',
  }),
}

export const FAMILY_PROPERTY_LEDGER: LedgerConfig = {
  key: 'familyProperties',
  title: '家庭房产',
  hint: '逐套登记家庭房产的位置、结构与估值。',
  defaultOpen: true,
  columns: [
    text('propertyType', '房产类型', { placeholder: '自建房 / 商品房等', width: 140 }),
    text('address', '地址', { placeholder: '房产坐落位置', width: 220 }),
    text('housingStructure', '房屋结构', { placeholder: '砖混 / 框架等', width: 130 }),
    text('housingNature', '房屋性质', { placeholder: '自有 / 租赁等', width: 130 }),
    number('area', '面积', { unit: '㎡', precision: 2, step: 1, width: 110 }),
    number('roomCount', '间数', { unit: '间', width: 90, max: 99 }),
    number('buildYear', '建成年份', { width: 110, max: 2100 }),
    money('estimatedValue', '估算价值', { unit: '元', width: 130 }),
  ],
  create: () => ({
    memberId: 0,
    propertyType: '',
    address: '',
    housingStructure: '',
    housingNature: '',
    area: 0,
    roomCount: 0,
    buildYear: 0,
    estimatedValue: 0,
  }),
}

export const VEHICLE_LEDGER: LedgerConfig = {
  key: 'vehicles',
  title: '车辆',
  hint: '逐辆登记家庭车辆及购置、现值信息。',
  columns: [
    text('vehicleType', '车辆类型', { placeholder: '轿车 / 货车 / 摩托车', width: 140 }),
    text('brand', '品牌', { width: 120 }),
    text('model', '型号', { width: 140 }),
    text('licensePlate', '车牌号', { width: 130 }),
    number('purchaseYear', '购置年份', { width: 110, max: 2100 }),
    money('purchasePrice', '购置价', { unit: '元', width: 130 }),
    money('estimatedValue', '现值', { unit: '元', width: 130 }),
  ],
  create: () => ({
    memberId: 0,
    vehicleType: '',
    brand: '',
    model: '',
    licensePlate: '',
    purchaseYear: 0,
    purchasePrice: 0,
    estimatedValue: 0,
  }),
}

export const MACHINERY_LEDGER: LedgerConfig = {
  key: 'machineries',
  title: '农机具',
  hint: '逐台登记农业机械；数量、马力与现值将进入财产核对。',
  columns: [
    text('machineryType', '机械类型', { placeholder: '拖拉机 / 收割机等', width: 150 }),
    text('brand', '品牌', { width: 120 }),
    text('model', '型号', { width: 140 }),
    number('quantity', '数量', { unit: '台', width: 90 }),
    number('horsepower', '马力', { unit: '马力', precision: 2, step: 1, width: 110 }),
    number('purchaseYear', '购置年份', { width: 110, max: 2100 }),
    money('purchasePrice', '购置价', { unit: '元', width: 130 }),
    money('estimatedValue', '现值', { unit: '元', width: 130 }),
  ],
  create: () => ({
    memberId: 0,
    machineryType: '',
    brand: '',
    model: '',
    quantity: 1,
    horsepower: 0,
    purchaseYear: 0,
    purchasePrice: 0,
    estimatedValue: 0,
  }),
}

export const FINANCIAL_ASSET_LEDGER: LedgerConfig = {
  key: 'financialAssets',
  title: '金融资产',
  hint: '按家庭登记现金、存款、证券与商业保险；无该项时保持开关关闭。',
  columns: [
    flag('hasCash', '有现金'),
    money('cashAmount', '现金金额', { unit: '元', width: 120 }),
    flag('hasBankDeposit', '有存款'),
    money('bankDepositAmount', '存款金额', { unit: '元', width: 120 }),
    flag('hasSecurities', '有证券'),
    money('securitiesAmount', '证券金额', { unit: '元', width: 120 }),
    flag('hasCommercialInsurance', '有商业保险'),
    text('commercialInsuranceType', '保险类型', { width: 150 }),
    money('commercialInsuranceAmount', '保险金额', { unit: '元', width: 120 }),
  ],
  create: () => ({
    hasCash: false,
    cashAmount: 0,
    hasBankDeposit: false,
    bankDepositAmount: 0,
    hasSecurities: false,
    securitiesAmount: 0,
    hasCommercialInsurance: false,
    commercialInsuranceType: '',
    commercialInsuranceAmount: 0,
  }),
}

/** 旧数据可能残留的英文土地用途 key → 中文（Core 实际存中文常量）。 */
export const LAND_USAGE_LABELS: Record<string, string> = {
  SELF_FARM: '自行种植',
  SELF_FARMING: '自行种植',
  SELF_FARMED: '自行种植',
  SELFUSE: '自行种植',
  SUBLEASE: '转包他人',
  SUBLEASED: '转包他人',
  TRANSFER: '转包他人',
  CONTRACT: '承包土地',
  CONTRACTED: '承包土地',
}

export function landUsageText(value: unknown): string {
  const raw = typeof value === 'string' ? value.trim() : ''
  if (!raw) return ''
  return LAND_USAGE_LABELS[raw.toUpperCase()] ?? raw
}

/**
 * 中文历史写法 → 标准值，与 Core `DictionaryConstants.LandUsage.Normalize` **同口径**。
 * `land_usage` 列实测 4 种写法（转包他人 203 / 自行种植 20 / 自行耕种 14 / 承包土地 2），
 * 而 `LAND_USAGE_OPTIONS` 只有 3 个标准值 —— 不归一的话「自行耕种」那 14 行在下拉里显示空白。
 * **只在读取/展示侧归一，不改历史值**（SCHEMA_RECONCILIATION 6.5「禁止批量改历史值」）；
 * 用户改过该行后 `changeLandUsage` 会写回标准值，属既有自愈路径。
 */
const LAND_USAGE_ALIASES: Record<string, string> = {
  自行耕种: '自行种植',
  自耕: '自行种植',
  自种: '自行种植',
  转包经营: '转包他人',
  转包: '转包他人',
  承包经营: '承包土地',
  承包: '承包土地',
}

export function normalizeLandUsage(value: unknown): string {
  const raw = typeof value === 'string' ? value.trim() : ''
  if (!raw) return ''
  return LAND_USAGE_ALIASES[raw] ?? raw
}

export const LAND_REGISTRATION_LEDGER: LedgerConfig = {
  key: 'landRegistrations',
  title: '土地登记补充台账',
  hint: '逐块登记承包地、自种地、转包地等土地信息；确权数据请在归户表导入，本台账仅作补充核对。',
  defaultOpen: true,
  columns: [
    text('ownerName', '所有人', { width: 120 }),
    text('ownerIdCard', '身份证号', { width: 190 }),
    text('landType', '土地类型', { placeholder: '耕地 / 林地等', width: 130 }),
    text('landUsage', '土地用途', {
      placeholder: '自行种植 / 转包他人 / 承包土地',
      width: 190,
      labels: LAND_USAGE_LABELS,
    }),
    text('measurementType', '计量方式', { placeholder: '实测 / 台账', width: 130 }),
    number('area', '面积', { unit: '亩', precision: 2, step: 0.1, width: 110 }),
    money('price', '单价', { unit: '元/亩', width: 120 }),
    money('subtotal', '小计', { unit: '元', width: 120 }),
    text('location', '地块位置', { width: 200 }),
  ],
  create: () => ({
    ownerName: '',
    ownerIdCard: '',
    landType: '',
    landUsage: '',
    measurementType: '',
    area: 0,
    price: 0,
    subtotal: 0,
    location: '',
  }),
}

export const LEDGER_GROUPS: LedgerGroup[] = [
  {
    key: 'income',
    title: '收入明细',
    subtitle: '工资、经营、财产、转移与其他收入逐条登记，汇总由服务端按 Core 口径生成。',
    ledgers: [
      LABOR_INCOME_LEDGER,
      BUSINESS_INCOME_LEDGER,
      PROPERTY_INCOME_LEDGER,
      TRANSFER_INCOME_LEDGER,
      OTHER_INCOME_LEDGER,
    ],
  },
  {
    key: 'land',
    title: '土地信息',
    subtitle: '土地确权归户表按户主/承包方整组维护，土地登记作为补充台账；确权数据可按成员一键导入。',
    ledgers: [LAND_REGISTRATION_LEDGER],
  },
  {
    key: 'subsidy',
    title: '农业补贴',
    subtitle: '按成员逐条登记补贴类型、面积与折算比例，可从补贴库一键导入。',
    ledgers: [SUBSIDY_LEDGER],
  },
  {
    key: 'expense',
    title: '刚性支出',
    subtitle: '医疗、教育、残疾康复、居住等刚性支出按人员逐条登记，月支出口径。',
    ledgers: [RIGID_EXPENDITURE_LEDGER],
  },
  {
    key: 'property',
    title: '财产信息',
    subtitle: '房产、车辆、农机具与金融资产逐项登记。',
    ledgers: [
      FAMILY_PROPERTY_LEDGER,
      VEHICLE_LEDGER,
      MACHINERY_LEDGER,
      FINANCIAL_ASSET_LEDGER,
    ],
  },
  {
    key: 'other',
    title: '其他',
    subtitle: '养殖业收入等其他补充台账，按项目逐条登记。',
    ledgers: [BREEDING_INCOME_LEDGER],
  },
]

export function createLedgerRow(ledger: LedgerConfig): Record<string, unknown> {
  return ledger.create()
}

/* ------------------------------------------------------------------ *
 * 旧版导入：农业补贴 / 土地确权台账
 * ------------------------------------------------------------------ */

export interface ImportMergeResult {
  /** 实际新增条数。 */
  added: number
  /** 因重复而跳过的条数。 */
  skipped: number
  /** 接口返回总条数。 */
  total: number
}

export interface LandImportMergeResult extends ImportMergeResult {
  /** 涉及成员（户）数。 */
  memberCount: number
}

function round2(value: number): number {
  return Math.round(value * 100) / 100
}

function textOf(value: unknown): string {
  return typeof value === 'string' ? value.trim() : ''
}

function numberOf(value: unknown): number {
  const parsed = Number(value)
  return Number.isFinite(parsed) ? parsed : 0
}

/** 只保留真正的身份证号；旧版土地台账接口曾把承包方姓名回填到 memberIdCard。 */
function idCardOf(value: unknown): string {
  const raw = textOf(value)
  return /^\d{15}(\d{2}[\dXx])?$/.test(raw) ? raw : ''
}

/** 补贴去重键：补贴类型 + 成员身份证号 + 面积。 */
export function subsidyImportKey(row: Record<string, unknown>): string {
  return [
    textOf(row.subsidyType),
    textOf(row.memberIdCard),
    round2(numberOf(row.area)),
  ].join('|')
}

/** 把接口返回的补贴记录转为台账行；金额原样保留，面积型行反推单价。 */
export function createSubsidyRowFromImport(
  record: SubsidyImportRecord,
): Record<string, unknown> {
  const type = textOf(record.subsidyType)
  let area = round2(numberOf(record.area))
  const amount = round2(numberOf(record.amount))
  let unitPrice = subsidyPrice(type)

  // 金额型导入：有标准单价的类型按「金额 ÷ 单价」反推面积，与旧版导入口径一致。
  if (area === 0 && amount > 0 && unitPrice > 0) {
    area = round2(amount / unitPrice)
  }
  // 面积型导入但源数据无单价：按金额/面积反推，保持金额可核对。
  if (area > 0 && unitPrice <= 0 && amount > 0) {
    unitPrice = round2(amount / area)
  }

  const originalAmount = area > 0 && unitPrice > 0 ? round2(area * unitPrice) : amount
  return {
    subsidyType: type,
    area,
    unitPrice,
    count: 1,
    ratioFactor: 1,
    originalAmount,
    amount,
    memberName: textOf(record.name),
    memberIdCard: textOf(record.idCard),
  }
}

/** 追加补贴（不覆盖已录行），按 subsidyType + memberIdCard + area 去重。 */
export function mergeSubsidyImports(
  rows: Record<string, unknown>[],
  records: SubsidyImportRecord[],
): ImportMergeResult {
  const seen = new Set(rows.map(subsidyImportKey))
  let added = 0
  let skipped = 0

  for (const record of records) {
    const key = subsidyImportKey({
      subsidyType: record.subsidyType,
      memberIdCard: record.idCard,
      area: record.area,
    })
    if (seen.has(key)) {
      skipped += 1
      continue
    }
    seen.add(key)
    rows.push(createSubsidyRowFromImport(record))
    added += 1
  }

  return { added, skipped, total: records.length }
}

/* ------------------------------------------------------------------ *
 * 土地确权归户表（对应 old Step3 LandConfirmationGroups）
 * ------------------------------------------------------------------ */

/** 土地用途（与 Core DictionaryConstants.LandUsage 一致）。 */
export const LAND_USAGE_OPTIONS = [
  { label: '自行种植', value: '自行种植' },
  { label: '转包他人', value: '转包他人' },
  { label: '承包土地', value: '承包土地' },
]

/** 批量用途按钮文案（全自种 / 全转包 / 全承包）。 */
export const LAND_USAGE_BATCH_LABELS: Record<string, string> = {
  自行种植: '全自种',
  转包他人: '全转包',
  承包土地: '全承包',
}

/** 土地状态（与 Core LandStatusConstants 一致）。 */
export const LAND_STATUS_OPTIONS = [
  { label: '存活享有', value: '存活享有' },
  { label: '死亡继承', value: '死亡继承' },
  { label: '无土地权', value: '无土地权' },
  { label: '外来土地', value: '外来土地' },
]

export const LAND_STATUS_LIVING = '存活享有'
export const LAND_STATUS_DECEASED = '死亡继承'

/**
 * 新增/导入时的默认单价（元/亩），与 Core IncomeTypeConstants.LandUnitPrice 一致。
 * 仅作预填，实际金额以记录上的 unitPrice 为准。
 */
export const LAND_UNIT_PRICES: Record<string, number> = {
  自行种植: 700,
  转包他人: 400,
  承包土地: 600,
}

export function landUnitPrice(usage: unknown): number {
  return LAND_UNIT_PRICES[landUsageText(usage)] ?? 0
}

/** 与 Core LandStatusConstants.ShouldCount 一致：无土地权/外来土地不计入家庭份额。 */
export function landStatusShouldCount(status: unknown): boolean {
  const value = typeof status === 'string' ? status.trim() : ''
  return value !== '无土地权' && value !== '外来土地'
}

export interface LandConfirmationRecordRow {
  memberName: string
  memberIdCard: string
  landPlotInfo: string
  plotCode: string
  contractArea: number
  measuredArea: number
  landArea: number
  landUsage: string
  unitPrice: number
  isImported: boolean
}

export interface LandConfirmationPersonRow {
  name: string
  idCard: string
  landStatus: string
  landInheritTo: string
  sharesCount: number
  totalLandArea: number
}

export interface LandConfirmationGroupRow {
  id?: number
  groupId?: number
  contractorName: string
  villageName: string
  dryFieldArea: number
  wetFieldArea: number
  records: LandConfirmationRecordRow[]
  persons: LandConfirmationPersonRow[]
}

export function createLandConfirmationGroup(contractorName = ''): LandConfirmationGroupRow {
  return {
    contractorName: textOf(contractorName),
    villageName: '',
    dryFieldArea: 0,
    wetFieldArea: 0,
    records: [],
    persons: [],
  }
}

export function createLandConfirmationRecord(memberName = ''): LandConfirmationRecordRow {
  return {
    memberName: textOf(memberName),
    memberIdCard: '',
    landPlotInfo: '',
    plotCode: '',
    contractArea: 0,
    measuredArea: 0,
    landArea: 0,
    landUsage: '自行种植',
    unitPrice: LAND_UNIT_PRICES['自行种植'],
    isImported: false,
  }
}

export function createLandConfirmationPerson(): LandConfirmationPersonRow {
  return {
    name: '',
    idCard: '',
    landStatus: LAND_STATUS_LIVING,
    landInheritTo: '',
    sharesCount: 1,
    totalLandArea: 0,
  }
}

/** 单块土地价值 = 面积 × 单价（与 Core LandConfirmationRecord.LandValue 同口径）。 */
export function landRecordValue(record: LandConfirmationRecordRow): number {
  return round2(numberOf(record.landArea) * numberOf(record.unitPrice))
}

/** 组内有效份额：死亡继承份额转移到本组有效继承人名下；与 Core LandShareCalculator 同口径。 */
function computeEffectiveShares(persons: LandConfirmationPersonRow[]): Map<string, number> {
  const effective = new Map<string, number>()
  for (const person of persons) {
    if (!landStatusShouldCount(person.landStatus)) continue

    const shares = numberOf(person.sharesCount)
    if (person.landStatus === LAND_STATUS_DECEASED) {
      const inheritTo = textOf(person.landInheritTo)
      if (!inheritTo) continue
      const heir = persons.find(
        (candidate) =>
          textOf(candidate.name).toLowerCase() === inheritTo.toLowerCase() &&
          landStatusShouldCount(candidate.landStatus),
      )
      if (!heir) continue
      const key = textOf(heir.name)
      effective.set(key, (effective.get(key) ?? 0) + shares)
      continue
    }

    const key = textOf(person.name)
    effective.set(key, (effective.get(key) ?? 0) + shares)
  }
  return effective
}

export interface LandConfirmationTotals {
  totalArea: number
  totalShares: number
  totalPersonCount: number
  familyArea: number
  familyShares: number
  familyPersonCount: number
  selfFarmedArea: number
  subleasedArea: number
  contractedArea: number
  landIncome: number
}

/**
 * 归户表汇总（仅用于前端即时展示；落库值由服务端按同一口径重算）。
 * 家庭占比 = 本户有效份额 ÷ 全组有效份额；土地收入 = Σ 组内土地价值 × 家庭占比。
 */
export function computeLandConfirmationTotals(
  groups: LandConfirmationGroupRow[],
  familyNames: Iterable<string>,
): LandConfirmationTotals {
  const family = new Set(
    Array.from(familyNames).map((name) => name.trim()).filter(Boolean),
  )

  let totalArea = 0
  let totalShares = 0
  let totalPersonCount = 0
  let familyShares = 0
  let familyPersonCount = 0
  let selfFarmedArea = 0
  let subleasedArea = 0
  let contractedArea = 0
  let familyIncome = 0

  for (const group of groups) {
    const records = Array.isArray(group.records) ? group.records : []
    const persons = Array.isArray(group.persons) ? group.persons : []

    const groupArea = records.reduce((sum, record) => {
      const measured = numberOf(record.measuredArea)
      return sum + (measured > 0 ? measured : numberOf(record.landArea))
    }, 0)
    const groupShares = persons.reduce(
      (sum, person) => sum + (landStatusShouldCount(person.landStatus) ? numberOf(person.sharesCount) : 0),
      0,
    )

    totalArea += groupArea
    totalShares += groupShares
    totalPersonCount += persons.filter((person) => landStatusShouldCount(person.landStatus)).length

    let groupFamilyShares = 0
    for (const [name, shares] of computeEffectiveShares(persons)) {
      if (!family.has(name)) continue
      familyShares += shares
      familyPersonCount += 1
      groupFamilyShares += shares
    }

    const familyRatio = groupShares > 0 ? groupFamilyShares / groupShares : 0
    const groupIncome = records.reduce((sum, record) => sum + landRecordValue(record), 0)

    for (const record of records) {
      const area = numberOf(record.landArea)
      const usage = landUsageText(record.landUsage)
      if (usage === '自行种植') selfFarmedArea += area
      else if (usage === '转包他人') subleasedArea += area
      else if (usage === '承包土地') contractedArea += area
    }

    familyIncome += round2(groupIncome * familyRatio)
  }

  const familyArea = totalShares > 0 ? round2((totalArea / totalShares) * familyShares) : 0
  const familyRatioAll = totalShares > 0 ? familyShares / totalShares : 0

  return {
    totalArea: round2(totalArea),
    totalShares: round2(totalShares),
    totalPersonCount,
    familyArea,
    familyShares: round2(familyShares),
    familyPersonCount,
    selfFarmedArea: round2(selfFarmedArea * familyRatioAll),
    subleasedArea: round2(subleasedArea * familyRatioAll),
    contractedArea: round2(contractedArea * familyRatioAll),
    landIncome: round2(familyIncome),
  }
}

/** 把确权导入记录转为归户表地块行；面积优先实测，其次确权面积，最后合同面积。 */
export function createLandConfirmationRecordFromImport(
  record: LandConfirmationImportRecord,
): LandConfirmationRecordRow {
  const measured = numberOf(record.measuredArea)
  const confirmed = numberOf(record.landArea)
  const contracted = numberOf(record.contractArea)
  const area = round2(measured > 0 ? measured : confirmed > 0 ? confirmed : contracted)
  const usage = landUsageText(record.landUsage) || '自行种植'
  return {
    memberName: textOf(record.memberName),
    // 旧版确权底表无身份证列，接口曾把姓名回填到 memberIdCard，这里只保留真正的身份证号。
    memberIdCard: idCardOf(record.memberIdCard),
    landPlotInfo: textOf(record.landPlotInfo),
    plotCode: textOf(record.plotCode),
    contractArea: round2(contracted),
    measuredArea: round2(measured),
    landArea: area,
    landUsage: usage,
    unitPrice: landUnitPrice(usage),
    isImported: true,
  }
}

/**
 * 按 memberName 分组追加土地确权记录到归户表：已存在同名组则追加，否则新建组；
 * 同一组内按 plotCode 去重（无地块编码的行不参与去重，避免误吞不同地块）。
 */
export function mergeLandConfirmationImports(
  groups: LandConfirmationGroupRow[],
  records: LandConfirmationImportRecord[],
): LandImportMergeResult {
  const grouped = new Map<string, LandConfirmationImportRecord[]>()
  for (const record of records) {
    const member = textOf(record.memberName) || '未命名成员'
    const list = grouped.get(member)
    if (list) list.push(record)
    else grouped.set(member, [record])
  }

  let added = 0
  let skipped = 0

  for (const [member, memberRecords] of grouped) {
    let group = groups.find((candidate) => textOf(candidate.contractorName) === member)
    if (!group) {
      group = createLandConfirmationGroup(member)
      groups.push(group)
    }
    if (!Array.isArray(group.records)) group.records = []

    const seenPlotCodes = new Set(
      group.records.map((row) => textOf(row.plotCode)).filter(Boolean),
    )

    for (const record of memberRecords) {
      const row = createLandConfirmationRecordFromImport(record)
      const plotCode = textOf(row.plotCode)
      if (plotCode && seenPlotCodes.has(plotCode)) {
        skipped += 1
        continue
      }
      if (plotCode) seenPlotCodes.add(plotCode)
      group.records.push(row)
      added += 1
    }
  }

  return { added, skipped, total: records.length, memberCount: grouped.size }
}
