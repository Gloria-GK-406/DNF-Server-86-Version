# Task Contract — Issue #206 同行 NPC 通关任务迷宫路由与存活判据

- **Issue**: `Gloria-GK-406/DNF-Server-86-Version#206`
- **标题**: 要求与 NPC 一起通关的任务：普通选图进了普通迷宫，NPC 不出现且任务不计
- **日期**: 2026-12-23（2026-12-24 用户实测确认并变基至 `origin/main`）
- **分支**: `t3/quest-maze-entry`（原候选 `9784aef` 基于 `b1ed61f`，现已变基至最新 `origin/main` `b360af8`）
- **状态**: 2026-12-24 隔离服用户实测确认核心场景符合预期（用户明确授权「全部符合预期可以合并206了」），已完成变基与回归，进入 PR 与 Codex 审核收尾；未逐项实测的其他边界保持静态/自动化分级，不作推定

---

## 1. 现象与根因

1. **普通选图（`DungeonEntryIntent.Interactive`）未放行同行 NPC `[clear map]` 任务迷宫**：
   - `DungeonStructureRuleService.SelectMazeAsync` 此前在普通选图下仅放行 `[side]` + `[meet npc]`（#112 时空裂隙 `2510`），拦截了 `12001`（`Achievement`）及同类 `12002`–`12007`（含 `12003` 为 `Sub`）、`12027`。
   - 结果：角色接取 `12001` 从普通选图进入王的遗迹（DGN `33`）时，落入普通迷宫 `0`（首房 `4801` → Boss 房 `4806`），既没有迷宫 `1` 首房 `4808` 中的同行 APC `26514`（丽贝卡），通关地图也不是任务声明的 `4812`。
2. **`[escape hell]` 未解析与应用**：
   - 70 服务端 `CBattle_Field::GetAppropriateMaze`（`0x082FF128`）在深渊模式下跳过声明 `[escape hell] 1` 的任务迷宫；PVF 任务说明明确写有「深渊派对中也无法完成」。此前服务端未解析 DGN `[escape hell]`，也未向拓扑解析传入 `IsHell`。
3. **服务端盲目按 `DungeonMapCleared` 自动推进同行 NPC `[clear map]` 任务，破坏「NPC 死亡不可完成」规则**：
   - 此前 `QuestMapClearRuleService.Matches` 只要清掉 `ObjectiveArguments[0]`（如 `4812`）即把任务推进至 `0`，完全不检验同行 NPC 是否存活。
   - 若直接只改选图不改判据，会出现「NPC 死了仍判任务完成」的玩法绕过。

---

## 2. 证据分层与事实边界

