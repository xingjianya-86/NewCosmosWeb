-- 工作草稿显式标记（Web 迁移 026）
-- 复核/成员变更工作草稿统一标记 is_working_draft=TRUE，定稿或丢弃时复位；
-- 部分唯一索引保证同一旧档同一链类型只存在一个未删除工作草稿。
BEGIN;

ALTER TABLE nc_biz_applications
    ADD COLUMN IF NOT EXISTS is_working_draft BOOLEAN NOT NULL DEFAULT FALSE;

-- 历史遗留工作草稿回填：旧档子档 + Draft + 复核/成员变更链类型。
UPDATE nc_biz_applications
SET is_working_draft = TRUE
WHERE original_application_id IS NOT NULL
  AND status = 'Draft'
  AND deleted_at IS NULL
  AND chain_type IN ('CategoryRebuild', 'MemberChange')
  AND is_working_draft = FALSE
  AND id IN (
      SELECT MAX(id)
      FROM nc_biz_applications
      WHERE original_application_id IS NOT NULL
        AND status = 'Draft'
        AND deleted_at IS NULL
        AND chain_type IN ('CategoryRebuild', 'MemberChange')
      GROUP BY original_application_id, chain_type
  );

-- 同旧档同链类型多出的历史草稿软删，避免唯一索引冲突（保留最新一条）。
UPDATE nc_biz_applications a
SET deleted_at = NOW(), updated_at = NOW()
WHERE a.original_application_id IS NOT NULL
  AND a.status = 'Draft'
  AND a.deleted_at IS NULL
  AND a.chain_type IN ('CategoryRebuild', 'MemberChange')
  AND a.is_working_draft = FALSE
  AND EXISTS (
      SELECT 1 FROM nc_biz_applications b
      WHERE b.original_application_id = a.original_application_id
        AND b.chain_type = a.chain_type
        AND b.status = 'Draft'
        AND b.deleted_at IS NULL
        AND b.is_working_draft = TRUE
  );

CREATE UNIQUE INDEX IF NOT EXISTS uq_applications_working_draft
    ON nc_biz_applications (original_application_id, chain_type)
    WHERE is_working_draft AND deleted_at IS NULL;

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('026_working_draft_flag.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
