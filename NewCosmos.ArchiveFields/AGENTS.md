# NewCosmos.ArchiveFields AGENTS

本目录是桌面端（`NewCosmosCode`）与 Web 端（`NewCosmosWeb`）共用的档案字段装配源。

## 单一实现

- 唯一实现：`src/ArchiveFieldBuilder.cs`。
- 两端 `.csproj` 直接编译本目录源码，不允许在两端各复制一份：
  - `NewCosmosWeb/src/NewCosmos.Core/NewCosmos.Core.csproj`
  - `NewCosmosCode/NewCosmos.csproj`
- 桌面端构建需要同时检出 `NewCosmosWeb` 仓库；缺失时构建前会明确报错。

## 共享源约束

- 只使用两端共有的 `NewCosmos.*` 类型。
- 不引用 MAUI、Web、Server 独有类型；不引用桌面端 UI/导航/对话框。
- 数据读取走两端现有 Core 服务；共享源只做“取数后的字段/表格/赡养人行”装配。
- 新增字段必须同时满足：
  1. 在对应 `FieldKeys` 中定义；
  2. 在本 Builder 中供给；
  3. 模板 config 的 `fieldKey` 使用同一键。
- `BuildAsync` 必须先 `await _dictCacheService.EnsureFreshAsync(ct)`：
  Web Server 启动时不会预热字典缓存，未预热时 `GetValue` 会回退成英文 key
  （`Han`/`Weak`/`Farming`/`Spouse`/`ResidentIdCard` 等）。
- 性别等字典值统一走 `DisplayGender`（字典缓存优先，`DictValueMapper` 兜底），
  不要直接输出 `m.Gender` / `s.Gender` 原始 key。
- 改动后至少验证：
  ```powershell
  cd C:\Projects\NewCosmosWeb
  dotnet build NewCosmosWeb.slnx
  dotnet test tests\NewCosmos.Core.Tests\NewCosmos.Core.Tests.csproj

  cd C:\Projects\NewCosmosCode
  dotnet build NewCosmos.csproj -f net10.0-windows10.0.19041.0
  ```

## 补打中心模板规则

单条记录的“输出模板”必须与档案输出同一口径，禁止复用“域并集模板库”：

- 单条补打入口：
  `ArchiveProductionDataService.GetApplicableTemplateRowsAsync(...)`
- 该方法负责：
  1. 按记录分类 `ArchiveCategoryResolver.GetRecordCategories` 取模板；
  2. `IChangeDocumentApplicabilityService` 变动文书事实门；
  3. `TemplateApplicability` 字段事实门：
     - 一事一议：仅在 `SPECIAL_APPROVAL_MATTERS` 有值时出现；
     - 近亲属：仅在 `NEAR_RELATIVE_HAS_DATA = "1"` 时出现；
     - 无土地证明/村级土地说明：按 `FAMILY_LAND_AREA` 判定；
  4. 排序：封面 → 目录 → 其他（再按 `sort_order`）；
  5. 只返回适用模板，全部默认勾选。
- 禁止在补打 Provider 中直接使用 `GetReprintDomainCategories` 作为单条记录模板范围。
  域并集只用于“批量打印模板库”，不能用于单条补打。
- `ReprintProviderBase.BuildTemplatesAsync` 仅保留给固定模板/批量场景，新代码不要再用它做单条记录清单。
- 补打任务里目录/封面必须调用
  `ArchiveProductionDataService.BuildReprintPartAsync(...)` 装配；
  禁止把业务成员 `data.TableRows` 直接复制给目录 part，否则目录整页空白。

## 覆盖域

- `FamilyApplication`：`SocialAssistanceReprintProvider`
- `TempRelief`：`TempReliefReprintProvider`
- `ElderlyBenefits`：`ElderlyReprintProvider`
- `AssetVerification`：`AssetVerificationReprintProvider`
- `DynamicManagementRecord`：固定模板逻辑，保持独立

## 相关文档

- `NewCosmosWeb/docs/20261204_档案字段共享源.md`
- `NewCosmosWeb/docs/20261204_补打中心模板适用性与排序.md`
