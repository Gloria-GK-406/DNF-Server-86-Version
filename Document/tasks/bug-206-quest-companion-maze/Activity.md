# Activity & Verification Log — Issue #206

- **分支**: `t3/quest-maze-entry`
- **初始基线**: `b1ed61fffe4c4cb66169b744a9186a9cf168dbd3`（初版候选提交 `9784aef`）
- **当前基线**: 已变基至最新 `origin/main`（`b360af8`，无冲突）
- **最近更新**: 2026-12-24

## 1. 静态与全量 PVF 普查记录

- **PVF 样本**：`E:\Project\DNF\ClientStore\mounts\dev\content\Script.pvf`（只读挂载）与 `E:\Project\DNF\ClientStore\versions\content\0.4.2\Script.pvf`（线上/隔离服 0.4.2 实档案）。
  - 普查全部 1051 个 DGN 文件中的 `[escape hell]`：854 缺省、197 声明为 `1`（部分文件同作用域重复声明，已移除 `Unique` 限制并保留末值）。
  - 普查全部 8 条远古新手同行任务（`12001`–`12007`、`12027`）与全库所有 `[quest connection]` / `[clear map]` 任务，确认 `12003` 为 `Sub` 品级，确认 18 条 `Epic` 与 26 条 `Circle` 同样属于 `[clear map] + [sub type] 0 + 同行 APC`。
- **A21 客户端静态反汇编**：`E:\Project\DNF\ClientEvidence\dumps\dnf-dump-20260822-184128-028-16280\DNF-memory-rva.bin`（SHA-256 `9377C89C…0584`）。
  - `OnClearMap`（`VA 0x00E601B0`，`clear map` 段 `0x00E60843..0x00E6089A`）按 `subType == 0` 分支至 `CheckClearMapWithCompanion`（`VA 0x00E543C0..0x00E545B0`），仅当 `int_data[1..N-1]` 全员存活时调用 `0x00E53B80` → `SendSetQuestTrigger`（`0x0107EC90`）发 `CMD 0x0021`。
  - `CAICharacter::Die`（`VA 0x018E0EC0..0x018E0F5E`）受 `+0x49D4` 门控，`0x0199F230..0x0199F259` 过图时清零同行 APC 的 `+0x49D4`。
- **70 参考服务端反汇编**：`Research/1995chen-dnf/other/等级补丁/70/df_game_r`（SHA-256 `CF45F4E8…2EB7`）。
  - `CBattle_Field::GetAppropriateMaze`（`0x082FF128`）校验练习模式、`[escape hell]`（`MazeScript+0x70`）及组队 `[cant giveup] 1`。
  - `UserQuest::set_trigger`（`0x086AC6AC`）与 `check_quest_type_condition`（`0x086ACE46`）对 `type == 3` 校验 `int_data[0] == clearedMapId`。

## 2. 2026-12-24 用户实测确认

- **测试环境**：2026-12-24，隔离服 `0.4.2` PVF，A21 `Client-206`，`CH100`，王的遗迹（DGN `33`）。
- **已实机确认项**：
  - `Save206`：普通选图进入迷宫 `1`，保护丽贝卡存活通关后，任务 `12001` `trigger=0`（达标）。
  - `Fail206`：普通选图进入迷宫 `1`，用户确认丽贝卡已死，通关后任务 `12001` `trigger=1`（未计完成）；期间仍播放各房间剧情，用户明确接受该表现，不改对白。
  - 用户明确结论：「全部符合预期可以合并206了」，授权进入 PR 与合并收尾。
- **未逐项实机复核边界（不作推定）**：
  - 无任务普通选图对照、深渊/练习模式、同类同行远古任务（`12002`–`12007`）、循环同行任务（如 `14811`）本轮未逐项实机复核，仍保持静态分析与自动化回归证据分级。
  - 保留已知限制：DGN `1507`（任务 `12027` 兰蒂卢斯的鹰犬）已路由至迷宫 `1`（Boss `35064`），但其同行 APC `11521`（贝利特）声明于 `layered 0 0 15283 13413` 的多层起始房 `13413`，需后续独立支持 `layered` 多层切房。

## 3. 变基后自动化回归与架构守卫记录（基线 `origin/main` `b360af8`）

变基后排查并修复了 `GameSetQuestTriggerCommand.cs` 中两处 `runs.Find(...) is { }` 触发 `ActivityAdmissionSourceTests` 源码扫描的问题（改用与 `DungeonClearCommandProjection` / `MirrorQuestNotifications` 一致的局部变量读态形态，不放宽架构守卫）。随后在当前独立工作树全量复跑：

| 检查项 | 命令 / 范围 | PVF 路径 | 结果 |
|---|---|---|---|
| 项目引用分层检查 | `python -B Tool/ProjectReferences/check.py` | N/A | **通过**（14 个生产项目、35 条直接引用） |
| 全解决方案 CI 同口径单测 + 架构守卫 | `dotnet test Server/86JP.Server.slnx --filter 'Category=Unit' --nologo` | 无（同 Linux CI） | **3592 通过 / 0 失败 / 3 跳过**（含 `Dfo.Server.Protocol.Tests` 1212/1212、`Dfo.Server.Application.Tests` 2089/2089、`Dfo.Server.Host.Tests` 149/152 仅 3 条需 PVF 跳过） |
| Infrastructure 副本内容回归（含全库 1051 个 DGN 扫描） | `Dfo.Server.Infrastructure.Tests` (`FullyQualifiedName~Dungeon`) | `ClientStore\versions\content\0.4.2\Script.pvf` | **230 / 230 通过** |
| Application 迷宫、清图、触发器、循环、深渊、#149 日常、命令架构守卫 | `Dfo.Server.Application.Tests` (`DungeonStructureRuleServiceTests`, `QuestMapClearTests`, `QuestTrigger*`, `CycleQuestFlowTests`, `CommandHandlerArchitectureTests`, `HellDungeon*`, `OrdinaryDailyQuest*`) | `ClientStore\versions\content\0.4.2\Script.pvf` | **304 通过 / 0 失败 / 3 跳过**（注：3 条跳过为需任务修复 PVF 的巨龙任务 `20728`；`Actual_awakening_quest_975` 因 0.4.2/dev PVF 将 975 改为 `[seeking]`，初版已于 `DNFClient-A21-upstream\Script.pvf` 单独验证 1/1 通过） |
| Protocol 任务与副本回归 | `Dfo.Server.Protocol.Tests` (`FullyQualifiedName~Quest\|FullyQualifiedName~Dungeon`) | `ClientStore\versions\content\0.4.2\Script.pvf` | **1059 / 1059 通过** |
| Host 全部架构守卫 | `Dfo.Server.Host.Tests` (`FullyQualifiedName~Architecture`) | `ClientStore\versions\content\0.4.2\Script.pvf` | **38 / 38 通过** |

### 关于此前 `Clearing_a_quest_removes_it_from_the_offered_set`（42/30）核实结论

- 已核实为**基线既有问题**，与 #206 无关：
  1. 该用例仅调用 `WorldContentEntryRuleService`、`QuestAvailabilityRuleService`、`QuestOfferDomainService` 与 `PvfQuestDefinitionSource`（`Subject(level: 40)`），`git diff origin/main..HEAD` 确认 #206 未修改其中任何文件。
  2. 在 `dev` PVF、`0.4.2` PVF 与 `DNFClient-A21-upstream` PVF 上均复现 `Expected: 42, Actual: 30`，系主干既有可接任务过滤口径与旧常量 `42` 失配；本 PR 不擅自修改主干无关基线测试。
