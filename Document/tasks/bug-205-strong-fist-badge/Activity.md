# 工作记录 · #205 白金徽章「强拳」

## 核查结论与实证根因

只读核查基线 PVF：`E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf`（MD5 `83E4735C8980F731146713E011D18D93`，与 Issue #205 所述线上 PVF 一致）。

### 1. PVF 与全渠道现状（CurrentImplementation / PVF 只读核查）

- **两枚模板均存在且脚本引用完全对称**：
  - `10095021`（`stackable/10095021.stk`）：`[name] 白金徽章 [强拳]`、`[grade] 4`、`[rarity] 6`、`[usable job] [all]`、`[attach type] [trade delete]`、`[stackable type] [avatar emblem] 0`、`[avatar emblem target type] [S socket]`、`[icon] emblem_platinum.img 173`、`[enchant]` 四维 `+8` + `[skill levelup] [at fighter] 37 1`（男格斗家「强拳」Lv+1）。
  - `10095082`（`stackable/10095082.stk`）：除 `[icon] 182` 与 `[skill levelup] [fighter] 37 1`（女格斗家「强拳」Lv+1）外其余声明完全一致。
  - 技能表核对：`skill/FighterSkill.lst` 37（`Fighter/SlowDownPowerUp.skl`）与 `skill/ATFighterSkill.lst` 37（`ATFighter/SlowDownPowerUp.skl`）的 `[name]` 均为 `强拳`。
  - 全归档扫描：引用 `10095021` 与 `10095082` 的脚本完全重合（共 16 个文件）：`stackable/stackable.lst`、`etc/itemdictionary/(r)stackabledictionary.etc`、`etc/avatardisjoint/emblemlistinfo_3/4/5.etc`、`stackable/10095588..10095593.stk`、`stackable/10098001.stk`、`10098444.stk`、`10101819.stk`、`10007852.stk`、`10008885.stk`。
- **性别职业映射一致，无错位**：`character/character.lst` 中 `1 = Fighter.chr`（`[fighter]`，女格斗家）、`7 = ATFighter.chr`（`[at fighter]`，男格斗家）；服务端 `ArchiveJobFamilyTokens`、`PvfPackageOpeningDefinitionSource.JobNames` 与 `PvfJobSkillVocabulary`（原 `PvfItemTooltipSource.Male`）均保持一致。
- **游戏内获取与使用路径核查结果（无缺陷）**：
  - **梦想白金徽章礼盒（`10007852`、`10008885`）**：`[booster selection]` 分类 `(1, 1)`（格斗家(女) → 散打）含 `10095082`，`(7, 1)`（格斗家(男) → 散打）含 `10095021`；`PvfPackageOpeningDefinitionSource` 与 `PackageOpeningRuleService.Roll` 按分类坐标准确放行。
  - **徽章合成/转换（`10095588..10095593`）与时装分解（`emblemlistinfo_3/4/5.etc`）**：均同时包含 `10095021` 与 `10095082`（合成权重同为 22，均归入 grade 4 白金池）。
  - **拍卖行**：两枚徽章 `[attach type]` 均为 `[trade delete]`，按规则不可上架。
  - **落位与镶嵌（`0x00C9` / `0x0379`）**：两枚徽章均解析为 `ItemKind = 9`（主背包徽章栏 `AvatarEmblem`）、`EmblemTypes = 16`（`[S socket]`），可直接镶嵌到开孔/自带 S 孔的稀有装扮（写入 `AvatarDetail.JewelSocket`）或辅助装备/魔法石（写入 `EmblemId1`）。服务端仅持久化并投影徽章 ID，技能等级加成由 A21 客户端读取 PVF 生效。

### 2. 证实的两处服务端/后台缺陷

1. **玩家自助后台同名去重吞掉女格斗家白金徽章（主因）**：
   - `PlayerPortalMailDomainService.SearchItemsAsync` 固定以 `GroupByName = true` 检索目录（`other` 分类默认开启，徽章允许玩家自助邮寄）。
   - `ItemCatalogDomainService.GroupedAsync` 原实现**仅按显示名称 `entry.Name` 合并**并取 `ItemId` 升序首项作为唯一代表。因为 `10095021`（男格斗家）小于 `10095082`（女格斗家），且两者均叫 `白金徽章 [强拳]`，搜索「强拳」时只返回 1 行 `10095021`，`10095082` 完全不可见、不可选。
   - 扫描 0.4.2 PVF 确认同类受影响范围：共 78 组同名但 `[skill levelup]` 职业不同的白金徽章（覆盖男女格斗家强拳/柔化肌肉/弱点感知/风之气息/暴力抓取、男女神枪手死亡左轮/潜能爆发/机械改良、黑暗武士/魔枪士破灭斩等）。
