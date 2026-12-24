# Task Contract — Issue #19 遗忘之地：动态刷怪入口与未验边界

- **Issue**: `Gloria-GK-406/DNF-Server-86-Version#19`（继承自归档旧单 `Gloria-GK-406/DNF-JP-86-Server#505`，前序主玩法见 `#77` / PR `#242`、`#244`、`#256`、`#269`）
- **日期**: 2026-12-24
- **分支**: `t3/forgotten-land-resume`（基于 `origin/main` `515ff71`）
- **状态**: 已完成 A21 `0x0211` 静态逆向、PVF 全表普查、确定项服务端实现与隔离回归；实机抓包与 `D1/D3/D4/E1-E3/F1-F4` 真机边界待用户在独立测试环境按验收清单复核

---

## 1. 核查结论与证据分层

| 类别 | 来源 | 结论 |
|---|---|---|
| **ClientStatic (Confirmed)** | `E:\Project\DNF\ClientEvidence\dumps\dnf-dump-20260906-224825-165-31384\DNF-memory-rva.bin`（SHA-256 `6BD2746DA3858E6F29B3E2D386AF4938056269BAD6C9FFF9455E133E7D953507`） | 1) 全 `.text` 仅存在**两个** `0x0211`（`0x00E46954..0x00E469F3`）入队调用点：`0x01193534`（NOTI `0x0138` Boss 房入场条件）与 `0x026957BF`（`CNRDActionBehavior::BEHAVIOR_SUMMON_MONSTER_FUNCTION` `0x02695050`，仅在 ACT `[SUMMON MONSTER]` 含 `[IS RESPAWN MONSTER] 1` 标签 `0x64a` 时触发）。<br>2) 发送前客户端以 `(mapId, x, y, kind, code)` 查当前地图 `[conditional summon monster]`（`0x02AC06F0` 解析：`+0x3a`=`maxCount`，`+0x3c`=`cooldownSec`），过冷却门 `0x00E44690` 与存活上限门 `0x00E44800`；未入表对象（冷却默认 `0x80000000`）客户端本身不发包。<br>3) 回包处理 `0x01109050` → `0x00E461E0` 仅在成功时写入上次发送时间，再于 `0x00E432B0` 按服务端返回的 `(sequence, monsterCode, grade, level)` 刷怪；拒绝时丢弃待决项且不写冷却。 |
| **ContentStatic (Confirmed)** | `E:\Project\DNF\ClientStore\mounts\dev\content\Script.pvf`（`content:0.3.3-dev.1`） | 1) DGN `4000`（`dungeon/Fun_test/Fun_test2.dgn`）声明 `[summon monster max limit] 3000`；87 张唯一地图中 **76 张**声明 `[conditional summon monster]`，共 **205 行**（无同图同怪重复键，`param0=1500`、`maxCount ∈ [1..8]`、`cooldownSec ∈ [10..100]`、`rank=0`、`coords=(-1,-1,-1)`）。<br>2) 遗忘之地 **101 个** PO（`Regen/*.obj`、云雾雪山 `Collect_Tree` `52884/52885` → `69633`、`EventMonsterCreator` `37247` → `69510`）含 `[IS RESPAWN MONSTER] 1`；**4 个** PO 本地直刷不走 `0x0211`（含**追击者创建器 `37246` → `59822`**、`37084/37085` → `69661`、`52883` → `69626`）。<br>3) 仅 3 处 PO 目标未列于其地图 `[conditional summon monster]`（`11225/69607`、`38045/69756`、`38059/59816`），客户端自身即拦截。<br>4) **等级实证**：30 行（死亡港口 `11200..11251` 与消失的村庄 `38057/38061`）第二整数为 `1`（`RelativeLevel=true`），但 `LevelValue` 为 `26..60`，与同图 `[monster]` 绝对等级一致；若加 `BasisLevel(85)` 会错误刷出 `111..145` 级怪。<br>5) **任务链**：`n_quest/quest.lst` 实际注册 **13 条**遗忘之地支线任务（`13601..13613`，全部 `Grade=Side`；`n_quest/lostland/` 内其余 20 个 `.qst` 未入 `quest.lst`）。其中 `13604` 所需变身药水 `10092741`/`10092764` 声明 `[need material] 10092845 10`。<br>6) **监视者之塔（D1）**：`event_monstar1.act` 依赖纯客户端 `[DUNGEON SYMBOL]` `LAST_KEY1..LAST_KEY5 == 1`，`Fun_test2.dgn` `[warp map condition]` 声明 6 个区域入口至 `(7,0)`；当前无服务端额外门控证据，不凭猜测新增硬拦。 |
| **CurrentImplementation** | 本分支改动 + 隔离回归 | 1) 已实现遗忘之地 `CMD 0x0211` 服务端授权、区域绝对等级、晶石/名怪/任务掉落与热血联动、事务性 `StageLostLandRespawn` 原子提交。<br>2) 复核中断恢复时发现并修复**死亡与到期竞态缺陷**：到期前死亡跨入到期时，原 `IsPartyWiped` 会继续触发 10 秒团灭中止正在展示的原生总结界面，且到期后 `StageRevival` / `TryMarkParticipantDead` 仍允许扣复活币或标记死亡。<br>3) 复核确认现有配置与链路：`Host/appsettings.json` 已锁定 `LimitSecondsOverride=1200`、`UnlimitedEntriesForTesting=false`；自然额度 `1 + consumedFatigue / 100 + bonus`、06:00 跨日重置（`ConsumedToday`/`Used`/`Bonus` 同步归零）、在线 `NOTI-0x0227` 刷新、13 条任务加载与 `13602` 被动对象上报校验均已通过隔离回归。 |
| **Unknown / 待实机取证** | 缺 A21 实机抓包与实机手测样本 | `0x0211` 遗忘之地真机线包样本（含是否仅单播给请求者、拒绝 reason 码实机表现）；D1 塔锁真机解锁/未达前置拒绝；D3 终战后全账目核对；D4 13 条任务实机串联；E1–E3 真机中断表现；F1–F3 自然额度与 06:00 跨日真机观察；F4 延时机制（PVF 与 A21 二进制均未证实存在延时道具或协议，保持条件项不臆造）。 |

