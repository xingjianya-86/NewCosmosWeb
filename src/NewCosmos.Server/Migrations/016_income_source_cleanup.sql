-- 20261202 主要收入来源统一：历史中文 → IncomeSources.item_key（开放词表只归一词表内 5 值）
--
-- 背景：字典类字段的统一存储口径是 item_key（英文，权威 nc_dict_items），展示口径是 item_value（中文），
--       两者唯一换算点在 Core DictValueMapper（2026-11-28 字典字段值统一规划，见 015 开头）。
--       「主要收入来源」是当时唯一没纳入的字典字段：web 表单是自由文本输入框，桌面端是
--       IncomeSources 下拉（落库存 key），同一列两套词表、两端互读都对不上
--       （桌面 Picker 按 Key 匹配 → 遇到中文值回显空白）。
--       本批代码侧已先收口（顺序铁律：先改代码出口，再改库）：
--         · Core DictValueMapper 新增 ToFormIncomeSource / ToCoreIncomeSource（未知值原样透传）
--         · ApplicationFormService GET 三处（成员/赡养人/照料人）转中文、SAVE 三处转 key
--         · web 表单 Step2Members（共同生活成员 + 赡养抚养扶养）与 CaregiverList 三处改下拉，
--           选项 options.INCOME_SOURCE_OPTIONS（value = item_key）
--         · 归一后桌面端 Picker 回显从「空白」变正常，两端真正互通
--
-- 范围（4 列，只动**词表内**的 5 个中文值，自由文本一律不动）：
--   nc_biz_family_members.main_income_source   共同生活成员 / 赡养抚养扶养人 / 申请人行
--   nc_biz_caregivers.main_income_source      照料人
--   nc_biz_guardians.main_income_source       监护人（web 无表单，桌面端写入）
--   nc_biz_applications.income_source         申请主表（web 表单不编辑，但 FamilyMemberService
--                                             的 main_income_source = COALESCE(a.income_source, ...)
--                                             会把它灌进成员行，必须一起归一）
--   实测补充：本列**既没有词表中文、也没有自由文本**（务农/务工/养老金 0 行），
--   全部是桌面端写入的 key 或空——web 端此前基本没往这一列写过值。
--
-- 执行前复核（**2026-12-02 已实测并执行**，库 = AGENTS.local.md 指向的 192.168.0.2:5432/new_cosmos，
-- search_path="$user", public → 未限定名只落 public，不会碰到备份 schema nc_backup_20261121_app109）：
--   nc_biz_family_members.main_income_source  374 行 / 非空 284 / ASCII key 214 / **词表内中文 0 行**
--   nc_biz_caregivers.main_income_source       3 行全 key（PropertyIncome 2、SalaryIncome 1）/ 中文 0 行
--   nc_biz_guardians.main_income_source        **词表内中文 0 行**
--   nc_biz_applications.income_source         68 行全 NULL 或空串 / 中文 0 行
--   → 实测结论：**本列已经全是 key（桌面端一直在写 key），没有中文残留可归一**。
--     迁移实际效果 = 建空备份表 + 登记 016（20×UPDATE 0、4×INSERT 0、登记 INSERT 0 1，
--     登记后 nc_sys_web_migrations 共 16 个文件 001~016，016 applied_at 2026-12-02 05:56 UTC）。
--     备份表 nc_sys_incomesrcfix_bak_20261202 为 0 行 = 无任何需要回滚的改动。
--   复核命令（改后仍可跑，结果应与上表一致）：
--     SELECT main_income_source, count(*) FROM nc_biz_family_members GROUP BY 1 ORDER BY 2 DESC;
--     SELECT main_income_source, count(*) FROM nc_biz_caregivers  GROUP BY 1 ORDER BY 2 DESC;
--     SELECT main_income_source, count(*) FROM nc_biz_guardians   GROUP BY 1 ORDER BY 2 DESC;
--     SELECT income_source,          count(*) FROM nc_biz_applications GROUP BY 1 ORDER BY 2 DESC;
--   （015 的教训：注释里的数字必须来自实测——审计报的「37 行残留」实测为 0，本文件同理。）
--
-- 只归一词表内 5 值、不碰自由文本：本列是开放词表，「务农/务工/养老金」是经办人真实录入，
-- 映射进 5 项里任何一项都等于丢信息；它们由 DictValueMapper 原样透传、表单下拉 allow-create
-- 继续可编辑可保留（与就业状况的「别名归一」刻意不同，见 DictValueMapper 注释）。
--
-- 备份（先建备份表并落快照，再 UPDATE）：nc_sys_incomesrcfix_bak_20261202
--   本批每张表只动一列，故用**一张通用备份表**（table_name + row_id + old_value）替代 015 的
--   按表分库——一次就能看清「哪张表哪一行从什么改成了什么」，也便于按 old_value 回滚。
-- 幂等：CREATE/INSERT 均条件命中才落，重复执行 UPDATE 影响 0 行、备份不重复追加。
-- 登记：文件末尾写 nc_sys_web_migrations（deploy/database/README.md §1.1 约定）。

