-- 20261203 转移净收入「计入收入」修正：total_amount = monthly_amount
--
-- 背景：Core 为月收入体系，TransferIncome.TotalAmount 恒等于 MonthlyAmount，
--       发放次数（months_or_times）只是参考字段，不参与计算。
--       旧 Web 表单没有回算 TotalAmount，导致明细显示 0.00，且
--       ApplicationFormService 按 TotalAmount 汇总时漏掉转移收入。
--
-- 实测（2026-12-03，new_cosmos 生产库）：
--   受影响 2 行，均为申请 829（李加运）：
--     53.77 / 21.28 元/月，total_amount = 0
--   修正后应用 829 汇总：
--     transfer_income_total = 75.05
--     total_annual_income   = 13156.04
--     total_family_income   = 1096.34
--     per_capita_annual_income = 6578.02
--     per_capita_income     = 548.17
--
-- 只处理非删除行；未知/已正确的行不动。幂等：重复执行命中 0 行。
-- 备份：nc_sys_transferincomefix_bak_20261203（table_name + row_id + application_id 可回滚）
-- 登记：nc_sys_web_migrations

BEGIN;

CREATE TABLE IF NOT EXISTS nc_sys_transferincomefix_bak_20261203 (
    id                bigserial PRIMARY KEY,
    table_name        text      NOT NULL,
    row_id            bigint    NOT NULL,
    application_id    bigint,
    old_monthly_amount numeric,
    old_total_amount   numeric,
    created_at        timestamp NOT NULL DEFAULT now()
);

COMMENT ON TABLE nc_sys_transferincomefix_bak_20261203 IS
  '[备份] 20261203 转移收入计入收入修正前快照（table_name+row_id+application_id 可回滚）';

INSERT INTO nc_sys_transferincomefix_bak_20261203
    (table_name, row_id, application_id, old_monthly_amount, old_total_amount)
SELECT 'nc_biz_transfer_incomes', id, application_id, monthly_amount, total_amount
  FROM nc_biz_transfer_incomes
 WHERE deleted_at IS NULL
   AND total_amount = 0
   AND monthly_amount <> 0;

-- 月收入体系：计入收入 = 月发放额
UPDATE nc_biz_transfer_incomes
   SET total_amount = monthly_amount
 WHERE deleted_at IS NULL
   AND total_amount = 0
   AND monthly_amount <> 0;

-- 受影响申请：按 Core IncomeCalculationService 同口径重算汇总
WITH affected_apps AS (
    SELECT DISTINCT application_id
      FROM nc_sys_transferincomefix_bak_20261203
     WHERE table_name = 'nc_biz_transfer_incomes'
       AND application_id IS NOT NULL
),
transfer_totals AS (
    SELECT application_id, SUM(COALESCE(total_amount, 0)) AS transfer_total
      FROM nc_biz_transfer_incomes
     WHERE deleted_at IS NULL
       AND application_id IN (SELECT application_id FROM affected_apps)
     GROUP BY application_id
),
components AS (
    SELECT a.id,
           COALESCE(a.work_income_total, 0)       AS work,
           COALESCE(a.business_income_total, 0)   AS business,
           COALESCE(a.property_income_total, 0)   AS property,
           COALESCE(t.transfer_total, 0)          AS transfer,
           COALESCE(a.other_income_total, 0)      AS other,
           COALESCE(a.alimony_income, 0)          AS alimony,
           COALESCE(a.land_income_total, 0)       AS land,
           COALESCE(a.subsidy_total, 0)            AS subsidy,
           COALESCE(a.rigid_expenditure, 0)       AS rigid,
           COALESCE(a.family_size, 0)             AS family_size
      FROM nc_biz_applications a
      JOIN transfer_totals t ON t.application_id = a.id
),
calculated AS (
    SELECT *,
           ROUND(work * 12 + business * 12 + property * 12 + transfer * 12
                 + other * 12 + alimony + land + subsidy - rigid * 12, 2) AS annual
      FROM components
)
UPDATE nc_biz_applications a
   SET transfer_income_total = c.transfer,
       total_annual_income = c.annual,
       total_family_income = ROUND(c.annual / 12, 2),
       per_capita_annual_income = CASE
           WHEN c.family_size > 0 THEN ROUND(c.annual / c.family_size, 2)
           ELSE 0
       END,
       per_capita_income = CASE
           WHEN c.family_size > 0 THEN ROUND(c.annual / c.family_size / 12, 2)
           ELSE 0
       END
  FROM calculated c
 WHERE a.id = c.id;

-- ── 登记（deploy/database/README.md §1.1 约定） ───────────────────────────

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('018_transfer_income_total_fix.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
