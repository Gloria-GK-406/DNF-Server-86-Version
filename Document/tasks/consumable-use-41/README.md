# 消耗品使用规则核销与 A21 验收（#41）

## 口径

基线 `ff3b2c6`，2026-12-26 只读扫描 ClientStore dev 的 43,041 个 stackable 声明，Script.pvf SHA-256 为 `CEDE9FB09D57CD616235A96233E86DF3B7653A469F109CDE513535C3F28FE61A`。release 的 `E1F3A25C…` 是另一份内容。下列数量为匹配声明数，不能据此认定活动仍开放、物品可获取或所有变体均已验收。

逐行依据 [#41 及 12 月 20 日反馈](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/41)、[原表 #373](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/373)、[旧 PR #696](https://github.com/Gloria-GK-406/DNF-JP-86-Server/pull/696)（已合并 `154c236454`）、[历史筛选表](../consumable-rejected-use/evidence/classified.csv) 和 [实测交接](../consumable-rejected-use/handoff.md)。原单所指工作区 `Document/tasks/consumable-use-audit-20261117` 在本机未找到，使用归档正文所载全表及现行 PVF 重核。

**证据分级**。下列“已接”指 CurrentImplementation，“历史实测”限协议页记录的 ClientVerified 样本，自动回归不增加该范围。“待证”均为 Unknown，不代表客户端不支持。70Reference 取自工作区 `Document/礼包开启全量修复-20261114/refs/70-server.md` 的 IsSpecialItem 和 DisPatcher_Lottery。上游对照 `ServerS4A21` 的 InventoryCargoRuntimeService、InventoryHandler.Package、LotteryItemDefinitionProvider、StackableItemFile.ParseLegacyRewards 及 ExperienceItemUseService。上游有普通使用扩容分支，升级券固定加 1。A21 入口以原生记录为准，升级数值以现行内容为准。

## 按原表核销

| 类别与代表模板 | 状态、扣费与限制 | 证据及剩余项 |
|---|---|---|
| 钻石 490700150、10008512，追忆 2683630 | [0063](../../../protocol/game/client-to-server/0x0063.md) 类别 5 已接。确认才提交，扣合成器和两件装扮。10008512 单产物历史实测。2683630 无动作，仅凭名称不能套类别 5 | 追忆待取原生入口与职业配方。另有 [0447 特殊合成](../../../protocol/game/client-to-server/0x0447.md)，不互相代用 |
| 普通 21、黄金 899 | 类别 0、1 已接。10015553 ×7/8 是购买价，合成不再扣它 | 取消不提交、确认才扣件有 ClientStatic 依据。稀有额外赠送及特殊变体实测归 #86 |
| 幸运 10007406、10007407、10007408 | [0050](../../../protocol/game/client-to-server/0x0050.md) method 5、辅助 FFFF；锻造 [01B7](../../../protocol/game/client-to-server/0x01B7.md) 尾 2。已接，有限历史实测 | method 0 不能验证幸运券。+15 强化与 +7 锻造缺行拒绝，原服上限仍待证 |
| 便携强化 67、增幅 34、新强化 2、新增幅 1、炉 45 | 旧器具按三操作数、新器具按四操作数，10007838/9 有实帧。10003912 锻造尾 0。符合限制时用器具替代常规费用 | 旧器具 10002488、10151892、活动 490002393 需分别核费用与适用级别。无限器 10090185 等 4 件无已证规则，4 张无限配方随 [#175](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/175) 核对 |
| 锻造券 79、随机锻造 4 | 固定 10008378 尾 0，祝福 2683049 尾 1。读取 fixed -1、适用名单或已识别的随机表 | 490000699 的活动窗口、名单及原服限制待证。见[历史帧](../../../protocol/patterns/data/traces/a21-upgrade-consumables-373-20261201.log) |
| 普通强化、增幅及原表 39 张带 need material 的券 | 商店材料不参与右键判定。7275 背包和穿戴 +3→+12、10008100 +3→+11 有历史实测，均扣一张 | [固定券回执](../../../protocol/game/server-to-client/CMD-0x0050.md)。原 #347 故障条件未复现，7814、10008107 仍应分别记录目标封装、红字与耐久 |
| 新保护券 10007840、10007841 | 类型匹配、适用失败才扣保护，成功保留。超级优先，强化保留 +10、增幅保留 +7 | [历史验收](../a21-upgrade-consumable-373/TaskContract.md)。强化失败退 +10 仍需样本 |
| 金库 31、背包 10、账号金库 4、装扮栏 1 | [0198](../../../protocol/game/client-to-server/0x0198.md) 先认固定目标，50 只到 24。逐档券按无参动作，个人 30、[背包](../../../protocol/game/client-to-server/0x01AF.md) 10、[账号](../../../protocol/game/client-to-server/0x0204.md#账号金库升级工具动作-145) 4 进入各自规则 | 2660417 路径 safe_next_upgradekit_2 与无参动作吻合，实例过期仍拒绝。490001778 描述目标 16、上限 152 与现轨冲突，保留拒绝。10094262 有参数 1，缺装扮栏使用帧，不复用商城 |
| 升级券 #319、etc + booster info 8 件 | [01A2](../../../protocol/game/client-to-server/0x01A2.md) 成功静默回执，关窗待验。7 件是升级券，10002225、2683638、10012995 依权重抽级数，10004106、10151466、10099881 仅 +10 有正权重。10156788 多参数 85 未知，拒绝 | [等级规则](../../../knowledge/domains/character/experience-and-leveling.md)。2683638 权重和 90000 按现有抽取策略归一。另 1 件 490003669 有开放时间，缺开包入口，不当升级券或普通箱 |
| 烟火及玫瑰 8、random reward item 28 | [CMD 00FB](../../../protocol/game/client-to-server/0x00FB.md) 带动画且无动作的 etc 与已接的随机图像类共用选择器 0。校验实槽后扣一件 | 2680401、2749113、2749713 的使用、选择器与旁观端显示待验。随机图像声明不推导额外发奖 |
| legacy 80、stackable legacy 5 | [001B](../../../protocol/game/client-to-server/0x001B.md) 两列默认一件、三列取声明数量。7000 的 6014 权重 95050/100000，7106 首行 7102×30。普通模式一次扣一罐，不支持结果或空间不足不扣、不重抽 | [罐子规则](../../../knowledge/domains/drops/jars-and-cards.md)。85 种缓存有有效权重不代表所有奖品可投递。614 含虚拟奖励、7107 含自身，需逐项验证 |
| multi 13、bonus cera 2、random ss / goblin 各 1 | 896、2660419、202、2681522 待证专用抽取、奖励及点券分支 | 70 的 MultiBoxLottery 与单罐分离，未接成普通 001B |
| random disguise 1、avatar gift 11、gold kaleido 18（含动作 6） | 10002384 [002C](../../../protocol/game/client-to-server/0x002C.md) 变装；10004666 等在 [0040](../../../protocol/game/client-to-server/0x0040.md) 兑换；490001723 [0051](../../../protocol/game/client-to-server/0x0051.md) 武器箱有历史实测 | 变装外观、兑换券发放及变体核实见 #86。490000114 等须验证限定部位，不能按开盒核销 |
| quiz item 3、increase chance lottery 5 | 2749721 问答入口待证。10004887 等有普通罐表，但累积、重置及付费条件未闭合 | 缓存中存在权重不等于概率递增已实现，需连续开启前后的计数和原生重置帧 |

[#86](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/86) 继续负责全量拒用清单、宠物和特殊装扮变体等补验。两张旧金库券以上表为准。#32 的上限魔方、#175 的生产和 [#111](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/111) 的地面丢弃不在此修改。

## 自动回归范围

在独立工作树内设置 `PVF_ARCHIVE_PATH` 指向上述 dev 文件，`TEMP`、`TMP`、`NUGET_SCRATCH`、TRX 输出均使用工作树自己的临时目录。测试夹具建临时 SQLite，走生产解码、执行器、领域事务和编码器，无需启动客户端或共享 Host。

| 测试入口 | 断言范围 |
|---|---|
| `WarehouseStorageTests`、`WarehouseProtocolCommandFlowTests` | 真实内容映射、50 的初档和重复、逐档及上限、错误入口、扣券与容量写库、账号余额及回滚 |
| `PvfLotteryDefinitionCacheTests`、`LotteryOpeningTests` | 旧罐扫描、7000 抽签边界 4950、7106 数量 30、普通连续两开与同序号重放、无双倍资格和满装备栏拒绝 |
| `PvfStackableActionDefinitionSourceTests`、`LevelUpTicketTests` | 真实等级池、非法操作数、不完整请求、静默成功回执、重放、升级写入失败回滚 |
| `AvatarCompoundTests`、`CreatureAndEffectProtocolCommandFlowTests.Shared_effect_requires` | 丢弃合成计划与确认提交、错类别不扣、烟火/玫瑰错误模板、成功扣量和重放。不模拟客户端关窗 |

## A21 手工验收顺序

使用获准的独立测试服、同 SHA 的 trace 客户端与测试账号。备齐下列物品并留出空格。每组记角色、等级、时间、模板、槽、UID、数量、金币、点券及目标状态。每个出现确认窗的样本先取消，记录是否发包，核对库存、目标、余额均不变。重新打开后确认，记录 C2S 类型、序号、body、CMD 和后续 NOTI、提示、关窗与下一次操作。每组重选角色再读数量与状态。没有入口时记录点击、灰态与是否发包，不将未发包计为服务器拒绝。

1. **50 与逐档扩容**。个人金库 8 格，准备 50×2。确认后应到 24 格、余 1，再用不扣。首要核对原生类型是否为 0198，若为 002C 保留完整请求。10151978 再到 40，2660417 再到 56。用 10151976 检查背包 32→40，满 56 格重试不扣。账号金库未建用 10156213 应不扣，已开 16 时到 24，不动存款、金币和材料。另拍 490001778、10094262 的提示与入口。
2. **旧罐**。不买双倍契约，先塞满装备栏，7000 开启失败时数量、奖励、邮件不变。腾位后分别开两次，逐次扣一，核对每次产物在各自表内，不强求抽到 6014。7106 检查堆叠数量，10089090 在无 3229、3156 时检查兑换材料不扣。再检查连续开启和重登。双倍按钮只在满足契约及名单时另测。
3. **升级与特效**。59、60 级分别用 10006124，升级后确认窗消失且不弹旧迁移窗，可再次操作。17 级用 10002225 应到 18–20，检查旧主线边界。3 级用 10004106 应到 13，再用超限拒绝。满级不扣。两人同区域依次用 2680401、2749113、2749713，比较两端特效、冷却、数量与提示。
4. **装扮**。鬼剑士备两件 101540751，分别用 10008512、490700150 选择 41910，取消后保留三件，确认后扣两件装扮和一个合成器，记录额外产物。21、899 在没有 10015553 时各复测一次。2683630 只取窗口、配方和请求。
5. **强化与锻造**。用可强化、满耐久、非封装目标复测 7275、7814，红字目标复测 10008100、10008107。+14 与 +15 目标各试 10007406/7，核 method 5。带普通和超级保护各一张，10007838/9 分别检查成功保留保护、适用失败扣超级券。按上表各选一件旧便携器、炉及固定、随机、幸运锻造券，记录材料槽、辅助槽、尾标志、装备 UID 和重登值。区分有效尝试失败与准入拒绝，后者不能扣件。
6. **其余分支采样**。按表分别试 896、2660419、202、2681522、490003669、2749721 和 10004887，保留选择、问答、进度或重置窗口及对应请求，不批准付费。10002384 检查外观与恢复，10004666 核商城跳转和兑换，490001723 先选戒指拒绝再选武器成功。
