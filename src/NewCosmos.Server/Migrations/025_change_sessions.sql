-- 家庭信息修正/编辑家庭信息入口快照与变更会话（Web 迁移 025）
-- 同一旧档同一模式仅允许一个 Open 会话；普通保存成功后刷新快照并 version+1。
BEGIN;

CREATE TABLE IF NOT EXISTS nc_sys_change_sessions (
    id bigserial PRIMARY KEY,
    source_application_id bigint NOT NULL,
    mode character varying(50) NOT NULL,
    status character varying(20) NOT NULL DEFAULT 'Open',
    working_application_id bigint NULL,
    source_version timestamp with time zone NULL,
    snapshot jsonb NOT NULL DEFAULT '{}'::jsonb,
    version integer NOT NULL DEFAULT 1,
    request_id character varying(100) NULL,
    created_by character varying(100) NULL,
    updated_by character varying(100) NULL,
    created_at timestamp with time zone NOT NULL DEFAULT NOW(),
    updated_at timestamp with time zone NOT NULL DEFAULT NOW(),
    expires_at timestamp with time zone NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_change_sessions_open
    ON nc_sys_change_sessions (source_application_id, mode)
    WHERE status = 'Open';

CREATE INDEX IF NOT EXISTS idx_change_sessions_source
    ON nc_sys_change_sessions (source_application_id, mode, created_at);

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('025_change_sessions.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
