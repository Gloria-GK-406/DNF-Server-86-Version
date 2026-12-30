---
id: domain.activities.stackable-actions
title: 活动消耗品、合成与功能券
layer: domain
domain: activities
status: active
protocols:
  - 0x0015
  - 0x002C
  - 0x00ED
  - 0x01B2
  - 0x0204
  - 0x034F
  - 0x04B0
  - 0x04C5
  - 0x04D9
  - 0x04DF
  - 0x04F2
  - 0x04F3
  - NOTI-0x006C
  - NOTI-0x01C5
  - NOTI-0x01C6
  - NOTI-0x048A
  - NOTI-0x049D
code_roots:
  - Server/src/Dfo.Server.Infrastructure/Content/PvfActivityStackableIndex.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfRecipeContentSource.Special.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfSnorkelingContentSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfFishingContentSource.cs
  - Server/src/Dfo.Server.Application/Events/Features/Fishing
  - Server/src/Dfo.Server.Application/Events/Features/ActivityItemUse.cs
  - Server/src/Dfo.Server.Application/Events/Features/Beanstalk
  - Server/src/Dfo.Server.Application/Events/Features/JewelryBattle
  - Server/src/Dfo.Server.Application/Events/Features/Snorkeling
  - Server/src/Dfo.Server.Application/Events/Features/Bingo
  - Server/src/Dfo.Server.Application/Events/Features/LuckyBalloon
  - Server/src/Dfo.Server.Application/Events/Features/PhantomAnvil
  - Server/src/Dfo.Server.Application/World/DungeonTicketRuleService.cs
evidence:
  - protocol/game/client-to-server/0x034F.md
  - protocol/game/client-to-server/0x0204.md
  - Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfActivityArchiveTests.cs
  - Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfActivityStackableTests.cs
  - Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfActivityStackableTests.Boxes.cs
  - Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfActivityStackableTests.Fishing.cs
  - Server/tests/Dfo.Server.Networking.Tests/Characterization/FishingNativeWireTests.cs
  - Document/tasks/a21-activity-95/native-ui.md
  - Server/tests/Dfo.Server.Host.Tests/Game/SnorkelingTests.cs
  - Server/tests/Dfo.Server.Application.Tests/Inventory/OnlineTicketRefillRegistrationTests.cs
  - Server/tests/Dfo.Server.Application.Tests/Inventory/DungeonTicketArchiveTests.cs
  - Document/a21-pvf-unknown-flags.md
updated: 2026-12-30
---

# 活动消耗品、合成与功能券

活动从 PVF 确认物品身份，再按实际背包槽、活动开放期和角色进度结算。以下为 **CurrentImplementation**。旧模板号只用于核对现行内容。

## 设置物品

先检查原生 `[stackable type]`、`[action type]`、配方与活动表。**补充标签写在所有原生区块闭合后的文件末尾，位于根层。** 参数用 Int32。开关建议显式写 `1`。同一物品只写一个用途，拼写、重复、作用域及兼容旧包的约束见 [消耗品与功能券 PVF 手册](../inventory/consumable-flags.md)。

| 用途 | 原生类型和动作 | 末尾补充声明 |
|---|---|---|
| 魔豆藤培养药剂 | `[waste] 0`，`[compound item]` 指向自身 | `[server beanstalk potion] 1` |
| 浮潜机会券 | `[waste] 0`，`[snorkeling chance item]` 无参数 | `[server snorkeling phase] 期次 代表商品模板号`，期次为 1 至 3 |
| 宾果分档箱 | `[etc] 0`，`[bingo]` 后跟该档最大号码 | `[server bingo box] 1` |
| 幸运气球飞镖礼盒 | `[expert town potion] 0`，`[lucky balloon item] -1 1` | `[server lucky balloon darts] 红镖 黄镖 蓝镖 绿镖`，均为不同的正数材料模板号 |

例如二期浮潜券的末尾可以写成

```text
[server snorkeling phase]
2 490002430
```

改号时同步更新原生表、引用来源与货架。旧包只对路径和脚本指纹都匹配的模板补默认声明。改过脚本的派生包应自带标签。服务端共享一份动作索引，启动时可以预热。声明缺失、物品与装备重号、来源歧义或叠加独立消耗效果时，不认领相应的活动用途。

## 合成与培养

[动作 131](../../../protocol/game/client-to-server/0x0204.md) 用当前背包槽确定来源。只支持以下两条配方及魔豆藤培养。通用合成允许的其他配方不会自动接入。两条配方都要求产物的 `[compound need material info]` 恰有一种材料、数量为正，材料的 `[compound item]` 反向指回产物。统一合成服务按配方扣料和发放产物。

