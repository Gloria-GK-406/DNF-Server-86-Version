# 工作契约 · #150 武器特效符文（0x039F）

任务来自 [Issue #150](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/150) 与派工会话。目标为按 A21 客户端与 PVF 核对结果实现 `CMD 0x039F ADD_EQUIPMENT_EFFECT` 武器特效符文（覆盖目标校验、消耗、特效同步、持久化、失败不扣物与封装/升级清除）。

工作树 `t3/weapon-rune-effects`，初始对齐远端主干提交 `b1ed61fffe4c4cb66169b744a9186a9cf168dbd3`（`git merge --ff-only`）。与 #151（`0x03B0` 劳动节称号变更券）保持完全独立，不触碰无关共用文件。

授权范围：独立工作树内实现、隔离自动化回归与本地提交。本轮禁止启动实机客户端或测试服、触碰线上/玩家库/共享运行环境，以及推送、创建 PR、改版本号或关闭 Issue。

## 验收

| ID | 可观察条件 | 证据 |
| --- | --- | --- |
| AC1 | A21 客户端 `0x039F` 请求/响应字节布局与 PVF `[equipment effect]`（`2682369` 桃花、`2682371` 解除）核对闭合，并纠偏 Issue 正文中关于普通/高级武器的误述（实际为拒绝普通 0 与高级 1、允许稀有及以上未封装非账绑武器） | 已完成 `ClientStatic`（`0x016EF2E0` / `0x0110EEE0` / `0x01265F00` / `0x01266560`）与 0.4.2 PVF 核对，写入 [0x039F](../../../protocol/game/client-to-server/0x039F.md) 与 [工作记录](Activity.md) |
| AC2 | 背包未穿戴合规武器经 `0x039F` 附加/解除特效后，扣 1 符文、写入 `Rune`、先同步两条 `NOTI 0x000E` 再回 17 字节 `CMD 0x039F` ACK；重登后 `NOTI 0x000D` 持久化保留且保持原 `item_uid`；同序号重放不重复扣符文 | 自验通过（`PvfEquipmentEffectRuneDefinitionSourceTests`、`EquipmentEffectRuneTests`、`EquipmentEffectRuneWireTests`） |
| AC3 | 不合规目标（普通/高级武器、已封装、防具、空槽、账号绑定、锁定、过期、相同特效重复使用、对无特效武器解除）、异常包体及 `0x002C` 通用使用均被拒绝且不扣符文 | 自验通过（规则单测、应用测试与隔离 TCP 线测全覆盖） |
| AC4 | 黄金蜜蜡再封装（`ResealAsync`）与武器模板升级变更（`TransformAsync`）清空 `Rune = 0`，合成销毁重建默认 `Rune = 0`，普通强化保留 `Rune` | 自验通过（`EquipmentEffectRuneTests` 覆盖强化保留、蜜蜡再封装清空与模板升级清空；合成/配方/解放既有测试全通过） |
| AC5 | 用户使用 A21 实机验收并明确通过 | 2026-12-24 用户在隔离服候选 `09c9f60`（0.4.2 PVF、A21 `Client-150B`、`Rune86`）实测客户端识别符文并显示特效，反馈「符合预期」并授权 PR 合并；其余未逐项单列实测边界保持自动化/线测覆盖，详见 [实机记录](Activity.md#2026-12-24-用户实机确认) |
