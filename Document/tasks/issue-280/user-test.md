# #280 城镇单人队弹窗验收

2026-12-31，用户在 `c3dd066`、A21 三端、内容 0.4.4 上确认城镇流程无问题，同意合并。现场清单第 9 项（副本中途离场）和第 10 项（攻坚小队）未做实机验收。用户反馈覆盖整体表现，未逐项抓取按钮和联机路径。0.4.4 上另有 13 项组队 TCP 用例通过。

使用同版本测试服和客户端，甲为队长、乙为队员。每轮重新组队，除标注外均在同一城镇公共区。

## 先测两端

1. 甲直接建单人队，应无弹窗。邀请乙，乙主动离开。甲只弹一次，点保留后应能再邀请乙。再由甲踢乙，甲点移除，两端均无队，目录删除。
2. 甲主动离开。乙应在原槽位接任，直接看到一次选择，不显示解散。乙保留后邀请甲，确认仍由乙带队。乙选图、进图、切房和回城。重组后再测乙选择移除。
3. 分别让甲、乙关掉客户端、返回选角、切换频道。每次留在城镇的一方只弹一次。再把离开者移到另一区域后断线，比较同区和异区表现。
4. 副本内一人放弃或断线，另一人应能继续、通关、回城，不补弹。交换队长身份复测。两人都回城之后再离队则应弹。
5. 攻坚招募中，两人小队分别让队员和队长退出。核对小队编组与攻坚团成员，预期均不弹普通队伍选择。若误弹，先记录画面和时间，避免点移除导致退出小队。

## 再测三端

甲乙丙组队，甲离开。乙丙保持队伍，无解散提示或单人选择，乙接任。甲作为旁观者检查目录只有一条。丙离队后乙应只弹一次，保留后可重新邀请甲。若显示权限、队长标识或联机异常，记录哪端、操作、时间和槽位，以便判断是否需要单独下发 `001A`。

## 自动化复查

在服务端仓根运行。PVF 的 SHA-256 为 `cede9fb09d57cd616235a96233e86df3b7653a469f109cde513535c3f28fe61a`。

```powershell
$env:PVF_ARCHIVE_PATH = 'E:\Project\DNF\ClientStore\mounts\dev\content\Script.pvf'
$pt = 'Server/tests/Dfo.Server.Protocol.Tests'
$at = 'Server/tests/Dfo.Server.Application.Tests'
dotnet test $pt -c Release --filter 'FullyQualifiedName~PartyClientProjectionServiceTests.Leader_departure|FullyQualifiedName~SessionDepartureStageDeliveryTests'
dotnet build Server/86JP.Server.slnx -c Release -m:4
dotnet test Server/86JP.Server.slnx -c Release --no-build --filter 'Category=Unit' -m:4
dotnet test $pt -c Release --no-build
dotnet test Server/tests/Dfo.Server.Networking.Tests -c Release --no-build --filter 'FullyQualifiedName~PartyDepartureWireTests'
dotnet test $at -c Release --no-build --filter 'FullyQualifiedName~PartyServiceTests|FullyQualifiedName~SelectedSessionPartyCleanupTests|FullyQualifiedName~SessionDepartureCharacterizationTests|FullyQualifiedName~DungeonDepartureProtocolCharacterizationTests|FullyQualifiedName~DungeonDepartureFinishCharacterizationTests'
dotnet test $at -c Release --filter 'FullyQualifiedName~Party|FullyQualifiedName~Departure|FullyQualifiedName~AntonRaid|FullyQualifiedName~Parties|FullyQualifiedName~RaidSquad'
python protocol/patterns/data/check-server-documentation-sync.py --repo-root .
```

首条测试在仅改断言和增加回归用例的主干上退出 1，3 项失败，实际队号由 1 变 2，同区先收到角色离场。只调整编号与顺序后仍退出 1，模拟发送失败使旁观者未收到离场。修复后退出 0，17 项通过。

同 PVF 对照中，宽范围应用测试在主干与候选均为 563 通过、1 失败、1 跳过。守护者祭坛加载超时用例预期免费票 3、实际 9，巨龙整队解锁用例跳过。协议文档检查器两边均退出 1，25 项识别失败、337 项文档缺口，报告完全相同。
