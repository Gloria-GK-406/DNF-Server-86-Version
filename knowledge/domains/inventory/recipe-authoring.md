---
id: domain.inventory.recipe-authoring
title: 设计图编写指南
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
# 设计图编写指南

适用于 JP86 服务端 #175。下面的脚本展示解包后的字段及其值。将图登记在 `stackable/stackable.lst`，材料和成品也要分别在唯一的 stackable 或 equipment 索引中有对应脚本。图名、文件夹、文案和获取渠道都不决定制作结果。新字段均为**本服扩展**，进入正式内容前必须另验 A21 识别、选择和发送请求的能力。

## 从一张图开始

```text
[name] `试作图`
[stackable type] `[recipe]` 1
[usable job] `[all]`
[/usable job]
[minimum level] 1
[input item] 3153 6 3154 2
[/input item]
[output item] 1183 3
[/output item]
[success rate] 7500
[fail output] 3153 2
[/fail output]
[broadcast type] 1
```

每次尝试消耗一张图和两种材料。按万分位抽一次，成功得到 3 份 1183 并触发广播，失败只返 2 份 3153，净耗 4 份 3153、2 份 3154。概率失败也是一次有效尝试。缺料、等级不足或配置错误应拒绝，保持原资产。删除成功率和失败产出两段可改成必成。省略广播或设 0 即静默。

- 普通图用 `[recipe] 1`，简单堆叠制作也可用 0。新图若用 2 必须另写 `[recipe mode]` 加字符串 `direct`，5 必须写 `[recipe mode]` 加字符串 `transform` 且是装备转换。这两个模式是本服显式授权。原档没有声明时不猜含义，0、1 不得附加 mode。
- 输入和输出均为正整数 ID、数量交替排列，输入 1–64 对，同段 ID 不重复。成功仅允许一种产物，可多份，装备数量为 1。不能消耗自己或把成品写入成本。堆叠成本不要填金币占位 0。
- 可把上述输入、输出两段整体换成 `[int data] 2 3153 6 3154 2 1 1183 3 0`。顺序为材料种数、各对材料、产物种数 1、产物对、尾数 0。可省略 `[/int data]`，如填写必须紧随本段。禁止两套写法混用。职业表特殊标记另走目录。
- `[success rate]` 为 0–10000。本服扩展 `[recipe success ppm]` 为 0–1000000。两者互斥。随机整数范围 0–999999，小于换算后的百万分阈值才成功。失败段可省略，需要概率声明，最多 64 对，可返堆叠材料。概率图、专精装备图及转换每次只尝试一次。类型 0 的显式确定性装备图保留批量请求，整数编码装备图仍限单次。
- `[minimum level]` 限角色等级。`[recipe disjointer level]` 是本服分解师等级限制 1–11。职业学习、批量生产需另外配置副职业目录。不要用职业字段假造普通持图条件。

## 制作装备与改造装备

输入只有堆叠材料，成品为装备时可写 `[minimum itemmaking level] `weapon` 5`。分类从 weapon、cloth、leather、larmor、harmor、plate、amulet、wrist、ring、support、magic stone 中选一，难度 1–8。前九类最低专精为难度减一且至少 1 级。例中武器专精 4 级可做，1 级收到最低和当前等级公告。高出 1、2、3、4 级以上分别省 5%、10%、15%、20%，按指定材料逐项向下取整，品质下限分别为 30、50、65、80。仍按原价备料，成功按净额扣，概率失败按全额扣再发返还。转换、辅助装备和魔法石不套用普通越级门槛与奖励。

```text
[stackable type] `[recipe]` 5
[recipe mode] `transform`
[input item] 90001 1 3153 10 90002 1
[/input item]
[recipe primary item] 90002
[output item] 90003 1
[/output item]
[maintain ability] `normal`
[recipe remove enchant] 1
[recipe remove forging] 0
[recipe success ppm] 300000
[fail output] 90002 1 3153 3
[/fail output]
```

90001–90003 是占位装备，换成同类型的有效模板。90002 为主件，90001 为额外消耗。每种只放一件可用实例。多种装备须以本服 `[recipe primary item]` 指定主件。失败保留主件原实例，额外装备仍扣除，不能再生成主件。普通继承可用本服 remove 开关分别清附魔、锻造，1 清除，0 保留。调整表未明确锻造处置时带锻造装备会被拒绝。

