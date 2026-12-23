# Changelog

本文件是 NewCosmos Web 发布说明的单一来源。
`C:\Projects\publish-all.ps1` 发版时会按版本号抽取对应段落写入 Windows / Android 更新清单；
找不到对应版本段时回退到 `## [未发布]`。

发版前把待发内容写在 `## [未发布]` 下；发版时把标题改成实际版本号（如 `## [2.0.20261127] - 2026-11-27`）。

## [未发布]

### 新增

- **月报补报归属 UI（Web）**：申请详情页展示实际停保/死亡日期与月报归属，已停保档案可设置/恢复“月报补报归属”（`report_date`，`CHANGE_MANAGE` + 数据范围 + 业务日志），只调整月报归集周期、不改真实日期；新增 `POST /api/applications/{id}/report-attribution`；月报汇总接口追加本月补报名单，月报页“本期汇总”提示本月含补报人数及名单；自然减员月报表死亡时间后自动标注“（补报）”。新增迁移 `031_report_date_late_report.sql` 与 `applications.report_date` 列。
- **家庭成员变更对齐 PC 端（走五步表单 + 单事务经济重算）**：动态管理「家庭成员变更」不再打开
  独立抽屉，改为跳转 `/applications/{id}/edit?mode=member-change`（桌面 `FormOperationMode.MemberChange`）：
  锁 Step1 户主、Step2 增删成员（逐人原因登记弹窗，取消不操作、不再叠加通用删除确认）、Step3 经济可调、
  Step4 仅「原因详情」可编辑、初始归位第 2 步；提交不再弹全局二次确认，变更原因必填；
  服务端按库内旧名册 vs 表单新名册权威推导增员/减员/身份类型变更（双向支持，一次办理），
  逐人增/减/身份变更明细与摘要、change_type 逐项对齐桌面：身份类型变更拆「减旧身份 + 增新身份」两条、
  保留用户登记的减员原因、死亡减员禁止以新身份加回；赡养增员原因留空。提交时 `POST …/member-change`
  携带整单表单块（members/supporters/economy/economicDetails），服务端同一事务内按桌面
  `ExecuteMemberChangeSaveAsync` 顺序先落成员/赡养人/经济明细并重算收入（主表仅走
  `UpdateEconomicInfoAsync`，不落 Step1 Basic / 户主卡 / Step4 调查表），再以重算后的 New* 调 Core
  `ExecuteMemberChangeAsync` 重新认定分类/保障金/渐退/停保并停旧建新、写变更记录；Step5「分类判定」
  在成员变更模式改为事务内试算后回滚（`member-change-classify-preview`），不写旧档，提交时统一生效。`CHANGE_MANAGE` 入口权限补齐到服务端：`mode=review /
  family-correction / edit-family-info / member-change` 的表单 GET/PUT/classify/support-mode 均校验
  `CHANGE_MANAGE`；经济复核按钮在无权限时置灰。同步移除经济复核页 PC 端没有的「家庭信息修正模式」勾选项；
  复核提交后收尾对齐桌面（重建 → 档案制作标题「经济复核」；未重建 → 提示无变化并返回动态管理）。
  户主变更结果「进入档案制作」、单人户户主死亡停保后进档案制作输出停保卷宗。

- **高龄年度认证·收集表四要素导入 + 个人报告单**：兼容问卷型收集表长表头
  （`待生存认证的老人姓名（必填）` 等），支持多 ZIP 分卷/图片文件夹；照片统一压缩为 WebP
  一人只保存一份（多图候选人工选一张）；姓名/身份证/照片三项核对，定位只留档不校验异地；
  新增每人一份 PDF 报告单（含手持身份证照片、定位留档、签字栏）、报告单列表与全量导出 ZIP
  （花名册 Excel + 每人报告单）。

- **档案照片「特殊位置（证件照）」打印**：选中照片全部为「本人照片/证件照」时，打印弹窗的版式新增该选项；
  固定 A4 竖版，默认右上角 28×30mm、距上 35mm、距右 8mm，`cover` 等比裁剪填满，不打印姓名/身份证抬头。
  位置、尺寸、边距与 cover/contain 由打印端 `agent.json` 的 `photoCorner` 配置，Server 仅接受本人照片/证件照使用该版式；
  与桌面 Word COM 同口径，无数据库迁移。

- **档案照片统一页**：「档案照片查询」并入「照片中心」（`/archives/photos` 为唯一入口，`/photo-backfill` 重定向）；
  照片查询标签新增**插入照片**，支持**不在档案人员**凭 18 位身份证直接归档（数据范围受限用户仍拒绝）；
  人员补全/照片查询/待归属三标签保留，特殊位置打印等既有能力不变。

- **农业补贴「按确权家庭比例填写」**：Step3 农业补贴台账新增按钮，按土地确权归户表跨组汇总的
  **家庭份数 ÷ 总份数** 计算 0–1 比例系数，四舍五入 4 位（DB `NUMERIC(5,4)`）后一次性回写
  全部补贴明细并逐行重算金额，旁边显示当前计算比例与份数；无补贴行/总份数为 0/家庭份数为 0
  分别给出提示，比例超过 1 时按 1 处理并提示核对归户表。与桌面 `更新计算比例` 同口径，
  只改前端表单，保存仍以服务端 Core 重算落库为准。

- **收入核算实时预览**：新增只读 `POST /api/applications/income-preview`，按保存链路同一 Core
  口径计算家庭年收入/月收入/年人均/月人均；Step3 编辑时 400ms 防抖调用，服务端计算、
  前端不重写收入公式，保存后仍以落库值为准。

- **照片补传搜索并入历史导入库**：`/api/photos/backfill` 的人员聚合 CTE 新增 6 个低收入导入库
  （农村/城市低保、低保边缘、特困供养、刚性支出、其他困难，归入「低收入人口」）与高龄历史导入名册
  （仅 `Active`，归入「高龄津贴」）；纯导入库人员无当前申请，`businessId` 返回 `null`、照片
  `application_id` 写 NULL，补传/打印照常；受限数据范围按导入库 `street/community` 与高龄名册
  `address` 过滤，`SELF` 范围看不到导入库（导入表无 `created_by`）。

- **赡养人打印字段闭环（模板9 子女收入调查表 / 模板16 经济财产声明书 / 模板74 低收入审核确认表 /
  赡养费承诺书）**：`ArchivePrintDataService` 此前**完全不产** `SUPPORTER_*` 字段，模板9 的
  「主要收入来源」等占位符恒为空。现按桌面 `ArchiveProductionViewModel` 逐项补齐：
  - **索引槽** `SUPPORTER_*_{1..6}`（前 6 名，与桌面 `i < 6` 同上限）+ 合计键
    `SUPPORTER_TOTAL_FAMILY_SIZE / TOTAL_INCOME_MONTHLY / PER_CAPITA_INCOME_MONTHLY`（取全部赡养人），
    平铺进 `Fields` → 单模板、批量、预览三条路径都能取到；
  - **按人行** `ArchivePrintData.SupporterTableData`（无后缀键，含 `SUPPORTER_INFO/SPOUSE_INFO/
    SUPPORT_FEE/SUPPORT_FEE_CHINESE/ANNUAL_SUPPORT_FEE`）→ `supporter_table_data_json` 入队，
    `CopiesBySupporter` 模板在**单模板 preview/print** 由 Agent 逐人渲染再合并 PDF
    （原先下发的是成员行 → 赡养人占位符全空），**批量/档案输出**在服务端装配期按人展开成逐 part
    （`SupporterPartExpander`，文件名 `模板_姓名`，与桌面按人命名一致）；
  - 新增 `ChineseAmountHelper.ToChinese`（`SUPPORT_FEE_CHINESE` 中文大写，与桌面逐行同口径）、
    `TemplateConfigProbe.IsCopiesBySupporter`（服务端不引用 Office，配置判断收口到 Core）、
    `FieldKeys.SUPPORTER_NATIONALITY/MARITAL/HEALTH/WORKPLACE/ANNUAL_SUPPORT_FEE`
    （桌面原为字面量拼接，收进常量）。
  - 字典列出口统一过 `DictValueMapper`：`SUPPORTER_INCOME_SOURCE` → `ToFormIncomeSource`、
    `SUPPORTER_RELATION` → `ToFormRelationship`、`SUPPORTER_OCCUPATION` → `ToFormEmploymentStatus` 等。
