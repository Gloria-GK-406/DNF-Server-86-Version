# 活动记录

Issue #149 为开放状态，GitHub 无评论。已确认派工基线和仓库内记录路径。工作区外层 Document 等链接指向共享目录，仅访问版本内容与上游只读参照。

## 内容和适用范围

- **ContentStatic / Confirmed**。ClientStore 固定版本 `content:0.4.2` 的 `Script.pvf`（SHA-256 `935683FBFED7B19039324ACC8D8948FAC36F64D875018D626D7B921E34096645`），经 `PvfProbe lst n_quest/quest.lst 20570` 解析到 `Daily/chn_bosstower.qst`。等级 60–99，NPC 72 接取和提交，`[daily]`、`[seeking]`，提交物 `2749094 × 25`，固定奖励 `2749096 × 1`。`PvfProbe lst stackable/stackable.lst 2749096` 显示奖励名称为「亡灵宝箱」。
- **ContentStatic / Confirmed**。本地 dev 和 release 挂载文件的哈希分别以 `CEDE9FB0` 和 `E1F3A25C` 起始，版本仓固定文件与两者均不同。实际部署内容未读取。固定版本任务索引共有 114 条首 grade 为 `[daily]` 的记录。副职业材料任务 177 与安徒恩任务 2683 均属此 grade；专用任务 8557（巨龙结晶兑换）和 8520（成长支援救援）保留各自日限，20549（南部溪谷）保留专用处理。1994、4533 在该版本索引中未列出，其受管逻辑由合成内容回归覆盖。
- **UpstreamReference**。ServerS4A21 的 `DailyQuestCompletionCycleSelfTest.cs` 覆盖同日原子上限、06:00 刷新、旧时间重试和回滚。其 grade 映射还包含 `special daily` 和 `daily random`，本项沿用当前分支的受管每日和专有规则。
- **CurrentImplementation**。基线 `a81a3d2` 的可接查询把普通 Daily 当作可立即重复的任务，而普通接取和提交没有读取当日完成记录。新回归在基线上分别捕获交付后列表仍含 20570、跨日交付当天仍能再次接取。候选在接取与批量可接查询中读同一份 SQLite 周期记录，在奖励预检通过后、扣料发奖之前以条件 UPSERT 登记一次。计数、资产、任务日志和结算事件共用原有工作单元。既有 `ClaimAsync` 调用方保持原语义。批量任务完成券受原有主线和支线筛选约束。直清券的指定任务模式可清配置点名的每日任务，但不执行该任务的交付扣料或发放物品、金币奖励。直清券发经验的模式限于已接主线任务。循环、镜像、挑战及受管任务沿用各自结算路径。
- **ClientStatic / Unknown**。`NOTI 0x0015` 是服务器推送。选人进世界、成功接取或放弃其它任务等现有路径可重新求取并发送列表。打开 NPC 窗口是否独立触发网络刷新缺少 A21 证据。当前候选按下次服务器查询生效，日切本身不会主动推送。新修复尚无抓包或实机记录。历史交付没有本次新增的周期记录，升级当日可能再允许一次成功交付。

## 用户实测

准备 1 个 60 级或以上角色，75 个「强韧的亡灵碎片」，并留出「亡灵宝箱」堆叠空间。客户端和测试服配同一份 0.4.2 内容。用测试服当前配置的业务日切时间，默认北京时间 06:00。另备一条可安全接取或放弃的普通任务用于主动刷新列表。

1. 在日切前找暗黑城占卜师希莫娜，接取并交付「改变命运的钥匙」。确认碎片从 75 变 50、宝箱净增 1。重新打开任务列表以及重登一次，确认当天接不到，碎片和宝箱数量维持原结果。
2. 保持在线跨过下一次日切。接取或放弃一条无关任务，触发全量可接列表刷新，再找希莫娜。确认 20570 重新出现。回选角色再进世界，确认仍可接。接取 20570 并保留到下一次日切。
3. 再跨一次日切，确认任务仍在已接列表，碎片仍为 50。提交后确认碎片降到 25、宝箱再增 1。同日确认列表隐藏且无法再接。期间保留宝箱，便于直接比对数量。

只跨一次日切的走法用两个 60 级以上角色，各准备 50 个碎片。先让角色 B 接取并保留任务，再用角色 A 执行步骤 1。日切后先在角色 A 上刷新并重登核对解锁，再切到角色 B 核对任务仍在、首次提交扣 25 个碎片并发 1 个宝箱、随后当日再次接取被拒。直接接取拒绝、多倍提交、回滚和旧在途行的保护由隔离自动化验证。

## 自动化证据

- 代码基线保持原样，仅追加两条回归，运行 `dotnet test Server/tests/Dfo.Server.Application.Tests -c Release --filter FullyQualifiedName~OrdinaryDailyQuestTests`，两条均在当日限制断言失败。候选再增加同事务故障回滚及旧在途记录保护，合计三条均通过。
- 对固定 0.4.2 PVF，以标识 `OrdinaryDailyQuestTests`、`OrdinaryQuestEffectTests`、`WorldContentRuleTests`、`MirrorAradQuestTests`、`GiantDragonCrystalQuotaTests`、`GameplayWriteEntryTableTests` 作 FullyQualifiedName 过滤，135 通过，0 失败，0 跳过。
- 扩展为全部 `.Quests.` 加世界规则、巨龙额度与写入口守卫，候选 396 通过、1 失败、3 跳过。独立导出的未修改基线 `a81a3d2` 使用同一 PVF 与过滤条件，393 通过、1 失败、3 跳过。唯一失败均为 `Actual_awakening_quest_975_targets_the_map_of_death_tower_floor_30`，预期 30030、实际 null。三条跳过均为恢复版巨龙清图内容用例。
- `python -B Tool/ProjectReferences/check.py` 通过，核对 14 个生产项目和 35 条直接引用。隔离测试使用执行器、既有命令与临时 SQLite。重开测试库验证落盘记录，无独立 Host 重启或 A21 重登入口运行证据。

- `dotnet test Server/86JP.Server.slnx -c Release --filter 'Category=Unit'` 成功，3,576 项通过，3 项 Host 单元用例跳过，0 失败。
