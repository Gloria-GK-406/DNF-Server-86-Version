---
id: domain.inventory.consumable-flags
title: 消耗品与功能券 PVF 手册
layer: domain
domain: inventory
status: active
protocols:
  - 0x0015
  - 0x001E
  - 0x002C
  - 0x0051
  - 0x0064
  - 0x00D0
  - 0x019E
  - 0x0204
  - 0x0357
  - 0x037A
  - 0x03DC
  - 0x03F4
  - 0x0450
code_roots:
  - Server/src/Dfo.Server.Infrastructure/Content/A21StackableActions.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfNativePotions.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfStackableExtensions.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfItemUseRuleDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfStackableActionDefinitionSource.cs
  - Server/src/Dfo.Server.Application/Inventory
  - Server/src/Dfo.Server.Application/Quests
evidence:
  - Server/src/Dfo.Server.Infrastructure/Content/StockStackableExtensions.json
  - Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfStackableExtensionsTests.cs
  - Server/tests/Dfo.Server.Application.Tests/Inventory/StackableActionOpeningTests.cs
  - Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfConsumableBindingsTests.cs
  - Tool/PvfStackableMigration/migrate.py
  - Document/a21-pvf-unknown-flags.md
updated: 2026-12-30
---

# 消耗品与功能券 PVF 手册

**先用原生字段。服务端附加标签放在原生区块全部闭合后的文件末尾，写在顶层。** 位置和客户端依据见[扩展规范](../../architecture/pvf-extension-flags.md)。本页记录 0.4.4 的服务端实现（CurrentImplementation），测试范围见文末。

- 每个脚本最多写一个用途。可在用途前另写一行裸标记 `[server no defaults]`，明确禁止套用旧包缺省声明。只写该标记会去掉旧包扩展能力，仍保留原生动作。停用原生逐档扩容请用专门的 `0 0` 声明。
- 参数均为 Int32。表中的“开关”接受裸标签或 `1` 启用，`0` 关闭。“标记”只接受裸标签或 `1`，移除标记即撤销相应用途。数字不能写成字符串。没有声明且不属于兼容旧包的脚本没有这些附加能力。
- 拼错名称、重复标记、混写用途、参数错误或原生类型冲突，均不能取得对应扩展能力。按动作、槽位、等级、期限、活动状态和角色权限进行的检查仍然有效。`[need material]` 用于购买或兑换，右键额外消耗需有独立依据。
- 专用券只接受与本用途相符的原生效果参数。技能书不能再附回血或异常状态恢复，百分比经验胶囊可带 `[increase status type]`，合成器可带 `[monstercard bind]`，强化药与计时药剂可带持续时间。额外叠加独立动作、扣料或本地药剂效果时拒绝专用结算。客户端效果药本身可以用原生效果字段。

## 现有动作可以表达的规则