---

## 2. 本次实现契约

1. **PVF `[summon monster max limit]` 解析**（`LostLandContent.cs`、`PvfLostLandContentSource.cs`、`LostLandDungeon.cs`、`LostLandRuleService.cs`）：
   - 从 `Fun_test2.dgn` 读取 `[summon monster max limit]`（`3000`），校验 `> 0` 并冻结至 `LostLandEntryPlan.SummonMonsterMaxLimit`。
2. **遗忘之地 `CMD 0x0211` 服务端授权与原子落盘**（`DungeonRunMode.cs`、`IDungeonRunDomainService.cs`、`DungeonRoomRuleService.cs`、`DungeonRunStore.Combat.cs`、`DungeonEntranceDomainService.cs`）：
   - 保持 `DungeonRunMode.LostLand` 专属玩法隔离，不触碰 `DungeonEntrancePlan`（如 DGN `2010`）既有逻辑。
   - **授权门控**（任一不满足即回 6B 拒绝帧且不修改状态）：
     - 角色处于遗忘之地局且在 `ReadyParticipants` 中；
     - 探索尚未到期（`state.Exploration is { } exploration && !exploration.HasExpired(now)`）；
     - `request.Kind == 0`、`request.Count > 0`、`request.MonsterCode > 0`、`request.MapId == run.CurrentRoomMapId`、`(request.X, request.Y) == run.CurrentCell`；
     - 当前地图 `[conditional summon monster]` 声明该 `MonsterCode` 且参数合法（`maxAlive > 0`、`cooldownSeconds >= 0`）；自动拒绝追击者 `59822` 及未入表怪；
     - 同 `(Cell, MonsterCode)` 距上次成功提交满足 `now - lastSummonedAt >= cooldownSeconds`；
     - 当前房内同 `MonsterCode` 存活非 APC 实体数 `< maxAlive`（授予数裁剪至 `min(request.Count, maxAlive - living, remainingBudget, remainingSeqSpace)`）；
     - 本局累计动态召唤数未超 `SummonMonsterMaxLimit`。
   - **等级与奖励**：
     - `DungeonRoomRuleService.DescribeConditionalSummonsAsync` 对 `DungeonRunMode.LostLand` 直接取 `row.LevelValue`（`26..85`）作为区域绝对等级（避免 30 行 `RelativeLevel=true` 误叠加 `BasisLevel=85`）；
     - 调用 `rooms.Describe` + `Layout.NamedMonsterCodes` 赋 `IsNamedMonster`，冻结常规掉落、个人/任务敌掉（`IMonsterDropDomainService`）与遗忘之地晶石掉落（`ILostLandDropRuleService.PrepareAsync`），标记 `IsMonster = true`、`IsHostile = true`，击杀正常累计热血、任务进度与经验。
   - **事务原子性**：
     - `StageLostLandRespawn` 在当前可写事务中同时校验与提交 `cell.AddActors`、`DynamicSummonCount` 与 `LastSummons[(cell, code)] = now`；事务回滚时全部零残留。
