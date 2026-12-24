# 工作记录 · #145 公会入会申请可见性、审批与同账号多角色修复

## 根因与证据

- **ClientStatic（Confirmed，`DNF.unpacked-b1-full-e5a34bbf.exe` / ImageBase `0x00400000` + 0.4.2 PVF `ui/guild/guildmemtabwindow.xui`、`ui/guild/guildjoinrequest_cn.xui`、`dstr.dat`）**
  1. **`0x0160` 客户端拉取窗口极窄且无主动推送**：`0x0160`（`GUILD_JOIN_LIST`）在客户端全二进制只有唯一一个发送点 `0x00775ACE`（位于 `0x00775A90`），且仅在 `GuildWindow::OnShow`（`0x007A808C`）触发并带 3000 ms 节流（`[0x039A7F38]`）。切到成员页（`0x007A4BB0`）、点击 Tab-2 `refreshbtn`（`0x00793D8B` → `0x00EF3440`，只发 `0x0043`/`0x008C`）、或点击 `joinlist` 按钮（`0x00793E2B`，直接打开窗口 `0x183`）都不会发送 `0x0160`。因此会长已打开公会界面或 3 秒节流内重开时，若服务端不在申请/撤回/审批/拒绝/刷新/权限变化时主动推送 `0x0160`，客户端静态数组 `0x03B75034` 永远保持旧值，按钮显示 `申请加入者 (0)` 或列表为空。
  2. **按钮可见性依赖职级权限 bit 1**：`0x00775C60` 通过 `0x019EA3F0(1)` 检查 `[guildModel + rank*36 + 0x198] & (1 << 1)` 决定是否显示 Tab-2 底部的 `joinlist`（`申请加入者 (%d)`，位置 `11,339`）。若历史库存在 `guild_rank_settings(rank=1)` 覆盖行且未置 bit 1，会长甚至看不到该按钮。
  3. **`0x0160` 拒绝包不清空静态缓存**：回包处理 `0x0113F040` 仅在 `ok != 0` 时调用 `0x0113C400` 清空进程级静态向量 `0x03B75034`；当 `ok == 0` 时直接返回，同客户端进程切到无权限角色后仍会残留上一角色的申请列表。相反，`0x0113F040` 只操作静态向量而不访问瞬态 UI 指针，随时在世界内推送 `CMD 0x0160` 安全有效。
  4. **失败错误码失配导致空弹窗或误导提示**：`0x015E` 处理函数 `0x0113B490` 在 `ok == 0` 时读取 `reason` 与 `u32 charId` 后按 `{0x27, 0x68, 0x26, 0x01, 0x9F, 0x2D}` 分支并无条件弹出对话框 `0x209`；原服务端固定发 `0x00`，导致客户端弹空白框。`0x015C` 处理函数 `0x0111C880` 在 `ok == 0` 时按 `{0x15, 0x5F, 0x02, 0x12, 0x68, 0x17, 0x9F}` 选提示文案；原服务端全部返回 `0x9F`（文本违规提示）。
  5. **在线获批帧序风险**：`NOTI 0x007F` 处理函数 `0x0118EC10` 写入 `[player + 0x5c14]` 后在 `0x0118EC60` 读取 `UserState[+0x2c8]`（`guildId`），若 `NOTI 0x007F` 先于 `NOTI 0x0002`（用户状态刷新）到达，客户端读取的是旧的无公会状态。
  6. **同账号多角色申请与默认代表**：客户端无公会窗口 `0x34` 通过 `0x02E7` 展示本账号角色所在公会并允许直接走 `0x02E8` → `0x015C` 提交申请，客户端本身无同账号阻塞；但原服务端 `GuildRosterSlice` 在账号未显式指定代表时按 `accountMembers[0]`（`character_id` 升序首项）推选默认代表，若同账号小号 `character_id` 小于会长，则审批入会出现会长被小号挤掉默认代表的异常。
- **CurrentImplementation（基线 `b1ed61f`）**
  - `0x015C`/`0x015D`/`0x015E`/`0x015F` 未向在线审批人广播最新 `0x0160`；`0x0043`/`0x008C` 刷新也不附带 `0x0160`。
  - `0x0160` 对无权限角色返回 `Refuse(0)` 而非空成功列表 `01 00 00 00 00`。
  - `GuildRankRuleService.EffectiveRanks` 与 `GuildInfoEncoder` 在存在职级 1 覆盖行时未强制保留 `GuildRankSettings.LeaderDefaultPermissions`。
  - `0x015C` 失败一律回 `0x9F`；`0x015E` 失败一律回 `0x00`；在线获批先发 `NOTI 0x007F` 后发 `CharacterUserStateRefresh`。
  - `GuildRosterSlice` 默认代表仅取 `First()` 而未优先 `IsLeader`。