- **魔豆藤**只在培养药剂上标记用途。通关给叶子、活动日历给药剂模板、培养扣一瓶都使用同一组定义。现行配方为四片叶子合一瓶。右键药剂与 [培养菜单](../../../protocol/game/client-to-server/0x04C5.md) 共用培养事务，活动开放且阶段为 0 至 2 时才能递增一次。成熟后再用不扣药。0.3.5 原包的旧药剂使用 `[Red envelope item] 0`，只有命中原脚本指纹及默认声明且配方有效时才兼容。自定义脚本使用上表的自指动作。其他福袋不能靠追加培养标签获得这个用途。
- **宝石争夺战**从 `event/chn_event/chn_jewelrybattle.evt` 的 `[entrance item]` 读取悬赏令模板和入场数量，从其配方反查碎片。现行配方为五片合一张。每日补票、[入场](../../../protocol/game/client-to-server/0x04F2.md)、碎片掉落与合成共用身份。入场按配置数量从有效随身堆叠合并扣除，忽略过期、锁定、塔专用和账号共享物品。数量不足不扣，成功后同步全部变化槽位。日发一张和每次入场用量分开。`[max enterance count]` 沿用原生拼写。[结算](../../../protocol/game/client-to-server/0x04F3.md) 按 `[play score Reward List]` 和 `[accumulate Join Reward List]` 确定得分奖励和累计里程碑。

宾果的三种开箱入口和魔豆藤的两种培养入口都执行[物品使用计划](../../../Server/src/Dfo.Server.Application/Events/Features/ActivityItemUse.cs)，检查职业、等级、地点、日限和冷却。成功扣一件时一并提交需要服务端维护的计数和冷却。魔豆藤菜单另需在赛丽亚房间，背包培养在普通城镇仍查物品地点限制。

合成材料沿用普通配方的使用条件。培养、入场和领奖另查当季状态。失败回滚本次扣料、发奖与进度，失效或重放的请求不能二次结算。

## 浮潜兑换与使用

- 每期至多一张机会券，代表商品必须独立且存在。设备升级券依靠唯一无参数原生动作 `[snorkeling upgrade item]` 识别。对应 [动作 154 和 155](../../../protocol/game/client-to-server/0x0204.md)。
- 当前期货架必须同时上架机会券、升级券和该期代表商品。三者的 `[need material]` 数量按当前货架读取且必须为正，货币必须与 `event/chn_event/chn_snorkeling.evt` 奖励表中的珊瑚一致。[商店兑换](../../../protocol/game/client-to-server/0x0015.md) 扣珊瑚。**右键只扣一张券。** 机会券每天一次，异期拒绝。设备升至四级后拒绝。换期沿用同一活动季的升级购买计数和机会券日限购。
- [潜水](../../../protocol/game/client-to-server/0x04DF.md) 读取 `[reward list]` 的两组珊瑚与四种鱼，以及 `[mask probability]`、`[mask probability equip avatar]` 的分级权重。当前玩法使用装扮组。零级出珊瑚，其余各级每组权重合计必须为 1000。缺表、数据冲突或错期不开放。两组共八种鱼盒都须含当期珊瑚，每组的第四种还须含当期机会券。开盒奖励和直接奖励可分别配量。换期工具只更新直接奖池。额外奖品不能是在发放时自动展开的 `[cera package]` 或 `[cera booster]`，以免嵌套奖励绕过期次校验。累计第十次的额外奖励沿用本服政策。
- [期次包生成器](../../../Tool/PvfSnorkelingPatch/Program.cs) 从代表商品取得当期珊瑚，按原生表定位鱼类与稀有鱼中的机会券。生成后会重新加载核对期次、货币和票据绑定。

## 钓鱼和在线制饵

**ContentStatic / CurrentImplementation**。钓鱼只读原生 `event/chn_event/chn_fishing2nd.evt`、四张奖池脚本和钓鱼精灵商店。更换物品无需增加服务端标签。以下为 0.4.4 的原包示例。

| 原生数据 | 如何设定 |
|---|---|
| `[bait]` | 依次写四组“鱼饵、奖池”，例如首组 `490003446 490003475`。四个鱼饵均为无主动效果的 `[material] 0`，奖池均为 `[booster] 0`。各组按显式引用匹配，编号可以不连续。前三档的饵还须在商人 20204 的商店 101215 上架。 |
| `[process time seconds]`、`[reward item]` | 三段时长为 `900 900 1800` 秒，累计到 15、30、60 分钟。在线奖励按表中“饵、数量”配对，原包为初、中、高级饵各 15、10、5。三档可变更顺序和数量，必须各用一个普通饵。每日首登仍按前三档各给一份，私藏饵不列入首登和在线奖励。 |
| `[special fish]` | 从鲸鲨 `490003454` 沿商店 `[need material]` 逐级倒查。原包用青花鱼 5 条换黑鲷 1 条，黑鲷 15 条换鲨鱼 1 条，鲨鱼 30 条换鲸鲨 1 条。三个兑换商品均须在本店上架且各自只有一个正数材料成本，第四种基础鱼没有前置材料。其他用鱼购买的商品不会被当作鱼获。 |
| `[boost null item]`、`[music box]` | 前者标记未命中，占位物不入包。后者必须为 `10002928`，音乐盒增益仍未启用。 |

