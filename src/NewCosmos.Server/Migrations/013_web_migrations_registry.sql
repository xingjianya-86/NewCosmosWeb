-- 20261129 NewCosmosWeb 侧迁移登记表
--
-- 为什么需要第二张登记表（而不是共用桌面的 nc_sys_migrations）：
--   * nc_sys_migrations 只对账 NewCosmosCode\docs\migrations\*.sql（deploy\check_migrations.ps1）。
--     它会把「登记表有、docs/migrations 没有」的行当**孤儿**黄字报出来 ——
--     把 Web 的 001~012 塞进去只会制造假警报，反而让对账更不平。
--   * 两个仓库共享同一个 new_cosmos 库，但迁移各存一套：
--       Web  : src/NewCosmos.Server/Migrations/001~013.sql
--       桌面 : NewCosmosCode\docs\migrations\YYYYMMDD_*.sql
--     其中 002/003/005/006 与桌面 20261126_elderly_certification / 20261126_elderly_info_change /
--     20261112_ai_judgment_cache / 20261127_remote_assistance 是**同一件事的两份拷贝**，
--     登记两遍就是重复计数。
--   * 生产 NC_AUTO_MIGRATE=0（/srv/newcosmos/server/server.env），DatabaseMigrator 不运行，
--     迁移一律手工 psql -f 执行 → 登记必须由迁移文件自己写，执行器代记不可靠。
--
-- 约定：**每个新 Web 迁移的 SQL 末尾追加**
--   INSERT INTO nc_sys_web_migrations (file_name, applied_by)
--   VALUES ('0NN_xxx.sql', 'migrate') ON CONFLICT (file_name) DO NOTHING;
-- 对账：见 deploy/database/README.md 的「迁移登记对账」一节。
--
-- 本文件回填 001~013 全部历史迁移（幂等，可重复执行）。

BEGIN;

CREATE TABLE IF NOT EXISTS nc_sys_web_migrations (
    id         serial PRIMARY KEY,
    file_name  varchar(200) NOT NULL UNIQUE,
    applied_at timestamptz NOT NULL DEFAULT now(),
    applied_by varchar(100)
);

COMMENT ON TABLE nc_sys_web_migrations IS
  '[系统] NewCosmosWeb 仓库 Migrations/*.sql 执行登记 - 与桌面 nc_sys_migrations 分开，勿混用';

INSERT INTO nc_sys_web_migrations (file_name, applied_by) VALUES
    ('001_printer_binding.sql',                        'backfill'),
    ('002_elderly_certification.sql',                  'backfill'),
    ('003_elderly_info_change.sql',                    'backfill'),
    ('004_device_capabilities.sql',                    'backfill'),
    ('005_ai_judgment_cache.sql',                      'backfill'),
    ('006_remote_assistance.sql',                      'backfill'),
    ('007_dict_value_cleanup.sql',                     'backfill'),
    ('008_relationship_cleanup.sql',                   'backfill'),
    ('009_other_difficulty_relationship_cleanup.sql',  'backfill'),
    ('010_template_change_notice_categories.sql',      'backfill'),
    ('011_economic_review_snapshots.sql',              'backfill'),
    ('012_change_category_cleanup.sql',                'backfill'),
    ('013_web_migrations_registry.sql',                'backfill')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
