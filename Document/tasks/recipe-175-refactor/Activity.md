# #175 设计图机制重构验收记录

2026-12-27。先提交 [验收目标](TaskContract.md)（ccdd558），再分派编译、事务、特殊合成三项实现。主控整合预览、诊断、临时归档和实机测试。独立作者另开无历史会话，只收策划手册和样例交付路径。

固定档为 0.4.2，SHA-256 `935683FBFED7B19039324ACC8D8948FAC36F64D875018D626D7B921E34096645`。证据目录 R 为本机 `E:/Project/DNF/isolated-labs/issue-175/integration/refactor`，未把运行库和原始客户端内容加入 Git。

## 1. 字段及入口

- 旧盘点 `E:/Project/DNF/Document/issue-175-recipe-fields-20261227/`，本次 `R/fields5.jsonl`。逐文件识别 9,268 项登记图和 148 份未登记脚本。共 43 个非闭合标签、97 种字段集合。原始值按段保留，非法图无执行计划。扫描命令及解释见[开发指南](../../../knowledge/domains/inventory/recipe-engine.md)。
- `R/summary5/recipes.csv` 与 `R/../audit-final/recipes.csv` 按 ID 对齐。8,547 项 0019、135 项职业、31 项 NPC、5 项选卡、550 项没有执行计划。除下述 10 项，其他 9,258 项每一列相同，含 540 项原先也无计划的内容。登记中有执行入口的共 8,718 项，不据此推断可获取或可完成。
- 10 项由旧的静态计划改为提前拒绝。8064–8067、10012115–10012116 要装备输入且没有受支持的转换声明，8207–8208 涉及时装且产物 10001351 缺可判定模板，10012063–10012064 缺来源模板 100331147、100331148。旧版也未能完成结算，见[原始核对](../bug-043-175/Activity.md)。另核对 1242–1246 显式装备批量和 7089 编码单次的差别。
- 此轮基线中未声明本服模式的尾值 2、5 分别 54、74 项不自动执行。后续已按结构接入，见 §5。活动四步各有 28 个同键映射。`--event 10090324 101000333 0 999999` 得到 101000334、强化 3。无活动资格与扣费证据，只读。无图纸固定合成可识别 4 个单料和 7 个双料，未开放自选 N 种。
- 旧装备转换保留 1,319 对缺属性标记的兼容关系和 31 对释魂重封关系。新模板用显式策略，避免通过文案或单个返还标记推断重封。

## 2. 新图创作与反例

[独立样例](../../../Server/tests/Dfo.Server.Application.Tests/Inventory/AuthoredRecipes.json)覆盖换序、材料种数与数量变化、编码、模式 2、百万分位、临界抽值、双写和冲突。10 份新图按原始 token 生成临时归档，复用生产读档、使用与库存事务，真实物品放置取固定档。5 份成功、2 份有效失败并返料、3 份拒绝，逐项检查库存及扣图。未把虚构图发给 A21。根据作者反馈补写闭合方式和拒绝案例。

另用合成内容与应用测试分别检查 5 型显式转换、主件与牺牲件分离、百万分位命名表、成长、重放、锁定与异常回滚。未把分层测试表述为所有组合的实机成功。

## 3. 定向回归

- 0.4.2 采用 Release，限制构建并发。应用使用 `DFO_ITEM_MAKING_MANIFEST=R/equipment.txt` 和 `DFO_RELIC_MANIFEST=R/../relic/map.tsv`。逐图验证 6,899 张专精装备图（`equipment.txt.results`）及 1,688 条圣物映射，核对 31 个罗杰菜单配方。职业为批量、选卡及拒绝等专项抽测，未逐一实机执行所有图。
- 重点检查 ItemMaking、Recipe、Drawing、RelicEmancipate、CompoundItem、NpcProduction、ExpertJobCraft 及两项活动回归。专项数字以下方最终记录为准，不重复计算重跑。未运行整仓所有测试。
- 修复测试前置条件。专精 1 级角色不能承担巨剑成功入包回归，成功夹具改用 60 点，独立拒绝用例保留。旧合成档缺材料脚本，补齐实际文件，负例继续要求拒绝。没有放宽生产条件。
- Host 附带卡西动态 NPC 显隐用例需静态原档和移除静态 NPC 的派生档。0.4.2 已无静态卡西，故该项跳过。以 0.3.2 和工具派生夹具对照，候选与 ec20c3d 同报 GameplayOffExecutorException（TakeExpiredPotionBuffs）。见 `R/cashy.trx` 和 `R/basecashy.trx`。该异常不涉及图纸，未改无关模块。

### 复核结果

实现提交 fea34eb。0.4.2 定向去重共 284 项通过、0 失败、1 跳过。应用 170（最终程序集 app6.trx，finalequipment.txt.results 再次逐 ID 核对 6,899 项全部 OK）、基础设施 95（infra5.trx）、协议 13（protocol4.trx）、Host 6 通过 1 跳过（host4.trx）。首次恢复 0 型批量时误将整数编码 7089 纳入，infra4 抓住该差异，随后只保留显式 0 型批量。最终审计和 infra5 已核对两者，应用层在修正后串行复跑 38 项相关测试全部通过（target6.trx）。0.3.2 的卡西对照独立列示，不计入这些数字。

### 复现方式

从[开发指南](../../../knowledge/domains/inventory/recipe-engine.md)生成审计目录，使用固定基线的 recipes.csv 中 settlement 以 `making=` 起始的 ID，每行一个数字保存为 UTF-8 文本。与独立基线逐项比较，避免由待测计划自行确定预期覆盖范围。圣物 TSV 格式见[转换说明](../bug-043-175/Relic.md)。在仓库根配置三项环境变量，依次使用 `dotnet test Server/tests/Dfo.Server.<项目>.Tests -c Release -m:1 --filter "<筛选>"`。每个筛选项均用 `FullyQualifiedName~` 前缀，以竖线连接。

