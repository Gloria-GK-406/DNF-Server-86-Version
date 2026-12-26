# #175 P6 设计图离线审计

[RecipeAudit](../../../Tool/RecipeAudit/Program.cs) 直接引用当前工作树的 Infrastructure。只读指定 PVF，不启动 Host、访问数据库或模拟 A21。工具未加入公共解决方案。输出目录须为空，报表按次独立生成，不提交大表。

## 从仓库根重跑

```powershell
$env:PVF_ARCHIVE_PATH = 'E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf'
$env:DOTNET_PROCESSOR_COUNT = '2'
$work = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))
$env:TEMP = $env:TMP = $work.FullName
dotnet build Tool/RecipeAudit -c Release -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Build failed' }
$tool = 'Tool/RecipeAudit/bin/Release/net10.0/RecipeAudit.dll'
dotnet $tool --self-test
if ($LASTEXITCODE) { throw 'Dependency checks failed' }
dotnet $tool "$work/report"
if ($LASTEXITCODE) { throw 'Audit failed' }
Get-ChildItem "$work/report" | Get-FileHash
```

先构建一次，此后可直接用 DLL 离线执行。切换候选代码后重新构建。自检覆盖多材料、多个可替代入口、自环、双向环、禁用入口以及另有起点的环。全量运行也执行自检，对空集、重复 ID、掉落桶遗漏和商城索引不一致报错。已知 0.4.2 哈希额外校验设计图、制作等级、单件候选、核心来源、秘密商店及四个异常样例。制作计划和职业命中数允许随候选改变。退出码 0 只表示扫描与断言完成。

## 怎样复核

- `summary.md` 记录实际 PVF SHA-256、各入口扫描量、来源去重数、路径和结构交叉统计。不同来源可重叠。每一行的“本来源有候选链”要求该入口自身具备所列依赖。
- `recipes.csv` 一图一行。按根级 `[stackable type]` 的 `[recipe]` 建全集。结构匹配保留显式、整数、技能标记、非正值、异常尾段等区别。用 `PvfRecipeContentSource.GetAsync`、`FindDrawingJobAsync` 和职业定义查实际计划。优先展示计划中的材料、产物与概率，未命中时仅列可辨认的脚本输入输出。原始相关字段见 `raw`。费用 0 未擅自解释成金币，职业定义明确的金币独列。图纸交易价与制作消耗分开。卡片路线还需选材与目标。
- `issues` 是审计筛查结果。内容源返回空时，根据脚本形状提示调查方向，不能据此推断具体服务端拒绝码。`templateWarnings` 单列严格装备定义读取异常。使用条件、材料放置和发奖定义分别读生产内容源。未复刻领域事务。
- `sources.csv` 从图纸、材料和产物递归列出关联来源。按 `item` 回查，`entry` 是定位键，`conditions` 含已读取条件，`requires` 为物品前置，`excluded` 为不参与展开原因，`missing` 为闭合后仍缺起点的前置。金额、概率、权重和限额按来源标示，未给时间窗的活动均待核实。
- `items.csv` 可按材料 ID 查名称、脚本、账户材料标记、依赖该材料的图纸总数和普通掉落图纸数。筛选 `residualCycle` 可定位残余环，按环内最小 ID 分组。

## 来源和证据边界

|来源|键与筛查范围|
|---|---|
|pool / equipmentPool|品级、稀有度。生产池按桶枚举并核对总数。按当前 DropRules 槽位检查怪物表正基础率、品级带和稀有度权重，记首个等级样例。未确认具体怪物、地图、倍率和拾取|
|independent / world / monster|独立掉落记录来源类、ID、行号、等级、概率、尝试次数和上限，取直接项及正权重选项。世界表按等级，怪物声明按怪物 ID|
|shop / variant / secret|默认及变体按 NPC、商店、页号查价和兑换材料。秘密商店按 NPC、组号记录抽数、权重和成本。未验证商店激活、参与者改价、限购、地下城开放或 NPC 实际出现|
|quest / eventQuest / questEnemy / event|生产任务目录的固定、自选、敌人奖励和收集要求。活动另查签到、麻将。未遍历所有托管活动配置、前置任务和日历|
|box / cera / ceraSelection|遍历堆叠索引的礼包、随机池、自选、罐子等定义。商城只认内容源返回的商品与自选项。开包需要包本身和声明材料。尚未验证报价、兑换能力、期限和实际发奖|
|craft|普通计划或职业生产配方的产物。依赖图纸与列明材料，职业图代表需有学习来源。卡片可选映射、自动学习、概率失败回馈暂不作新物品来源|

