-- 20261203 收入明细枚举字段统一：历史中文 → Core 英文 key
--
-- 背景：收入明细的枚举字段改为 Core 英文 key 落库，表单用 picker（value=key）。
--       本批代码先兼容 key/中文两种输入（EconomicDetailService 保存前归一），再执行本迁移。
--
-- 范围：
--   nc_biz_labor_incomes.income_sub_type          工资/奖金/津贴/临时务工
--   nc_biz_business_incomes.vendor_type           农业经营/商业经营
--   nc_biz_business_incomes.business_entity_type  新增列（无历史值）
--   nc_biz_property_incomes.income_type           存款利息/房屋出租/股息红利/无形资产收益/其他
--   nc_biz_transfer_incomes.income_type           养老金/低保金/残疾人补贴/其他补贴/政策性补贴
--   nc_biz_rigid_expenditures.expenditure_type    医疗/教育/残疾康复/生活/居住
--
-- 实测（2026-12-03，10.110.0.2 与 192.168.0.2 两库一致）：
--   labor:    工资 9 / 临时务工 1
--   property: 房屋出租 1
--   transfer: 养老金 25 / 政策性补贴 1
--   business: 0 行
--   rigid:    0 行
--   合计 37 行命中；business_entity_type 为新增列，无历史值。
--
-- ✅ 2026-12-03 已在 192.168.0.2:5432/new_cosmos 执行完毕：
--   备份 37 行、UPDATE 37 行（labor 10 / property 1 / transfer 26）、
--   business_entity_type 列已建、nc_sys_web_migrations 登记成功。
--
-- 只归一已知中文/别名，未知自由文本原样保留；重复执行 UPDATE 影响 0 行、备份不重复追加。
-- 备份：nc_sys_incomedetailfix_bak_20261203（table_name + row_id + column_name + old_value）
-- 登记：nc_sys_web_migrations（deploy/database/README.md §1.1 约定）

BEGIN;

-- ── 新列：经营主体类型 ───────────────────────────────────────────────────
ALTER TABLE nc_biz_business_incomes
    ADD COLUMN IF NOT EXISTS business_entity_type varchar(50);

COMMENT ON COLUMN nc_biz_business_incomes.business_entity_type IS
    '经营主体类型 key（IndividualBusiness/Enterprise/Cooperative/Other）';

-- ── 备份（执行前快照；条件与下方 UPDATE 完全一致） ─────────────────────────
CREATE TABLE IF NOT EXISTS nc_sys_incomedetailfix_bak_20261203 (
    id          bigserial PRIMARY KEY,
    table_name  text      NOT NULL,
    row_id      bigint    NOT NULL,
    column_name text      NOT NULL,
    old_value   text,
    created_at  timestamp NOT NULL DEFAULT now()
);

COMMENT ON TABLE nc_sys_incomedetailfix_bak_20261203 IS
  '[备份] 20261203 收入明细枚举 key 统一前快照（table_name+row_id+column_name 可回滚）';

COMMENT ON COLUMN nc_sys_incomedetailfix_bak_20261203.table_name IS '被改表名';
COMMENT ON COLUMN nc_sys_incomedetailfix_bak_20261203.row_id IS '被改行主键 id';
COMMENT ON COLUMN nc_sys_incomedetailfix_bak_20261203.column_name IS '被改列名';
COMMENT ON COLUMN nc_sys_incomedetailfix_bak_20261203.old_value IS '改前值';

INSERT INTO nc_sys_incomedetailfix_bak_20261203 (table_name, row_id, column_name, old_value)
SELECT 'nc_biz_labor_incomes', id, 'income_sub_type', income_sub_type
  FROM nc_biz_labor_incomes
 WHERE income_sub_type IN ('工资', '奖金', '津贴', '临时务工');

INSERT INTO nc_sys_incomedetailfix_bak_20261203 (table_name, row_id, column_name, old_value)
SELECT 'nc_biz_business_incomes', id, 'vendor_type', vendor_type
  FROM nc_biz_business_incomes
 WHERE vendor_type IN ('农业经营', '商业经营');

