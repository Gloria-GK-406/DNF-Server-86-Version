# 工作记录 · #194 移除安图恩聊天测试指令 clear 及专用通关入口

## 改动范围（CurrentImplementation）

- **聊天命令切片**：
  - 删除 `Server/src/Dfo.Server.Protocol/Game/SendChat/GameSendChatCommand.AntonLab.cs`（移除 `ANTON_RAID_LAB`、`ANTON_LAB_ACCOUNTS`、强制通关与测试日志）。
  - 更新 [GameSendChatCommand.cs](../../../Server/src/Dfo.Server.Protocol/Game/SendChat/GameSendChatCommand.cs)：移除 `partial`、`#if ANTON_RAID_LAB` 构造参数（`labRuns`、`labRecipients`、`labQuests`）及 `clear` 特殊匹配分支；保留区域、队伍、团队（52）与团长（53）频道的成员、权限校验及正常消息投递。
- **攻坚接口与战斗实现**：
  - 更新 [IAntonRaidDomainService.cs](../../../Server/src/Dfo.Server.Abstractions/Raids/IAntonRaidDomainService.cs)：移除 `#if ANTON_RAID_LAB` 块与 `TryLabClearAsync`。
  - 更新 [AntonRaidDomainService.Combat.cs](../../../Server/src/Dfo.Server.Application/Raids/AntonRaidDomainService.Combat.cs)：移除 `TryLabClearAsync`、`TryClearSortieAsync` 辅助方法及其 `requireAll` 分支与 `clock.GetUtcNow()` 时间回退逻辑；保留 `CompleteClearAsync` 写断言、正常参与者筛选、严格使用 `death.OccurredAt`（缺失时抛 `InvalidOperationException`）推进攻坚与发布 `AntonRaidPhaseConcluded` 结算事件。
- **新增自动化回归**：
  - [SendChatCommandTests.AntonRaid.cs](../../../Server/tests/Dfo.Server.Application.Tests/Chat/SendChatCommandTests.AntonRaid.cs)：覆盖在安图恩攻坚出击副本中、同时设置旧环境变量 `ANTON_LAB_ACCOUNTS` 时，区域（3）、队伍（2）、团队（52）、团长（53）发送纯文本 `clear` 仅作为普通聊天投递，不开启通关、不推进地图/符号进度、不触发结算；并校验非团长在团长频道发 `clear` 仍被拒绝。
  - [AntonRaidCombatClearTests.cs](../../../Server/tests/Dfo.Server.Application.Tests/Raids/AntonRaidCombatClearTests.cs)：反射守卫确认 `TryLabClearAsync` / `ClearRaidAsync` / `LabAccounts` 与测试构造参数均已移除；验证正常 Boss 击杀 `CompleteClearAsync` 严格按 `death.OccurredAt` 判定并推进至结算与阶段休整、缺失时间戳时拒绝且不回退系统时钟、非全员就绪子集不受旧 `requireAll` 阻断。

## 自动化验证结果

变基对齐最新 `origin/main`（`a11768d`）后，在当前独立工作树下使用隔离库与只读 PVF（`E:\Project\DNF\ClientStore\mounts\dev\content\Script.pvf`）执行：

```powershell
git grep -n -i -E "anton_raid_lab|anton_lab|antonlab|trylabclear|labruns|labrecipients|labquests|labaccounts|clearraidasync" Server/src/
python -B Tool/ProjectReferences/check.py
dotnet build Server/86JP.Server.slnx -c Release --no-incremental --nologo
$env:PVF_ARCHIVE_PATH = 'E:\Project\DNF\ClientStore\mounts\dev\content\Script.pvf'
dotnet test Server/86JP.Server.slnx -c Release --no-build --filter 'Category=Unit' --nologo
dotnet test Server/86JP.Server.slnx -c Release --no-build --filter 'FullyQualifiedName~SendChat|FullyQualifiedName~ChatWire|FullyQualifiedName~AntonRaid|FullyQualifiedName~MonsterDeath|FullyQualifiedName~GameplayWriteEntryTableTests|FullyQualifiedName~GameplayWriteAssertionTests' --nologo
$env:ANTON_LAB_ACCOUNTS = '1,102'
dotnet test Server/tests/Dfo.Server.Application.Tests -c Release -p:DefineConstants=ANTON_RAID_LAB --filter 'FullyQualifiedName~SendChatCommandTests|FullyQualifiedName~AntonRaidCombatClearTests|FullyQualifiedName~GameplayWriteEntryTableTests|FullyQualifiedName~CommandHandlerArchitectureTests' --nologo
```

- **静态残留检查**：`Server/src/` 中 `ANTON_RAID_LAB`、`ANTON_LAB_ACCOUNTS`、`TryLabClearAsync`、`AntonLab`、`ClearRaidAsync`、`LabAccounts`、`labRuns`/`labRecipients`/`labQuests` 全部为 0 命中。
- **项目引用白名单**（`Tool/ProjectReferences/check.py`）：通过（14 个生产项目、35 条直接引用白名单合规）。
- **Release 全方案构建**（`dotnet build Server/86JP.Server.slnx -c Release --no-incremental`）：成功，**0 警告、0 错误**。
- **全量 `Category=Unit`（Release）**：**3602 / 3602 通过，0 失败，0 跳过**（覆盖 `Dfo.Pvf.Tests` 37、`HttpApi.Tests` 1、`Infrastructure.Tests` 34、`Persistence.Tests` 2、`Telemetry.Tests` 27、`DbMigrate.Tests` 10、`Networking.Tests` 31、`Protocol.Tests` 1214、`Application.Tests` 2094、`Host.Tests` 152，含 `GameplayWriteEntryTableTests`、`CommandHandlerArchitectureTests` 等全部架构守护）。
- **聊天 / 安图恩 / Boss 击杀 / 写入口回归（Release + 实 PVF）**：**386 / 386 通过，0 失败，0 跳过**（`DbMigrate.Tests` 1、`Persistence.Tests` 1、`Infrastructure.Tests` 1、`Protocol.Tests` 144、`Application.Tests` 233 含 3 条 `[PvfFact]` 攻坚阶段测试、`Networking.Tests` 6 条 `ChatWireTests`）。
- **旧开关不可恢复验证**（`-p:DefineConstants=ANTON_RAID_LAB` 且 `ANTON_LAB_ACCOUNTS=1,102`）：**221 / 221 通过，0 失败，0 跳过**（复建后再以普通 Release `--no-incremental` 清理重编）。

## 简短验收步骤与授权说明

2026-12-24 用户明确授权本单免 A21 实机验收，直接变基、发起 PR、完成 Codex 审核与 CI 后合并。以下保留最小人工复核步骤供需要时对照：

前置：在隔离测试环境部署本分支 Release 构建产物（可选额外设置环境变量 `ANTON_LAB_ACCOUNTS=<测试账号ID>` 以核对旧开关失效），准备 2 名角色组成安图恩攻坚团队并开启攻坚进入副本。

1. **四频道 `clear` 普通聊天检查**：在攻坚副本内，由团长依次在区域、队伍、团队、团长频道发送纯文本 `clear`；再由普通队员在团长频道与团队频道发送 `clear`。确认区域/队伍/团队/团长发言按普通聊天正常显示、非团长在团长频道仍被拒发，且副本不开启通关、攻坚进度与奖励结算均未触发。
2. **正常 Boss 通关回归**：正常击杀当前安图恩副本 Boss，确认副本正常通关、攻坚地图次数/状态推进、达成阶段条件后触发结算翻牌奖励并正常进入下一阶段或收尾。