- **字典种子入库（两端同源）**：`src/NewCosmos.Core/Resources/Seed/sys_dictionary/**`（分类索引 +
  44 个字典项，与桌面 `NewCosmosCode` 逐字节一致）+ csproj `EmbeddedResource`——
  `POST /api/system/dictionary/seed` 此前必报「资源文件未找到」（仓库根本没有 Seed 目录），
  现可正常合并（merge 按 id upsert，不覆盖库里运营改过的值）。守卫测试
  `DictionarySeedResourceTests` 锁住逻辑名与收入来源 5 词表。

### 变更

- **收入明细枚举改 key picker（与桌面端同批）**：第 3 步工资/经营/财产/转移/刚性支出的子类型全部改 picker，
  落库统一 Core 英文 key（`Wage`/`Agriculture`/`Pension`/`Medical`…）；经营台账新增
  `business_entity_type`（经营主体类型），`company_name` 继续存名称；历史中文/别名由
  `IncomeDetailTypeMapper` 归一，未知自由文本保留；打印出口统一转中文；迁移
  `017_income_detail_keys.sql`。

- **「主要收入来源」纳入字典字段统一规划（2026-11-28 那套口径的第 12 个字段）**：
  落库统一 `IncomeSources.item_key`（与桌面端同口径），展示统一中文，唯一换算点
  `DictValueMapper.ToFormIncomeSource / ToCoreIncomeSource`：
  - **表单三处由自由文本改下拉**——赡养抚养扶养人（子女情况）、共同生活成员、照料人，
    选项 `options.INCOME_SOURCE_OPTIONS`（5 项，value=key），`filterable + allow-create`；
    服务端 GET 转中文、POST 转 key（`ApplicationFormService` 3 处读 + 3 处写收口）。
  - **开放词表**：库内历史自由文本（务农/务工/养老金…）**不归一**——由 `incomeSourceOptions()`
    兜底追加原值回显、`allow-create` 继续可编辑；`ToCore` 按列宽截断 50 字符（否则 allow-create
    手输长文本写 `varchar(50)` 直接 22001 报错）。
  - **迁移 016（✅ 2026-12-02 已执行）**：4 列（`family_members/caregivers/guardians.main_income_source` +
    `applications.income_source`）只把词表内 5 个中文值改成 key，自由文本不动；
    备份 `nc_sys_incomesrcfix_bak_20261202`（table_name+row_id 可回滚）、含文件末尾自登记。
    实测 **0 行命中**（该列本就全是桌面端写入的 key 或空）→ 20×`UPDATE 0`、备份表 0 行、
    登记成功（`nc_sys_web_migrations` 现 16 个文件 001~016）；实测数字已回填 016 文件头注释
    （015 的教训：注释里的数字必须来自实测）。执行用 `search_path=public`，未触碰备份 schema
    `nc_backup_20261121_app109`。

- **TODO #4 `PrintRelay` 中继任务收口**：生产库有 2 条 Rust 期打印中继（`business_type='PrintRelay'`、
  `job_kind='relay_render'`，均 Completed，最后一条 2026-11-24），Web 全仓 0 处识别。
  - `PrintJobConstants` 补 `JobKindRelayRender/Print/Pdf` + `GetJobKindName` →「中继渲染/送印/中继PDF」——
    原先落到默认分支会把它们标成「模板文书」，语义错。
  - `PrintBusinessTypes.PrintRelay` 具名常量（Web 不生产这类任务，登记只为有名字可指）。
  - `PrintJobEndpoints.RequireJobPermissionAsync` **显式拒绝**：原先未登记类型会退化成
    「任一打印权限」（`RequireAnyPermissionAsync`），那是**权限放宽**；这类任务 Web 既不再生产、
    也无法有意义地重试，具名拒绝比落到宽口径安全。创建侧本来就对未登记类型返回 400，无需改。
  - 复核结论：`businessType`/`jobKind` 在 Web UI **均未渲染**，故无英文泄漏；这是权限与语义收口。
- **TODO #5 土地字典标准/别名归一（读取侧，不改历史值）**：
  `land_usage` 列实测 **4 种写法** —— `转包他人`203 / `自行种植`20 / **`自行耕种`14** / `承包土地`2，
  而各处 switch 只认 `DictionaryConstants.LandUsage` 的 3 个常量**且没有 default 分支**
  → 「自行耕种」（Rust 侧 `LandUseTypes` 的标准显示值）**面积被静默丢弃、不计入自营/转包/承包任一桶**
  （Web `ApplicationFormService` 家庭份额、Core `ChangeService.DeathAndQueries` 户主死亡面积汇总均受影响）。
  - Core 新增 `DictionaryConstants.LandUsage.Normalize()`：**读取侧**把 4 种历史写法（含别名
    自耕/自种/转包经营/承包/承包经营）归一到 3 个代码常量；未识别值原样返回交 default。
    **不改历史值**（`SCHEMA_RECONCILIATION` 6.5「禁止批量改历史值」）。
  - 两处 switch 改为归一后比对；前端 `economy.ts.normalizeLandUsage` 同口径，
    `Step3Economy` 下拉的 `model-value` 归一 —— 否则那 14 行在下拉里显示空白。
    用户改过该行会写回标准值（既有自愈路径）。
  - **遗留待确认**：两套标准打架 —— 代码 `承包土地` vs 字典 `LandUseTypes`「承包经营」；
    `LandUsage`（地类：耕地/园地/林地/草地/其他）与 `LandUseTypes`（经营方式）同名不同义。
    文档建议改名 `LandOperationTypes` + 别名补 `承包土地`，**需人工确认后再动**，
    归一目标先取代码常量（switch 比对的就是它），定了标准只改 `Normalize` 一处。
- **批次C：英文裸字典 key 系统性清理**（审计表 A 逐条复核后修，含 3 处审计没发现的）：
  - **大学生可关联成员**：`EligibleCollegeMemberDto` 补 `MemberCategoryText`（Core `MemberCategoryHelper.ToDisplay`）；
    顺带修 `genderAgeDisplay` 由裸 `member.Gender` 拼出 `Male 20岁` 的问题（过 `DictValueMapper.ToFormGender`）。
  - **近亲属备案**：`NearRelativeLinkDto` 补 `GenderText`（唯一投影点 `ToDto` 填充）。
    可编辑输入框 `v-model="row.gender"` **故意不动** —— 绑原值才不会把中文写回库。
  - **申请详情 / 导入库详情**：`ApplicationDetailDto` 的 `HukouType/Gender/Ethnicity/ApplicationReason`
    与成员 `Gender` **出口就地转中文**（与既有 `Relation/HealthStatus/EmploymentStatus` 同法）——
    不加 `*Text` 是因为该 DTO 唯一前端消费方在 `views/applications/**`，加了字段前端不改照样露 key。
    导入库详情源 DTO 在 Core 禁改文件里，换算统一进新建的 `Core/Helpers/DictImportedFamilyDetail.Normalize`，
    两个展示出口（`GET /archives/imported`、导入库证明文书）共用一处。
  - **银行流水**：`BankFlowRecordDto` 补 `RelationshipText`（关系来自 Excel 原文，可能落着 key）。
  - **月报**：新增 `MapGender` 应用到 6 个赋值点；`MapMaritalStatus/MapHukouType/MapApplicationReason/
    MapEthnicity/MapFamilyRelationship` 5 个本地 switch **全部收口为委托 `DictValueMapper`**（消除副本）；
    历史快照 `members_json` 反序列化后逐成员补幂等性别换算。
  - **换算点盘点（4 份副本，比审计说的 2 份多）**：A `DictValueMapper`↔`DictDisplayHelper` **不合并**
    （后者「字典缓存→内置兜底→原样」三级，字典标签可被用户改是它存在的理由），改为注释互指 +
    新增 `DictDisplayHelperTests` 的**一致性锁点**（两路径一旦漂移即红）；B 月报 5 个 switch **已合并**；
    C `asset-verification/format.ts` 前端第 3 份词表、D `ElderlyCertificationReportService.FormatGender`
    第 4 份性别 switch —— **遗留单独排期**（改 C 要动 assetVerification 契约，改 D 要给 `ToFormGender`
    加 `1/2` 别名影响全部调用点）。
  - 迁移 `015_dict_key_display_cleanup.sql`：性别 `Male/Female→男/女`（3 行）、临时救助
    `hukou_type Rural/Urban→农村/城镇`（1 行，读取方双词表兼容、判定等价）。
    **审计报的「关系列中文残留 37 行」经复核不成立**（全量含软删只有 Head/空/Son/Daughter/Spouse，
    中文 0 行），① 段只保留 008 同款机械兜底；原方案里按 `is_applicant` 分流的
    「共同生活成员→Head/Other」**语义判断已裁掉**（目标数据 0 行、业务判断无从验证）。
