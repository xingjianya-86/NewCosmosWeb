-- 20261223 户籍地默认“柞木村委会”数据修复
--
-- 背景：旧表单在机构未绑定村时把户籍村默认成选项第一项（柳树镇 sort_order=1 = 柞木村委会），
--       用户把居住村改成实际村后户籍村没有跟随，导致一批申请的户籍地被写成柞木村委会。
--       另有若干历史导入/旧档 hukou_address 为空但 hukou_village_id=910470（柞木村委会），
--       以及杨志伍 4 条申请户籍文本把“榆树村委会”“柳树村委会”混拼在一起。
--
-- 口径：以户主成员行 home_village（并经资产核查社区编码 / 银行流水地址交叉核对）为目标村，
--       显式白名单修正；只改户籍字段与主表 hukou_* 区划 ID，不动居住地、不动软删成员行、
--       不动 updated_at 等业务时间。重复执行命中 0 行（幂等）。
--
-- 备份：nc_sys_hukoufix_bak_20261223_apps / nc_sys_hukoufix_bak_20261223_members
-- 登记：nc_sys_web_migrations
--
-- 实测（2026-12-23，new_cosmos 生产库，已执行）：
--   白名单 29 条申请全部命中（第一批 17 + 第二批 8 + 杨志伍 4），
--   备份并更新主表 29 行、有效家庭成员行 58 行；软删成员行 25 行保持原样；
--   执行后有效成员行“柞木村委会”残留 0、全库“户籍指向柞木但居住村不同”残留 0。

BEGIN;

CREATE TABLE IF NOT EXISTS nc_sys_hukoufix_bak_20261223_apps (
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

COMMENT ON TABLE nc_sys_hukoufix_bak_20261223_apps IS
  '[备份] 20261223 户籍地修复前 nc_biz_applications 快照（按 application_id + old_hukou_* 回滚）';

CREATE TABLE IF NOT EXISTS nc_sys_hukoufix_bak_20261223_members (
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

COMMENT ON TABLE nc_sys_hukoufix_bak_20261223_members IS
  '[备份] 20261223 户籍地修复前 nc_biz_family_members 快照（按 member_id + old_hukou_* 回滚）';

-- 白名单校验：申请必须存在、目标村必须是柳树镇下的有效村（防村 ID 写错）。
DO $$
DECLARE
    bad_count integer;
BEGIN
    SELECT count(*) INTO bad_count
      FROM (VALUES
            (48, 910483), (49, 910483), (50, 910483), (51, 910483),   -- 三道村委会
            (53, 910474),                                             -- 柳新村委会
            (54, 910479),                                             -- 土甸子村委会
            (55, 910476), (56, 910476), (57, 910476),                 -- 复兴村委会
            (58, 910472),                                             -- 戛库村委会
            (62, 910477), (91, 910477),                               -- 柳树村委会
            (96, 910478),                                             -- 榆树村委会
            (106, 910480),                                            -- 柳毛村委会
            (115, 910476), (116, 910476),                             -- 复兴村委会
            (819, 910481),                                            -- 柳宝村委会
            (818, 910475),                                            -- 万寿村委会
            (825, 910471),                                            -- 双河村委会
            (831, 910479),                                            -- 土甸子村委会
            (835, 910477),                                            -- 柳树村委会
            (837, 910474),                                            -- 柳新村委会
            (847, 910483), (848, 910483),                             -- 三道村委会
            (850, 910477),                                            -- 柳树村委会
            (836, 910478), (840, 910478), (843, 910478), (845, 910478) -- 杨志伍：只修文本，榆树村委会
           ) AS f(app_id, village_id)
      LEFT JOIN nc_biz_applications a ON a.id = f.app_id
      LEFT JOIN nc_regions_villages v ON v.id = f.village_id AND v.town_id = 11197 AND v.is_active
     WHERE a.id IS NULL OR v.id IS NULL;

    IF bad_count > 0 THEN
        RAISE EXCEPTION '029 户籍修复白名单校验失败：% 条申请不存在或目标村无效', bad_count;
    END IF;
END $$;

-- ── 1) 备份申请主表（只备份确实会变化的行） ──────────────────────────────────
WITH fix(app_id, village_id) AS (VALUES
      (48, 910483), (49, 910483), (50, 910483), (51, 910483),
      (53, 910474), (54, 910479),
      (55, 910476), (56, 910476), (57, 910476),
      (58, 910472),
      (62, 910477), (91, 910477),
      (96, 910478),
      (106, 910480),
      (115, 910476), (116, 910476),
      (819, 910481),
      (818, 910475), (825, 910471), (831, 910479), (835, 910477),
      (837, 910474), (847, 910483), (848, 910483), (850, 910477),
      (836, 910478), (840, 910478), (843, 910478), (845, 910478)
),
target AS (
    SELECT f.app_id,
           v.id AS village_id,
           '黑龙江省牡丹江市林口县柳树镇' || v.village_name AS full_address
      FROM fix f
      JOIN nc_regions_villages v ON v.id = f.village_id AND v.town_id = 11197
)
INSERT INTO nc_sys_hukoufix_bak_20261223_apps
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
      (48, 910483), (49, 910483), (50, 910483), (51, 910483),
      (53, 910474), (54, 910479),
      (55, 910476), (56, 910476), (57, 910476),
      (58, 910472),
      (62, 910477), (91, 910477),
      (96, 910478),
      (106, 910480),
      (115, 910476), (116, 910476),
      (819, 910481),
      (818, 910475), (825, 910471), (831, 910479), (835, 910477),
      (837, 910474), (847, 910483), (848, 910483), (850, 910477),
      (836, 910478), (840, 910478), (843, 910478), (845, 910478)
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

-- ── 3) 备份家庭成员表（只备份确实会变化的有效行） ────────────────────────────
WITH fix(app_id, village_id) AS (VALUES
      (48, 910483), (49, 910483), (50, 910483), (51, 910483),
      (53, 910474), (54, 910479),
      (55, 910476), (56, 910476), (57, 910476),
      (58, 910472),
      (62, 910477), (91, 910477),
      (96, 910478),
      (106, 910480),
      (115, 910476), (116, 910476),
      (819, 910481),
      (818, 910475), (825, 910471), (831, 910479), (835, 910477),
      (837, 910474), (847, 910483), (848, 910483), (850, 910477),
      (836, 910478), (840, 910478), (843, 910478), (845, 910478)
),
target AS (
    SELECT f.app_id,
           v.id AS village_id,
           '黑龙江省牡丹江市林口县柳树镇' || v.village_name AS full_address
      FROM fix f
      JOIN nc_regions_villages v ON v.id = f.village_id AND v.town_id = 11197
)
INSERT INTO nc_sys_hukoufix_bak_20261223_members
    (member_id, application_id, old_hukou_province, old_hukou_city, old_hukou_district,
     old_hukou_town, old_hukou_address, new_hukou_address)
