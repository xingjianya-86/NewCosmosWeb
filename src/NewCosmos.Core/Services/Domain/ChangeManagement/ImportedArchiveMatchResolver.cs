using NewCosmos.Constants;
using NewCosmos.Helpers;

namespace NewCosmos.Services.Domain.ChangeManagement;

/// <summary>
/// 导入库记录与当前库已有档案的匹配规则（纯逻辑，便于单测）。
/// 同一身份证可能有多份历史档案（停旧建新），展示/建档拦截统一按这里的优先级择优：
/// 在享（Approved/Completed）&gt; 草稿（Draft）&gt; 已停保（Stopped）&gt; 其他。
/// </summary>
public static class ImportedArchiveMatchResolver
{
    /// <summary>身份证匹配键：去空格并统一末位校验码大写。</summary>
    public static string NormalizeIdCardKey(string? idCard)
        => (IdCardValidator.Normalize(idCard) ?? string.Empty).ToUpperInvariant();

    public static int Rank(string? status) => status switch
    {
        ApplicationStatusCodes.APPROVED or ApplicationStatusCodes.COMPLETED => 4,
        ApplicationStatusCodes.DRAFT => 3,
        ApplicationStatusCodes.STOPPED => 2,
        ApplicationStatusCodes.REFUSED => 1,
        _ => 0
    };

    /// <summary>按状态优先级 → 最近更新 → 最新 ID 选出一条匹配；无候选返回 null。</summary>
    public static ImportedArchiveMatch? PickBest(IEnumerable<ImportedArchiveMatch>? candidates)
        => candidates?
            .OrderByDescending(m => Rank(m.Status))
            .ThenByDescending(m => m.UpdatedAt)
            .ThenByDescending(m => m.ApplicationId)
            .FirstOrDefault();
}
