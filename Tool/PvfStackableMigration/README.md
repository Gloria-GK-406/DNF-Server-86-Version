# 迁移消耗品与功能券的服务端声明

从原始 0.4.4 生成独立的可编辑 PVF 源码与候选包。工具读取[旧包兼容清单](../../Server/src/Dfo.Server.Infrastructure/Content/StockStackableExtensions.json)，将声明显式写入内容。新物品按[消耗品手册](../../knowledge/domains/inventory/consumable-flags.md)编辑，后续不需要扩大清单。

## 构建

需要 Python 3.11 或以上、.NET 10 和内容仓的 `PvfBuild`。在服务端仓库根目录执行以下 PowerShell 命令，`--output` 所指目录应为新的隔离目录。

```powershell
$workspace = 'E:\Project\DNF'
$tool = Join-Path $workspace 'DNF-Game-Content\Tool\PvfBuild'
$archive = Join-Path $workspace 'ClientStore\versions\content\0.4.4\Script.pvf'
$destination = Join-Path $workspace 'Document\pvf-stackable-migration\candidate'
dotnet build "$tool\PvfBuild.csproj" -c Release
python Tool/PvfStackableMigration/migrate.py --tool "$tool\bin\Release\net10.0\PvfBuild.dll" --base $archive --output $destination
```

工具检查输入包 SHA-256（`9eef78e1a510b443b1fe5b8decb1d9489f0fe0698f383a0693f3f1da83bace9c`），发现基底不符或输出目录已存在会终止。保留 `Pvf/` 下的逐文件源码、`Script.pvf` 和 `build.json`。仅输出工程外候选，不修改原始包、客户端、服务端实例或通道。已定制的内容应在现有分支中逐项迁移，避免覆盖本地改动。

- 按 `stackable/stackable.lst` 解析唯一模板，在 85 份原生脚本末尾追加裸标记 `[server no defaults]` 和一条显式用途。原有原生字段和闭合标签保持原位。
- 在 `etc/variousbuffstackablelist.etc` 补一行史诗药剂原生概率映射。由列表中的实际模板号形成 `[index]`。拒绝覆盖已存在的记录。
- 构建后重新读取全部 86 份变更文件，逐个比较有类型的令牌。检查 `verified`、原包及输出包 SHA-256、源文件数量与逐项变更清单，再比对回读结果。输出目录存在本身不能证明构建成功。

## 修改与核验

[客户端固定入口](../../knowledge/domains/inventory/consumable-flags.md#a21-固定入口和原生参数)仍须保留。85 份脚本中有 6 份两卡合成器和 1 份幸运盒依赖专用窗口，扩展只定义结算。更换其余模板的编号时同步调整引用。魔豆藤药剂及叶片的合成动作相互关联，灵跃礼盒需要同步修改活动表的 `[growth equipment box index]`。计时药剂需要调整 Buff 表中的 `[index]`。活动代表商品、券目标、礼包奖励和配方材料都是独立的内容引用。

```powershell
python -B -m unittest discover -s Tool/PvfStackableMigration -p "test_*.py"
$env:PVF_ARCHIVE_PATH = Join-Path $destination 'Script.pvf'
dotnet test Server/86JP.Server.slnx -c Release --filter 'FullyQualifiedName~PvfConsumableBindingsTests|FullyQualifiedName~PotionBuffTests|FullyQualifiedName~CeraShopPurchaseTests'
```

### 原包与迁移包对照

在同一个 PowerShell 会话里设置两份独立的归档，运行[迁移回归](../../Server/tests/Dfo.Server.Infrastructure.Tests/Content/PvfStackableMigrationTests.cs)。它核对模板映射、脚本末尾的显式用途与参数，并逐模板比较使用规则、动作、商城、开盒、奖励、落点、经验、调级、开孔、卡片合成和扩容。比较仅忽略根标签列表中追加的服务端标签名。

```powershell
$env:PVF_STACKABLE_BASELINE = $archive
$env:PVF_ARCHIVE_PATH = Join-Path $destination 'Script.pvf'
dotnet test Server/tests/Dfo.Server.Infrastructure.Tests -c Release --filter 'FullyQualifiedName~PvfStackableMigrationTests'
Remove-Item Env:PVF_STACKABLE_BASELINE
```

未提供 `PVF_STACKABLE_BASELINE` 时这项双包测试显式跳过。该测试用于验证迁移不改变结算。对有意更换模板编号或改动效果的内容，须按新定义单独验证。

实际发行前还要在 ClientStore 隔离版本中对照原生脚本，核实 A21 加载、显示、右键或专用窗口、请求、扣费、到账与重登。`PvfBuild` 回读只验证内容结构。新增标签的客户端证据见[扩展规范](../../knowledge/architecture/pvf-extension-flags.md)。