原包钓鱼精灵商店另售鱼饵礼盒 `490003450`。顶层 `[need material]` 指定购买时扣 100 个易拉罐。`[booster info]` 指定开启时随机给 10 个高级饵或 10 个私藏饵，开盒不重复扣罐。

各档第一组都要指向同一个易拉罐和音乐盒。结算保留固定给一个罐的规则。第二组按原始权重抽鱼，四种鱼必须与兑换链匹配。高级和私藏饵多一组独立抽取，同一塑料袋与未命中占位物二选一。活动配置缺失、重复、引用重号、奖池不齐或兑换链断开时停止开放。商店材料只在兑换时扣除。手动和自动钓鱼均核对实际背包槽及有效期，每竿只扣该槽一份合法饵。首登、[在线领取](../../../protocol/game/client-to-server/0x04B0.md)、重放保护与计时沿用[原生流程](../../../Document/tasks/a21-activity-95/native-ui.md)。

**ClientStatic / Confirmed**。离线复核 A21 b1，SHA-256 `E5A34BBFCF5F7DA99A71CBE6C4A7D10DD8ED700C68059F2C7DDAFA3F141C0EE8`。以下均为 RVA。

- [池塘 0x01B2](../../../protocol/game/client-to-server/0x01B2.md) 在 `0x00B31121` 和 `0x00B3121D` 比较四档边界。`0x00B311EB` 读取选中模板，`0x00B31292` 用它找背包槽，`0x00B312BE` 写入槽号，后续另写手动或自动位。应答的 `0x00B32D11` 直接比较模板 `0x0098A1F0`，即音乐盒 `10002928`。
- [制饵视图 0x048A](../../../protocol/game/server-to-client/NOTI-0x048A.md) 的 `0x002CBD2A` 跳过负阶段，`0x002CBD32` 将过大索引限制为 2。`0x002CBD9F` 与 `0x002CBDC8` 按阶段取一对数据。`0x002CBE17` 和 `0x002CA906` 分别将阶段时长和已过秒数乘 1000，服务端拒绝超出有符号 32 位毫秒的单段时长。
- 本次在 b1 文件内未发现 `490003446–490003478` 的直接小端整数引用。上述窗口证据和 [PVF 换号回归](../../../Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfActivityStackableTests.Fishing.cs) 支持服务端按表绑定。原包的 [TCP 测试](../../../Server/tests/Dfo.Server.Networking.Tests/Characterization/FishingNativeWireTests.cs) 覆盖资格、冷却、满包回滚、重放、拒绝将鱼当饵以及五条青花鱼兑换一条黑鲷。自定义鱼饵和兑换链的实机显示仍待验证。

## 开箱、投镖和传送

| 入口 | 服务端校验 |
|---|---|
| 宾果 [棋盘按钮](../../../protocol/game/client-to-server/0x034F.md)、[背包使用](../../../protocol/game/client-to-server/0x002C.md) 与动作 55 | 五个上限必须恰好是 10、20、30、40、50，每档唯一。掉落、[快照](../../../protocol/game/server-to-client/NOTI-0x01C5.md)、扣箱与 [标记](../../../protocol/game/server-to-client/NOTI-0x01C6.md) 共用该顺序。0.4.4 还有三个同动作且上限为 50 的历史箱，不能据上限推定归属。 |
| 幸运气球背包使用、动作 149 和 [投镖](../../../protocol/game/client-to-server/0x04D9.md) | 只接受唯一礼盒及四个无使用动作的 `[material] 0` 材料。掉落与开箱使用同一礼盒，抽镖、[日历参数](../../../protocol/game/server-to-client/NOTI-0x006C.md)、[背包余额](../../../protocol/game/server-to-client/NOTI-0x049D.md) 与投镖按声明中的颜色顺序关联，模板号可以不连续。 |
| [幻影铁砧瞬移](../../../protocol/game/client-to-server/0x00ED.md) | 读取 `[npc teleport potion]` 的 NPC 参数及 `[int data]` 城镇。普通传送流程校验真实槽位和可用场景，活动再确认目标 NPC、城镇与有效点位。 |

## 活动副本门票

**CurrentImplementation / Confirmed**。下列模式用 [DungeonTicketRuleService](../../../Server/src/Dfo.Server.Application/World/DungeonTicketRuleService.cs) 读取对应 `.dgn` 的准入信息。即使领主之塔没有普通迷宫，也按相同的方式读取。无需在 `.stk` 追加标签。

