# 工作记录 · #151 劳动节称号随机变更券与 0x03B0 称号变更

## 证据核对（A21 / PVF / 现行实现）

### 1. PVF 档案核对（ContentStatic）

核对只读档案 `E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf`（并交叉对照 `0.3.2` 与 `dev` 挂载，三者对下列条目完全一致）：

- **2016 劳动节称号随机变更券（`490700080`，`stackable/cash/chn_490700080.stk`）**：
  - `[stackable type]`: `[upgrade limit cube] 0`
  - `[action type]`: `[limited cube]`、`[action usable place]`: `[village] [seria room]`
  - `[A condition item]`: `400330076 1`（继承者）、`400330077 1`（权贵者）、`400330078 1`（荣耀贵族）
  - `[B condition item]`: `3037 10`（无色小晶块 ×10）
  - `[result item]`: `400330076 1 4750 400330077 1 4750 400330078 1 500`
  - **结论**：玩家在 Issue #151 反馈的 2016 劳动节称号随机变更券实际属于 `[limited cube]`，客户端走 **`CMD 0x0152 USE_LIMIT_CUBE`**（PR #171 已在 `Document/tasks/limited-cube/evidence/` 留存 `490700080` 的 A21 界面与结果截图），不在 `etc/aradtitlechange_main.etc` 中。
- **`etc/aradtitlechange_main.etc` + `etc/aradtitlechange_sub.etc`**：
  - 列出 10 个来源道具，其中 `0.4.2` `stackable.lst` 存在 3 个 2015 哥特称号变更绣线：
    - `10005036`（`[活动]绣线`）与 `10007724`（`绣线`）：`[success rate] 10000`，允许目标 `400330031`（哥特迷情 圣羽）、`400330032`（哥特迷情 魔翼）；`sub` 表成功池按 `98 / 1 / 1` 权重抽取对侧普通或两种特别称号（`400330033`/`400330034`）。
    - `10007725`（`华丽的绣线`）：`[success rate] 0`，允许目标 `400330031..400330034`，固定走 `sub` 表 `[fail title item]` 必得对应特别称号或互换（`400330031→400330033`、`400330032→400330034`、`400330033→400330034`、`400330034→400330033`）。
  - 其余 7 个条目（`10014778..10014783`、`10015205`）及其称号 `2676140..2676170` 在 `0.4.2` 档案中不存在，内容源自动过滤。

### 2. A21 客户端静态反汇编（ClientStatic，Confirmed）

输入转储：`E:/Project/DNF/ClientEvidence/dumps/dnf-dump-20261115-052114-189-32076/DNF-memory-rva.bin`（镜像基址 `0x00400000`）。

- **`CMD 0x03B0 USE_TITLE_CHANGE_ITEM`**：
  - 构包点：`RVA 0x012FB8B0`（`MakeHeader(0x3B0)` 于 `RVA 0x012FB95A`），调用方 `RVA 0x00ECE770`。先经 `0x016EF580` 按物品 ID 查主背包来源道具槽（`u16 SourceSlot`），再经 `0x016EF980` 按物品指针查主背包目标称号槽（`u16 TargetSlot`），请求体固定 4 字节。客户端仅查找主背包管理器 `0x03A5C9BC`，不含穿戴栏或称号簿。
  - 响应处理器：`RVA 0x00D25930`（`VA 0x01125930`）。先解除锁定态 `0x4C`；成功分支（状态 `0x01`）依次 `ReadU8`（`isSuccessBranch`）、`ReadU32`（`resultItemId`）、`ReadU32`（`sourceItemId`），共 **10 字节**；失败分支（状态 `0x00`）读 1 字节错误码，共 **2 字节**，公共错误表后显式处理 `0x04`、`0x11`、`0x13`。