- **赡养人（Support 行）增减接管链**（决定：做）—— 放开上一批为它禁用的三个按钮：
  上一批只让「共同生活成员」走接管，因为 `POST …/member-change` 明确拒绝赡养行、增员固定落
  `SharedLiving`，无法表达「新增/减少赡养抚养扶养义务人」。本批把 Support 行变成成员变更的**一等公民**：
  - **契约**：`MemberAddRequest` 尾部追加可选 `MemberCategory` + 赡养列、`MemberRemoveRequest` 追加
    `MemberCategory`；**增员必须显式声明类别**（`ResolveRequestedMemberCategory` 缺省归 `SharedLiving`
    → 旧客户端与手工弹窗行为零变化，显式值过 `MemberCategoryHelper.Normalize`，只放行
    `SharedLiving/Support`、拒 `HouseholdHead`）；**减员声明必须与库内一致**（行是权威，防批量共同生活
    减员误删赡养行）；年费**不信任前端**，服务端经 `internal` 复用 `CalculateAnnualSupportFee` 派生。
  - **落库顺序对齐桌面**（`ValidationAndSubmit.cs` L1336→L1386）：先落 Support 行、
    **再** `ExecuteMemberChangeAsync` 重新认定 —— 特困「无义务人」判定才读得到新义务人。
  - **三侧检测口径统一**（桌面 / 服务端守卫 / 前端）：四类集合同一组公式，注释互指「须同步修改」；
    二次确认把赡养行并入「新增 X 人 / 减少 Y 人」与桌面同桶、只报非零项。
  - **顺带修正基准语义**：原「两条名册都空 → 不检测」会让**户主单人户**的新增绕过守卫原地写入
    （桌面 `_loadedMemberEntities` 含户主行、单人户 count=1 不跳过），现改为「库内任一行即有基准」。
    这是对上一批 `01109c2` 已注释决策的修正，属**行为变化**。
  - **Core 一行未改**：`ExecuteMemberChangeAsync` 对 Support 行天然中立（`MemberChangeEntry.MemberCategory`
    早已存在），且 `nc_biz_supporters` 表已废弃、赡养数据就在 `nc_biz_family_members`
    （`member_category='Support'`）。
- **补全收尾 CT 对齐桌面 + 补全未完成字段提醒**（审计 P2-4 两条）：
  - **CT 豁免**：原实现把 `MarkDataCompletedAsync` + `DeleteImportedFamilyByApplicationAsync`
    放在**保存同一事务**里 —— HTTP 请求一取消（用户关页/切路由）整单回滚，**连保存本身一起丢**。
    桌面 `ValidationAndSubmit.cs:547-558` 明确标了 `[CT 豁免]`：这两步用 `CancellationToken.None`
    跑、**失败只记日志不阻断**，理由是「补全标记落库必须完成，不响应页面离开」
    「删除导入库数据必须完成，中断会重新出现重复建档」。现改为**保存事务提交后**再跑收尾、
    CT=None、两步失败各自 `Error` 日志（后果写明「下次进入仍会重复提示补全」/「存在重复建档风险」），
    异常整体吞掉 —— 保存已落库，下次进入仍是补全模式、再存一次即可。
  - **字段提醒**：补全模式保存**前**弹「数据补全提醒」，列未补全的 民族 / 健康状况 /
    经济分项收入 / 地区（乡镇·村）四项，按钮「继续保存 / 返回补全」——点后者中止且**不写任何数据**
    （桌面 `BuildCompletionReminder` `ValidationAndSubmit.cs:841-862` 逐字同款）。
    检查放在 `persist()` 单一收口点，保存草稿 / 分类判定 / 提交 / 提交复核四条路径全覆盖；
    取消走新哨兵 `CompletionReminderCancelledError`，与既有的 `MemberChangeCancelledError`
    在三处 catch 里并列处理。只看「值为空」，导入库已带出的默认值不算缺失。
- **家庭信息修正 / 编辑家庭信息：成员增减接管链**（放开 Step2 增删成员的前置）：
  桌面 `TryTakeOverMemberChangeAsync`（`ValidationAndSubmit.cs:1057-1138`）在普通保存前按**身份证集合**
  比对名册，检出增员/减员/身份类型变更就弹确认、改走 `ExecuteMemberChangeSaveAsync`（停旧建新 + 写变更记录），
  绝不把结构变更原地写进在保档案。Web 此前没有这条链，只能把按钮禁掉。现按方案 (b) 落地：
  - **前端**：加载时存名册快照（`rosterSnapshot`，跳过户主/空身份证行），保存前比对 → 一致则**原路径一行未变**；
    有变化弹**逐字对齐桌面**的确认框（`检测到家庭成员变化（…）。该操作将停止旧档案并建立新档案，是否继续？`），
    取消则不写任何数据；确认后调既有 `submitMemberChange`（理由全用桌面合成值 `AUTO/家庭成员变更/…`），
    再把表单余量写入新档、按新经济刷新分类，最后进档案制作（桌面 L1421-1431 同款收尾）。
  - **服务端兜底（防绕过）**：`UpdateAsync` 在模式/状态闸之后、任何写入之前调
    `DetectRosterStructuralChangeAsync`，检出名册结构变化即**拒绝**并给出指引 —— 直调 `PUT /form`
    也无法把增减员静默写进在保档案。放行四条：草稿 / 数据补全 / 未携带 members 块 / 无基准名册。
  - **选服务端「拒绝」而非「代行接管」的理由**：结构增减唯一合法出口是 `POST …/member-change`
    （自带 `CHANGE_MANAGE`、数据范围、Approved/Completed 状态闸）；由表单保存（`INCOME_EDIT`）触发停旧建新
    等于给「能改表单不能办变更」的账号开权限升级面。
  - **赡养人增减仍禁用**（与共同生活成员不同）：`member-change` 端点明确拒绝赡养行、增员固定落
    `SharedLiving`，赡养行**无法被接管** —— 放行就是原地改在保档案不留痕，正是本链要堵的洞。
    要放开需先扩展 `MemberChangeRequest`/`MemberChangeAsync` 支持 Support 行，独立一批。
- **整户停保（户籍迁出）**：动态管理详情新增入口 —— 全家迁出本县时，双方系统此前都没有可办的路径
  （多人口户只能一个个减员、减到剩 1 人被「变更后家庭共同生活成员不能为空」卡死；单人户详情明写
  「家庭成员变更与户主变更不可用」）。实现**复用核验停止的同一条 Core 链路** `ExecuteVerifyStopAsync`，
  把原先写死的三处 `"拒绝配合核验工作"` 参数化（`VerifyStopContext.StopReason/ChangeType/ChangeReasonType`，
  默认值即原核验停止行为、不传时零变化），新增：
  - `ChangeType.HOUSEHOLD_MOVE_OUT` + `ChangeTypeDisplay` →「整户停保（户籍迁出）」
  - `ChangeReasonTypeConstants.HouseholdMoveOut = "户籍迁出停保"` —— **故意不复用 `VerifyStop`**，
    因为 `GetLatestGraceExitChangeAsync` / `GetLatestReviewChangeRecordAsync` 按 reason_type 取「最近一条」，
    复用会让渐退/复核文书把它误读成核验停止
  - `DictionaryConstants.StopReason.HOUSEHOLD_MOVE_OUT = "户籍迁出本县"`（与高龄域同词；
    特困取消备案表 `ResolveKeyFromText` 含「迁出/户籍」→ `MovedOut`，自由文本口径兼容）
  - `POST …/change-management/{id}/household-move-out-stop` + 详情面板按钮（与「核验停止」并列，
    **单人户/多人口户都能办**——整户迁出与人口数无关），确认框走二次确认
  - 落库：`status=Stopped`、`change_category=NULL`（**不入《增减员调整表》**——整户停保是档案级事件，
    人随档案一起退出，月报走「停保汇总表」）、`triggered_stop=true`（渐退审批表分支 D 需要）、
    可经既有「恢复保障」无损逆向
  - 《档案_变更告知书》：`GetLatestVerifyStopRecordAsync` 的 `change_type` 改为 `ANY($2)` 认两种类型，
    否则整户迁出不出告知书、装配不出「停止」字段
- **「家庭信息修正」「编辑家庭信息」入口按钮**：动态管理详情面板办理入口区新增两枚（与「经济状况复核」同区、
  按「在保」门控）。不做前端预检——准入（状态闸 + 家庭信息修正的当前复核周期校验）由表单页 `GET ?mode=` 的
  服务端判定并回显桌面同款文案，避免两处口径漂移；跳转带 `returnTo` 以便返回动态管理。
