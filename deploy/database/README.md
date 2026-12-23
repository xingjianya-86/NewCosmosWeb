# 数据库维护

> 2026-11-27 起，**一键发布不再执行数据库 SQL**。
> 本目录只保留备份工具；Schema 结构在开发期随代码维护。

## 1. Schema 权威来源

| 内容 | 位置 |
|---|---|
| 表 / 列 / 索引定义 | `src/NewCosmos.Server/Resources/Schema/**/*.yaml` |
| 随服务端启动执行的增量迁移 | `src/NewCosmos.Server/Migrations/*.sql` |
| 业务口径与迁移说明 | `docs/MIGRATION_LOG.md`、`docs/SCHEMA_RECONCILIATION.md` |

开发期新增表/列时，优先改 Schema YAML；需要一次性数据修正时，在
`src/NewCosmos.Server/Migrations/` 下按序号新增 SQL，并确认
`NewCosmos.Server.csproj` 会把它复制到发布目录（当前是逐条显式列举，
新增 .sql 必须同步补一条 `None Update` 条目，否则不会进发布目录）。

`NC_AUTO_MIGRATE=true` 时服务端启动会按文件名顺序执行 `Migrations/*.sql`；
生产环境迁移完成后请改回 `false`。

当前迁移清单（按执行顺序，均幂等、可重复执行）：

