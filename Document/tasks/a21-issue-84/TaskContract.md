# #84 公会成员称呼核验

[本次议题](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/84) 只核对原版 A21 的成员称呼入口与回读能力。[代表角色交接](https://github.com/Gloria-GK-406/DNF-JP-86-Server/pull/466) 已验收，不在本次范围内。

## 验收与裁定

- 核对[菜单入口和回执](../../../protocol/game/client-to-server/0x007D.md#a21-静态复核c2s-cmd-0x007d)、[名单字段](../../../protocol/game/client-to-server/0x0043.md#公会成员字符串字段)和[备注通知](../../../protocol/game/server-to-client/NOTI-0x00C5.md#a21-静态复核s2c-noti-0x00c5)。
- [自动化验证](Activity.md#隔离自动化验证)与[实机结果](Activity.md#双端-a21-实机核验步骤)分别记录。

2026-12-24 用户确认按原版菜单不可达收尾。仅更新文档，不增加处理器或持久化字段。若后续发现原生入口，保留操作路径和实帧后重新评估。