SELECT m.id, m.application_id, m.hukou_province, m.hukou_city, m.hukou_district,
       m.hukou_town, m.hukou_address, t.full_address
  FROM nc_biz_family_members m
  JOIN target t ON t.app_id = m.application_id
 WHERE m.deleted_at IS NULL
   AND (
        m.hukou_address LIKE '%柞木村委会%'
        OR (m.application_id IN (818, 825, 831, 835, 837, 847, 848, 850)
            AND m.is_applicant
            AND COALESCE(m.hukou_address, '') = '')
        OR (m.application_id IN (836, 840, 843, 845)
            AND m.is_applicant
            AND COALESCE(m.hukou_address, '') LIKE '%榆树村委会林口县%')
       )
   AND (m.hukou_address IS DISTINCT FROM t.full_address
        OR m.hukou_province IS DISTINCT FROM '黑龙江省'
        OR m.hukou_city IS DISTINCT FROM '牡丹江市'
        OR m.hukou_district IS DISTINCT FROM '林口县'
        OR m.hukou_town IS DISTINCT FROM '柳树镇');

-- ── 4) 修正家庭成员户籍字段（只动明确写错的行；空值非户主行、外村户籍行不碰） ──
WITH fix(app_id, village_id) AS (VALUES
      (48, 910483), (49, 910483), (50, 910483), (51, 910483),
      (53, 910474), (54, 910479),
      (55, 910476), (56, 910476), (57, 910476),
      (58, 910472),
      (62, 910477), (91, 910477),
      (96, 910478),
      (106, 910480),
      (115, 910476), (116, 910476),
      (819, 910481),
      (818, 910475), (825, 910471), (831, 910479), (835, 910477),
      (837, 910474), (847, 910483), (848, 910483), (850, 910477),
      (836, 910478), (840, 910478), (843, 910478), (845, 910478)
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
   AND (
        m.hukou_address LIKE '%柞木村委会%'
        OR (m.application_id IN (818, 825, 831, 835, 837, 847, 848, 850)
            AND m.is_applicant
            AND COALESCE(m.hukou_address, '') = '')
        OR (m.application_id IN (836, 840, 843, 845)
            AND m.is_applicant
            AND COALESCE(m.hukou_address, '') LIKE '%榆树村委会林口县%')
       )
   AND (m.hukou_address IS DISTINCT FROM t.full_address
        OR m.hukou_province IS DISTINCT FROM '黑龙江省'
        OR m.hukou_city IS DISTINCT FROM '牡丹江市'
        OR m.hukou_district IS DISTINCT FROM '林口县'
        OR m.hukou_town IS DISTINCT FROM '柳树镇');

-- 修复后断言：白名单内全部申请的户籍村 ID 与全称一致，否则整体回滚。
DO $$
DECLARE
    bad_count integer;
BEGIN
    SELECT count(*) INTO bad_count
      FROM nc_biz_applications a
      JOIN (VALUES
            (48, 910483), (49, 910483), (50, 910483), (51, 910483),
            (53, 910474), (54, 910479),
            (55, 910476), (56, 910476), (57, 910476),
            (58, 910472),
            (62, 910477), (91, 910477),
            (96, 910478),
            (106, 910480),
            (115, 910476), (116, 910476),
            (819, 910481),
            (818, 910475), (825, 910471), (831, 910479), (835, 910477),
            (837, 910474), (847, 910483), (848, 910483), (850, 910477),
            (836, 910478), (840, 910478), (843, 910478), (845, 910478)
           ) AS f(app_id, village_id) ON a.id = f.app_id
      JOIN nc_regions_villages v ON v.id = f.village_id
     WHERE a.hukou_village_id IS DISTINCT FROM f.village_id
        OR a.hukou_address IS DISTINCT FROM ('黑龙江省牡丹江市林口县柳树镇' || v.village_name)
        OR a.hukou_city_id IS DISTINCT FROM 10
        OR a.hukou_county_id IS DISTINCT FROM 1098
        OR a.hukou_town_id IS DISTINCT FROM 11197;

    IF bad_count > 0 THEN
        RAISE EXCEPTION '029 户籍修复后校验失败：% 条申请未落到目标村，事务已回滚', bad_count;
    END IF;
END $$;

-- ── 登记（deploy/database/README.md §1.1 约定） ──────────────────────────────

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('029_fix_hukou_zhumu_default.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