| 原生声明 | 服务端处理 |
|---|---|
| `[repair equipment]`、`[repair coupon]` | 区分药剂和修理券，不接受多余动作参数。修理仍检查目标、所在场景和冷却。 |
| `[open aura skin slot]` | [0x0204](../../../protocol/game/client-to-server/0x0204.md) 动作 123 看实际槽位的无参动作。独立 [0x0357](../../../protocol/game/client-to-server/0x0357.md) 保留 A21 查找的 490700411，静态位置 015A4AF3。 |
| `[random recovery fatigue]` | 动作 107 读原生恢复档位和权重，仍须剩余疲劳低于 106。物品的 `[need material]` 只描述购买兑换材料。 |
| `[guild dungeon time ticket]` | 读取正费用和次数 1。NPC 商店按动作要求指定供应商及公会会长，使用时另验公会状态。 |
| `[add enter limit dungeonincount]` | 动作 103 以参数 `1 3900` 增加赫拉斯次数，`1 4000` 增加遗忘之地次数。动作 59 恢复遗忘之地次数须另有 `[init dimension dungeon count]`。 |
| `[add account enter limit dungeonincount]` | `1 6004` 走史诗之路账号额度。副本编号标识目标，未接入的副本或数量不结算。 |
| `[feed]` | 宠物消耗栏要求三个整数的 `[int data]`。第三项为饱食度增量 1–100，前两项不参与本服喂食。 |
| `[gold purify material]` | `etc/amplifyitem.etc` 给出黄金净化物品与消耗数。仍然检查 `[equipment purify]` 和目标装备。 |
| `[shop doll]`、售货机 `[material]` | [个人商店](../shop/trade-and-private-store.md)按人偶档位识别，售货机按原生组读硬币。 |
| `[guild hongbao]`、公会商品种类 20 | [公会](../guild-social/README.md)按红包用途和唯一合法改名商品检查，损坏的配置不能降级成普通发货。 |
| `[upgrade ring ticket]` | [婚戒](../guild-social/marriage-and-housing.md)逐级对应 `[upgrade wedding ring]` 动作与发券货架。 |
| `[guess number item]`、`[seria room deco]` | 猜数字用 `-1 1` 指定唯一随机箱，`0 1` 至 `9 1` 覆盖数字，允许同一数字多个模板。赛丽亚装饰按 `event/seriaroomdecoanimation.evt` 的 `[using item]` 阶段表发放和校验。 |
| 副本 `[required item]` | [活动副本门票](../activities/stackable-actions.md#活动副本门票)按准入信息确定票号和人数对应的数量。补票与入场读取同一票号。 |
| 活动专用动作、材料配方、瞬移与升级 | [活动手册](../activities/stackable-actions.md)说明原生引用、冲突拒绝、期次和独立协议入口。 |

## A21 固定入口和原生参数

[A21StackableActions](../../../Server/src/Dfo.Server.Infrastructure/Content/A21StackableActions.cs) 汇集这组客户端判断。物品有原生动作时先看原生动作。客户端能打开窗口，只能证明有入口。扣费、奖池、资格和是否属于普通结算仍须逐项核实。旧包缺省标记只补足服务端声明，不会给客户端增加动作。

| 入口 | 确认的编号和处理 |
|---|---|
| [调级与再封装](../../../protocol/game/client-to-server/0x0051.md) | 无动作的 `[etc] 0` 中，`14` 是普通蜜蜡，`15` 和 `897` 是普通调整箱。蜜蜡读 7 项 `[Rarity possible explain]` 和 `etc/reseal.etc`。新调级箱沿用原生 kaleido 类型和部位限制。 |
| [开孔](../../../protocol/game/client-to-server/0x037A.md) | 装备钻头 `2749124`、`10005065`、`490002488`、`490003035` 由客户端回退动作识别。时装钻头用 `[add avatar socket]`。 |
| [宠物改名](../../../protocol/game/client-to-server/0x0064.md)和[封印](../../../protocol/game/client-to-server/0x03DC.md) | 改名入口 `25` 必须为 `[creature] 1`。旧 `[server pet rename]` 只在该号兼容，新增物品不要使用。普通封印号 `2683240`、`2683241` 与礼包封印号 `2683804` 必须存在且为无动作的 `[etc] 0`。0.4.4 没有 `2683240`。 |
| [卡片合成](../../../protocol/game/client-to-server/0x019E.md) | A21 为 `2600479–2600481`、`2682573–2682575`、`10006169`、`10099009` 提供合成器专用窗口。末两件在旧包没有普通两卡结算声明。 |
| [开盒](../../../protocol/game/client-to-server/0x0450.md) | 列表 0 的特定入口查找 `10007368` 和 `10007367`，使用正数材料量。列表 4 另有无钥匙入口。`2682272`、`2683808` 的特殊窗口与账号幸运结算分开判断。 |
| [恢复、硬币与神灵庇护](../../../protocol/game/client-to-server/0x002C.md) | `8`、`1085` 为客户端恢复，`1238`、`2600011` 另需五个整数，`10002835` 有专用本地效果。已有 `[is protection of god]` 走原生路径。 |
| [防虚弱](../../../protocol/game/client-to-server/0x002C.md) | 先看 A21 内置组及 `etc/staminapotionlist_chn.etc` 的 `[stamina potion]`。内置 15 件中仅 14 件可一次性消耗。`490700369` 是无限型。0.4.4 动态名单另有 `490003267`。消耗型要求 `[waste] 0` 和正毫秒 `myself`。 |
| [强化药](../../../protocol/game/client-to-server/0x002C.md) | `2600025`、`10007343` 按 `character/expertjob.lst` 中炼金术师的 `[potion info]` 读取唯一正万分值，乘 10 得到服务端十万分值。其他行不自动当强化药。缺失、越界或冲突时拒绝，`2749959` 使用扩展。 |

## 顶层服务端扩展

| 标签 | 参数和缺省值 | 适用条件与执行 |
|---|---|---|
| `[server persist experience]` | 开关，默认关 | 消耗型 `[waste]`，冷却组 99，正经验倍率和正持续时间。ItemUseEffectRuleService 记录到期时间，PotionBuffDomainService 恢复剩余时间。关时仍按原生倍率处理本次会话。 |
| `[server prevent weakness]` | 开关，默认关 | 原生名单外的防虚弱药剂。无经验加成的 `[waste]`，正持续时间且目标为 `myself`。原生名单中的旧开关仍可明确停用。 |
| `[server client effect]` | 开关，默认关 | 客户端自行完成的消耗型 `[waste]` 效果。只允许普通扣件路径已支持的字段组合，例如蔷薇和带本地状态的巨龙药剂。服务端不模拟本地效果。 |
| `[server skill points]` | 依次 SP、TP，两项各 0–65535，不能全零。默认不授予 | `[etc]` 无其他动作。SkillPointBookDomainService 同事务扣书并增加角色点数。 |
| `[server reinforcement bonus]` | 依次为成功率增量 1–100000（十万分之一）、水晶标记 0 或 1。默认无 | 仅原生炼金强化药物以外的 `[expert town potion] 0`，要求 `myself` 正持续时间和四整数 `[effect maintenance]`。原生强化、增幅类型仍读各自原生参数。 |
| `[server quest clear grade]` | 1 史诗，2 外传。无声明时无法判定品级 | 仅无参 `[quest clear]`，QuestClearCouponRuleService 继续检查等级、期限和角色限制。 |
| `[server listed quest policy]` | 0 普通（默认），1 深渊挑战，2 跳过前置 | 仅 `[any quest clear]`。1 要求成就任务且有深渊挑战奖励。2 排除特殊奖励任务。两种特殊策略沿用旧券允许无新目标结算的行为。普通策略无新目标时保留券。 |
| `[server exclude special dungeons]` | 开关，默认关 | 仅 `[achievement quest clear]`，开启后称号任务额外排除 10001–10010。 |
| `[server level experience percent]` | 标记 | `[etc]` 0，原生 `[increase status type]` 为 `[expUpByPercent]`，后跟百分数 1–100。由 PvfExperienceItemDefinitionSource 读取，等级与硬核模式限制照旧。`[expUp]` 和 `[expPercentUp]` 仍按原生语义执行。 |
| `[server timed potion]` | 一个非负整数，默认无 | `[expert town potion]` 0。正数须等于唯一的 `[usable event]`，0 要求没有该字段。声明允许按计时药剂处理，不能代替活动日程。仅支持施加给 `myself` 的正毫秒时长及 `[effect maintenance]` 为 `1 1 1 1`。PvfPotionBuffs 从 `etc/variousbuffstackablelist.etc` 和 `etc/variousbufflist.etc` 取同类效果，总权重必须为 100。物品映射、效果编号和每个候选均须唯一。效果组为 `random_box_buff`，类型为 `expire_time`，类型参数为 `0 0`。 |
| `[server revive coin]` | 开关，默认关 | 无其他动作的 `[waste]` 0。使用一件向复活币余额加一，礼包按奖励数量发到同一虚拟槽 1。普通右键扣件路径不能再次消费。 |
| `[server skill reset]` | 开关，默认关 | 无其他动作的 `[etc]` 0。CharacterSkillRefundService 在退点时先查快捷栏再查消耗品栏，同栏按槽位排序。一次批量退点只扣一瓶，提交时复核槽位、模板、数量与到期状态。 |
| `[server card compound]` | 标记 | `[expert town potion]` 0，必须另有唯一的 `[monstercard bind]` 0、1 或 2。只在上表八种 A21 窗口内选择普通两卡结算。不得用同名标签给新号创建窗口。 |
| `[server expansion]` | 种类、目标 | `1` 个人金库，24 至 200，每档加 16。`2` 背包，目标 8、16、24。`0 0` 停用。不能改写[客户端绑定的商城服务](storage-and-sorting.md)，原生动作不重复升级。 |
| `[server purchase reward pair]` | 两个不同的正整数奖励模板号 | `[booster]` 0。PvfCeraShopDefinitionSource 只允许一组闭合的 `[booster info]`，恰有两条等量、正数、权重 1000 的必得 `[etc]` 奖励，且与声明一一对应。购买时展开，不能据此绕过购买限制或自动展开普通库存礼盒。 |
| `[server lock avatar rewards]` | 标记 | `[booster]` 0。PvfPackageOpeningDefinitionSource 给装扮奖励写入交易限制 1。修改旧包时应保留原有锁定声明。 |
| `[server seria luck]` | 标记 | `[random upgradable legacy]` 1。仅上表两种特殊窗口。旧包只给 `2682272` 结算账号幸运值。材料和消耗数量仍读 `[sealing removal item]`。 |
| `[server growth equipment rewards]` | 两个不同的正整数，依次为强化券、永久化券 | `[booster selection]` 0。灵跃礼盒同时修改 EVT 的 `[growth equipment box index]`，并校对券上配对、强化名单和永久武器限制。 |
| `[server phoenix starter box]` | 标记 | `[booster selection]` 0。不死鸟首发礼盒，仍须验证活动武器、兑换条件与奖励表。详见[装备手册](equipment-and-disjoint.md)。 |
| `[server beanstalk potion]` | 标记 | 魔豆藤培养药剂。`[compound item]` 指向自身，叶片也要指向产物，原生配方决定数量。 |
| `[server snorkeling phase]` | 期次 1–3、代表商品模板号 | 浮潜机会券。代表商品、两种券与当期奖励使用同种珊瑚，价格和限购另验。 |
| `[server bingo box]` | 标记 | 原生 `[bingo]` 上界 10、20、30、40、50 各提供一个箱子。 |
| `[server lucky balloon darts]` | 红、黄、蓝、绿四种飞镖的不同正整数模板号 | `[lucky balloon item]` 参数 `-1 1`，各材料必须可解析。以上四种活动的完整条件见[活动手册](../activities/stackable-actions.md)。 |

例如给新技能书分配 12 SP 和 3 TP，原生字段之后只追加以下内容。

```text
[server skill points]
12 3
```

## 内容迁移和验证

[旧脚本声明表](../../../Server/src/Dfo.Server.Infrastructure/Content/StockStackableExtensions.json)只为未修改的历史内容提供缺省值。按完整路径与脚本原始字节 SHA-256 同时匹配，覆盖核对过的 0.3.2、0.3.5、0.4.2、0.4.3-quest115.1、0.4.4 样本。改动脚本、重排字符串索引或更换路径都可能让旧值失效。不要向表里追加新物品。新内容在脚本末尾显式声明，迁移后保留 `[server no defaults]`。只恢复旧脚本的全部原始字节可能重新命中旧值。

**涉及交易、交付或停用策略的旧脚本须明确选择。** 旧路径的装扮交易锁、赛丽亚幸运值、购买奖励组合、扩容、灵跃礼盒和不死鸟初始礼盒，内容指纹失配且没有显式声明时拒绝按普通物品处理。重新打包后应补回用途。要恢复普通原生行为，在确认不会意外解锁交易或扩容后单独写 `[server no defaults]`。新路径没有这些保护，应连同用途一起迁移。

[迁移工具](../../../Tool/PvfStackableMigration/README.md)从未改动的 0.4.4 派生可编辑脚本和隔离测试包。它给 85 份脚本写入上述标记和用途，并为旧包所缺的史诗药剂在原生表补一行概率映射。旧包只有在整行缺失且原效果仍是史诗掉率时才会补值，重复、损坏或已明确声明的映射不回退。

- 用 0.4.4 比对 43,037 个模板的 11 类服务端读取结果，忽略附加的原始标签名后，原包和迁移包一致。85 份脚本中，6 份普通合成器和 1 份赛丽亚幸运盒仍依赖 A21 专用入口。其余 78 份另做换编号、换路径、停用旧声明的隔离回读。11 份停用声明保持停用。
- 换号须同步配方目标、商城货架、活动表和 Buff 索引。`3` 的右键退点提示有专用判断，技能页支付独立处理。技能书数值可配置，客户端右键能否进入仍需逐个确认。
- 回归入口为 `PvfConsumableBindingsTests`、`PvfStackableExtensionsTests`、`PvfActivityStackableTests`、`PvfGrowthEquipmentDefinitionSourceTests`、`PvfStackableShopServicesTests` 和 `PotionBuffTests`。
- A21 对新增标签的完整加载、UI、发包与结算仍待实机对照。客户端静态证据仅覆盖[已记录的解析路径](../../../Document/a21-pvf-unknown-flags.md)，未验证其他脚本格式。