**静态候选链**按物品 ID 做最小不动点计算。未排除且没有物品前置的来源为深度 0。同一来源要求全部前置已进入集合，任一来源成立即可加入下一层。残余依赖图的强连通分量标记无起点环。其余区分前置未闭合、仅排除项、未见来源。仅排除项只表示本工具筛掉了所有命中入口。未见来源和无起点环都受扫描范围限制。

不核算可重复次数、前置消耗数量是否凑足、货币余额、职业互斥、资格、绑定、期限、历史持有或开服配置。未将交易、拍卖、测试注入当成来源。未覆盖所有分解、加工、翻牌、地图对象和特殊活动。正常可获、有效存量和两者可完成比例均为未知。实机、事务及重登需独立验收。

## 0.4.2 基线复核

ContentStatic / CurrentImplementation，基线 `4c2d2062`，SHA-256 `935683FBFED7B19039324ACC8D8948FAC36F64D875018D626D7B921E34096645`。下列数字供集成后比较。

- 9,268 个 ID，含制作等级 7,579 张，单件候选 6,899 张（整数 4,074、显式 2,825）。与设计稿原 CSV 逐 ID 核对路径、制作分类及等级、普通计划、职业目录和三类核心来源命中均一致。
- 普通掉落 760、默认商店 208、独立掉落 7，并集 975 张，其中 787 张无计划。秘密商店另命中 503 张，包含 230 张带等级单件候选、192 张第二升级表及 81 张已有普通计划。活动任务 20671、20672 分别奖励 2749821、2749822，开放状态未知。礼包类命中 1,772 张，其中只有 7 张在礼包入口找到静态前置链。
- 所有来源合并命中 3,185 张。1,476 张有候选链，1,678 张前置未闭合，31 张仅命中被排除的商店变体，6,083 张未见来源。相关物品有 23 个残余环成员。例如任务 20670 同时需要和奖励 2747516、2747517，两件都缺独立起点。
- 760 张普通掉落图全部尚缺至少一种材料的候选链。10087140、10087141 缺 3153 中级硬化剂和 3174 透明石，10087628 缺 3135 普通布片。3166 下级元素结晶有秘密商店、任务与礼包候选，仍需验证取得条件。
- 普通计划 313 张、副职业生产 135 张、卡片选材 5 张。普通计划中 10 张有材料或产物疑点，另有 2749498 产物 2747123 的严格装备模板缺 grade。6,899 张带等级单件候选中有 1,796 张产物在严格装备定义中缺少 [minimum level]，例如 2631000 → 510013。普通掉落池的 760 张均未触发此告警。此告警与[既有领域验证](../bug-043-175/Activity.md)分列。

## 已持有图纸清点

在已获授权的单文件 SQLite 备份上运行。备份应使用 SQLite backup API 生成并关闭连接。不要复制运行中数据库的主文件，也不要传入活动库。工具只读，不输出角色、账号或物品实例标识。示例的时间取快照时刻的 Unix 秒，输出必须是新文件。

```powershell
python Tool/RecipeAudit/stock.py $snapshot "$report/recipes.csv" "$report/stock.csv" --at $snapshotUnixSeconds
```

按 item_slots 中 template 物品的模板 ID、持有范围、列表类型、实例到期状态统计张数。按照 InventoryItemCore 与 ItemLifetime 解释实例期限，零表示永久，截止时刻视作过期。遇到数量或模板不一致时停止，避免漏记。与同版本审计的 route、issues 合并。该视图不包含邮件、拍卖挂单、已学习配方等非库存位置。未到期不保证活动开放、角色符合要求或材料充足。

本次在隔离服种子库快照核对 11 类共 56 张，未接触玩家库。