- **恢复保障分类护栏**：恢复成功后若分类仍属停保族（归档终结停保），提示改为
  「该档案原判定不合格，请接着办理经济状况复核重新认定分类后再调整待遇」，否则用普通成功文案。
  服务端 `ResumeGuaranteeResponse` 新增 `needEconomicReview`，判定用 Core 的
  `ClassificationConstants.StopCategoryCodes`，对齐桌面 `ChangeViewModel.cs:1163-1168`。
- 高龄老人年度认证：认证活动、认证记录、停止预览、报表导出。
- 高龄老人信息变更：变更申请、审核流转、列表查询。
- 认证报表 PDF 支持内置中文字体（Noto Sans），不依赖服务器系统字体包。
- 顶栏右上角新增「北斗终端」入口：点击用系统浏览器打开随包发布的终端序列页（`web/public/terminal/index.html`），覆盖浏览器桌面/移动、Windows 壳、Android 壳。
- 新增**客户端下载页** `https://cosmos.sua17.cn/download.html`：网页端 / Windows 桌面壳 / 打印代理 / Android 移动壳 / 独立应用端 Windows 与 Android，**每个软件一个下载按钮**；版本与地址由发布脚本生成同源 `download-data.json`（`.2` 的 `/downloads/` 无 CORS，页面跨域读不到清单），并内置兜底数据。
- **经济复核（Review 模式）Web 落地 · 停旧建新**：对齐桌面 `FormOperationMode.Review`——锁 Step1 户主 / Step2 家庭成员，放行 Step3 经济 / Step4 调查 / Step5 认定。
  新增 `GET …/economic-review/snapshot`（固化「覆写前旧值」）与 `POST …/economic-review`（提交复核）；
  `New*` 由服务端读档案现值、`Old*` **以服务端持久化快照为准**（前端回传仅兜底），分类/保障金/停保任一变化即由
  Core `ExecuteEconomicReviewAsync` 判定停旧建新（`ChainType=CategoryRebuild`）。
  快照落库 `nc_sys_economic_review_snapshots`（Schema `system_economic_review` + 迁移 011，已执行）——
  只在页面里抓的话，刷新一次就重抓到覆写后值，`needRebuild` 恒判「无变化」，该停旧建新的不停。
  页脚在复核模式下：隐藏「放弃申请」、保存改名「保存」、提交改为「提交经济复核」（快照未就绪时只显示提示）。
- **恢复保障（核验停止的逆操作）**：`POST …/change-management/{id}/resume` → Core `IApplicationStatusService.ResumeAsync`
  （Stopped→Approved，清 `stop_reason`/`stop_date`，审计留痕，联动撤回其他困难人员台账）。Web 此前点了「核验停止」
  档案就**再也回不来**，必须回桌面；现详情面板在已停保时显示「恢复保障」（此时其它办理入口本就全为 false，它是唯一入口）。
- **死亡变更联动任务接线**：动态管理页新增「死亡变更（N 项）」任务卡（`户主→死亡变更；成员→本页减员`）+「去处理」，
  首页新增死亡联动待办横幅。服务端 `GET /death-statements/linkage-tasks` / `linkage-count` 早已上线，
  但 Web 侧 `listDeathLinkageTasks()` **零调用方**——顺带修掉 `DeathStatementLinkageTask` 类型与服务端完全对不上的 bug
  （缺 `refApplicationId`/`permissionCode`/`isDone`，多出服务端根本不返回的 `personName`/`navKey`，因零调用方 `vue-tsc` 从未抓到）。
- **家庭信息修正 / 编辑家庭信息两个表单模式**（对齐桌面 `ReviewWithFamilyCorrection` / `EditFamilyInfo`）：
  `?mode=family-correction` / `?mode=edit-family-info`；Step1–5 全可编辑、**仅申请人姓名与身份证锁定**、分类解锁；
  服务端加 `mode` 白名单 + 入口准入（状态闸 + 家庭信息修正的「当前经济复核周期」校验），文案逐字对齐桌面。
  保存走普通路径（原档、状态不变、不写 `current_step`），不生成新档——与桌面 `ValidationAndSubmit.cs:491-493` 一致。

### 变更

- **核对月报表（周报）改自选起止日期**：2026-08 起的周报模式不再按「自然周/过渡周」下拉选择，改为起止日期选择器
  （默认所选月第一个自然周，可跨月；起止倒置拦截）。整周（周一~周日）沿用「年第X周」文案与
  `核对周报表_{年}年第{周}周.xlsx` 文件名，非整周显示日期区间并命名 `核对报表_{起}-{止}.xlsx`，
  报表内周期与打印任务名同步；月报模式（2026-08 前月份，A 线周期）行为不变。
  打印任务 `BusinessId` 由 `yyyyWW` 统一改为所选年月 `yyyyMM`（避免按 6 位年月解析成「2026年47月」）。
- **迁移登记分表 + Schema 漂移归零**：新增 Web 侧登记表 `nc_sys_web_migrations`（迁移 013，回填 001~013）——
  桌面 `check_migrations.ps1` 会把「登记表有、`docs/migrations` 没有」当孤儿报出，Web 迁移塞进 `nc_sys_migrations`
  只会造假警报，且 `002/003/005/006` 与桌面 `20261126_*`/`20261127_*` 是同一件事的两份拷贝。
  迁移 012 把 `nc_biz_change_records.change_category` 的 2 行空串脏值归一为 NULL（备份表 `nc_sys_change_catfix_bak_20261129`）。
  `printing/database.yaml` 补齐 7 列 + 1 索引（`target_user_id/target_device_id/target_printer/retry_count/images_json/
  batch_json/batch_no` + `idx_print_jobs_target_pending`，DB 早已存在、YAML 落后）；桌面侧 3 处 `health_status`
  `VARCHAR(20)`→`VARCHAR(50)` 已同步（见 NewCosmos 仓库 `7cfd765`）。改后两边同名 Schema **SHA256 完全一致**。

### 修复

- **已停保对象在「在享对象」仍显示为待建档**：导入库检索原只按来源行（`source_table + source_id`）判断是否已建档，同一人残留在其他导入库时被当成待建档，且可重复建档。现 Core `ResolveExistingArchivesAsync` 同时按来源行 + 规范化身份证匹配当前库档案（在享 &gt; 草稿 &gt; 已停保 &gt; 其他择优），`SearchImportedAsync` 返回已有档案状态；Web「在享」隐藏已停保/已在享覆盖的导入库行并提示切换「已停保」查看，草稿行改为「继续补全」。`MigrateToCurrentAsync` 增加同人防重，已有在享/草稿/已停保/不予受理档案一律拦截并提示去向。
- **模板10《最低生活保障申请书》「户主及家庭成员状况」不再写工作单位**：共享 `ArchiveFieldBuilder` 输出的 `FAMILY_MEMBER_INFO` 中，户主与每位共同生活成员只保留姓名、性别、年龄、身体状况、婚姻状况、文化程度，不再拼接「在X工作／无工作单位」；同步清理桌面端本地副本与 Server 残留的重复实现。申请表「工作单位」字段、务工明细及赡养人/照料人单位均不受影响。
- **历史补打中心·普惠高龄看不到停发人员名单**：停发档案业务时间原先仍取登记日期（`apply_date`），
  按月过滤时停发记录被整批滤掉；现新增/停发按方向分别取受理日期与实际停发日期，同档案同月两条事件按「档案 ID + 方向」保留。
  按人补打与批量打印选中「普惠高龄」时新增名单类型（全部 / 新增 / 停发）：停发按实际停发日期筛选、模板取「普惠高龄/停止」，
  全部月份批量名单与提交同取 500 人；指定模板批量仅列同方向模板，方向不一致由服务端二次校验拒绝。
- **Web 端高龄停发成功后未进入档案输出模板页**：`ElderlyStopFormView.vue`（当前库停发、导入名册建档并停发）
  与 `ElderlyCertificationStopPreviewView.vue`（年度认证停发预览弹窗）停发成功后原只提示并回列表，现统一跳转
  `/archives/output`（`businessType=ElderlyBenefits`、`businessId=档案ID`、`classification=Stop`、`returnTo=来源页`），
  默认展示「普惠高龄 / 停止」适用模板供预览/打印/保存；导入模式取建档停发接口返回的新档案 ID。
  后端 `ArchiveOutputEndpoints` 为 `ElderlyBenefits` 补充权限映射：查看/模板/预览用 `ELDERLY_VIEW`，
  生成打印/保存/预览任务与完成归档用 `ELDERLY_EDIT`，不再要求乡镇经办额外具备 `ARCHIVE_MANAGE`。
