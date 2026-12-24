# 工作契约 · #194 安图恩攻坚：移除聊天测试指令 clear 及专用通关入口

任务来自 [Issue #194](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/194) 与派工会话。目标为彻底移除安图恩攻坚聊天 `clear` 测试指令、专用编译符号（`ANTON_RAID_LAB`）、账号白名单变量（`ANTON_LAB_ACCOUNTS`）、`TryLabClearAsync` 及仅该入口使用的专用分支，使任何构建下的聊天文本都不能触发攻坚通关；同时保留正常区域/队伍/团队/团长聊天、正常 Boss 击杀时间传递、攻坚阶段推进与奖励结算。

工作树分支 `t3/remove-raid-clear-test`，已变基对齐最新 `origin/main`（`a11768d`）。改动仅限于当前独立服务端工作树；不修改 `VersionPrefix`，不动共享环境、线上服务、玩家库或客户端。2026-12-24 用户明确授权免 A21 实机验收，直接发起 PR、完成 Codex 审核与后续合并。

## 验收

| ID | 可观察条件 | 证据 |
| --- | --- | --- |
| AC1 | 生产源码不再引用 `ANTON_RAID_LAB`、`ANTON_LAB_ACCOUNTS`、`TryLabClearAsync`、`ClearRaidAsync`、`LabAccounts` 及专用构造参数；即使外部传入 `-p:DefineConstants=ANTON_RAID_LAB` 与 `ANTON_LAB_ACCOUNTS`，也不能恢复指令或重新编译出专用入口 | 自验通过。`git grep` 生产源码归零；反射守卫 `AntonRaidCombatClearTests.Removed_anton_lab_clear_entrypoints_and_switches_are_absent` 与 `-p:DefineConstants=ANTON_RAID_LAB` + `ANTON_LAB_ACCOUNTS=1,102` 复跑全部通过 |
| AC2 | 在可发言的区域（mode 3）、队伍（mode 2）、团队（mode 52）及团长（mode 53）频道发送纯文本 `clear`，均按普通聊天规则处理（保留团队/团长成员与权限校验、个人资料帧与聊天投递），不开启通关、不推进攻坚进度、不触发结算或奖励 | 自验通过。`SendChatCommandTests.Plain_clear_text_in_area_party_raid_and_raid_leader_channels_is_ordinary_chat_even_with_legacy_switch_set`（4 个频道）与 `SendChatCommandTests.Raid_and_raid_leader_channels_keep_permission_and_delivery_rules_for_clear_text` 通过；用户已授权免实机验收 |
| AC3 | 清理仅 `TryLabClearAsync` 使用的 `requireAll` 分支与 `clock.GetUtcNow()` 时间回退逻辑，保留 `CompleteClearAsync` 传递 `death.OccurredAt` 击杀时间推进攻坚、触发 `AntonRaidPhaseConcluded` 奖励结算与阶段切换的路径 | 自验通过。`AntonRaidCombatClearTests` 覆盖击杀时间戳校验、缺失时间戳拒绝（不回退系统时钟）、无 `requireAll` 限制的正常 Boss 通关、阶段结算与进入休整；全量 `AntonRaid*` 与 `MonsterDeath*` 回归通过 |
| AC4 | 项目引用白名单、全量 `Category=Unit`（含 `GameplayWriteEntryTableTests`、`CommandHandlerArchitectureTests`）、安图恩/聊天/死亡集成与实 PVF 回归以及 Release 全方案构建全部通过（0 警告 0 错误） | 变基 `origin/main`（`a11768d`）后自验全部通过（`Category=Unit` 3602/3602，聊天/安图恩/死亡/写入口 386/386），详见 [工作记录](Activity.md#自动化验证结果)；用户已授权免实机验收直接推进 PR 与合并 |
