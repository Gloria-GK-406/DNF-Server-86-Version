# 工作记录 · #150 武器特效符文（0x039F）

## 证据与核对结论

- **ClientStatic（`E:\Project\DNF\ClientEvidence\binaries\DNF.unpacked-b1-full-0dc93d72.exe`，基址 `0x00400000`）**：
  - 构包函数 `VA 0x016EF2E0`（调用点 `0x0126641D`）：发送 22 字节体，偏移 `0..13` 为未初始化栈字节，偏移 `14..17`（`i32` LE）为主背包目标武器槽位（`0x016EF980`），偏移 `18..21`（`i32` LE）为主背包符文槽位（`0x016EF580`）。
  - 响应函数 `VA 0x0110EEE0`：首字节为结果标志。失败回 `[0x00, errorCode]`，经跳转表 `0x0110F0EC` 映射 `0x04`（缺少物品）、`0x11/0x15`（使用非正常物品）、`0x12`（该物品已封装）、`0x13`（只能放入装备）、`0x16`（材料不足）等。成功时调 `ReadBytes(buf, 0x10)` 读 16 字节（总 17 字节），并将 `(&buf[4], u32(buf[8]))` 发往结果窗 `0x2BD`（`VA 0x01265F00` / `0x012654E0`）：`buf[4..7]` 核对目标武器模板 ID，`buf[8..11]` 为 `effectId`（`0` 展示 `0x1162C`「武器特效已解除」，非 `0` 展示附加成功横幅），`buf[12..15]` 为主背包目标槽位。
  - UI 拖放与发送前校验（`VA 0x01266560` / `0x01266240`）：仅接受主背包未穿戴的 `[weapon]` 装备；拒绝稀有度 `< 2`（普通 0、高级 1）、`[attach type] == [account]`（枚举值 5）、已封装（`SealFlag == 1`，`0x11525`）、装备锁（`0xA4F8`）；附加时拒绝相同特效（`0x11623`）、允许不同非零特效覆盖（`0x11622`）；解除时拒绝无特效武器（`0x11624`）。
- **ContentStatic（0.4.2 PVF `E:\Project\DNF\ClientStore\versions\content\0.4.2\Script.pvf` 与 `dstr.dat`）**：
  - `stackable/stackable.lst` 中 `[stackable type] [equipment effect]` 仅 2 件：`2682369` 武器特效符文 (桃花)（`[int data] 1`）与 `2682371` 解除特效符文（`[int data] 0`）。
  - `etc/equipmenteffect/equipmenteffect.lst` 登记特效 `1..3`（`EffectData_1.etc` 为桃花）。
  - `2682369` 原文 `[explain]` 明确「封装的武器和普通、高级武器都无法适用该效果」「武器由于升级或合成变更，或使用黄金蜜蜡封装时，附在武器上的特效将会消失」——与 Issue #150 原文摘要中“只对普通、高级武器生效”的表述相反，本实现严格以 PVF 原文与 A21 客户端指令为准。
- **UpstreamReference（`ServerS4A21` `5ea893b`）**：
  - `InventoryEquipmentMutationService.cs:611-710` 与 `InventoryHandler.Package.cs:805-886` 仅作业务语义参考。上游回包直接回显 22 字节请求体，且尝试猜测 `body[12]` 作为列表类型，均与 A21 静态指令不符，本仓未采用。
- **CurrentImplementation（本仓现状）**：
  - `ItemSnapshot.Rune`、`InventoryItemCore` 偏移 54、`GameInventoryDelivery`（`NOTI 0x000D/0x000E` 101B 条目偏移 `56..57`）、`StateSynchronizationPayloadCodec.Entry`（`NOTI 0x0002` 穿戴详情与邮箱附件）及 `PrivateStorePayloadCodec` 均已完整读写 `u16 Rune`，无需变更数据库 Schema。
  - `ItemUseEffectRuleService.OrdinaryUseRuleAsync` 已默认拒绝 `[equipment effect]` 走 `0x002C` 扣件。

## 本地候选设计

1. **内容源**：新增 `IEquipmentEffectRuneDefinitionSource` / `PvfEquipmentEffectRuneDefinitionSource`（纳入启动预热 `equipment-effect-rune`），按 `stackable/stackable.lst` 与 `etc/equipmenteffect/equipmenteffect.lst` 解析 `[equipment effect]` 符文定义。
2. **领域与规则**：
   - `EquipmentEffectRuneRuleService` 校验符文堆叠/锁/过期/PVF 定义、目标为未锁定未过期未封装的稀有及以上非账号绑定武器，以及附加/覆盖/解除状态转换。
   - `EquipmentEffectRuneDomainService` 校验城镇会话（`ActivityAdmission.TownItemAction`）、符文在随身背包（排除塔快捷栏）、目标在主背包装备栏（`CarriedEquipment`）；全部校验通过后才在单一工作单元事务内扣除 1 个符文并调用 `IEquipmentInstance.SetRuneAsync`。
   - `EquipmentInstance.ResealAsync`（黄金蜜蜡再封装）与 `EquipmentInstance.TransformAsync`（配方升级/解放/成长换模板）清空 `Rune = 0`；合成链路销毁旧武器重建新武器默认 `Rune = 0`；普通强化保留 `Rune`。