- **`CMD 0x0152 USE_LIMIT_CUBE`（关键失谐修正）**：
  - 响应处理器：`RVA 0x00D1F4C0`（`VA 0x0111F51E..0x0111F588`）。成功分支（状态 `0x01`）依次 `ReadU32`（`resultItemId`）、`ReadU16`（`resultValue`）、**`ReadU32`（`resultSlotIndex`）**、`ReadU8`（`resultIsEquipment`），共 **12 字节**。其中 `resultSlotIndex` 传入 `0x024E59E0` / `0x024E58A0` → `Inventory::GetItemAtSlot` 刷新变更面板 `0x180`，随后以 `(resultItemId, resultIsEquipment == 1)` 弹窗 `0x181`。
  - 基线 `b1ed61f` 沿用 `ServerS4A21`（面向 `86CN150925`）的 8 字节回包，缺少 `u32 resultSlotIndex`，导致 A21 读槽位与 `resultIsEquipment` 均落空。本次已按 A21 补正为 12 字节。

### 3. 现行实现与本次改动

1. **新增 `CMD 0x03B0` 完整四层切片**：
   - `Data`：`TitleChangeModels.cs`；`NetworkMessages.cs` 增 `GameUseTitleChangeItem = 0x0001_03B0`。
   - `Abstractions`：`ITitleChangeDefinitionSource`、`ITitleChangeDomainService`。
   - `Infrastructure`：`PvfTitleChangeDefinitionSource`（含 `IContentWarmup`，校验来源在 `stackable.lst` 且目标与结果均为主称号装备 `[title]`/`[title name]`）。
   - `Application`：`TitleChangeRuleService`（显式双随机种子 `branchSeed`/`itemSeed`）、`TitleChangeDomainService`（仅允许主背包装备栏未锁未过期称号与随身堆叠来源；扣料前完成规则抽取、放置与生命周期预检；原子扣 1 个来源并原位 `UpdateAsync` 替换模板，保留 `ItemUid`、宝珠 `EnchantCardId`/`EnchantUpgradeCount` 与交易状态 `SealFlag`/`TradeRestriction`/`Attribute`）。
   - `Protocol`：`TitleChangeSlice.cs`、`TitleChangeRegistration.cs`（接入 `IEffectSettlementRequest` 防重放，成功先推 `NOTI 0x000D` 主背包快照再回 10 字节 `0x03B0`）。
2. **补强 `CMD 0x0152`（`490700080` 2016 劳动节称号随机变更券）**：
   - `LimitedCubeSlice.cs`：成功回包补正为 A21 12 字节（写入 `A21InventoryLayout.ToGameSlot(receipt.TargetSlot).Index`）。
   - `LimitedCubeDomainService.cs`：当目标与结果同为装备（如称号）时改用原位 `UpdateAsync` 替换模板，保留 `ItemUid`、宝珠附魔、交易/封装状态及 `InstanceValue`；堆叠物（如宝珠）保持既有替换逻辑。

## 自动化验证记录

从独立工作树根执行，使用只读 PVF `E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf` 与临时 SQLite 隔离夹具（不触碰玩家库、共享服务与客户端）：

```powershell
$env:PVF_ARCHIVE_PATH = 'E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf'
python -B Tool/ProjectReferences/check.py
dotnet build Server/86JP.Server.slnx -c Release --no-restore --nologo -v minimal
dotnet test Server/tests/Dfo.Server.Infrastructure.Tests --no-build --nologo --filter 'FullyQualifiedName~PvfTitleChangeDefinitionSourceTests|FullyQualifiedName~PvfLimitedCubeDefinitionSourceTests'
dotnet test Server/tests/Dfo.Server.Application.Tests --no-build --nologo --filter 'FullyQualifiedName~TitleChangeDomainTests|FullyQualifiedName~LimitedCubeDomainTests'
dotnet test Server/tests/Dfo.Server.Application.Tests --no-build --nologo --filter 'FullyQualifiedName~TitleChangeDomainTests|FullyQualifiedName~LimitedCubeDomainTests|FullyQualifiedName~EffectSettlementRegistrationTests|FullyQualifiedName~GameplayStateCensusTests|FullyQualifiedName~Architecture'
dotnet test Server/tests/Dfo.Server.Application.Tests --no-build --nologo --filter 'FullyQualifiedName~LockRemovalSource|FullyQualifiedName~AssetMutationOwnership|FullyQualifiedName~ContentBoundary|FullyQualifiedName~DependencyGraph|FullyQualifiedName~RequiredDependency|FullyQualifiedName~RegistrationArchitecture|FullyQualifiedName~CommandHandlerArchitecture'
dotnet test Server/tests/Dfo.Server.Protocol.Tests --no-build --nologo --filter 'FullyQualifiedName~Architecture|FullyQualifiedName~CommandRegistration|FullyQualifiedName~ReplayStateProjection'
dotnet test Server/tests/Dfo.Server.Host.Tests --no-build --nologo --filter 'FullyQualifiedName~Architecture|FullyQualifiedName~ContentWarmup'
```