| 类别 | 来源 | 结论 |
|---|---|---|
| **ContentStatic** | `E:\Project\DNF\ClientStore\mounts\dev\content\Script.pvf`（`content:0.3.3-dev.1`）全库普查 | 全部 8 条远古新手同行任务均为 `[type] [clear map]`、`[sub type] 0`、`[cant giveup] 1`、`[int data] targetMapId companionApcId`，对应任务迷宫均声明 `[escape hell] 1`：`12001`（DGN `33` 迷宫 1，首房 `4808` APC `26514`，Boss `4812`）、`12002`（`1500` 迷宫 1，`5207`/`56407`/`5213`）、`12003`（`1500` 迷宫 2，`Grade=Sub`，`5207`/`56407`/`5213`）、`12004`（`1501` 迷宫 3，`6808`/`1520`/`6814`）、`12005`（`1502` 迷宫 1，`7109`/`26515`/`7115`）、`12006`（`1504` 迷宫 1，格 `(1,0)` 地图 `13410`/`26516`，Boss `35057`）、`12007`（`1506` 迷宫 1，`13411`/`26517`/`35054`）、`12027`（`1507` 迷宫 1，Boss `35064`，APC `11521` 在 `layered 0 0 15283 13413` 的 `13413`）。另有 18 条 `Epic` 与 26 条 `Circle` 同样声明 `[clear map] + [sub type] 0 + [map, apc]`；仅 `2300`（`Epic`）与 `15103`（`Circle`）为 `[sub type] -1` 双参数。 |
| **ClientStatic** | `E:\Project\DNF\ClientEvidence\dumps\dnf-dump-20260822-184128-028-16280\DNF-memory-rva.bin`（SHA-256 `9377C89C…0584`） | 1) `OnClearMap`（`VA 0x00E601B0`，`clear map` 分支 `0x00E60843..0x00E6089A`）：当 `quest+0x1D4 == 3` 且 `int_data[0] == clearedMapId` 时，按 `quest+0x1F8`（`[sub type]`）分支——非 0 直接发 `CMD 0x0021`；为 0 时调用 `CheckClearMapWithCompanion`（`VA 0x00E543C0..0x00E545B0`）。<br>2) `CheckClearMapWithCompanion` 遍历 `int_data[1..N-1]`，检查当前地图对象表与舞台备份表内是否存在对应 `GetIndex() == apcId`、玩家阵营（`[obj+0x750] ∈ 0..11`）且 `GetHp64() > 0` 的存活对象；**仅当全部同行 NPC 存活时**才调用 `SendSetQuestTrigger`（`0x0107EC90`）发送 6B `CMD 0x0021 (questId, selector=0, increment=0)`，任意同行 NPC 死亡则不发包。<br>3) `CAICharacter::Die`（`VA 0x018E0EC0..0x018E0F5E`）以 `byte [esi+0x49D4]` 门控 `CMD 0x0027` 上报；`createAICharacter`（`0x01724EBB`）初生置 1，但过图路径 `0x0199F230..0x0199F259` 会对同行 APC 清 0，因此服务端不能仅靠 `CMD 0x0027` 得知后续房间的同行死亡，必须以 A21 原生 `CMD 0x0021` 为通关完成信号，并叠加服务端已观测的 `0x0027` 友方死亡防伪校验。 |
| **70Reference** | `Research/1995chen-dnf/.../70/df_game_r`（SHA-256 `CF45F4E8…2EB7`） | 1) `CBattle_Field::GetAppropriateMaze`（`0x082FF128`）：练习模式跳过任务迷宫；深渊模式且 `MazeScript+0x70 != 0`（`[escape hell]`）跳过任务迷宫；组队人数 `> 1` 时排除 `[cant giveup] 1` 任务迷宫。<br>2) `UserQuest::set_trigger`（`0x086AC6AC`）+ `check_quest_type_condition`（`0x086ACE46`）：`type == 3`（`[clear map]`）由客户端 `CMD 0x0021` 推进，服务端校验 `int_data[0] == clearedMapId`。 |
| **CurrentImplementation** | 本次改动 + 隔离自动化回归 | 见第 3 节规则契约；全套单元/PVF/架构测试通过。 |
| **ClientVerified** | 2026-12-24 隔离服 `0.4.2` PVF + A21 `Client-206` `CH100` 王的遗迹（DGN `33`） | 已实机确认主样本 `12001` 两条核心路径：`Save206` 进迷宫 `1`，丽贝卡存活通关后 `12001` `trigger=0`；`Fail206` 进迷宫 `1`，用户确认丽贝卡已死，通关后 `12001` `trigger=1`（仍播放各房间剧情，用户明确接受该表现，不改对白）。用户确认「全部符合预期可以合并206了」。其余边界（无任务普通选图对照、深渊/练习模式、同类 `12002`–`12007`、循环同行任务）未逐项实机复核，保持自动化/静态证据，不推定为已实机验收。 |

---

## 3. 实现契约（规则驱动，无任务/副本 ID 硬编码）

1. **DGN `[escape hell]` 解析与深渊避让**：
   - `MazeDefinition.EscapesHell` 由 `PvfDungeonDefinitionSource` 从 `[escape hell]` 读取（同一作用域重复声明取最后值，对齐 70 `ImportDungeonScript`）。
   - `DungeonEntryFacts.IsHell` 由 `HellDungeonEntryDomainService.PrepareHellLayoutAsync` 置 `true`。
   - `DungeonStructureRuleService.SelectMazeAsync` 在 `facts.IsHell && maze.EscapesHell` 时跳过该任务迷宫并落回普通迷宫（且不触发 `SoloQuestRequired`）。
