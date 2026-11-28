-- 20261129 经济复核「覆写前旧值」快照表
--
-- 为什么必须落库：Step5 分类判定会覆写 classification_result / total_guarantee_amount，
-- 而 Core ExecuteEconomicReviewAsync 的 needRebuild 要拿「覆写前」的值比较。
-- 只在页面内存里抓快照的话，用户刷新一次就重抓到「覆写后」的值 → needRebuild 恒判「无变化」
-- → 该停旧建新的不停（与桌面 _entryApplicationSnapshot 同语义）。
--
-- 生命周期：进入 Review 模式（首个 snapshot 请求）固化 → 用户改经济/跑分类判定 →
--           提交复核由 Core 比较完成 → DELETE 该行；重复进入复核不重新固化。
--
-- Schema 权威：src/NewCosmos.Server/Resources/Schema/system_economic_review/database.yaml
-- 幂等：IF NOT EXISTS，可重复执行。
-- 备份：本表为新建表，无存量数据需要备份。

BEGIN;

CREATE TABLE IF NOT EXISTS nc_sys_economic_review_snapshots (
    application_id BIGINT PRIMARY KEY,
    snapshot       JSONB       NOT NULL,
    created_at     TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at     TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

COMMENT ON TABLE nc_sys_economic_review_snapshots IS
  '[系统] 经济复核旧值快照 - application_id 一行；进入 Review 模式时固化，提交复核后删除';

COMMIT;
