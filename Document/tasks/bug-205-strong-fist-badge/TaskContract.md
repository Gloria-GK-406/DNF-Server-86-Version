# 工作契约 · #205 白金徽章「强拳」女格斗家缺失排查与修复

任务来自 [Issue #205](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/205) 与派工会话。目标为核查线上 0.4.2 PVF 中两枚同名「白金徽章 [强拳]」（男格斗家 `10095021`、女格斗家 `10095082`）的实际获取渠道、性别职业映射、同名去重与使用路径，对证实的缺陷直接修复并补跑隔离自动化回归。

工作树分支 `t3/strong-fist-badge-audit`，初始已通过 `git merge --ff-only b1ed61fffe4c4cb66169b744a9186a9cf168dbd3` 对齐主干基线 `b1ed61f`。仓库与 `Document` 改动均限于当前独立工作树内；共享参照与 `ClientStore` 仅只读核查。

授权范围：静态/代码核查、缺陷修复、隔离自动化回归与本地提交。本轮不触碰线上、玩家库、共享运行环境、客户端或版本仓，不推送、不开 PR、不修改或关闭 Issue。

## 验收

| ID | 可观察条件 | 证据 |
| --- | --- | --- |
| AC1 | 完整核查 0.4.2 PVF 两枚强拳徽章的全部脚本引用、获取渠道（玩家后台、GM 后台、梦想白金徽章礼盒、合成/转换、时装分解、拍卖行）、性别职业映射及镶嵌路径，定位实证根因 | 已完成，见 [工作记录](Activity.md#核查结论与实证根因)。证实玩家自助后台按显示名称去重吞掉女格斗家 `10095082`，且静态悬浮说明未读取 `[enchant]` 属性与 `[skill levelup]` |
| AC2 | 玩家自助后台与 GM 分组检索搜索「强拳」时，男格斗家 `10095021` 与女格斗家 `10095082` 均保留为独立条目且标注职业；同职业/无职业差异的同名变体（如 `辅助装备任务完成券`、`白金徽章 [快速拔枪]` 同性别重复项）仍按等价组折叠 | 自验通过。单测 `ItemCatalogGroupingTests`、真实 0.4.2 PVF 集成测试 `ItemCatalogHttpTests` 与前端 `PlayerApp.test.tsx`、`PlayerPortalAdmin.test.tsx` 均通过 |
| AC3 | GM/玩家后台静态说明接口（`/tooltip`）正确展示徽章 `[enchant]` 静态属性与 `[skill levelup]` 职业/技能等级加成，并跳过嵌套 `[if]/[then]` 条件块 | 自验通过。`PvfItemTooltipSourceTests`（含真实 0.4.2 PVF 断言）与 `ItemCatalogHttpTests` HTTP 端到端断言通过 |
| AC4 | 游戏内渠道与使用路径回归：两款梦想白金徽章礼盒（`10007852`/`10008885`）、铂金合成池（`10095593`）、时装分解白金池、徽章栏落位（`AvatarEmblem`）及稀有装扮（`0x00C9`）/辅助装备（`0x0379`）S 孔镶嵌均覆盖 `10095082` | 自验通过。`EquipmentSocketTests.Real_pvf_strong_fist_emblems_appear_in_boxes_compound_disjoint_and_embed_in_s_sockets` 在 0.4.2 PVF 上通过 |
| AC5 | 架构守护、项目引用白名单、全量前端单测与构建全部通过；留存简短实机验收步骤待用户实测 | 自动化全部通过（见 [工作记录](Activity.md#自动化复查结果)）；A21 实机与浏览器手测待用户验收 |
