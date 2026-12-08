using System.Net;
using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Requests;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;

namespace NewCosmos.Services.System;

/// <summary>
/// 村屯坐标批量回填（2026-12 水印三改）：用高德地理编码把 <c>nc_regions_villages.longitude/latitude</c>
/// 为空的行批量补录，让照片水印的「经纬度」稳定出现，不再逐张照片碰 Nominatim 的运气。
/// <para>
/// Key 只从环境变量 <c>NC_AMAP_KEY</c> 读取；未配置直接失败（不静默）。只有**村级精度**命中才回写
/// （乡镇/区县中心坐标写进村行会污染固定坐标口径）。按 <see cref="PhotoWatermarkConstants.AmapMinRequestIntervalMs"/>
/// 限速，已回写的行不再请求——可重复调用分批续跑。
/// </para>
/// </summary>
public sealed class VillageCoordinateBackfillService : BaseService
{
    protected override string ServiceName => "VillageCoordinateBackfillService";

    private readonly IDatabaseService _db;

    private static readonly HttpClient _httpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(PhotoWatermarkConstants.AmapGeocodeTimeoutSeconds)
        });
        client.Timeout = TimeSpan.FromSeconds(PhotoWatermarkConstants.AmapGeocodeTimeoutSeconds);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(PhotoWatermarkConstants.GeocodeUserAgent);
        return client;
    }

    public VillageCoordinateBackfillService(IDatabaseService db, ILoggerService logger) : base(logger)
    {
        _db = db;
    }

    /// <summary>
    /// 批量回填村屯坐标：scope=referenced（有档案引用）/ county（指定县）/ all（全部缺坐标）。
    /// 返回扫描/回写/未命中/失败计数；任何单条失败只记 Warn，不中断整批。
    /// </summary>
    public async Task<Result<VillageCoordinateBackfillResult>> BackfillAsync(
        VillageCoordinateBackfillRequest request, CancellationToken ct = default)
    {
        var key = AmapGeocoder.ResolveKey();
        if (key.Length == 0)
        {
            return Result.Failure<VillageCoordinateBackfillResult>(
                ErrorCodes.VALIDATION_FAILED,
                "未配置高德 Key（环境变量 NC_AMAP_KEY），无法回填坐标");
        }

        var scope = (request.Scope ?? string.Empty).Trim().ToLowerInvariant();
        if (scope is not ("referenced" or "county" or "all"))
        {
            return Result.Failure<VillageCoordinateBackfillResult>(
                ErrorCodes.VALIDATION_FAILED, "scope 仅支持 referenced / county / all");
        }

        if (scope == "county" && request.CountyId is not > 0)
        {
            return Result.Failure<VillageCoordinateBackfillResult>(
                ErrorCodes.VALIDATION_FAILED, "scope=county 时必须提供 countyId");
        }

        var limit = request.Limit <= 0 ? 500 : Math.Clamp(request.Limit, 1, 5000);

        var rowsResult = await _db.QueryAsync<BackfillVillageRow>(BackfillSql, ct,
            scope, scope == "county" ? request.CountyId : null, limit);
        if (rowsResult.IsFailure)
        {
            LogError($"村屯坐标回填查询失败: {rowsResult.Message}");
            return Result.Failure<VillageCoordinateBackfillResult>(
                rowsResult.ErrorCode!, rowsResult.Message!);
        }

        var rows = rowsResult.Value ?? [];
        var scanned = 0;
        var updated = 0;
        var notFound = 0;
        var failed = 0;

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            scanned++;

            try
            {
                var village = AddressResolver.NormalizeVillageForAddress(row.VillageName);
                if (village.Length == 0 || village.Contains("镇直", StringComparison.Ordinal))
                {
                    notFound++;   // 镇直/机关居民委不是村级地名：不查、不回写
                    continue;
                }

                var address = AmapGeocoder.BuildAddress(row.CountyName, row.TownName, village);
                var url = AmapGeocoder.BuildGeocodeUrl(address, row.CountyName, key);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(PhotoWatermarkConstants.AmapGeocodeTimeoutSeconds));
                var json = await _httpClient.GetStringAsync(url, timeoutCts.Token);
                var hit = AmapGeocoder.ParseGeocodeResponse(json);

                if (hit is not { } h || !AmapGeocoder.IsVillageLevel(h, village, row.CountyName, row.TownName))
                {
                    notFound++;
                    LogWarn($"村屯坐标未命中村级精度: {address}（结果级别 {(hit?.Level ?? "无")}）");
                    continue;
                }

                if (request.DryRun)
                {
                    updated++;
                    continue;
                }

                var result = await _db.ExecuteNonQueryAsync(
                    "UPDATE nc_regions_villages SET longitude = $1, latitude = $2 WHERE id = $3",
                    ct, h.Longitude, h.Latitude, row.Id);
                if (result.IsFailure)
                {
                    failed++;
                    LogWarn($"村屯坐标回写失败: Id={row.Id}, {address}: {result.Message}");
                }
                else
                {
                    updated++;
                    LogInfo($"村屯坐标回填成功: Id={row.Id}, {address} → {h.Longitude:F6},{h.Latitude:F6}");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                LogWarn($"村屯坐标回填异常: Id={row.Id}, {row.VillageName}: {ex.Message}");
            }
            finally
            {
                // 限速：无论成功/失败都等待，避免触发高德个人 Key 的 QPS 限制
                if (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(PhotoWatermarkConstants.AmapMinRequestIntervalMs, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        // 请求取消：停止后续等待，由循环顶部的 ThrowIfCancellationRequested 收口
                    }
                }
            }
        }

        var summary = new VillageCoordinateBackfillResult(
            scope, request.DryRun, scanned, updated, notFound, failed);
        LogInfo($"村屯坐标回填完成: scope={scope}, dryRun={request.DryRun}, " +
                $"scanned={scanned}, updated={updated}, notFound={notFound}, failed={failed}");
        return Result.Success(summary);
    }

    private const string BackfillSql = @"
