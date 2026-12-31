# CMD `0x00FB` `USE_SHARED_EFFECT`

ClientStatic / CurrentImplementation。C2S 固定6B：`u32 itemId + u16 mainSlot`。CMD成功4B：`u8 1 + u16 slot + u8 unknown=0`，本地扣一件；失败2B：`u8 0 + u8 reason`。勿与NOTI00FB装备锁状态混淆。

完整请求、证据和权限见[对应记录](../client-to-server/0x00FB.md)。待本轮A21实机，不自动提升ClientVerified。

## 第五批成功回执（#41，2026-12-31）

**ClientStatic / Confirmed**。[三份镜像](../../../Document/tasks/consumable-use-41/README.md#bag41)关键窗口一致。RVA 0x00D2793F 读槽，0x00D2794E 读一字节到 ebp+0xF，成功处理到 0x00D27A62 未见再取此字节。0x00D2799C–0x00D279CC 按源槽移除或减一。选择器见 [NOTI 00DB](NOTI-0x00DB.md#random41)，不要用 ACK 尾字节替代。

另有活动 0x8F0 检查，0x00D279CE–0x00D27A59 可经 0x02306C10 记录标记和槽号。0x0230FDD6–0x0230FDE4 有复用该槽再次调 0x012F9070 的路径。该路径仍为同一使用命令，未见携带首抽结果的领奖命令。活动实际范围与触发条件未实测。
