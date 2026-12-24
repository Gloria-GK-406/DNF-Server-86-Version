# #217 分解机外观与关摊残影

## 范围与证据

CurrentImplementation / Confirmed。选角进入已有角色的公共区域缺少副职业摊位投影。补发顺序见 [开摊通知](../../../protocol/game/server-to-client/NOTI-0x021B.md)。[关摊读取边界](../../../protocol/game/server-to-client/NOTI-0x021C.md) 暂无依据要求追加字段。未修改离线权益、收费、耐久或关摊包。裸身分身及点击崩溃与此遗漏的因果关系仍待实测。

## 回归

- SelectCharacterLifecycleTests 与 SessionEntryCharacterizationTests 覆盖名单之后向新会话投影一次，旁观者通知重试时不重复补发。
- ExpertStoreProtocolFlowTests 覆盖同区单台、排除自己、关摊后不再可见。
- 基线 515ff71 与候选均在 TownProjection、ExpertStore、SelectCharacter 合跑时出现 SelectCharacterPvpRecordTests 的消息列表相等性失败，单跑通过。

- 变基后 Release 单元与专项回归通过 3680 项。SessionEntryWireCharacterizationTests 的单人选角记录与旧预期不同。使用 0.4.2 内容时，主干 da313af 和本分支的实际记录文件 SHA-256 均为 1894739A2F355B6721F96475E2CF36322B1785609C3B78989C8DB1B7442553C6，均在第 55 行活动通知 0x033F 首次偏离预期。保留原断言。

## 合并范围与发布后观察

2026-12-24 用户同意先合并已确认的选角同步修复。未取得稳定复现步骤或崩溃转储，保留 [#217](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/217) 跟踪。以包含本次改动的服务端版本实际部署时间为观察起点。

若复现，记录版本、时间和时区、频道、双方角色及谁看到分身。区分旁观者开机前已在场、开机后跨区和选角进场。记录闪退发生在关机时还是点击后，尽可能保留双端录像、收发包及崩溃转储。仅凭没有服务端报错无法确认问题消失。

## 双客户端验收（待执行）

1. A 穿时装在公共区域开分解机，B 首次选角进入同区，确认只出现一个店主且外观正常。
2. B 跨区返回，再回到选角界面重新进入。每次到场应只看到一台可使用的分解机。若出生在个人区域，先移到同一公共区域并分别记录两条路径。
3. B 分解装备后由 A 关摊，确认 B 端机器消失、角色仍唯一且保留时装。重新开关一次，记录异常发生时间和双方视角。