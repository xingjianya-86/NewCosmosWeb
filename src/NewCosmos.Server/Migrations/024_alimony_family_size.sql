-- 计赡养费人口（独立于申请表家庭人口，作为年赡养费乘数；为空回退 family_size）
-- 共享库 nc_biz_applications 增加可空列，历史数据不回填（为空时按申请表家庭人口回退，与原口径一致）。
-- 桌面端镜像迁移：NewCosmosCode/docs/migrations/20261215_alimony_family_size.sql
BEGIN;

ALTER TABLE nc_biz_applications
    ADD COLUMN IF NOT EXISTS alimony_family_size INTEGER;

COMMENT ON COLUMN nc_biz_applications.alimony_family_size
    IS '计赡养费人口（赡养费乘数；为空回退 family_size）';

-- 自登记（deploy/database/README.md §1.1 约定：登记写在迁移文件里，执行器代记不可靠）
INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('024_alimony_family_size.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
