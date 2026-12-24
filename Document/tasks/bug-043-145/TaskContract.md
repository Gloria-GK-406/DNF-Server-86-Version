# 工作契约 · #145 公会入会申请可见性、审批与同账号多角色修复

任务来自 [Issue #145](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/145)（`[Bug] 公会入会申请：会长看不到申请，申请人无法通过申请入会`）与派工会话。目标是核对 A21 客户端行为与当前服务端实现，修复公会申请列表实时可见性与刷新、审批/撤回/拒绝/失败码及在线入会帧序、以及同账号不同角色申请入会与默认代表角色问题。

工作树分支 `t3/fix-guild-application-visibility`，实现基于 `b1ed61fffe4c4cb66169b744a9186a9cf168dbd3`，用户实机验收通过后已变基至最新 `origin/main`（`515ff71`）。所有代码、测试与文档变更均位于独立工作树内；共享参照目录、ClientStore 与 ClientEvidence 仅只读核查。

授权范围：根因排查、服务端修复、局部协议资料更新、隔离自动化回归测试、本地候选提交，以及 2026-12-24 用户实机验收通过后的 PR 推送、审核与合并收尾。全程禁止操作线上、玩家库、共享运行环境、其他工作树或版本号，保留测试服、客户端及隔离库，禁止提交凭据、日志或数据库。

## 验收标准

| ID | 可观察条件 | 证据 |
| --- | --- | --- |
| AC1 | 审批人（含会长，即使存在历史职级 1 权限覆盖行）始终具备查看申请权限；外部申请提交/撤回/审批/拒绝、权限或职级/会长变更以及审批人成员页刷新（`0x0043`/`0x008C`）均同步推送最新 `0x0160`；无审批权限的在世界角色查询 `0x0160` 返回 `01 00 00 00 00` 清空客户端静态缓存而不泄漏队列 | 自动化自验通过（应用层权限单测 + 协议编解码测试 + 持久化队列测试 + 隔离 TCP 回归 `GuildApplicationTcpTests`），见 [工作记录](Activity.md) |
| AC2 | `0x015C` 失败返回 A21 对应原因码（`0x15` 公会不存在、`0x12` 已是成员、`0x17` 待审/不可申请、`0x9F` 文本或参数无效）；`0x015E` 失败返回非零 A21 原因码（`0x27` 已是成员、`0x01` 不可批准兜底），不再回 `0x00` 触发空弹窗；在线申请人获批时先收 `NOTI 0x0002`（用户状态刷新）再收 `NOTI 0x007F`、`NOTI 0x0134(0)`、`NOTI 0x0046` 与名单更新 | 自动化自验通过（`GuildApplicationCodecTests` + `GuildApplicationTcpTests` 逐帧核对帧序与字节） |
| AC3 | 同账号不同角色（含 `character_id` 更小的小号）可通过 `0x02E7` 查到本账号公会并走 `0x015C` 申请，由会长或副会长审批通过（支持离线获批）；同账号成员按 `account_id` 分组、未显式指定代表时默认代表优先选会长而非仅按最小 `character_id`，显式 `0x0329` 切换仍优先生效且持久化；小号重登后待审状态清空且权限/名单一致 | 自动化自验通过（`GuildDomainTests` + `GuildRosterCodecTests` + `GuildApplicationTcpTests` + `GuildRepresentativeTcpTests`） |
| AC4 | `0x015C`、`0x015D`、`0x015E`、`0x015F`、`0x0160` 协议页人工区、`protocol/catalog.md` 与 `Document/tasks/bug-043-145/` 资料齐全，严格区分 `ClientStatic`/`CurrentImplementation`/`WireTest` 与 `ClientVerified`，提供简短实机步骤 | 已更新，协议同步检查脚本输出与基线一致（同为 523 项） |
| AC5 | 用户亲自在 A21 实机完成验收并确认通过 | 2026-12-24 用户在隔离服 `Test145`（候选 `10312a3`、0.4.2 PVF、A21 `Client-145A` / `Client-145B`）完成跨账号与同账号入会申请/审批实测，反馈「都符合预期」并授权 PR 合并；父线程只读核库确认 `Boss145` 为会长、同账号早创建 `Alt145` 与外部账号 `Join145` 均已入会为普通成员、待审 0。未逐项实测的撤回、拒绝、副会长、切换代表等边界不推定，详见 [实机记录](Activity.md#2026-12-24-用户实机确认) |

## 自动化验证摘要

全部测试在独立工作树内以 `E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf`（只读）与独立临时 SQLite、动态 TCP 端口执行：

- `dotnet build Server/86JP.Server.slnx`：0 警告、0 错误。
- `Dfo.Server.Host.Tests`（`GuildApplicationTcpTests|GuildRepresentativeTcpTests`）：2 通过、0 失败、0 跳过。
- `Dfo.Server.Networking.Tests`（`FullyQualifiedName~Guild`）：2 通过、0 失败、0 跳过。
- `Dfo.Server.Protocol.Tests`（`FullyQualifiedName~Guild|FullyQualifiedName~SelectCharacter`）：154 通过、0 失败、0 跳过。
- `Dfo.Server.Application.Tests`（`FullyQualifiedName~Guild`）：129 通过、0 失败、0 跳过。
- `Dfo.Server.Persistence.Tests`（`FullyQualifiedName~Guild`）：55 通过、0 失败、0 跳过。
- `protocol/patterns/data/check-server-documentation-sync.py`：基线 `b1ed61f` 与当前候选均报告 523 项，无新增文档失步。
