-- 20261129 批次C：字典 key / 词表残留清洗（关系列中文残留、性别英文裸码、临时救助户籍词表）
--
-- 背景：字典类字段的统一存储口径是 item_key（英文，权威见 nc_dict_items），展示口径是
--       item_value（中文），两者唯一换算点在 Core DictValueMapper（2026-11-28 字典字段值
--       统一规划）。存量里仍有三类残留，会让展示出口出现「英文裸 key」或「一列两套词表」：
--         ① nc_biz_family_members.relationship_to_head 中文残留（008 跑过仍中英混存）
--         ② nc_biz_family_members / nc_biz_applications.gender 的 Male/Female 裸码
--         ③ nc_biz_temp_relief_applications.hukou_type 的 Rural/Urban（列内其余为 农村/城镇）
--
-- 范围与预期行数（**2026-11-29 主会话复核实测**，执行前可再跑同条件 SELECT 复核；
-- 审计原报的「关系列中文残留 37 行」经复核**不成立**，已按实测改写）：
--   nc_biz_family_members.relationship_to_head      **0 行中文残留** —— 全量含软删只有
--       Head 87 / 空 53 / Son 80 / Daughter 70 / Spouse 60，全是字典 key；
--       ① 段保留 008 同款条件仅作兜底（本环境命中 0 行）
--   nc_biz_family_members.gender                     2 行 Male/Female（活档 1）
--   nc_biz_applications.gender                       1 行 'Male'
--   nc_biz_temp_relief_applications.hukou_type       1 行 'Rural'
--   nc_biz_death_records.relationship_to_head        **0 行**（实测 Spouse 2 / Head 12 / 空 1）
--
-- 前置（本批已改代码，缺一不可；改库前先改代码，否则出口会把中文变英文）：
--   · 月报 Core：MonthlyReportService(SpecialDetail) 的 MapMaritalStatus/MapHukouType/
--     MapApplicationReason/MapEthnicity/MapFamilyRelationship 全部收口到 DictValueMapper，
--     新增 MapGender（性别不再直传裸码）
--   · 申请详情 ApplicationQueryService：HukouType/Gender/Ethnicity/ApplicationReason 与
--     成员 Gender 出口就地转中文（与既有 Relation/HealthStatus/EmploymentStatus 同法）
--   · 大学生可关联成员 CollegeStudentEndpoints：Gender 过 DictValueMapper、新增 MemberCategoryText
--   · 近亲属备案 NearRelativeEndpoints：新增 GenderText；银行流水 BankFlowEndpoints：新增 RelationshipText
--   · 导入库家庭详情展示出口统一走 Core DictImportedFamilyDetail.Normalize
--     （GET /archives/imported、导入库证明文书）
--
-- 说明（③ 段是**词表归一**，不是修 bug）：临时救助的 hukou_type 读取方
--   TempReliefConstants.ResolveSubsistenceStandardType 与 TempReliefConstants.IsRuralHukou
--   都是「农村/Rural → 农村、城镇|城市/Urban → 城镇」双词表兼容，改前改后判定完全等价；
--   目的只是让这一列不再中英混存。
--
-- ① 段已裁掉「'共同生活成员' → Head/Other」那条 UPDATE（2026-11-29 主会话复核）：
--   它是 member_category 显示值误入关系列的**语义判断**（按 is_applicant 分流），
--   而实测该值在本库 **0 行** —— 目标数据不存在，业务判断无从验证，留着只会误导后来人。
--   若将来真出现该脏值，应先查清真实关系再单独出迁移，不要在通用清洗里拍脑袋。
--
-- 备份（先建备份表，再 UPDATE）：
--   nc_sys_dictfix_members_bak_20261129（nc_biz_family_members）
--   nc_sys_dictfix_apps_bak_20261129    （nc_biz_applications）
--   nc_sys_dictfix_death_bak_20261129   （nc_biz_death_records）
--   nc_sys_dictfix_temp_bak_20261129    （nc_biz_temp_relief_applications）
-- 幂等：CREATE TABLE IF NOT EXISTS（备份表只建一次、保留执行前快照）+ 条件命中才 UPDATE，
--       重复执行 UPDATE 影响 0 行。
-- 登记：文件末尾写 nc_sys_web_migrations（见 deploy/database/README.md §1.1 约定）。

