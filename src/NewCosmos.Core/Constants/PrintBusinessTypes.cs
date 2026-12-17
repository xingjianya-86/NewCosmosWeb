namespace NewCosmos.Constants;

/// <summary>
/// 打印业务类型（PrintNavigationData.BusinessType / PrintQueueService.PrintJobRequest.BusinessType /
/// PrintExecuteService.PrintPermissionMap 的键）。此前 30+ 处字面量散落（"FamilyApplication"/"Recovery"/…），
/// 改名即静默失效（权限映射、留痕归类、档案分类解析全依赖这些键）——统一从本类引用。
/// 注：已有专属常量的域继续用其自身常量（TempReliefConstants.BusinessType / NearRelativeConstants.BusinessType），
/// 二者值必须与本类一致。
/// </summary>
public static class PrintBusinessTypes
{
    /// <summary>救助申请家庭档案（低保/边缘/特困等五类通用档案）</summary>
    public const string FamilyApplication = "FamilyApplication";

    /// <summary>后补追缴（追缴资金办理单）</summary>
    public const string Recovery = "Recovery";

    /// <summary>高龄津贴（登记/停发/复核文书）</summary>
    public const string ElderlyBenefits = "ElderlyBenefits";

    /// <summary>家庭经济状况核对（快速核查授权承诺书等）</summary>
    public const string AssetVerification = "AssetVerification";

    /// <summary>核对月报表</summary>
    public const string AssetVerificationMonthlyReport = "AssetVerificationMonthlyReport";

    /// <summary>低收入人口救助帮扶 · 救助月报表（表单批量打印/预览/保存）</summary>
    public const string SocialAssistanceMonthlyReport = "SocialAssistanceMonthlyReport";

    /// <summary>低收入证明（证明类文书留痕归类）</summary>
    public const string LowIncomeProof = "LowIncomeProof";

    /// <summary>死亡情况说明</summary>
    public const string DeathStatement = "DeathStatement";

    /// <summary>动态管理记录（变更/复核历史留痕原样补打）</summary>
    public const string DynamicRecord = "DynamicRecord";

    /// <summary>临时救助（与 TempReliefConstants.BusinessType 同值）</summary>
    public const string TempRelief = "TempRelief";

    /// <summary>近亲属备案（与 NearRelativeConstants.BusinessType 同值）</summary>
    public const string NearRelative = "NearRelative";

    /// <summary>档案照片（照片打印/补传留痕）</summary>
    public const string ArchivePhoto = "ArchivePhoto";

    /// <summary>每月公示名单（批量保存公示文件留痕）</summary>
    public const string Publicity = "Publicity";

    /// <summary>经济复核（档案制作中心的复核装配上下文）</summary>
    public const string EconomicReview = "EconomicReview";

    /// <summary>政务值班表（值班管理导出/打印留痕）</summary>
    public const string Duty = "Duty";

    /// <summary>
    /// 打印中继（Rust 期写入，`job_kind in relay_render/relay_print/relay_pdf`）。
    /// <para>**Rust 项目已废弃、C# 为唯一权威**，Web 不生产这类任务，生产库仅存量 2 条
    /// （均 Completed，最后一条 2026-11-24）。登记此常量的目的是让历史行有具名可指 ——
    /// 权限侧据此**显式拒绝**，而不是落到「未登记类型退化为任一打印权限」的放宽路径
    ///（见 <c>PrintJobEndpoints.RequireJobPermissionAsync</c>）。</para>
    /// </summary>
    public const string PrintRelay = "PrintRelay";
}