- **UpstreamReference（`ServerS4A21`）**
  - 核对上游公会申请/成员处理仅作业务语义参照，具体线格式与客户端分支全部以本仓 A21 `ClientStatic` 证据为准。
- **PVF 制品**
  - 探查与测试只读使用 `E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf`，SHA-256 `935683fbfed7b19039324acc8d8948fac36f64d875018d626d7b921e34096645`。

## 本地候选变更

1. **领域与查询层**：
   - 新增 `GuildApplicationQueueSnapshot`（`Server/src/Dfo.Server.Data/Guilds/GuildModels.cs`）、`IGuildDomainStore.ReadGuildMembersAsync` / `SqliteGuildDomainStore.ReadGuildMembersAsync` 及 `IGuildMembershipQueryDomainService.ReadApplicationQueueAsync`，供非成员申请人提交/撤回以及公会内变更时统一读取全量审批人列表与最新申请队列。
   - `GuildRankRuleService.EffectiveRanks` 与 `GuildInfoEncoder` 强制职级 1（会长）保留 `GuildRankSettings.LeaderDefaultPermissions`（含 `ReviewApplicationsPermission` bit 1），防止历史/异常覆盖行导致会长丢失审批按钮与权限。
2. **实时同步与队列可见性**：
   - 在 Game 端点层新增共享通知契约 `GuildApplicationQueueChanged`（`Server/src/Dfo.Server.Protocol/Game/GuildApplicationNotifications.cs`），由 `GuildApplications` 切片内的 `GuildApplicationQueueChangedHandler` 构造 `GuildApplicationListReply`（新申请提交时附带服务端公告提示），避免其他协议切片直接依赖 `GuildApplications`。
   - `0x015C`（申请）、`0x015D`（撤回）、`0x015E`（同意）、`0x015F`（拒绝）、`0x02EB`（改职级权限）、`0x007E`（改成员职级）、`0x009B`（移交会长）及 `0x0098`（接受邀请并清理同角色待审申请）均通过 `GuildApplicationQueueChanged` 同步推送最新 `0x0160`（失去审批权限的在线成员推送空列表以清空客户端缓存）。
   - `0x0043` / `0x008C`（成员页刷新）在查看者具备审批权限时，通过 `NotificationAudience.TheseSessions([viewer])` 投递 `GuildApplicationQueueChanged`，在名单回执之后仅向当前请求连接发送 `0x0160`（含空列表语义）。
   - `0x0160` 对有效在世界但无审批权限的角色返回空成功列表 `01 00 00 00 00`（无效/未入世界会话仍 `Refuse(0)`）。
3. **审批失败码、在线入会帧序与同账号代表优先级**：
   - `0x015C` 失败码对齐 A21 `0x0111C880`（`0x15` / `0x12` / `0x17` / `0x9F`）；`0x015E` 失败码对齐 A21 `0x0113B490`（`0x27` / `0x01`，永不发 `0x00`）。
   - `0x015E` 与 `0x0098` 在线入会均先投影 `CharacterUserStateRefresh`（`NOTI 0x0002`），再发 `GuildApplicationResolved`（`NOTI 0x007F` + `NOTI 0x0134(0)` + 增益）、`GuildInfoPanel` 与 `GuildRosterChanged`。
   - `GuildRosterSlice` 同账号默认代表调整为 `IsDesignatedRepresentative` → `IsLeader` → `First()`，确保同账号小号即使 `character_id` 更小也不会挤掉会长的默认代表身份，同时完全保留 `0x0329` 显式指定代表的优先级。
4. **协议资料更新**：
   - 更新 `protocol/game/client-to-server/{0x015C,0x015D,0x015E,0x015F,0x0160}.md` 人工区与 `protocol/catalog.md` 索引说明。

## 自动化回归命令与结果

在独立工作树根执行（隔离临时库与动态端口，只读引用 0.4.2 PVF）：