2. **普通选图（`Interactive`）任务迷宫规则**：
   - 非练习模式下，除既有 `Side + meet npc`（#112）外，放行满足 `quest.Grade is not (QuestGrade.Epic or QuestGrade.Circle) && QuestMapClearRules.RequiresCompanionSurvival(quest)` 的进行中 `[quest connection]` 迷宫（覆盖 `Achievement` 与 `Sub`，如 `12001`–`12007`、`12027`）。
   - 无此任务、已完成此任务、`IsPractice`、`OrdinaryRechallenge`、`LinkedContinuation`、`IsHell`（`[escape hell] 1`）以及 `Epic`/`Circle` 任务在普通选图下均仍进入普通迷宫。
   - 保持既有 `[cant giveup] 1` 多人组队返回 `SoloQuestRequired` 的规则。
   - 不改动 `AncientGateRules.Eligible`（仅 `Purpose.Kind == Ordinary` 才替换远古之门，任务迷宫不被远古之门劫持）。
3. **同行 NPC `[clear map]` 判据与防伪校验**：
   - `QuestMapClearRules` 统一识别：`ObjectiveTypeCode == "clear map"`、`ObjectiveSubType == 0` 且 `ObjectiveArguments.Count >= 2`（首项正目标地图 ID、其余均为正 APC 编码）。
   - `QuestMapClearRuleService.Matches` 对 `RequiresCompanionSurvival(quest)` 返回 `false`，阻止 `QuestMapClearSubscriber` 在 `DungeonMapCleared` 时无视 NPC 存活盲目完成任务；单参数 `[clear map]`（如 `975`）和 `[sub type] -1`（如 `2300`）仍沿用原服务端清图推进。
   - `QuestObjectives.AuthorityOver(QuestDefinition, byte)` 对同行 `[clear map]` 仅允许 `selector == 0` 为 `Client`，其余 selector 拒绝（`None`）。
   - `DungeonRunStore` 从单一真源 `DungeonCellAggregate` 派生 `ClearedRoomMapTimes`（每个已清房间的最新清房时间）与 `DeadAlliedApcCodes`（已提交死亡的友方 AI 角色编码），不建平行可变容器。
   - `QuestTriggerDomainService.ApplyCompanionClearMapReportAsync` 在受理 `CMD 0x0021` 前校验全部服务端证据：
     1. `selector == 0 && !increment`；
     2. 已接取该任务（未接返回 `NotCarried`；若已为 `0` 返回 `Unchanged(0)` 吸收重试）；
     3. 当前处于有效副本局，且 `!run.Layout.IsPractice`、`run.Layout.Mode is not DungeonRunMode.Hell`；
     4. `run.ClearedRoomMapTimes` 包含目标地图且 `AcceptedAt <= clearedAt`；
     5. 目标同行 APC 编码均未出现在 `run.DeadAlliedApcCodes`。
4. **循环同行任务原生提交通道兼容**：
   - `GameSetQuestTriggerCommandHandler` 在本次 `CMD 0x0021` 成功把任务推进到 `0`、且当前处于已开清场的循环副本且绑定同一任务时，在 `CMD 0x0021` ACK 后追加 `CycleQuestRechallengeProjection.ReadyFrames`（`NOTI 0x023F` + `NOTI 0x0105`），确保循环同行任务（如 `14811`–`15267`）在 NPC 存活完成时仍自动触发原生提交；普通/成就任务（如 `12001`）仅回 `CMD 0x0021` ACK，不多发冗余帧。
5. **非改动边界**：
   - 不改动 #149 普通日常任务每日提交限次（`OrdinaryDailyQuestDomainService` 及相关实现完全未动）。
   - **已知边界（`12027` / DGN `1507` 兰蒂卢斯的鹰犬）**：`1507` 迷宫 `1` 能正确选出（Boss 地图 `35064`），但其同行 APC `11521`（贝利特）声明在 `layered 0 0 15283 13413` 的多层起始房地图 `13413` 中；本服目前尚未实现 `layered` 多层切房（`DungeonEntrySlice.cs:226` 固定写 `0`），因此 `12027` 的 APC 刷出依赖后续独立的多层房间支持。其余 7 条（`12001`–`12007`，覆盖 DGN `33`/`1500`/`1501`/`1502`/`1504`/`1506`）的同行 APC 均在标准单层房间内。