- `Tool/ProjectReferences/check.py`：通过（14 个生产项目、35 条直接引用白名单）。
- `dotnet build Server/86JP.Server.slnx`（Debug & Release）：通过（0 警告、0 错误）。
- `Dfo.Server.Infrastructure.Tests`（PVF 内容源）：**2/2 通过，0 跳过**（覆盖 `490700080` 与 `10005036`/`10007724`/`10007725`）。
- `Dfo.Server.Application.Tests`（`TitleChangeDomainTests` + `LimitedCubeDomainTests`）：**21/21 通过，0 跳过**（覆盖目标、随机池/显式种子、宝珠与交易/封装状态保留、原位 `ItemUid` 保留、无色小晶块与来源券消耗、缺料/错目标/锁/过期/缺放置/畸形体原子拒绝、重放防重复扣减及 SQLite 持久化）。
- `Dfo.Server.Application.Tests`（含结算注册、执行器普查与架构守护）：**165/165 通过，0 跳过**；锁清理与资产归属/依赖边界专项 **114/114 通过，0 跳过**。
- `Dfo.Server.Protocol.Tests`（Opcode/命令注册/重放投影）：**57/57 通过，0 跳过**。
- `Dfo.Server.Host.Tests`（架构守护与内容预热）：**56/56 通过，0 跳过**。

## 简短 A21 实机验收步骤

前置：在隔离测试服与 A21 客户端准备一个城镇角色，主背包放入：
- 2016 劳动节称号随机变更券 `490700080` ×3，共享材料无色小晶块 `3037` ×25；
- 两枚 2016 劳动节称号（如 `400330076` 继承者）：一枚已打宝珠且已解封不可交易（`SealFlag=0`），一枚封装可交易（`SealFlag=1`）；另准备一枚非 2016 称号（如 `400330031` 哥特迷情 圣羽）及 2015 绣线 `10007724` ×2 / 华丽的绣线 `10007725` ×2。

1. **2016 劳动节券正常变更与连续面板（`0x0152`）**：右键 `490700080` 放入带宝珠且不可交易的 `400330076` 点「使用」。预期：扣 1 张券与 10 个无色小晶块，弹窗显示结果为继承者/权贵者/荣耀贵族之一；若仍有券，面板 `0x180` 刷新为新称号而非异常关闭；新称号保留原宝珠属性且仍不可交易。
2. **可交易封装状态保留**：对封装可交易称号再使用一次 `490700080`，确认变更后仍保持封装可交易；再确认已穿戴或称号簿里的称号不可放入/不影响背包装备。
3. **缺料与非法目标拒绝**：将无色小晶块降至 `< 10` 后点「使用」，预期拒绝且不扣券与无色；尝试放入非 2016 称号或上锁称号，预期拒绝且不扣任何道具。
4. **2015 哥特称号绣线（`0x03B0`，可选核对）**：对主背包带宝珠的 `400330031` 分别使用 `10007724` 与 `10007725`，抓包确认客户端发 4 字节 `0x03B0`、服务端先回 `NOTI 0x000D` 再回 10 字节 `0x03B0`，称号按表变更且宝珠/交易状态保留。
5. **持久化**：游戏内正常退出角色并重登，确认剩余券、无色小晶块、变更后的称号模板、宝珠属性与交易状态与退出前完全一致。

## 2026-12-24 用户实机确认

用户在 #151 隔离服 A21 `Client-151`、角色 `Title151`、`0.4.2` PVF、本地候选 `b52addb` 验收后明确反馈「符合预期」，并授权继续完成 PR、Codex 审核与合并收尾。本轮仅记录该总体用户验收结论，未单列逐项实测明细或新增实机抓包样本。
