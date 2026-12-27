# #69 好友、最近伙伴与黑名单验收

## 2026-12-27 实机结果

**ClientVerified / Confirmed**。隔离服 `31a40e0`，A21 Client-691 至 693，内容 `0.3.6-dev.1`，角色 LinkA、LinkB、LinkC。玩家确认组队和面交被黑名单拦截时的聊天提示、发信被拦截时的弹窗均正常。

**CurrentImplementation / Confirmed**。本地时间 20:08:16 和 20:08:27 两次组队请求均记录 `Blacklisted`，20:09:42 发信记录 `Blacklisted` 和 `error=2`。交易提示依据玩家反馈。本轮没有归档实帧，也未单独确认接受时才拉黑、多附件发信、决斗和删角刷新等分支。下方步骤保留作回归清单。

## 证据与范围

- [当前 #69](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/69) 的两条评论分别说明首批验收和组队、邮件缺口。[归档 #60](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/60) 与 [PR #318](https://github.com/Gloria-GK-406/DNF-JP-86-Server/pull/318) 记录 2026-11-12/13 本服实测通过单向好友、上下线与变化、黑名单、聊天屏蔽和频道跟随。好友无需同意，未增加确认或拒绝协议。师徒归 #74。
- **ClientVerified / WireCaptured**。12 月 1 日入口与普通副本 144 双人通关名单已实测，四条空体请求有观测。[0x02A3](../../../protocol/game/client-to-server/0x02A3.md) 绑定“伙伴 → 最新添加的好友”。当前上限 15，通关记录双向写入，重逢更新时间与地图，按角色裁剪。没有依据将聊天对象混入同玩名单。
- **ClientStatic / Confirmed**。[0x025F](../../../protocol/game/server-to-client/NOTI-0x025F.md) 只更新已有行频道。[0x0078](../../../protocol/game/client-to-server/0x0078.md) 只合并黑名单，全量好友会清空黑名单，所以删角需要成对刷新。[客户端取证](../../../protocol/patterns/data/probes/a21-friend-blacklist-20261112.md)。
- **70Reference**。本地 `Research/1995chen-dnf/other/等级补丁/70/df_game_r`（SHA-256 `cf45f4e8514c3bf560dd322c146f8441249f6c28246ec8566dcf9ebc4e1b2eb7`）有 `Dispatcher_RegisterToBlackList`、`Dispatcher_DeleteToBlackList`、`Dispatcher_RequestBlackList` 符号。`DisPatcher_ReqPeer::dispatch_sig`（VA `0x081EED08`）在 `0x081EF250`、`0x081EFA71` 直接调用 `CUser::isBlackUser`。在 `DisPatcher_ResPeer::dispatch_sig`（`0x081F088E`）未见同名直接调用，`Dispatcher_MailBox_Send::process`（`0x081CC958`）经 `ReqDBCheckReceiver` 查收件人。仅作旧版机制参考，不推定 A21 的双向策略、邮件错误码或近期同玩资格。
- **上游参考**。`ServerS4A21` 的 `5ea893b6`，以 `Server/DfoServer/` 为根。组队见 `Network/Handlers/PartyHandler.cs:1520,1698,1805`，任一方拉黑即拦截，接受时撤销对应邀请。面交见 `ItemTradeHandler.cs:54`，自由房间见 `PvpRoomHandler.cs:306,434`，均双向。邮件见 `Game/Mailbox/MailboxRepository.cs:1858` 与 `Network/Handlers/MailboxHandler.cs:812`，仅收件人拉黑发件人时拒绝，错误码 90。本轮 A21 实机显示该码指向 GM 操作限制。
- **CurrentImplementation**。详见[关系规则](../../../knowledge/domains/guild-social/README.md)。与 #182 的代码交界为 `PartyProtocolCommands.cs` 普通邀请和接受的调用点，手动拒绝仍发原回执。黑名单提示使用[系统通知](../../../protocol/game/server-to-client/NOTI-0x01F7.md)。街头决斗已有策略，公会邀请已有接收方检查。等级与转职沿用已验收全量刷新。删角入口在同一事务调用 `PurgeAsync`。

## 双端验收顺序

1. A、B、C 使用独立账号，B 为可删除角色。A 单向加 B，B 不应出现确认框或自动加回。跨频道、回选人、重登，核对 A 的频道和状态。频道跟随仍可用。
2. A、B 共同通关普通非练习副本，检查双方最近伙伴。再通关另一地图，核对同一人只有一行、地图和时间更新。保持 A 窗口打开，B 回选人再跨频道进入，记录 `NOTI 0x025F` 的名字和频道与 UI。两端重登复查。仅聊天的 C 不应出现。
3. 同区无队时先做互邀成功对照并离队。A 拉黑 B 后双向邀请，均不组队，对方无新邀请。发起方聊天框只显示一次「存在黑名单关系，无法组队。」另测 A 任队长、C 为队员，B 点击 C 申请入队。A 与 B 任一方拉黑时 A、C 均不应收到申请。解除后重发，仅 A 可审批。A 手动拒绝后 B 只收到一次提示，重新申请仍可批准。解除后重新邀请，在弹窗未关闭时拉黑，再接受，双方不得入队，接受方看到同一黑名单提示。解除后须发新邀请。若客户端阻止发包，记录客户端拦截，服务端分支由自动化单列。
4. 双方分别作为拉黑方，重复面交、自由决斗房间邀请和街头决斗。检查发起即拦与弹窗后拉黑再接受，不开交易、不入座、不开战。解除后新邀请可成功。面交发起或接受时被拦，发起方聊天框只显示一次「存在黑名单关系，无法交易。」面交再测确认前拉黑，双方资产不交换。
5. A 拉黑 B，B 分别给在线和离线 A 发单封、多附件及带金币邮件。失败回执后 B 仅弹一次「您已被收件人加入黑名单，无法发送邮件。」确认后可再次操作，核对附件数量、金币和 A 的收件箱。A 给 B 发信应成功。已有邮件仍可领取，系统投递不受影响。解除后 B 重发，只扣一次。
6. A 同时加 B 为好友并拉黑，C 仅拉黑 B。各自保留其他好友和黑名单项。B 返回选人删除测试角色。A 应收到好友移除行，C 不收该行。两人各收一组全量 `NOTI 0x0111` 与 `CMD 0x0078`，其他条目和日期保留。重开伙伴窗口及重登确认 B 消失。同名重建不继承旧关系。删角被拒须保留原关系且不刷新。

## 待取证与裁定

- 原生日服非空伙伴应答、资格、记录时间、保留期限和上限，以及窗口已打开时的删除时序。当前依赖下次查询刷新。
- 组队、面交、决斗和发信被屏蔽时的原服回复与提示。本服三项提示的实测范围见上文。拉黑不主动踢出已有队伍，不扩大至公共匹配、团本编队或公共房间直接加入。
- 是否另设聊天最近联系人或双向好友确认，需要独立客户端入口与协议证据。暂保留已验收单向行为。