- **高龄多发追缴金额未自动计算**：高龄停发办理页与年度认证停发预览弹窗的「追缴信息」原先只把追缴金额初始化为 0、仅支持手输。
  现新增 `POST /api/elderly/recover-amount/preview`，复用 Core `ElderlyPaybackCalculator.CalculateRange` 按年龄档逐月分段累计
  （区间含起止月，标准/年龄档/身份生效月变化即切段），起止月变化自动填充金额，仍支持经办手工修改覆盖，重新修改月份后重置重算；
  去世人员按「死亡当月不计算」处理：起算月自动取死亡次月、止算月默认办理当月，起算月选择器禁用死亡当月及之前月份，
  停发提交时服务端同样校验追缴起算月不得早于死亡次月（死亡当月办理提示暂无多发月份）。
- **特困取消备案表停发时间/停发原因改为详细文本（与桌面/安卓同口径）**：
  `{特困供养对象停发时间}`（`DESTITUTE_CANCEL_STOP_TIME`）由光日期改为整句
  「于{yyyy年M月d日}停止其特困{分散|集中}供养待遇。」（无空格，供养方式缺失按分类码兜底/省略）；
  `{特困供养对象停发原因}`（`DESTITUTE_CANCEL_STOP_REASON`）不再输出 5 行 ☑/□ 勾选，改输出
  `app.StopReason` 详细文本，户主死亡补死亡记录原因（`户主死亡（因病自然死亡）`），原因为空回退
  最近停保变更记录原因/「其他」。共享 `ArchiveFieldBuilder`、Core 镜像与死亡停保记录查询同步补齐
  `DeathReason`。
- **启动动画/序列登录缺少「星尘闭眼」视频过场（Web 端未同步桌面端 12-15 改动）**：`web/public/splash` 此前仍是
  11-24 旧副本，五步核验后直接进终幕，线上 `/splash/media/stardust.mp4` 404。现同步桌面端
  `media/stardust.mp4`、`scenes/scene-stardust.js`、`core/anim-dom.js`（视频浮层 + 欢迎语）、
  `splash.js`/`login.js` 的 `stardust.play` 调用、`splash.html`/`login.html` 脚本引入、`splash.css` 浮层样式与
  `.dsu-dots`/logo 高度、`core/anim-config.js` 的 `video: true`；同批同步 `audio/line-6.mp3`
  （自生成「Welcome to New Cosmos.」）与 `core/anim-audio-assets.js`、`THIRD-PARTY-NOTICES.md` 许可说明；
  保留 Web 的 `bridge.js`/`config.js`/`login.css`/冷色主题变量。`scene-stardust.js` 增加浏览器兜底：
  带声 `play()` 被自动播放策略拒绝时改静音重试一次（画面照播），仍失败才直接进终幕。
  `.2` nginx 配置增 `location = /splash/media/stardust.mp4`（`default_type video/mp4`），避免 `nosniff` 下缺 MIME 拒播。
- **已登录访问 Web 端不播启动动画**：`App.vue` 启动闸门改为已登录进入应用前也播 `splash.html` 完整动画（含视频），
  同一浏览器会话（标签页）只播一次（`sessionStorage` 的 `nc.splash.seen`），播完才挂载 `RouterView`；
  `?splash=1` 仍强制重播，`?nosplash=1` 跳过。

- **Step4「申请理由」不会自动生成「原因详情」**：`Step4Survey.vue` 此前只做了 v-model 绑定，
  切换申请理由后详情恒为空。现新增只读接口 `POST /api/applications/reason-preview`，
  复用 Core `FamilySituationTextBuilder` 按保存链路同一口径生成「家庭情况说明」
  （申请人/户口/家庭人数/重病重残/收入/土地/资产/赡养人/补贴），前端切换理由即回填、
  进入 Step4 时对「已选理由但详情为空」的历史档案在编辑态自动补一次，并提供
  「按当前表单重新生成」按钮；保存时把 Step4 的申请理由/详情同步写回主表
  `application_reason/application_reason_detail`（原先只写调查表，打印/月报读到的是旧主表值），
  读取调查表时把历史中文理由归一化为字典 key。生成结果按 Step4 编辑器上限截断 500 字，只读模式不触发。
- **Android versionCode 改为大版本/小版本优先**：原 versionCode 只取版本号日期段，
  导致 `2.4.20261203` 会被 `2.3.20261207` 的日期挡住。现改为
  `major*100000000 + minor*1000000 + YYMMDD`：大版本或小版本更高时日期无需递增，
  只有大/小版本相同时才比较日期；`build-apk.ps1` 与发布检查同口径。

- **转移净收入「计入收入」恒为 0.00**：Core 为月收入体系，`TransferIncome.TotalAmount` 应恒等于
  `MonthlyAmount`（发放次数只是参考字段）。旧 Web 表单没有回算，导致明细显示 0.00，
  且 `ApplicationFormService` 按 `TotalAmount` 汇总时漏掉转移收入。现前端月发放额变更即同步
  计入收入、读入时按 Core 口径兜底，服务端保存/汇总统一取 `MonthlyAmount`；迁移
  `018_transfer_income_total_fix.sql` 修正存量 2 行（申请 829）并重算该户收入汇总。

- **模板10「户主及家庭成员状况」误拼赡养人且字段缺失**：只拼户主 + 共同生活成员，显式排除
  `Support` 赡养人；每人固定输出姓名、性别、年龄、身体状况、工作单位、婚姻状况、文化程度，
  成员保留「配偶/子/女」关系；空工作单位显示「无工作单位」，其余空字段显示「未填写」。
  以邹吉伦（申请 830）为例，只输出邹吉伦 + 配偶夏桂珍，不再出现邹德生/邹风娟/邹秀峰。

- **家庭住址级联「选江苏省却出现牡丹江市」**：`AddressCascader` 的 `withLegacyValue` 会把**任何**
  匹配不到的值塞进下拉当「当前项」，父级已解析、本级已有权威城市列表时仍保留旧值，造成江苏省下
  挂着牡丹江市的跨省串档。现改为：仅在本级区划缺失/为空时才兜底注入历史文本；父级解析成功且拿到
  真实选项后，若当前值不属于该父级则**清空本级及以下**（省→市→县→镇→村逐级对账）。同时修正
  快速切省时旧请求返回覆盖新结果（先取结果、判过 token 再落盘）与 `loaded` 提前记账导致的
  「城市列表空壳」隐患。
- **彩票预测结果页面不显示号码（日志停在子进程最后一行）**：Worker 的 `result.predictions[]` 是
  snake_case（`red_numbers`/`blue_numbers`，legacy `lstm_entry` 输出），Server 把 `result` **原样透传**
  给前端，而 `normalizePrediction` 只认 camelCase（`redNumbers ?? redNumbersJson ?? reds`）→
  解析恒为空 → `predictions=[]` → 页面走「任务已完成，但未返回预测号码」分支，不渲染任何号码，
  `logTail` 自然停在子进程最后一行（用户以为日志断了）。**数据其实早已入库**，实测链路全绿：
  Worker `succeeded`（8.5s，红 3 9 15 18 20 28 / 蓝 16 / 置信度 90.3）、
  Server `19:18:39 彩票购彩入库` + `彩票预测结果入库 Count=1`、`err_20261202.log` 无错误。
  修复：`web/src/api/lottery.ts` 的 `normalizePrediction` 补 `red_numbers`/`blue_numbers` 兜底
  （沿用该函数既有的多形态兼容写法），顺带把算法代号 `lstm` 的展示名映射为「机器学习(LSTM)」
  （原逻辑把代号本身当 `algorithmName` 显示）。
