-- 20261217 13:40 回滚杨志伍第二次家庭成员变更（旧档 836 SA201510010004 → 新档 843 SA202612170002）
--
-- 背景：Web 端“家庭成员变更未生成新档案”误报（Core ExecuteMemberChangeAsync 返回值漏填 Rebuilt=true，
--   前端按 !result.rebuilt 抛错并跳过进档案制作）。该次提交在服务端实际已成功：836 → Stopped，
--   843（Draft、family_size=2、户月保障 650/分类施保 284/合计 934）已建立并写变更记录 117/118/119。
--   本次数据本身正确，但前端停在报错页未进入归档；按业务要求整体回滚这次“用户视角失败”的提交，
--   待 Rebuilt 修复上线后由用户重新办理一次成员变更。
--   （修复已上线：Web Core ExecuteMemberChangeAsync 返回 Rebuilt = newApplicationId > 0）
--
-- 处理范围（全部由 2026-12-17 13:40:29 这一次成员变更产生）：
--   1) 旧档 836：Stopped → Approved，清空 stop_reason / stop_date（其余字段为变更前快照原值）
--   2) 新档 843：软删（deleted_at=NOW(), is_working_draft=FALSE）
--   3) 变更记录 117/118/119（挂 836、指向 843）软删；其变更明细（id=11）删除
--   4) 停保日志（nc_biz_application_logs id=1818，836/停保/13:40:29）删除
--   5) 死亡记录（nc_biz_death_records id=33，836/谭凤艳/成员变更-人员死亡/13:40:29）删除（重办时重新生成）
--   注：nc_biz_grace_periods 无 836/843 行；无打印记录；高龄待复核联动当次 Count=0 未落库。
--
-- 备份：nc_sys_bak_20261217_1340_*（见下方 CREATE TABLE AS SELECT，可回滚）
-- 幂等：仅当 843 仍是未删除 Draft 且挂在仍为 Stopped 的 836 下时才执行；重复执行为 no-op。
-- 登记：文件末尾写 nc_sys_web_migrations（见 deploy/database/README.md §1.1 约定）。

BEGIN;

-- 1) 备份（重复执行时表已存在则跳过）
CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_1340_apps_836_843 AS
    SELECT * FROM nc_biz_applications
     WHERE application_no IN ('SA201510010004', 'SA202612170002');

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_1340_members_843 AS
    SELECT m.* FROM nc_biz_family_members m
      JOIN nc_biz_applications b ON b.id = m.application_id
     WHERE b.application_no = 'SA202612170002';

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_1340_change_records AS
    SELECT r.* FROM nc_biz_change_records r
      JOIN nc_biz_applications b ON b.application_no = 'SA202612170002' AND r.new_application_id = b.id;

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_1340_change_details AS
    SELECT d.* FROM nc_biz_change_details d
     WHERE d.change_id IN (SELECT id FROM nc_sys_bak_20261217_1340_change_records);

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_1340_app_logs AS
    SELECT l.* FROM nc_biz_application_logs l
      JOIN nc_biz_applications a ON a.id = l.application_id
     WHERE a.application_no = 'SA201510010004'
       AND l.action = '停保'
       AND l.operated_at >= TIMESTAMP '2026-12-17 13:40:29'
       AND l.operated_at < TIMESTAMP '2026-12-17 13:40:31';

CREATE TABLE IF NOT EXISTS nc_sys_bak_20261217_1340_death_records AS
    SELECT d.* FROM nc_biz_death_records d
      JOIN nc_biz_applications a ON a.id = d.application_id
     WHERE a.application_no = 'SA201510010004'
       AND d.member_name = '谭凤艳'
       AND d.death_reason = '成员变更-人员死亡'
       AND d.created_at >= TIMESTAMP '2026-12-17 13:40:29'
       AND d.created_at < TIMESTAMP '2026-12-17 13:40:31';

COMMENT ON TABLE nc_sys_bak_20261217_1340_apps_836_843 IS
  '[备份] 20261217 13:40 回滚杨志伍第二次成员变更前：nc_biz_applications（836 旧档 / 843 新档）';
COMMENT ON TABLE nc_sys_bak_20261217_1340_members_843 IS
  '[备份] 20261217 13:40 回滚杨志伍第二次成员变更前：nc_biz_family_members（843）';
COMMENT ON TABLE nc_sys_bak_20261217_1340_change_records IS
  '[备份] 20261217 13:40 回滚杨志伍第二次成员变更前：nc_biz_change_records（117/118/119）';
COMMENT ON TABLE nc_sys_bak_20261217_1340_change_details IS
  '[备份] 20261217 13:40 回滚杨志伍第二次成员变更前：nc_biz_change_details（change_id 117/118/119）';
COMMENT ON TABLE nc_sys_bak_20261217_1340_app_logs IS
  '[备份] 20261217 13:40 回滚杨志伍第二次成员变更前：nc_biz_application_logs（836 停保日志 1818）';
COMMENT ON TABLE nc_sys_bak_20261217_1340_death_records IS
  '[备份] 20261217 13:40 回滚杨志伍第二次成员变更前：nc_biz_death_records（33 谭凤艳）';

-- 2) 回滚旧档 836：Stopped → Approved，清空停保字段（守卫：843 仍是挂在 836 下的未删除 Draft）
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
        WHERE b.application_no = 'SA202612170002'
          AND b.original_application_id = a.id
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

-- 3) 清理变更明细 / 作废变更记录 / 停保日志 / 死亡记录（按备份的精确行，守卫同上）
DELETE FROM nc_biz_change_details
 WHERE change_id IN (SELECT id FROM nc_sys_bak_20261217_1340_change_records)
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
        WHERE b.application_no = 'SA202612170002'
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

UPDATE nc_biz_change_records r
   SET deleted_at = NOW()
 WHERE r.id IN (SELECT id FROM nc_sys_bak_20261217_1340_change_records)
   AND r.deleted_at IS NULL
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
        WHERE b.application_no = 'SA202612170002'
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

DELETE FROM nc_biz_application_logs
 WHERE id IN (SELECT id FROM nc_sys_bak_20261217_1340_app_logs)
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
        WHERE b.application_no = 'SA202612170002'
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

DELETE FROM nc_biz_death_records
 WHERE id IN (SELECT id FROM nc_sys_bak_20261217_1340_death_records)
   AND EXISTS (
       SELECT 1 FROM nc_biz_applications b
        WHERE b.application_no = 'SA202612170002'
          AND b.status = 'Draft'
          AND b.deleted_at IS NULL);

-- 4) 软删 843（is_working_draft 复位，释放工作草稿唯一索引；最后执行）
UPDATE nc_biz_applications
   SET deleted_at = NOW(),
       is_working_draft = FALSE,
       updated_at = NOW()
 WHERE application_no = 'SA202612170002'
   AND status = 'Draft'
   AND deleted_at IS NULL;

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('028_rollback_yangzhiwu_member_change_1340.sql', 'repair')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
