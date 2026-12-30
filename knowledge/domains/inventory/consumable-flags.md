---
id: domain.inventory.consumable-flags
title: 消耗品与功能券 PVF 手册
layer: domain
domain: inventory
status: active
protocols:
  - 0x001E
  - 0x002C
  - 0x0064
  - 0x0204
  - 0x0357
code_roots:
  - Server/src/Dfo.Server.Infrastructure/Content/PvfStackableExtensions.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfItemUseRuleDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfStackableActionDefinitionSource.cs
  - Server/src/Dfo.Server.Application/Inventory
  - Server/src/Dfo.Server.Application/Quests
evidence:
  - Server/src/Dfo.Server.Infrastructure/Content/StockStackableExtensions.json
  - Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfStackableExtensionsTests.cs
  - Server/tests/Dfo.Server.Application.Tests/Inventory/StackableActionOpeningTests.cs
  - Document/a21-pvf-unknown-flags.md
updated: 2026-12-30
---

# 消耗品与功能券 PVF 手册

**先用原生字段。需要扩展时，在 `.stk` 所有原生区块闭合后，于文件末尾顶层写一条。** 同一脚本重复写或混写下表的标签、参数错误、动作与扩展不匹配时，相关声明不可用。参数均为 Int32，开关允许裸标签或 `1` 表示启用，`0` 表示关闭。不要把开关值写成字符串。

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

## 顶层服务端扩展

| 标签 | 参数和缺省值 | 适用条件与执行 |
|---|---|---|
| `[server persist experience]` | 开关，默认关 | 消耗型 `[waste]`，冷却组 99，正经验倍率和正持续时间。ItemUseEffectRuleService 记录到期时间，PotionBuffDomainService 恢复剩余时间。关时仍按原生倍率处理本次会话。 |
| `[server prevent weakness]` | 开关，默认关 | 无经验加成的 `[waste]`，按原生正持续时间授予虚弱保护。 |
| `[server client effect]` | 开关，默认关 | 客户端自行完成的消耗型 `[waste]` 效果。只允许普通扣件路径已支持的字段组合，例如硬币、蔷薇和巨龙药剂。服务端不模拟本地效果。 |
| `[server skill points]` | 依次 SP、TP，两项各 0–65535，不能全零。默认不授予 | `[etc]` 无其他动作。SkillPointBookDomainService 同事务扣书并增加角色点数。 |
| `[server reinforcement bonus]` | 依次为成功率增量 1–100000（十万分之一）、水晶标记 0 或 1。默认无 | 仅 `[expert town potion]`，要求正持续时间和四整数 `[effect maintenance]`。原生强化、增幅类型仍读各自原生参数。 |
| `[server quest clear grade]` | 1 史诗，2 外传。无声明时无法判定品级 | 仅无参 `[quest clear]`，QuestClearCouponRuleService 继续检查等级、期限和角色限制。 |
| `[server listed quest policy]` | 0 普通（默认），1 深渊挑战，2 跳过前置 | 仅 `[any quest clear]`。1 要求成就任务且有深渊挑战奖励。2 排除特殊奖励任务。两种特殊策略沿用旧券允许无新目标结算的行为。普通策略无新目标时保留券。 |
| `[server exclude special dungeons]` | 开关，默认关 | 仅 `[achievement quest clear]`，开启后称号任务额外排除 10001–10010。 |
| `[server pet rename]` | 开关，默认关 | 宠物消耗栏的 `[creature]` 改名卡，走 [0x0064](../../../protocol/game/client-to-server/0x0064.md)，仍校验当前佩戴宠物 UID、卡片期限及名字。 |

例如给新技能书分配 12 SP 和 3 TP，原生字段之后只追加以下内容。

```text
[server skill points]
12 3
```

## 内容迁移和验证

- **兼容旧包**。0.4.4 旧脚本缺少扩展。[旧脚本声明表](../../../Server/src/Dfo.Server.Infrastructure/Content/StockStackableExtensions.json) 随服务端编译，按完整脚本路径给出历史缺省声明，走同一个解码器。显式声明整条优先，错误不回退。原路径删掉显式字段会恢复旧值。新路径不继承旧值，迁移时把所需字段写入脚本。不要为新物品扩充旧表。移除旧表条目前先核实仍支持的内容包。
- **服务端回读**。以 0.4.4（SHA-256 前缀 `9eef78e1`）为基底，隔离重打包 10 个脚本，验证经验开关、虚弱保护、客户端效果、点数和非法点数、强化加成、三种任务扩展及原生公会商品识别。宠物改名另由旧包和换号测试覆盖。测试见 `PvfStackableExtensionsTests`、`PvfStackableActionDefinitionSourceTests`、`RealConsumableIntegrationTests`。
- **A21 待验证**。以上为 CurrentImplementation。新增字段的实机加载、显示、动作和结算仍须对照未改包。[未知标签的离线证据和编辑规则](../../architecture/pvf-extension-flags.md)只支持优先放在末尾的建议。
