using NewCosmos.Helpers;
using NewCosmos.Services.Domain.ChangeManagement;
using Xunit;

namespace NewCosmos.Core.Tests;

/// <summary>
/// 导入库家庭详情展示值归一（DictImportedFamilyDetail.Normalize）。
/// 锁点：字典 key → 中文、已中文值幂等、null/空白保持原样（不把 null 改成空串）。
/// </summary>
public class DictImportedFamilyDetailTests
{
    [Fact]
    public void 空入参_返回空()
        => Assert.Null(DictImportedFamilyDetail.Normalize(null));

    [Fact]
    public void 户籍与申请原因_key转中文()
    {
        var detail = new ImportedFamilyDetail
        {
            HukouType = "Rural",
            ApplyReason = "Illness",
        };

        DictImportedFamilyDetail.Normalize(detail);

        Assert.Equal("农村户口", detail.HukouType);
        Assert.Equal("因病", detail.ApplyReason);
    }

    [Fact]
    public void 成员字典字段_key转中文()
    {
        var detail = new ImportedFamilyDetail();
        detail.Members.Add(new ImportedMemberDetail
        {
            Relationship = "Spouse",
            Gender = "Male",
            Ethnicity = "Han",
            MaritalStatus = "Widowed",
            EducationLevel = "Primary",
            PoliticalStatus = "Masses",
            EmploymentStatus = "Farming",
            DisabilityType = "Vision",
            DisabilityLevel = "Level1",
            HealthStatus = "SevereIllness",
        });

        DictImportedFamilyDetail.Normalize(detail);

        var member = detail.Members[0];
        Assert.Equal("配偶", member.Relationship);
        Assert.Equal("男", member.Gender);
        Assert.Equal("汉族", member.Ethnicity);
        Assert.Equal("丧偶", member.MaritalStatus);
        Assert.Equal("小学", member.EducationLevel);
        Assert.Equal("群众", member.PoliticalStatus);
        Assert.Equal("务农", member.EmploymentStatus);
        Assert.Equal("视力", member.DisabilityType);
        Assert.Equal("一级", member.DisabilityLevel);
        Assert.Equal("重病", member.HealthStatus);
    }

    [Fact]
    public void 已中文值与未知中文值_幂等原样()
    {
        var detail = new ImportedFamilyDetail
        {
            HukouType = "农村户口",
            ApplyReason = "历史自定义原因",
        };
        detail.Members.Add(new ImportedMemberDetail
        {
            Relationship = "共同生活成员",
            Gender = "女",
        });

        DictImportedFamilyDetail.Normalize(detail);
        DictImportedFamilyDetail.Normalize(detail); // 第二次调用结果必须一致

        Assert.Equal("农村户口", detail.HukouType);
        Assert.Equal("历史自定义原因", detail.ApplyReason);
        Assert.Equal("共同生活成员", detail.Members[0].Relationship);
        Assert.Equal("女", detail.Members[0].Gender);
    }

    [Fact]
    public void 空白与null_保持原样不改成空串()
    {
        var detail = new ImportedFamilyDetail
        {
            HukouType = null,
            ApplyReason = "   ",
        };
        detail.Members.Add(new ImportedMemberDetail
        {
            Relationship = null,
            Gender = "",
            Ethnicity = null,
        });

        DictImportedFamilyDetail.Normalize(detail);

        Assert.Null(detail.HukouType);
        Assert.Equal("   ", detail.ApplyReason);
        Assert.Null(detail.Members[0].Relationship);
        Assert.Equal("", detail.Members[0].Gender);
        Assert.Null(detail.Members[0].Ethnicity);
    }

    /// <summary>收口后月报关系列与导入库详情走同一换算：未知 ASCII key 不再原样回显。</summary>
    [Fact]
    public void 未知ASCII关系键_退化为其他()
    {
        var detail = new ImportedFamilyDetail();
        detail.Members.Add(new ImportedMemberDetail { Relationship = "SomeNewKey" });

        DictImportedFamilyDetail.Normalize(detail);

        Assert.Equal("其他", detail.Members[0].Relationship);
    }
}