SELECT v.id, v.village_name, t.town_name, c.county_name
FROM nc_regions_villages v
JOIN nc_regions_towns t ON t.id = v.town_id
JOIN nc_regions_counties c ON c.id = t.county_id
WHERE v.is_active = TRUE
  AND (v.longitude IS NULL OR v.latitude IS NULL)
  AND (
        $1::text = 'all'
     OR ($1::text = 'county' AND t.county_id = $2::int)
     OR ($1::text = 'referenced' AND (
            v.id IN (SELECT village_id FROM nc_biz_applications
                     WHERE village_id IS NOT NULL AND deleted_at IS NULL)
         OR v.id IN (SELECT family_village_id FROM nc_biz_elderly_applications
                     WHERE family_village_id IS NOT NULL AND deleted_at IS NULL)
         OR v.id IN (SELECT village_id FROM nc_biz_death_declarations
                     WHERE village_id IS NOT NULL AND deleted_at IS NULL)
         OR v.id IN (SELECT village_id FROM nc_biz_death_linkage_tasks
                     WHERE village_id IS NOT NULL)
         OR v.id IN (SELECT family_village_id FROM nc_biz_elderly_cert_tasks
                     WHERE family_village_id IS NOT NULL)
        ))
  )
ORDER BY v.id
LIMIT $3";

    private sealed class BackfillVillageRow
    {
        public long Id { get; set; }
        public string? VillageName { get; set; }
        public string? TownName { get; set; }
        public string? CountyName { get; set; }
    }
}

/// <summary>村屯坐标批量回填结果。</summary>
public sealed record VillageCoordinateBackfillResult(
    string Scope,
    bool DryRun,
    int Scanned,
    int Updated,
    int NotFound,
    int Failed);
