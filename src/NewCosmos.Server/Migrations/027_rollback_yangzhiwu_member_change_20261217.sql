-- 20261217 回滚杨志伍（旧档 836 SA201510010004 → 新档 840 SA202612170001）家庭成员变更
--
-- 背景：Web 端成员变更工作草稿从旧档克隆后，ApplyMemberChangeFormAsync 的收入汇总落库
--   （ApplicationService.UpdateEconomicInfoAsync）没有写 family_size，草稿仍保留旧档 3 人；
--   MemberChangeAsync 又把 updatedDraft.FamilySize=3 作为 NewFamilySize 交给分类判定，
--   造成新档 840：family_size=3（实际共同生活成员 2 人：杨志伍+杨利）、收入汇总按 2 人
--   （per_capita_income=491.28）、分类判定与保障金按 3 人（日志“收入判定: 人均=327.52”，
--   户月保障 1499 / 分类施保 284 / 合计 1783）三套口径互相打架。
--   代码根因已修（UpdateEconomicInfoAsync 补写 family_size + ExecuteMemberChangeAsync 以在册名册
--   推导家庭人口），本迁移把这次错误结果整体回退，待用户按修复后的流程重办一次成员变更。
--
-- 处理范围（全部由 2026-12-17 11:23:51 这一次成员变更产生）：
--   1) 旧档 836：Stopped → Approved，清空 stop_reason / stop_date（旧档其余字段已由 Core 还原为变更前快照）
--   2) 新档 840：软删（deleted_at=NOW(), is_working_draft=FALSE）
--   3) 变更记录 114/115/116（挂 836、指向 840）软删；其变更明细删除
--   4) 停保日志（nc_biz_application_logs 836/停保/11:23:51）删除
--   5) 死亡记录（nc_biz_death_records 836/谭凤艳/成员变更-人员死亡/11:23:51）删除（重办时会重新生成）
--   注：nc_biz_grace_periods 无 836/840 行（日志“渐退期转移”为无源可转的空操作）；无打印记录；
--       高龄待复核联动当次 Count=0 未落库。
--
-- 备份：nc_sys_bak_20261217_*（见下方 CREATE TABLE AS SELECT，可回滚）
-- 幂等：仅当 840 仍是未删除 Draft 且挂在仍为 Stopped 的 836 下时才执行；重复执行为 no-op。
-- 登记：文件末尾写 nc_sys_web_migrations（见 deploy/database/README.md §1.1 约定）。

BEGIN;

-- 1) 备份（重复执行时表已存在则跳过）
CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_apps_836_840 AS
    SELECT * FROM nc_biz_applications
     WHERE application_no IN ('SA201510010004', 'SA202612170001');

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_members_840 AS
    SELECT m.* FROM nc_biz_family_members m
      JOIN nc_biz_applications b ON b.id = m.application_id
     WHERE b.application_no = 'SA202612170001';

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_change_records AS
    SELECT r.* FROM nc_biz_change_records r
      JOIN nc_biz_applications b ON b.application_no = 'SA202612170001' AND r.new_application_id = b.id;

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_change_details AS
    SELECT d.* FROM nc_biz_change_details d
     WHERE d.change_id IN (SELECT id FROM nc_sys_bak_20261217_change_records);

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_app_logs AS
    SELECT l.* FROM nc_biz_application_logs l
      JOIN nc_biz_applications a ON a.id = l.application_id
     WHERE a.application_no = 'SA201510010004'
       AND l.action = '停保'
       AND l.operated_at >= TIMESTAMP '2026-12-17 11:23:51'
       AND l.operated_at < TIMESTAMP '2026-12-17 11:23:53';

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_death_records AS
    SELECT d.* FROM nc_biz_death_records d
      JOIN nc_biz_applications a ON a.id = d.application_id
     WHERE a.application_no = 'SA201510010004'
       AND d.member_name = '谭凤艳'
       AND d.death_reason = '成员变更-人员死亡'
       AND d.created_at >= TIMESTAMP '2026-12-17 11:23:51'
       AND d.created_at < TIMESTAMP '2026-12-17 11:23:53';

COMMENT ON TABLE nc_sys_bak_20261217_apps_836_840 IS
  '[备份] 20261217 回滚杨志伍成员变更前：nc_biz_applications（836 旧档 / 840 错误新档）';
COMMENT ON TABLE nc_sys_bak_20261217_members_840 IS
  '[备份] 20261217 回滚杨志伍成员变更前：nc_biz_family_members（840）';
COMMENT ON TABLE nc_sys_bak_20261217_change_records IS
  '[备份] 20261217 回滚杨志伍成员变更前：nc_biz_change_records（114/115/116）';
COMMENT ON TABLE nc_sys_bak_20261217_change_details IS
  '[备份] 20261217 回滚杨志伍成员变更前：nc_biz_change_details（change_id 114/115/116）';
COMMENT ON TABLE nc_sys_bak_20261217_app_logs IS
  '[备份] 20261217 回滚杨志伍成员变更前：nc_biz_application_logs（836 停保日志）';
COMMENT ON TABLE nc_sys_bak_20261217_death_records IS
  '[备份] 20261217 回滚杨志伍成员变更前：nc_biz_death_records（谭凤艳 成员变更-人员死亡）';

-- 2) 回滚旧档 836：Stopped → Approved，清空停保字段（守卫：840 仍是挂在 836 下的未删除 Draft）
UPDATE nc_biz_applications a
   SET status = 'Approved',
       stop_reason = NULL,
       stop_date = NULL,
       updated_at = NOW()
 WHERE a.application_no = 'SA201510010004'
   AND a.status = 'Stopped'
   AND a.stop_date = DATE '2026-12-17'
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
        WHERE b.application_no = 'SA202612170001'
          AND b.original_application_id = a.id
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

-- 3) 清理变更明细 / 作废变更记录 / 停保日志 / 死亡记录（按上一步备份的精确行，守卫同上）
DELETE FROM nc_biz_change_details
 WHERE change_id IN (SELECT id FROM nc_sys_bak_20261217_change_records)
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
         JOIN nc_biz_applications a ON a.id = b.original_application_id
        WHERE b.application_no = 'SA202612170001'
          AND a.application_no = 'SA201510010004'
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

UPDATE nc_biz_change_records r
   SET deleted_at = NOW()
 WHERE r.id IN (SELECT id FROM nc_sys_bak_20261217_change_records)
   AND r.deleted_at IS NULL
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
        WHERE b.application_no = 'SA202612170001'
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

DELETE FROM nc_biz_application_logs
 WHERE id IN (SELECT id FROM nc_sys_bak_20261217_app_logs)
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
        WHERE b.application_no = 'SA202612170001'
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

DELETE FROM nc_biz_death_records
 WHERE id IN (SELECT id FROM nc_sys_bak_20261217_death_records)
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
        WHERE b.application_no = 'SA202612170001'
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

-- 4) 软删错误新档 840（is_working_draft 复位，释放唯一索引；最后执行）
UPDATE nc_biz_applications
   SET deleted_at = NOW(),
       is_working_draft = FALSE,
       updated_at = NOW()
 WHERE application_no = 'SA202612170001'
   AND status = 'Draft'
   AND deleted_at IS NULL;

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('027_rollback_yangzhiwu_member_change_20261217.sql', 'repair')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
