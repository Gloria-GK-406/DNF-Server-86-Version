# NOTI `0x00C5` `GUILD_MEMBER_MEMO`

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
| Type | `0x00C5` | 同上 |
| 名称 | `GUILD_MEMBER_MEMO` | upstream NotiPacketType |
| 身份说明 | notification (server push only) | 普查 |

## Body

**状态：结构未知** — 静态分析无法得出字段边界。

原因：handler 的调用图上有跟不下去的地方——间接调用（经函数指针或虚表）、超出跟进深度、或递归重访。取字段可能就发生在跟不到的那一侧，因此本表**可能不完整**。**这不等于「载荷是多态的」**——它只说明静态走到此为止。

本协议**没有可用的字段表**。上面的原因即其不可知的成因；
要取得布局，需要运行时手段（断点、真实样本）而非更多静态分析。

## 定位

| 项 | 值 |
|---|---|
| handler 入口 | `0x00D8F390` |
| handler 所在区 | text |
| 注册路径 | batch:batch |


支持客户端 SHA-256：`1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD`

<!-- rks:machine:end -->

<!-- 人工区：重新生成不会触碰本节及其之后的一切内容。 -->

## A21 静态复核（S2C NOTI 0x00C5）

**ClientStatic / Confirmed**。A21 原版 `DNF.exe` SHA-256 `1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD`，RVA 镜像 `ClientEvidence/dumps/dnf-dump-20260822-184128-028-16280/DNF-memory-rva.bin`（SHA-256 `9377C89C378751DD49D8B34DE71281B0885E3BEA6B2B00BA7859E30D9C2C0584`，基址 `0x00400000`），与 `ClientEvidence/binaries/DNF.unpacked-b1-full-e5a34bbf.exe`（SHA-256 `E5A34BBFCF5F7DA99A71CBE6C4A7D10DD8ED700C68059F2C7DDAFA3F141C0EE8`）`0x0118F390–0x0118F420` 逐字节一致。

| 偏移 | 类型 | 上限（宽字符） | 含义 |
|---:|---|---:|---|
| 0 | `dstr` | `0x40` | 目标角色名（`VA 0x0118F3AC` 经 `0x0274FCB0` 读入 `[ebp - 0x44]`） |
| ? | `dstr` | `0x40` | 新备注文本（`VA 0x0118F3BC` 经 `0x0274FCB0` 读入 `[ebp - 0x84]`） |

- `VA 0x0118F3CE` 调用 `0x019E2A40` 在当前已加载角色对象中按名查找目标；找到后经 `0x019EB120` 定位公会成员项，并在 `VA 0x0118F40D` 经 `0x0072E7D0(member + 0x44, 0x100, memo)` 覆写成员项 `+0x44`（与 [0x0043](../client-to-server/0x0043.md) / [0x008C](../client-to-server/0x008C.md) 第二个 DSTR 及 [0x00E0](../client-to-server/0x00E0.md) 个人备注为同一存储槽）。
- **CurrentImplementation**：本服在 `0x00E0` 提交成功后直接向在线同会成员广播刷新 [0x008C](../client-to-server/0x008C.md)，未单独发送 `NOTI-0x00C5`。