| 模式 | DGN | 0.4.4 的 `[required item]`（物品号、每人数量、是否扣除） | 票据来源 |
|---|---|---|---|
| 南部溪谷 | 100 | `2680738 1 1` | 日补给补齐至 2 |
| 牛头怪乐园 | 3700 | `690001556 1 1` | 日补给每日增加 1 |
| 领主之塔 | 3505 | `2749110 1 1` | 日补给补齐至 3，每日领主之塔活动另有里程碑领取 |
| 众神之墓（普通） | 4112 | `10005947 1 1` | 入口开放且符合资格时每日增加 3 |
| 众神之墓（公会） | 4113 | `10005948 1 1` | 与普通票同时发放，两张票须不同 |
| 万圣节特快列车 | 4131 | `490003246 10 1` | 入场校验已有物品，不注册每日补票 |

- **ContentStatic / Confirmed**。表中为 0.4.4 样本。改号要同步 `stackable/stackable.lst`、对应副本和所有发票引用。前三项默认补给量来自 `etc/chn_server_limititemusageinfo.etc` 的 `[refill item]`，GM 覆盖规则仍生效。公会票在该表中的数量为 0，该行本身不发票。众神之墓沿用[独立活动规则](../../../Server/src/Dfo.Server.Application/World/KronosDungeonRuleService.cs)。入场扣量、每日发放量、活动达标奖励分别配置或结算。
- 这些模式只接受一种由角色携带、有效且确定扣除的票。空表、非正数量、多项费用、额外事件费用、无效物品、共享材料或普通票与公会票重号均会拒绝相关入场。门票必须按实际投放规则落到普通随身栏，所有入场费用禁用共享扣除。[无色小晶块 3037](../../../Server/tests/Dfo.Server.Application.Tests/Inventory/DungeonTicketArchiveTests.cs) 的原生材料栏会投影到账户共享格，塔专用材料 `6515` 会投影到塔快捷栏，二者都不能用作门票。不同模式的日程、等级、组队、重试和疲劳规则保留。首次入场和在线补发使用同一个按角色、游戏日和物品号记录的计数器，详见[每日补给](../../architecture/runtime-and-clock.md#每日补给dailyrefill)。
- [补票注册测试](../../../Server/tests/Dfo.Server.Application.Tests/Inventory/OnlineTicketRefillRegistrationTests.cs)覆盖替换物品、调整用量、重号、畸形参数和取消后重试。[南部溪谷](../../../Server/tests/Dfo.Server.Application.Tests/World/SouthernDaleTests.cs)覆盖组队统一扣票与失败回滚。更换门票后的 A21 交互仍为 **Unknown**。

## 保留的物品编号

- **ClientStatic** 的 [幻影锤查槽](../../../protocol/game/client-to-server/0x0050.md#幻影强化铁砧453) 固定读取 `490000660`。更换瞬移药剂时保留这个锤子编号，失败返锤也须与其一致。
- **CurrentImplementation** 的魔豆藤[金蛋奖励](../../../Server/src/Dfo.Server.Application/Events/Features/Beanstalk/BeanstalkRuleService.cs) `490001023` 和浮潜[第十次奖励](../../../Server/src/Dfo.Server.Data/Events/Features/Snorkeling/SnorkelingModels.cs) `490002424` 仍由本服指定。幸运气球的[默认奖励硬币](../../../Server/src/Dfo.Server.Application/Events/Features/LuckyBalloon/LuckyBalloonEvent.cs) `490002056` 可通过活动配置的 `RewardItemId` 覆盖。这三处决定发放物品，均不参与识别右键使用的来源。尚无证据表明客户端强制这些奖励编号。

## 验证边界

**ContentStatic** 由 [原包回归](../../../Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfActivityArchiveTests.cs) 核对。改号、改量、错配、重复与历史箱隔离见 [配方和浮潜](../../../Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfActivityStackableTests.cs)、[活动开箱](../../../Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfActivityStackableTests.Boxes.cs)。[活动物品使用](../../../Server/tests/Dfo.Server.Host.Tests/Game/ManagedEventBaseline/ActivityItemUseTests.cs)、[浮潜宿主](../../../Server/tests/Dfo.Server.Host.Tests/Game/SnorkelingTests.cs) 和 [气球协议](../../../Server/tests/Dfo.Server.Networking.Tests/Characterization/LuckyBalloonNpcWireTests.cs) 检查兑换、重放及库存。

**ClientStatic** 的宾果按钮取值见 [0x034F](../../../protocol/game/client-to-server/0x034F.md)。[A21 未知标签研究](../../../Document/a21-pvf-unknown-flags.md) 给出适用边界。**Unknown** 的部分包括换号后各客户端窗口的完整显示与交互，以及其他读取器对追加标签的处理。部署自定义内容前需用目标客户端和同版 PVF 核对。
