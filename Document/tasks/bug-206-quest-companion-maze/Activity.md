# Activity & Verification Log — Issue #206

- **分支**: `t3/quest-maze-entry`
- **基线提交**: `b1ed61fffe4c4cb66169b744a9186a9cf168dbd3`（`git merge --ff-only` 对齐）
- **验证时间**: 2026-12-23

## 1. 静态与全量 PVF 普查记录

- **PVF 样本**：`E:\Project\DNF\ClientStore\mounts\dev\content\Script.pvf`（只读挂载）。
  - 普查全部 1051 个 DGN 文件中的 `[escape hell]`：854 缺省、197 声明为 `1`（部分文件同作用域重复声明，已移除 `Unique` 限制并保留末值）。
  - 普查全部 8 条远古新手同行任务（`12001`–`12007`、`12027`）与全库所有 `[quest connection]` / `[clear map]` 任务，确认 `12003` 为 `Sub` 品级，确认 18 条 `Epic` 与 26 条 `Circle` 同样属于 `[clear map] + [sub type] 0 + 同行 APC`。
- **A21 客户端静态反汇编**：`E:\Project\DNF\ClientEvidence\dumps\dnf-dump-20260822-184128-028-16280\DNF-memory-rva.bin`（SHA-256 `9377C89C…0584`）。
  - `OnClearMap`（`VA 0x00E601B0`，`clear map` 段 `0x00E60843..0x00E6089A`）按 `subType == 0` 分支至 `CheckClearMapWithCompanion`（`VA 0x00E543C0..0x00E545B0`），仅当 `int_data[1..N-1]` 全员存活时调用 `0x00E53B80` → `SendSetQuestTrigger`（`0x0107EC90`）发 `CMD 0x0021`。
  - `CAICharacter::Die`（`VA 0x018E0EC0..0x018E0F5E`）受 `+0x49D4` 门控，`0x0199F230..0x0199F259` 过图时清零同行 APC 的 `+0x49D4`。
- **70 参考服务端反汇编**：`Research/1995chen-dnf/other/等级补丁/70/df_game_r`（SHA-256 `CF45F4E8…2EB7`）。
  - `CBattle_Field::GetAppropriateMaze`（`0x082FF128`）校验练习模式、`[escape hell]`（`MazeScript+0x70`）及组队 `[cant giveup] 1`。
  - `UserQuest::set_trigger`（`0x086AC6AC`）与 `check_quest_type_condition`（`0x086ACE46`）对 `type == 3` 校验 `int_data[0] == clearedMapId`。

## 2. 自动化回归与架构守卫记录

| 检查项 | 命令 / 范围 | PVF 路径 | 结果 |
|---|---|---|---|
| 项目引用分层检查 | `python -B Tool/ProjectReferences/check.py` | N/A | 通过（14 个生产项目、35 条直接引用） |
| 全解决方案编译 | `dotnet build Server/86JP.Server.slnx` | N/A | 通过（0 警告、0 错误，`TreatWarningsAsErrors`） |
| Infrastructure 副本内容回归（含全库 1051 个 DGN 扫描） | `Dfo.Server.Infrastructure.Tests` (`FullyQualifiedName~Dungeon`) | `ClientStore\mounts\dev\content\Script.pvf` | **230 / 230 通过** |
| Protocol 任务与副本回归 | `Dfo.Server.Protocol.Tests` (`FullyQualifiedName~Quest\|FullyQualifiedName~Dungeon`) | `ClientStore\mounts\dev\content\Script.pvf` | **1059 / 1059 通过** |
| Host 全部架构守卫 | `Dfo.Server.Host.Tests` (`FullyQualifiedName~Architecture`) | `ClientStore\mounts\dev\content\Script.pvf` | **38 / 38 通过** |
| Application 迷宫、清图、触发器、循环、深渊、#149 日常、命令架构守卫 | `Dfo.Server.Application.Tests` (`DungeonStructureRuleServiceTests`, `QuestMapClearTests`, `QuestTrigger*`, `CycleQuestFlowTests`, `CommandHandlerArchitectureTests`, `HellDungeon*`, `OrdinaryDailyQuest*`) | `ClientStore\mounts\dev\content\Script.pvf` | **304 / 304 通过**（注：`Actual_awakening_quest_975` 因 dev PVF 已将 975 改为 `[seeking]`，下表单独用上游 PVF 验证） |
| 觉醒 975 单参数 `[clear map]` 对照回归 | `Dfo.Server.Application.Tests` (`Actual_awakening_quest_975`) | `DNFClient-A21-upstream\Script.pvf` | **1 / 1 通过** |
| Application 副本入场、击杀、运行态与远古之门回归 | `Dfo.Server.Application.Tests` (`DungeonVisit*`, `MonsterDeath*`, `DungeonRun*`, `AncientGate*`, `WorldContentArchive*`) | `ClientStore\mounts\dev\content\Script.pvf` | **250 / 251 通过**（唯一未通过为与本任务无关的 `Clearing_a_quest_removes_it_from_the_offered_set`，因 dev PVF 1 级可接任务数 30 ≠ 旧测试常量 42） |

## 3. 待办 / 实机验收状态

- [ ] A21 实机：无任务普通选图 DGN `33` 进入普通迷宫 `0`
- [ ] A21 实机：携带 `12001` 普通选图 DGN `33` 进入迷宫 `1`，首房刷出丽贝卡并存活通关完成 `12001`
- [ ] A21 实机：携带 `12001` 丽贝卡死亡后通关，任务 `12001` 不计完成
- [ ] A21 实机：携带 `12001` 开深渊/练习模式进 DGN `33` 走普通迷宫 `0`
- [ ] A21 实机：同类同行任务抽检（如 DGN `1500` `12002`/`12003` 或 DGN `1504` `12006`）
- [ ] 后续另立单（非 #206 范围）：DGN `1507`（`12027`）`layered 0 0 15283 13413` 多层房间支持
