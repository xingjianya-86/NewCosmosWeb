using NewCosmos.Services.Domain.ChangeManagement;

namespace NewCosmos.Helpers;

/// <summary>
/// 导入库家庭详情（<see cref="ImportedFamilyDetail"/>）**展示值**归一。
/// <para>
/// 口径同 <see cref="DictValueMapper"/>：落库/接口统一为字典 <c>item_key</c>（英文），
/// 展示统一为 <c>item_value</c>（中文），换算只走 DictValueMapper，本类不自带任何 switch。
/// </para>
/// <para>
/// 为什么单独存在：ImportedFamilyDetail 定义在 <c>Services/Domain/ChangeManagement</c>
/// （本批次只读边界，未改动），而它的展示出口在别处（<c>GET /archives/imported</c>、
/// 导入库证明文书）。这里提供**唯一一处**就地归一入口，出口方调用一次即可，禁止各自拼映射。
/// </para>
/// <para>幂等：已是中文的值原样返回；<c>null</c>/<c>空白</c> 保持原样（不把 null 改成空串）。</para>
/// </summary>
public static class DictImportedFamilyDetail
{
    /// <summary>就地归一（同一实例可重复调用），返回同一个实例便于链式使用。</summary>
    public static ImportedFamilyDetail Normalize(ImportedFamilyDetail? detail)
    {
        if (detail is null)
        {
            return null!;
        }

        detail.HukouType = KeepNull(detail.HukouType, DictValueMapper.ToFormHukouType);
        // ApplyReason 在 ImportedFamilyDetail 上是非空 string，KeepNull 返回 string? → 回落到空串
        detail.ApplyReason = KeepNull(detail.ApplyReason, DictValueMapper.ToFormApplicationReason)
            ?? string.Empty;

        foreach (var member in detail.Members)
        {
            member.Relationship = KeepNull(member.Relationship, DictValueMapper.ToFormRelationship);
            member.Gender = KeepNull(member.Gender, DictValueMapper.ToFormGender);
            member.Ethnicity = KeepNull(member.Ethnicity, DictValueMapper.ToFormEthnicity);
            member.MaritalStatus = KeepNull(member.MaritalStatus, DictValueMapper.ToFormMaritalStatus);
            member.EducationLevel = KeepNull(member.EducationLevel, DictValueMapper.ToFormEducationLevel);
            member.PoliticalStatus = KeepNull(member.PoliticalStatus, DictValueMapper.ToFormPoliticalStatus);
            member.EmploymentStatus = KeepNull(member.EmploymentStatus, DictValueMapper.ToFormEmploymentStatus);
            member.DisabilityType = KeepNull(member.DisabilityType, DictValueMapper.ToFormDisabilityType);
            member.DisabilityLevel = KeepNull(member.DisabilityLevel, DictValueMapper.ToFormDisabilityLevel);
            member.HealthStatus = KeepNull(member.HealthStatus, DictValueMapper.ToFormHealthStatus);
        }

        return detail;
    }

    /// <summary>null / 空白原样保留，只对有值的字段做换算。</summary>
    private static string? KeepNull(string? value, Func<string, string> map)
        => string.IsNullOrWhiteSpace(value) ? value : map(value);
}