---

## 4. 受影响文件

- `Server/src/Dfo.Server.Abstractions/Content/DungeonDefinitionContent.cs`
- `Server/src/Dfo.Server.Abstractions/Quests/IQuestMapClearRuleService.cs`
- `Server/src/Dfo.Server.Abstractions/World/IDungeonRunDomainService.cs`
- `Server/src/Dfo.Server.Abstractions/World/IDungeonStructureRuleService.cs`
- `Server/src/Dfo.Server.Infrastructure/Content/PvfDungeonDefinitionSource.cs`
- `Server/src/Dfo.Server.Application/World/DungeonStructureRuleService.cs`
- `Server/src/Dfo.Server.Application/World/HellDungeonEntryDomainService.cs`
- `Server/src/Dfo.Server.Application/World/DungeonRunStore.Model.cs`
- `Server/src/Dfo.Server.Application/World/DungeonRunStore.Entry.cs`
- `Server/src/Dfo.Server.Application/World/DungeonRunStore.Combat.cs`
- `Server/src/Dfo.Server.Application/Quests/QuestMapClearSubscriber.cs`
- `Server/src/Dfo.Server.Application/Quests/QuestObjectiveAuthority.cs`
- `Server/src/Dfo.Server.Application/Quests/QuestTriggerDomainService.cs`
- `Server/src/Dfo.Server.Protocol/Game/QuestProgress/GameSetQuestTriggerCommand.cs`
- 测试：`DungeonStructureRuleServiceTests.cs`、`QuestMapClearTests.cs`、`QuestTriggerDomainServiceTests.cs`、`CycleQuestFlowTests.cs`
- 文档：`knowledge/domains/dungeon/README.md`、`knowledge/domains/quest/README.md`、`protocol/game/client-to-server/0x0021.md`

---

## 5. A21 实机验收步骤（简版）

> 请在独立测试服 + 测试客户端验证，勿触碰线上环境与玩家库。

1. **无任务普通选图对照**：
   - 使用 Lv85+ 未接 `12001` 的角色，通过普通选图进入王的遗迹（DGN `33`）。
   - 预期：进入 6×1 直线普通迷宫（迷宫 `0`，首房 `4801`），无丽贝卡伴随，通关正常结算。
2. **主样本 `12001`（丽贝卡存活通关）**：
   - 接取任务 `12001`「新手教程 - 调查王的遗迹」，单人通过普通选图进入王的遗迹（DGN `33`）。
   - 预期：进入 5×2 任务迷宫（迷宫 `1`，首房 `4808`），首房刷出友方丽贝卡（APC `26514`）并跟随过图；保护丽贝卡存活击杀锤王波罗丁（Boss 房 `4812`）后，客户端发 `CMD 0x0021 (12001, 0, 0)`，任务 `12001` 变为可完成并可正常交付。
3. **主样本 `12001`（丽贝卡死亡通关不计）**：
   - 携带未完成的 `12001` 再次普通选图进入 DGN `33`，让怪物击杀丽贝卡（建议分别测首房死亡与后续房间死亡），随后独自击杀 Boss 通关。
   - 预期：任务 `12001` **保持未完成**（不自动变成可交付）。
4. **深渊 / 练习 / 同类规则抽检**：
   - 携带 `12001` 开深渊派对或练习模式进 DGN `33`：预期进入普通迷宫 `0`，不刷丽贝卡、不计 `12001`。
   - 抽检一条同行远古任务（如 DGN `1500` 的 `12002` 或女鬼剑 `12003`、或 DGN `1504` 的 `12006` 并在第二格 `(1,0)` 见到丽贝卡）：预期普通选图进任务迷宫，NPC 存活通关计完成、死亡不计。
   - 若有循环同行任务（如 DGN `33` 的 `14811`），核对 NPC 存活通关后自动提交、死亡时不自动提交。
