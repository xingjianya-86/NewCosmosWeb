-- 20261223 户籍地默认“柞木村委会”数据修复（第三批 6 条）
--
-- 对象：第三批待核实的 9 条中，主表居住村 community 与户籍村不一致的 6 条：
--       100 苏建宝 → 柳毛村委会(910480)
--       101 张义华 → 土甸子村委会(910479)
--       102 孙文堂 → 三道村委会(910483)（资产核查/银行流水：三道村富强屯）
--       103 李玉兰 → 宝山村委会(910482)
--       114 李玉梅 → 万寿村委会(910475)
--       817 冯剑   → 三道村委会(910483)
--       其余 3 条（104/105 奚德芳、811 姜树平）居住地本身为柞木村委会，户籍一致，不改。
--
-- 口径：目标村取主表 community（居住村），只改主表 hukou_* 与户主成员空户籍行；
--       不动居住地、不动软删成员行、不动 updated_at。幂等：重复执行命中 0 行。
--
-- 备份：nc_sys_hukoufix3_bak_20261223_apps / nc_sys_hukoufix3_bak_20261223_members
-- 登记：nc_sys_web_migrations
--
-- 实测（2026-12-23，new_cosmos 生产库）：
--   执行时回填：白名单 6 条申请全部命中，主表更新 6 行、有效户主成员行更新 6 行。

BEGIN;

CREATE TABLE IF NOT EXISTS nc_sys_hukoufix3_bak_20261223_apps (
    id                    bigserial PRIMARY KEY,
    application_id        bigint    NOT NULL,
    old_hukou_address     varchar,
    old_hukou_city_id     integer,
    old_hukou_county_id   integer,
    old_hukou_town_id     integer,
    old_hukou_village_id  integer,
    new_hukou_address     varchar   NOT NULL,
    new_hukou_village_id  integer   NOT NULL,
    created_at            timestamp NOT NULL DEFAULT now()
);

COMMENT ON TABLE nc_sys_hukoufix3_bak_20261223_apps IS
  '[备份] 20261223 第三批户籍地修复前 nc_biz_applications 快照（按 application_id + old_hukou_* 回滚）';

CREATE TABLE IF NOT EXISTS nc_sys_hukoufix3_bak_20261223_members (
    id                  bigserial PRIMARY KEY,
    member_id           bigint    NOT NULL,
    application_id      bigint    NOT NULL,
    old_hukou_province  varchar,
    old_hukou_city      varchar,
    old_hukou_district  varchar,
    old_hukou_town      varchar,
    old_hukou_address   varchar,
    new_hukou_address   varchar   NOT NULL,
    created_at          timestamp NOT NULL DEFAULT now()
);

COMMENT ON TABLE nc_sys_hukoufix3_bak_20261223_members IS
  '[备份] 20261223 第三批户籍地修复前 nc_biz_family_members 快照（按 member_id + old_hukou_* 回滚）';

-- 白名单校验：申请必须存在、目标村必须是柳树镇下的有效村。
DO $$
DECLARE
    bad_count integer;
BEGIN
    SELECT count(*) INTO bad_count
      FROM (VALUES
            (100, 910480),   -- 苏建宝：柳毛村委会
            (101, 910479),   -- 张义华：土甸子村委会
            (102, 910483),   -- 孙文堂：三道村委会
            (103, 910482),   -- 李玉兰：宝山村委会
            (114, 910475),   -- 李玉梅：万寿村委会
            (817, 910483)    -- 冯剑：三道村委会
           ) AS f(app_id, village_id)
      LEFT JOIN nc_biz_applications a ON a.id = f.app_id
      LEFT JOIN nc_regions_villages v ON v.id = f.village_id AND v.town_id = 11197 AND v.is_active
     WHERE a.id IS NULL OR v.id IS NULL;

    IF bad_count > 0 THEN
        RAISE EXCEPTION '030 户籍修复白名单校验失败：% 条申请不存在或目标村无效', bad_count;
    END IF;
END $$;

-- ── 1) 备份申请主表 ──────────────────────────────────────────────────────────
WITH fix(app_id, village_id) AS (VALUES
      (100, 910480), (101, 910479), (102, 910483), (103, 910482), (114, 910475), (817, 910483)
),
target AS (
    SELECT f.app_id,
           v.id AS village_id,
           '黑龙江省牡丹江市林口县柳树镇' || v.village_name AS full_address
      FROM fix f
      JOIN nc_regions_villages v ON v.id = f.village_id AND v.town_id = 11197
)
INSERT INTO nc_sys_hukoufix3_bak_20261223_apps
    (application_id, old_hukou_address, old_hukou_city_id, old_hukou_county_id,
     old_hukou_town_id, old_hukou_village_id, new_hukou_address, new_hukou_village_id)
SELECT a.id, a.hukou_address, a.hukou_city_id, a.hukou_county_id,
       a.hukou_town_id, a.hukou_village_id, t.full_address, t.village_id
  FROM nc_biz_applications a
  JOIN target t ON t.app_id = a.id
 WHERE a.hukou_village_id IS DISTINCT FROM t.village_id
    OR a.hukou_address IS DISTINCT FROM t.full_address
    OR a.hukou_city_id IS DISTINCT FROM 10
    OR a.hukou_county_id IS DISTINCT FROM 1098
    OR a.hukou_town_id IS DISTINCT FROM 11197;

