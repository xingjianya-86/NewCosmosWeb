-- 20261129 清理重复建档留下的软删草稿
--
-- 背景：Web 端此前缺「补全收尾」（MarkDataCompletedAsync + DeleteImportedFamilyByApplicationAsync
-- 零调用方），导入建档的档案永远停在 Draft、导入库源行永远不删，而幂等查重带
-- `AND deleted_at IS NULL`（软删不算数）→ 用户「建档→发现还是草稿→删除→再建档」
-- 每循环一次就多一条草稿。实测：
--   源行 nc_biz_rural_subsistence_families id=2642（李文财）→ 4 条草稿，全部软删
--   源行 id=2661（梁玉祥）→ 1 条软删草稿 + 1 条正常在用的 Stopped 档
-- 全库软删的导入档共 5 条，**全部是 Draft**，无任何业务价值。
--
-- 说明：源行 id=21（佟淑华）也有 2 条同源档案，但那是**正常的停旧建新链**、不是重复，
--   本迁移不碰它：
--     38 SA202608070001 Stopped  ← 旧档（2026-02-10 户主死亡）
--     52 SA202608240002 Approved ← 新档 chain_type=HouseholdDeath, original_application_id=38
--     变更记录 application_id=38, change_type=HouseholdDeath, new_application_id=52
--   新档复制时保留溯源列 source_id=21，所以「同源 2 条」是设计如此。
--
-- 影响面（实测）：这 5 条只在 2 张表有行 ——
--   nc_biz_family_members 8 行、nc_sys_relfix_bak_20261128 3 行（**备份表，不删**）。
--   其余挂 application_id 的 60+ 张表全部 0 行。
--
-- 防复发：ImportedArchiveService.MigrateToCurrentAsync 已加「复活被放弃的软删草稿」守卫
--   （只挑 status='Draft'），同一来源行从此最多只有 1 条在用档案。
--
-- 备份：nc_sys_impdraft_apps_bak_20261129 / nc_sys_impdraft_members_bak_20261129
-- 幂等：CREATE TABLE IF NOT EXISTS + DELETE 带 status/deleted_at 双守卫，可重复执行。
-- 登记：文件末尾写 nc_sys_web_migrations（见 deploy/database/README.md §1.1 约定）。

BEGIN;

CREATE TABLE IF NOT EXISTS nc_sys_impdraft_apps_bak_20261129 AS
    SELECT * FROM nc_biz_applications
     WHERE id IN (820, 821, 822, 823, 92);

COMMENT ON TABLE nc_sys_impdraft_apps_bak_20261129 IS
  '[备份] 20261129 重复建档软删草稿清理前快照（nc_biz_applications）';

CREATE TABLE IF NOT EXISTS nc_sys_impdraft_members_bak_20261129 AS
    SELECT * FROM nc_biz_family_members
     WHERE application_id IN (820, 821, 822, 823, 92);

COMMENT ON TABLE nc_sys_impdraft_members_bak_20261129 IS
  '[备份] 20261129 重复建档软删草稿清理前快照（nc_biz_family_members）';

-- 先删成员（避免 application_id 悬挂），再删档案。
-- 双守卫：必须同时满足「已软删」与「仍是 Draft」——已完结/已停保的软删档案是历史事实，不碰。
DELETE FROM nc_biz_family_members
 WHERE application_id IN (
         SELECT id FROM nc_biz_applications
          WHERE id IN (820, 821, 822, 823, 92)
            AND deleted_at IS NOT NULL
            AND status = 'Draft');

DELETE FROM nc_biz_applications
 WHERE id IN (820, 821, 822, 823, 92)
   AND deleted_at IS NOT NULL
   AND status = 'Draft';

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('014_cleanup_orphan_drafts.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
