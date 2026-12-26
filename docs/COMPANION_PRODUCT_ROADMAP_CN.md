# StardewAI Companion 产品阶段总路线（Canonical）

<a id="student-rank-20261219"></a>

## 2026-12-19T19:19:28+08:00 本体的实验决策引擎（合入后生效）

按用途划分。用冻结模型的内部向量给现成动作打分，归本体的可替换决策引擎。可选本地千问 8B、30B 或兼容实现。权重另备，默认不加载，禁用后原策略仍可工作。对话、声音、自然语言理解及其配置继续归拟人增强附属 Mod。仅有[实验后端与接口实测](LABORATORY_PREEXPERIMENT_PLAN_CN.md#student-switch-20261219)，未交付玩家设置界面。

<a id="language-experiments-20261213"></a>

## 2026-12-13T05:50:24+08:00 LLM 与语言接入须先试验，再决定形式（合入后生效）

依据 2026-12-13 用户裁定，复核 [#605](https://github.com/zalataraglados-prog/StardewValleyAICompanion/pull/605) 的[功能归属](#confirmed-core-settings-20261212)、[轮盘设计](#interaction-wheel-20261212)和主线 `d1fd8fbe` 第 9、10 节。此次只修订产品文档，未开展语言试验。

**已定的是归属。** LLM 及其专属配置留在可选附属 Mod。选择使用的玩家自行配置和调试。本体不要求配置 LLM，决策、结构化指令、确认、打断与恢复都能独立运行。[本体四项轮盘](#wheel-four-20261212)的设计和原有权限不变。语言试验不影响二月节点、本体训练或独立交付。

**待定的是用途和接法。** 在有实测依据前，不承诺文字或语音入口、轮盘接法、实时响应、具体模型、接口或功能清单。不能预设语音仅适合闲聊，也不能承诺能可靠安排任务。先不据此安排实现或验收。

**决策依据。** 到评估附属功能时，先在实际游玩中观察回应是否赶得上当时的决策，能否分清玩笑、商量和明确指令。保留可复核的上下文、时序和误判案例，再按证据决定哪些场景值得接入、如何接入或暂不接入。证据不足就保留未定。任何情况下，语言输出都不能替玩家授权、绕过本体校验或直接执行游戏动作。

<a id="interaction-wheel-20261212"></a>

## 2026-12-12T18:24:36+08:00 交流与玩家指令共用轮盘（交互设计）

<!-- audit_invalidation: scope=附属语言对话和委托必定接入同一轮盘; invalidated_at=2026-12-13T05:50:24+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#language-experiments-20261213; reason=缺少实际游玩中的语言交互试验; historical_only=true -->
> **2026-12-13T05:50:24+08:00 局部修正（合入后生效）。** 本体共用轮盘与授权规则保留。下文关于自然语言使用同一入口的描述仅为早期设想。见[试验后再定](#language-experiments-20261213)。

玩家打开同一个轮盘，选择「交流」或「指令」。轮盘由本体提供。只装本体时，玩家仍能使用基础交流和结构化指令。安装拟人增强附属 Mod 后，自然语言对话和委托接入同一轮盘。

例如，想请 AI 代打祝尼魔赛车时，玩家从「指令」选择代打，确认后才交给执行器。自然语言委托也要遵守同样的授权规则，涉及转账、清塘等操作时保留原有的额外确认。打开轮盘或浏览选项不会触发动作。

本节记录设计归属。原生赛车实跑只验证了执行能力，轮盘和独立代打入口尚未交付。

<!-- audit_invalidation: scope=首层只列交流和指令; invalidated_at=2026-12-12T19:03:53+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#wheel-four-20261212; reason=玩家确认将待决策和管理并列放入同一轮盘; historical_only=true -->
> **2026-12-12T19:03:53+08:00 范围更新。** 上文的两个入口不再代表完整首层。共用轮盘、本体独立可用及原有确认规则继续有效。

<a id="wheel-four-20261212"></a>

### 2026-12-12T19:03:53+08:00 本体轮盘四个入口（用户确认，合入后生效）

在 PR #605 的 `55eb2c35` 清单基础上，沿用各动作对发起人和确认人的限制。轮盘首层固定为以下四项。

| 入口 | 玩家在这里做什么 | 示例 |
| --- | --- | --- |
| 交流 | 基础对话、表情和简单沟通 | 和 AI 打招呼，或确认后向联机玩家发送消息 |
| 指令 | 主动提出一次具体委托 | 让 AI 代打祝尼魔赛车，达成齐先生的五万分目标后停止 |
| 待决策 | 查看 AI 提出的事项、影响和代价，决定同意或拒绝 | 核对一项施工会花掉的材料、钱和时间 |
| 管理 | 设置长期偏好、权限、预算、资源预留与分工，控制暂停、接管和恢复 | 留出一笔买种子的钱，临时接管后再恢复委托 |

下表中的农场、游乐、角色等是内容分组。玩家主动发起的动作从「指令」选择，沟通类动作从「交流」进入。仅当已有规则允许 AI 提议且需要玩家拍板时，才进入「待决策」。AI 不能自行提出玩家专属指令再替玩家批准。管理设置不能代替转账、清塘等具体操作的额外确认。

这是入口设计。下文的逐项登记、单人和联机边界继续适用，界面交付需另验。

<a id="player-decisions-20261212"></a>

### 2026-12-12T18:58:16+08:00 玩家在轮盘里决定什么（补充设计，合入后生效）

承接上面的共同入口。核对 PR #605 的 `522ffe33` 和主线 `4a62900f`。下表记录现行权限和拟放入轮盘的内容，界面尚未交付。**玩家决定目标、对象和允许付出的代价。** 例如玩家可以说“只花 500g 抓一局”，机器是否空闲、先抓哪个奖品、何时松爪由执行器处理。

#### 先有玩家指令才能做的 21 类事

按[动作权限表](../src/StardewAI.Core/OptionRegistry/OptionGovernanceCatalog.cs)的 `InvocationPolicy` 统计。31 条 `PlayerCommandOnly` 包含 17 条非 `executor` 登记和 14 条执行动作。其中 10 条是同一指令的执行步骤，余下 4 条仅登记了执行动作，也需要考虑入口。下面按玩家要做的事合并，保留全部编号供核对。一个类别可含多个操作。

| 入口建议 | 玩家选什么 | 现有登记 |
| --- | --- | --- |
| 交流 · 联机发言 | 全局或私聊、收件人和原文。预览后确认发送 | `multiplayer.send_chat` → `executor.send_multiplayer_chat` |
| 交流 · 表情 | 选当前可用表情并确认 | `social.emote` → `executor.perform_emote` |
| 联机 · 钱包 | 预约分账、合账，取消相应预约，或转账。转账再核对收款人和金额 | `multiplayer.manage_wallet` → `executor.manage_multiplayer_wallet` |
| 任务 · 放弃 | 选具体可取消的普通任务，给出原因并确认。暂停 AI 委托不会取消游戏任务 | `quest.cancel` → `executor.cancel_quest` |
| 游乐 · 抓娃娃 | 授权一次 500g、三次抓取的会话，续局要重新授权 | `minigame.play_crane_game` → `executor.play_crane_game` |
| 角色 · 改造 | 巫师神龛的姓名、最爱之物及外观等，或接受沙漠节改造。展示收费及影响 | `player.customize` → `executor.customize_player` |
| 角色 · 鱼漂 | 选择已解锁的鱼漂样式 | `player.choose_bobber` → `executor.choose_bobber_style` |
| 音乐 · 酒吧点歌 | 从当前可用曲目中选择 | `player.choose_jukebox_track` → `executor.choose_jukebox_track` |
| 农场 · 换外观 | 选建筑与外观款式 | `buildings.change_skin` → `executor.change_building_skin` |
| 农场 · 刷漆 | 选建筑、部位及配色 | `buildings.paint` |
| 住宅 · 装修 | 选项目和区域，涉及拆除的操作另作破坏性确认 | `housing.renovate` → `executor.renovate_home` |
| 农场 · 鱼塘管理 | 选鱼塘并换网或清塘。清塘单独确认，日常收货和交请求物品另走养护流程 | `fishing.manage_fish_pond` |
| 农场 · 读报告 | 指定农场电脑，查看原生报告 | `farming.read_farm_computer_report` |
| 布置 · 盆栽 | 指定要旋转的盆栽 | `world.rotate_house_plant` |
| 声音 · 歌唱石 | 指定要触发的石头 | `world.play_singing_stone` |
| 声音 · 长笛块 | 指定要调音的长笛块 | `world.tune_flute_block` |
| 声音 · 鼓块 | 指定要调音的鼓块 | `world.tune_drum_block` |
| 布置 · 家具 | 选家具及摆放位置 | `executor.place_furniture` |
| 布置 · 展示牌 | 选牌子及展示物品 | `executor.set_sign_display_item` |
| 布置 · 文字牌 | 选牌子，预览并确认文字 | `executor.edit_text_sign` |
| 娱乐 · 烟花 | 选用哪种烟花和燃放位置，确认消耗 | `executor.use_firework` |

#### AI 可以提出，必要时交给玩家确认的决定

另有 16 条登记要求显式确认，但允许策略提出。按[通用授权检查](../src/StardewAI.Core/Verifier/SafetyPolicyGate.cs)和[单人范围测试](../tests/StardewAI.Core.Tests/SinglePlayerPolicyTrainingScopeTests.cs)，明确读到单人状态时只免去这一层的确认。联机或模式无法确认时需要显式授权。上表的玩家指令来源、房主权限、物品归属及具体操作的附加条件仍须分别核验。下列分组只说明权限，不能据此推断每项已接入界面或可训练。

| 待确认事项 | 要给玩家看的内容 | 对应登记 |
| --- | --- | --- |
| 博物馆、姜岛办事处捐赠 | 交哪件物品，是否动用保留品 | `museum.donate_items`、`executor.donate_museum_item`、`island.field_office_donate`、`executor.donate_field_office_piece` |
| 社区中心 | 哪一包、交哪些物品或支付多少金 | `community_center.donate_bundle_items`、`executor.donate_community_center_item`、`executor.pay_community_center_vault_bundle` |
| Joja | 买会员意味着什么，另列具体开发项目和费用 | `joja.advance_development`、`executor.purchase_joja_membership`、`executor.purchase_joja_project` |
| 农舍升级、建筑施工 | 等级、位置、费用、材料和工期。建筑规划可先提出，实际施工另核验 | `housing.advance_farmhouse`、`executor.purchase_farmhouse_upgrade`、`executor.construct_building` |
| 伴侣关系、对话选项 | 目标角色和关系变化，或将提交的具体回答 | `social.advance_partnership`、`executor.choose_dialogue_response` |
| 金镰刀 | 是否现在领取 | `mining.acquire_golden_scythe` |

#### 另外三处会产生玩家选择

- **某个操作单独要确认。** [动物管理](../src/StardewAI.Core/OptionRegistry/CandidateOptionAvailabilityEvaluator.AnimalManagement.cs)可指定改名、换畜舍、调整繁殖或出售。出售必须提供 `confirm_irreversible_sale`。同一原则适用于上表的[清塘](../src/StardewAI.Core/OptionRegistry/CandidateOptionAvailabilityEvaluator.FishPondManagement.cs)、[破坏性装修](../src/StardewAI.Core/OptionRegistry/CandidateOptionAvailabilityEvaluator.HomeRenovations.cs)和[转账](../src/StardewAI.Core/OptionRegistry/CandidateOptionAvailabilityEvaluator.MultiplayerWallet.cs)。不能用一次“同意管理”代替这些确认。
- **玩家要求原生代打。** 祝尼魔赛车和草原之王按玩法模式区分。玩家要求原生代打时应单独委托，不能把 AI 自用的等价结算当成代打成果。赛车已有[原生实跑记录](CURRENT_WORK_CN.md#kart-native-20261212)，[草原之王的日计划](../src/StardewAI.Core/Training/DailyPlanCompiler.PrairieKing.cs)仍把原生完美代打单列。两者都未计入抓娃娃机那一项。
- **玩家可选的长期安排。** 建议在同一轮盘提供委托目标、分工、资源保留与交换、暂停、改目标、接管和恢复。职业方向、购销和出货预算、礼物对象、机器布置、老虎机和Calico Jack投入等可作为偏好或授权范围。仍须按各项权限执行，不能因“可以让玩家选”就要求单人 AI 每次停下来问。现有权限表中另有 96 条 `PolicyConfirm`、99 条 `NoConfirm`，这些是通用确认分类，不代表已经实现相应偏好设置。

**接入验收建议。** 同一轮盘内把“我要下令”和“有事等我决定”分开显示。浏览、拒绝和退出均不执行。确认后重新核对对象、费用和共享资源，条件变化时把变化告诉玩家再决定。已知单人、联机和模式未知分别验证。未安装附属 Mod 时仍需能查看、确认、拒绝和恢复，语言层不能替玩家确认。

<a id="core-addon-20261212"></a>

## 2026-12-12T17:08:29+08:00 本体与拟人增强附属 Mod 分开交付

按 2026-12-12 用户裁定修订，核对主线 `1decda7f`（#604）。合入后生效。本节决定产品归属和发布依赖。下文保留各项能力的设计与验证要求。

<!-- audit_invalidation: scope=两张归属表及其说明把语言能力列作确定交付项; invalidated_at=2026-12-13T05:50:24+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#language-experiments-20261213; reason=所属模块已确定但能力范围未经试验; historical_only=true -->
> **2026-12-13T05:50:24+08:00 局部修正（合入后生效）。** 本表及下方逐项归属表只界定功能归属。自然语言委托、协商、语气和声线等列举均不构成交付承诺。见[试验后再定](#language-experiments-20261213)。

| 安装范围 | 交付内容 | 单独验收时看什么 |
| --- | --- | --- |
| **Mod 本体** | 二月节点所指向的完美玩家 AI，以及此前设计的全部非 LLM 设置。包括策略与执行相关的可调项、已有结构化交互方式、打断与恢复等基础控制。 | 只装本体，不配置任何 LLM 服务，能配置、运行并恢复核心玩法。完美策略保持可选，按第 3、4 节核实游玩能力。 |
| **拟人增强附属 Mod** | 后续第三、第四层的拟人增强设计，以及全部 LLM 功能与专属设置。包括以人格和共同经历塑造互动、语气与声线表现、自然语言委托及协商。 | 加装后验证增强体验，停用或移除后仍能使用原有非 LLM 设置、读取本体进度并恢复完美策略。附属功能单独验收。 |

<!-- audit_invalidation: scope=把全部 LLM 功能扩张至无文本生成的候选打分; invalidated_at=2026-12-19T19:19:28+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#student-rank-20261219; reason=按模型用途区分动作排序与语言交互; historical_only=true -->
> **2026-12-19T19:19:28+08:00 范围修正。** 上表涉及 LLM 的附属范围只约束语言交互与相关服务。纯动作打分见[本体实验决策引擎](#student-rank-20261219)。

**设置和增强行为分开归属。** 已有的非 LLM 设置即使会影响拟人表现，也继续由本体提供。例如，玩家能直接设置偏好或发出结构化指令。把一句话解释成相同的偏好或委托，才由附属 Mod 的语言交互层处理。附属 Mod 复用本体的指令、权限、策略及执行链，不另建控制角色的通路。未安装附属 Mod、离线或 LLM 调用失败时，本体仍可独立工作。附属记忆、偏好和拟人化训练不得覆盖本体存档事实或完美策略权重。

**二月节点与完美基线分别核验。** 工程目标沿用 2026-10-28 交接记录第 10 节的留存摘要，原生能力判据见下文第 3、4 节。2027 年 2 月中旬的工程静稳态要求架构收敛、端到端闭环可重复、架构级 P0/P1 新增趋稳、故障能在已知模块内处理，并能在暂停一个月后恢复环境、模型与回归。节点至少完成 Stage 1，争取多份独立存档通过 Perfection 100%。单人首次第三年春 1 日原生 21/21 是 Stage 1 里程碑。只有完成第 4 节的原生 Perfection 100% 验证并冻结基线，才能宣称完美玩家能力已完成。二月节点没有强制发版日期，也不要求附属 Mod 同期交付。

**接续顺序。** 继续现有预实验、真人纠正和 Teacher 修复，按 Stage 1 → Stage 2 推进。安装、配置、升级、诊断、长期运行和恢复按各自交付范围验收。本体无需等待拟人增强或 LLM。长期联机对照适配仍按第 5 节保护冻结基线。第三、第四层沿用产品设计含义，不改写工程链的 Stage 编号或 R2 验收层级。本次未重新划分联机基础设施的具体打包方式，也未宣布训练、拆包或发布已完成。

<a id="confirmed-core-settings-20261212"></a>

### 2026-12-12T17:29:40+08:00 逐项确认本体与附属功能

上段“未重新划分联机基础设施的具体打包方式”已失效。用户确认按下表归属，原设计细节见第 6 至 11 节及[陪玩架构](FUTURE_COMPANION_ARCHITECTURE_CN.md)。这是产品范围，联机全量验收不追加到二月节点。

<!-- audit_invalidation: scope=联机基础设施打包归属待定; invalidated_at=2026-12-12T17:29:40+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#confirmed-core-settings-20261212; reason=用户确认非LLM联机基础能力归本体; historical_only=true -->

| 能力 | 本体可独立使用 | 可选拟人增强附属 Mod |
| --- | --- | --- |
| 同场游玩 | 原定三种联机模式、独立 AI 角色、权限、资源预留、接管、打断和恢复 | 依人格和共同经历改变互动表现 |
| 能力与风格 | 新手、普通、老手、完美手动档位。可调策略最优程度、知识、熟练度、主动性、合作、偏好、节奏、允许低效程度和模拟学习比例 | 从相处经历学习个性和适配玩家 |
| 行为调节 | 效率、休闲、探索、恢复、社交模式。保留 0 到 1 的 interaction_need、efficiency_preference、fatigue_estimate、risk_tolerance、novelty_preference | 将人格、情境和对话映射到增强表现 |
| 委托与记忆 | 结构化指令、任务进度、重规划与恢复 | LLM 对话、自然语言委托与协商、情节和对话记忆、语气及声线 |
| 扩展与配置 | 可替换决策引擎、技能扩展、隔离的测试与作弊设置 | 全部 LLM 服务、模型及相关配置 |

<!-- audit_invalidation: scope=把全部 LLM 模型配置扩张至实验决策引擎注册; invalidated_at=2026-12-19T19:19:28+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#student-rank-20261219; reason=按模型用途区分动作排序与语言交互; historical_only=true -->
> **2026-12-19T19:19:28+08:00 范围修正。** 上表涉及 LLM 的附属范围只约束语言交互与相关服务。纯动作打分见[本体实验决策引擎](#student-rank-20261219)。

移除附属 Mod 后保留本体角色、任务状态和手动设置。恢复完美策略无需模型服务。

<a id="human-guided-sequence-20261205"></a>

## 2026-12-05T22:16:59+08:00 人类纠正与模仿提前的局部顺序修订（待合入）

依据2026-12-03用户调整：原预实验不变；提前接收人类游玩、同状态Teacher方案/纠正，并在证据准入后推进模仿与合作学习。原生21/21后接回Perfection100%和剩余原产品计划。原“先单人100%”不能阻止当前真人原件收集、纠正或有证据的早期学习，也不要求先修完Teacher全部逻辑bug；Stage D完整长期联机产品的基线/退出条件保留。旁观纠正不等于已验独立AI body/同场联机，人工协助结果不冒充自治能力。

技术范围与唯一当前接续见[预实验计划](LABORATORY_PREEXPERIMENT_PLAN_CN.md#5-当前技术接续)。本次只改文档，合入后生效；未宣布21/21、Perfection100%、真实联机或模型更新完成。


> **用途：** 本文件是 StardewAI **产品阶段顺序与阶段交接条件**的唯一权威入口。
>
> **用户确认日期：** 2026-10-28。
>
> 若其他文档在“先做什么、后做什么”上与本文件冲突，以本文件为准；其他文档继续保留各自的技术细节和历史证据，不因此失效。

## 1. 文档职责与优先级

- `CURRENT_STATUS_CN.md`：当前事实、指标、WIP、时间预测。
- `goal-conditioned-no-human-teacher-plan.md`：Stage 1 / Stage 2 的 Teacher、Student、21/21 与 Perfection 训练细节。
- `full-chain-task-planning-roadmap.md`：从计划合同到训练、执行、评测的工程链。
- `FUTURE_COMPANION_ARCHITECTURE_CN.md`：Companion body、memory、persona、LLM interaction、multiplayer 等不可返工架构边界。
- **本文件：产品后期阶段的唯一顺序。**

仓库中提到的用户桌面原文件 `stardewai_未来规划，修正部分.txt` 当前没有作为完整原文纳入仓库；本文件只固化已经在仓库中有依据、并由用户再次明确确认的产品顺序，不擅自补写未确认的体验参数。

---

## 2. 产品主线总览

<!-- audit_invalidation: scope=第2节单线施工总览中把所有增强能力串成本体发布前置的部分; invalidated_at=2026-12-12T17:08:29+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#core-addon-20261212; reason=本体与拟人增强改为分别交付; historical_only=true -->
> **2026-12-12T17:08:29+08:00 局部失效。** 下图保留完整陪玩体验的演进顺序。涉及本体能否独立交付时，以[拆分裁定](#core-addon-20261212)为准。

```text
Stage 1：新档 Grandpa 21/21
        ↓
Stage 2：单机原生 Perfection 100%
        ↓
冻结“单机 100% 完美策略基线”
        ↓
Stage D：与玩家长期真实联机，对照训练与决策拟人化
        ↓
补全正式 Multiplayer Companion / 独立 AI body
        ↓
人类能力与经验 Profile：新手 ↔ 普通 ↔ 老手
        ↓
Companion long memory / persona
        ↓
语气 / 声线 / voice behavior 适配
        ↓
外挂式 LLM 人类交互层：Player Language / IntentMediator
        ↓
玩家委托与 AI 自主生活共存
        ↓
安装 / 配置 / 升级 / 诊断 + 长时间 E4
        ↓
stable 1.0
```

**关键纠正：**
- Grandpa 21/21 是 Stage 1 的强基线和训练里程碑，**不是“游玩完全体”交付点**。
- **先完成可独立运行的单机 Perfection 100% 存档，再进入与玩家的长期联机拟人训练。**

<!-- audit_invalidation: scope=将下条先单人100%扩张为任何真人原件/纠正/模仿合作学习的前置; invalidated_at=2026-12-05T22:16:59+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#human-guided-sequence-20261205; reason=用户12月3日提前真人路线且预实验不变，21/21后接回其余原阶段; historical_only=true -->
> **2026-12-05T22:16:59+08:00 局部适用说明（待合入）。** 下条保留Stage D完整阶段的基线要求；任何真人数据都必须等100%的扩张解释失效，早期学习按[本次修订](#human-guided-sequence-20261205)。
- **最终发布 Mod 保留可替换、可启停的 Teacher Provider。** 复合策略只有一个 `StrategicPolicy`：唯一严格 Pareto 解由确定性分支裁决，多个合法不可比较方案由 Student 排序；Teacher 不是并列主脑，只在安全合同要求额外证明而现有证据不足时按需核验或否决。Teacher 的软偏好不能覆盖已证明的确定性结果，其未运行也不会使该证明失效；证据缺失则失败关闭。**这是后续产品阶段的实现与验收，不作为 Stage 1 开训前置，当前并未实现。**
- Stage D 能够“和玩家长期一起玩”只要求一个足够稳定的**原型联机桥**；它不等于后续完整 Multiplayer 产品已经做完。

---

## 3. Stage 1：21/21 单机强基线

目标：从新存档开始，在首次 Year 3 Spring 1 Grandpa evaluation 取得原版精确 21/21。

本阶段继续遵循既有 Teacher / Student 合同：
- Teacher 独立产生或重标监督，不把 Student 自己的选择自动当成正标签；
- hard constraints、Teacher preference、native outcome、Student observation 分栏；
- 只通过唯一 candidate → plan → ActionQueue → Product Executor → fresh verification 链执行；
- 21/21 的正式准入、holdout 与回归标准以训练计划文档为准。

**退出：** 可复现的 Stage 1 checkpoint 与 21/21 新档长跑验收完成。

---

## 4. Stage 2：单机 Perfection 100% 与完美基线冻结

Stage 2 从已准入的 Stage 1 checkpoint **warm-start**，目标是原生 `Perfection tracker = 100%`。

### 4.1 受控扩展
Perfection 不是把新目标一次性全部放给模型。每个新增子目标仍必须补齐：
- 原生规则；
- dependency route；
- transparent input；
- candidate；
- compiler binding；
- native receipt；
- 独立验收与回归。

Student 可以提出新路线；Teacher 可以对到访状态重新验证、重标；模型置信度不能替代未知规则。

### 4.2 继承但不污染
Stage 2 复用 Stage 1 已学到的 farming、economy、routing、timing、resource allocation 等能力；但 Stage 2 的新复杂度不得降低 Stage 1 的 21/21 门槛。

### 4.3 完美基线
当系统能够在**不依赖人工接管**的单机新档中稳定完成原生 Perfection 100%，冻结：
- policy checkpoint；
- feature schema；
- option vocabulary；
- compiler / executor version；
- evaluation corpus；
- 完整依赖和 native receipt authority。

**退出：** 单机原生 Perfection 100% 可重复完成，且 Stage 1 21/21、硬约束和执行正确性无回退。

这一步完成后，才称为**游玩能力完全体 / perfect-policy baseline**。

---

## 5. Stage D：长期真实联机对照适配

这是**单机 100% 完美基线**与最终人类化 Companion 之间的正式桥接阶段。

### 5.1 为什么先在原型联机上训练
Stage D 需要一个足够稳定、能够长期共同游玩的联机原型，但不要求最终 Multiplayer 产品的所有 hosting、权限、同步、发布能力已经完成。

先通过真实共同游玩获得人类协作数据，再用这些数据决定后续完整联机产品的行为层细节，避免先把错误协作假设固化进 Multiplayer 架构。

### 5.2 采集内容
同一真实合作上下文中同时记录：
- AI 的高层决策和执行；
- 玩家的实际操作和决策；
- 玩家对 AI 的打断、接管、纠正；
- 双方角色分工；
- 资源归属与保留；
- 等待、节奏、路线选择；
- 对话或委托上下文；
- fresh native outcome 与恢复结果。

### 5.3 对照训练
只在状态、可见信息、权限和候选集合能够对齐时，生成：
- human-vs-AI preference；
- pairwise / ranking supervision；
- sequence imitation；
- decision fine-tuning；
- 协作节奏与非干扰偏好。

“玩家这样做了”本身不是 Teacher truth；不可比片段只能作为 observation / diagnostic。

### 5.4 学习目标
本阶段主要学习软行为，而不是重新学习游戏规则：
- 分工；
- 主动帮忙与保持不干扰的时机；
- 资源礼让；
- 减少无意义往返；
- 等待和行动节奏；
- 玩家长期稳定偏好；
- 打断后的恢复；
- 合作中的模糊优先级。

Stage D 不能破坏 100% 单机基线。适配必须可关闭、可版本化、可独立回退。

**退出：**
- 单机 Perfection 100% 基线仍可复现；
- 多人硬约束违规为 0；
- 玩家接管需求下降并进入稳定区间；
- 人类化 / usefulness / disruption 有独立评测；
- 适配 profile 可独立开关。

---

## 6. 完整 Multiplayer Companion

Stage D 结束后再补全 Multiplayer 产品能力，而不是把“能一起训练”误当作“联机产品已完成”。

### 6.1 三种角色部署模式
长期目标支持：
1. 玩家开房，本机后台 AI farmhand 加入；
2. AI 主持，玩家加入；
3. 未来服务器托管 AI 角色。

三种模式共享原生多人规则、同一 StrategicPolicy、同一角色状态合同和唯一执行链。

### 6.2 必须补全
- 独立 AI body / farmhand；
- 独立输入通道，不能抢玩家键鼠、焦点、菜单；
- 玩家与 AI 的角色身份；
- 物品与资源 ownership；
- player-reserved goals；
- 角色分工和交换请求；
- pause / interruption / recovery；
- 玩家先拿资源、改地图、完成目标后的 fresh replan；
- 联机同步与恢复；
- 共享资源显式、版本化授权；无授权继续 default-deny。

**退出：** 联机运行不依赖测试 Harness 假设，长期共同游玩可以持续恢复、重新规划，并保持原生多人状态守恒。

---

## 7. 人类能力 / 经验 Profile：新手到老手

完美策略本身与“表现得像什么水平的人”必须分离。

需要独立、可版本化的轴至少包括：
- strategy optimality；
- execution proficiency；
- knowledge visibility；
- communication initiative；
- cooperation relationship；
- personal preference；
- pacing；
- intentional bounded suboptimality；
- “装作新手”的提问 / 学习比例。

产品应能组合出至少：
- **新手型**：知识可见度低、会问、会学习、允许合理失误和低效，但不破坏硬规则；
- **普通玩家型**：正常知识、正常节奏、有限优化；
- **老手 / veteran 型**：高知识、高执行熟练度、高前瞻，仍服从玩家协作和资源边界。

这些 Profile 不能通过篡改 perfect-policy 训练标签实现；完美基线必须始终可选。

---

## 8. Companion long memory / persona

策略轨迹、执行回执、Companion memory 是三套不同数据。

长期记忆至少要求：
- save / actor / date / provenance / version；
- 共同经历记录；
- 摘要与长期压缩；
- 遗忘；
- 冲突修正；
- 可审计的事实来源。

Persona 只能决定：
- 表达方式；
- 关注点；
- 主动性；
- 稳定偏好；
- 合作风格。

Persona 不能改写已发生事实，也不能覆盖 TransparentBridge 的权威状态。

---

## 9. 语气 / 声线 / Voice behavior

<!-- audit_invalidation: scope=第9节预先固化语音规格、映射和接口; invalidated_at=2026-12-13T05:50:24+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#language-experiments-20261213; reason=输出形式和时机尚待实测; historical_only=true -->
> **2026-12-13T05:50:24+08:00 局部修正（合入后生效）。** 下文的固化清单和冻结时点失效。表达层不得改写游戏事实或策略标签的限制保留。见[试验后再定](#language-experiments-20261213)。

语气、声音、声线风格属于可关闭的人类化输出层，与策略正确性分离。

本阶段固化：
- voice / tone profile；
- communication/personality 映射；
- 不同人类 Profile 对应的表达节奏；
- consent controls；
- 可关闭、可替换的语音实现接口。

具体 TTS、声线合成或供应商实现不是当前 Canonical 顺序的一部分，可在进入本阶段时另行冻结规格；任何声音实现都不得反向改变游戏事实或策略标签。

---

## 10. 外挂式 LLM 人类交互层

<!-- audit_invalidation: scope=第10节把语言接入流程及参与清单当作正式规格; invalidated_at=2026-12-13T05:50:24+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#language-experiments-20261213; reason=缺少时延和语境判断证据; historical_only=true -->
> **2026-12-13T05:50:24+08:00 局部修正（合入后生效）。** 下方流程图和参与清单仅为历史候选。权限、事实来源和本体独立运行约束继续有效。见[试验后再定](#language-experiments-20261213)。

LLM 用来处理**人与 Companion 的交互**，不是用来直接操纵游戏原语。

正式边界：
```text
玩家自然语言 / 对话
→ Player Language / IntentMediator
→ 类型化 player_intent / goal / preference / temporary parameter
→ StrategicPolicy / Planner
→ Compiler
→ Product Executor
```

LLM 可以参与：
- 位置口语理解；
- 自然语言委托；
- 临时参数和偏好解释；
- 主动对话；
- 物品交换请求；
- 合作任务协商；
- 长期记忆检索后的对话表达。

LLM **不得**：
- 直接控制 WASD、菜单、工具或 primitive input；
- 直接改游戏状态；
- 绕过权限、ownership、reservation、hard constraint；
- 用语言模型记忆冒充游戏事实。

无网络或 LLM 不可用时，仍保留简单量化协议和核心游戏能力作为降级路径。

---

## 11. 玩家委托与 AI 自主生活共存

最终 Companion 不是单纯的命令机器人，也不是不理玩家的全自动 Bot。

需要同时支持：
- AI 自己的长期生活计划；
- 玩家临时委托；
- 玩家改变目标；
- 玩家接管或打断；
- AI 主动提出协作；
- 资源与角色分工；
- 完成委托后恢复自主计划。

委托和自主行为都走同一权威状态、策略和执行系统。

---

## 12. 发布工程与 stable 1.0

<!-- audit_invalidation: scope=第12节要求本体stable 1.0同时完成全部陪玩与LLM能力; invalidated_at=2026-12-12T17:08:29+08:00; superseded_by=COMPANION_PRODUCT_ROADMAP_CN.md#core-addon-20261212; reason=本体与拟人增强改为分别交付; historical_only=true -->
> **2026-12-12T17:08:29+08:00 局部失效。** 下列清单用于回看完整组合体验。附属 Mod 的拟人化和 LLM 条目已移出本体发布条件，本体自身的稳定性和原生验收仍保留。见[拆分裁定](#core-addon-20261212)。

stable 1.0 至少同时要求：

```text
长期策略稳定
+ 单机 Perfection 100% 完美基线
+ 关键决策按需 Teacher 复核与失败关闭
+ 长期联机拟人适配
+ 独立 AI body / farmhand
+ 完整 multiplayer / interruption / recovery
+ 人类新手—老手 Profile
+ Companion memory / persona
+ 语气 / 声线层
+ Player Language / IntentMediator / 外挂式 LLM interaction
+ 玩家委托与自主生活共存
+ 安装 / 配置 / 升级 / 诊断
+ 长时间 E4
```

如果最终只得到一个极强的 Stardew Valley automation framework，而没有共同在场、连续记忆、人类化协作和长期共存体验，则工程能力很强，但产品目标仍未完成。

---

## 13. 防止再次混淆的命名规则

- **Stage 1 / Stage 2**：只用于单机训练课程（21/21 → Perfection 100%）。
- **Stage D**：固定指单机 100% 基线之后、完整 Multiplayer 产品之前的长期玩家联机对照适配。
- `full-chain-task-planning-roadmap.md` 中的 Stage 编号属于工程链编号，不得再拿来推断完整产品顺序。
- “perfect-policy baseline”从本文件起统一指**已通过原生 Perfection 100% 的单机冻结基线**；只有 21/21 不得使用这个称呼。