2. **后台物品检索列表与悬浮说明无法区分同名白金徽章归属职业（次因）**：
   - `10095021` 与 `10095082` 的 `[usable job]` 均为 `[all]` 且无 `[explain]`，四维 `+8` 与 `[skill levelup]` 写在 `[enchant]` 子块内。
   - `PvfItemTooltipSource.Read` 原先只扫描根节，完全跳过 `[enchant]`，导致 GM 后台与玩家后台悬浮说明里两枚徽章显示完全一致且属性为空；列表项也未标注职业。

## 本地修复摘要

- 抽取共享内部词汇表 [PvfJobSkillVocabulary.cs](../../../Server/src/Dfo.Server.Infrastructure/Content/PvfJobSkillVocabulary.cs)，统一 `character.lst` 性别职业显示名、`skilllist.lst` 技能名懒缓存，以及跳过嵌套 `[if]/[then]` 的 `[enchant]` 直接子节读取。
- 扩展 `ItemCatalogEntry` 增加可选 `Jobs` 字段（为 null 时 JSON 省略，兼容既有结构）；`PvfItemCatalogSource` 为带 `[skill levelup]` 的 `[avatar emblem]` 填充职业列表，并在 `WarmAsync` 中一并预热 `jobs`（对应预热登记改为 `Direct`）；`ItemCatalogDomainService.GroupedAsync` 按 `(Name, 规范化 Jobs)` 分组，保留同名不同职业白金徽章各自成行，同时继续合并同职业或无职业差异的等价同名变体（如 `辅助装备任务完成券`、`白金徽章 [快速拔枪]` 同性别重复项）。
- 更新 `PvfItemTooltipSource.Read` 读取堆叠物 `[enchant]` 直接子节静态属性与 `[skill levelup]`（输出如 `格斗家（男） 强拳 Lv+1` / `格斗家（女） 强拳 Lv+1`），并在 `[usable job]` 为 `[all]` 时以技能职业回填 `tooltip.Jobs`；其仅用于 HTTP tooltip 路由的 `_skillListPaths` 按既有 `_jobs`/`_paths` 口径纳入预热豁免表。
- 更新 `Web/gm-admin`：`ItemSearch.tsx` 在元信息展示 `entry.jobs`、`itemInfo.tsx` 对带 `jobs` 的非装备提示也展示职业、`PlayerPortalAdminView.tsx` 的单物品规则分组键纳入 `jobs` 并展示职业标签。
- 同步更新 [knowledge/architecture/pvf-and-gm-tooling.md](../../../knowledge/architecture/pvf-and-gm-tooling.md) 关于玩家后台按显示名合并的描述。

## 自动化复查结果

变基至最新 `origin/main`（`c80409e`）后，在当前独立工作树下使用 `PVF_ARCHIVE_PATH = E:\Project\DNF\ClientStore\versions\content\0.4.2\Script.pvf` 与隔离临时库执行：

```powershell
$env:PVF_ARCHIVE_PATH = 'E:\Project\DNF\ClientStore\versions\content\0.4.2\Script.pvf'
python -B Tool/ProjectReferences/check.py
dotnet test Server/86JP.Server.slnx --filter 'Category=Unit' --nologo
dotnet test Server/tests/Dfo.Server.Infrastructure.Tests --no-build --filter 'FullyQualifiedName~PvfItemTooltipSourceTests' --nologo
dotnet test Server/tests/Dfo.Server.Application.Tests --no-build --filter 'FullyQualifiedName~ItemCatalog|FullyQualifiedName~EquipmentSocketTests|FullyQualifiedName~PlayerPortal' --nologo
dotnet test Server/tests/Dfo.Server.Host.Tests --no-build --filter 'FullyQualifiedName~ItemCatalogHttpTests|FullyQualifiedName~PlayerPortalMailCatalogHttpTests|FullyQualifiedName~GmItemTooltipHttpTests|FullyQualifiedName~PlayerPortalMailHttpTests|FullyQualifiedName~GmPlayerPortalHttpTests' --nologo
Set-Location Web/gm-admin
npm test
npm run build
```