|项目|筛选项|
|---|---|
|Application|ItemMaking、Recipe、Drawing、RelicEmancipate、CompoundItem、NpcProduction、ExpertJobCraft、Beanstalk、JewelryBattle|
|Infrastructure、Protocol|Recipe、ItemMaking、CompoundItem、NpcProduction、RelicEmancipate、ExpertJob、Drawing|
|Host|BeanstalkTests、JewelryBattleHostTests|

## 4. A21 本轮实机

ClientVerified，单个 Client-175，专用回环服，SQLite 备份 API 复制的隔离角色库。日志 `R/live/runtime/host.stdout.log`，复核库 `R/live/runtime/store-175.db`。本轮实测后仅调整了 0 型确定性装备批量条件，所测两张均为 1 型。

|时间|实机操作与展示|退出后检查|
|---|---|---|
|12:39:49|Master175，专精 8，右键 10087140，制作得到 +8 军用左轮枪，聊天显示本次节省 22 个材料。日志 Compound committed character=3|图 12→11，成品 104000205 一件。共享 3037 余 19,920，3153 从 900 到 890，3050、3162 各余 896，3166 余 897，3174 余 899。与预览净耗 80、10、4、4、3、1 一致|
|12:40:18|Fresh175，专精 1，右键 2631000 制作。居中公告写明武器制作最低需要 4 级、当前 1 级，点击确认关闭。日志 ItemMakingLevelTooLow|图仍为 12 张，个人备料各 900，共享余额未再变化，未新增 510013 或专精点数|

正常退出游戏，回收本次测试服。无发布档、客户端文件和玩家库变更。

## 5. 追加验收，旧图按材料和产物分流

2026-12-27，基线 b43ca09。仍用上述 0.4.2 归档。证据目录 T 为 `E:/Project/DNF/isolated-labs/issue-175/integration/type25`。原始尾值含义仍未知，依据及实测范围见 [0x0019](../../../protocol/game/client-to-server/0x0019.md)。

- 将 `T/summaryFinal/recipes.csv` 与 `R/summary5/recipes.csv` 按 ID 逐列对比。9,268 张中普通 0019 从 8,547 增到 8,675，无计划从 550 减到 422。职业 135、NPC 31、选卡 5 不变。改变入口的集合恰好为 54 张尾值 2 和 74 张尾值 5。其余 9,140 张仅 680 张的审计展示分类从「非堆叠索引输入」细化为「装备调整表」，没有成本、产物或结算变化。
- 另从 `T/fieldsFinal.jsonl` 逐张读取原始输入输出，按 ID 汇总重复材料，与计划成本、产物、测试 ID 集合比对，128/128 相符。5553 包含两行 3026×1，合计 2。重复装备、重复返还、数量溢出、错误模式或缺表不放行。
- `EquipmentDrawingTests` 以实际模板在隔离角色库逐张制作。54 张验证扣图、扣料和堆叠产量。74 张验证同 UID、同槽位、扣料、第一表调整以及各组末件的重载。73 对主件模板为 free → sealing，5753 为 sealing → sealing。5553 仅有一份 3026 时拒绝，保留原件、图纸、该材料和共享小晶块。另用虚构配方验证尾值 5 制药、尾值 2 转换、显式策略、冲突拒绝及重复材料两种编码。
- Release 定向测试 371 项通过、0 失败、0 跳过。见 T 目录 `Application.trx`（174）、`Infrastructure.trx`（184）、`Protocol.trx`（13）。其中 `gear.txt.results` 与清单逐 ID 核对，6,899 项均 OK，另通过 1,688 条圣物映射核对。未运行整个解决方案的全量测试。
- A21 使用 `T/runtime` 的拒绝基线和其独立副本 `T/verification/runtime`，日志与数据库分别为 `host.stdout.log` 和 `store-175.db`。客户端只实测 5001、5200，均从原先拒绝变为制作成功。测试服及客户端已关闭。两张图的客户端名称仍为占位文本，未改动 PVF。

## 6. 追加验收，普通持图的金币材料

2026-12-27，基线 dacbd3a，沿用 §5 的 0.4.2 归档与 T 目录。

- 对比 `T/summaryFinal/recipes.csv` 和 `T/goldV2Summary/recipes.csv`。9,268 张索引内图纸仅 14 张改变入口，均由无计划转入普通 0019。5 张纯金币图为 10002152–10002156，9 张混合图为 5103–5105、5107–5112。普通 8,689、职业 135、NPC 31、选卡 5、无计划 408。
- 原 422 张中共 41 张有金币输入。剩余 27 张内，6 张材料与产物相同，18 张装备转换缺处置策略，3 张带未开放的产物可升级标记。未改获取来源、活动准入或继承策略。
- `goldInfra1.trx` 129 项、`goldApp2.trx` 152 项、`goldProtocol.trx` 13 项全部通过，无跳过。14 张均使用真实 PVF 逐张结算，覆盖余额恰好用尽、批量与重放。其他用例覆盖余额不足、金额溢出、背包满回滚、装备转换和虚构图 97468012 的概率失败。装备图清单 `goldApp2.txt.results` 共 6,899 行 OK。
- [A21 及隔离库核对](../../../protocol/game/client-to-server/0x0019.md)覆盖纯金币与混合各一张。记录位于 `T/goldVerify/runtime`。已正常退出并回收测试服。