- **打印任务「无定向僵尸」链路收口**（手机端推 3 个任务全部卡 Pending、Agent 从未领取）：
  - **根因**：手机 MAUI 入队时 `PrintJobFactory.ResolveAgentDeviceIdAsync` 按 `machine_name = 本机名`
    查 `nc_sys_print_devices`，手机机器名查不到 → `target_device_id` 落 NULL **仍入队**；
    而 Web Agent 认领 SQL 是 `AND target_device_id = $5`（11-25 起），NULL 永不匹配，
    唯一消费者（MAUI 桌面本机代理，`target_device_id IS NULL`）现网不跑 → 任务永久 Pending。
    web 自己的照片推送（`PhotoPrintService` 的 `target?.DeviceId`）同样会落 NULL。
  - **P1-1 认领兜底**：`ArchivePrintQueueService.ClaimPendingAsync` 改
    `(target_device_id = $5 OR target_device_id IS NULL)` —— 无定向任务由任意在线 Agent 兜底消费，
    与 MAUI 本机代理并存靠 `FOR UPDATE SKIP LOCKED` 保证只有一方认领。
  - **P1-2 重试自愈**：`POST /api/print/jobs/{id}/retry` 对 `target IS NULL` 的任务先按发起人
    默认绑定补写 `target_user_id/target_device_id/target_printer`（新增 `AssignTargetAsync`，幂等），
    Pending 补完即放行（原逻辑只认 Failed，Pending 僵尸连重试入口都没有）；
    `GetByIdAsync`/`GetPagedAsync` 补查三个 target 列（此前实体里恒为 null）。
  - **P1-3 堵源头**：`POST /api/print/jobs` 的绑定拦截从 `useBatch` 放宽到**全部非 open-folder 模式**
    （preview/print/save 无绑定一律 400），不再产出新的僵尸任务。
  - **P3 告警**：任务列表新增 `targetDeviceId` + `orphaned`（无定向且 Pending 超 10 分钟），
    `PrintJobPanel` 桌面表格与窄屏卡片标红「无定向」chip + 悬停说明，按钮由「重试」变为「补发」。
  - **止血实录**：卡住的 282/283/284（证明_死亡情况说明）已按默认绑定固化到设备 7，
    15:32 由「民政办」逐条领取并全部 Completed。
- **异地协助表单 Step5 隐藏「执行判定」入口**：异地协助不走分类认定，原先第 5 步仍显示判定按钮，点了被服务端拦下、而出口「办结」不在同屏，形成死路；改为提示卡「异地协助不走分类认定——请填写基本信息与入户调查，完成后点击底部『办结』」（父组件层拦截渲染，`Step5Classification` 组件不动；与桌面端同口径）。
- **特困供养人员取消备案表审批时间口径修正**：业务审批时间（村委会/乡镇两处共用同键）原取首次审批时间（= 纳入时间），改为**停发办理日**（`stop_date`），与取消时间同口径；`DestitutePrintDataBuilder` 单点修正，退出直出与档案制作中心同时生效。
- **恢复保障「门没开」**：动态管理列表的状态集是 `ActiveStatuses = [Approved, Completed]`，
  **停保档根本进不来** —— 于是核验停止 / 整户停保的逆操作「恢复保障」在页面上无处可点
  （桌面搜索是全状态可见的）。列表新增**「在享 / 已停保」标签页**：
  服务端 `ListAsync` 加 `listScope`（`stopped` → 只列 `Stopped`；参数名避让同方法内的数据范围局部变量 `scope`），
  端点透传 `?scope=`；前端 `el-radio-group` 切标签、切页时重置页码并关详情，
  「已停保」页**不混入待建档/已建档的导入库行**（避免误以为停保档还能从导入库建档），
  副标题与卡片标题随作用域切换。`canManage` 只看权限不看状态，故停保档的恢复保障按钮可正常点按。
- **死亡联动「去处理」丢失死亡预填**：桌面 `ChangeViewModel.HandleDeathChangeAsync` 会把
  `HouseholdDeathPrefill`（死亡日期/时刻/原因/证明编号）带进户主死亡变更页，Web 只
  `router.push('/death/{id}')`，经办人要照着死亡申报重录一遍、时刻还容易录错。
  现改为 push 一个 `?linkage=1` 标记 + 页面加载完后从**服务端既有**
  `GET /death-statements/linkage-tasks?domains=ArchiveHead` 按 `refApplicationId` 取回预填
  —— **不把姓名/身份证等 PII 放进 URL**（URL 会留在浏览器历史与访问日志），
  且该接口自带账号权限与数据范围过滤；日期 `YYYY-MM-DD`、时间 `HH24:MI` 与本页
  `value-format="YYYY-MM-DD HH:mm"` 逐字对齐。预填失败静默降级，不阻断办理。
`ChangeMemberDto` 有 `Relationship/HealthStatus/EmploymentStatus/
  WorkCapacity/EducationLevel/MaritalStatus/PoliticalStatus/MemberCategory` 共 8 个 `*Text`，**唯独漏了 `GenderText`**，
  于是 `ChangeDetailPanel` / `HeadChangeView` / `HouseholdDeathChangeView` / `MemberChangeDialog` 四处的
  `member.gender` 直接把落库的 `Male` 渲染出来。已补 `GenderText`（服务端 `DictValueMapper.ToFormGender`）
  并把四处改为 `genderText || gender` 兜底。
  审计表 A 还列出另外 6 处缺 `*Text`（大学生 `memberCategory`、近亲属 `gender`、档案查询
  `hukouType/gender/ethnicity/applicationReason`、银行流水 `relationship`、月报 `Gender`、临时救助 `hukouType`）
  与 `DictValueMapper`/`DictDisplayHelper` 双轨问题，排在下一批。
`MarkDataCompletedAsync` 的状态回写是
  `CASE WHEN status IN (Approved, Completed) THEN status ELSE Approved END` ——
  **Stopped 落进 ELSE 分支被推进成 Approved**。生产现有 4 行「导入建档 + `data_completed_at`
  为空 + 已 Stopped」的半成品（app 38/40/43/52），一旦触发补全收尾就会被复活成在保，
  既污染在保口径、又违反「停旧建新旧档必须保持 Stopped」。
  触发路径（我上一批接线后概率上升）：`?mode=family-correction` 打开这类档案时
  `ValidateChangeEntryAsync` 的 `IsCompletionMode` 分支会放行（`ApplicationFormService.cs:218`），
  保存即走到这段。
  修法：保持集扩为 `Approved / Completed / Stopped / Refused` —— 只推进 `Draft/Submitted`
  这类未定态，**终态一律保持**。桌面 `NewCosmosCode` 同一函数一字不差，已同步修
  （`NewCosmos` 仓库同批提交）。
成员变更接管链收尾跳
  `/archives/production?applicationId=newId` → `ArchiveProductionView.resolveContext()` 把它解析成
  **`FamilyApplication`**，而桌面走 `ApplicationReviewArchiveParameter(newId, 旧ID, "成员变更")`
  → `InitializeFromApplicationReviewAsync` 把 `_currentBusinessType` 切到 **`EconomicReview`**
  （模板分类 `[分类代码, 经济复核]` + 变动分类集、打印权限 `PRINT_ECONOMICREVIEW`）。
  结果 Web 少了「经济复核」操作位的模板、权限也走错映射。现已补齐：
  - 服务端两个 switch 补 `EconomicReview` 分支（**复用 Family 的装配**——桌面也是同一套
    `LoadApplicationDataAsync`，档案数据完全同源；`BusinessOutputContext` 不含 businessType，
    由 `PrintNavigationData` 单独承载）；`NormalizeBusinessType` 补大小写归一；
    `GET /archives/production` 新增可选 `title`（仅展示：经济复核/成员变更/户主变更）。
  - 前端入口改传 `businessType=EconomicReview&businessId=&title=成员变更`；
    `ArchiveProductionQuery` 加 `title?`。
  - **旧档 ID 不用传**：桌面 `ApplicationReviewArchiveParameter.OriginalApplicationId` 根本没被
    消费（`ArchiveProductionPage.xaml.cs:52` 只转发 `ApplicationId` + `BusinessTitle`，全仓无读取点），
    两边一律从 DB 的 `app.OriginalApplicationId` 读——Web 的
    `ArchiveProductionDataService.OutputFields.cs:430` 已在读，行为与桌面一致。

  `ChangeManagementQueryService.LoadDictionariesAsync` 的 `WHERE category = ANY($1)` 配 `categories.ToArray()`。
  `IDatabaseService` 签名是 `params object?[]? parameters`，C# 对 params **先试常规形式**：`string[]` 能经数组协变
  隐式转成 `object[]`，于是整个数组被当成「参数数组本身」，`$1` 只拿到首个元素 →
  PostgreSQL `42809 op ANY/ALL (array) requires array on right side` → **字典整份加载失败**，
  `Display()` 回退裸 key，页面上所有枚举字段全露英文。生产日志 11-26~11-29 共 21 条该 WRN，一直没人注意。
  - 修①：`LoadDictionariesAsync` 改传 `new object[] { categories.ToArray() }`（仓库既有惯例，
    `SeedMergeService`/`RegionService`/`NewPermissionService` 等处都有同款注释，这处是漏网的）。
  - 修②：`TempReliefService.LoadFiledApplicantIdCardsAsync` 同型隐患（`ledgerIdCards` 也是 `string[]`）一并包一层。
  - 修③：**在 `PostgreSqlDatabaseService.BuildCommand` 唯一收口点加护栏** —— 参数运行时类型不是
    `object[]` 且 SQL 含 `ANY($` 时，抛出带修法指引的 `InvalidOperationException`，
    把晦涩的 42809 换成可执行的提示；只在真用到 `ANY($` 时拦，不误伤「把 `string[]` 当多个标量传」的写法。
    值类型数组（`long[]`/`int[]`）与 `List<T>` 无此协变、本来就正常，全仓逐点核对过。