3. **死亡 / 复活 / 到期竞态修复**（`DungeonRunStore.Services.cs`、`DungeonRunStore.Participant.cs`、`DungeonRunStore.Timer.cs`）：
   - `ParticipantService` 注入 `TimeProvider`，在 `CanRevive`（含 `PrepareAsync`）与 `TryMarkParticipantDead` 中均拒绝已到期遗忘之地（`LostLandExploration.HasExpired(now)`），避免到期总结期误扣复活币或标记死亡。
   - `TimerService.IsPartyWiped` 在遗忘之地已到期时返回 `false` 并清理 `WipeDeadline`，避免到期前几秒死亡后，10 秒团灭定时器中途强杀正在展示原生总结的副本局。

---

## 3. 缺失实机样本的具体取证步骤（不阻塞本轮交付）

当具备隔离测试服 + `trace` 客户端（含 `0100_network_hook` 抓包日志）时，按以下最小步骤补齐剩余实机证据：

1. **取证 A21 遗忘之地 `0x0211` 实机线包**：
   - 使用 `trace` 客户端进入 DGN `4000` 起点死亡港口（MAP `11200` `(9,6)`），击杀初始 3 只 `69639` 并停留等待 `>= 30s`（或至云雾雪山 MAP `38014` `(6,4)` 触发 `Collect_Tree` 刷 `69633`）。
   - 从客户端抓包日志筛选 `type=0x0211` C2S/S2C 帧与服务端日志 `LostLand respawn staged` / `Entrance summon refused`：核对 19B 请求体 `(kind=0, code, reqId, mapId, x, y, count)`、15B 回包 `(1, reqId, 1, seq, code, grade, level)`、随后击杀上报 `CMD 0x0027` 序号一致、晶石掉落与拾取入库正常。
   - 在夜晚遭遇追击者 `59822` 时同步核对日志，确认客户端未发送 `0x0211(59822)`（复核 `37246` 为本地直刷）。
2. **取证 D1（监视者之塔锁定/解锁）与 D3（终战账目）**：
   - 入图后在未击杀 5 区域领主前靠近任一塔传送门，记录客户端提示与是否发出 `CMD 0x001E`；同局满足条件后再入塔并核对入图前、终战后、总结回城后、重登后的晶石与袋子数量。
3. **取证 D4（任务链 `13601..13613`）**：
   - 接取 `13601`→`13613`→`13602`（主动交互/击毁 `37080`，确认 `CMD 0x0021` 推进）→`13603..13612`（含 `13609` 副本内会面 NPC `1052` 赫伯特、击杀动态刷新怪计入 `hunt enemy`），记录接受/推进/提交日志。
4. **取证 E1–E3（中断恢复）与 F1–F3（自然额度与跨日）**：
   - 分别用独立入场测试 E1（未到期拾取后手动退出）、E2（死亡复活与死亡不复活超时，确认无虚弱且倒计时不重置）、E3（拾取后强关客户端重登，确认回城不卡号且物品/额度正确）；
   - 在正常刷图累计消耗跨过 100 疲劳与自然越过 06:00 游戏日时，对照客户端选图剩余次数（`NOTI-0x0227`）与服务端配额账本。

---

## 4. 简短验收清单（等待用户验收）

- [ ] **R1 动态刷怪闭环**：在死亡港口（MAP `11200`）或云雾雪山（如 MAP `38014` 冰晶树 `69633`）清怪后等待约 30–50 秒，怪物能正常动态复活且等级为区域正常等级（非 115/145 级），击杀可正常掉晶石、涨热血并推进对应击杀任务；服务端日志见 `LostLand respawn staged`。
- [ ] **R2 中断与复活边界（E1/E2/E3）**：未到期手动退出（无虚弱、物品保留、不重扣次）；局内死亡后复活消耗 1 复活币且探索倒计时不重置；死亡不复活超时回城无虚弱；若在到期瞬间死亡，到期总结界面不被团灭强踢且不误扣复活币；强关客户端重登不卡号、已拾取物品保留。
- [ ] **R3 自然额度与跨日（F1/F2/F3）**：当前配置保持 20 分钟且非无限次，正常扣次、耗尽拒绝、满 100 累计消耗疲劳 +1 次、06:00 跨日重置。
- [ ] **R4 任务链与塔终战（D1/D3/D4）**：按现有 [Remaining-Acceptance.md](Remaining-Acceptance.md) 顺带核对 `13601..13613` 任务推进、塔解锁条件与回城/重登账目一致（F4 延时道具仍为无实证条件项，不强求）。