INSERT INTO nc_sys_incomedetailfix_bak_20261203 (table_name, row_id, column_name, old_value)
SELECT 'nc_biz_property_incomes', id, 'income_type', income_type
  FROM nc_biz_property_incomes
 WHERE income_type IN ('存款利息', '房产租金', '房屋出租', '股息红利', '无形资产收益', '其他');

INSERT INTO nc_sys_incomedetailfix_bak_20261203 (table_name, row_id, column_name, old_value)
SELECT 'nc_biz_transfer_incomes', id, 'income_type', income_type
  FROM nc_biz_transfer_incomes
 WHERE income_type IN ('养老金', '低保金', '残疾人补贴', '其他补贴', '政策性补贴');

INSERT INTO nc_sys_incomedetailfix_bak_20261203 (table_name, row_id, column_name, old_value)
SELECT 'nc_biz_rigid_expenditures', id, 'expenditure_type', expenditure_type
  FROM nc_biz_rigid_expenditures
 WHERE expenditure_type IN ('医疗', '教育', '残疾康复', '生活', '居住');

-- ── 归一：中文/别名 → Core key ───────────────────────────────────────────

-- 工资性收入子类型
UPDATE nc_biz_labor_incomes SET income_sub_type = 'Wage'          WHERE income_sub_type = '工资';
UPDATE nc_biz_labor_incomes SET income_sub_type = 'Bonus'         WHERE income_sub_type = '奖金';
UPDATE nc_biz_labor_incomes SET income_sub_type = 'Allowance'     WHERE income_sub_type = '津贴';
UPDATE nc_biz_labor_incomes SET income_sub_type = 'TemporaryWork' WHERE income_sub_type = '临时务工';

-- 经营类型
UPDATE nc_biz_business_incomes SET vendor_type = 'Agriculture' WHERE vendor_type = '农业经营';
UPDATE nc_biz_business_incomes SET vendor_type = 'Commerce'    WHERE vendor_type = '商业经营';

-- 财产收入类型
UPDATE nc_biz_property_incomes SET income_type = 'DepositInterest' WHERE income_type = '存款利息';
UPDATE nc_biz_property_incomes SET income_type = 'HouseRent'        WHERE income_type IN ('房产租金', '房屋出租');
UPDATE nc_biz_property_incomes SET income_type = 'Dividend'         WHERE income_type = '股息红利';
UPDATE nc_biz_property_incomes SET income_type = 'IntangibleAsset'  WHERE income_type = '无形资产收益';
UPDATE nc_biz_property_incomes SET income_type = 'Other'            WHERE income_type = '其他';

-- 转移收入类型
UPDATE nc_biz_transfer_incomes SET income_type = 'Pension'           WHERE income_type = '养老金';
UPDATE nc_biz_transfer_incomes SET income_type = 'LowIncomeSubsidy'  WHERE income_type = '低保金';
UPDATE nc_biz_transfer_incomes SET income_type = 'DisabilitySubsidy' WHERE income_type = '残疾人补贴';
UPDATE nc_biz_transfer_incomes SET income_type = 'OtherSubsidy'      WHERE income_type = '其他补贴';
UPDATE nc_biz_transfer_incomes SET income_type = 'PolicySubsidy'     WHERE income_type = '政策性补贴';

-- 刚性支出类型（已是 key 的原样保留）
UPDATE nc_biz_rigid_expenditures SET expenditure_type = 'Medical'         WHERE expenditure_type = '医疗';
UPDATE nc_biz_rigid_expenditures SET expenditure_type = 'Education'       WHERE expenditure_type = '教育';
UPDATE nc_biz_rigid_expenditures SET expenditure_type = 'DisabilityRehab' WHERE expenditure_type = '残疾康复';
UPDATE nc_biz_rigid_expenditures SET expenditure_type = 'Living'          WHERE expenditure_type IN ('生活', '居住');

-- ── 登记（deploy/database/README.md §1.1 约定） ───────────────────────────

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('017_income_detail_keys.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
