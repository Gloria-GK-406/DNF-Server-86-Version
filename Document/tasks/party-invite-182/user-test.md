# #182 普通组队手动拒绝的双端验收

## 已有证据

- [协议记录](../../../protocol/game/client-to-server/0x000B.md)给出 A21 按钮、构包和提示处理器的静态证据。当前没有与本次手动操作对应的实机抓包。
- **WireTest**。主干 `ff3b2c6`，PVF SHA-256 `cede9fb09d57cd616235a96233e86df3b7653a469f109cde513535c3f28fe61a`。在私有 SQLite 和动态端口上运行[双 TCP 测试](../../../Server/tests/Dfo.Server.Networking.Tests/Integration/PartyEstablishmentWireTests.cs)的 `Declining_a_party_invite_keeps_both_connections_and_allows_a_fresh_invite`。B 收到邀请后按静态布局发送拒绝包，下一次等待 CMD `0x04DD` 响应时出现 `EndOfStreamException: member: the server closed the connection`。该结果确认基线服务端关闭 B 连接，无法据此判断真实 A21 当时显示的界面。
- **WireTest / 候选通过**。同一 PVF 下，同一用例确认两端原连接可用、只有 A 收到一次拒绝提示包、没有建队通知、重复拒绝无提示、迟到接受被拒、重邀可接受。相邻的 `Unknown_party_responses_do_not_join_or_report_a_manual_decline` 也已通过，覆盖异常长度、错误尾码和旧序号。

## A21 双人实机（2026-12-27 用户验收通过）

本机 #182 隔离服，UTC+8。服务端日志第 2200–2268 行记录 2 拒绝 1，重邀后接受。第 2322、2330 行记录离队。第 2344–2408 行记录 1 拒绝 2，重邀后接受。期间未见拒绝解码异常或游戏重连。两次接受后的 [CMD 0x0061](../../../protocol/game/client-to-server/0x0061.md) 为独立上报，当时尚未接入遥测。两端没有生成完整 Game 帧日志，无法逐字核验拒绝回执。

### 复测步骤

1. 在隔离候选服上让 A、B 两个不同账号进入同频道同一公共城镇区域。双方无队、无攻坚团、无其他邀请且允许组队。保留两端收发记录和对应服务端日志，记下开始时间。
2. A 从角色菜单邀请 B。确认 B 看到 A 的普通组队邀请，在 30 秒内手动点击“否”。不要用超时、Esc、关闭窗口、自动拒绝或交易邀请代替。
3. B 的邀请窗应关闭，A 应只看到一次组队请求被拒或对方不在线的组合提示。两端均无新队伍，能继续移动并看见对方，不需要重登。记录实际文案、点击时间与任何掉线提示。
4. 对照 [CMD 0x000B](../../../protocol/game/client-to-server/0x000B.md) 核对 B 的上行正文和 A 的下行提示，确认没有发给 B 的拒绝回执，没有建队回执或成员投影。服务端应有对应双方的 `declined=True`，无解码异常或断连。只归档脱敏的本次报文，区分 CMD 与 NOTI。
5. A 马上再次邀请 B，这次 B 点“是”。核对 B 上行的接受正文、A 的接受回执及双方相同的两人队伍。离队后交换角色再做一次拒绝，检查提示方向。

若结果不符，记录两端各自现象、连接是否仍可交互、对应时间和子类型。确认取样来自同一轮普通邀请后，再更新协议页的现场证据等级。
