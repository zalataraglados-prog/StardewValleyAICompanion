# StardewAI 文档总目录

按用途找现行入口，按日期追历史。这里登记仓库内的文档和 `docs/` 中的随附证据。修改、移动、新增或交接时见 [文档编辑与交接规范](DOCUMENTATION_MAINTENANCE_CN.md)。

## 现行入口

| 要查什么 | 先看这里 |
| --- | --- |
| 今天的状态、当前在制项和接手位置 | [当前状态](CURRENT_STATUS_CN.md) · [当前工作](CURRENT_WORK_CN.md)，以有时间戳且有效的接续条目为准 |
| 两种引擎共用什么，何时各自开始 | [套件验收与执行顺序](LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-recovery-20261231) · [千问小模型自强化](LABORATORY_PREEXPERIMENT_PLAN_CN.md#qwen-self-study-20261231) |
| Teacher 到底修了什么、还差什么 | [八次同档实跑与修复复盘](TEACHER_REPAIR_REVIEW_20261231_CN.md) · [16 项清单](TEACHER_REPAIR_REVIEW_20261231_CN.md#findings) · [修复与验证顺序](LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-recovery-20261231) |
| 接手玩法纠错、复核同类、写 PR | [玩法纠错与交接](DOCUMENTATION_MAINTENANCE_CN.md#gameplay-review) · [下一次交付与风险](LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-first-review-20261231) · [练级示例](skill-experience-source-audit.md#xp-review-20261231) · [任务入口](../AGENTS.md) · [PR 模板](../.github/pull_request_template.md) |
| 近期开发怎样走到第一批正式数据 | [R2 开训前执行顺序](FORMAL_FULL_TRAINING_READINESS_CN.md#r2-开训前执行顺序) · [R2 四层验收](PRETRAINING_ACCEPTANCE_SCOPE_CORRECTION_CN.md#3-修正后的四层验收合同) |
| 二月工程静稳态、本体和可选增强范围 | [本体与拟人增强附属 Mod 的交付边界](COMPANION_PRODUCT_ROADMAP_CN.md#core-addon-20261212) · [语言接入须先试验](COMPANION_PRODUCT_ROADMAP_CN.md#language-experiments-20261213) |
| 远期产品阶段、架构边界与系统建设 | [产品路线图](COMPANION_PRODUCT_ROADMAP_CN.md) · [陪玩架构约束](FUTURE_COMPANION_ARCHITECTURE_CN.md) · [系统完成路线](FULL_SYSTEM_COMPLETION_PLAN_CN.md) |
| 游戏状态、字段与制品证据 | [权威知识字典](authoritative-knowledge-dictionary.md) · [字段字典](stardewai-full-handoff/field-dictionary.md) · [制品布局](knowledge-artifact-layout.md) · [版本锁](../knowledge-artifacts.lock.json) · [原生证据账本](stardewai-full-handoff/evidence.md) |
| 当前预实验计划、真人数据接续与已完成范围 | [研究流程与最近审计](LABORATORY_PREEXPERIMENT_PLAN_CN.md#decision-audit-20261220) · [实验室预实验计划](LABORATORY_PREEXPERIMENT_PLAN_CN.md) · [公开技术记录](../experiments/r2-lab-evidence/20261205/laboratory-plan-and-status.json) |
| 教师监督、数据和模型 | [Teacher／Student 合同](TEACHER_STUDENT_CONVERGENCE_CONTRACT_CN.md) · [独立成对监督](independent-teacher-pairwise-admission.md) · [Provider 要求](STUDENT_TEACHER_PROVIDER_INTERFACE_REQUIREMENTS_CN.md) |
| 动作能力的当前机器口径 | [版本目录说明](../catalogs/vanilla-1.6.15/README.md) · [动作实现对账](../catalogs/vanilla-1.6.15/action-implementation-reconciliation.json) · [能力注册表](../src/StardewAI.Contracts/Capabilities/OptionCapabilityRegistrySource.cs) |
| 原浇水owner、顺手拾取、观察来源及恢复 | [原维护入口](money-crop-watering-maintenance.md) · [按需原生观察与接线合同](native-watering-tool-metadata-observation.md) · [当前现场交接](current-production-snapshot-handoff.md) |
| 研发 AI 访问授权及 Claude / Anthropic 限制 | [核心与外围任务边界](DOCUMENTATION_MAINTENANCE_CN.md#ai-access-scope-614) · [研发 AI 访问限制](DOCUMENTATION_MAINTENANCE_CN.md#ai-access-policy-20261221) · [P0 #614](https://github.com/zalataraglados-prog/StardewValleyAICompanion/issues/614) |
| 怎么修改文档或移交工作 | [文档编辑与交接规范](DOCUMENTATION_MAINTENANCE_CN.md) |

事实和流程分别按来源查。代码、同版本机器报告和原生工件用于核实实现与结果。当前状态和当前工作用于找运行事实和施工接续。R2、正式准入及产品路线合同用于确定各自范围内的规则。旧 `SHORT_HANDOFF`、审计、根目录证据账本及实验室初始说明用于历史追溯。总目录中的日期只用于导航。遇到冲突时，先核对原文件的适用范围和失效注释。

## 关键时间关系

- **2026-12-31T04:01:55+08:00 共用套件优先（合入后生效）。** [现行计划](LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-recovery-20261231)取代原五步排期。跨图、录制和恢复提前独立验收，Teacher 与千问分别考核。原案例、暂停及正式训练条件保留。

- **2026-12-31T01:40:43+08:00 玩法纠错接入任务与交付（合入后生效）。** [交接规范](DOCUMENTATION_MAINTENANCE_CN.md#gameplay-review)落实原研究方法。[练级来源审计](skill-experience-source-audit.md#xp-review-20261231)撤回未遗漏机制的结论，保留已核实的单项结果。[实验室计划](LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-first-review-20261231)细化已有五步的交付和重估时机，不改变产品目标或训练准入。

- **2026-12-31T01:04:50+08:00 Teacher 修复复盘与工作顺序（文档合入后生效）。** [修复报告](TEACHER_REPAIR_REVIEW_20261231_CN.md)区分主线、分支、历史实跑和离线对照。[计划顶部](LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-recovery-20261231)接替旧短讯中的即时接续顺序，保留第 4.12 节方法、训练条件和所有旧结论的原适用范围。

- **2026-12-29T21:21:03+08:00 途经当前地图的问候（合入后生效）。** [第 4.182 节补记](LABORATORY_PREEXPERIMENT_PLAN_CN.md#outbound-talk-transit-20261229) 补充途经当前地图的复核范围和返家预算对照。
- **2026-12-30T17:52:54+08:00 到箱旁重新核对物品再转移（合入后生效）。** [第 4.220 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-transfer-20261230) 补录普通物品转移的出发、到达核对以及拒绝后的处理。
- **2026-12-30T17:23:26+08:00 社交出发前利用已知的等候时间（合入后生效）。** [第 4.219 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#social-gate-20261230) 补录社交出行、限时本地工作和途中重新观察的验证边界。
- **2026-12-30T16:55:46+08:00 当天无剩余交易时复核种植机会（合入后生效）。** [第 4.218 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#income-replan-20261230) 补录当日售卖排除与农务接手的界限、两次实机原帧的对照及未验部分。
- **2026-12-30T17:13:54+08:00 农务复核补验（合入后生效）。** [第 4.218 节补记](LABORATORY_PREEXPERIMENT_PLAN_CN.md#income-retry-20261230) 修正同帧连续改选时的遗漏，分列原帧重放与未跨日的实机结果。
- **2026-12-30T16:31:58+08:00 按当天仍可执行的工作判断是否为图鉴出货（合入后生效）。** [第 4.217 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#sale-choice-20261230) 补录同日历史影响首件出货的原因、去掉历史的对照及第 15 轮旧断言的适用范围。
- **2026-12-30T16:10:03+08:00 用沿途节日通行时间检查人物日程（合入后生效）。** [第 4.216 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#contact-window-20261230) 补录节日入口、已知离场和滚动等待的同帧检查。
- **2026-12-30T16:02:02+08:00 按实际单项存货比较附近可叠放的工作（合入后生效）。** [第 4.215 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#stack-work-20261230) 修正仅按候选上限和过滤前名次判断是否比较的限制。
- **2026-12-30T15:38:25+08:00 满包徒手收获被拒后按状态重新判断（合入后生效）。** [第 4.214 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#grab-retry-20261230) 记录收获预检、真实拒绝与暂缓重试的边界。
- **2026-12-30T15:34:18+08:00 按同一项清障工作的最低掉落核对两格收纳空间（合入后生效）。** [第 4.213 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#yield-capacity-20261230) 记录满包退回、两格对照、实际转移与掉落入包的区别。
- **2026-12-30T15:52:14+08:00 收纳补验（合入后生效）。** [第 4.213 节补记](LABORATORY_PREEXPERIMENT_PLAN_CN.md#yield-capacity-merge-20261230) 修订先截取候选再查空格的判断，补录春十三独立结算。
- **2026-12-30T15:15:49+08:00 睡前核对屋外成熟作物并到场重排（合入后生效）。** [第 4.212 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#field-exit-20261230) 补记同档晨间出门、到场收获及春十四独立结算，不扩大到全日策略验收。
- **2026-12-30T15:03:00+08:00 农场到达后重新比较已成熟的普通作物（合入后生效）。** [第 4.211 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#ripe-harvest-20261230) 补记到场后的收获候选、背包对照及实际验收范围。
- **2026-12-30T14:37:48+08:00 有人挡路时先走完当前转角（合入后生效）。** [第 4.210 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#occupied-turn-20261230) 补入占用转角的复验结果及证据边界。
- **2026-12-30T14:24:06+08:00 等门时识别没有固定编号的日常委托（合入后生效）。** [第 4.209 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#daily-wait-20261230) 补记等门复核的日常委托身份、两天门前原帧及反例。
- **2026-12-30T14:17:06+08:00 满包存货时保留下一份掉落需要的堆叠空间（合入后生效）。** [第 4.208 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#yield-room-20261230) 补记背包余量、树种禁售边界和同帧掉落对照。
- **2026-12-30T13:52:36+08:00 按返程可做的工作判断满包存货顺序（合入后生效）。** [第 4.207 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#return-slot-20261230) 记录满包返程时的排序范围、原帧回放和箱边复验边界。
- **2026-12-30T13:42:04+08:00 联合种植首次托管前逐批核对种子和采购资金（合入后生效）。** [第 4.206 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#joint-entry-20261230) 记录联合托管的首次校验、独立请求拦截和单批选择边界。
- **2026-12-30T13:21:47+08:00 满包返程时先比较可叠放的就近工作（合入后生效）。** [第 4.205 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#stack-return-20261230) 补记返程原帧复算、箱边对照和春十树液存货的时间冲突。
- **2026-12-30T13:17:15+08:00 出发前按原定拜访核算沿路采集（合入后生效）。** [第 4.204 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#visit-forage-20261230) 区分原局路线、同一人物的行程估计和实际入包。
- **2026-12-30T12:40:25+08:00 满包出门前先核对存货与原定拜访（合入后生效）。** [第 4.203 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#full-bag-before-visit-20261230) 区分出发前可知的空格、到站后才记录的采集物和实际拾取。补记春八过夜。
  [2026-12-30T12:56:10+08:00 补正](LABORATORY_PREEXPERIMENT_PLAN_CN.md#special-order-deposit-20261230) 按物品标签保留特别订单所需的随身材料，补记春九改访实跑。
- **2026-12-30T12:10:01+08:00 普通问候到门太早时，重新比较已开门的目标（合入后生效）。** [第 4.202 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#ordinary-door-wait-20261230) 补第 4.152 节普通问候的适用范围，记录春七实跑和三帧独立对照。
- **2026-12-30T12:05:04+08:00 做箱子和放箱子时自动拾取后继续核对剩余掉落（合入后生效）。** [第 4.201 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#storage-pickup-continuity-20261230) 接续第 4.197 节，区分自动拾取、剩余目标、实际接收与过门核验。
- **2026-12-30T11:50:49+08:00 剧情退场落地后再确认，移动起步前核对地图（合入后生效）。** [第 4.200 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#event-exit-warp-20261230) 接续第 4.199 节，补充退场时间线、移动边界和次晨读档。
- **2026-12-30T11:24:29+08:00 从巫师邀请接到社区中心的识读任务（合入后生效）。** [第 4.199 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#wizard-visit-route-20261230) 补第 4.198 节开信验收，区分任务路线、门禁和事件 112 结果。
- **2026-12-30T10:32:23+08:00 出门前按投递顺序处理挡住任务信的通知（合入后生效）。** [第 4.198 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#delivered-quest-mail-20261230) 春五封存、春六挡信、地点任务和原行程复核。
  [2026-12-30T12:27:23+08:00 补正](LABORATORY_PREEXPERIMENT_PLAN_CN.md#mailbox-summary-order-20261230) 只用原生队列定先后，排序清单核对成员。
- **2026-12-30T10:07:04+08:00 返家途中提前捡到物品后再看附近余量（合入后生效）。** [第 4.197 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-nearby-remainder-20261230) 首日托管余量、同门短绕与跨图拒绝边界。
- **2026-12-30T10:05:27+08:00 读完首张纸条后恢复行动（合入后生效）。** [第 4.196 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#first-note-control-return-20261230) 承接开门证据，区分读纸条、窗口退出、巫师来信待投递与到信。
- **2026-12-30T09:42:48+08:00 春五社区中心开门时段与入口（合入后生效）。** [第 4.195 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#community-center-opening-window-20261230) 社区中心首次开门的原局、七处对照和春五实跑，单列剧情回执与读信边界。
- **2026-12-30T09:12:57+08:00 返程时区分同一格里的前后两批物资（合入后生效）。** [第 4.194 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#homebound-restocked-deposit-20261230) 接续第 4.193 节，核对沿途拾取、同格补货、提前回屋的原因与新旧指令。
- **2026-12-30T08:43:19+08:00 满包时比较常用配料和同堆掉落（合入后生效）。** [第 4.193 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#homebound-craft-input-deposit-20261230) 接续第 4.191 节，记录春四存箱实测、第二次满包的原因和保留拾取顺序的对照。
- **2026-12-30T08:10:20+08:00 托管回家前复核沿途未拾取的旧掉落（合入后生效）。** [第 4.192 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-return-earlier-drops-20261230) 接续第 4.190 节。托管过门与第 4.191 节普通存箱分开验收，均不改旧账。
- **2026-12-30T08:08:47+08:00 回程存箱遇到整堆增加时重算一次（合入后生效）。** [第 4.191 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#homebound-deposit-growth-20261230) 接续第 4.178、4.190 节。区分同一笔转移的重新编译与旧指令失效后的新决策。
- **2026-12-30T07:33:21+08:00 北口清障、进门时自动拾取与雨天首钓（合入后生效）。** [第 4.190 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#native-home-and-cast-20261230) 更新第 4.189 节的现场结果。区分进门与存档，分列第 4.186、4.187 节功能的实跑结果。
- **2026-12-29T23:52:20+08:00 托管返家前先复核单处可清障碍（合入后生效）。** [第 4.189 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#home-route-clearance-20261229) 增加两份农场入口原件、重绑定和禁用条件。
- **2026-12-29T23:46:31+08:00 满包收获先复核整叠存箱和生产留存（合入后生效）。** [第 4.188 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#harvest-bag-deposit-20261229) 附六个春日的库存对照及满包收获前后重放。
- **2026-12-29T23:00:34+08:00 错过店内拜访后复核同路的见面剧情（合入后生效）。** [第 4.187 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#entry-event-window-20261229) 补记原生剧情与普通问候的先后关系、春 2 结算和改线重放。
- **2026-12-29T22:28:57+08:00 首钓经验与抵达钓位后的抛竿（合入后生效）。** [第 4.186 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#tutorial-fish-experience-20261229) 补记春 2 原局结算、教程鱼兜底和抵达后复核。
- **2026-12-29T21:55:33+08:00 春 2 先存箱再领竿的实跑结果（合入后生效）。** [第 4.185 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#first-storage-tool-native-20261229) 补录同一晨档的两次领竿前后状态、16 个执行回执和实跑范围。
- **2026-12-29T21:42:35+08:00 领工具前的首箱准备与可选拜访一起算（合入后生效）。** [第 4.184 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#first-storage-tool-trip-20261229) 补入首箱各步与同路领工具、临时改访、掉落拾取的关系。
- **2026-12-29T21:26:12+08:00 途中重算不能重新领一笔移动距离（合入后生效）。** [第 4.183 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#shared-walk-limit-20261229) 收录移动实际格数、跨图样本缺口与重算余量的验证边界。
- **2026-12-29T21:08:12+08:00 长距离问候走到半程再看居民位置（合入后生效）。** [第 4.182 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#outbound-talk-review-20261229) 记录两次追赶的逐格轨迹、普通问候的重编条件及实机待验项。
- **2026-12-29T20:39:58+08:00 领工具前在箱边比较作业需用的空格（合入后生效）。** [第 4.181 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#entry-work-slot-20261229) 记录原始选线、入包次序、可选问候的时间比较和新队列的验收范围。
- **2026-12-29T20:12:06+08:00 走位偏离后先检查下一格能否直接走到（合入后生效）。** [第 4.180 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#displaced-walk-replan-20261229) 分开记录失步、相邻受阻和最终问候，保留门的回执顺序。
- **2026-12-29T20:00:18+08:00 制箱请求带齐箱型、容量和用途（合入后生效）。** [第 4.179 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#storage-craft-request-20261229) 区分制作、放置和入箱。补录两次木材入包与过门对照。
- **2026-12-29T19:52:05+08:00 到箱旁按实际库存重新编译已选转移（合入后生效）。** [第 4.178 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#transfer-arrival-recompile-20261229) 保留原命令被拒的对照，区分走到箱旁、发出转移和实际入箱。
- **2026-12-29T19:40:48+08:00 跨过外出和返回时重新核对拜访目的地（合入后生效）。** [第 4.177 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#return-window-room-access-20261229) 区分已返回、能否见面与实际抵达。记录春 2 日跨夜结果。
- **2026-12-29T19:31:40+08:00 找回任务栏中没有原生编号的已接委托（合入后生效）。** [第 4.176 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#daily-quest-log-identity-20261229) 记录四类委托的身份规则、重复行拒绝与两帧重放。
- **2026-12-29T19:14:30+08:00 返家时保留能腾出背包空格的整堆存入（合入后生效）。** [第 4.175 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#return-stack-deposit-20261229) 区分存物排序、返家筛选、重绑与原生转移。
- **2026-12-29T19:02:57+08:00 居民已到锁门内的日程停点，按本次抵达时间判断（合入后生效）。** [第 4.174 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#locked-contact-window-20261229) 区分进图、可接触、问候成功和日程改选。补记春 2 日完整录制和求助板接单。
- **2026-12-29T18:50:07+08:00 进图会自动领物时，先核对背包空位（合入后生效）。** [第 4.173 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#entry-gift-inventory-20261229) 区分放箱、入包、任务移除、原帧重编与真正改道。
- **2026-12-29T18:38:22+08:00 放箱前用当前角色和实物检查相邻四格（合入后生效）。** [第 4.172 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#adjacent-storage-probe-20261229) 区分静态可放、当前可放、受控重编与真正放置。
- **2026-12-29T18:25:06+08:00 制作刚好用尽一堆木材时，放箱前核对真实出口（合入后生效）。** [第 4.171 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#first-chest-boundary-exit-20261229) 核对制作、放下、存入及后续剧情四个不同结果。
- **2026-12-29T18:16:39+08:00 原地等待期间有人让开求助板，复查委托与站位（合入后生效）。** [第 4.170 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#control-wait-quest-stand-20261229) 补充春 8 日实跑及等待单步、尾段与到家验收的边界。
- **2026-12-29T18:00:40+08:00 首箱还差一份材料时，出门前检查最后一格（合入后生效）。** [第 4.169 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#first-storage-before-visit-20261229) 区分出发前的预防、满包后的恢复和相遇站位实跑。
- **2026-12-29T17:31:32+08:00 选定求助板委托后，走到板前还要接单（合入后生效）。** [第 4.168 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#daily-board-trip-20261229) 区分原始白跑、同一观察重编、另一天原生开板接单与任务交付。
- **2026-12-29T17:17:26+08:00 同样近的两格，给迎面走来的居民让一步（合入后生效）。** [第 4.167 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#incoming-social-stand-20261229) 记录两次相反实跑和相同队列重编对照。仅以当前一格行程打破平局。
- **2026-12-29T17:04:17+08:00 给移动中的居民打招呼，先比较两种走法（合入后生效）。** [第 4.166 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#ordinary-scheduled-walk-20261229) 普通首段与托管站位共用筛选与编译，分开验证原实跑、重放路程和实测收益。
- **2026-12-29T16:48:43+08:00 普通拾取原地收尾，避免把同一堆的余料算进过门（合入后生效）。** [第 4.165 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#finish-native-pickup-20261229) 区分已经在飞的同组余料、需再次选路的地面掉落与过门时的库存核验。
- **2026-12-29T16:45:45+08:00 托管返家时为首箱留一格，放置前重新核对家门（合入后生效）。** [第 4.164 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-return-first-chest-20261229) 区分普通返家、托管派发、实物入包与成功放置。
- **2026-12-29T16:23:02+08:00 按预计抵达时刻检查居民房门，实见走出后恢复比较（合入后生效）。** [第 4.163 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#contact-room-departure-20261229) 比较到达与下一次移动的时间，区分行程恢复、实际接触、移动目标失效及重试。
- **2026-12-29T16:07:08+08:00 返家前保留首个普通箱的制作候选（合入后生效）。** [第 4.162 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#homebound-first-chest-slot-20261229) 区分原决策帧、普通返家重放和实际物品变化。补记春 4 日结束与春 5 日过图。
- **2026-12-29T15:39:23+08:00 跨图中转先核对落点能否通向下一处出口（合入后生效）。** [第 4.161 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#static-connector-transfer-regions-20261229) 对照后山上下层、同图多个入口、边界出口及通路恢复，保留首版没有拦住折返的实测。
- **2026-12-29T15:23:29+08:00 跨图候选比较已知全程，逐段执行（合入后生效）。** [第 4.160 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quoted-connector-trip-ranking-20261229) 保留公交站同一状态下的首段与全程对照、原路往返和新副本的实际轨迹，区分报价与可达性。
- **2026-12-29T15:26:26+08:00 第 4.160 节证据范围更正。** [出发前已具备可走格](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quoted-connector-trip-ranking-20261229) 后山 519 格与进图逐格对照一致，问题在选路没有读取这份证据。
- **2026-12-29T14:58:37+08:00 普通返家前的最后一次拾取不依赖下一项工作（合入后生效）。** [第 4.159 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#last-leg-pickup-on-empty-plan-20261229) 区分没有工作、没有资格比较和其他工作已排定三种情况。保留原始过门记录，单独列出新计划与第三天实际结果。
- **2026-12-29T14:46:01+08:00 托管返家前复查沿途尚未收完的掉落（合入后生效）。** [第 4.158 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-homeward-remaining-drops-20261229) 把已验收的单次拾取与剩余物品分开。只有连续作业、守恒、地面余量下降且能向家推进时才允许重新报价。
- **2026-12-29T15:17:33+08:00 同组多格补正（合入后生效）。** [第 4.158 节补记](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-homeward-remaining-drops-20261229) 补记同堆多格筛选顺序、双向排列反例与回归。
- **2026-12-29T14:29:38+08:00 拾取后遇到执行器暂停，返家前仍需复查附近工作（合入后生效）。** [第 4.157 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#verified-idle-pause-return-20261229) 补充第 4.156 节的返家复查范围，区分执行器自己的短暂停顿和实际经过时间、开启菜单或库存变化。
- **2026-12-29T14:05:36+08:00 砍完树只刷新地形移速时重新检查真实掉落（合入后生效）。** [第 4.156 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#fieldwork-speed-refresh-20261229) 把返家前的作业复查与掉落归属放在同一个观察条件下，保留时刻变化、背包变化和身份不符时的拒绝。
- **2026-12-29T14:15:38+08:00 补记（合入后生效）。** [第 4.156 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#fieldwork-speed-refresh-20261229) 增补实跑、过夜、拾取与走路时库存变化的证据边界。
- **2026-12-29T14:05:19+08:00 入室前检查两处交谈位置是否都隔在锁门后（合入后生效）。** [第 4.155 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#closed-friendship-entry-20261229) 区分能进入地图和能走到交谈位置，记录原件、受控重排和桥读取各自能验证的范围。
- **2026-12-29T14:11:31+08:00 补记（合入后生效）。** [第 4.155 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#closed-friendship-entry-20261229) 增补同局完成介绍任务与实际好感变化的分步回执。
- **2026-12-29T14:04:27+08:00 首次动用留料前，用执行时的标准比较本地工作（合入后生效）。** [第 4.154 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#unbound-local-work-before-shipping-20261229) 补充第 4.150 节以外的已读信场景，分别核对候选范围和首笔交易的时机。
- **2026-12-29T14:02:20+08:00 放箱后再度满包返场，重看一次当下日程（合入后生效）。** [第 4.153 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#return-to-confirmed-storage-20261229) 接续第 4.148 节放箱后的恢复，补充再次离场并满包返回的情况。
- **2026-12-29T14:09:49+08:00 补正（合入后生效）。** [第 4.153 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#return-to-confirmed-storage-20261229) 补记多段返程的判据与中断条件。
- **2026-12-29T13:39:09+08:00 补正（合入后生效）。** [第 4.152 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#door-wait-shared-event-20261229) 增补等门复查的编译范围、失效原因和验证记录。
- **2026-12-29T13:20:52+08:00 门前等待前复查介绍任务与同路事件（合入后生效）。** [第 4.152 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#door-wait-shared-event-20261229) 接续第 4.149 节的晨间任务信，补上跨图、剧情、问候和稍后回访的各步证据。
- **2026-12-29T13:01:46+08:00 托管返家前核对最后一笔掉落，复核首日种子账（合入后生效）。** [第 4.151 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-last-local-drop-20261229) 接续返家收工和托管留证。区分原生动作确认、托管接纳与独立重编译，记录现货种子如何进入单作物选择。
- **2026-12-29T12:40:14+08:00 有结算余地时先接本地事件任务，保留首次出货用料（合入后生效）。** [第 4.150 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#local-quest-before-protected-shipping-20261229) 接续第 4.148、4.149 节。补记实机过夜、信件接取与保留材料对照，不把暂缓出货记成已入库。
- **2026-12-29T12:04:14+08:00 交友出门前检查本地事件任务信（合入后生效）。** [第 4.149 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quest-mail-before-visit-20261229) 接续第 4.147、4.148 节。区分信件排位、交友主任务、走到信箱和原生开信。
- **2026-12-29T11:44:02+08:00 放箱后按同一时刻的实况恢复日程（合入后生效）。** [第 4.148 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#same-tick-after-placement-20261229) 补记第 4.147 节实机放箱，修订第 4.142 节所涉放置后状态一致性的判定。
- **2026-12-29T11:00:20+08:00 返家时按当前地图放箱，按剩余可选项确定首位（合入后生效）。** [第 4.147 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#current-placement-map-20261229) 接续第 4.146 节，区分原局回执、放置候选、计划和执行队列。
- **2026-12-29T10:37:39+08:00 入户前只复查一项可独立完成的当地工作（合入后生效）。** [第 4.146 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-home-review-20261229) 接续第 4.142、4.144 节，复查托管返家与普通返家的候选范围。
- **2026-12-29T10:17:55+08:00 在日程交替时复查人物，核对求助板的开关和赛车入口（合入后生效）。** [第 4.145 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#departure-window-20261229) 接续第 4.140、4.143、4.144 节，分开记录到点未迈步、求助板编译和赛车任务入口。
- **2026-12-29T09:51:37+08:00 保留返家工作依据（合入后生效）。** [第 4.144 节返家补记](LABORATORY_PREEXPERIMENT_PLAN_CN.md#storage-output-slot-return-20261229) 补充原帧返家复查与缺少作业依据的反例。
- **2026-12-29T09:21:06+08:00 只剩一格时为制箱保留成品空间（合入后生效）。** [第 4.144 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#storage-output-slot-20261229) 续第 4.143 节。记录保护出售、在手配料、成品空间的区别和原帧重放。
- **2026-12-29T08:45:11+08:00 问候路上先接近定时门，入格后仍检查人物碰撞（合入后生效）。** [第 4.143 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#approach-and-center-20261229) 续第 4.142 节，区分开门前移动、进门与交谈，以及进入目标格和实际居中。
- **2026-12-29T08:24:39+08:00 返家前重查手头工作和整批收获所需的空间（合入后生效）。** [第 4.142 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#return-capacity-20261229) 续第 4.141 节，拆分整批容量、末段复核、放箱回执及恢复日程。
- **2026-12-29T07:46:02+08:00 自动放箱只选能用的普通木箱（合入后生效）。** [第 4.141 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#usable-chest-20261229) 续第 4.140 节，区分放置成功、物理容量与可用容量。
- **2026-12-29T07:23:27+08:00 门内人物正在走向公共区域时复查一次（合入后生效）。** [第 4.140 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#active-room-exit-20261229) 续第 4.139 节，补记春 2 日到次晨读回、仍在移动的问候对象及等待范围。
- **2026-12-29T07:07:41+08:00 普通村民挡在脚边时保留原生推挤（合入后生效）。** [第 4.139 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#villager-push-20261229) 续第 4.138 节。核对原始方向输入、下一步碰撞及同晨档对照。
- **2026-12-29T06:51:19+08:00 普通交谈结算、好感门禁和未出发的托管行程（合入后生效）。** [第 4.138 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#dialogue-and-locked-room-20261229) 续第 4.137 节。两份独立晨档对照，修正交谈跨候选误拒、门禁等待和未出发的托管行程。
- **2026-12-29T06:25:23+08:00 复浇实测、问候改期和作业后的拾取（合入后生效）。** [第 4.137 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#field-drop-and-greeting-20261229) 补充第 4.136 节实机浇水，修正当天排除问候和独立作业漏查掉落的条件。
- **2026-12-29T06:02:59+08:00 就地拾取按实测路径计时，跨图经过农田时复核浇水（合入后生效）。** [第 4.136 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#pickup-and-arrival-maintenance-20261229) 收录拾取报价对照、独立晨档路过农场漏检、目标保留及两组回归。
- **2026-12-29T05:41:35+08:00 普通内门通行与晚间返家派发（合入后生效）。** [第 4.135 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#interior-and-home-route-20261229) 补入春 2 日活动室开关门对照、返家与普通跨图的同路段对照及续跑止点。
- **2026-12-29T05:09:03+08:00 同图拾取与问候的选择复核（合入后生效）。** [第 4.134 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#same-map-review-20261229) 补充同组可达碎块、同图等候与离店前重算，区分新队列和实机成果。
- **2026-12-29T04:44:01+08:00 返家最后一段复核同图工作（合入后生效）。** [第 4.133 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#homebound-work-20261229) 追加返家最后一段与五处原件复验，限定第 4.114 节途中不重选的范围。
- **2026-12-29T03:46:59+08:00 空闲暂停后的新请求等原生更新再派发（合入后生效）。** [第 4.132 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#idle-release-check-20261229) 记录开店同刻误派发的时序、剧情对照、同一晨档实测及独立的就绪探测测试。
- **2026-12-29T03:20:37+08:00 同图已有旧掉落时仍检查新拾取机会（合入后生效）。** [第 4.131 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#existing-pile-pickup-20261229) 记录旧堆、新落点及同时入包的对照，保留对来源和库存的限制。
- **2026-12-29T03:00:18+08:00 返家过图时区分临时站位与真实委托变更（合入后生效）。** [第 4.130 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quest-access-stands-20261229) 记录公告板临时站位的原件对照和同类交互点的受控检查。
- **2026-12-29T02:39:56+08:00 普通问候进店前按日程余量复查掉落（合入后生效）。** [第 4.129 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#greeting-door-drops-20261229) 记录实机进出店和漏捡、营业时间单项对照、往返余量边界及验证范围。
- **2026-12-29T00:56:13+08:00 同一个人的普通问候和介绍任务共用一次安排（合入后生效）。** [第 4.128 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#shared-greeting-20261229) 承接第 4.125、4.127 节，明确重复问候的处理范围和真实任务验收边界。
- **2026-12-29T00:49:03+08:00 核对跨门时的服务地点与持久资源（合入后生效）。** [第 4.127 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#route-service-visit-20261229) 承接第 4.124 节，记录服务地点、可办理状态与资源变化的核验范围。
- **2026-12-28T22:51:13+08:00 砍树等作业结束后复查新掉落（合入后生效）。** [第 4.126 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#local-drop-review-20261228) 承接第 4.124、4.125 节，记录作业后掉落、背包变化及一次拾取的适用条件。
- **2026-12-28T22:47:01+08:00 人物换地点停稳后重新评估未完成的问候（合入后生效）。** [第 4.125 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#settled-contact-recheck-20261228) 承接第 4.121、4.124 节，区分原地接近失败和另一个地点的新问候机会。
- **2026-12-28T22:31:22+08:00 过镇长家的门时核对账本位置和钱包状态（合入后生效）。** [第 4.124 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#manor-ledger-route-20261228) 承接第 4.121 至 4.123 节，记录过门时账本服务状态的变化和路线复验范围。
- **2026-12-28T22:05:40+08:00 恢复旧计划时保留已放下的行程（合入后生效）。** [第 4.123 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#retained-route-release-20261228) 承接第 4.120、4.122 节，区分真实返程与行程释放的保存、恢复。

- **2026-12-28T21:49:22+08:00 区分过图等待与实际返程（合入后生效）。** [第 4.122 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#return-progress-20261228) 补充第 4.120、4.121 节的实机结果，限定开始返程的判断，分别记录过图、等待和重选。

- **2026-12-28T20:33:21+08:00 在同图行程终点旁等候走动中的人物（合入后生效）。** [第 4.121 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-scheduled-stand-20261228) 补充第 4.118–4.120 节。首次选站、到站核验、普通对白收尾及错过跨图日程各有独立证据。

- **2026-12-28T20:15:32+08:00 跨图途中错过日程后重新选路（合入后生效）。** [第 4.120 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-route-window-20261228) 第 4.119 节的交谈收尾已实测。新增记录区分途中放弃本趟、问候完成和全天不可用。

- **2026-12-28T18:55:54+08:00 托管交谈后先处理当前对白（合入后生效）。** [第 4.119 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-contact-dialogue-20261228) 接续第 4.116–4.118 节，分别记录已得问候进度、对白收尾和暂停任务的恢复条件。

- **2026-12-28T18:12:23+08:00 交互命令保留原目标和等待记录（合入后生效）。** [第 4.118 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-terminal-contact-20261228) 补充第 4.116、4.117 节的交互后校验，限定严格判定与一般完成路径各自的结论。

- **2026-12-28T17:51:55+08:00 连续等待时重新安排同一任务的交谈（合入后生效）。** [第 4.117 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-social-wait-20261228) 接续第 4.116 节，解释何时保留一次短等、何时可以另排交谈以及如何找回原任务。

- **2026-12-28T17:30:23+08:00 托管日程到站后复核交互对象（合入后生效）。** [第 4.116 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-contact-arrival-20261228) 接续第 4.115 节的社交路线实测，区分到达、交谈和单独重编的证据。

- **2026-12-28T16:27:35+08:00 联合日程保留主目标与采购用途（合入后生效）。** [第 4.115 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-work-priority-20261228) 接续第 4.113、4.114 节，说明如何同时保留必浇地块和主目标，以及如何处理旧版已选的无用途路线。

- **2026-12-28T16:14:49+08:00 农务结束后复核当日安排（合入后生效）。** [第 4.114 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-day-close-20261228) 沿用第 4.113 节中旧版实跑的出货后、进屋后两份状态，分别验证收工决策。两份重算不能接在修后留料轨迹上。

- **2026-12-28T15:58:42+08:00 联合日程留料和旧交易复核（合入后生效）。** [第 4.113 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#managed-joint-stock-20261228) 第 4.22 节的原料预算扩展到托管种植与其他任务混排的场景。第 4.112 节记录的当时实跑已结束，首日行为仍有待验证项。

- **2026-12-28T15:18:38+08:00 七类托管动作的重复校验（合入后生效）。** [第 4.112 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#installed-support-guards-20261228) 沿用第 4.110 节的检查边界，扩展到同一入口安装的其余七类结果。第 4.111 节的购买等待和未完成目标保留规则不变。

- **2026-12-28T14:48:08+08:00 购种途中一次动作上限下的等待进度（合入后生效）。** [第 4.111 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#purchase-wait-cap-20261228) 接续第 4.109 节的动作上限。已完成的领取和未完成的采购分别处理。第 4.110 节的同步去重仍有效。

- **2026-12-28T14:19:10+08:00 减少锄地和清障验收中的重复读取（合入后生效）。** [第 4.110 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#site-evidence-recheck-20261228) 复用第 4.108 节记录的原生样本，区分相邻调用中的重复验证和必须跨阶段保留的独立检查。第 4.109 节的行动上限与恢复规则仍有效。

- **2026-12-28T11:36:51+08:00 达到动作上限后保留完成状态（合入后生效）。** [第 4.109 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#completed-at-limit-20261228) 接续第 4.108 节开局现场。解释已领取礼包仍留在待办中的原因，保留停因和所有未决工作。

- **2026-12-28T11:07:28+08:00 领到物品后再选可选行程（合入后生效）。** [第 4.108 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#starter-gift-departure-20261228) 补记第 4.107 节的六格浇水实测。日程重放已修正领奖后沿用旧目的地的问题，农场入口的布局只用于入口当时的判断。

- **2026-12-28T10:09:36+08:00 浇水时核对首次装备水壶（合入后生效）。** [第 4.107 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#watering-equip-20261228) 接续第 4.106 节柜台实测，补记首次换到水壶的原生动作。旧记录缺失的操作仍不能追认。

- **2026-12-28T09:23:31+08:00 同一笔购种只在末笔关店（合入后生效）。** [第 4.106 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#seed-counter-20261228) 接续第 4.105 节，补充第 4.88 节未覆盖的同一承诺跨轮采购。记录出门前的同帧决策对照。

- **2026-12-28T09:03:22+08:00 浇水期间的拾取与邮件（合入后生效）。** [第 4.105 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#watering-pickup-20261228) 接续第 4.104 节。补充[浇水维护说明](money-crop-watering-maintenance.md)，保留未开启记录的历史判据。

- **2026-12-28T05:20:38+08:00 社交可达性与连续播种（合入后生效）。** [第 4.104 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#social-seed-boundary-20261228) 接续第 4.103 节。修订社交路线入口判定、空槽投影与连续播种的账本查询。

- **2026-12-28T05:04:44+08:00 博物馆捐赠、公会与精通领奖（合入后生效）。** [第 4.103 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#museum-guild-mastery-20261228) 接续第 4.102 节。区分博物馆落点与关窗结算，补充公会和精通点击前的核验。

- **2026-12-28T04:11:08+08:00 飞镖领奖对话与娱乐场本局操作（合入后生效）。** [第 4.102 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#darts-casino-session-20261228) 接续第 4.101 节。记录领奖对话与开局时点，区分正常输局和另一局接管。

- **2026-12-28T04:04:23+08:00 翻修、巫师外观、影院抓娃娃与展台取放（合入后生效）。** [第 4.101 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#renovation-shrine-crane-grange-20261228) 接续第 4.100 节。分别说明两种收费时点、本局奖品归属及展台取放的分步验收。

- **2026-12-28T03:39:48+08:00 秋季展览会报名扣费与转盘下注（合入后生效）。** [第 4.100 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#fair-payment-20261228) 接续第 4.99 节。补充两项报名扣款与转盘绿色选择、下注及输赢回执。

- **2026-12-28T03:36:56+08:00 姜岛办事处化石捐赠与调查确认（合入后生效）。** [第 4.99 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#field-office-selection-20261228) 接续第 4.98 节。记录化石捐赠的来源、展位、归还余量及调查题归属。

- **2026-12-28T03:30:43+08:00 修船、入会、观影与奖券的付款和结算（合入后生效）。** [第 4.98 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#boat-joja-movie-prize-20261228) 接续第 4.97 节。记录四类分步交易的验收时点、离线复现及原生动画边界。

- **2026-12-28T03:02:30+08:00 巴士票价、购票确认与对话退场（合入后生效）。** [第 4.97 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#bus-ticket-confirmation-20261228) 接续第 4.96 节。区分车票与购物报价，并记录原生问框退场、回程免费和旧快照的处理。

- **2026-12-28T02:55:01+08:00 社区中心金库付款与收集包领奖（合入后生效）。** [第 4.96 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#community-claims-20261228) 接续第 4.95 节。分开记录当前收集包的实际价格、两类奖励菜单的归属与退出条件。

- **2026-12-28T02:49:58+08:00 敲晶球与锻造前复查付款和用料（合入后生效）。** [第 4.95 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#geode-forge-payment-20261228) 接续第 4.94 节。说明暂时空出的背包格、锻造用料顺序及原生动画的验证边界。

- **2026-12-28T02:25:37+08:00 建筑落地与动物命名的付款复查（合入后生效）。** [第 4.94 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#construction-animal-payment-20261228) 接续第 4.93 节。分开记录建筑材料的实际扣除顺序、动物入住名单和原生建造锁的时序边界。

- **2026-12-28T02:16:05+08:00 住房升级付款前重读材料顺序（合入后生效）。** [第 4.93 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#farmhouse-material-order-20261228) 补充第 4.49、4.92 节。核对从选择材料到最终付款之间的变化。

- **2026-12-28T02:01:08+08:00 熔炉扣煤顺序与指定格出货（合入后生效）。** [第 4.92 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#furnace-material-order-20261228) 接续第 4.54、4.91 节。分开计算按原生顺序可取的煤和从指定格出货的余量。

- **2026-12-28T01:52:48+08:00 预留物品后重排出货与售店（合入后生效）。** [第 4.91 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#trade-reservation-reread-20261228) 补充第 4.49、4.50、4.72 节。区分预留记录的更新时间、当次库存核对和已入队交易的派发检查。

- **2026-12-28T01:38:51+08:00 蟹笼翻倍前的背包检查（合入后生效）。** [第 4.90 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#crab-pot-double-20261228) 补充第 4.63、4.89 节。区分蟹笼双份预检、实际入包和机器收取。

- **2026-12-28T01:27:42+08:00 手摘大葱和地面拾取共用背包容量（合入后生效）。** [第 4.89 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#hand-harvest-20261228) 接续第 4.88 节。区分原生手摘入包、镰刀掉地和品质不确定的收获。

- **2026-12-28T01:22:00+08:00 同柜台多笔订单共用库存与背包（合入后生效）。** [第 4.88 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#shop-batch-20261228) 接续第 4.87 节。第 4.69 节鱼店快照只作重放，普通订单和蟹笼首次补给各保留原用途。

- **2026-12-28T01:06:40+08:00 商店订单、关店时间与渔具补给（合入后生效）。** [第 4.87 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#shop-order-20261228) 补充第 4.68、4.69 节。保留原价实跑，单列受控报价与路线重排。

- **2026-12-28T00:32:41+08:00 介绍任务在时间窗恢复后继续（合入后生效）。** [第 4.86 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quest-route-recovery-20261228) 接续第 4.85 节公交站对照，补充到店重排和菜单恢复边界。

- **2026-12-28T00:21:46+08:00 原版日志任务与跨图联系人（合入后生效）。** [第 4.85 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quest-log-progress-20261228) 补记第 4.82 节问候实验的适用范围及第 4.84 节两格补水回归。区分原版进度、实机问候和离线重放。

- **2026-12-27T23:56:56+08:00 空壶补水与连续浇地预算（合入后生效）。** [第 4.84 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#refill-quote-20261227) 修订第 4.34 节补水后的路线衔接，补足第 4.75 节的时间对照。

- **2026-12-27T23:02:51+08:00 出货撤回对照与严格读数复核（合入后生效）。** [第 4.83 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#shipment-recovery-20261227) 补充第 4.82 节的撤回实跑与代码复测，保留原先的受控结果。

- **2026-12-27T22:38:55+08:00 原版规则复用与跨日实测（合入后生效）。** [第 4.82 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#native-isolation-20261227) 追加第 4.80、4.81 节的实机结果，列出原版规则、读数、动作参数、现场查询、结算与场景脚本的共用范围。

- **2026-12-27T21:24:53+08:00 出货与宠物水碗的延迟回执（合入后生效）。** [第 4.81 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#delayed-receipts-20261227) 补记第 4.80 节的原人物单独实跑，并记录跨日计数、回执恢复与防重复写入的核验范围。

- **2026-12-27T21:16:16+08:00 到达互动位置后复核人物与物品（合入后生效）。** [第 4.80 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#social-approach-20261227) 接续第 4.79 节，区分走到站位后的重新检查与等待期间的独立交谈实验。

- **2026-12-27T19:25:13+08:00 提问中保留原社交任务（合入后生效）。** [第 4.79 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#social-question-hold-20261227) 接续第 4.78 节中途提问的对照，区分临时菜单阻塞与当天排除，保留正常结束规则。

- **2026-12-27T19:03:56+08:00 交谈回执与提问风险（合入后生效）。** [第 4.78 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#social-dialogue-20261227) 接续第 4.77 节的等待试验，补充回执读取副作用、事件对白替换和中途出现选项的实机对照。

- **2026-12-27T11:30:59+08:00 单人对话计时与等待次数（合入后生效）。** [第 4.77 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#social-clock-20261227) 补充第 4.76 节中断对照的计数范围，区分已恢复的人物目标与等待历史。

- **2026-12-27T10:12:09+08:00 同地图交谈、赠礼与目标恢复（合入后生效）。** [第 4.76 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#current-social-20261227) 补充第 4.75 节进店后的交谈与移动对照，区分本地参选、已有目标恢复和自动插入支线。

- **2026-12-27T09:16:19+08:00 浇水、出货与进镇接续（合入后生效）。** [第 4.75 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#watering-cycle-20261227) 补记第 4.74 节领奖复试。区分没有水壶、空壶和已浇地，记录原生日程顺序及提前步行对照。

- **2026-12-27T08:00:10+08:00 多包共用实物与公告栏捐赠（合入后生效）。** [第 4.74 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#shared-choice-20261227) 修订第 4.72 节跨包分配的范围说明。第 4.73 节的显式预留仍生效。分开记录赠礼、捐赠、领奖和重算的验证边界。

- **2026-12-27T07:44:20+08:00 特别订单与普通赠礼的显式预留（合入后生效）。** [第 4.73 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quest-gift-20261227) 更新第 4.72 节独立列出的任务赠礼缺口。实际交付物品和赠礼分别按各自用量处理。

- **2026-12-27T07:31:13+08:00 任选收集包的留料与交易（合入后生效）。** [第 4.72 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#choice-availability-20261227) 更新第 4.71 节任选包的待修状态，保留第 4.30 节必交留料规则。分别记录农场整批、原地捐赠和种植交接，另列任务赠礼的预留缺口。

- **2026-12-27T07:07:02+08:00 自主返家进屋复核与任选包对照（合入后生效）。** [第 4.71 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#home-arrival-20261227) 补充第 4.70 节到农场后的出货和隔夜读回。第 4.29 节的同日返家承诺增加仅一次的室内复核。第 4.30 节必交留用保留，任选包另列反例。

- **2026-12-27T06:26:59+08:00 返程前的低耗拾取与购买记录复核（合入后生效）。** [第 4.70 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#return-forage-20261227) 局部修订第 4.29 节无明确用途时的试行绕路规则，接续第 4.69 节单项试验。区分指定路线的成本对照、完整候选重选和实际入包。

- **2026-12-27T05:57:44+08:00 鱼店付款、背包腾位和首次上饵复核（合入后生效）。** [第 4.69 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#fish-shop-continuation-20261227) 接续第 4.68 节的付款复核与第 10 节的合购记录。本次实测单格腾位后返回原笼，旧批次未记录的后续仍保留未知。

- **2026-12-27T04:22:22+08:00 已入队付款与出发前的当前预留复核（合入后生效）。** [第 4.68 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#payment-dispatch-20261227) 补充第 4.32、4.33 节。区分编译时足够、派发前新增预留及专款授权。保留原队列跨版本重放。

- **2026-12-27T03:40:44+08:00 钓鱼前独立复核鱼竿型号（合入后生效）。** [第 4.67 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#fishing-rod-binding-20261227) 接续第 4.66 节的请求重放。记录旧快照缺附魔信息时的型号丢失、修订前后对照与游戏内抛竿前检查。

- **2026-12-27T02:43:36+08:00 七类道具使用数量传递（合入后生效）。** [第 4.66 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#item-use-quantity-20261227) 接续第 4.65 节。补充使用前后数量的映射与冲突测试，并核对摆放请求没有回退。

- **2026-12-27T02:41:29+08:00 摆放出口与背包数量传递（合入后生效）。** [第 4.65 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#placement-exit-and-quantity-20261227) 接续第 4.64 节，明确哪些结果来自原始队列，哪些对照曾额外提供同值数量。

- **2026-12-27T02:17:34+08:00 自动摆放机器时保留出口（合入后生效）。** [第 4.64 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#machine-placement-escape-20261227) 接续第 4.63 节。区分已经受困时的物件交互与放下新设备导致的受困，记录选位和两次复查的证据。

- **2026-12-27T01:27:37+08:00 混合收货与受困交互（合入后生效）。** [第 4.63 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#object-interaction-trap-20261227) 补齐第 4.62 节的隔离实跑范围，记录同刻来源、设备保留和旧队列在执行前的复核。

- **2026-12-26T23:49:51+08:00 整批取货与背包余量（合入后生效）。** [第 4.62 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#machine-capacity-20261226) 接续第 4.61 节，补机器取货的原生分堆、部分转移及执行前复查。

- **2026-12-26T23:14:08+08:00 连续采集与背包余量（合入后生效）。** [第 4.61 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#forage-pair-capacity-20261226) 接续第 4.60 节，区分单次拾取收益和连续拾取可用的容量。

- **2026-12-26T21:31:01+08:00 跨段结算复验。** [第 4.60 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#settlement-restart-20261226) 接续第 4.59 节，区分录制段内的重复刷新和跨段的同页观察。
- **2026-12-26T21:17:11+08:00 出货结算明细。** [第 4.59 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#settlement-observations-20261226) 接续第 4.58 节，补录跨夜出货明细，核对存档与次日余额。
- **2026-12-26T20:49:52+08:00 机器与出货复核。** [第 4.58 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#receiver-observations-20261226) 接续第 4.57 节，机器状态和出货入箱已隔离复验，跨夜到账仍待核对。
- **2026-12-26T19:33:40+08:00 分支整合（合入主线后生效）。** [第 4.57 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#branch-integration-20261226) 第 9 节保留效率复盘。鱼店补给与自然选择分别归第 10、11 节，保留原锚点。
- **2026-12-26T19:25:56+08:00 开箱与物品去向。** [第 4.56 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#item-observation-20261226) 接续第 4.55 节。旧录制的采样说明仅作历史记录，补充首次开箱、同箱刷新、换箱和地面变化复核。
- **2026-12-26T18:38:34+08:00 历史实录与物品去向。** [第 4.55 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#material-replay-20261226) 接续第 4.54 节，区分强制实测与自主选择，补充真人制箱、放箱、拾回及入箱的跨帧证据。
- **2026-12-26T17:47:33+08:00 烹饪、连续投料和蟹笼复验。** [第 4.54 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#recipes-verified-20261226) 取代第 4.53 节的待验进度。保留机器投资测试失败、后续修订和两次复验结果。
- **2026-12-26T16:53:56+08:00 多种材料的制作、烹饪与机器投料检查。** [第 4.53 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#recipes-20261226) 接续第 4.52 节，记录普通烹饪派发复核、熔炉共用材料、蟹笼制作及四种制作对照。
- **2026-12-26T08:51:19+08:00 农田授权与工艺用料检查。** [第 4.52 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#workshop-20261226) 接续第 4.51 节，记录播种支援回归、工艺与同类放置动作的预留及缝纫共用材料对照。
- **2026-12-26T07:47:36+08:00 矿洞复验和农田物资检查。** [第 4.51 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#field-materials-20261226) 接续第 4.50 节，记录矿洞父命令、图腾校准复验和三类农田物资的对照。
- **2026-12-26T06:31:18+08:00 矿洞和共享物资复验。** [第 4.50 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#shared-inventory-20261226) 接续第 4.49 节，记录四版整合、库存变化对照及矿洞、图腾复验条件。
- **2026-12-26T05:23:48+08:00 材料预留与修复复验。** [第 4.49 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#ledger-review-20261226) 接续第 4.48 节，区分已合入的电梯修复、四项离线复验与五条待修复的材料消耗路径。
- **2026-12-26T05:02:20+08:00 评分入口首轮审查。** [第 4.48 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#catalog-review-20261226) 接续第 4.47 节，补齐五个入口的专项依据，记录物品预留、礼盒选点、剧情选项顺序和矿井复验。
- **2026-12-26T04:42:20+08:00 矿井与水产复验。** [第 4.47 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#mine-safety-20261226) 接续第 4.46 节，记录大葱与鱼塘整合、鱼竿复验、矿井 264 例离线对照和电梯复验。
- **2026-12-26T03:54:39+08:00 养殖与钓鱼审查。** [第 4.46 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#farm-pond-fishing-20261226) 接续第 4.45 节，记录清障与大葱复验，以及动物产品、鱼塘和抛竿的专项对照。
- **2026-12-26T03:32:55+08:00 清障、采集与交付复核。** [第 4.45 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#clearance-and-foraging-20261226) 接续第 4.44 节，记录捐赠与交付复验、清障体力和手采容量，更新评分方向入口清单。
- **2026-12-26T02:36:18+08:00 决策入口审查与交付复核。** [第 4.44 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#donation-and-audit-20261226) 接续第 4.43 节，记录评分方向入口清单、订单复验与实物交付的预留反例。
- **2026-12-26T01:37:07+08:00 机器产能与订单复核。** [第 4.43 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#machine-capacity-audit-20261226) 接续第 4.42 节，区分机器可用数量、已收集进度与交付库存。
- **2026-12-26T01:04:51+08:00 续投与收取复核。** [第 4.42 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#machine-receipt-20261226) 接续第 4.41 节，区分六批投料、收取增值与实际到账。
- **2026-12-26T00:42:58+08:00 机器加工接续。** [第 4.41 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#machine-reload-20261226) 接续第 4.40 节，区分开工记录、后续投料与普通入口的预留。
- **2026-12-26T00:27:12+08:00 开工时机与首批投料。** [第 4.40 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#machine-window-check-20261226) 补充第 4.39 节复验，区分造桶、投料和实际回款。
- **2026-12-25T23:57:47+08:00 机器复验与造机时机。** [第 4.39 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#machine-window-20261225) 补充第 4.37、4.38 节的修后结论，区分估值和开工时机。
- **2026-12-25T22:18:14+08:00 生产代码复验与机器修复。** [第 4.38 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quality-616-acceptance-20261225) 第 4.36 节已有复验结论，接续第 4.37 节三项。
- **2026-12-25T21:41:14+08:00 机器投料与造机审查（下一批）。** [第 4.37 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#machine-audit-20261225) 限定第 4.31 节连续加工估值的适用范围，补充预留和夜间手动续料反例。
- **2026-12-25T21:18:09+08:00 生产代码维护（合入后生效）。** [第 4.36 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#quality-616-20261225) 接续第 4.35 节，列明测试入口、预留、动作接续与日计划的处理顺序。
- **2026-12-25T20:37:53+08:00 农务与蟹笼路线复验（待合入）。** [第 4.35 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#farm-approach-20261225) 接续第 4.34 节，修订途中停步和多条等长路线下的判断。
- **2026-12-25T20:15:27+08:00 浇水后任务交接复验（待合入）。** [第 4.34 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#watering-handoff-20261225) 接续第 4.33 节，记录站位、时间、余水与采购测试修订。
- **2026-12-25T19:58:47+08:00 付款预留复验（待合入）。** [第 4.33 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#spending-20261225) 接续第 4.32 节，记录普通购物、动物和建筑的预留边界与种子采购归属。
- **2026-12-25T19:17:34+08:00 工具投资复验（待合入）。** [第 4.32 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#tool-timing-20261225) 接续第 4.31 节，核对送修与种植共用的资源、送取行程和节省体力的条件。
- **2026-12-22T01:34:20+08:00 投资收益复验（待合入）。** [第 4.31 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#investment-20261222) 接续第 4.30 节，区分完整批次、单机新增收益和原生卖出价，更新斧头报价证据。
- **2026-12-22T00:14:01+08:00 生产需求复验（待合入）。** [第 4.30 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#production-demand-20261222) 更新第 4.29 节缺口表的适用范围，保留原路线报价。
- **2026-12-21T23:43:59+08:00 本地工作取舍（待合入）。** [第 4.29 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#local-work-value-20261221) 核对第 4.28 节中的松果行程，按第 9 节区分原报价与额外成本。
- **2026-12-21T23:03:08+08:00 计划收工（待合入）。** [第 4.28 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#planned-day-close-20261221) 更新第 4.27 节在单人全局基线自主联合日程下的收工依据，保留历史回放范围。
- **2026-12-21T21:28:38+08:00 跨图出发预算（待合入）。** [第 4.27 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#evening-route-retest-20261221) 给出第 4.26 节的修后对照与适用范围。
- **2026-12-21T21:12:12+08:00 傍晚路线复盘（待合入）。** [第 4.26 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#evening-route-budget-20261221) 区分跨日返家与跨图预算，保留同箱验收结论。
- **2026-12-21T21:01:48+08:00 · #614 范围澄清（合入后生效）。** [任务范围](DOCUMENTATION_MAINTENANCE_CN.md#ai-access-scope-614)补充下条研发访问裁决。思考引擎和权重相关工作受保护，独立外围任务可在仓库外按授权处理。仓库访问限制继续有效。
- **2026-12-21T17:41:04+08:00 研发访问裁决。** README 禁令（`e4d58908`）已发布，[研发 AI 访问限制](DOCUMENTATION_MAINTENANCE_CN.md#ai-access-policy-20261221)完整维护规则；[当前工作](CURRENT_WORK_CN.md)与[当前状态](CURRENT_STATUS_CN.md)同步执行入口，Provider 替换不改变访问授权。技术隔离及历史风险检查仍按 #614 跟踪；无新增文档或训练准入变更。
- **2026-12-21T14:23:54+08:00 同箱存取入口（待合入）。** [第 4.25 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#chest-entry-20261221) 接续显式转移验收，更新日计划合批范围和下一步。
- **2026-12-21T14:06:31+08:00 收集包与同箱存取（待合入）。** [第 4.24 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#bundle-chest-20261221) 接续第 4.23 节，区分原生显式队列与日计划。
- **2026-12-21T05:15:06+08:00 首日续种与收集包（待合入）。** [第 4.23 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#continue-sowing-20261221) 更新第 4.22 节留料后改选的结果，另查真实存档中的必交缺口。
- **2026-12-21T02:40:01+08:00 配料用途与余量（待合入）。** [第 4.22 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#ingredient-retention-20261221) 补充第 4.21 节换序的前提，区分配料留用、普通变卖与首出货专项。
- **2026-12-21T01:38:55+08:00 本地工作与出货（待合入）。** [第 4.21 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#local-shipping-review-20261221) 接续第 4.20 节，单独核对换序后的两项交付及原地站位。
- **2026-12-21T01:06:59+08:00 账本与开田评估（待合入）。** [第 4.20 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#trade-crop-recheck-20261221) 更新第 4.19 节两项复验结果及适用范围。
- **2026-12-21T00:47:37+08:00 连续读取与建产（待合入）。** [第 4.19 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#trade-order-20261221) 接续第 4.18 节，区分换格修复、余量回归和种植规划入口。
- **2026-12-21T00:09:18+08:00 出货复验与留料（待合入）。** [第 4.18 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#trade-decisions-20261221) 接续第 4.17 节，合并验收变卖必要性及卖出选择。
- **2026-12-20T23:54:20+08:00 跨图出货与行程预算（待合入）。** [第 4.17 节](LABORATORY_PREEXPERIMENT_PLAN_CN.md#trip-window-20261220) 接续第 4.16 节，记录候选遗漏和留料、到账限制。
- **2026-12-20T23:32:58+08:00 收获与拾取复验（待合入）。** [预算复验和主目标顺序](LABORATORY_PREEXPERIMENT_PLAN_CN.md#collection-recheck-20261220) 更新第 4.15 节，分开记录可行性与主动选择。
- **2026-12-20T23:15:07+08:00 连续采集（待合入）。** [步行复验与采集预算](LABORATORY_PREEXPERIMENT_PLAN_CN.md#grouped-work-20261220) 更新第 4.14 节验收状态，区分明确的移动步骤和动作内部的走路。
- **2026-12-20T22:20:35+08:00 首日复盘（待合入）。** [分段计价和复验](LABORATORY_PREEXPERIMENT_PLAN_CN.md#trip-opportunities-20261220) 更新第 4.13 节验收状态，保留原始移交依据。
- **2026-12-20T21:46:05+08:00 路程复核（待合入）。** [交互后跨图预算](LABORATORY_PREEXPERIMENT_PLAN_CN.md#route-boundary-20261220) 先核验后续行程起点，再比较整趟取舍。
- **2026-12-20T21:32:42+08:00 研究流程复盘（待合入）。** [决策链审计与分工](LABORATORY_PREEXPERIMENT_PLAN_CN.md#decision-audit-20261220) 从单项复查转为同类规划取舍对照，保留原生回执与监督边界。
- **2026-12-20T21:13:50+08:00 出货与后续采集（待合入）。** [候选上限与后续复查](LABORATORY_PREEXPERIMENT_PLAN_CN.md#explicit-pickup-20261220) 区分当前要求和跨步任务。
- **2026-12-20T19:13:21+08:00 同物复核（待合入）。** [原单减量与示范复盘](LABORATORY_PREEXPERIMENT_PLAN_CN.md#shipping-room-20261220) 区分合堆余量、整格容量和执行能力差异。
- **2026-12-20T18:35:48+08:00 出发前预判（待合入）。** [可见采集物与入箱选择](LABORATORY_PREEXPERIMENT_PLAN_CN.md#visible-pickup-20261220) 分开核对物品可见性、即时可拾取性和入箱得分。
- **2026-12-20T17:49:15+08:00 拾取对照（待合入）。** [腾格与返程](LABORATORY_PREEXPERIMENT_PLAN_CN.md#pickup-return-20261220) 比较需要新格及可直接合堆两种后续任务，限定原生实跑与自主预判的证据范围。
- **2026-12-20T17:35:42+08:00 原生收纳（待合入）。** [入箱、出货接续与放箱](LABORATORY_PREEXPERIMENT_PLAN_CN.md#native-storage-20261220) 修正出货计时，区分实跑与重排，并补记旧版测试明细的独立复跑。
- **2026-12-20T16:14:58+08:00 准备动作（待合入）。** [原地放箱与整堆入箱](LABORATORY_PREEXPERIMENT_PLAN_CN.md#preparation-20261220) 复用整批时间及物资核对，区分原件复测和模拟重排。
- **2026-12-20T15:42:53+08:00 出货前放箱（待合入）。** [同组原件复测](LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-priority-20261220) 更新下方第 77 帧的最终选择，保留原版时间对照。
- **2026-12-20T15:34:25+08:00 默认储物复测（待合入）。** [首日原帧与时间对照](LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-storage-20261220) 更新下方旧版默认入口结论，分别记录候选、最终选择和派发前检查。
- **2026-12-20T14:30:45+08:00 修后复测（待合入）。** [普通预留修后复测](LABORATORY_PREEXPERIMENT_PLAN_CN.md#joint-recheck-20261220) 更新下方七例状态，首日重放与合成腾位分列。
- **2026-12-20T12:09:25+08:00 跨用途补测（待合入）。** [普通预留复测](LABORATORY_PREEXPERIMENT_PLAN_CN.md#joint-consumers-20261220)记录四类动作的候选和重编结果，按下方联合分工接续。
- **2026-12-20T05:03:33+08:00 联合接续（待合入）。** [首日示范与执行分工](LABORATORY_PREEXPERIMENT_PLAN_CN.md#joint-storage-20261220) 更新 12 月 5 日首批收件待办和本轮职责。先看本节的共享资源判据，再读原预实验计划。见[技术核验摘要](../experiments/r2-lab-evidence/20261220/storage-and-plan.json)。

- **2026-12-12，Teacher 工程整合（#600、#601、#603）。**（整合记录 `619b0ce2`，提交于 2026-12-12T20:39:42+08:00。） [当前工作](CURRENT_WORK_CN.md)记录原生买笼、放置和修后四帧重放。旧草稿的阶段性阻塞以相应后续记录为准；买饵与上饵仍待连续原生复验。

- **2026-12-19T21:06:18+08:00 实验室自然选择复核（待合入）。** [完整首位和实际代价](LABORATORY_PREEXPERIMENT_PLAN_CN.md#lab-natural-choice-20261219)补充旧评价盘的解释范围，保留原有比较和训练准入。
- **2026-12-19T20:33:35+08:00 实验室补给复核（待合入）。** [鱼店交易与首次投饵](LABORATORY_PREEXPERIMENT_PLAN_CN.md#lab-supply-20261219)更新 12 月 12 日的待验范围。保留旧回执，未新增偏好或变更训练准入。
- **2026-12-19T19:19:28+08:00 实验决策引擎（待合入）。** [用途边界](COMPANION_PRODUCT_ROADMAP_CN.md#student-rank-20261219)细化 12 月 12 日的 LLM 归属，配套[接入说明](STUDENT_TEACHER_PROVIDER_INTERFACE_REQUIREMENTS_CN.md#student-protocol-20261219)和[切换证据](LABORATORY_PREEXPERIMENT_PLAN_CN.md#student-switch-20261219)。
- **2026-12-13T05:50:24+08:00 附属 Mod 范围修正（合入后生效）。** [语言接入须先试验](COMPANION_PRODUCT_ROADMAP_CN.md#language-experiments-20261213)。#605 的语言入口、语音规格和用途清单不再视为定案。本体轮盘和权限不变。[近期交接复核](CURRENT_WORK_CN.md#doc-review-20261213)。

- **2026-12-12T19:49:35+08:00 实验室接续（待合入）。** [HRM 消融与 Teacher 复验](LABORATORY_PREEXPERIMENT_PLAN_CN.md#lab-replay-20261212)补充 12 月 5 日计划，附[全模型分数及复验摘要](../experiments/r2-lab-evidence/20261212/teacher-replay-and-ablation.json)。

- **2026-12-12T19:03:53+08:00 轮盘首层确认（待合入）。** [本体轮盘四个入口](COMPANION_PRODUCT_ROADMAP_CN.md#wheel-four-20261212)补全 18:24 的入口范围，沿用 18:58 的动作与确认清单。

- **2026-12-12T18:58:16+08:00 本体交互设计补充（待合入）。** [轮盘里的玩家决策清单](COMPANION_PRODUCT_ROADMAP_CN.md#player-decisions-20261212)补充 18:24 的共同轮盘设计，说明单人、联机和操作级授权的差别。

- **2026-12-12T18:24:36+08:00 交互设计（待合入）。** [交流与玩家指令共用轮盘](COMPANION_PRODUCT_ROADMAP_CN.md#interaction-wheel-20261212)，细化本体与附属 Mod 的入口归属。

  - **2026-12-12T17:29:40+08:00 联机及设置归属确认（合入后生效）。** [逐项归属](COMPANION_PRODUCT_ROADMAP_CN.md#confirmed-core-settings-20261212)取代联机基础设施打包待定的说明。

  - **2026-12-12T17:08:29+08:00 产品拆分（合入后生效）。** [本体与拟人增强附属 Mod 的交付边界](COMPANION_PRODUCT_ROADMAP_CN.md#core-addon-20261212)取代全部拟人和 LLM 功能必须随本体交付的旧约束。12 月 5 日提前真人纠正的顺序及原生能力标准保留。[工作接续](CURRENT_WORK_CN.md#core-addon-work-20261212)。

- **2026-12-12T17:54:18+08:00 祝尼魔赛车。** [原生赛车实跑](CURRENT_WORK_CN.md#kart-native-20261212)补齐 EVD-239 尚缺的五万分自然提交实测，保留旧失败样本和 EVD-307 的默认策略。

- **2026-12-12T18:53:31+08:00 祝尼魔赛车续测（待合入）。** [赛车拾取与落地复核](CURRENT_WORK_CN.md#kart-loot-20261212)补充 17:54 首过记录，新增奖励取舍和落地后碰撞的独立对照。

- **2026-12-12T19:14:44+08:00 祝尼魔赛车（待合入）。** [赛车续跑及史莱姆过关](CURRENT_WORK_CN.md#kart-survival-20261212)更新 18:53 的减速坡采用结论，区分任务达标与实际过关。

- **2026-12-12T19:47:41+08:00 赛车演示补录（待合入）。** [两局原生演示](CURRENT_WORK_CN.md#kart-show-20261212)发生在续跑前，分开记录任务达标与过关。

- **2026-12-05T22:16:59+08:00 实验室计划入库（待合入）。** 12月3日用户提前真人模仿/纠正，原预实验不变；三根25行训练历史与26行共同评价分开，新增2对条件证明不等于补齐天气语义，本批0更新。[当前技术接续与证据边界](LABORATORY_PREEXPERIMENT_PLAN_CN.md)，[产品顺序局部修订](COMPANION_PRODUCT_ROADMAP_CN.md#human-guided-sequence-20261205)。相关历史下一步的当前解释被取代，旧事实保留。

- **2026-11-26T02:15:21+08:00 实验室308。** 通过原件确认Teacher后排序回流模型输入，旧rank基线及干净选型解释局部失效；Product友情仍需完整独立监督join，回归和原生停点按事实保留。未开新实验。[纠正与后续顺序](CURRENT_WORK_CN.md#lab-causal-input-correction-308)。

- **2026-11-26T01:37:13+08:00 实验室307，待合入。** 神经网络按日调参和独立新日评测完成，旧弱项未修复；下一步优先补数据覆盖。普通warp当前站位误拒有原生bbox证据并完成针对修补，原生复验／三年目标仍待完成。[接续与范围](CURRENT_WORK_CN.md#lab-neural-tuning-new-day-307)。

- **2026-11-25T23:45:00+08:00 实验室306，待合入。** 两个独立存档日Product数据通过，10种实现完成新增84次研究横评；原生清障补水保存与缺工具编译前置分别核验。新增5对只是一决策的成本排序，神经网络本轮训练拟合与泛化分开解释，完整三年／正式型号仍未完成。[技术接续](CURRENT_WORK_CN.md#lab-cross-day-comparison-306)。

- **2026-11-25T20:04:00+08:00 实验室304。** #599已合入，单人确认作用域纠正生效；受限机器收取／出货的真实Product＋独立Teacher数据已贯通，未扩大为完整语料或模型定型。[现行接续](CURRENT_WORK_CN.md#2026-11-25t2004000800-实验室产品产数与副屏显示304)。

- **2026-11-25T19:13:00+08:00 303旧婚姻原件兼容增量。** #599单人规则不使原Marriage/House原件失效；当前／历史投影完整重建，社交分母不截断。[归属说明](marriage-house-local-intake.md#2026-11-25t1913000800-frozen-single-player-projection-compatibility)。

- **2026-11-25T16:38:00+08:00 单人作用域纠正（待合入）。** 原Museum报告的确认禁令只描述当时的无模式消费者；不能推定单人训练／游玩应受同样限制。现行范围、保留的原策略比较要求及旧原件兼容见[归属说明](museum-policy-input-admission.md#2026-11-25t1638000800-single-player-scope-correction)，[303接续](CURRENT_WORK_CN.md#2026-11-25t1638000800-实验室单人过滤纠正与扩展预实验303待合入)同时登记25行扩展预实验及仍未完成的产品验收。历史正文与目录日期不改写。

- **2026-11-25T11:17:27+08:00 遗留分支收口。** #597已合入；存储／商店三提交在当前主线复现并修复，旧Provider草案、旧施工顺序及非main集成的实验快照按源SHA保留归档。当前开发／实验入口统一回到main，私有工作区可按本地索引恢复；不恢复旧整局前置。[302现行接续](CURRENT_WORK_CN.md#2026-11-25t1117270800-遗留分支与实验室工作区收口302随本次合入生效) · [处置索引](../experiments/r2-lab-evidence/20261125/branch-consolidation.json)。本次只修订现有文档并新增机器索引，文档总数仍323。
- **2026-11-24 并行交接裁定。** 300按用户要求正常交接，完整三年方案及长周期测评转为本机异步责任，与选型/开训准备和实验并行；原执行、数据及实际正式授权门不变。299以缺该方案阻塞当前功能交接的关系失效。[300现行入口](GLOBAL_DAILY_PLAN_CONTINUATION_CN.md#正常交接与本机并行验证300) · [Provider并行范围](STUDENT_TEACHER_PROVIDER_INTERFACE_REQUIREMENTS_CN.md)
- **2026-11-24 复核补充。** 299修正298将功能通过直接映射正式门的结论，固定所有原生帧依赖，保留真实功能与原日期。无目标计划时不冒领计划结论，也不以此要求重玩同档长链。[当前接手入口及局部失效范围](GLOBAL_DAILY_PLAN_CONTINUATION_CN.md#复核功能结论与正式门分开299)
- **2026-11-24。** 按用户裁定区分功能样本年份、目标计划的第三年期限及完整新档原生取得。298接通显式功能引用、原联合计划回放与报告/prepare/launch；不再等待同档完整实跑才复用功能，也不把单日正例当完整三年证明。[输入与失效说明](GLOBAL_DAILY_PLAN_CONTINUATION_CN.md#功能证据与联合计划回放298) · [R2范围](PRETRAINING_ACCEPTANCE_SCOPE_CORRECTION_CN.md)
- **2026-07。** 透明读取、任务／社交／矿井基础与权威字典逐步成形。早期审计和交接记录可用于回溯字段来源及各动作当时的验证范围。 [7 月架构审计](FULL_SYSTEM_AUDIT_20260719_CN.md) · [7 月权威字典交接](stardewai-full-handoff/SHORT_HANDOFF_20260723_AUTHORITATIVE_DICTIONARY_CN.md)
- **2026-08 至 09。** Product Executor、策略轨迹和原生跨日事务接续到 r35。旧文档治理页和 EVD326 交接记录的是当时的训练和数据状态。 [Product Executor 交接](SHORT_HANDOFF_20260901_PRODUCT_EXECUTOR_EVD325_CN.md) · [训练交接](SHORT_HANDOFF_20260901_FORMAL_TRAINING_EVD326_CN.md) · [r35 历史治理页](DOCUMENTATION_STATUS_20260901_CN.md)
- **2026-10。** Full Shipment 补采记录与运行边界按专题归档。姜岛核桃来源日程及独立重放也在这个阶段形成专门的证明合同。 [Full Shipment 交接](stardewai-full-handoff/SHORT_HANDOFF_20261005_FULL_SHIPMENT_SAMPLES_CN.md) · [核桃日程证明](GOLDEN_WALNUT_SOURCE_SCHEDULE_VERIFICATION.md)
- **2026-11-03。** R2 取代 R1 在单根验收、固定施工顺序及 Gourmand 前置方面的旧条款。局部验收、共享前置、全局组合和新档评测分层。独立成对监督与正式启动准入分别处理。 [R2 纠偏](PRETRAINING_ACCEPTANCE_SCOPE_CORRECTION_CN.md) · [独立成对监督](independent-teacher-pairwise-admission.md)
- **2026-11-07 至 11。** L1 局部覆盖冻结后，接续转向作物托管和 L3 全局集成。#551 把从当前代码到正式数据的施工顺序、退出条件和启动硬锁集中到正式准入文档的 R2 小节。 [作物证据交接](current-production-snapshot-handoff.md) · [R2 开训前执行顺序](FORMAL_FULL_TRAINING_READINESS_CN.md#r2-开训前执行顺序)
- **2026-11-14。** 按能力块持续负责调试与集成，长期无进展先核对目标、合同归属及旧实现意图；小错误不反复新建交接或验收层。十七点后原API协作者接生命周期消费，控制端推进不重叠的checkpoint接线，原八步及正式训练锁不变。 [持续阻塞规则](DOCUMENTATION_MAINTENANCE_CN.md#能力块与持续阻塞) · [当前分工](CURRENT_WORK_CN.md#2026-11-14-十七点协作接续与能力块规则)

## 全量时间目录

覆盖 Git 中 `docs/` 下的全部文件和仓库其余位置的 Markdown／纯文本文档。日期依次取首个一级标题中明确写出的日期、文件名日期、该路径在 Git 历史中的首次入库日期。Git 日期换算为北京时间。索引和编辑规范用本次编制日期。按月分组，由近到远，同日按路径排序。日期只用于定位，后续正文编辑不会改变该文档的目录时点。

编制于 2026-11-11T01:06:05+08:00（Asia/Shanghai），2026-11-24T21:54:37+08:00 补齐后续新增文档；2026-12-05T22:16:59+08:00新增实验计划条目，2026-12-25T22:18:36+08:00 登记 Core 仅默认入口清单，2026-12-31T01:04:50+08:00 登记 Teacher 修复复盘，2026-12-31T01:40:43+08:00 登记纠错任务与 PR 入口，本版共 328 项。保留各文档首次入库日期。

### 2026-12

| 日期 | 文档 | 日期依据 |
| --- | --- | --- |
| 2026-12-31 | [.github/pull_request_template.md](../.github/pull_request_template.md) | 北京时间登记 |
| 2026-12-31 | [AGENTS.md](../AGENTS.md) | 北京时间登记 |
| 2026-12-31 | [docs/TEACHER_REPAIR_REVIEW_20261231_CN.md](TEACHER_REPAIR_REVIEW_20261231_CN.md) | 正文日期 |
| 2026-12-25 | [tests/StardewAI.Core.Tests/GameFreeDefaultOnly.txt](../tests/StardewAI.Core.Tests/GameFreeDefaultOnly.txt) | Git 首录 |
| 2026-12-05 | [docs/LABORATORY_PREEXPERIMENT_PLAN_CN.md](LABORATORY_PREEXPERIMENT_PLAN_CN.md) | 标题日期 |

### 2026-11

| 日期 | 文档 | 日期依据 |
| --- | --- | --- |
| 2026-11-23 | [docs/SAVED_DAY_DEVELOPMENT_RECOVERY_CN.md](SAVED_DAY_DEVELOPMENT_RECOVERY_CN.md) | Git 首录 |
| 2026-11-18 | [docs/native-watering-tool-metadata-observation.md](native-watering-tool-metadata-observation.md) | Git 首录 |
| 2026-11-17 | [docs/GLOBAL_DAILY_PLAN_CONTINUATION_CN.md](GLOBAL_DAILY_PLAN_CONTINUATION_CN.md) | Git 首录 |
| 2026-11-16 | [docs/JOINT_CONSUMER_COMPATIBILITY_MATRIX_CN.md](JOINT_CONSUMER_COMPATIBILITY_MATRIX_CN.md) | Git 首录 |
| 2026-11-16 | [docs/JOINT_CONSUMER_STATIC_CONTRACT_AUDIT_CN.md](JOINT_CONSUMER_STATIC_CONTRACT_AUDIT_CN.md) | Git 首录 |
| 2026-11-11 | [docs/DOCUMENTATION_INDEX_CN.md](DOCUMENTATION_INDEX_CN.md) | 编制 |
| 2026-11-11 | [docs/DOCUMENTATION_MAINTENANCE_CN.md](DOCUMENTATION_MAINTENANCE_CN.md) | 编制 |
| 2026-11-09 | [docs/native-debris-state-observation.md](native-debris-state-observation.md) | Git 首录 |
| 2026-11-09 | [docs/native-inventory-graph-observation.md](native-inventory-graph-observation.md) | Git 首录 |
| 2026-11-09 | [docs/native-inventory-object-transients.md](native-inventory-object-transients.md) | Git 首录 |
| 2026-11-09 | [docs/native-inventory-payload-observation.md](native-inventory-payload-observation.md) | Git 首录 |
| 2026-11-09 | [docs/native-inventory-transient-observation.md](native-inventory-transient-observation.md) | Git 首录 |
| 2026-11-08 | [docs/action-origin-required-output.md](action-origin-required-output.md) | Git 首录 |
| 2026-11-08 | [docs/canonical-hay-storage-resource.md](canonical-hay-storage-resource.md) | Git 首录 |
| 2026-11-08 | [docs/canonical-object-unit-purity.md](canonical-object-unit-purity.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-controller-stop-recovery.md](money-crop-controller-stop-recovery.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-lifecycle-recovery.md](money-crop-lifecycle-recovery.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-managed-maintenance.md](money-crop-managed-maintenance.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-managed-phase-owner.md](money-crop-managed-phase-owner.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-managed-runtime-recovery.md](money-crop-managed-runtime-recovery.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-managed-seed-scopes.md](money-crop-managed-seed-scopes.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-owned-maintenance-execution.md](money-crop-owned-maintenance-execution.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-owned-planting-binding.md](money-crop-owned-planting-binding.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-owned-planting-runtime.md](money-crop-owned-planting-runtime.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-owned-planting-settlement.md](money-crop-owned-planting-settlement.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-owned-route-execution.md](money-crop-owned-route-execution.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-owner-lifecycle.md](money-crop-owner-lifecycle.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-partial-preparation-continuation.md](money-crop-partial-preparation-continuation.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-prepared-runtime-restore.md](money-crop-prepared-runtime-restore.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-refill-approach-compilation.md](money-crop-refill-approach-compilation.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-refill-control-outcome.md](money-crop-refill-control-outcome.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-seed-lifecycle-release.md](money-crop-seed-lifecycle-release.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-seed-lifecycle-runtime.md](money-crop-seed-lifecycle-runtime.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-seed-native-settlement.md](money-crop-seed-native-settlement.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-seed-preparation-ownership.md](money-crop-seed-preparation-ownership.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-seed-shared-runtime.md](money-crop-seed-shared-runtime.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-supporting-route-continuity.md](money-crop-supporting-route-continuity.md) | Git 首录 |
| 2026-11-08 | [docs/money-crop-watering-maintenance.md](money-crop-watering-maintenance.md) | Git 首录 |
| 2026-11-08 | [docs/native-clearance-resource-continuity.md](native-clearance-resource-continuity.md) | Git 首录 |
| 2026-11-08 | [docs/native-clearance-tool-observation.md](native-clearance-tool-observation.md) | Git 首录 |
| 2026-11-08 | [docs/native-output-observation.md](native-output-observation.md) | Git 首录 |
| 2026-11-08 | [docs/native-output-snapshot-anchor.md](native-output-snapshot-anchor.md) | Git 首录 |
| 2026-11-08 | [docs/ordinary-drop-projection-purity.md](ordinary-drop-projection-purity.md) | Git 首录 |
| 2026-11-08 | [docs/refill-approach-native-trace.md](refill-approach-native-trace.md) | Git 首录 |
| 2026-11-07 | [docs/current-production-snapshot-handoff.md](current-production-snapshot-handoff.md) | Git 首录 |
| 2026-11-07 | [docs/marriage-criterion-corpus.md](marriage-criterion-corpus.md) | Git 首录 |
| 2026-11-07 | [docs/marriage-local-acceptance.md](marriage-local-acceptance.md) | Git 首录 |
| 2026-11-07 | [docs/marriage-local-method-view.md](marriage-local-method-view.md) | Git 首录 |
| 2026-11-07 | [docs/marriage-native-joint-receipts.md](marriage-native-joint-receipts.md) | Git 首录 |
| 2026-11-07 | [docs/marriage-policy-teacher-rows.md](marriage-policy-teacher-rows.md) | Git 首录 |
| 2026-11-07 | [docs/money-counterfactual-source-binding.md](money-counterfactual-source-binding.md) | Git 首录 |
| 2026-11-07 | [docs/money-crop-owned-seed-supply.md](money-crop-owned-seed-supply.md) | Git 首录 |
| 2026-11-07 | [docs/money-crop-resource-reservation.md](money-crop-resource-reservation.md) | Git 首录 |
| 2026-11-07 | [docs/money-crop-runtime-installation.md](money-crop-runtime-installation.md) | Git 首录 |
| 2026-11-07 | [docs/money-crop-seed-purchase-settlement.md](money-crop-seed-purchase-settlement.md) | Git 首录 |
| 2026-11-07 | [docs/money-crop-seed-runtime-transaction.md](money-crop-seed-runtime-transaction.md) | Git 首录 |
| 2026-11-07 | [docs/money-crop-seed-transfer-preparation.md](money-crop-seed-transfer-preparation.md) | Git 首录 |
| 2026-11-07 | [docs/money-local-method-view.md](money-local-method-view.md) | Git 首录 |
| 2026-11-07 | [docs/money-local-native-collection.md](money-local-native-collection.md) | Git 首录 |
| 2026-11-07 | [docs/money-shop-replay-comparison.md](money-shop-replay-comparison.md) | Git 首录 |
| 2026-11-07 | [docs/money-shop-replay-corpus.md](money-shop-replay-corpus.md) | Git 首录 |
| 2026-11-07 | [docs/museum-collection-local-intake.md](museum-collection-local-intake.md) | Git 首录 |
| 2026-11-07 | [docs/museum-criterion-corpus.md](museum-criterion-corpus.md) | Git 首录 |
| 2026-11-07 | [docs/museum-local-acceptance.md](museum-local-acceptance.md) | Git 首录 |
| 2026-11-07 | [docs/museum-local-method-view.md](museum-local-method-view.md) | Git 首录 |
| 2026-11-07 | [docs/museum-policy-input-admission.md](museum-policy-input-admission.md) | Git 首录 |
| 2026-11-07 | [docs/museum-terminal-native-join.md](museum-terminal-native-join.md) | Git 首录 |
| 2026-11-07 | [docs/museum-terminal-teacher-comparison.md](museum-terminal-teacher-comparison.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-complete-intake.md](friendship-complete-intake.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-criterion-corpus.md](friendship-criterion-corpus.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-independent-comparison.md](friendship-independent-comparison.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-local-acceptance.md](friendship-local-acceptance.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-local-intake.md](friendship-local-intake.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-local-method-view.md](friendship-local-method-view.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-native-receipts.md](friendship-native-receipts.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-native-thresholds.md](friendship-native-thresholds.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-pairwise-admission.md](friendship-pairwise-admission.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-policy-inputs.md](friendship-policy-inputs.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-real-calibration.md](friendship-real-calibration.md) | Git 首录 |
| 2026-11-06 | [docs/friendship-route-contact-budget.md](friendship-route-contact-budget.md) | Git 首录 |
| 2026-11-06 | [docs/marriage-current-comparison.md](marriage-current-comparison.md) | Git 首录 |
| 2026-11-06 | [docs/marriage-house-local-intake.md](marriage-house-local-intake.md) | Git 首录 |
| 2026-11-06 | [docs/policy-independent-decisions.md](policy-independent-decisions.md) | Git 首录 |
| 2026-11-06 | [docs/skills-local-acceptance.md](skills-local-acceptance.md) | Git 首录 |
| 2026-11-05 | [docs/master-angler-local-acceptance.md](master-angler-local-acceptance.md) | Git 首录 |
| 2026-11-05 | [docs/master-angler-local-native-join.md](master-angler-local-native-join.md) | Git 首录 |
| 2026-11-05 | [docs/rusty-key-donation-teacher-comparison.md](rusty-key-donation-teacher-comparison.md) | Git 首录 |
| 2026-11-05 | [docs/rusty-key-local-acceptance.md](rusty-key-local-acceptance.md) | Git 首录 |
| 2026-11-05 | [docs/rusty-key-teacher-corpus.md](rusty-key-teacher-corpus.md) | Git 首录 |
| 2026-11-05 | [docs/rusty-key-teacher-native-join.md](rusty-key-teacher-native-join.md) | Git 首录 |
| 2026-11-05 | [docs/rusty-key-terminal-evidence.md](rusty-key-terminal-evidence.md) | Git 首录 |
| 2026-11-05 | [docs/shared-executor-compatibility-audit-20261105.md](shared-executor-compatibility-audit-20261105.md) | 标题 |
| 2026-11-05 | [docs/skills-local-intake.md](skills-local-intake.md) | Git 首录 |
| 2026-11-04 | [docs/control-execution-admission.md](control-execution-admission.md) | Git 首录 |
| 2026-11-04 | [docs/executor-owned-idle-pause.md](executor-owned-idle-pause.md) | Git 首录 |
| 2026-11-04 | [docs/geode-dialogue-lifecycle.md](geode-dialogue-lifecycle.md) | Git 首录 |
| 2026-11-04 | [docs/material-transfer-slot-lineage.md](material-transfer-slot-lineage.md) | Git 首录 |
| 2026-11-04 | [docs/portfolio-mutation-reply-recovery.md](portfolio-mutation-reply-recovery.md) | Git 首录 |
| 2026-11-04 | [docs/product-receipt-recovery.md](product-receipt-recovery.md) | Git 首录 |
| 2026-11-04 | [docs/rusty-key-runtime-rolling.md](rusty-key-runtime-rolling.md) | Git 首录 |
| 2026-11-04 | [docs/rusty-key-step-preparation.md](rusty-key-step-preparation.md) | Git 首录 |
| 2026-11-04 | [docs/rusty-key-time-budget.md](rusty-key-time-budget.md) | Git 首录 |
| 2026-11-03 | [docs/independent-teacher-pairwise-admission.md](independent-teacher-pairwise-admission.md) | Git 首录 |
| 2026-11-03 | [docs/museum-donation-material-admission.md](museum-donation-material-admission.md) | Git 首录 |
| 2026-11-03 | [docs/museum-output-custody.md](museum-output-custody.md) | Git 首录 |
| 2026-11-03 | [docs/PRETRAINING_ACCEPTANCE_SCOPE_CORRECTION_CN.md](PRETRAINING_ACCEPTANCE_SCOPE_CORRECTION_CN.md) | Git 首录 |
| 2026-11-03 | [docs/rusty-key-acquisition-portfolio.md](rusty-key-acquisition-portfolio.md) | Git 首录 |
| 2026-11-03 | [docs/rusty-key-native-threshold-evidence.md](rusty-key-native-threshold-evidence.md) | Git 首录 |
| 2026-11-03 | [docs/rusty-key-rolling-supply.md](rusty-key-rolling-supply.md) | Git 首录 |
| 2026-11-02 | [docs/end-of-night-transaction-runtime-contract.md](end-of-night-transaction-runtime-contract.md) | Git 首录 |

### 2026-10

| 日期 | 文档 | 日期依据 |
| --- | --- | --- |
| 2026-10-30 | [docs/GOLDEN_WALNUT_BOOTSTRAP_CORRECTION.md](GOLDEN_WALNUT_BOOTSTRAP_CORRECTION.md) | Git 首录 |
| 2026-10-30 | [docs/GOLDEN_WALNUT_BOOTSTRAP_CORRECTION_EVIDENCE.md](GOLDEN_WALNUT_BOOTSTRAP_CORRECTION_EVIDENCE.md) | Git 首录 |
| 2026-10-30 | [docs/GOLDEN_WALNUT_BOOTSTRAP_CORRECTION_RISK.md](GOLDEN_WALNUT_BOOTSTRAP_CORRECTION_RISK.md) | Git 首录 |
| 2026-10-30 | [docs/GOLDEN_WALNUT_SOURCE_SCHEDULE_VERIFICATION.md](GOLDEN_WALNUT_SOURCE_SCHEDULE_VERIFICATION.md) | Git 首录 |
| 2026-10-30 | [docs/master-angler-source-stability-review.md](master-angler-source-stability-review.md) | Git 首录 |
| 2026-10-28 | [docs/COMPANION_PRODUCT_ROADMAP_CN.md](COMPANION_PRODUCT_ROADMAP_CN.md) | Git 首录 |
| 2026-10-28 | [docs/STUDENT_TEACHER_PROVIDER_INTERFACE_REQUIREMENTS_CN.md](STUDENT_TEACHER_PROVIDER_INTERFACE_REQUIREMENTS_CN.md) | Git 首录 |
| 2026-10-15 | [docs/money-threshold-production-evidence.md](money-threshold-production-evidence.md) | Git 首录 |
| 2026-10-15 | [docs/validation-trace-issue-274-20261015.json](validation-trace-issue-274-20261015.json) | 文件名 |
| 2026-10-14 | [docs/CURRENT_STATUS_CN.md](CURRENT_STATUS_CN.md) | Git 首录 |
| 2026-10-14 | [docs/SHORT_HANDOFF_20261014_FULL_SHIPMENT_ANIMALS_CN.md](SHORT_HANDOFF_20261014_FULL_SHIPMENT_ANIMALS_CN.md) | 文件名 |
| 2026-10-14 | [docs/SHORT_HANDOFF_20261014_FULL_SHIPMENT_FISH_POND_CN.md](SHORT_HANDOFF_20261014_FULL_SHIPMENT_FISH_POND_CN.md) | 文件名 |
| 2026-10-14 | [docs/SHORT_HANDOFF_20261014_FULL_SHIPMENT_LOCATION_FORAGE_CN.md](SHORT_HANDOFF_20261014_FULL_SHIPMENT_LOCATION_FORAGE_CN.md) | 文件名 |
| 2026-10-14 | [docs/SHORT_HANDOFF_20261014_FULL_SHIPMENT_MACHINE_OUTPUTS_CN.md](SHORT_HANDOFF_20261014_FULL_SHIPMENT_MACHINE_OUTPUTS_CN.md) | 文件名 |
| 2026-10-14 | [docs/SHORT_HANDOFF_20261014_FULL_SHIPMENT_SPRING_ONION_CN.md](SHORT_HANDOFF_20261014_FULL_SHIPMENT_SPRING_ONION_CN.md) | 文件名 |
| 2026-10-14 | [docs/SHORT_HANDOFF_20261014_FULL_SHIPMENT_TREE_MOSS_CN.md](SHORT_HANDOFF_20261014_FULL_SHIPMENT_TREE_MOSS_CN.md) | 文件名 |
| 2026-10-13 | [docs/SHORT_HANDOFF_20261013_FULL_SHIPMENT_BERRY_BUSH_CN.md](SHORT_HANDOFF_20261013_FULL_SHIPMENT_BERRY_BUSH_CN.md) | 文件名 |
| 2026-10-13 | [docs/SHORT_HANDOFF_20261013_FULL_SHIPMENT_COMMUNITY_CENTER_REWARD_CN.md](SHORT_HANDOFF_20261013_FULL_SHIPMENT_COMMUNITY_CENTER_REWARD_CN.md) | 文件名 |
| 2026-10-13 | [docs/SHORT_HANDOFF_20261013_FULL_SHIPMENT_GINGER_CN.md](SHORT_HANDOFF_20261013_FULL_SHIPMENT_GINGER_CN.md) | 文件名 |
| 2026-10-13 | [docs/SHORT_HANDOFF_20261013_FULL_SHIPMENT_TEA_BUSH_CN.md](SHORT_HANDOFF_20261013_FULL_SHIPMENT_TEA_BUSH_CN.md) | 文件名 |
| 2026-10-13 | [docs/SHORT_HANDOFF_20261013_FULL_SHIPMENT_WILD_TREE_SEED_CN.md](SHORT_HANDOFF_20261013_FULL_SHIPMENT_WILD_TREE_SEED_CN.md) | 文件名 |
| 2026-10-13 | [docs/SHORT_HANDOFF_20261013_FULL_SHIPMENT_WILD_TREE_SEED_DROP_CN.md](SHORT_HANDOFF_20261013_FULL_SHIPMENT_WILD_TREE_SEED_DROP_CN.md) | 文件名 |
| 2026-10-12 | [docs/SHORT_HANDOFF_20261012_FULL_SHIPMENT_SHOP_PURCHASE_CN.md](SHORT_HANDOFF_20261012_FULL_SHIPMENT_SHOP_PURCHASE_CN.md) | 文件名 |
| 2026-10-11 | [docs/invocation-read-session-sample.json](invocation-read-session-sample.json) | Git 首录 |
| 2026-10-11 | [docs/invocation-read-session.md](invocation-read-session.md) | Git 首录 |
| 2026-10-11 | [docs/validation-dependency-dag-phase-a.md](validation-dependency-dag-phase-a.md) | Git 首录 |
| 2026-10-11 | [docs/validation-impact-advisory.md](validation-impact-advisory.md) | Git 首录 |
| 2026-10-11 | [docs/validation-trace-phase0-baseline.json](validation-trace-phase0-baseline.json) | Git 首录 |
| 2026-10-11 | [docs/validation-trace-phase0.md](validation-trace-phase0.md) | Git 首录 |
| 2026-10-05 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20261005_FULL_SHIPMENT_SAMPLES_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20261005_FULL_SHIPMENT_SAMPLES_CN.md) | 标题 |
| 2026-10-04 | [docs/SHORT_HANDOFF_20261004_FULL_SHIPMENT_HARVEST_SAMPLE_CN.md](SHORT_HANDOFF_20261004_FULL_SHIPMENT_HARVEST_SAMPLE_CN.md) | 文件名 |

### 2026-09

| 日期 | 文档 | 日期依据 |
| --- | --- | --- |
| 2026-09-08 | [docs/TEACHER_STUDENT_CONVERGENCE_CONTRACT_CN.md](TEACHER_STUDENT_CONVERGENCE_CONTRACT_CN.md) | Git 首录 |
| 2026-09-08 | [experiments/README.local.md](../experiments/README.local.md) | Git 首录 |
| 2026-09-06 | [docs/goal-conditioned-no-human-teacher-plan.md](goal-conditioned-no-human-teacher-plan.md) | Git 首录 |
| 2026-09-05 | [docs/DOCUMENTATION_STATUS_20260901_CN.md](DOCUMENTATION_STATUS_20260901_CN.md) | 标题 |
| 2026-09-02 | [docs/FORMAL_TRAINING_BUG_FORECAST_20260901_CN.md](FORMAL_TRAINING_BUG_FORECAST_20260901_CN.md) | 标题 |
| 2026-09-01 | [docs/SHORT_HANDOFF_20260901_FORMAL_TRAINING_EVD326_CN.md](SHORT_HANDOFF_20260901_FORMAL_TRAINING_EVD326_CN.md) | 文件名 |
| 2026-09-01 | [docs/SHORT_HANDOFF_20260901_PRODUCT_EXECUTOR_EVD325_CN.md](SHORT_HANDOFF_20260901_PRODUCT_EXECUTOR_EVD325_CN.md) | 文件名 |

### 2026-08

| 日期 | 文档 | 日期依据 |
| --- | --- | --- |
| 2026-08-31 | [docs/SHORT_HANDOFF_20260831_GEODE_PROCESSING_EVD315_CN.md](SHORT_HANDOFF_20260831_GEODE_PROCESSING_EVD315_CN.md) | 文件名 |
| 2026-08-31 | [docs/SHORT_HANDOFF_20260831_QUEST_CANCELLATION_EVD316_CN.md](SHORT_HANDOFF_20260831_QUEST_CANCELLATION_EVD316_CN.md) | 文件名 |
| 2026-08-31 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260831_ADVENTURE_GUILD_REWARD_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260831_ADVENTURE_GUILD_REWARD_CN.md) | 文件名 |
| 2026-08-31 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260831_MASTERY_CLAIM_EVD319_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260831_MASTERY_CLAIM_EVD319_CN.md) | 文件名 |
| 2026-08-31 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260831_PLAYER_EMOTE_EVD320_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260831_PLAYER_EMOTE_EVD320_CN.md) | 文件名 |
| 2026-08-31 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260831_PRIZE_TICKET_REWARD_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260831_PRIZE_TICKET_REWARD_CN.md) | 文件名 |
| 2026-08-31 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260831_TAILORING_EVD324_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260831_TAILORING_EVD324_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_BOBBER_SELECTION_EVD312_CN.md](SHORT_HANDOFF_20260830_BOBBER_SELECTION_EVD312_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_CALICO_JACK_EVD304_CN.md](SHORT_HANDOFF_20260830_CALICO_JACK_EVD304_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_CALICO_STATUE_EVD309_CN.md](SHORT_HANDOFF_20260830_CALICO_STATUE_EVD309_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_DARTS_EVD306_CN.md](SHORT_HANDOFF_20260830_DARTS_EVD306_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_FIELD_OFFICE_DONATION_EVD302_CN.md](SHORT_HANDOFF_20260830_FIELD_OFFICE_DONATION_EVD302_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_FIELD_OFFICE_SURVEY_EVD303_CN.md](SHORT_HANDOFF_20260830_FIELD_OFFICE_SURVEY_EVD303_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_GARBAGE_RUMMAGE_EVD300_CN.md](SHORT_HANDOFF_20260830_GARBAGE_RUMMAGE_EVD300_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_HOME_RENOVATION_EVD301_CN.md](SHORT_HANDOFF_20260830_HOME_RENOVATION_EVD301_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_JUKEBOX_SELECTION_EVD313_CN.md](SHORT_HANDOFF_20260830_JUKEBOX_SELECTION_EVD313_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_MULTIPLAYER_CHAT_EVD311_CN.md](SHORT_HANDOFF_20260830_MULTIPLAYER_CHAT_EVD311_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_MULTIPLAYER_WALLET_EVD310_CN.md](SHORT_HANDOFF_20260830_MULTIPLAYER_WALLET_EVD310_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_PLAYER_CUSTOMIZATION_EVD314_CN.md](SHORT_HANDOFF_20260830_PLAYER_CUSTOMIZATION_EVD314_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_SLOTS_EVD308_CN.md](SHORT_HANDOFF_20260830_SLOTS_EVD308_CN.md) | 文件名 |
| 2026-08-30 | [docs/SHORT_HANDOFF_20260830_WILD_TREE_PRODUCT_EVD299_CN.md](SHORT_HANDOFF_20260830_WILD_TREE_PRODUCT_EVD299_CN.md) | 文件名 |
| 2026-08-29 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260829_NATIVE_OBJECT_ARCHITECTURE_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260829_NATIVE_OBJECT_ARCHITECTURE_CN.md) | 标题 |
| 2026-08-14 | [docs/AUDIT_STATUS_20260814_CN.md](AUDIT_STATUS_20260814_CN.md) | 标题 |
| 2026-08-12 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260812_BUILDING_CONSTRUCTION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260812_BUILDING_CONSTRUCTION_CN.md) | 文件名 |
| 2026-08-12 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260812_BUILDING_SKIN_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260812_BUILDING_SKIN_CN.md) | 文件名 |
| 2026-08-12 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260812_MINE_ELEVATOR_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260812_MINE_ELEVATOR_CN.md) | 标题 |
| 2026-08-11 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260811_JUNIMO_EQUIVALENT_QUEST_REWARD_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260811_JUNIMO_EQUIVALENT_QUEST_REWARD_CN.md) | 文件名 |
| 2026-08-11 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260811_MAIL_PROCESSING_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260811_MAIL_PROCESSING_CN.md) | 文件名 |
| 2026-08-11 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260811_PROFESSION_CHOICE_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260811_PROFESSION_CHOICE_CN.md) | 文件名 |
| 2026-08-10 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260810_CRAFTING_QUEST_EVD235_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260810_CRAFTING_QUEST_EVD235_CN.md) | 文件名 |
| 2026-08-10 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260810_JUNIMO_KART_EVD239_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260810_JUNIMO_KART_EVD239_CN.md) | 文件名 |
| 2026-08-10 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260810_SECRET_LOST_ITEM_EVD237_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260810_SECRET_LOST_ITEM_EVD237_CN.md) | 文件名 |
| 2026-08-10 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260810_TYPE11_EVD238_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260810_TYPE11_EVD238_CN.md) | 文件名 |
| 2026-08-09 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260809_CROP_MAINTENANCE_EVD226_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260809_CROP_MAINTENANCE_EVD226_CN.md) | 文件名 |
| 2026-08-07 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260807_ANIMAL_PRODUCTS_EVD222.md](stardewai-full-handoff/SHORT_HANDOFF_20260807_ANIMAL_PRODUCTS_EVD222.md) | 文件名 |
| 2026-08-07 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260807_COMMUNITY_CENTER_EVD225.md](stardewai-full-handoff/SHORT_HANDOFF_20260807_COMMUNITY_CENTER_EVD225.md) | 文件名 |
| 2026-08-07 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260807_MUSEUM_EVD224.md](stardewai-full-handoff/SHORT_HANDOFF_20260807_MUSEUM_EVD224.md) | 文件名 |
| 2026-08-07 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260807_PET_CARE_EVD223.md](stardewai-full-handoff/SHORT_HANDOFF_20260807_PET_CARE_EVD223.md) | 文件名 |
| 2026-08-07 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260807_SHIP_ITEMS_EVD221_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260807_SHIP_ITEMS_EVD221_CN.md) | 文件名 |
| 2026-08-05 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260805_SELL_ITEMS_EVD220_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260805_SELL_ITEMS_EVD220_CN.md) | 文件名 |
| 2026-08-05 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260805_TASK_MACHINE_CAPACITY_STATIC_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260805_TASK_MACHINE_CAPACITY_STATIC_CN.md) | 文件名 |
| 2026-08-05 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260805_VISIT_LOCATION_EVD218_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260805_VISIT_LOCATION_EVD218_CN.md) | 文件名 |
| 2026-08-04 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260804_MACHINE_OUTPUT_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260804_MACHINE_OUTPUT_ADMISSION_CN.md) | 文件名 |
| 2026-08-04 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260804_SUPPORTED_MACHINE_CAPACITY_LIFECYCLE_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260804_SUPPORTED_MACHINE_CAPACITY_LIFECYCLE_CN.md) | 文件名 |
| 2026-08-04 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260804_SUPPORTED_MACHINE_INPUT_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260804_SUPPORTED_MACHINE_INPUT_CN.md) | 文件名 |
| 2026-08-03 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260803_FISH_POND_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260803_FISH_POND_ADMISSION_CN.md) | 文件名 |
| 2026-08-03 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260803_GREEN_RAIN_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260803_GREEN_RAIN_ADMISSION_CN.md) | 文件名 |
| 2026-08-03 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260803_SPAWNED_OBJECT_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260803_SPAWNED_OBJECT_ADMISSION_CN.md) | 文件名 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_BOOK_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_BOOK_ADMISSION_CN.md) | 文件名 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_BUSH_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_BUSH_ADMISSION_CN.md) | 文件名 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_CRAB_POT_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_CRAB_POT_ADMISSION_CN.md) | 文件名 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_GINGER_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_GINGER_ADMISSION_CN.md) | 文件名 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_MINE_REWARD_CHEST_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_MINE_REWARD_CHEST_ADMISSION_CN.md) | 文件名 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_PANNING_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_PANNING_ADMISSION_CN.md) | 文件名 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_SKULL_KEY_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_SKULL_KEY_ADMISSION_CN.md) | 文件名 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_STRUCTURED_POLICY_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_STRUCTURED_POLICY_CN.md) | 标题 |
| 2026-08-02 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260802_VOLCANO_ADMISSION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260802_VOLCANO_ADMISSION_CN.md) | 文件名 |
| 2026-08-01 | [docs/EXECUTOR_SINGLE_PATH_AUDIT_20260801_CN.md](EXECUTOR_SINGLE_PATH_AUDIT_20260801_CN.md) | 标题 |
| 2026-08-01 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260801_POLICY_DATASET_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260801_POLICY_DATASET_CN.md) | 标题 |

### 2026-07

| 日期 | 文档 | 日期依据 |
| --- | --- | --- |
| 2026-07-31 | [catalogs/vanilla-1.6.15/README.md](../catalogs/vanilla-1.6.15/README.md) | Git 首录 |
| 2026-07-31 | [docs/CURRENT_WORK_CN.md](CURRENT_WORK_CN.md) | Git 首录 |
| 2026-07-31 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260731_EXECUTOR_SUBSTRATE_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260731_EXECUTOR_SUBSTRATE_CN.md) | 文件名 |
| 2026-07-30 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/route-clearance-attribution-audit.md](stardewai-full-handoff/mining-transparent-planning-foundation/route-clearance-attribution-audit.md) | Git 首录 |
| 2026-07-27 | [docs/FORMAL_FULL_TRAINING_READINESS_CN.md](FORMAL_FULL_TRAINING_READINESS_CN.md) | Git 首录 |
| 2026-07-27 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260727_FORMAL_TRAINING_READINESS_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260727_FORMAL_TRAINING_READINESS_CN.md) | 标题 |
| 2026-07-26 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260726_MULTI_CONNECTOR_MACHINE_RELOCATION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260726_MULTI_CONNECTOR_MACHINE_RELOCATION_CN.md) | 文件名 |
| 2026-07-26 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260726_WORKBENCH_MACHINE_LIFECYCLE_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260726_WORKBENCH_MACHINE_LIFECYCLE_CN.md) | 文件名 |
| 2026-07-25 | [docs/authoritative-knowledge-dictionary.md](authoritative-knowledge-dictionary.md) | Git 首录 |
| 2026-07-25 | [docs/knowledge-artifact-layout.md](knowledge-artifact-layout.md) | Git 首录 |
| 2026-07-23 | [docs/quest-objective-execution-coverage.md](quest-objective-execution-coverage.md) | Git 首录 |
| 2026-07-23 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260723_AUTHORITATIVE_DICTIONARY_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260723_AUTHORITATIVE_DICTIONARY_CN.md) | 标题 |
| 2026-07-23 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260723_QUEST_DROPBOX_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260723_QUEST_DROPBOX_CN.md) | 标题 |
| 2026-07-23 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260723_QUEST_TYPED_EXECUTION_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260723_QUEST_TYPED_EXECUTION_CN.md) | 标题 |
| 2026-07-19 | [docs/FULL_SYSTEM_AUDIT_20260719_CN.md](FULL_SYSTEM_AUDIT_20260719_CN.md) | 标题 |
| 2026-07-19 | [docs/FUTURE_COMPANION_ARCHITECTURE_CN.md](FUTURE_COMPANION_ARCHITECTURE_CN.md) | Git 首录 |
| 2026-07-19 | [docs/machine-demand-window.md](machine-demand-window.md) | Git 首录 |
| 2026-07-19 | [docs/material-inventory-graph.md](material-inventory-graph.md) | Git 首录 |
| 2026-07-19 | [docs/strategy-commitment-ledger.md](strategy-commitment-ledger.md) | Git 首录 |
| 2026-07-18 | [docs/skill-experience-source-audit.md](skill-experience-source-audit.md) | Git 首录 |
| 2026-07-18 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/mine-reward-chest-slice.md](stardewai-full-handoff/mining-transparent-planning-foundation/mine-reward-chest-slice.md) | Git 首录 |
| 2026-07-17 | [docs/cleanup-review-20260717.txt](cleanup-review-20260717.txt) | 文件名 |
| 2026-07-17 | [docs/cleanup-review-addendum-20260717.txt](cleanup-review-addendum-20260717.txt) | 文件名 |
| 2026-07-17 | [docs/code-structure-audit-20260717.md](code-structure-audit-20260717.md) | 文件名 |
| 2026-07-17 | [docs/stardewai-full-handoff/grandpa-skull-key-acquisition/AUDIT.md](stardewai-full-handoff/grandpa-skull-key-acquisition/AUDIT.md) | Git 首录 |
| 2026-07-16 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/quarry-golden-scythe-slice.md](stardewai-full-handoff/mining-transparent-planning-foundation/quarry-golden-scythe-slice.md) | Git 首录 |
| 2026-07-16 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/volcano-dungeon-slice.md](stardewai-full-handoff/mining-transparent-planning-foundation/volcano-dungeon-slice.md) | Git 首录 |
| 2026-07-15 | [docs/candidate-availability-gating-policy.md](candidate-availability-gating-policy.md) | Git 首录 |
| 2026-07-15 | [docs/fishing-transparency-readiness-slice.md](fishing-transparency-readiness-slice.md) | Git 首录 |
| 2026-07-15 | [docs/full-chain-task-planning-roadmap.md](full-chain-task-planning-roadmap.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/evidence.md](stardewai-full-handoff/evidence.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/field-dictionary.md](stardewai-full-handoff/field-dictionary.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-compile-chain/evidence.md](stardewai-full-handoff/grandpa-direction-compile-chain/evidence.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-compile-chain/risk.md](stardewai-full-handoff/grandpa-direction-compile-chain/risk.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-compile-chain/test-results.txt](stardewai-full-handoff/grandpa-direction-compile-chain/test-results.txt) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-compile-chain/transparency-coverage.md](stardewai-full-handoff/grandpa-direction-compile-chain/transparency-coverage.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-compile-chain/WORKER_NOTES.md](stardewai-full-handoff/grandpa-direction-compile-chain/WORKER_NOTES.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-daily-candidate-binding/AUDIT.md](stardewai-full-handoff/grandpa-direction-daily-candidate-binding/AUDIT.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-daily-candidate-binding/evidence.md](stardewai-full-handoff/grandpa-direction-daily-candidate-binding/evidence.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-daily-candidate-binding/risk.md](stardewai-full-handoff/grandpa-direction-daily-candidate-binding/risk.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-daily-candidate-binding/test-results.txt](stardewai-full-handoff/grandpa-direction-daily-candidate-binding/test-results.txt) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-daily-candidate-binding/transparency-coverage.md](stardewai-full-handoff/grandpa-direction-daily-candidate-binding/transparency-coverage.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-direction-daily-candidate-binding/WORKER_NOTES.md](stardewai-full-handoff/grandpa-direction-daily-candidate-binding/WORKER_NOTES.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-full-shipment-contribution/AUDIT.md](stardewai-full-handoff/grandpa-full-shipment-contribution/AUDIT.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-full-shipment-contribution/evidence.md](stardewai-full-handoff/grandpa-full-shipment-contribution/evidence.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-full-shipment-contribution/risk.md](stardewai-full-handoff/grandpa-full-shipment-contribution/risk.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-full-shipment-contribution/test-results.txt](stardewai-full-handoff/grandpa-full-shipment-contribution/test-results.txt) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-full-shipment-contribution/transparency-coverage.md](stardewai-full-handoff/grandpa-full-shipment-contribution/transparency-coverage.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/grandpa-full-shipment-contribution/WORKER_NOTES.md](stardewai-full-handoff/grandpa-full-shipment-contribution/WORKER_NOTES.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/hard-rule-transparency-audit.md](stardewai-full-handoff/hard-rule-transparency-audit.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/evidence.md](stardewai-full-handoff/mining-transparent-planning-foundation/evidence.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/risk.md](stardewai-full-handoff/mining-transparent-planning-foundation/risk.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/test-results.txt](stardewai-full-handoff/mining-transparent-planning-foundation/test-results.txt) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/transparency-coverage.md](stardewai-full-handoff/mining-transparent-planning-foundation/transparency-coverage.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/mining-transparent-planning-foundation/WORKER_NOTES.md](stardewai-full-handoff/mining-transparent-planning-foundation/WORKER_NOTES.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/ACCEPTANCE.md](stardewai-full-handoff/quest-transparent-planning-foundation/ACCEPTANCE.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/APPROVED_QUEST_AUDIT.md](stardewai-full-handoff/quest-transparent-planning-foundation/APPROVED_QUEST_AUDIT.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/AUDIT.md](stardewai-full-handoff/quest-transparent-planning-foundation/AUDIT.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/CONTROLLER_REVIEW.md](stardewai-full-handoff/quest-transparent-planning-foundation/CONTROLLER_REVIEW.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/evidence.md](stardewai-full-handoff/quest-transparent-planning-foundation/evidence.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/MERGE_NOTES.md](stardewai-full-handoff/quest-transparent-planning-foundation/MERGE_NOTES.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/risk.md](stardewai-full-handoff/quest-transparent-planning-foundation/risk.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/TASK.md](stardewai-full-handoff/quest-transparent-planning-foundation/TASK.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/test-results.txt](stardewai-full-handoff/quest-transparent-planning-foundation/test-results.txt) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/transparency-coverage.md](stardewai-full-handoff/quest-transparent-planning-foundation/transparency-coverage.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/quest-transparent-planning-foundation/WORKER_NOTES.md](stardewai-full-handoff/quest-transparent-planning-foundation/WORKER_NOTES.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/risk.md](stardewai-full-handoff/risk.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/ACCEPTANCE.md](stardewai-full-handoff/social-transparent-planning-foundation/ACCEPTANCE.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/APPROVED_SOCIAL_AUDIT.md](stardewai-full-handoff/social-transparent-planning-foundation/APPROVED_SOCIAL_AUDIT.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/AUDIT.md](stardewai-full-handoff/social-transparent-planning-foundation/AUDIT.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/CONTEXT.md](stardewai-full-handoff/social-transparent-planning-foundation/CONTEXT.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/CONTROLLER_REVIEW.md](stardewai-full-handoff/social-transparent-planning-foundation/CONTROLLER_REVIEW.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/evidence.md](stardewai-full-handoff/social-transparent-planning-foundation/evidence.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/risk.md](stardewai-full-handoff/social-transparent-planning-foundation/risk.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/TASK.md](stardewai-full-handoff/social-transparent-planning-foundation/TASK.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/test-results.txt](stardewai-full-handoff/social-transparent-planning-foundation/test-results.txt) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/transparency-coverage.md](stardewai-full-handoff/social-transparent-planning-foundation/transparency-coverage.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/social-transparent-planning-foundation/WORKER_NOTES.md](stardewai-full-handoff/social-transparent-planning-foundation/WORKER_NOTES.md) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/test-results.txt](stardewai-full-handoff/test-results.txt) | Git 首录 |
| 2026-07-15 | [docs/stardewai-full-handoff/transparency-coverage.md](stardewai-full-handoff/transparency-coverage.md) | Git 首录 |
| 2026-07-15 | [docs/STARDewAI_OWLAI_HANDOFF_CN.md](STARDewAI_OWLAI_HANDOFF_CN.md) | Git 首录 |
| 2026-07-15 | [evidence.md](../evidence.md) | Git 首录 |
| 2026-07-15 | [risk.md](../risk.md) | Git 首录 |
| 2026-07-15 | [transparency-coverage.md](../transparency-coverage.md) | Git 首录 |
| 2026-07-15 | [WORKER_NOTES.md](../WORKER_NOTES.md) | Git 首录 |
| 2026-07-14 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260714_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260714_CN.md) | 标题 |
| 2026-07-14 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260714_SOCIAL_RUNTIME_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260714_SOCIAL_RUNTIME_CN.md) | 标题 |
| 2026-07-13 | [docs/stardewai-full-handoff/SHORT_HANDOFF_20260713_CN.md](stardewai-full-handoff/SHORT_HANDOFF_20260713_CN.md) | 标题 |
| 2026-07-06 | [docs/FULL_SYSTEM_COMPLETION_PLAN_CN.md](FULL_SYSTEM_COMPLETION_PLAN_CN.md) | Git 首录 |
| 2026-07-06 | [docs/perfect-executor-gameplay-audit.md](perfect-executor-gameplay-audit.md) | Git 首录 |
| 2026-07-06 | [docs/real-game-training-session-gate.md](real-game-training-session-gate.md) | Git 首录 |
| 2026-07-05 | [docs/grandpa-evaluation-goal.md](grandpa-evaluation-goal.md) | Git 首录 |
| 2026-07-05 | [docs/grandpa-training-sample-adapter.md](grandpa-training-sample-adapter.md) | Git 首录 |
| 2026-07-05 | [docs/mock-model-output-loop.md](mock-model-output-loop.md) | Git 首录 |
| 2026-07-05 | [docs/phase-1h-world-progress-completion.md](phase-1h-world-progress-completion.md) | Git 首录 |
| 2026-07-05 | [docs/phase-1i-npc-friendship-schedule.md](phase-1i-npc-friendship-schedule.md) | Git 首录 |
| 2026-07-05 | [docs/phase-1j-menu-specific-read.md](phase-1j-menu-specific-read.md) | Git 首录 |
| 2026-07-05 | [docs/phase-2-world-model-input.md](phase-2-world-model-input.md) | Git 首录 |
| 2026-07-05 | [docs/runtime-test-harness.md](runtime-test-harness.md) | Git 首录 |
| 2026-07-05 | [docs/small-model-action-queue-executor.md](small-model-action-queue-executor.md) | Git 首录 |
| 2026-07-05 | [docs/training-hardware-assessment.md](training-hardware-assessment.md) | Git 首录 |
| 2026-07-04 | [docs/full-transparent-runtime-target.md](full-transparent-runtime-target.md) | Git 首录 |
| 2026-07-04 | [docs/phase-1a-correction.md](phase-1a-correction.md) | Git 首录 |
| 2026-07-04 | [docs/phase-1b-farm-read-slice.md](phase-1b-farm-read-slice.md) | Git 首录 |
| 2026-07-04 | [docs/phase-1c-current-location-read-slice.md](phase-1c-current-location-read-slice.md) | Git 首录 |
| 2026-07-04 | [docs/phase-1d-npc-read-slice.md](phase-1d-npc-read-slice.md) | Git 首录 |
| 2026-07-04 | [docs/phase-1e-progress-read-slice.md](phase-1e-progress-read-slice.md) | Git 首录 |
| 2026-07-04 | [docs/phase-1f-menu-read-slice.md](phase-1f-menu-read-slice.md) | Git 首录 |
| 2026-07-04 | [docs/phase-1g-modded-state-read-slice.md](phase-1g-modded-state-read-slice.md) | Git 首录 |
| 2026-07-04 | [docs/smapi-runtime-acceptance.md](smapi-runtime-acceptance.md) | Git 首录 |
| 2026-07-04 | [docs/worker-transparent-runtime-loop.md](worker-transparent-runtime-loop.md) | Git 首录 |
| 2026-07-03 | [docs/math-model.md](math-model.md) | Git 首录 |
| 2026-07-03 | [docs/Stardew_Valley_AI_Companion_Blueprint_AI_Only_CN_v0.2.txt](Stardew_Valley_AI_Companion_Blueprint_AI_Only_CN_v0.2.txt) | Git 首录 |
| 2026-07-03 | [docs/transparent-read-plan.md](transparent-read-plan.md) | Git 首录 |
| 2026-07-03 | [docs/transparent-read-slicing-plan.md](transparent-read-slicing-plan.md) | Git 首录 |
| 2026-07-03 | [README.md](../README.md) | Git 首录 |