BEGIN;

-- ── 备份（执行前快照；条件与下方 UPDATE 完全一致） ─────────────────────────

CREATE TABLE IF NOT EXISTS nc_sys_incomesrcfix_bak_20261202 (
    id         bigserial PRIMARY KEY,
    table_name text       NOT NULL,
    row_id     bigint     NOT NULL,
    old_value  text,
    created_at timestamp  NOT NULL DEFAULT now()
);

COMMENT ON TABLE nc_sys_incomesrcfix_bak_20261202 IS
  '[备份] 20261202 主要收入来源归一前快照（词表内 5 值命中行；table_name+row_id 可回滚）';

COMMENT ON COLUMN nc_sys_incomesrcfix_bak_20261202.table_name IS '被改表名';
COMMENT ON COLUMN nc_sys_incomesrcfix_bak_20261202.row_id IS '被改行主键 id';
COMMENT ON COLUMN nc_sys_incomesrcfix_bak_20261202.old_value IS '改前值（改后值恒为对应 item_key）';

INSERT INTO nc_sys_incomesrcfix_bak_20261202 (table_name, row_id, old_value)
SELECT 'nc_biz_family_members', id, main_income_source
  FROM nc_biz_family_members
 WHERE main_income_source IN ('工资性收入', '经营净收入', '财产性收入', '转移性收入', '其他收入');

INSERT INTO nc_sys_incomesrcfix_bak_20261202 (table_name, row_id, old_value)
SELECT 'nc_biz_caregivers', id, main_income_source
  FROM nc_biz_caregivers
 WHERE main_income_source IN ('工资性收入', '经营净收入', '财产性收入', '转移性收入', '其他收入');

INSERT INTO nc_sys_incomesrcfix_bak_20261202 (table_name, row_id, old_value)
SELECT 'nc_biz_guardians', id, main_income_source
  FROM nc_biz_guardians
 WHERE main_income_source IN ('工资性收入', '经营净收入', '财产性收入', '转移性收入', '其他收入');

INSERT INTO nc_sys_incomesrcfix_bak_20261202 (table_name, row_id, old_value)
SELECT 'nc_biz_applications', id, income_source
  FROM nc_biz_applications
 WHERE income_source IN ('工资性收入', '经营净收入', '财产性收入', '转移性收入', '其他收入');

-- ── 归一：中文 → IncomeSources.item_key（词表 31001-31005，权威 income_source.yaml） ──

UPDATE nc_biz_family_members SET main_income_source = 'SalaryIncome'   WHERE main_income_source = '工资性收入';
UPDATE nc_biz_family_members SET main_income_source = 'BusinessIncome' WHERE main_income_source = '经营净收入';
UPDATE nc_biz_family_members SET main_income_source = 'PropertyIncome' WHERE main_income_source = '财产性收入';
UPDATE nc_biz_family_members SET main_income_source = 'TransferIncome' WHERE main_income_source = '转移性收入';
UPDATE nc_biz_family_members SET main_income_source = 'OtherIncome'    WHERE main_income_source = '其他收入';

UPDATE nc_biz_caregivers SET main_income_source = 'SalaryIncome'   WHERE main_income_source = '工资性收入';
UPDATE nc_biz_caregivers SET main_income_source = 'BusinessIncome' WHERE main_income_source = '经营净收入';
UPDATE nc_biz_caregivers SET main_income_source = 'PropertyIncome' WHERE main_income_source = '财产性收入';
UPDATE nc_biz_caregivers SET main_income_source = 'TransferIncome' WHERE main_income_source = '转移性收入';
UPDATE nc_biz_caregivers SET main_income_source = 'OtherIncome'    WHERE main_income_source = '其他收入';

UPDATE nc_biz_guardians SET main_income_source = 'SalaryIncome'   WHERE main_income_source = '工资性收入';
UPDATE nc_biz_guardians SET main_income_source = 'BusinessIncome' WHERE main_income_source = '经营净收入';
UPDATE nc_biz_guardians SET main_income_source = 'PropertyIncome' WHERE main_income_source = '财产性收入';
UPDATE nc_biz_guardians SET main_income_source = 'TransferIncome' WHERE main_income_source = '转移性收入';
UPDATE nc_biz_guardians SET main_income_source = 'OtherIncome'    WHERE main_income_source = '其他收入';

UPDATE nc_biz_applications SET income_source = 'SalaryIncome'   WHERE income_source = '工资性收入';
UPDATE nc_biz_applications SET income_source = 'BusinessIncome' WHERE income_source = '经营净收入';
UPDATE nc_biz_applications SET income_source = 'PropertyIncome' WHERE income_source = '财产性收入';
UPDATE nc_biz_applications SET income_source = 'TransferIncome' WHERE income_source = '转移性收入';
UPDATE nc_biz_applications SET income_source = 'OtherIncome'    WHERE income_source = '其他收入';

-- ── 登记（deploy/database/README.md §1.1 约定） ───────────────────────────

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('016_income_source_cleanup.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