-- ── 2) 修正申请主表户籍字段 ──────────────────────────────────────────────────
WITH fix(app_id, village_id) AS (VALUES
      (100, 910480), (101, 910479), (102, 910483), (103, 910482), (114, 910475), (817, 910483)
),
target AS (
    SELECT f.app_id,
           v.id AS village_id,
           '黑龙江省牡丹江市林口县柳树镇' || v.village_name AS full_address
      FROM fix f
      JOIN nc_regions_villages v ON v.id = f.village_id AND v.town_id = 11197
)
UPDATE nc_biz_applications a
   SET hukou_address    = t.full_address,
       hukou_city_id    = 10,
       hukou_county_id  = 1098,
       hukou_town_id    = 11197,
       hukou_village_id = t.village_id
  FROM target t
 WHERE a.id = t.app_id
   AND (a.hukou_village_id IS DISTINCT FROM t.village_id
        OR a.hukou_address IS DISTINCT FROM t.full_address
        OR a.hukou_city_id IS DISTINCT FROM 10
        OR a.hukou_county_id IS DISTINCT FROM 1098
        OR a.hukou_town_id IS DISTINCT FROM 11197);

-- ── 3) 备份户主成员行（仅有效、户籍地址为空的行） ────────────────────────────
WITH fix(app_id, village_id) AS (VALUES
      (100, 910480), (101, 910479), (102, 910483), (103, 910482), (114, 910475), (817, 910483)
),
target AS (
    SELECT f.app_id,
           v.id AS village_id,
           '黑龙江省牡丹江市林口县柳树镇' || v.village_name AS full_address
      FROM fix f
      JOIN nc_regions_villages v ON v.id = f.village_id AND v.town_id = 11197
)
INSERT INTO nc_sys_hukoufix3_bak_20261223_members
    (member_id, application_id, old_hukou_province, old_hukou_city, old_hukou_district,
     old_hukou_town, old_hukou_address, new_hukou_address)
SELECT m.id, m.application_id, m.hukou_province, m.hukou_city, m.hukou_district,
       m.hukou_town, m.hukou_address, t.full_address
  FROM nc_biz_family_members m
  JOIN target t ON t.app_id = m.application_id
 WHERE m.deleted_at IS NULL
   AND m.is_applicant
   AND COALESCE(m.hukou_address, '') = ''
   AND (m.hukou_address IS DISTINCT FROM t.full_address
        OR m.hukou_province IS DISTINCT FROM '黑龙江省'
        OR m.hukou_city IS DISTINCT FROM '牡丹江市'
        OR m.hukou_district IS DISTINCT FROM '林口县'
        OR m.hukou_town IS DISTINCT FROM '柳树镇');

-- ── 4) 修正户主成员行户籍字段 ────────────────────────────────────────────────
WITH fix(app_id, village_id) AS (VALUES
      (100, 910480), (101, 910479), (102, 910483), (103, 910482), (114, 910475), (817, 910483)
),
target AS (
    SELECT f.app_id,
           v.id AS village_id,
           '黑龙江省牡丹江市林口县柳树镇' || v.village_name AS full_address
      FROM fix f
      JOIN nc_regions_villages v ON v.id = f.village_id AND v.town_id = 11197
)
UPDATE nc_biz_family_members m
   SET hukou_province = '黑龙江省',
       hukou_city     = '牡丹江市',
       hukou_district = '林口县',
       hukou_town     = '柳树镇',
       hukou_address  = t.full_address
  FROM target t
 WHERE t.app_id = m.application_id
   AND m.deleted_at IS NULL
   AND m.is_applicant
   AND COALESCE(m.hukou_address, '') = ''
   AND (m.hukou_address IS DISTINCT FROM t.full_address
        OR m.hukou_province IS DISTINCT FROM '黑龙江省'
        OR m.hukou_city IS DISTINCT FROM '牡丹江市'
        OR m.hukou_district IS DISTINCT FROM '林口县'
        OR m.hukou_town IS DISTINCT FROM '柳树镇');

-- 修复后断言：白名单内全部申请户籍村 ID 与全称一致，否则整体回滚。
DO $$
DECLARE
    bad_count integer;
BEGIN
    SELECT count(*) INTO bad_count
      FROM nc_biz_applications a
      JOIN (VALUES
            (100, 910480), (101, 910479), (102, 910483), (103, 910482), (114, 910475), (817, 910483)
           ) AS f(app_id, village_id) ON a.id = f.app_id
      JOIN nc_regions_villages v ON v.id = f.village_id
     WHERE a.hukou_village_id IS DISTINCT FROM f.village_id
        OR a.hukou_address IS DISTINCT FROM ('黑龙江省牡丹江市林口县柳树镇' || v.village_name)
        OR a.hukou_city_id IS DISTINCT FROM 10
        OR a.hukou_county_id IS DISTINCT FROM 1098
        OR a.hukou_town_id IS DISTINCT FROM 11197;

    IF bad_count > 0 THEN
        RAISE EXCEPTION '030 户籍修复后校验失败：% 条申请未落到目标村，事务已回滚', bad_count;
    END IF;
END $$;

-- ── 登记（deploy/database/README.md §1.1 约定） ──────────────────────────────

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('030_fix_hukou_batch3_zhumu_default.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