| 序号 | 文件 | 内容 |
|---|---|---|
| 001 | `001_printer_binding.sql` | 打印机绑定（按 `user_id + device_id + printer_name` 绑定本机打印机） |
| 002 | `002_elderly_certification.sql` | 高龄认证（认证记录相关表/列） |
| 003 | `003_elderly_info_change.sql` | 高龄信息变更（变更记录相关表/列） |
| 004 | `004_device_capabilities.sql` | 设备能力列（`nc_sys_print_devices.capabilities_json`，Agent 心跳能力上报） |
| 005 | `005_ai_judgment_cache.sql` | AI 判定缓存表（重病判定结果缓存） |
| 006 | `006_remote_assistance.sql` | 异地协助轻流程分支（`application_type` 列） |
| 007 | `007_dict_value_cleanup.sql` | 字典字段值统一：历史中文脏值 → `nc_dict_items.item_key`（幂等 UPDATE） |
| 008 | `008_relationship_cleanup.sql` | 家庭关系列统一：历史中文关系值 → `FamilyRelationships.item_key`（幂等 UPDATE） |
| 009 | `009_other_difficulty_relationship_cleanup.sql` | 其他困难台账人员表关系列统一 → `FamilyRelationships.item_key`（幂等 UPDATE） |
| 010 | `010_template_change_notice_categories.sql` | 模板 241《档案_变更告知书》移除「新增」操作位，防新增档混入变动文书（幂等 UPDATE） |
| 011 | `011_economic_review_snapshots.sql` | 经济复核「覆写前旧值」快照表（幂等 CREATE，Review 模式固化/复核后清除） |
| 012 | `012_change_category_cleanup.sql` | `nc_biz_change_records.change_category` 空串归一为 NULL（2 行历史脏值，备份表 `nc_sys_change_catfix_bak_20261129`） |
| 013 | `013_web_migrations_registry.sql` | 建 Web 侧迁移登记表 `nc_sys_web_migrations` 并回填 001~013 |
| 014 | `014_cleanup_orphan_drafts.sql` | 清理重复建档留下的 5 条软删草稿（备份 `nc_sys_impdraft_apps/members_bak_20261129`；含文件末尾自登记） |
| 015 | `015_dict_key_display_cleanup.sql` | 字典词表残留清洗：`relationship_to_head` 中文残留 37 行 → `FamilyRelationships.item_key`、`gender` 的 `Male/Female` 裸码 → 男/女、临时救助 `hukou_type` `Rural/Urban` → 农村/城镇（备份 `nc_sys_dictfix_members/apps/death/temp_bak_20261129`；含文件末尾自登记；①段 `共同生活成员→Other` 属语义判断，执行前确认） |
| 016 | `016_income_source_cleanup.sql` | 主要收入来源统一：`family_members/caregivers/guardians.main_income_source` 与 `applications.income_source` 的**词表内 5 个中文值** → `IncomeSources.item_key`（自由文本「务农/务工/养老金…」不碰，属开放词表；备份 `nc_sys_incomesrcfix_bak_20261202`（table_name+row_id 可回滚）；含文件末尾自登记。**✅ 2026-12-02 已执行**：实测 0 行命中（该列本就全是 key/空）→ 20×`UPDATE 0`、备份表 0 行、登记成功，实测数已回填文件头注释） |
| 017 | `017_income_detail_keys.sql` | 收入明细枚举字段统一：`labor_incomes.income_sub_type`、`business_incomes.vendor_type`、`property_incomes.income_type`、`transfer_incomes.income_type`、`rigid_expenditures.expenditure_type` 的已知中文/别名 → Core 英文 key；新增 `business_incomes.business_entity_type` 列。实测 37 行命中（labor 10 / property 1 / transfer 26 / business 0 / rigid 0）；备份 `nc_sys_incomedetailfix_bak_20261203`（table_name+row_id+column_name 可回滚）；含文件末尾自登记。**✅ 2026-12-03 已在 192.168.0.2:5432/new_cosmos 执行**：备份 37 行、UPDATE 37 行、新列已建、登记成功 |
| 018 | `018_transfer_income_total_fix.sql` | 转移收入「计入收入」修正：月收入体系下 `total_amount = monthly_amount`，修正旧 Web 未回算导致的 0.00；按 Core 同口径重算受影响申请的收入汇总。实测 2 行命中（申请 829：53.77/21.28），备份 `nc_sys_transferincomefix_bak_20261203`（table_name+row_id+application_id 可回滚）；含文件末尾自登记 |
| 022 | `022_elderly_cert_four_check.sql` | 高龄认证四要素：导入行加 `raw_location/check_status/check_note`；一人一份照片（先软删同人旧图，再把唯一索引改为 `(task_id)`） |
| 029 | `029_fix_hukou_zhumu_default.sql` | 户籍地默认“柞木村委会”修复：旧表单默认首项村导致 25 条申请户籍村/地址写错，另 4 条杨志伍户籍文本混拼；按户主居住村白名单修正主表 `hukou_*` 与家庭成员行（备份 `nc_sys_hukoufix_bak_20261223_apps/members`；单事务 + 前后断言 + 幂等；含文件末尾自登记）。**✅ 2026-12-23 已执行**：主表更新 29 行、有效成员行更新 58 行（备份 29/58 行），软删成员行未动；执行后同类不一致残留 0 |
| 030 | `030_fix_hukou_batch3_zhumu_default.sql` | 第三批户籍默认柞木修复：100 苏建宝→柳毛、101 张义华→土甸子、102 孙文堂→三道、103 李玉兰→宝山、114 李玉梅→万寿、817 冯剑→三道；修正主表 `hukou_*` 与户主成员空户籍行（另 104/105/811 居住地即柞木，不改）。备份 `nc_sys_hukoufix3_bak_20261223_apps/members`；单事务 + 前后断言 + 幂等 + 登记。**✅ 2026-12-23 已执行**：主表更新 6 行、户主成员行更新 6 行 |
| 031 | `031_report_date_late_report.sql` | 月报补报归属：`nc_biz_applications` 新增可空列 `report_date`（漏报补报时人工指定月报归属日，NULL 按原业务日期）；吕世学（申请848，实际死亡2026-09-24）村级漏报，仅填 `report_date=2026-12-19` 并追加死亡/变更备注留痕，**不改 death_date/stop_date/change_date**。月报停保汇总/自然减员/退出纠治/统计改按 `COALESCE(report_date, 原业务日期)` 归属。备份 `nc_sys_reportdatefix_bak_20261223`；单事务 + 断言 + 幂等 + 登记。**✅ 2026-12-23 已执行**：report_date 列已建，申请848 report_date=2026-12-19，真实日期均保持 2026-09-24；`nc_biz_monthly_reports` stopped_archives 2026-10 7→6、2026-12 9→10 |

首次部署沿用 `NC_AUTO_MIGRATE=true` 跑完上述迁移后改回 `false`
（见仓库根 `deploy/README.md` 第 5 节第 3 步）。