- **经济复核模式下表单根本存不进去（P0）**：`ApplicationFormModes.IsChangeEntry` 只认
  `family-correction`/`edit-family-info`、**不含 `review`**，而三处写回点（保存 / 分类判定 / 供养方式）
  都拿它当 `allowNonEditable` 用 → `mode=review` 打开已审批档案时，Step3 经济一保存就撞
  「仅草稿状态的申请可以保存」，`ClassifyAsync` 的写回更是**根本没传** `allowNonEditable`
  （`applications.UpdateAsync(application, ct)`），整个经济复核流程卡死。
  现拆成两个正交概念：`IsChangeEntry` 只管**准入校验**（复核保持零准入现状），
  新增 `AllowsNonEditable` 管**写回放行**（三个模式都要），三处调用点全部改用后者；
  复核模式另加一道「仅已审批/已完成档案」状态闸（草稿/停保/不予受理不许被复核写回）。
- **数据补全永远完不成 → 档案卡死在草稿 + 重复建档（P0）**：Web 的补全收尾三件套**一个都没接**——
  Core 里 `MarkDataCompletedAsync`（`ApplicationService.cs:711`）与
  `DeleteImportedFamilyByApplicationAsync`（`ImportedArchiveService.cs:599`）**零调用方**，
  桌面调用点在 `ApplicationFormViewModel.ValidationAndSubmit.cs:549/556`。后果（生产实测）：
  导入建档档案永远 `Draft`、`data_completed_at` 永远空 → `IsCompletionMode` 恒真 →
  **上一批加的分类判定守卫变成永久锁，这些档案永远无法认定分类**；`first_approved_at` 空 →
  不是「过去的在保档案」；导入库源行不删 + 幂等查重带 `AND deleted_at IS NULL`（软删不算）
  → 每点一次「建档并办理」就多一条草稿（源行 2642 已产生 4 条，822/823 是当天删的）。
  现已三处补齐：
  ① `UpdateAsync` 在**同一事务**内接 `MarkDataCompletedAsync`（status=Approved、
  `current_step=6`、`first_approved_at=COALESCE(created_at)` → **纳入时间保持建档时写的
  导入库纳入月份，不被 NOW() 覆盖**）+ `DeleteImportedFamilyByApplicationAsync`，任一失败整体回滚；
  ② 保存结果新增 `completionCompleted`，前端据此提示并**返回动态管理页、不进档案制作**
  （桌面补全分支 `PopAsync` 返回变更页同款——补全是把历史在享档案补进当前库，不是新办业务）；
  ③ `MigrateToCurrentAsync` 加「复活被放弃的软删草稿」守卫（只挑 `status='Draft'`），
  同一来源行从此最多 1 条在用档案。
  存量清理迁移 `014_cleanup_orphan_drafts.sql`（已执行）：删 5 条软删草稿 + 8 行成员，
  备份 `nc_sys_impdraft_apps/members_bak_20261129`；**不动**佟淑华源行 21 的两条——
  那是正常的停旧建新链（38 Stopped 旧档 ← 户主死亡 → 52 Approved 新档），新档复制溯源列所致。

- 统一发布入口改为 `C:\Projects\publish-all.ps1`；发布工具不再执行数据库 SQL。
- 发布工具支持 `.1` / `.2` 独立 SSH 密钥，并自动解析 `C:\Projects` Junction 的真实路径。
- 依赖升级：EPPlus 8.7.3、NPOI 2.8.1、Npgsql 10.0.4、SkiaSharp 3.119.4、PDFsharp 6.5.0；PDFsharp 6.5.0 起改为 AGPL/商业双许可，已按 AGPL 显式加载（`PdfSharpLicenseBootstrap`，本项目 GPL-3.0 与 AGPLv3 兼容）。
- 发布新增**回环下载校验**：Verify 步骤把刚上传的 Windows 安装包 / Android APK 从服务器拉回，与清单、本地文件三方比对 SHA256（`-SkipDownloadVerify` 可跳过）。
- Agent / Shell 改为**单文件压缩发布**（`PublishSingleFile` + `EnableCompressionInSingleFile` + `IncludeNativeLibrariesForSelfExtract`，并去掉 XML 文档），安装包体积显著下降。
- 发布菜单与计划新增「本次涉及的服务器路径」摘要，确认前即可看到会覆盖哪些主机路径。
- Vite 构建显式使用 esbuild 压缩，并移除第三方 license 注释。
- **字典字段值统一规划**：Core 新增 `DictValueMapper` 作为「字典 `item_key`（英文，落库） ↔ `item_value`（中文，展示）」的**唯一换算点**，`ApplicationFormService` 原先散落的 10 组私有 switch 全部改为委托；覆盖身体状况、残疾类型/等级、就业、婚姻、文化程度、政治面貌、民族、家庭关系、性别、户口性质、申请原因。
- 补齐漏转的展示出口：申请详情（成员身体状况/就业状况）、归档生产侧栏（申请原因/户籍类型/性别/民族/婚姻/文化程度）、档案打印文书（性别/婚姻/身体状况/申请原因/成员关系与户口），此前这些位置直接回显英文 key。
- 存量数据清洗迁移 `Migrations/007_dict_value_cleanup.sql`（已执行）：`nc_biz_applications` / `nc_biz_family_members` 的婚姻、文化程度、政治面貌 3 列共 10 处中文脏值归一为字典 key，备份表 `nc_sys_dictfix_bak_20261128`。
- **家庭关系列（`relationship_to_head`）值统一**：写路径 7 处改为落字典 key（`HouseholdHeadResolver`、`FamilyMemberService`×2、`ApplicationService`、`ChangeService.DeathAndQueries`×2 + 死亡登记写入、`ChangeService.RebuildAndReview` 死亡登记写入），杜绝新脏值；展示出口 8 处补 `DictValueMapper.ToFormRelationship`（申请详情、月报家庭关系、快速核验×2、资产核对历史、死亡证明文书×2 与搜索列表、变更审计 JSON）；比较逻辑两套值都认（`IsHeadMember`、月报与动态管理的 SQL 户主判定）。
- **家庭关系显示词表统一**：全仓只保留一份 `DictValueMapper.ToFormRelationship`（Head→本人/户主、Son→子/婿、Daughter→女/媳、Parent→父母/岳父母/公婆）。删除两份重复 switch —— `TempReliefConstants.GetRelationshipDisplayName`（临时救助 12 处调用）与 `ApplicationWorkflowQueryService.RelationshipText`（业务申请工作流列表）改为委托。同步修掉 3 处**拿显示文本比较户主**的隐患：`TempReliefPrintDataBuilder` 文书去重、`TempReliefEndpoints` 成员过滤、`TempReliefFormView` 前端户主判定，全部改为比较字典 key，避免以后换词表时静默失效。`TempReliefConstants.RelationHead` 明确为展示值并改为「本人/户主」。
- **身体状况显示词表统一到字典口径（B 方案，`nc_dict_items.HealthStatuses.item_value` 不动）**：`Healthy`/`Weak` 统一显示为「健康或良好 / 一般或较弱」。改动 `DictValueMapper.ToFormHealthStatus`（直接引用 `HealthStatusConstants.*_DISPLAY`，与 `DictDisplayHelper.GetHealthStatusDisplay`、`PageDefaultValues.HealthOptions`、`DefaultValuesConstants.HEALTH_STATUS` 同源）与前端 `HEALTH_STATUS_OPTIONS`；三处默认值（`formModel.createMember`、`Step2Members`、`CaregiverList`）同步；`normalizeHealthStatus` 保留历史短词「健康 / 一般」作别名归一。此前同一人在申请表单显示「健康」、在月报显示「健康或良好」，现为同一套词。
- 表单默认值对齐：`formModel.createHeadMember` 与 `Step2Members.ensureHouseholdHead` 原先写 `'户主'`，而 `RELATION_OPTIONS` 的 value 是 `'本人/户主'`，导致户主关系下拉选不中、同一表单两种写法并存；现统一写 `'本人/户主'`（并把历史 `'户主'` 一并归一）。
- 存量清洗迁移 `Migrations/008_relationship_cleanup.sql`（已执行）：`nc_biz_family_members` 89 行 + `nc_biz_death_records` 11 行的 `本人/户主`、`本人` 归一为 `Head`，备份表 `nc_sys_relfix_bak_20261128`。全库字典脏值由 13 类降到 2 类。
- 存量清洗迁移 `Migrations/009_other_difficulty_relationship_cleanup.sql`（已执行）：`nc_biz_other_difficulty_persons.relationship` 剩余 3 行转出台账快照（`本人`×1、`本人/户主`×2，均 `id_card = head_id_card`）归一为 `Head`，备份表 `nc_sys_odrelfix_bak_20261128`；该列现 135 行全为字典 key。90 项字典脏值探针复扫仅剩 2 类共 13 行，均为按设计保留（大学生窄选项列、月报显示文本快照）。

