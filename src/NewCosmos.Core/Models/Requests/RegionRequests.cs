namespace NewCosmos.Models.Requests;

public class RegionCitySaveRequest
{
    public int Id { get; set; }
    public string CityName { get; set; } = string.Empty;
    public string CityCode { get; set; } = string.Empty;
    /// <summary>所属省 ID；为空时按 city_code 前 2 位兜底。</summary>
    public int? ProvinceId { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class RegionCountySaveRequest
{
    public int Id { get; set; }
    public string CountyName { get; set; } = string.Empty;
    public string? CountyCode { get; set; } = string.Empty;
    public string? CityName { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class RegionTownSaveRequest
{
    public int Id { get; set; }
    public int CountyId { get; set; }
    public string TownName { get; set; } = string.Empty;
    public string? TownCode { get; set; } = string.Empty;
    public string? TownType { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class RegionVillageSaveRequest
{
    public int Id { get; set; }
    public int TownId { get; set; }
    public string VillageName { get; set; } = string.Empty;
    public string? VillageCode { get; set; } = string.Empty;
    public string? VillageType { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// 村屯坐标批量回填请求（高德地理编码；区划坐标列为空时补录）。
/// </summary>
public class VillageCoordinateBackfillRequest
{
    /// <summary>回填范围：referenced（有业务档案引用的村屯，默认）/ county（指定县）/ all（全部缺坐标村屯）。</summary>
    public string Scope { get; set; } = "referenced";

    /// <summary>Scope=county 时必填：nc_regions_counties.id。</summary>
    public int? CountyId { get; set; }

    /// <summary>本次最多处理条数（1~5000，默认 500；可重复执行分批续跑，已回写的不再调用）。</summary>
    public int Limit { get; set; } = 500;

    /// <summary>试运行：只查询与解析，不写库。</summary>
    public bool DryRun { get; set; }
}
