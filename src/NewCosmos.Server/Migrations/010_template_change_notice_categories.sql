-- 20261128 模板分类修正：档案_变更告知书 移除「新增」操作位
--
-- 背景：模板 241 的 categories 挂了「新增」，而补全/正常新增档的分类集
--       = [classification, 新增]（ArchiveCategoryResolver.GetRecordCategories），
--       模板查询是 `categories && $1`（任一命中即入选）→ 新增档混入变更告知书。
--
-- 依据：ArchiveCategoryResolver 注释明确「档案_变更告知书等停保文书靠自己的停保码命中」，
--       即设计上它就不该挂「新增」。三条合法路径均不依赖「新增」：
--         ① 停保档      → Ineligible / RuralIncomeExceeded 等停保码命中
--         ② 变动流程    → operationOverride → DocumentOperationCategories 含「档案_变更告知书」
--         ③ 补打中心    → GetReprintDomainCategories 含 DocumentOperationCategories
--       桌面端 NewCosmosCode 的 TemplateService 同为 `categories && $1`、
--       ArchiveCategoryResolver 与 Core 逐字一致，本修复对桌面端是同一 bug 的修复。
--
-- 幂等：条件命中才 UPDATE，重复执行影响 0 行。
-- 备份：nc_sys_template_bak_20261128

BEGIN;

UPDATE nc_biz_templates
SET categories = array_remove(categories, '新增'),
    updated_at = NOW()
WHERE id = 241
  AND '新增' = ANY(categories);

COMMIT;