3. **协议切片**：新增 `Dfo.Server.Protocol/Game/EquipmentEffectRune/`，注册 `ClientMessageType.GameAddEquipmentEffect` / `ServerMessageType.GameAddEquipmentEffect`（`0x039F`），实现 `IEffectSettlementRequest`（`CommittedReplayCurrentStateBatch` 防重放重复扣物）；提交后按 `EquipmentEnchantCompleted` 范式读取权威槽位，先发两条 `NOTI 0x000E`（符文槽 + 目标武器槽），再发 17 字节 `CMD 0x039F` 成功应答。

## 自动化验证记录

测试全部在独立工作树中使用 0.4.2 PVF 与临时 SQLite/动态端口执行，未触碰线上或玩家库：

```powershell
python -B Tool/ProjectReferences/check.py
$env:PVF_ARCHIVE_PATH = 'E:\Project\DNF\ClientStore\versions\content\0.4.2\Script.pvf'
dotnet test Server/tests/Dfo.Server.Infrastructure.Tests --filter 'FullyQualifiedName~PvfEquipmentEffectRuneDefinitionSourceTests'
dotnet test Server/tests/Dfo.Server.Application.Tests --filter 'FullyQualifiedName~EquipmentEffectRuneTests|FullyQualifiedName~EffectSettlementRegistrationTests|FullyQualifiedName~GameplayStateCensusTests|FullyQualifiedName~ArchitectureTests|FullyQualifiedName~EquipmentQualityTests|FullyQualifiedName~RecipeCraft|FullyQualifiedName~EquipmentEmancipate|FullyQualifiedName~EquipmentCompound'
dotnet test Server/tests/Dfo.Server.Host.Tests --filter 'FullyQualifiedName~ContentWarmup|FullyQualifiedName~Architecture'
dotnet test Server/tests/Dfo.Server.Networking.Tests --filter 'FullyQualifiedName~EquipmentEffectRuneWireTests'
```

- `Tool/ProjectReferences/check.py`：通过（14 个生产项目、35 条直接引用）。
- `Dfo.Server.Infrastructure.Tests`：1/1 通过，0 跳过（实读 0.4.2 PVF 验证 `2682369`、`2682371` 与非符文物品）。
- `Dfo.Server.Application.Tests`：252/252 通过，0 跳过（含规则单测、协议切片、重放不重复扣、失败与 `0x002C` 不扣物、强化保留与蜜蜡/升级清空、全部应用层架构与登记守卫）。
- `Dfo.Server.Protocol.Tests`：128/128 通过，0 跳过（含选角、重放投影、附魔/调级/合成/解放回归）。
- `Dfo.Server.Host.Tests`：56/56 通过，0 跳过（含全部内容预热与宿主架构守卫）。
- `Dfo.Server.Networking.Tests`：1/1 通过，0 跳过（真实 TCP 宿主端到端验证拒绝不扣物、`0x039F` 附加桃花 + 噪声前缀忽略 + 两条 `NOTI 0x000E` 前置于 17B ACK + 同序号重放幂等 + 重复附加拒绝 + 重登持久化与 UID 不变 + `2682371` 解除与重登验证）。

## 简短实机测试步骤

在隔离测试服（加载匹配 0.4.2 PVF 与测试库）用 A21 客户端登录角色，背包准备：
- 符文：`2682369` 武器特效符文 (桃花) ×2、`2682371` 解除特效符文 ×2、黄金蜜蜡（`14`）若干；
- 武器：未封装稀有及以上武器 1 件（如 75 级密制圆月弯刀 `101010339`，`SealFlag=0`）、已封装武器 1 件、普通/高级武器 1 件、防具 1 件。

1. **附加特效与弹窗**：右键 `2682369`，拖入未封装稀有武器并确认。核对客户端发出 `CMD 0x039F`（22B），服务端回两条 `NOTI 0x000E` + 17B `CMD 0x039F` 成功应答；符文数量 `-1`，结果窗正确显示该武器图标与名称，武器提示栏显示桃花特效。
2. **地下城表现与城镇隐藏**：穿戴该武器在城镇观察无桃花特效；进入任意普通地下城挥动/普攻/冲刺/跳跃，确认桃花特效正常展现。
3. **重登持久化**：游戏内正常退出重登，确认武器桃花特效仍在，符文数量正确。
4. **拒绝不扣物**：依次尝试对普通/高级武器、已封装武器、防具、已有相同桃花特效的武器使用 `2682369`，以及对无特效武器使用 `2682371`。确认客户端提示拒绝且符文数量未减少。
5. **解除与清空**：卸下带特效武器，分别验证（a）右键 `2682371` 解除特效后结果窗显示「武器特效已解除」、武器特效消失且重登不恢复；（b）重新附加特效后使用黄金蜜蜡封装（或合成/升级变更模板），确认特效消失。

## 2026-12-24 用户实机确认

用户在 #150 隔离测试服候选 `09c9f60`、0.4.2 PVF、A21 客户端 `Client-150B` 上使用角色 `Rune86`（配有荒古遗尘光剑等武器）实测客户端识别武器特效符文并显示特效，反馈「符合预期」，明确授权进入 PR 到合并收尾流程。

本轮用户实机确认范围聚焦于客户端识别符文与特效显示；未逐项单列实机反馈的其他边界（各类不合规目标拒绝提示、`2682371` 解除符文、黄金蜜蜡封装/升级/合成清空特效、重登细节等）当前以静态分析与隔离自动化/TCP 线测覆盖，不记作已逐项实机验收。
