# 工作记录 · #84 A21 公会成员称呼 0x007D 核验、验证与双端实机步骤

- 任务分支：`t3/007d-member-nickname`
- 对齐主干：`515ff71`（`git fetch origin main && git merge --ff-only origin/main`）
- 关联议题：[DNF-Server-86-Version #84](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/84)、只读归档原单 [DNF-JP-86-Server #455](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/455)、[旧 PR #466](https://github.com/Gloria-GK-406/DNF-JP-86-Server/pull/466)

## 静态与参照取证清单

### 证据源与哈希

| 产物 | 路径（只读引用） | SHA-256 |
| --- | --- | --- |
| A21 原版客户端 | `DNF.exe` | `1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD` |
| A21 RVA 内存镜像 | `ClientEvidence/dumps/dnf-dump-20260822-184128-028-16280/DNF-memory-rva.bin`（基址 `0x00400000`） | `9377C89C378751DD49D8B34DE71281B0885E3BEA6B2B00BA7859E30D9C2C0584` |
| A21 B1 完整镜像 | `ClientEvidence/binaries/DNF.unpacked-b1-full-e5a34bbf.exe` | `E5A34BBFCF5F7DA99A71CBE6C4A7D10DD8ED700C68059F2C7DDAFA3F141C0EE8` |
| dev PVF（`content:0.3.6-dev.1`） | `ClientStore/mounts/dev/content/Script.pvf` | `CEDE9FB09D57CD616235A96233E86DF3B7653A469F109CDE513535C3F28FE61A` |
| dev `dstr.dat` | `ClientStore/mounts/dev/content/dstr.dat` | `DA151F228267746221F13F598A388479266A8ABF21A0AB542E62753EB5DF43D7` |
| upstream PVF | `DNFClient-A21-upstream/Script.pvf` | `8FA275A3FC91B482D66A2DCD744ACF3D309BA95EADC23BBBB0C209E9C2DEDFD7` |
| upstream `dstr.dat` | `DNFClient-A21-upstream/dstr.dat` | `60E9857773831B341BAE0D490FCAEAF0AF184B9776717E2FCF293E1BC7F92F10` |
| 70 参照 `df_game_r` | `Research/1995chen-dnf/build/dnf_data/home/template/init/df_game_r` | `DD0AE672B1DCE3FF9C6C403BEAEC71B3EF666B14DEB567D4CAB0DA99D8711F9E` |
| 70 参照 `dbmw_guild` | `Research/1995chen-dnf/build/dnf_data/home/template/neople/dbmw_guild/df_dbmw_r` | `0979EF164615E5E3EAE006FDE74CA2A39A920367DAE6A143847DBC0A8D49A967` |

### 逐项核验结论

1. **RVA 镜像与 B1 完整镜像交叉比对**：`0x0110CE30`（76B）、`0x0248A3B0`（208B）、`0x0118F390`（145B）、`0x01130D41`（608B）、`0x019ED480`（410B）、`0x02596008`（32B）、`0x025AD62C`（38B）、`0x025A0650`（8,554B）共 8/8 段代码窗口逐字节完全一致。
2. **UI 入口可达性（`ClientStatic / Confirmed`）**：
   - `etc/popupmenu.etc`（dev 与 upstream 一致）声明 `34 设置头衔 guild 3`。
   - 城镇角色右键分派 `0x025950F0`（`0x02596BAC[0x22]=23 → 0x02596008`）与按名/公会名单分派 `0x025ACE50`（`0x025ADC94[0x22-8]=14 → 0x025AD62C`）保留 `case 0x22:`，均打开窗口 `0x130`；全 `.text` 48 处 `push 0x130` 无其他开窗路径；全二进制仅 `VA 0x0248A44A` 构包发送 `0x007D`。
   - 全客户端唯一公会右键菜单构造器 `VA 0x025A0650–0x025A27B9`（全部 3 处调用：`0x025A30EC` 本人、`0x025A3642` 同图角色、`0x025A717B` 名单/按名菜单；体内 0 处 `.vmp1` 调用）只插入 `0x1E, 0xBC, 0xBB, 0x20, 0x21, 0xB8, 0x23, 0x24, 0x1F, 0x25, 0xC8, 0x26, 0xBA`，**从未插入 `0x22`**；全 `.text` 181 处 `PopupMenu::AddItem`（`0x02598820`）、52 处 `0x02592E60`、52 处 `0x02598060` 及 `0x02580000–0x025C0000` 全部 `[esi+0xC4]` 追加均无 `0x22`。
3. **请求、回执、拒绝码与名单刷新（`ClientStatic / Confirmed`）**：
   - `0x007D` 请求写 `dstr(targetName)` + `dstr(titleText)`，空输入本地拦截（`0x129F` CN「请输入公会名称」/ JP「ギルド名を入力してください。」），非法字符拦截（`0x0462`）。
   - `0x007D` ACK（`0x0110CE30–0x0110CE7B`）不读正文：`ok != 0` 调 `0x019E9A60(1)` 立刻请求 `0x0043` 或 `0x008C`；`err == 1` 弹 `0x12A0`（CN「您不是公会长」/ JP「ギルドマスターのみ可能です。」）；`err == 2` 弹 `0x12A1`（CN「非连接中的公会成员」/ JP「接続されているギルドメンバーではありません。」）。
4. **名单字段与成员结构体（`ClientStatic / Confirmed`）**：
   - `0x0043`/`0x008C` 行解析（`0x01130D41–0x01130F9D`）与 `GuildMember`（`0x184` 字节）仅有 3 串：`+0x00` 角色名（上限 `0x1F`）、`+0x44` 个人备注（上限 `0x15`，默认 `0x0335`「无」，绘制于成员页第二页 `0x0079C79B` 与公会窗 `0x0248C761`，并由 `NOTI-0x00C5` `0x0118F390–0x0118F420` 实时回写）、`+0x164` 行尾串（上限 `0x1F`，仅经 `0x019ED480`→`0x0079CA0D` 以 `0xBD46`「代表角色\n%s」绘制悬停提示，空时回退代表角色 `+0x00`）。无第 4 称呼字段。
5. **70 官服、上游参照与既有抓包复核**：
   - 70 `df_game_r` `PacketDispatcher::PacketDispatcher`（`0x08590A2E`）未注册 `0x0080`（`GUILDMEMBER_NAMING`），仅残留 `Inter_MonitorGuildMemberNamingReply`（`0x084CC23C`）；`0x00E3` 注册 `Dispatcher_WriteGuildMemberMemo` 写 `guild_member.memo`（`dbmw_guild` 唯一文本列，`FunctionGuildMember::MakePacketGuildMembersInfo` 输出到第 2 串）。
   - `ServerS4A21` 与第三方 v3.3 均未实现 `0x007D`，只实现 `0x00E0` 个人备注。
   - 复扫 `ClientEvidence/traces` 全部日志与 JSONL，0 条 `0x007D` 或 `NOTI-0x00C5` 实帧。

## 隔离自动化验证

| 检查命令 | 结果 |
| --- | --- |
| `python -B Tool/ProjectReferences/check.py` | 通过（14 个生产项目、35 条直接引用白名单全部合法） |
| `python protocol/patterns/data/check-server-documentation-sync.py --repo-root .` | 基线既有 527 项解析器/旧表告警（与主干一致）；本次涉及的 `0x007D`、`NOTI-0x00C5`、`0x0043`、`0x008C` 及 `catalog.md` 新增链接均 0 新增告警 |
| `dotnet build Server/86JP.Server.slnx` | 通过（0 警告、0 错误） |
| `dotnet test Server/86JP.Server.slnx --no-build --filter Category=Unit` | **3,595 / 3,595 通过**（0 失败、0 跳过） |
| `dotnet test Server/tests/Dfo.Server.Persistence.Tests --no-build --filter FullyQualifiedName~GuildDomainTests` | **54 / 54 通过** |
| `dotnet test Server/tests/Dfo.Server.Protocol.Tests --no-build --filter "FullyQualifiedName~GuildRoster\|FullyQualifiedName~GuildManagement\|FullyQualifiedName~GuildInfo\|FullyQualifiedName~GuildRankAssignment"` | **24 / 24 通过** |
| `dotnet test Server/tests/Dfo.Server.Application.Tests --no-build --filter FullyQualifiedName~Guild` | **128 / 128 通过** |
| `dotnet test Server/tests/Dfo.Server.Host.Tests --no-build --filter FullyQualifiedName~GuildRepresentativeTcpTests`（只读 `dev` PVF，隔离动态端口与临时库） | **1 / 1 通过**（首次紧跟全量单元测试并发后遇单次 `Login` 401，独立复跑通过；未改动该用例与宿主代码） |

## 双端 A21 实机核验步骤

> 本步骤仅用于用户在隔离测试服与两台测试客户端（由 `ClientStore` 管理，勿改玩家库与客户端文件）上，亲自复核原版 A21 菜单确实不含「设置头衔」，并确认既有公会备注与代表角色投影无回归。

### 前置准备

1. 使用隔离测试库与隔离端口启动本分支构建的服务端（不复用线上或共享玩家库），准备两个已入同一公会的账号角色：
   - 客户端 A：公会会长（如 `Leader84`，职级 1）
   - 客户端 B：同公会普通成员（如 `Member84`，职级 4），两者均在线且同频道同城镇（如赫顿玛尔/暗黑城同一区域，保证彼此可见）。
2. 两端均打开公会面板（`;` 键）切至「公会成员」页。

### 核验顺序与预期

1. **核验公会名单右键菜单（会长 → 在线同会成员）**：
   - 在客户端 A 的「公会成员」列表中右键点击在线的 `Member84`。
   - **预期**：菜单可见「委任会长 / 管理者 / 优秀公会成员 / 普通公会成员 / 开除会员」等既有公会项，**不存在「设置头衔」（动作 34）**；与静态证据 `0x025A0650` 吻合。
2. **核验城镇角色右键菜单（会长 → 同图可见同会成员）**：
   - 在客户端 A 的城镇画面中直接右键点击身旁的 `Member84` 角色本体。
   - **预期**：右键菜单中同样**不存在「设置头衔」**。
3. **核验无权限角色对照（普通成员 → 会长 / 本人）**：
   - 在客户端 B 的「公会成员」列表及城镇中分别右键点击 `Leader84` 与自身。
   - **预期**：均不存在「设置头衔」；普通成员自身仍可见「脱离公会 / 设置代表角色」等既有菜单项。
4. **回归既有 `0x00E0` 个人备注与 `0x0329` 代表角色提示**：
   - 在客户端 B 打开「公会成员」第二页，编辑个人备注（例如输入 `Memo84Check`）并保存；在客户端 A 刷新/观察第二页备注列。
   - **预期**：客户端 A/B 第二页均显示 `Memo84Check`（对应 `0x0043`/`0x008C` DSTR #2 / `+0x44`）；鼠标悬停任意成员行时提示仍正确显示「代表角色\n<代表角色名>」（对应 DSTR #3 / `+0x164` 空值回退逻辑）。
5. **正常退出与重登回读**：
   - 两端走游戏内正常退出后重新登录进城，打开公会成员页。
   - **预期**：备注与代表角色展示保持持久化一致；整个过程未发出任何 `0x007D` 帧，服务端日志无异常。

### 原验收方案

- **若第 1–2 步确认原版 A21 菜单确无「设置头衔」**：建议按 `#403` 组队候补先例，维持不接入 `0x007D`，保留静态证据与协议记录后合入并关闭 `#84`。
- **若在任何原生入口发现可打开窗口 `0x130` 并发出 `0x007D` 的实机路径**：请保留双端抓包（`0x007D` 双向、`0x0043`/`0x008C` 前后快照与任何 `NOTI`）与截图，再据此补充实现。

## 2026-12-24 右键菜单实测

2026-12-24 A21 实机反馈（ClientVerified，限所见菜单）。用户在公会右键菜单看到设置副会长、优秀会员等职级操作，未看到「设置头衔」。0.4.2 的 etc/popupmenu.etc 仍有动作 34 的文字定义，与菜单构造器未添加此动作的静态结论相容。未分别确认名单和城镇角色两个入口。本次无完整收发帧记录，不能据此断言未发送 0x007D。

用户确认按原版 A21 菜单不可达处理。仅保留协议与证据记录，不改服务端、个人备注或代表角色字段。若后续发现原生入口及对应实帧，再重新评估。
