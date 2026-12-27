---
id: domain.inventory.recipe-engine
title: 设计图机制开发与验收
layer: domain
domain: inventory
status: active
protocols:
  - 0x0019
  - 0x00EE
  - 0x010F
code_roots:
  - Server/src/Dfo.Server.Infrastructure/Content
  - Server/src/Dfo.Server.Application/Inventory
evidence:
  - protocol/game/client-to-server/0x0019.md
updated: 2026-12-27
---
# 设计图机制开发与验收

先读[策划指南](recipe-authoring.md)确定原生字段和本服扩展。这里记录当前实现。字段存在、服务端能结算、客户端能提交和物品能获取分别验证。协议依据见 [0019](../../../protocol/game/client-to-server/0x0019.md)、[00EE](../../../protocol/game/client-to-server/0x00EE.md) 和 [010F](../../../protocol/game/client-to-server/0x010F.md)。本轮没有更改线上包格式。

## 从声明到入口

1. `Tool/RecipeAudit/InspectRecipes.cs` 枚举归档脚本，按 `[stackable type]` 的引号值识别图纸，再按列表关联 ID。`--fields` 保留每段序号、标签、token 类型和值，包括空段和重复段。索引外只给路径和诊断。`PvfRecipeContentSource.Inspection.cs` 校验段名、闭合、重复、显式对和整数编码、互斥字段和标量范围。失败只提供当前第一条诊断，修复后重查。不能从价格、兑换、说明文本或掉落条件推演消耗。
2. 普通持图由 `PvfRecipeContentSource.cs` 和 `.Fields.cs` 编成 `RecipePlan`。两个索引须能唯一定位真实脚本，尾值 0、1、2、5 共用结构判定，`[recipe mode]` 如有声明则必须与输入一致。堆叠材料按 ID 累加后检查范围，按首次出现的顺序结算。输入装备按模板单件分配，多个模板需要显式主件。材料与产物不能循环。明确失败输出与成功产物的语义，角色、职业及物品实例的动态资格留给应用层。按归档实例缓存成功和失败结果，换档重建实例。
3. `.Equipment.cs` 选择原样继承、普通表、第二表或命名表。`.Legacy.cs` 仅兼容 0.4.2 无明确属性声明的 1,319 对模板、31 对释魂重封及两种旧分解师产物。基线为 ec20c3d。请勿把新图追加到兼容清单。旧兼容表以外，只有单装备输入、无概率且未标第二表时，尾值 2、5 或明确声明 transform 的配方才可默认用第一表。明确的继承、编号表或命名表按各自规则校验，非法配置不回退。新组合建议显式声明，不按文件名或本地化文本猜测。旧模板组合也可通过显式策略控制。普通装备强化按**产物**模板的稀有度和称号类型分流。
4. `.Special.cs` 分离主动材料指向的下一步与直接指定成品两种查询。固定数量、正数材料对和至少一个回指同时成立才能生成 MaterialsOnly 计划。中间品可再参与合成，单次请求只执行一步。无图纸入口不额外扣图。0.4.2 固定单料 4 组、双料 7 组，选 N 种和负数占位未开放。
5. `.Infinite.cs` 联查 `event/infiniteupgradeevent.evt` 的 upgrade recipe、五档 level、`etc/upgrade.etc` 及 `etc/serverparameter.etc` 的同名表。按相邻两档的同一个键找装备，每步 28 条，共 112 条。只试算命名表强化结果。活动时间、参与资格、材料和实例改写证据不足，不产生可提交计划。普通转换可独立引用合法命名表。
6. 专用入口各自负责资格。罗杰必须在 NPC 角色和菜单均有登记。副职业 00EE 批量按尝试数付费，单次产量乘成功次数，选卡要有实例和卡片目录。圣物 010F 由书和目标实例决定映射。[职业](../../../Document/tasks/bug-043-175/ExpertRecipes.md)及[圣物](../../../Document/tasks/bug-043-175/Relic.md)沿用原事务。未匹配的内容不能降级成普通消费。

## 结算与随机

`RecipeCraftDomainService` 从会话、来源槽位、使用条件、配方和次数开始，在同一游戏事务内执行。一般制作先检查全额材料。`ItemMakingRuleService.Decide` 根据制作前点数和角色等级判定准入、成长与强化奖励。`ResolveRewards` 按材料 ID 合并后计算节省量和净用量，有品级保底时根据传入的随机种子确定最终品级，保留自然抽到的更高档位。成功扣净额并应用成长，失败仍扣原价。审计工具与运行时共用 `ItemMakingRuleService.SuccessCosts`。允许节省的 ID 为 3037、3134–3141、3152–3160、3166、3174。分别增加优质强化档权重 100、200、400、500 万分点。奖励和拒绝展示见[等级规则](../../../Document/tasks/bug-043-175/Mastery.md)。

