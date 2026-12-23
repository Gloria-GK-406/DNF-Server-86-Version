# 工作记录

## 根因与证据

- **CurrentImplementation（基线 `a81a3d2`）**。整体保存只回 `0x0292`，盾牌专项移动只回 `0x0013` 加 `NOTI 0x0245`。公开 subtype 0 从穿戴生成，没读盾牌栏主盾。原 #409 的本人 subtype 1 投影在选角、进副本等既有完整视图中发送。
- **隔离线测复现**。原实现加上 `Main_shield_updates_owner_and_visible_peers_through_both_deck_commands` 后，整体保存时本人预期收到回执、公开外观、装备详情共 3 帧，实收 1 帧。缺口位于写入后的投影。
- **ClientStatic / WireCaptured / ClientVerified（既有证据）**。A21 静态证据覆盖两条请求、五槽编解码及既有公开外观读取。历史线证支持 subtype 0 的城镇同屏投递。#409 的实测范围是装备栏主盾图标恢复。[0x0292](../../../protocol/game/client-to-server/0x0292.md) · [0x0013 盾牌人工区](../../../protocol/game/client-to-server/0x0013.md#a21-盾牌栏移动409) · [USERINFO 与 #409](../../../protocol/game/server-to-client/NOTI-0x0002.md#精灵骑士主盾图标409)
- **UpstreamReference**。ServerS4A21 `5ea893b` 的 `KnightShieldAppearanceSynchronizer.Apply` 用目录内主盾填公开槽 24，`KnightShieldEquipmentSnapshotSynchronizer.Apply` 保护实体副武器，`KnightShieldHandler.SendAppearanceIfMainShieldChanged` 在原回执及盾牌通知之后给本人发外观。原服实际发包与这次修复后的双端绘制仍未知。
- **PVF**。测试和只读探查使用 `E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf`，SHA-256 `935683fbfed7b19039324acc8d8948fac36f64d875018d626d7b921e34096645`。本机 `release` 与 `dev` 挂载分别是另两个制品 `e1f3a25c…` 和 `cede9fb0…`。用户实测时以客户端与服务端实际加载的制品为准。

## 本地候选

两个入口共用领域槽差分。先提交事务、登记回执及五槽通知，再沿 `CharacterUserStateRefresh` 刷新本人和现有可见会话。实体槽 24 优先。公开投影仅携带主盾模板的外观条目，装备详情仍走 #409 的投影。换主盾不创建背包物品。

选角和重连读取完整视图，城镇同屏与副本退场读取轻量公开视图。两者读取同一张盾牌表。该表通过角色 ID 纳入 SQLite 现有变更戳，能使城镇参与者缓存失效。副本入场继续使用本人优先、队友有路由 ID 的 subtype 1。客户端进出副本和换线的模型绘制由实机裁决。

与 #197 的交集限于同一 opcode 和协议页。代码修改限于盾牌分支 `GameMoveKnightShield.cs`，协议页只增补盾牌人工小节。

## 自动化复查命令

从独立仓库根执行。网络测试宿主使用临时 SQLite、测试进程动态分配的 TCP 端口及独立日志。测试用例在普通网络入口发请求并检查收到的帧。

```powershell
$env:PVF_ARCHIVE_PATH = 'E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf'
dotnet test Server/tests/Dfo.Server.Networking.Tests --filter 'FullyQualifiedName~KnightShieldDeckWireTests'
dotnet test Server/tests/Dfo.Server.Protocol.Tests --filter 'FullyQualifiedName~Game.SelectCharacter|FullyQualifiedName~Game.TownProjection|FullyQualifiedName~Game.MoveItemSpace|FullyQualifiedName~Game.Dungeons|FullyQualifiedName~BothScreensDrawTheSameCharacter'
dotnet test Server/tests/Dfo.Server.Application.Tests --filter 'FullyQualifiedName~Game.SelectCharacter|FullyQualifiedName~Game.MoveItemSpace|FullyQualifiedName~Characters.CharacterEntry|FullyQualifiedName~MoveItemSpaceProtocolCommandFlowTests|FullyQualifiedName~AvatarAppearanceTests'
```

协议文档同步脚本对完整基线归档与候选均报告 523 项，输出逐行相同。

## 双人实测清单

用两个账号同时登录 A21。A 使用等级 ≥35 的守护者，装备槽 24 留空。准备两面已解锁且好区分的盾，例如 25 级耀世之志（`113370008`）和 35 级噩梦之爪（`113370029`）。40 级可加黑暗之光（`113370004`）。B 任意角色，两人去同频道的公共区域。

1. A 拖放换主盾。两端应立即换模型，A 的装备栏图标与盾牌栏一致。再用可触发整体保存的原生操作换回，按请求号确认 `0x0013` 和 `0x0292`。若界面只发出其中一个，记录实际请求号。
2. A 只调整备用盾，两端主盾保持。B 离开区域再回来，应看到当前主盾。
3. 保持主盾，A 正常重登并换线，两人在新频道会合。一起进一次普通副本再退回公共区域，核对两端模型及 A 的主盾槽和装备栏图标。
4. A 清空槽 0，可保留备用盾。两端应立即去掉旧主盾模型，A 的对应图标清空。B 再入区或 A 重登后旧盾不应恢复。若隔离夹具可提供穿戴中的实体槽 24，另测换主盾和清空都保留实体副武器。

线测能确认帧顺序、收件人和模板 ID；A21 对已存在角色的模型重建及进副本后的渲染依赖实机确认。

## 2026-12-23 用户实机确认

用户在隔离服候选 `62f7730`（构建分支当时 HEAD `15932ec`）、0.4.2 PVF、A21 单客户端上操作 `Shield165`，反馈「符合预期，可以走pr合并了」。隔离库只读复核显示槽 0 从种入的耀世之志（`113370008`）保存为黑暗之光（`113370004`）。单客户端用户验收通过。该轮支持本人换盾行为，具体触发的请求号、双端显示、换线及副本表现没有单列实机结果。
