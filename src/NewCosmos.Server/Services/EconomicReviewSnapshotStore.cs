using System.Text.Json;
using NewCosmos.Constants;
using NewCosmos.Models.Results;
using NewCosmos.Server.Contracts;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;

namespace NewCosmos.Server.Services;

/// <summary>
/// 经济复核「覆写前旧值」快照存储（表 <c>nc_sys_economic_review_snapshots</c>，
/// Schema 见 <c>Resources/Schema/system_economic_review/database.yaml</c>）。
/// </summary>
/// <para>
/// 为什么必须落库而不是只在页面里抓：Step5 分类判定会覆写
/// <c>classification_result</c> / <c>total_guarantee_amount</c>，而 Core 的 <c>needRebuild</c>
/// 要拿「覆写前」的值比较。页面内抓快照的话，用户刷新一次就重抓到「覆写后」的值 →
/// <c>needRebuild</c> 恒判「无变化」→ 该停旧建新的不停（与桌面 <c>_entryApplicationSnapshot</c>
/// 同语义，桌面是向导入口一次性固化）。
/// </para>
/// <para>
/// 生命周期：进入 Review 模式（首个 snapshot 请求）固化 → 用户改经济/跑分类判定 →
/// 提交复核由 Core 比较完成 → 清除该行。行存在 = 本档案有一笔进行中的复核；
/// 重复进入复核**不重新固化**（否则会把覆写后的值当成旧值）。
/// </para>
public sealed class EconomicReviewSnapshotStore(
    IDatabaseService database,
    ILoggerService logger)
{
    private const string TableName = "nc_sys_economic_review_snapshots";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>读取已固化的快照；无则返回 null（调用方据此决定是否新抓）。</summary>
    public async Task<Result<EconomicReviewSnapshotDto?>> FindAsync(
        long applicationId, CancellationToken ct = default)
    {
        var result = await database.QuerySingleAsync<string>(
            $"SELECT snapshot FROM {TableName} WHERE application_id = $1",
            ct,
            applicationId);

        if (result.IsFailure)
        {
            return Result.Failure<EconomicReviewSnapshotDto?>(
                result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                result.Message ?? "读取经济复核旧值快照失败");
        }

        var json = result.Value;
        if (string.IsNullOrWhiteSpace(json))
        {
            return Result.Success<EconomicReviewSnapshotDto?>(null);
        }

        try
        {
            return Result.Success<EconomicReviewSnapshotDto?>(
                JsonSerializer.Deserialize<EconomicReviewSnapshotDto>(json, JsonOptions));
        }
        catch (JsonException ex)
        {
            logger.Warn($"经济复核旧值快照反序列化失败，按无快照处理: Id={applicationId}, {ex.Message}");
            return Result.Success<EconomicReviewSnapshotDto?>(null);
        }
    }

    /// <summary>固化快照（同档案覆盖）。</summary>
    public async Task<Result> SaveAsync(
        long applicationId, EconomicReviewSnapshotDto snapshot, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        var result = await database.ExecuteNonQueryAsync(
            $@"INSERT INTO {TableName} (application_id, snapshot, created_at, updated_at)
               VALUES ($1, $2::jsonb, NOW(), NOW())
               ON CONFLICT (application_id) DO UPDATE
               SET snapshot = EXCLUDED.snapshot, updated_at = NOW()",
            ct,
            applicationId,
            json);

        if (result.IsFailure)
        {
            logger.Error($"经济复核旧值快照写入失败: Id={applicationId}, {result.Message}");
            return Result.Failure(
                result.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                result.Message ?? "保存经济复核旧值快照失败");
        }

        return Result.Success();
    }

    /// <summary>复核提交成功后清除，下次复核重新固化。</summary>
    public async Task<Result> ClearAsync(long applicationId, CancellationToken ct = default)
    {
        var result = await database.ExecuteNonQueryAsync(
            $"DELETE FROM {TableName} WHERE application_id = $1",
            ct,
            applicationId);

        if (result.IsFailure)
        {
            // 清除失败不阻断复核结果：残留快照会被下次进入复核时覆盖。
            logger.Warn($"经济复核旧值快照清除失败: Id={applicationId}, {result.Message}");
        }

        return Result.Success();
    }
}
