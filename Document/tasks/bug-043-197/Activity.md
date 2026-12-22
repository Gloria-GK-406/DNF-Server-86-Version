# #197 活动记录

## 输入与环境

- #197 开放，读取时无评论。原单记录线上服务端为 `20261221-0.4.2-0b61343be`，背包约 143 件、个人仓库约 144 件，单次双快照约 30 KB，并见到接收窗口受限与重复移动。该证据来自原单的日志和连接状态摘要。
- 本地内容参照为 `ClientStore/versions/content/0.4.2/Script.pvf`，SHA-256 `935683fbfed7b19039324acc8d8948fac36f64d875018d626d7b921e34096645`。本地 `release` 与 `dev` 挂载的 PVF 分别为 `e1f3a25c…`、`cede9fb0…`，与该版本不同。线上容器内 PVF 未访问。
- 对 0.4.2 PVF 执行 `PvfProbe lst equipment/equipment.lst 101040332`，解析为荒古遗尘光剑，`[equipment type]` 为 `[weapon] 25`、`[attach type]` 为 `[trade]`。该模板可作为复测样品，实际分类与仓库准入仍由现有内容服务裁定。

## 根因与证据

- **CurrentImplementation，Confirmed**。基线 ACK 后凡移动结果涉及仓库或共享材料即进入 `AppendCargoStateAsync`，重读角色、账号库存，编码涉及容器完整快照。以背包 143 件、个人仓库 144 件的 SQLite 夹具经 `0x0013` 解码、分发、事务及真实编码器复现。基线存入为 3 帧、30,467 字节，成功 ACK 只有 26 字节，两个快照合计 30,441 字节。线上连接受限程度来自原单，夹具没有模拟真实 TCP 窗口。
- **ClientStatic，Confirmed**。[`0x0013` 人工区](../../../protocol/game/client-to-server/0x0013.md) 中 #124 定位成功 ACK 消费并执行本地移位，#96 定位构包目标实例值可能读自源容器。因此由事务中的实际目标判定空格，用源模板确认请求，目标实例值不作为空格证据。#96、#124 的 **ClientVerified** 属于保留快照的历史版本。原单未附完整线级抓包，本轮编码夹具也不作 **WireCaptured**。
- **上游参照**。ServerS4A21 的 `InventoryHandler.Move.cs` 从移动结果构造 ACK，`InventoryMoveService.cs` 处理已占用目的格改选。本仓事务、位置检查及纠偏的依据为自身实现。
- **范围核查**。个人仓库内部移动仍可换位，命令合并同列表快照。独立仓库 handler 同步扩容、余额和相关容器，自动整理可以改变多个格并重发锁投影。这些入口继续使用原快照。骑士盾牌、外观和事务代码维持原路径。

## 自动化复核

```powershell
dotnet test Server/tests/Dfo.Server.Application.Tests -c Release --filter 'FullyQualifiedName~WarehouseMoveSynchronizationTests'
```

基线阶段只添加满容器断言，旧实现因返回 3 帧而失败。候选确认两个方向各 1 帧、26 字节，无角色或账号库存快照读库，重读 SQLite 的 UID 与物品核心字节一致。复制已成功的取出请求仍会回拒绝和双快照，过时源格在权威列表中消失。

- 仓库定向组由独立验收者复跑，66 项通过。
- `dotnet test Server/86JP.Server.slnx -c Release --filter 'Category=Unit'` 共 3,576 项通过、0 失败、3 项因未指定 PVF 跳过。
- 使用 0.4.2 PVF 运行 Application.Tests 的 Inventory 命名空间，3,251 项通过、1 项失败。唯一失败为 `PackageOpeningArchiveSurveyTests.Every_archive_package_opens_or_fails_only_for_accepted_content_reasons`。在独立目录解包 `a81a3d2` 并用同一 PVF 单独复跑该用例，基线同样报告应移除已可打开的登记残项 `27`。
- 协议文档全仓对账在基线和候选均报告 523 项问题，两个输出逐字节一致。候选只更新 `0x0013` 的仓库人工段。
- 本地原始日志在仓库内已忽略的 `Server/TestResults/bug-043-197/`。其中 `baseline.log` 为回归断言在旧实现的预期失败，`inventory.log`、`unit.log` 和 `baseline-pvf-survey.log` 用于复核上述结果。

## A21 实测

需要 1 人、1 个隔离测试角色、匹配目标环境的 A21 客户端及 `content:0.4.2` 内容。背包和个人仓库各准备至少 140 件物品，背包装备页和个人仓库各留至少 1 个可用空格。准备几件无装备锁、无整理锁的普通装备，选一件容易识别的装备作为重登对照。有锁的装备和可拆分材料可各准备一组供对照。

1. 打开个人仓库，按约每秒 1～2 次在两边空格交替存取装备，共至少 20 次。两方向都要覆盖，分别试常用点击和拖入空格。尽量覆盖源目标同号或源容器目标同号格放着同模板装备的情况。
2. 检查每次移动能及时显示，源格清空、目标仅有一件，后续操作可继续。用有锁装备和可拆分材料各做一次对照，核对锁图标、堆叠数量和落点。
3. 重新登录打开仓库，确认最后一轮各装备的格位、数量、强化或附魔及锁状态与退出前一致。条件允许时用本地 trace 检查普通存取每笔仅一个成功 `CMD 0x0013`，对照路径的快照在 ACK 后。遇到卡住、空白残影或物品重复，记录时间、两端格号与实际动作。

实机重点是 A21 在密集操作中仅消费 ACK 时的容器显示，尤其是旧本地条目与重复请求的纠偏。网络响应延迟仍随连接状况变化。
