using NewCosmos.Services.Domain.ArchiveManagement;
using NewCosmos.Services.Domain.SpecialApproval;

namespace NewCosmos.Server.Services;

/// <summary>
/// Web 端一事一议字段适配：共享 ArchiveFieldBuilder 只认 <see cref="IArchiveSpecialApprovalFieldsProvider"/>，
/// 本轮映射用 Web Core 的 <see cref="ISpecialApprovalService"/>（与桌面 ISpecialApprovalFormService 语义对齐）。
/// </summary>
public sealed class ArchiveSpecialApprovalFieldsProvider(ISpecialApprovalService service)
    : IArchiveSpecialApprovalFieldsProvider
{
    public async Task<ArchiveSpecialApprovalFields?> GetByApplicationIdAsync(
        long applicationId,
        CancellationToken ct = default)
    {
        var result = await service.GetByApplicationIdAsync(applicationId, ct);
        if (result.IsFailure || result.Value is null)
        {
            return null;
        }

        var record = result.Value;
        return new ArchiveSpecialApprovalFields(
            record.BasicSituation,
            record.SpecialMatters,
            record.AuditResult,
            record.ReportUnit);
    }
}
