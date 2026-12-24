# 工作契约 · #151 劳动节称号随机变更券与 0x03B0 称号变更

任务来自 [Issue #151](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/151)（含 2026-12-20 评论补充的上游 `InventoryHandler.TitleChange.cs` 参照）。目标为核对 A21 客户端、PVF 档案与现行实现，完成 `CMD 0x03B0 USE_TITLE_CHANGE_ITEM` 称号变更并补齐 2016 劳动节称号随机变更券（`490700080`，实走 `CMD 0x0152`）的目标、随机池、宝珠与交易状态保留、材料消耗与失败原子性及持久化。

工作树分支 `t3/labor-day-title-change-ticket`，对齐基线 `b1ed61fffe4c4cb66169b744a9186a9cf168dbd3`（`git merge --ff-only`）。与 #150（`0x039F` 武器特效符文）完全独立，共享文件仅做最小注册增量。只读访问 `ClientStore`（PVF `0.4.2` / `0.3.2` / `dev`）、`ClientEvidence` 与 `ServerS4A21`。

本轮授权实现、隔离自动化回归与本地候选提交；严禁操作线上环境、玩家库、共享运行环境与客户端，不推送、不开 PR、不关 Issue。

## 验收

| ID | 可观察条件 | 证据 |
| --- | --- | --- |
| AC1 | A21 与 PVF 证据闭环：确认 `490700080` 走 `0x0152`（含 12 字节回包 `u32 ResultSlotIndex`），`etc/aradtitlechange_main.etc`/`sub.etc`（`10005036`/`10007724`/`10007725`）走 `0x03B0`（4B 请求 / 10B 成功回包 / 2B 失败回包） | A21 反汇编 + PVF `0.4.2`/`0.3.2`/`dev` 探查 + `PvfLimitedCubeDefinitionSourceTests` / `PvfTitleChangeDefinitionSourceTests` |
| AC2 | `0x03B0` 完整接入：目标仅限主背包装备栏称号，按万分比分支与权重随机抽取，原位保留 `ItemUid`、宝珠与交易/封装状态，异常/不合规/锁/过期/重放均原子拒绝且不扣券，先发 `NOTI 0x000D` 再回 `0x03B0` | `TitleChangeDomainTests` + 架构守护/预热/结算注册测试 |
| AC3 | `490700080`（`0x0152`）补齐 A21 12 字节成功回包与原位装备保留：目标 `400330076..400330078`、权重 `4750/4750/500`、扣 `3037 × 10` 与券 ×1，保留 `ItemUid`、宝珠与不可交易/封装状态；缺料/错目标/锁/过期/重放均原子拒绝不扣料，持久化落库 | `LimitedCubeDomainTests`（含 SQLite 落库校验） |
| AC4 | 协议资料、知识库与本任务记录、简短实机步骤齐备 | `protocol/game/client-to-server/0x03B0.md`、`0x0152.md`、`protocol/catalog.md`、`knowledge/domains/inventory/synthesis-and-cards.md`、[工作记录](Activity.md) |
| AC5 | 用户亲自完成 A21 实测并明确通过 | 2026-12-24 用户在隔离服 A21 `Client-151`、`Title151`、`0.4.2` PVF、本地候选 `b52addb` 验收后明确反馈「符合预期」，并授权后续 PR 直至合并收尾。详见 [实机确认](Activity.md#2026-12-24-用户实机确认) |
