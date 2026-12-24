# 工作契约 · #84 A21 公会成员称呼 0x007D 核验与裁定

任务来自 [Issue #84](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/84)（续跟归档原单 [DNF-JP-86-Server #455](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/455) 剩余项；`0x0329` 代表角色切换与退会交接已由 [旧 PR #466](https://github.com/Gloria-GK-406/DNF-JP-86-Server/pull/466) 合入并经 A21 实机验收，本任务不重做）。

任务分支 `t3/007d-member-nickname`，经 `git fetch origin main` 与 `git merge --ff-only origin/main` 对齐主干 `515ff71`（含 PR #221）。仅在独立服务端仓工作树作业；只读访问 `ClientEvidence`、`ClientStore`、`DNFClient-A21-upstream`、`Research/1995chen-dnf` 与 `ServerS4A21`。不触碰共享环境、线上、玩家库与客户端，不推送、不开 PR、不关单。

## 核心结论与范围裁定

1. **原版 A21 客户端 UI 不可达（`ClientStatic / Confirmed`）**：
   - `etc/popupmenu.etc`（dev `0.3.6-dev.1` 与 `upstream-ref` 一致）仍保留条目 `34 设置头衔 guild 3`，且右键分派表仍留有 `case 0x22:`（`VA 0x02596008` 与 `VA 0x025AD62C`）打开窗口 `0x130`（`VA 0x0248AC80`，标题 `0x52E6`「设置头衔」/「呼称設定」），窗口确认按钮（`VA 0x0248A44A`）是全二进制唯一 `0x007D` 构包点。
   - 但全客户端唯一的公会右键菜单构造器 `VA 0x025A0650–0x025A27B9`（覆盖本人 `0x025A30EC`、同图角色 `0x025A3642`、公会名单/按名菜单 `0x025A717B` 三处全部入口，且体内无 `.vmp1` 调用）**从未插入动作 `0x22`**（从 `0x21` 直接跳至 `0xB8` 与 `0x23`）。全 `.text` 181 处 `PopupMenu::AddItem`（`0x02598820`）、52 处 `0x02592E60`、52 处 `0x02598060` 与全部 `[esi+0xC4]` 向量追加均无 `0x22`，全 `.text` 48 处 `push 0x130` 亦无其他开窗入口。
2. **名单与成员结构无独立称呼字段（`ClientStatic / Confirmed` + `70Reference`）**：
   - `0x007D` ACK（`VA 0x0110CE30–0x0110CE7B`）无业务正文，成功仅触发 `0x019E9A60(1)` 刷新 `0x0043`/`0x008C`；拒绝码仅消费 `0x01`（`0x12A0` 仅会长）与 `0x02`（`0x12A1` 非在线公会成员）。
   - `0x0043`/`0x008C`（`VA 0x01130D41–0x01130F9D`）与成员结构体（总长 `0x184`，`0x019ECED0`/`0x019ECAA0`）仅含 3 个字符串槽：`+0x00` 角色名、`+0x44` 个人备注（已由 `0x00E0` 实机占用，且由 `NOTI-0x00C5` `VA 0x0118F390–0x0118F420` 实时回写）、`+0x164` 代表角色悬停提示覆写（仅被 `0x019ED480`→`0x0079CA0D` 以 `0xBD46`「代表角色\n%s」绘制，空时回退代表角色 `+0x00`）。无第 4 称呼字段。
   - 70 官方服务端 `df_game_r`（`PacketDispatcher::PacketDispatcher` `0x08590A2E`）已将对应槽位 `0x0080` 留空未注册，仅残存孤立回执 `Inter_MonitorGuildMemberNamingReply`（`0x084CC23C`），`dbmw_guild` 的 `guild_member` 表仅有唯一文本列 `memo`。`ServerS4A21` 与第三方 v3.3 均未实现 `0x007D`。
3. **候选处置（遵循 `protocol/README.md` 与 `#403` / `#86` 先例）**：
   - **不新增推测性 `0x007D` 生产协议处理器与数据库列**，不修改生产代码与 Schema：复写 `guild_members.memo` 无 A21 线证且会与 `0x00E0` 个人备注混义；写入 `+0x164` 会破坏「代表角色\n%s」提示；新增表列在原版 A21 上既无法触发也无法回读。
   - 维护协议文档（`0x007D.md`、`NOTI-0x00C5.md`、`0x0043.md`、`catalog.md`）、功能台账与本任务契约/验证/双端实机核验步骤，运行完整隔离回归，用户实测后已选定方案 A。
     - **选项 A（已采纳）**：确认原版 A21 菜单无「设置头衔」，按 `#403` 先例将 `#84` 作为 A21 遗留不可达协议保留静态资料并收尾关闭；
     - **选项 B**：若用户决定在非原版入口或私服约定下强制接入 `0x007D`（例如显式指定与 `guild_members.memo` 共享或另定口径），需由用户明确授权目标语义后再单独实现。

## 与 #145（PR #222）潜在合并交点

本分支不混入 `#145`（`t3/fix-guild-application-visibility`），不引入任何新跨切片依赖，**生产代码与测试代码变更与 PR #222 零交集**：

| 文件 | 本分支变更位置 | PR #222 变更位置 | 合并影响 |
| --- | --- | --- | --- |
| `protocol/catalog.md` | 第 722 行（`#455`/`#84` `0x007D` 段） | 第 743 行（`#145` 公会申请段） | 同文件不同段落，相隔 21 行，无行级重叠，Git 可自动合并 |
| `Server/src/**`、`Server/tests/**` | 无修改 | 修改 13 个生产文件、7 个测试文件 | **零冲突** |

## 验收

| ID | 可观察条件 | 证据 |
| --- | --- | --- |
| AC1 | A21 静态证据闭合 `0x007D` 菜单可达性、窗口 `0x130`、构包、ACK 错误码、`0x0043`/`0x008C` 三串归属与 `NOTI-0x00C5`，且 RVA dump 与 B1 完整镜像 8/8 窗口逐字节一致 | [0x007D.md](../../../protocol/game/client-to-server/0x007D.md)、[NOTI-0x00C5.md](../../../protocol/game/server-to-client/NOTI-0x00C5.md)、[0x0043.md](../../../protocol/game/client-to-server/0x0043.md)、[Activity.md](Activity.md) |
| AC2 | 70 官服与上游/第三方参照复核闭合（70 `df_game_r` `0x0080` 未注册、`guild_member` 仅 `memo`、`ServerS4A21` 无 `0x007D`） | [Activity.md](Activity.md) |
| AC3 | 协议文档、台账、`catalog.md` 与文档同步检查无回归，项目引用白名单与隔离构建/单测/公会持久化/协议/TCP 回归全绿 | [Activity.md](Activity.md#隔离自动化验证) |
| AC4 | 不引入跨切片依赖，清晰标注与 `#145` PR #222 的潜在合并交点，并提供可执行双端 A21 实机核验步骤 | 本契约 + [Activity.md](Activity.md#双端-a21-实机核验步骤) |
| AC5 | 用户完成 A21 双端实机确认（菜单缺席、既有备注/代表角色无回归）并裁定收尾方式 | 用户已确认所见菜单无设置头衔，2026-12-24 裁定按不可达收尾。备注及代表角色未单独复测 |
