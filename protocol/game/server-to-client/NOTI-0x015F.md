# NOTI `0x015F` `TOTAL_ITEM_MAKING_SKILL_POINT`

<!-- rks:machine:begin -->

> **本区由静态分析自动生成，重新运行会整体覆盖；请勿手工编辑。**
> 需要修正字段含义时改 `patterns/data/meanings/*.tsv`，需要修正布局请改提取器。
> 本区之外的一切内容属于人工区，重新生成不会触碰。

## 身份

| 项 | 值 | 来源 |
|---|---|---|
| Endpoint | Game | 帧协议基线 |
| Direction | Server → Client | 接收注册表普查 |
| Command 族 | `0x00`（NOTI） | 客户端两张注册表的分表证据 |
| Type | `0x015F` | 同上 |
| 名称 | `TOTAL_ITEM_MAKING_SKILL_POINT` | upstream NotiPacketType |
| 身份说明 | notification (server push only) | 普查 |

## Body

**状态：布局部分可得** — 已读出部分字段，但存在下列因素使其不完整。

原因：handler 的调用图上有跟不下去的地方——间接调用（经函数指针或虚表）、超出跟进深度、或递归重访。取字段可能就发生在跟不到的那一侧，因此本表**可能不完整**。**这不等于「载荷是多态的」**——它只说明静态走到此为止。

```text
BodyLength = 未知（字段集合已知不完整）
已读出字段合计 = 1 + n×3   ← 下界，不是总长
```

| Offset | Size | Enc | 可能含义 | 置信度 | 证据 |
|---:|---:|---|---|---|---|
| 0 | 1 | `u8` | unknown | — | 接收指令，取自 `[ebp - 1]` |
| **重复组 g1 ×n** |  |  | *以下字段按运行时计数重复；其后字段的偏移随重复次数变化* |  |  |
| &nbsp;&nbsp;↳&nbsp;0 | 1 | `u8` | unknown | — | 接收指令，取自 `[ebp - 2]` |
| &nbsp;&nbsp;↳&nbsp;1 | 2 | `u16` | unknown | — | 接收指令，取自 `[ebp - 8]` |

`可能含义` 为 `unknown` 表示**字段边界已确定但含义无证据**——这类未知靠实机改值做差分即可解决，与上面的「结构未知」不是一回事。

## 定位

| 项 | 值 |
|---|---|
| handler 入口 | `0x01F97740` |
| handler 所在区 | text |
| 注册路径 | forwarder |


支持客户端 SHA-256：`1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD`

<!-- rks:machine:end -->

## A21 制作点数全量同步

- **WireCaptured / Confirmed**　[A21 参照入场第 86 帧](../../patterns/data/traces/a21-reference-entry-bytes-20260825.md) 的 body 为 `00`，只覆盖空列表。
- **ClientStatic / High**　上方接收入口 `0x01F97740` 可见计数和每项两次读取。非空列表按 `u8 count + count × (u8 category, u16 points)` 解释，类别与具体装备种类的对应、非空实帧及界面效果待实机核对。
- **CurrentImplementation / Confirmed**　选角（含重登）和转职刷新由 `SkillPointSlotStateMessage` 编码角色的 `SkillPointSlots`。按类别 0～10 升序发送非零累计点数，每类至多一项。技能页刷新 `0x0013` 不发送本列表。同号的[公会拒绝申请 CMD](../client-to-server/0x015F.md) 独立处理。

<!-- rks:a12:begin -->

> **本区结论得出于 A12 客户端**（SHA-256 `F78F0AEA…`），**A21 上尚未复核**。
> 按迁移规则，本协议在 A21 上重做完成后整区删除；在那之前它是脚手架，不是 A21 的记录。
> 迁移状态见[协议清单](../../catalog.md#a12-内容的退场)。

## 实测字段表（运行时读取跟踪）

客户端**实际**读取这条协议的方式，由运行时读取跟踪测得（做法见 [game-receive](../../patterns/game-receive.md#四个原语是唯一出口)）。

**本节优先于机器区的 Body 表。** 机器区那张表由静态走图产出，在 S→C 上普遍止步于打包区，给出的是下界；载荷多形时它只描述其中一形，却读起来像描述了整条协议。本节是实测，但**只给边界，不给含义**——`含义` 一列留给人填，偏移已确证之后用实机改值做差分是最便宜的填法。

### 形状 body 1 字节

| Offset | Size | Enc | 读取者 RVA | 实测值 | 含义 |
|---:|---:|---|---|---|---|
| 0 | 1 | `u8` | `0x01923091` | 0 | — |

读取 1 次，消费到偏移 **1**。


## 证据与样本

<!-- 人工区：重新生成不会触碰本节及其之后的一切内容。 -->

观察记录见上方「实测字段表」，其证据是归档的运行时读取跟踪
[read-trace-20260817-entry-batch](../../patterns/data/traces/read-trace-20260817-entry-batch.log)。
尚无单帧 hex 样本；取得后按 `<type>-<日期>-<序号>.hex` 存入同级 `samples/`。

## 服务端实现映射

尚未实现。**注意**：本协议已在实机流量里出现（见上方实测字段表），"尚未实现"指的是
服务端侧没有对应 slice，不是"没观察到"。

## 待实机补全

- [ ] 字段真实含义（把上表中的 `unknown` 逐个换成有证据的结论）
- [ ] 用真实样本校验 `BodyLength` 规则是否闭合

## 逆向工作日志

<!-- 走过的死胡同也要写：它能避免下一个人重复同样的尝试。 -->

<!-- rks:a12:end -->

## A21 制作熟练度全量快照

**ClientStatic / Confirmed**。A21 b1 `0DC93D72…`，以下为 RVA。注册点 `0x01F97A92` 将 NOTI `0x015F` 指向 `0x01F97740`。同号 CMD 属于另一张表。

| Body 偏移 | 编码 | 含义 |
|---|---|---|
| 0 | u8 | 条数 n |
| 1 + 3i | u8 | 制作分类，0～10，对照[分类表和复核脚本](../../../Document/tasks/recipe-175-p0/README.md) |
| 2 + 3i | u16 LE | 该类累计点数 |

读取量 `1 + 3n`。角色对象存在时先清空其 `+0x5F28` 容器（`0x01F9775E → 0x01452030 → 0x00C4B5B0`），再循环读完每项。`0x01F9778A` 跳过编号 ≥ 11 的应用，合法项在 `0x01F977A1 → 0x01472CC0` 按键相加。重复编号会累加，空表也会清空。发端应在同一份快照中每类至多一项，零点可省。重连可重发完整快照，不能把旧快照后的[增量](NOTI-0x0160.md)再次叠到新快照上。

**WireCaptured / Confirmed**。[A21 参照选角第 86 帧](../../patterns/data/traces/a21-reference-entry-bytes-20260825.md) 仅见 `00`。构造例 `02 00 13 00 01 28 00` 表示武器 19 点、布甲 40 点，其余清零。非空项、重登和转职显示待实机验证。

**CurrentImplementation / Confirmed**。集成基线 `4c2d206` 的 `SkillPointSlotStateMessage` 通过 `EncodeSkillPointSlots` 写入条数和 `(SlotIndex, Value)`。选角和转职已有调用，编码器只检查宽度，分类范围和去重由上游保证。
