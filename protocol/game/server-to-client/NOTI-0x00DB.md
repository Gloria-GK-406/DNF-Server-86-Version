# NOTI `0x00DB` `SHARED_EFFECT`

## 2026-10-17 A21 人工补证

ClientStatic / High：原生读取7B `u16 actorSceneId + u32 itemId + u8 effectSelector`。ACK不会渲染，服务端必须包括施放者自己。CurrentImplementation：事务00FB消费成功后同可见town area广播，拒绝不广播；两个婚礼礼炮selector暂0，原生随机图案分布Unknown，待双端实机。不是CMD00DB的同名含义。

见[共享消费](../client-to-server/0x00FB.md)、[实现与步骤](../../../Document/MarriageWeddingRepair-20261017.md)。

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
| Type | `0x00DB` | 同上 |
| 名称 | `USE_SHARED_EFFECT_ITEM` | upstream NotiPacketType |
| 身份说明 | notification (server push only) | 普查 |

## Body

**状态：布局部分可得** — 已读出部分字段，但存在下列因素使其不完整。

原因：handler 的调用图上有跟不下去的地方——间接调用（经函数指针或虚表）、超出跟进深度、或递归重访。取字段可能就发生在跟不到的那一侧，因此本表**可能不完整**。**这不等于「载荷是多态的」**——它只说明静态走到此为止。

```text
BodyLength = 未知（字段集合已知不完整）
已读出字段合计 = 7   ← 下界，不是总长
```

| Offset | Size | Enc | 可能含义 | 置信度 | 证据 |
|---:|---:|---|---|---|---|
| 0 | 2 | `u16` | unknown | — | 接收指令，取自 `[ebp - 0x10]` |
| 2 | 4 | `u32` | unknown | — | 接收指令，取自 `[ebp - 0x10]` |
| 6 | 1 | `u8` | unknown | — | 接收指令，取自 `[ebp - 1]` |

`可能含义` 为 `unknown` 表示**字段边界已确定但含义无证据**——这类未知靠实机改值做差分即可解决，与上面的「结构未知」不是一回事。

## 定位

| 项 | 值 |
|---|---|
| handler 入口 | `0x00D6D870` |
| handler 所在区 | text |
| 注册路径 | batch:batch |


支持客户端 SHA-256：`1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD`

<!-- rks:machine:end -->

<!-- 人工区：重新生成不会触碰本节及其之后的一切内容。 -->

<a id="rose2004"></a>
## 玫瑰专用播放分支（#41）

**ClientStatic / Confirmed**。[同一组 A21 镜像](../../../Document/tasks/consumable-use-41/README.md#bag41)。RVA `0x00D6D870` 读取角色、物品及选择器。找到角色且场景值为 1 或 3 时，`0x00D6D8DE` 查活动 2004。开启时调用 `0x00E6A780`，仅 2749112 / 2749113 命中，再于 `0x00D6D915` 调用 `0x00E6AD50`。活动缺失或模板不匹配会转入 `0x00D6D921` 的后续逻辑，不能据此认定所有通用播放均被禁止。正常右键另有[发包前检查](../client-to-server/0x00FB.md#真爱玫瑰的活动检查41)。

<a id="random41"></a>
## 第五批随机特效选择器（#41，2026-12-31）

**ClientStatic / Confirmed**。[三份镜像](../../../Document/tasks/consumable-use-41/README.md#bag41)的接收、容器访问和解析关键窗口一致。以下为 RVA。0x00D6D885、0x00D6D88E、0x00D6D89D 依次读角色、模板、选择器。找到角色且场景 1 或 3 后，先走上文活动分派。0x00D6D940 查模板，0x00D6D955 区分类型 0x2F。

- 0x00D6D95E–0x00D6DA69。选择器小于 +0xAAC 容器长度时遍历其 0x68 字节记录，0x00D6D9AE 只取首整数等于选择器的层，0x00D6DA3E 播放。此分支退出后不再播放另一表。
- 0x00D6DA6A–0x00D6DB1E。否则对 +0xA98 容器按选择器做无符号下标检查，越界退出。0x00D63320 按 0x4C 步长取行。对 +0x20、+0x40 的字符串长度分别判空，经 0x00D6DAD3、0x00D6DB13 调 0x0138EAE0。此分支没有使用行内权重或第三整数发奖。0x00D6DB1F 起的类型 4 另有处理，不把其表现分支套到 0x2F。

**ContentStatic / High**。0x025A2B77–0x025A2C7D 每行读取三整数、两字符串后放入 +0xA98，0x025A2DBF–0x025A2E7B 将分层记录放入 +0xAAC。形状分别匹配 [chn random image percent]、[shared effect ani]。Client-411 PVF CEDE9FB0 的 28 表 95 行首列均为从零连续的下标。两张带分层动画的单行玫瑰 10002497、10004383 另有第三个非空字符串，不能把它当下一行。其余表含空字符串占位。选择器应来自同一次抽取的行号。第三列正值全部指向 booster，但具体发奖策略不是客户端接收路径能证明的。未新增 WireCaptured 或 ClientVerified。

**CurrentImplementation**。第五批候选按同一行生成选择器和可选的使用者奖励。成功回执之后先同步库存，再向本人和可见同屏角色发相同的特效。按实际正权重总和抽取，首轮 2682766 和 2683281 的拒用已修订。2026-12-31 双端复测，3 次爆竹、6 次礼袋，两端各收到 9 条 00DB，用户确认正常。详见[验收说明](../../../Document/tasks/consumable-use-41/README.md)。