- 普通持图的两种输入写法共用成本编译。ID 0 汇总为每次尝试的 `RecipePlan.GoldCost`，不进入物品模板查询、背包选槽、专精减免和合成物品消耗行。纯金币允许物品成本为空。罗杰生产菜单仍专用，按成品合成的 MaterialsOnly 计划不接受金币。
- 按次数校验总额并通过 `SpendGoldEffect` 扣随身金币，随图纸、材料、产物或装备转换同事务提交。仅在有扣款时从 `GoldEffectChange` 取余额，沿用背包虚拟槽 0 刷新。审计工具的 `--inspect` 将 GoldCost 与 Gross 分列。
- 失败返还仅允许普通可堆叠物和不重复的主件保留声明。概率失败扣本次原价、消耗额外装备、保留主件，按声明返还，无成功成长、节省或广播。配置或资产校验拒绝不发奖、不扣费。写入异常回滚整笔。重放交给命令层处理。
- 原生万分率乘 100 后和本服百万分率使用同一阈值。生产 `NextMillion()` 直接抽取 [0,1000000) 整数。小于阈值成功。编号、命名调整另抽一次，以原等级的 32 列权重累计定位。普通制作强化与成长走独立的制作等级表。测试时固定抽值，覆盖 0、临界前后及 999999。
- `RecipeCraftDomainService` 查找唯一的主件与额外装备实例，把快照交给 `RecipeCraftRuleService` 校验。规则服务根据显式传入的随机值判定成败，只有成功且需要调整属性时才要求第二次抽取。规则服务在扣料前准备属性变换，领域服务在同一事务内扣料，成功时对原实例应用变换。
- `RecipeEquipmentConversion` 要求来源和目标装备类型一致，拒绝成长装备及不支持的绑定类型。主件可在 trade 和 sealing 之间转换，另支持 free 到 sealing，普通调整保留原封装状态。协议没有实例选择位时，同模板多件拒绝。校验锁定、过期、耐久、异界气息与调整表。转换成功原位修改主件，额外装备按实例消耗。命名表缺增幅分布时拒绝增幅件。无明确锻造清除规则的调整拒绝锻造件。不要通过返还同 ID 来复制主件。
- 成功广播、库存同步和聊天消息来自结算回执。等级不足公告给最低和当前等级。旧版堆叠物品广播模板可能显示 +0。自定义标记只经过服务端验证，A21 可能在发包前拦截，不能假定客户端自动显示自定义成功率或净成本。

## 复核步骤

从仓库根运行，设置 `PVF_ARCHIVE_PATH` 指向待测归档。新文件名和报告目录需未占用。

```powershell
dotnet run --project Tool/RecipeAudit -c Release -- --fields fields.jsonl
dotnet run --project Tool/RecipeAudit -c Release -- --inspect 10087140 86 140
dotnet run --project Tool/RecipeAudit -c Release -- --inspect 2631000 86 0
dotnet run --project Tool/RecipeAudit -c Release -- --event 10090324 101000333 0 999999
dotnet run --project Tool/RecipeAudit -c Release -- audit-out
```

预览中的角色等级和专精点数仅用于专精计算。第一个案例的无色小晶块和中级硬化剂从 100、12 降到 80、10，第二个案例最低 4 级、当前 1 级。活动示例把 101000333 映射为 101000334，强化结果为 3。预览不读取角色背包，不对可执行性作最终承诺。原离线报告仍提供来源图谱，不能据此剪掉不可获取的字段组合。

## 增加一项机制

先明确字段属于普通图、外部目录、关联表还是独立命令。把原始段、允许值、缺省行为、互斥条件和非法样例写入策划指南。再补编译校验、不可变计划、预览、事务处理与回执。沿用 `IRecipeContentSource`，不要从 Application 引用 Infrastructure。遇到需要选槽或客户端新字段的功能，先验协议再开放。

最低回归包括 `PvfRecipeCompositionTests`、`PvfRecipeSpecialTests`、`RecipeCompositionTests` 和 `AuthoredRecipeTests`。最后一项把[独立作者样本](../../../Server/tests/Dfo.Server.Application.Tests/Inventory/AuthoredRecipes.json)写入临时 PVF，通过实际读档、使用限制、制作服务和数据库检查图纸与库存。物品放置和产物模板来自固定真实档。设计图样本仅用于测试，不改正式内容。`EquipmentDrawingTests` 用 0.4.2 的 54 张堆叠图和 74 张装备图逐张结算，另验 5553 缺少第二个 3026 时拒绝。完整数据和限制见[验收记录](../../../Document/tasks/recipe-175-refactor/TaskContract.md)。