- **补全/新增档打印不再输出《档案_变更告知书》（按分类与流程出文书）**：根因两层——
  ① 模板 241 的 `categories` 挂了「新增」，而新增档分类集 = `[classification, 新增]`、
  模板查询是 `categories && $1`（任一命中即入选）→ 借位混入；迁移 `010` 已移除该操作位
  （停保档靠停保码、变动流程靠 `operationOverride`→`DocumentOperationCategories`、
  补打中心靠 `GetReprintDomainCategories`，三条路径均不依赖「新增」；
  桌面端 NewCosmosCode 同一套 `ArchiveCategoryResolver` + `categories && $1`，同步受益）。
  ② Web 端**从未调用** `TemplateApplicability` / `ChangeDocumentApplicabilityService`
  （类注释写着"本期不在此实现"，`using` 引入了却 0 调用），且清单硬编码 `DefaultSelected: true`、
  任务创建直接吃前端 `templateIds` 零校验。现已接线：清单与任务创建共用两层过滤
  （变动文书事实门 + 字段事实门），任一层查询失败即该层放行（宁多打不漏打），
  任务创建侧**明确报错而非静默丢弃**，防经办人漏打文书。
  新增回归锁 `ArchiveCategoryResolverTests`：新增档分类集与 241 的 categories 不得相交，
  同时锁死停保 / 变动两条路径仍能命中。
- **数据补全模式金额锁定（Web 缺桌面 6 条守卫中最要命的一条）**：桌面 `ApplicationFormViewModel.IsCompletionMode`
  在补全模式下禁止分类判定 / 重置分类 / 发起一事一议，保证「补全最终金额不因经济数据变动而改变」；
  Web 端 `ClassifyAsync` 开头只有权限+加载、**零守卫**，而 Step5 判定按钮在 Draft 下可点 ——
  导入建档的草稿（如 SA202605010003，保障金 539 来自导入、收入全 0）一旦点判定就会被按当前收入重算覆盖。
  现已在 `ClassifyAsync` 加同口径守卫（`source_type=ImportedArchive && data_completed_at IS NULL` → 拒绝），
  DTO 新增 `completionRequired`，前端据此禁用 Step5 判定与一事一议并给出提示；
  动态管理入口对未补全导入档改给明确文案「请先补全档案信息」（原为笼统的「仅已审批/已完成档案可办理」）。
- **补全模式入户调查日期未锁定 + 初始步骤不跳第 5 步**：桌面 `ApplicationFormViewModel.Initialization` 在补全模式下把
  调查日期覆写为纳入时间（`created_at` 当日）并置 `IsSurveyDateLocked`，保存时豁免公示窗口校验——因为补全档的调查日
  本就是建档时的历史值，人工改动会挪动批次锚点与公示窗口。Web 端 Step4 日期控件只跟 `busy` 走，`hasContent` 判定
  里日期非空即算有内容，改一次就落库。
  现已三处对齐：① `GetAsync` 补全模式直接返回纳入时间（加载即覆写）；② `SaveSurveyAsync` 增 `lockedSurveyDate` 参数，
  服务端强制覆写（放在 `hasContent` 之后——不会凭空造出调查记录，前端 `disabled` 只是提示）；③ Step4 日期控件
  `dateLocked` 禁用 + 「已锁定为纳入时间」提示。同时补全模式加载后初始步骤直奔第 5 步
  （桌面 `CurrentStep = Completion ? 5`）。
- **补全模式保存按钮文案**：桌面 `IsSaveDraftVisible = !IsCompletionMode` 在补全/复核等模式下**隐藏**保存按钮，
  Web 端不照抄——`nextStep()` 不自动保存，`persist()` 只有「保存草稿 / 分类判定 / 提交归档 / 提交复核」四个调用点，
  而补全模式的分类判定又被锁死，隐藏后补全过程将**没有任何保存路径**，刷新一次就丢进度。
  改为降级文案：补全与复核模式按钮叫「保存」（补的是进度/经济数据，不是草稿），提示与成功/失败文案同步。
- **档案制作中心「返回」回不到保障对象动态管理**：原 `goBack()` 用 `window.history.length > 1`
  判断（浏览器历史，含登录前/刷新/外链，判不准），且链路上没有任何一环携带来源信息——
  即便 `back()` 成功也只退回补全表单，表单返回键又硬编码去业务申请工作流。
  现由动态管理入口带 `returnTo` 逐级透传（动态管理 → 补全表单 → 档案制作中心），
  `goBack()` 优先按 `returnTo` 跳、其次应用内回退、最后才兜底工作流；
  `returnTo` 只接受站内绝对路径，防开放重定向。
- **保障对象动态管理表格「操作」列按钮被裁**：9 列宽合计 1020px > 左栏约 960px，
  而 `.list-card{overflow:hidden}` 直接把最后一列裁掉。列宽压到 810px，并给操作列加
  `fixed="right"`，窄屏下列宽溢出时按钮钉在右侧始终可见。
- 修复从 `C:\Projects` Junction 构建 Vue 时 Vite 报 `index.html` 绝对路径的问题。
- 消除 NuGet 漏洞审计警告 NU1902/NU1903：显式 pin `System.Security.Cryptography.Pkcs` / `System.Security.Cryptography.Xml` 10.0.15、`Microsoft.Build.Tasks.Git` 10.0.404；移除 Agent 多余 PackageReference 消除 NU1510。
- **修复发布脚本漏传静态文件**：原逻辑只把 `index.html` 发到 `.1`、只把 `assets/` 发到 `.2`，导致 `download.html`、`terminal/`、`images/`、`splash/` 线上 404 或被 `.1` 的 SPA 兜底吞成 `index.html`；现改为 `.1` 收根目录所有文件、`.2` 收所有静态资源目录，并逐文件 SHA256 校验。
- **回退 Agent/Shell 单文件压缩**：`PublishSingleFile + EnableCompressionInSingleFile` 反而使安装包变大（Shell 98.6→127.1MB、Agent 49.3→61.8MB，.NET 单文件自带压缩后 lzma2 已压不动），恢复散文件夹 + Inno `lzma2/max`，仅保留 `PublishDocumentationFiles=false`。
- **消除编译警告**：删除 Office 侧重复的 `IArchivePhotoService`（CS0436 ×3，且同名类型分叉会让 Agent 未来触发 CS0433 硬错误）、`HukouType.Normalize` 参数改可空（CS8604）、`RemoteAssistanceRules.Resolve` 调用点补空值（CS8620）；Web 构建现为 **0 警告 0 错误**。
- **低收入人口认定申请「身体状况」显示英文且联动失效**：根因是表单值（中文档位）与库内 Core key（`Healthy`/`Weak`/`SevereIllness`…）两套词表，任一出口漏转就回显英文，且前端派生覆盖守卫只认中文、把英文当历史值拒绝覆盖。现前端 `form/healthStatus.ts` 新增 `normalizeHealthStatus`/`normalizeDisabilityType`/`normalizeDisabilityLevel` 归一（英文 Core key、旧字典显示值一并识别），`deriveHealthStatus` 先归一再走守卫，`formModel.normalizeForm` 在加载时对申请人/成员/赡养人/照料人统一归一；后端 `HealthStatusDeriver` 覆盖守卫改按 Core key 白名单。

---

## [2.0.20261126] - 2026-11-26

### 新增

- 纳入统一发布入口 `C:\Projects\publish-all.ps1`（构建、上传、校验、可选清理）。

### 变更

- 数据库迁移 SQL 不再随发布工具执行；Schema 改由开发期 `src/NewCosmos.Server/Migrations` 与 `Resources/Schema` 维护。

### 修复

- 版本一致性检查补充 Inno Setup 与 package-lock 根版本校验。