要重新抽强化或增幅，用本服 `[recipe adjustment table] 1` 或 2 替换 maintain 段，二表标记需一致。命名强化表用 `[custom upgrade type]` 加字符串 `my_table` 单独指定，在 `etc/serverparameter.etc` 配同名表。首行写空段 `[recipe custom upgrade table]`，下一段写 `[table type]` 加字符串 `my_table`，权重全部放在该段内，末尾写 `[/recipe custom upgrade table]`。32 行，每行按顺序写行号 0–31 和目标 0–31 的 32 个非负整数权重，各行合计一百万。没有增幅分布就不能放增幅件。继承、编号表和命名表互斥。

## 用独立样例自测

测试输入为 JSON 数组。每个对象写一个全新图 ID、任意英文文件名、字段数组、一次抽值和预期。每行第一个字符串是标签，其余值依次是字符串或整数，闭合标签独占一行。示例使用测试角色 86 级，每种输入恰好备齐，图一张。可用堆叠材料和产物为 3153、3154、3155、3174、1183。图 ID 用 97000000–97999999，每个用例唯一。`stock` 写初始库存，`after` 写结算后全部非零库存，均不含图，`rejected` 为真表示拒绝且图仍在。失败返还也要写入 after。无概率可填 roll 0。字段顺序可换，闭合标签紧随对应段，禁止重复字段、未知机制或冲突概率。

```json
[{"id":97000000,"file":"example.stk","fields":[["[stackable type]","[recipe]",1],["[input item]",3153,3],["[/input item]"],["[output item]",1183,2],["[/output item]"]],"stock":[[3153,3]],"roll":0,"after":[[1183,2]],"rejected":false}]
```

通过 `Tool/RecipeAudit --inspect 图ID 角色等级 专精点数` 核对资格和成本。缺失的输入、重复段、混用编码、缺失模板、无主件或表冲突应先修复，不得靠物品名称匹配。

下面是会被拒绝的例子。类型 0 不接受 direct，材料与图都保留。

```json
[{"id":97000001,"file":"invalid.stk","fields":[["[stackable type]","[recipe]",0],["[recipe mode]","direct"],["[int data]",1,3153,3,1,1183,2,0]],"stock":[[3153,3]],"roll":0,"after":[[3153,3]],"rejected":true}]
```

## 专用入口

- 罗杰加工须由 NPC 29 的 product item 角色列出菜单 20，配方登记到该菜单。使用类型 0、all、角色等级 1、空 need skill 和 craftmanship 或 weaving，输入为材料对和 0 金币数，成品为材料。不能把免持图服务做成普通右键图。
- 职业图先核对学习与生产目录，选卡制珠还要匹配卡片和宝珠表。详见[副职业生产](expert-jobs-and-crafting.md)。圣物转换书按书的条件匹配一组候选装备，选择实例后按来源、部位和等级取目标，详见[圣物校验](../../../Document/tasks/bug-043-175/Relic.md)。
- 无图纸合成在主动材料上写 `[action type]` 加字符串 `[compound item]` 和成品 ID。成品记录固定清单，至少一种材料反向指向该成品。示例如下，3153 是主动材料，3154 可以是被动材料。产物每次一份。自选或不足额选材不支持。

```text
[compound need material info]
[material count] 2
[materials] 3153 3 3154 1
[/materials]
[/compound need material info]
```

## 0.4.2 原生字段清单

按脚本计数，分开统计索引内外。统计覆盖所有声明设计图的脚本，不要求物品可获取。索引外脚本只供审计。下面只列原生字段，本服新增字段见前文。有关开关、诊断和实测范围见[开发指南](recipe-engine.md)。