## 1.1 迁移登记对账

两个仓库共享同一个 `new_cosmos` 库，但迁移各存一套、**登记表也各存一张，勿混用**：

| | 仓库 | 迁移目录 | 登记表 | 对账工具 |
|---|---|---|---|---|
| 桌面 | `NewCosmosCode` | `docs/migrations/*.sql` | `nc_sys_migrations` | `deploy\check_migrations.ps1`（`-Verify` 结构核验、`-Mark` 登记） |
| Web | `NewCosmosWeb` | `src/NewCosmos.Server/Migrations/*.sql` | `nc_sys_web_migrations` | 见下方对账 SQL |

**为什么分两张表**：`check_migrations.ps1` 会把「登记表有、`docs/migrations` 没有」的行当
**孤儿**黄字报出。把 Web 的 `001~013` 塞进 `nc_sys_migrations` 只会制造假警报；
而且 `002/003/005/006` 与桌面 `20261126_elderly_certification`、`20261126_elderly_info_change`、
`20261112_ai_judgment_cache`、`20261127_remote_assistance` 是**同一件事的两份拷贝**，登记两遍即重复计数。

**约定：每个新 Web 迁移的 SQL 末尾追加**（生产 `NC_AUTO_MIGRATE=0`，一律手工 `psql -f` 执行，
执行器代记不可靠，所以登记必须写在迁移文件里）：

```sql
INSERT INTO nc_sys_web_migrations (file_name, applied_by)
VALUES ('0NN_xxx.sql', 'migrate') ON CONFLICT (file_name) DO NOTHING;
```

对账（两个方向都应为 0）：

```sql
-- ① 文件有、登记无（漏登记）
SELECT m.file_name FROM nc_sys_web_migrations m RIGHT JOIN (
  SELECT unnest(ARRAY['001_printer_binding.sql'/* …以此类推，列出 Migrations/*.sql */]) AS file_name
) f ON f.file_name = m.file_name WHERE m.id IS NULL;

-- ② 登记有、文件无（孤儿）
SELECT file_name FROM nc_sys_web_migrations
 WHERE file_name NOT IN (/* Migrations/*.sql 文件名列表 */);
```

> 实操上更省事：`SELECT file_name FROM nc_sys_web_migrations ORDER BY id;` 与
> `ls src/NewCosmos.Server/Migrations/*.sql` 目视比对即可（当前 13 = 13）。

## 2. 手工执行 SQL

确实需要手工执行时：

```bash
# 1) 先备份
sudo /usr/local/sbin/newcosmos-pg-backup
# 或者：
pg_dump -h 10.110.0.2 -U newcosmos -d newcosmos -Fc \
  -f /srv/newcosmos/backups/postgres/manual_$(date +%Y%m%d_%H%M%S).dump

# 2) 执行
psql -h 10.110.0.2 -U newcosmos -d newcosmos \
  -v ON_ERROR_STOP=1 -f path/to/change.sql

# 3) 验证
psql -h 10.110.0.2 -U newcosmos -d newcosmos -c '\d+ 目标表'
```

约定：

- 使用 `CREATE ... IF NOT EXISTS` / `ADD COLUMN IF NOT EXISTS`，保证可重复执行；
- 含 `TRUNCATE` / `DELETE` / `DROP` 的一次性脚本不要放进自动迁移；
- 执行前必须备份，执行后抽查关键表与索引。

## 3. 备份

`backup.sh` 在 `.2` 宿主机运行，负责：

- `pg_dump -Fc` 到 `/srv/newcosmos/backups/postgres`；
- 先写 `.partial`，成功后原子改名；
- `pg_restore --list` 校验归档；
- 生成 `.sha256`；
- 按 `NC_BACKUP_RETENTION_DAYS` 清理旧备份；
- 拒绝写入 nginx 公开目录。

安装与 cron 配置见仓库根 `deploy/README.md` 第 7 节。

## 4. 一键发布

统一入口是 `C:\Projects\publish-all.ps1`（不在本仓库内）。
它只负责构建、上传、校验和可选的磁盘清理，**不会执行任何 SQL**。
