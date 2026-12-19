using NewCosmos.Constants;
using NewCosmos.Helpers;
using NewCosmos.Models.Entities;
using NewCosmos.Models.Results;
using NewCosmos.Services.Core;
using NewCosmos.Services.Database;
using NewCosmos.Services.Domain.ElderlyBenefits;
using NewCosmos.Services.Utilities;

namespace NewCosmos.Server.Services.Reprint;

/// <summary>
/// 普惠高龄域补打 Provider（对齐旧版 <c>ElderlyReprintProvider</c>）：
/// 已确认 + 已停发双状态合并搜索；新增方向按月排除导入补录档，停发方向口径与停发明细一致。
/// <para>
/// 业务方向（New=新增 / Stop=停发）是该域的一等概念：
/// 新增事件取受理日期（apply_date），停发事件取实际停发日期（actual_stop_date）；
/// 停发档案的 BusinessTime 必须是停发日期，否则基类自然月窗口过滤会把停发记录全部滤掉；
/// 同一档案同月既有新增又有停发时，按 (BusinessId, Direction) 保留两条事件。
/// </para>
/// </summary>
public sealed class ElderlyReprintProvider(
    IElderlyApplicationService elderly,
    ArchiveProductionDataService production,
    IDatabaseService database,
    IBusinessTimelineService timeline,
    ILoggerService logger)
    : ReprintProviderBase(database, timeline, logger)
{
    public override string DomainKey => ReprintDomains.ElderlyBenefits;

    public override string DisplayName => "普惠高龄";

    public override string Mode => "ArchiveSet";

    public override ReprintMonthWindow MonthWindow => ReprintMonthWindow.NaturalMonth;

    public override async Task<Result<List<ReprintRecordItem>>> SearchByPersonAsync(
        string? keyword,
        int limit,
        CancellationToken ct = default,
        string? direction = null)
    {
        if (limit <= 0) limit = 20;
        var kw = keyword?.Trim();
        var dir = ReprintDirections.Normalize(direction);
        var wantNew = dir != ReprintDirections.Stop;
        var wantStop = dir != ReprintDirections.New;

        Result<PagedResult<ElderlyApplication>>? confirmed = null;
        Result<PagedResult<ElderlyApplication>>? stopped = null;
        if (wantNew) confirmed = await elderly.GetPagedAsync(kw, ElderlyBenefitConstants.StatusConfirmed, 1, limit, ct);
        if (wantStop) stopped = await elderly.GetPagedAsync(kw, ElderlyBenefitConstants.StatusStopped, 1, limit, ct);

        // 双侧都请求时双侧均失败才算失败；只请求单方向时该方向失败即失败。
        var confirmedFailed = wantNew && confirmed!.IsFailure;
        var stoppedFailed = wantStop && stopped!.IsFailure;
        if ((!wantNew || confirmedFailed) && (!wantStop || stoppedFailed))
        {
            var failure = confirmedFailed ? confirmed : stopped;
            return Result.Failure<List<ReprintRecordItem>>(
                failure?.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                failure?.Message ?? "普惠高龄搜索失败");
        }

        var merged = new List<ReprintRecordItem>();
        if (confirmed is { HasValue: true })
        {
            merged.AddRange(confirmed.Value!.Items.Select(app =>
                ToItem(app, ReprintDirections.New, NewBusinessTimeOf(app))));
        }

        if (stopped is { HasValue: true })
        {
            merged.AddRange(stopped.Value!.Items.Select(app =>
                ToItem(app, ReprintDirections.Stop, StopBusinessTimeOf(app))));
        }

        return Result.Success(merged
            .GroupBy(item => (item.BusinessId, item.Direction ?? string.Empty))
            .Select(group => group.First())
            .OrderByDescending(item => item.BusinessTime)
            .Take(limit)
            .ToList());
    }

    protected override async Task<Result<List<ReprintRecordItem>>> SearchByNaturalMonthAsync(
        int year,
        int month,
        int limit,
        CancellationToken ct,
        string? direction = null)
    {
        var dir = ReprintDirections.Normalize(direction);
        var wantNew = dir != ReprintDirections.Stop;
        var wantStop = dir != ReprintDirections.New;

        // 新增：排除导入补录档（与月报新增明细同源）；停发：不排除（与停发明细同源）。
        Result<List<ElderlyApplication>>? confirmed = null;
        Result<List<ElderlyApplication>>? stopped = null;
        if (wantNew)
        {
            confirmed = await elderly.GetByMonthAsync(
                year, month, isStop: false, categoryCode: null, excludeImported: true, ct: ct);
        }

        if (wantStop)
        {
            stopped = await elderly.GetByMonthAsync(
                year, month, isStop: true, categoryCode: null, excludeImported: false, ct: ct);
        }

        var confirmedFailed = wantNew && confirmed!.IsFailure;
        var stoppedFailed = wantStop && stopped!.IsFailure;
        if ((!wantNew || confirmedFailed) && (!wantStop || stoppedFailed))
        {
            var failure = confirmedFailed ? confirmed : stopped;
            return Result.Failure<List<ReprintRecordItem>>(
                failure?.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                failure?.Message ?? "普惠高龄按月查询失败");
        }

        var merged = new List<ReprintRecordItem>();
        if (confirmed is { HasValue: true })
        {
            // 当月新增事件：业务日期取受理日期；即使该档案现在已停发，只要该月是它的新增月仍归新增方向。
            merged.AddRange((confirmed.Value ?? []).Select(app =>
                ToItem(app, ReprintDirections.New, NewBusinessTimeOf(app))));
        }

        if (stopped is { HasValue: true })
        {
            // 当月停发事件：业务日期取实际停发日期，基类按此日期做自然月窗口过滤即可保留停发记录。
            merged.AddRange((stopped.Value ?? []).Select(app =>
                ToItem(app, ReprintDirections.Stop, StopBusinessTimeOf(app))));
        }

        return Result.Success(merged
            .GroupBy(item => (item.BusinessId, item.Direction ?? string.Empty))
            .Select(group => group.First())
            .OrderByDescending(item => item.BusinessTime)
            .Take(limit > 0 ? limit : 500)
            .ToList());
    }

    public override async Task<Result<ReprintRecordDetail>> GetDetailAsync(
        long id,
        int userId,
        CancellationToken ct = default,
        string? direction = null)
    {
        var appResult = await elderly.GetByIdAsync(id, ct);
        if (appResult.IsFailure || appResult.Value is null)
        {
            return Result.Failure<ReprintRecordDetail>(
                appResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                appResult.Message ?? "普惠高龄登记不存在");
        }

        var app = appResult.Value;
        var dir = ResolveDirection(direction, app);
        var fields = ElderlyPrintDataBuilder.BuildSingleFields(app);
        return Result.Success(new ReprintRecordDetail(
            DomainKey,
            id,
            app.Name ?? string.Empty,
            app.IdCard ?? string.Empty,
            app.ApplicationNo ?? string.Empty,
            app.Status ?? string.Empty,
            dir,
            BusinessTimeOf(app, dir),
            dir == ReprintDirections.Stop ? "已停发" : "已确认",
            Mode,
            fields,
            [],
            dir));
    }

    public override async Task<Result<List<ReprintTemplateOption>>> GetTemplatesAsync(
        long id,
        int userId,
        CancellationToken ct = default,
        string? direction = null)
    {
        var appResult = await elderly.GetByIdAsync(id, ct);
        if (appResult.IsFailure || appResult.Value is null)
        {
            return Result.Failure<List<ReprintTemplateOption>>(
                appResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                appResult.Message ?? "普惠高龄登记不存在");
        }

        var dir = ResolveDirection(direction, appResult.Value);
        var rowsResult = await production.GetApplicableTemplateRowsAsync(
            PrintBusinessTypes.ElderlyBenefits,
            id,
            dir,
            operationOverride: null,
            userId,
            ct);
        return rowsResult.IsFailure
            ? Result.Failure<List<ReprintTemplateOption>>(
                rowsResult.ErrorCode ?? ErrorCodes.DB_QUERY_ERROR,
                rowsResult.Message ?? "加载输出模板失败")
            : ToApplicableTemplateOptions(rowsResult.Value ?? [], dir);
    }

    public override async Task<Result<ReprintPrintData>> BuildPrintDataAsync(
        long id,
        int userId,
        CancellationToken ct = default,
        string? direction = null)
    {
        var appResult = await elderly.GetByIdAsync(id, ct);
        if (appResult.IsFailure || appResult.Value is null)
        {
            return Result.Failure<ReprintPrintData>(
                appResult.ErrorCode ?? ErrorCodes.APPLICATION_NOT_FOUND,
                appResult.Message ?? "普惠高龄登记不存在");
        }

        var app = appResult.Value;
        var dir = ResolveDirection(direction, app);
        var category = ArchiveCategoryResolver
            .GetRecordCategories(PrintBusinessTypes.ElderlyBenefits, dir)
            .FirstOrDefault() ?? dir;
        return Result.Success(new ReprintPrintData(
            DomainKey,
            id,
            app.Name ?? string.Empty,
            app.IdCard ?? string.Empty,
            dir,
            category,
            app.Status,
            ElderlyPrintDataBuilder.BuildSingleFields(app),
            []));
    }

    /// <summary>补打记录投影：Classification 与 Direction 均为业务方向（New/Stop），不再按当前状态一刀切。</summary>
    private static ReprintRecordItem ToItem(ElderlyApplication app, string direction, DateTime businessTime) => new(
        ReprintDomains.ElderlyBenefits,
        app.Id,
        app.Name ?? string.Empty,
        app.IdCard ?? string.Empty,
        app.ApplicationNo ?? string.Empty,
        app.Status ?? string.Empty,
        businessTime,
        direction == ReprintDirections.Stop ? "已停发" : "已确认",
        direction,
        string.Empty,
        direction);

    /// <summary>
    /// 未指定方向时按当前状态推断（已停发→Stop，其余→New）；指定方向时以指定为准
    /// （用于回看已停发档案的历史新增事件：方向 New → 模板分类「普惠高龄/新增」）。
    /// </summary>
    private static string ResolveDirection(string? requested, ElderlyApplication app)
        => ReprintDirections.Normalize(requested)
           ?? (string.Equals(app.Status, ElderlyBenefitConstants.StatusStopped, StringComparison.Ordinal)
               ? ReprintDirections.Stop
               : ReprintDirections.New);

    private static DateTime BusinessTimeOf(ElderlyApplication app, string direction)
        => direction == ReprintDirections.Stop ? StopBusinessTimeOf(app) : NewBusinessTimeOf(app);

    private static DateTime NewBusinessTimeOf(ElderlyApplication app)
        => app.ApplyDate ?? app.ConfirmedAt ?? app.CreatedAt ?? DateTime.MinValue;

    private static DateTime StopBusinessTimeOf(ElderlyApplication app)
        => app.ActualStopDate ?? app.ApplyDate ?? app.ConfirmedAt ?? app.CreatedAt ?? DateTime.MinValue;
}