BEGIN;

-- ── 备份（执行前快照；命中条件与下方 UPDATE 完全一致） ─────────────────────

CREATE TABLE IF NOT EXISTS nc_sys_dictfix_members_bak_20261129 AS
    SELECT * FROM nc_biz_family_members
     WHERE relationship_to_head IN ('本人/户主', '本人', '户主', '共同生活成员')
        OR gender IN ('Male', 'Female');

COMMENT ON TABLE nc_sys_dictfix_members_bak_20261129 IS
  '[备份] 20261129 批次C 字典词表清洗前快照（nc_biz_family_members）';

CREATE TABLE IF NOT EXISTS nc_sys_dictfix_apps_bak_20261129 AS
    SELECT * FROM nc_biz_applications
     WHERE gender IN ('Male', 'Female');

COMMENT ON TABLE nc_sys_dictfix_apps_bak_20261129 IS
  '[备份] 20261129 批次C 字典词表清洗前快照（nc_biz_applications.gender）';

CREATE TABLE IF NOT EXISTS nc_sys_dictfix_death_bak_20261129 AS
    SELECT * FROM nc_biz_death_records
     WHERE relationship_to_head IN ('本人/户主', '本人', '户主');

COMMENT ON TABLE nc_sys_dictfix_death_bak_20261129 IS
  '[备份] 20261129 批次C 字典词表清洗前快照（nc_biz_death_records.relationship_to_head）';

CREATE TABLE IF NOT EXISTS nc_sys_dictfix_temp_bak_20261129 AS
    SELECT * FROM nc_biz_temp_relief_applications
     WHERE hukou_type IN ('Rural', 'Urban');

COMMENT ON TABLE nc_sys_dictfix_temp_bak_20261129 IS
  '[备份] 20261129 批次C 字典词表清洗前快照（nc_biz_temp_relief_applications.hukou_type）';

-- ── ① 家庭关系列 → FamilyRelationships.item_key ───────────────────────────
-- 与 008 同款条件（008 之后仍有新写入的中文残留），两套值的读取方（MonthlyReportService、
-- DynamicManagementRecordService 的户主判定、DictValueMapper.ToFormRelationship）都已双词表兼容。

UPDATE nc_biz_family_members
   SET relationship_to_head = 'Head'
 WHERE relationship_to_head IN ('本人/户主', '本人', '户主');

UPDATE nc_biz_death_records
   SET relationship_to_head = 'Head'
 WHERE relationship_to_head IN ('本人/户主', '本人', '户主');

-- ── ② 性别英文裸码 → 中文（表单/展示统一中文，唯一换算点 DictValueMapper.ToFormGender） ──

UPDATE nc_biz_family_members SET gender = '男' WHERE gender = 'Male';
UPDATE nc_biz_family_members SET gender = '女' WHERE gender = 'Female';
UPDATE nc_biz_applications SET gender = '男' WHERE gender = 'Male';
UPDATE nc_biz_applications SET gender = '女' WHERE gender = 'Female';

-- ── ③ 临时救助户籍快照词表归一（读取方双词表兼容，改前改后判定等价） ──────

UPDATE nc_biz_temp_relief_applications SET hukou_type = '农村' WHERE hukou_type = 'Rural';
UPDATE nc_biz_temp_relief_applications SET hukou_type = '城镇' WHERE hukou_type = 'Urban';

-- ── 登记（deploy/database/README.md §1.1 约定） ───────────────────────────

INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('015_dict_key_display_cleanup.sql', 'migrate')
ON CONFLICT (file_name) DO NOTHING;

COMMIT;
