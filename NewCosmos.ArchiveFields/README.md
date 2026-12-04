# NewCosmos.ArchiveFields

桌面端（`NewCosmosCode`）与 Web 端（`NewCosmosWeb/src/NewCosmos.Core`）共用的档案字段装配源。

## 口径

- 本目录是唯一实现：`src/ArchiveFieldBuilder.cs`。
- 两端的 `.csproj` 都通过 `Compile Include` 直接编译本目录源码，不复制、不各自维护。
- 桌面端由 `ArchiveProductionViewModel` 的打印/预览入口调用；Web 端由 `ArchivePrintDataService` 调用。
- 数据读取仍走两端现有 Core 服务（`IApplicationService`、`IFamilyMemberService`、`IEconomicDetailService` 等），本共享源只统一“取数后的字段/表格/赡养人行”装配。

## 目录约定

共享源已归入 Web 仓库，桌面端按相对路径引用：

```text
C:\Projects\
  NewCosmosCode\
  NewCosmosWeb\
    NewCosmos.ArchiveFields\   ← 本目录
```

- `NewCosmosWeb/src/NewCosmos.Core/NewCosmos.Core.csproj`：`..\..\NewCosmos.ArchiveFields\src\**\*.cs`
- `NewCosmosCode/NewCosmos.csproj`：`..\NewCosmosWeb\NewCosmos.ArchiveFields\src\**\*.cs`

## 注意

- 改字段装配只改本目录，不要在两个仓库里各改一份。
- 桌面端构建需要同时检出 `NewCosmosWeb` 仓库；缺失时会给出明确构建错误。
- 本文件中的类型使用两端共有的 `NewCosmos.*` 类型；不要引入 MAUI、Web 或两端不一致的接口。
