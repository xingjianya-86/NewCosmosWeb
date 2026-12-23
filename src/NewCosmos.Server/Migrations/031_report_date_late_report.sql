-- 20261223 月报补报归属：新增 report_date 并为吕世学（申请 848）办理本月补报
--
-- 背景：吕世学（申请 848，最低生活保障边缘家庭，单人户）实际死亡日期 2026-09-24，
--       村级漏报，2026-12-19 才办理户主死亡整户停止。按 B 线周期，其死亡/停保业务日期
--       2026-09-24 落在 2026-10 月报周期，不在 2026-12（202612）月报周期内。
--       村漏报补报要求进本月（2026-12）申报，但真实死亡日期不能改。
--
-- 方案：不改 death_date / stop_date / change_date（全部保持 2026-09-24），
--       在 nc_biz_applications 新增可空列 report_date（月报补报归属日期），
--       仅月报各表按 COALESCE(report_date, 原业务日期) 归属周期；
--       吕世学 report_date = 2026-12-19（补报登记日，落在 2026-12 周期 11-21 ~ 12-20 内），
--       死亡/变更备注追加“村级漏报…补报”留痕。report_date 为空的历史记录行为不变。
--
-- 备份：nc_sys_reportdatefix_bak_20261223（application_id + 旧 report_date/备注 可回滚）
-- 登记：nc_sys_web_migrations
--
-- 实测（2026-12-23，new_cosmos 生产库，已执行）：
--   report_date 列已建；仅申请 848 吕世学 report_date=2026-12-19；
--   stop_date / death_date / change_date 均保持 2026-09-24（真实日期未动）；
--   月报归属验证：2026-12 周期停保名单包含 848、自然减员含死亡记录 36（死亡时间仍显示 2026-09-24）、
--   退出纠治停保事件归属 2026-12-19 且死亡识别命中；2026-10 周期不再包含 848。
--   nc_biz_monthly_reports 统计行同步修正：2026-10 stopped_archives 7→6，2026-12 9→10。

BEGIN;

ALTER TABLE nc_biz_applications ADD COLUMN IF NOT EXISTS report_date DATE;

COMMENT ON COLUMN nc_biz_applications.report_date IS
  '月报补报归属日期（漏报补报时人工指定；NULL 按 stop_date/death_date 归属，不改真实业务日期）';

CREATE TABLE IF NOT EXISTS nc_sys_reportdatefix_bak_20261223 (
    id                bigserial PRIMARY KEY,
    application_id    bigint    NOT NULL,
    old_report_date   date,
    new_report_date   date      NOT NULL,
    death_record_id   bigint,
    old_death_remark  varchar,
    change_record_id  bigint,
    old_change_remark varchar,
    created_at        timestamp NOT NULL DEFAULT now()
);

COMMENT ON TABLE nc_sys_reportdatefix_bak_20261223 IS
  '[备份] 20261223 月报补报归属修复前快照（吕世学 申请848 的 report_date 与死亡/变更备注旧值）';

-- 备份旧值（仅首次执行且 report_date 尚未设为目标日时写入）
INSERT INTO nc_sys_reportdatefix_bak_20261223
    (application_id, old_report_date, new_report_date, death_record_id, old_death_remark, change_record_id, old_change_remark)
SELECT a.id, a.report_date, DATE '2026-12-19', d.id, d.remark, c.id, c.change_remark
  FROM nc_biz_applications a
  LEFT JOIN nc_biz_death_records d ON d.id = 36 AND d.application_id = a.id
  LEFT JOIN nc_biz_change_records c ON c.id = 124 AND c.application_id = a.id
 WHERE a.id = 848
   AND a.report_date IS DISTINCT FROM DATE '2026-12-19'
   AND NOT EXISTS (SELECT 1 FROM nc_sys_reportdatefix_bak_20261223 b WHERE b.application_id = 848);

-- 1) 只写月报归属日期，不动 stop_date / death_date / change_date
UPDATE nc_biz_applications
   SET report_date = DATE '2026-12-19'
 WHERE id = 848
   AND report_date IS DISTINCT FROM DATE '2026-12-19';

-- 2) 死亡记录备注留痕（真实死亡日期不变）
UPDATE nc_biz_death_records
   SET remark = CASE
                    WHEN COALESCE(remark, '') = '' THEN '村级漏报，2026年12月补报（实际死亡日期2026-09-24）'
                    ELSE remark || '；村级漏报，2026年12月补报（实际死亡日期2026-09-24）'
                END
 WHERE id = 36
   AND COALESCE(remark, '') NOT LIKE '%村级漏报%';

-- 3) 变更记录备注留痕（真实变更日期不变）
UPDATE nc_biz_change_records
   SET change_remark = CASE
                           WHEN COALESCE(change_remark, '') = '' THEN '村级漏报，2026-12-19补报，月报归属2026年12月（实际死亡日期2026-09-24）'
                           ELSE change_remark || '；村级漏报，2026-12-19补报，月报归属2026年12月（实际死亡日期2026-09-24）'
                       END
 WHERE id = 124
   AND COALESCE(change_remark, '') NOT LIKE '%村级漏报%';

-- 执行后断言：真实业务日期未被改动、补报归属已落库且备注留痕
DO $$
DECLARE
    bad_count integer;
BEGIN
    SELECT count(*) INTO bad_count
      FROM nc_biz_applications a
      JOIN nc_biz_death_records d ON d.id = 36 AND d.application_id = a.id
      JOIN nc_biz_change_records c ON c.id = 124 AND c.application_id = a.id
     WHERE a.id = 848
       AND (a.report_date IS DISTINCT FROM DATE '2026-12-19'
            OR a.stop_date IS DISTINCT FROM DATE '2026-09-24'
            OR a.status IS DISTINCT FROM 'Stopped'
            OR d.death_date IS DISTINCT FROM DATE '2026-09-24'
            OR c.change_date IS DISTINCT FROM DATE '2026-09-24'
            OR COALESCE(d.remark, '') NOT LIKE '%村级漏报%'
            OR COALESCE(c.change_remark, '') NOT LIKE '%村级漏报%');

    IF bad_count > 0 THEN
        RAISE EXCEPTION '031 月报补报归属修复后校验失败：吕世学申请848/死亡记录36/变更记录124 状态不符合预期，事务已回滚';
    END IF;
END $$;

-- ── 登记（deploy/database/README.md §1.1 约定） ──────────────────────────────

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('031_report_date_late_report.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