```powershell
$env:PVF_ARCHIVE_PATH = 'E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf'
dotnet build Server/86JP.Server.slnx
dotnet test Server/tests/Dfo.Server.Application.Tests/Dfo.Server.Application.Tests.csproj --filter 'FullyQualifiedName~Guild'
dotnet test Server/tests/Dfo.Server.Persistence.Tests/Dfo.Server.Persistence.Tests.csproj --filter 'FullyQualifiedName~Guild'
dotnet test Server/tests/Dfo.Server.Protocol.Tests/Dfo.Server.Protocol.Tests.csproj --filter 'FullyQualifiedName~Guild|FullyQualifiedName~SelectCharacter'
dotnet test Server/tests/Dfo.Server.Networking.Tests/Dfo.Server.Networking.Tests.csproj --filter 'FullyQualifiedName~Guild'
dotnet test Server/tests/Dfo.Server.Host.Tests/Dfo.Server.Host.Tests.csproj --filter 'FullyQualifiedName~GuildApplicationTcpTests|FullyQualifiedName~GuildRepresentativeTcpTests'
python protocol/patterns/data/check-server-documentation-sync.py --repo-root .
```

结果：
- `dotnet build`：成功，0 警告，0 错误。
- `Dfo.Server.Application.Tests`：129 通过，0 失败，0 跳过。
- `Dfo.Server.Persistence.Tests`：55 通过，0 失败，0 跳过。
- `Dfo.Server.Protocol.Tests`：154 通过，0 失败，0 跳过。
- `Dfo.Server.Networking.Tests`：2 通过，0 失败，0 跳过。
- `Dfo.Server.Host.Tests`：2 通过（`GuildApplicationTcpTests`、`GuildRepresentativeTcpTests`），0 失败，0 跳过。
- `check-server-documentation-sync.py`：523 项，与基线 `b1ed61f` 一致。

## A21 实机验收步骤

在隔离测试服与 A21 测试客户端中准备两个账号：账号 A（含会长角色与同账号无公会小号，优先测小号先于会长创建的账号），账号 B（无公会申请角色，另可准备一个在公会内的普通/副会长角色用于权限切换测试）。

1. **会长保持窗口打开，实时看到外部申请与撤回/拒绝**
   - 账号 A 会长打开公会窗口并切到成员页（保持不关闭），确认底部可见「申请加入者 (0)」。
   - 账号 B 角色搜索该公会并提交入会申请（可顺带测一次不存在公会名 / 重复提交，确认弹出正确提示文案而非乱码或文本违规提示）。
   - 观察会长端：无需重开公会窗口，收到系统提示且按钮计数立即变为「申请加入者 (1)」；点击进入申请列表窗口，能看到申请人姓名、等级、申请留言。
   - 账号 B 撤回申请后，会长端申请列表与计数应立即清零；账号 B 重新提交后，由会长或刚通过职级权限开启审批权的副会长执行「拒绝」，两端申请列表同步清零且申请人端待审状态清除。
2. **在线申请人获批入会**
   - 账号 B 再次提交申请，会长点击「同意」。
   - 确认会长端申请条目消失、成员数与名单刷新；账号 B 端无需重登即可看到自己已加入公会、头顶/公会窗口信息及成员列表完整刷新，不弹异常空弹窗。
3. **同账号不同角色申请、审批与代表角色**
   - 账号 A 切到同账号无公会小号，打开公会窗口通过「我的账号角色公会」找到会长公会并提交申请（确认待审状态显示正常）。
   - 账号 A 切回会长角色，打开公会窗口或点击成员页刷新按钮，确认能看到同账号小号的申请并点击「同意」。
   - 核对成员列表：人数+1，会长与小号按同账号折叠/分组显示，且未手动改代表前会长仍为默认代表；再手动将该账号代表切换为小号，重登确认持久化。
   - 切回小号登录，确认已处于公会成员状态、无残留待审标记，且无审批权限时不会看到上一角色的旧申请列表缓存。

## 2026-12-24 用户实机确认

用户在隔离测试服 `Test145`（候选 `10312a3`、0.4.2 PVF、A21 `Client-145A` / `Client-145B`）完成公会入会申请与审批实机测试，确认跨账号与同账号场景「都符合预期」，并明确授权进入后续 PR 及合并收尾流程。

父线程只读核对 `Test145` 隔离数据库结果：`Boss145` 为会长，同账号早创建的 `Alt145` 与外部账号 `Join145` 均已入会为普通成员，待审申请数为 `0`。

本轮实机确认范围覆盖跨账号及同账号申请可见性与审批入会；未逐项单列实机确认的边界（撤回 `0x015D`、拒绝 `0x015F`、副会长权限切换 `0x02EB`、显式切换代表 `0x0329`、各类失败错误弹窗等）不推定为实机已验，继续以 `ClientStatic` 与隔离自动化/TCP 回归为准。
