using System.Text.Json;
using NewCosmos.Constants;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Server.Contracts;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;

namespace NewCosmos.Server.Services;

/// <summary>
/// 变更入口会话与快照持久化存储（表 <c>nc_sys_change_sessions</c>）。
/// 用于家庭信息修正 / 编辑家庭信息等原地保存入口：
/// 进入页面固化快照、普通保存成功后刷新快照并递增版本、转入成员变更成功后关闭会话。
/// </summary>
public sealed class ChangeEntrySessionStore(
    IDatabaseService database,
    ILoggerService logger)
{
    private const string TableName = "nc_sys_change_sessions";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public sealed class ChangeSessionRow
    {
        public long Id { get; set; }
        public int Version { get; set; }
        public DateTime? SourceVersion { get; set; }
        public string Snapshot { get; set; } = "{}";
    }

    /// <summary>入口固化/复用：同一旧档同一模式只有一个 Open 会话。</summary>
    public async Task<Result<ChangeSessionRow>> EnsureOpenAsync(
        Application application, string mode, string operatorName, CancellationToken ct = default)
    {
        var existing = await database.QuerySingleAsync<ChangeSessionRow>(
            $@"SELECT id, version, source_version, snapshot::text AS snapshot
               FROM {TableName}
               WHERE source_application_id = $1 AND mode = $2 AND status = 'Open'
               ORDER BY id DESC LIMIT 1",
            ct,
            application.Id,
            mode);

        if (existing.IsFailure)
        {
            return Result.Failure<ChangeSessionRow>(
                existing.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                existing.Message ?? "查询变更会话失败");
        }

        var snapshotJson = SerializeSnapshot(application);
        if (existing.Value is { Id: > 0 } row)
        {
            // 同一版本直接复用原入口快照；旧档版本变化则刷新为当前状态，版本号 +1。
            if (row.SourceVersion is { } sv && sv == application.UpdatedAt)
            {
                return Result.Success(row);
            }

            var refreshed = await database.QuerySingleAsync<ChangeSessionRow>(
                $@"UPDATE {TableName}
                   SET source_version = $2, snapshot = $3::jsonb, version = version + 1,
                       updated_by = $4, updated_at = NOW()
                   WHERE id = $1
                   RETURNING id, version, source_version, snapshot::text AS snapshot",
                ct,
                row.Id,
                application.UpdatedAt,
                snapshotJson,
                operatorName);
            if (refreshed.IsFailure || refreshed.Value is null)
            {
                return Result.Failure<ChangeSessionRow>(
                    refreshed.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                    refreshed.Message ?? "刷新变更会话失败");
            }
            return Result.Success(refreshed.Value);
        }

        var inserted = await database.QuerySingleAsync<ChangeSessionRow>(
            $@"INSERT INTO {TableName}
                   (source_application_id, mode, status, source_version, snapshot, version,
                    created_by, updated_by, created_at, updated_at)
               VALUES ($1, $2, 'Open', $3, $4::jsonb, 1, $5, $5, NOW(), NOW())
               RETURNING id, version, source_version, snapshot::text AS snapshot",
            ct,
            application.Id,
            mode,
            application.UpdatedAt,
            snapshotJson,
            operatorName);

        if (inserted.IsFailure || inserted.Value is null)
        {
            return Result.Failure<ChangeSessionRow>(
                inserted.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                inserted.Message ?? "创建变更会话失败");
        }
        return Result.Success(inserted.Value);
    }

    /// <summary>普通保存成功后刷新快照为保存后的最新旧档状态，并递增版本号。</summary>
    public async Task<Result> RefreshAfterSaveAsync(
        Application application, string mode, string operatorName, CancellationToken ct = default)
    {
        var snapshotJson = SerializeSnapshot(application);
        var updated = await database.ExecuteNonQueryAsync(
            $@"UPDATE {TableName}
               SET source_version = $2, snapshot = $3::jsonb, version = version + 1,
                   updated_by = $4, updated_at = NOW()
               WHERE source_application_id = $1 AND mode = $5 AND status = 'Open'",
            ct,
            application.Id,
            application.UpdatedAt,
            snapshotJson,
            operatorName,
            mode);

        if (updated.IsFailure)
        {
            logger.Warn($"刷新变更会话快照失败: ApplicationId={application.Id}, Mode={mode}, {updated.Message}");
            return Result.Failure(
                updated.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                updated.Message ?? "刷新变更会话快照失败");
        }

        if (updated.Value > 0)
        {
            return Result.Success();
        }

        // 无 Open 会话（未走 GET 直接保存等异常入口）：补建一条已刷新快照的会话留痕。
        var inserted = await EnsureOpenAsync(application, mode, operatorName, ct);
        return inserted.IsFailure
            ? Result.Failure(inserted.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR, inserted.Message ?? "创建变更会话失败")
            : Result.Success();
    }

    /// <summary>关闭旧档相关 Open 会话（成员变更接管成功等）。mode 为 null 关闭所有入口模式。</summary>
    public async Task<Result> CloseOpenSessionsAsync(
        long sourceApplicationId, string? mode, string status, string? requestId,
        CancellationToken ct = default)
    {
        var result = await database.ExecuteNonQueryAsync(
            $@"UPDATE {TableName}
               SET status = $2, request_id = $3, updated_at = NOW()
               WHERE source_application_id = $1
                 AND status = 'Open'
                 AND ($4::text IS NULL OR mode = $4)",
            ct,
            sourceApplicationId,
            status,
            requestId,
            mode);
        if (result.IsFailure)
        {
            logger.Warn($"关闭变更会话失败: ApplicationId={sourceApplicationId}, Status={status}, {result.Message}");
            return Result.Failure(
                result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                result.Message ?? "关闭变更会话失败");
        }
        return Result.Success();
    }

    private static string SerializeSnapshot(Application app)
    {
        var dto = new ChangeEntrySnapshotDto(
            app.FamilySize,
            app.TotalFamilyIncome,
            app.PerCapitaIncome,
            app.TotalAnnualIncome,
            app.PerCapitaAnnualIncome,
            app.RigidExpenditure,
            app.TotalGuaranteeAmount,
            app.HouseholdMonthlyGuaranteeAmount,
            app.ClassifiedSubsidyAmount,
            app.CaregiverSubsidyAmount,
            app.ClassificationResult ?? string.Empty,
            app.IsEligible,
            app.WorkIncomeTotal,
            app.BusinessIncomeTotal,
            app.PropertyIncomeTotal,
            app.TransferIncomeTotal,
            app.OtherIncomeTotal,
            app.AlimonyIncome,
            app.LandIncomeTotal,
            app.SubsidyTotal,
            app.UpdatedAt);
        return JsonSerializer.Serialize(dto, JsonOptions);
    }
}

/// <summary>变更入口/保存后旧档业务快照（落库 JSON）。</summary>
public sealed record ChangeEntrySnapshotDto(
    int FamilySize,
    decimal TotalFamilyIncome,
    decimal PerCapitaIncome,
    decimal TotalAnnualIncome,
    decimal PerCapitaAnnualIncome,
    decimal RigidExpenditure,
    decimal TotalGuaranteeAmount,
    decimal HouseholdMonthlyGuaranteeAmount,
    decimal ClassifiedSubsidyAmount,
    decimal CaregiverSubsidyAmount,
    string Classification,
    bool IsEligible,
    decimal WorkIncomeTotal,
    decimal BusinessIncomeTotal,
    decimal PropertyIncomeTotal,
    decimal TransferIncomeTotal,
    decimal OtherIncomeTotal,
    decimal AlimonyIncome,
    decimal LandIncomeTotal,
    decimal SubsidyTotal,
    DateTime UpdatedAt);
