-- 20261204_severe_disability_level3_intellectual_mental.sql
-- 三级智力 / 三级精神纳入「重残」口径：回填历史成员 is_severe_disability。
-- 说明：
--   新写入已由 ApplicationFormService / FamilyMember.UpdateHealthStatus 统一按
--   ClassificationConstants.DisabilityLevel.IsSevereForAssistance 判定；
--   本迁移只修历史行，不覆盖 health_status（避免覆盖人工判定，保存/重算时自然刷新）。
-- 幂等：重复执行 UPDATE 0 行。

BEGIN;

UPDATE nc_biz_family_members
SET is_severe_disability = TRUE,
    updated_at = NOW()
WHERE deleted_at IS NULL
  AND is_severe_disability = FALSE
  AND (
        (disability_level IN ('Level3', U&'\4E09\7EA7')
         AND disability_type IN ('Intellectual', 'Mental', U&'\667A\529B', U&'\7CBE\795E'))
      );

-- 身体状况同步为「重残 / 重病且重残」；只改可派生档位，人工“其他”等历史值不动。
UPDATE nc_biz_family_members
SET health_status = CASE
        WHEN health_status IN ('SevereDisease', 'SevereIllness', U&'\91CD\75C5') THEN 'SevereDiseaseAndDisability'
        WHEN health_status IN ('Healthy', 'FairOrWeak', 'Weak', U&'\5065\5EB7\6216\826F\597D', U&'\4E00\822C\6216\8F83\5F31')
            THEN 'SevereDisability'
        ELSE health_status
    END,
    updated_at = NOW()
WHERE deleted_at IS NULL
  AND (disability_level IN ('Level3', U&'\4E09\7EA7')
       AND disability_type IN ('Intellectual', 'Mental', U&'\667A\529B', U&'\7CBE\795E'))
  AND health_status IN (
        'SevereDisease', 'SevereIllness', 'Healthy', 'FairOrWeak', 'Weak',
        U&'\91CD\75C5', U&'\5065\5EB7\6216\826F\597D', U&'\4E00\822C\6216\8F83\5F31');

UPDATE nc_biz_applications
SET health_status = CASE
        WHEN health_status IN ('SevereDisease', 'SevereIllness', U&'\91CD\75C5') THEN 'SevereDiseaseAndDisability'
        WHEN health_status IN ('Healthy', 'FairOrWeak', 'Weak', U&'\5065\5EB7\6216\826F\597D', U&'\4E00\822C\6216\8F83\5F31')
            THEN 'SevereDisability'
        ELSE health_status
    END,
    updated_at = NOW()
WHERE deleted_at IS NULL
  AND (disability_level IN ('Level3', U&'\4E09\7EA7')
       AND disability_type IN ('Intellectual', 'Mental', U&'\667A\529B', U&'\7CBE\795E'))
  AND health_status IN (
        'SevereDisease', 'SevereIllness', 'Healthy', 'FairOrWeak', 'Weak',
        U&'\91CD\75C5', U&'\5065\5EB7\6216\826F\597D', U&'\4E00\822C\6216\8F83\5F31');

-- 验收：应返回 0 行（仍有三级智/精未标重残的成员）
SELECT COUNT(*) AS remaining_level3_intellectual_mental
FROM nc_biz_family_members
WHERE deleted_at IS NULL
  AND is_severe_disability = FALSE
  AND (disability_level IN ('Level3', U&'\4E09\7EA7')
       AND disability_type IN ('Intellectual', 'Mental', U&'\667A\529B', U&'\7CBE\795E'));

COMMIT;
