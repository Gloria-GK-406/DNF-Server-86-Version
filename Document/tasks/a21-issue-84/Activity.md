# #84 公会成员称呼验证记录

[范围及裁定](TaskContract.md) · [协议取证](../../../protocol/game/client-to-server/0x007D.md#a21-静态复核c2s-cmd-0x007d)

以下结果来自变基前的隔离环境（基线 `515ff71`）。

## 隔离自动化验证

| 检查命令 | 结果 |
| --- | --- |
| `python -B Tool/ProjectReferences/check.py` | 通过（14 个生产项目、35 条直接引用白名单全部合法） |
| `python protocol/patterns/data/check-server-documentation-sync.py --repo-root .` | 基线既有 527 项解析器/旧表告警（与主干一致）；本次涉及的 `0x007D`、`NOTI-0x00C5`、`0x0043`、`0x008C` 及 `catalog.md` 新增链接均 0 新增告警 |
| `dotnet build Server/86JP.Server.slnx` | 通过（0 警告、0 错误） |
| `dotnet test Server/86JP.Server.slnx --no-build --filter Category=Unit` | **3,595 / 3,595 通过**（0 失败、0 跳过） |
| `dotnet test Server/tests/Dfo.Server.Persistence.Tests --no-build --filter FullyQualifiedName~GuildDomainTests` | **54 / 54 通过** |
| `dotnet test Server/tests/Dfo.Server.Protocol.Tests --no-build --filter "FullyQualifiedName~GuildRoster\|FullyQualifiedName~GuildManagement\|FullyQualifiedName~GuildInfo\|FullyQualifiedName~GuildRankAssignment"` | **24 / 24 通过** |
| `dotnet test Server/tests/Dfo.Server.Application.Tests --no-build --filter FullyQualifiedName~Guild` | **128 / 128 通过** |
| `dotnet test Server/tests/Dfo.Server.Host.Tests --no-build --filter FullyQualifiedName~GuildRepresentativeTcpTests`（只读 `dev` PVF，隔离动态端口与临时库） | **1 / 1 通过**（首次紧跟全量单元测试并发后遇单次 `Login` 401，独立复跑通过；未改动该用例与宿主代码） |

## 双端 A21 实机核验步骤

用会长角色分别右键公会名单和同一城镇内的在线会员，查看是否提供「设置头衔」。如有入口，记录提交及刷新名单的结果。

本轮用户确认所见菜单无该项，详见[实机反馈与证据边界](../../../protocol/game/client-to-server/0x007D.md#2026-12-24-右键菜单实测)。未逐项复测个人备注、代表角色和重登回读。