|字段|索引内|索引外|职责|判定|说明|
|---|---:|---:|---|---|---|
|`[stackable type]`|9,268|148|入口|部分|0、1 按声明分流，2、5 原档含义待证，新图可显式指定本服模式。|
|`[string data]`|9,264|147|入口|校验|只接受 [craftmanship]、[weaving]、[machinary]、[enchant]、[chemistry] 中一个。罗杰另限前两者。|
|`[item category]`|915|5|入口|部分|覆盖副职业与第二表的部分形态。recipe output upgradable、event 不能据此推出结果或活动条件。另有 9 个空段。|
|`[sub type]`|385|6|入口|未独立解释|值 0、1、2。当前职业目录和选卡表主导分派。保留原值，勿与 recipe 后的整数合并。|
|`[action type]`|4|0|入口|预览|四张无限升级图按活动表和同键目标试算，未接入资产写入。|
|`[input item]`|4,818|128|输入输出|通用|材料对，单件或多种装备可指定主件。0 金币需要专门入口。|
|`[output item]`|4,818|128|输入输出|部分|4,775 个非空段均为单对，可多份。空段 43 个需区分选卡和旧附魔。没有本版多种固定产出的实证。|
|`[int data]`|4,820|24|输入输出|部分|单独编码 4,446 张，另 374 张显式表加标记 2 交职业等专用入口核实，普通图双写或非零尾拒绝。|
|`[need material]`|95|5|商店|外部|商店购买或兑换条件。不得复制到制作扣料。95 张中有 3 张没有对应闭合标签。|
|`[need skill]`|4,458|127|资格|部分|非空 412 张，均为两个数。135 张职业生产、5 张选卡有路径。技能值 140 的 30 张均无现行目录路径。空段不代表全职业学习。|
|`[expertjob only]`|5|0|资格|专用|当前五档附魔卷轴核对 enchanter 和级别。与职业目录一起判定。|
|`[bead item]`|184|5|选材|专用|现行五档选卡制珠读附加成本。旧图出现同字段不意味着沿用旧价格。2 个空段。|
|`[monster card id]`|124|5|选材|未独立解释|样本全部为 0。部分装备转换允许此字段。实际选卡从职业表关联，不能把 0 构造成卡片。|
|`[minimum level]`|4,235|132|资格|通用|角色等级。持图走使用判定，职业学习、NPC 服务另核。与制作专精分离。|
|`[usable job]`|9,268|148|资格|通用|角色职业限制。存在 all、knight、双剑士列表、priest 四种值形态。转换解析额外限制。|
|`[minimum itemmaking level]`|7,579|118|成长|部分|11 类、1 至 8 级，已有分类点数和等级判定。越级许可、保底与省料是本服策略。|
|`[maintain ability]`|52|5|装备|部分|normal 继承，可叠加概率及属性清除。infinite upgrade event 单独试算。|
|`[use 2nd upgrade table]`|149|0|装备|部分|空标记或 item category 字符串。须与具体策略一致，单有标记不能推出属性处理方式。|
|`[custom upgrade type]`|4|0|装备|部分|命名强化表，四张无限升级需另验活动关联。|
|`[success rate]`|31|0|概率|通用|0–10000，现有 31 张均为 1000。本服以万分位解释。|
|`[fail output]`|31|0|概率|通用|失败的堆叠产物或保留主件，不允许复制装备。|
|`[broadcast type]`|31|0|表现|通用|1 成功广播，0 关闭。堆叠品继承既有 +0 排版。|
|`[creation rate]`|760|57|外部权重|外部|760 张均为 1000。未见制作成功分支读取，不可当作 success rate。|
|`[impossible contents]`|236|0|资格|校验|enable 停用 202 张，gift 限赠送 34 张。普通入口拒绝未知值。|
|`[cool time]`|13|7|资格|部分|13 张均为 1000。通用读取存在，但无维护标志时普通制作无默认会话冷却。客户端是否自行限速待证。|
|`[explain]`|1,929|56|说明|展示|文案不参与判定。旧图属性策略按历史模板对兼容。|
|`[name]`|9,268|148|展示|外部|名称和本地化占位，不能依据名称决定配方。|
|`[name2]`|6|0|展示|外部|样本均为空，保留空段。|
|`[flavor text]`|464|5|展示|外部|背景说明，可作调查线索。|
|`[icon]`|9,268|148|展示|外部|客户端图标资源。|
|`[icon mark]`|1,886|112|展示|外部|图标角标。|
|`[field image]`|9,107|140|展示|外部|场景图像。|
|`[move wav]`|9,214|148|展示|外部|物品移动音效。|
|`[grade]`|9,251|148|物品|外部|图纸物品自身品级数据。不可直接当成成品等级。|
|`[rarity]`|9,268|148|物品|外部|图纸稀有度。新制装备强化分流读取成品模板的 rarity 和 equipment type。|
|`[attach type]`|9,268|148|物品|外部|图纸绑定与交易属性，成品封装另取成品及转换规则。|
|`[weight]`|8,828|137|物品|外部|物品重量，非抽奖权重。|
|`[value]`|216|0|物品|外部|物品价值字段，未证明是制作手续费。|
|`[price]`|9,128|136|商店|外部|价格，7 张存在重复段，原始审计保留两段。普通编译器会拒绝重复字段。|
|`[stack limit]`|37|2|物品|外部|堆叠上限。制作次数、图纸扣量和成品堆叠各自校验。|
|`[npc gift disallowance]`|3|0|物品|外部|赠礼限制，不能推成制作职业条件。|
|`[usable expired item]`|0|25|资格|待证|仅索引外空标记。普通持图入口目前先拒绝过期源。未证明应例外放行。|
|`[daily purchase limit]`|0|5|商店|外部|仅索引外，均为 account 1。属购买限制，不能据此推断每日制作次数。|