- `Tool/ProjectReferences/check.py`：通过（14 个生产项目、35 条直接引用白名单全部合规）。
- `Server/86JP.Server.slnx --filter 'Category=Unit'`：全方案 **3589 / 3589 通过，0 跳过**（含 `Dfo.Server.Host.Tests` 152 / 152 中的 `ContentWarmupTests` 及 `Dfo.Server.Application.Tests` 2083 / 2083 中的全部架构守护）。
- `Dfo.Server.Infrastructure.Tests`（`PvfItemTooltipSourceTests`）：通过 5 / 5，跳过 0（含 `Emblem_tooltip_reads_enchant_stats_skill_levelup_and_skips_nested_if_then` 与 0.4.2 实档案 `Real_pvf_strong_fist_emblems_report_distinct_fighter_genders_and_skill_levelup`）。
- `Dfo.Server.Application.Tests`（`ItemCatalog|EquipmentSocketTests|PlayerPortal`）：通过 75 / 75，跳过 0（含 `ItemCatalogGroupingTests`、`EquipmentSocketTests` 真实 0.4.2 PVF 礼盒/合成/分解/双 S 孔镶嵌回归）。
- `Dfo.Server.Host.Tests`（目录/说明/玩家后台 HTTP 回归）：通过 30 / 30，跳过 0（含 `ItemCatalogHttpTests.Grouped_search_keeps_male_and_female_strong_fist_platinum_emblems_distinct_and_sendable`、`PlayerPortalMailCatalogHttpTests`、`GmItemTooltipHttpTests`、`PlayerPortalMailHttpTests`、`GmPlayerPortalHttpTests`）。
- `Web/gm-admin`：Vitest 19 / 19 文件、216 / 216 用例全部通过；`tsc --noEmit && vite build` 构建 0 错。

## 简短实机与后台验收步骤

前置：在隔离测试环境启用本分支服务端与前端构建产物，加载线上同版 0.4.2 PVF，并准备 1 名已转职散打（武神）的女格斗家角色（持有带 S 孔的稀有装扮上衣/下装或已开孔辅助装备/魔法石，以及可选的梦想白金徽章礼盒 `10007852` / `10008885`）。

1. **玩家自助后台检索与发送**：登录玩家后台进入「发邮件」，搜索 `强拳`。确认结果同时出现两行 `白金徽章 [强拳]`，分别标注 `格斗家（男）`（`10095021`）与 `格斗家（女）`（`10095082`）；悬停两枚图标确认说明分别显示四维 `+8` 及 `格斗家（男） 强拳 Lv+1` / `格斗家（女） 强拳 Lv+1`。选中 `10095082` 发给女散打。
2. **GM 后台核对**：在 GM「发邮件 → 添加物品」与「玩家后台 → 单物品规则」分别搜索 `强拳` 与 `辅助装备任务完成券`，确认两枚强拳徽章均各自显示职业、而 `辅助装备任务完成券` 仍合并为一行。
3. **A21 实机领取与镶嵌**：女散打登录游戏从邮箱领取 `10095082`（落入徽章栏），确认游戏内悬浮提示为女格斗家「强拳 Lv+1」；将其镶嵌到已开 S 孔的稀有装扮或辅助装备/魔法石，穿戴后打开技能栏确认「强拳」实际等级 `+1`，正常退出重登后仍保持。
4. **（可选）梦想白金徽章礼盒核对**：使用 `10007852` 或 `10008885`，在「格斗家(女) → 散打」下选择「白金徽章 [强拳]」，确认获得 `10095082`。

## 2026-12-24 用户实测确认

- **环境与对象**：#205 隔离服（原候选 `b05e1d0`）、0.4.2 PVF、`Client-205`、角色 `Fist205`。
- **玩家后台 HTTP 检索与发放**：用户明确跳过浏览器 Web UI 手测。父线程通过玩家后台 HTTP 接口检索「强拳」得到 `10095021`（`格斗家（男）`）与 `10095082`（`格斗家（女）`），成功邮寄后者 ×1；用户确认在客户端能看到该徽章。
- **A21 实机开孔与镶嵌**：服务端日志 `08:57:48` 记录 `0x037A` 开孔一次、`09:01:42` 记录 `0x0379` 镶嵌一次；隔离库只读核对名将之兵书 UID `5` 已镶嵌 `10095082`，UID `6` 保持空孔，开孔工具数量 `2 → 1`。
- **用户反馈与覆盖边界**：用户最终反馈「符合预期」，并授权进入后续 PR 与合并收尾。该轮未逐项记录技能栏「强拳」具体等级读数、正常退出重登后保持、梦想白金徽章礼盒实机开启及浏览器 Web UI 手测（用户明确跳过）。
