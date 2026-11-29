-- 20261129 变更类别空串归一为 NULL
--
-- 脏值：nc_biz_change_records 有 2 行 change_category = ''（空串，不是 NULL）
--   id=25 application_id=525 change_type=CategoryStop
--   id=26 application_id=526 change_type=CategoryAdd
--   均为 2026-08-14 经济复核跨类变更、operator_name=System、同一 change_no
--
-- 为什么是脏值：
--   * change_category 列默认值是 NULL；ChangeContext.ChangeCategory 为 string? 且注释
--     「默认 null 不写」——现行代码两条跨类 INSERT（ChangeService.RebuildAndReview.cs
--     L1599 / L2053）都整列省略该列，写不出 ''。
--   * 同一路径同 operator 的对照组：CategoryAdd/经济复核/System 现有 3 行全是 NULL，
--     只有 2026-08-14 那批是 '' → 历史版本传了空串的残留。
--   * 桌面端 NewCosmosCode 的 docs/migrations/20260917_backfill_category_stop.sql
--     插入时显式写 change_category = NULL，两边规范一致。
--
-- 影响面：全仓无任何 `change_category IS NULL` 查询，取数一律
--   `change_category = 'MemberChange'` 或 change_type 兜底 → 空串与 NULL 等价，
--   本迁移不改变任何查询结果，纯粹消除脏值。
--
-- 备份表：nc_sys_change_catfix_bak_20261129（仅含被改的行，改前快照）
-- 幂等：CREATE TABLE IF NOT EXISTS + UPDATE 条件恒定，可重复执行。
-- Schema 权威：src/NewCosmos.Server/Resources/Schema/change_management/database.yaml
--              （Web / legacy/NewCosmos.Desktop / NewCosmosCode 三份 SHA256 一致，
--               本迁移只改数据、不改结构，无需同步任何仓库的字段定义）

BEGIN;

CREATE TABLE IF NOT EXISTS nc_sys_change_catfix_bak_20261129 AS
    SELECT * FROM nc_biz_change_records WHERE change_category = '';

COMMENT ON TABLE nc_sys_change_catfix_bak_20261129 IS
  '[备份] 20261129 change_category 空串归一前快照（仅含被改的行）';

UPDATE nc_biz_change_records
   SET change_category = NULL
 WHERE change_category = '';

COMMIT;
