# CMD `0x00FB` `USE_SHARED_EFFECT`

ClientStatic / CurrentImplementation。C2S 固定6B：`u32 itemId + u16 mainSlot`。CMD成功4B：`u8 1 + u16 slot + u8 unknown=0`，本地扣一件；失败2B：`u8 0 + u8 reason`。勿与NOTI00FB装备锁状态混淆。

完整请求、证据和权限见[对应记录](../client-to-server/0x00FB.md)。待本轮A21实机，不自动提升ClientVerified。

## 第五批成功回执（#41，2026-12-31）

**ClientStatic / Confirmed**。[三份镜像](../../../Document/tasks/consumable-use-41/README.md#bag41)关键窗口一致。RVA 0x00D2793F 读槽，0x00D2794E 读一字节到 ebp+0xF，成功处理到 0x00D27A62 未见再取此字节。0x00D2799C–0x00D279CC 按源槽移除或减一。选择器见 [NOTI 00DB](NOTI-0x00DB.md#random41)，不要用 ACK 尾字节替代。

另有活动 0x8F0 检查，0x00D279CE–0x00D27A59 可经 0x02306C10 记录标记和槽号。0x0230FDD6–0x0230FDE4 有复用该槽再次调 0x012F9070 的路径。该路径仍为同一使用命令，未见携带首抽结果的领奖命令。活动实际范围与触发条件未实测。

## 第五批拒绝提示（2026-12-31）

**ClientStatic / Confirmed**。A21 RVA 0x00D27A63–0x00D27AC6 按 reason 分派，1、17、22、235 分别选 46738、260、1661、35216 或 35217。未匹配时保留 0。首轮 2682766 两次、2683281 一次因总权重校验拒用，旧 19 落入文案 0，实机出现机器人数量上限提示。**CurrentImplementation**。场所受限改用 1，通用物品失败回 17。该分支没有专用的背包已满文本。两张表已按各自总权重抽取。2026-12-31 复测两种物品共 9 次成功，未再次触发拒绝，未单独验证新失败文案。
