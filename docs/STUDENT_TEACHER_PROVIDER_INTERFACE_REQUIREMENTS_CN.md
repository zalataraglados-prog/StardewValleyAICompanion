# Student / Teacher Provider 接口要求（Canonical Requirements）

> **2026-12-21T21:01:48+08:00 · #614 适用范围（合入后生效）。** Teacher、Student 及影响权重取舍的评测工作均受保护，适用[核心与外围任务边界](DOCUMENTATION_MAINTENANCE_CN.md#ai-access-scope-614)。此条只管研发访问，运行时接口合同保持不变。

> **2026-12-21T17:41:04+08:00 研发访问范围补充。** Provider 可替换性不授予任何模型访问仓库或核心研发资产的权限；涉及实际模型及配额、研发调用和交接，先遵守[研发 AI 访问限制](DOCUMENTATION_MAINTENANCE_CN.md#ai-access-policy-20261221)及 #614。既有运行时权限、正式训练准入及验收要求不变。

> **2026-11-25T20:04:00+08:00 执行进度。** 下方单人作用域修补已随#599合入`c15d3e7e`，不再待合入。实验室已通过受限两类动作的Product／独立Teacher产数闭环，2行只覆盖一个train存档日；模型定型、实际Provider与整机8GiB等要求各自保留，不由该局部验证替代。[304接续与证据范围](CURRENT_WORK_CN.md#2026-11-25t2004000800-实验室产品产数与副屏显示304)。

> **2026-11-25T16:38:00+08:00 单人作用域纠正（待合入）。** 不能把联机／玩家确认的保守全局名单当成单人训练与游玩的完整准入。实验室按明确训练模式和运行时原生联机状态分别修正消费者，只取消确认这一项带来的误挡；模型不能自行声明游戏权限，命令专用、物品归属、原生事实及独立监督仍各按其合同处理。旧 Museum 功能证据保留；等待参照仍不能伪装成原策略负例。[实际修补范围](museum-policy-input-admission.md#2026-11-25t1638000800-single-player-scope-correction)。

> **2026-11-24T22:40:29+08:00 执行并行化。** 按用户裁定，工程交接正常进行，本机长周期验证测评与数据准备、Provider/模型实验并行，不等待完整三年资源方案再接手。正式定型结论仍须基于冻结真实输入并保持validation选择与test独立；真实输入未齐时仅可登记工程预实验。实际正式manifest/启动、低配与权限门保留。[300现行分工](GLOBAL_DAILY_PLAN_CONTINUATION_CN.md#正常交接与本机并行验证300)

> 本文件只规定可替换性、权限边界和验收要求，不规定 API 形状、进程模型、序列化格式、模型架构、训练框架、损失函数或超参数。具体设计由实现者 / Codex 通过实验和工程约束决定。

> **2026-11-13 执行归属：** 按[#569](https://github.com/zalataraglados-prog/StardewValleyAICompanion/issues/569)，主线先交付开训前工程接线、原生验收／对账、可重放语料来源及现有入口说明，在正式manifest前交给前瞻实验室。实验室负责当前电脑D盘上的模型定型／实验、配置验证、正式训练和训后评估；旧电脑承担实际Student＋游戏／SMAPI整机8GiB验收。具体工程缺口回交主线修复。本文件的可替换性、权限和准入条件不因职责移交而降低，接口实现可用不代表模型选型或训练已完成。

## 1. 目标

StardewAI 的策略学习层必须允许第三方在不修改确定性游戏执行底座的前提下，独立替换：

- Student provider；
- Teacher provider；
- 二者的数据来源或模型实现。

运行时不得假设 provider 一定来自当前仓库内置实现，也不得要求 Student 与 Teacher 必须成对使用同一种实现。

## 2. 固定权限边界

无论 provider 如何替换，下列权威继续属于 StardewAI 确定性核心：

- authoritative state / candidate construction；
- hard constraints、权限、reservation、不可逆操作门；
- Planner / Compiler；
- Product Executor；
- fresh native verification / receipt；
- 正式 evidence / coverage admission。

Student provider 只能在核心提供的合法候选范围内返回策略偏好结果；不能新增合法性、绕过约束或直接执行游戏动作。

Teacher provider 负责训练期独立监督、重标、比较或不可满足结论；在最终产品中，还需支持**声明作用域内的关键决策复核、证据不足时否决和须重新准入的安全替代建议**。它不得直接改写游戏状态、扩张合法候选集、绕过正式 evidence gate 或接管 Planner/Compiler/Executor；也不得凭自身评分或软偏好覆写已证明的唯一 strict-Pareto 确定性选择。若发现权威状态/候选/ledger 或证明前提不一致，必须失败关闭并 fresh replan。Student 的高平均正确率不能替代关键决定的可验证保证。

最终发布 Mod 应装配一个可启停、可替换的 Teacher Provider，不要求每个普通动作调用它。Teacher 必须允许被显式禁用；玩家选择 Joja 等不使用 Community Center Teacher 的路线时不得强制调用内置 Teacher。**已有充分确定性证明的决定，不因 Teacher 禁用、缺失或未调用而失效。** 只有具体安全合同确需补充独立核验、而现有证明不足的高风险决定，才要求经准入的按需复核；复核禁用、超时、无结论或与证据冲突不能被视为通过，应失败关闭或进入明确授权的人工处理路径。Teacher 的意见本身不是 100% 正确的证明。

## 3. Provider 可替换性要求

接口设计必须满足：

- Student 与 Teacher 可以独立替换、独立版本化、独立启停；
- provider 实现与来源对核心透明，核心只依赖稳定合同；
- provider 不得通过隐藏共享状态要求绑定到当前内置 Student / Teacher；
- provider 输入只能包含其角色被授权看到的信息；
- provider 输出必须能被核心验证、归因和拒绝；
- provider 版本、实现身份和关键输入/输出必须进入可重放 provenance；
- 接口或能力不兼容时必须 fail closed，不能静默降级成另一种语义；
- 正式训练、评测和运行时必须能够明确记录实际使用的 provider；
- 替换 provider 后，既有 Planner / Compiler / Executor / native verifier 不应需要随 provider 重写。

本文件不规定上述要求应通过库接口、进程边界、RPC、文件协议或其他方式实现；由 Codex 设计并给出理由。

## 4. 开训前模型定型实验要求

达到正式训练 coverage / reconciliation 门后、formal training manifest 生成前，Codex 必须基于冻结数据完成模型定型实验。

实验必须：

- 自行决定需要比较的模型方案、结构和超参数搜索方法；
- 把当前实现作为可比较基线，但不得被审计文档预设最终模型族；
- 使用 validation 选择方案，保持 test 独立；
- 给出唯一推荐的正式 Student 配置，或明确证明现有基线仍应保留；
- 报告足以复现实验的代码、数据、随机性、配置和结果身份；
- 证明推荐方案在策略质量、稳定性、资源成本和可部署性之间满足项目要求；
- 验证所选 Student 可通过本文件定义的可替换 provider 合同运行。

审计文档不预设网络类型、层数、宽度、embedding、loss、optimizer、learning rate、batch、量化或其他模型细节；这些结论必须由 Codex 实验产生。

## 5. 部署约束

训练允许使用 RTX 5070 Laptop GPU。

正式产品推理必须：

- 不把 CUDA、独立 GPU 或训练机硬件作为必要条件；
- 能在《Stardew Valley》最低配置级 CPU / 图形环境上运行；
- 在游戏、SMAPI、StardewAI runtime、实际 Student 以及**启用时的按需 Teacher 复核组件**同时运行时，整机内存预算不超过 **8 GiB**；
- 不因替换 Student / Teacher provider 而提高确定性核心的最低运行要求，除非未来产品规范显式变更。

Codex 自行设计基准、采样方式和具体性能阈值，并在模型定型报告中证明推荐实现满足该约束。

## 6. 开训前 Provider 与模型验收

开训前至少必须证明：

1. provider 合同已经实现并版本化；
2. 内置 Student 可通过该合同运行；
3. 一个与内置实现不同的替代 / mock Student 能在不修改确定性核心的情况下接入并完成合同级测试；
4. Teacher 可独立替换或禁用，且不会改变硬权威边界；此处仅验证 Provider 契约，不要求已实现产品运行时的按需 Teacher 复核、否决或高风险故障矩阵；
5. provider 身份与输出能够被正式 provenance / manifest 绑定；
6. Codex 已完成模型定型实验并提交可复现结论；
7. 所选正式 Student 通过低配 / 8 GiB 整机部署约束。

这些**开训前要求**全部满足后，才允许进入 formal training manifest 与 training-ready preflight。

## 7. 最终产品 Teacher 复核验收（非开训前置）

最终 Companion 需要在统一 `StrategicPolicy` 内按需调用可替换、可禁用的 Teacher Provider，复核明确声明需要额外证明的关键决策；不得创建第二套候选合法性、规划或执行链。必须验证：已证明的唯一 strict-Pareto 解不被 Teacher 的软偏好覆盖，也不因 Teacher 未运行而降级；额外证明不足时，启用/禁用、超时、错误或互相矛盾的 Teacher 结果均不得静默放行；发现状态或证明漂移须失败关闭并 fresh replan。教师意见只有在既有硬约束和同一候选身份下才能成为有界复核证据。

本节属于**发布版产品能力与运行时验收**，不提升或阻塞 Stage 1 的 `19/19`、`11/11`、Provider 模型选择、formal training manifest 及训练数据准入；具体触发阈值、调用策略、性能实现由产品阶段设计和原生验证确定，当前不宣称已实现。

<a id="student-protocol-20261219"></a>

## 2026-12-19T19:19:28+08:00 实验排序接口（待合入）

基线 `d1fd8fbe`。本节记录[后端实现](../src/StardewAI.Backend/ExperimentalStudents.cs)，仅用于[可替换引擎预实验](LABORATORY_PREEXPERIMENT_PLAN_CN.md#student-switch-20261219)。它不改变上文对正式 Provider 的要求。

1. 只在可信本机启动后端，设置 `ExperimentalStudents__Registry` 指向本机 JSON 数组文件。留空表示关闭。每项含 `id`、`version`、`executable`（绝对路径）、`arguments`（字符串数组）、`timeoutSeconds`（1 至 300）。路径和参数仅由主机配置，模型以主机用户权限运行，只接入可信程序。更换配置后重启后端。
2. `GET /api/v1/planner/students` 列出注册标识、版本与已加载项。向 `POST /api/v1/planner/baseline/rank-options` 传入最新 `state_hash`、目标、候选范围和 `experimental_student_id`。省略该字段保持原行为。显式传 `default` 先卸载再按原参数排序，原基线仍需训练报告或数据集。只卸载用 `POST /api/v1/planner/students/release`。实验引擎不能与检查点混用或代替必选检查点。
3. 每次打分通过标准输入输出传一行 UTF-8 JSON。请求有 `request`、`engine`、`version`、`goal`（已解析）和 `actions`（1 到 1024 项，字段见[投影](../src/StardewAI.Core/Training/StructuredPolicyFeatureEncoder.cs)）。原样返回前三项，附 `scores` 数组，每项形如 `{"index":0,"value":0.25}`，下标从零起，逐项覆盖且分数有限。没有可评分候选时不调用。超范围返回前三项和 `"error":"unsupported"`。日志写标准错误。输入结束应释放资源并退出。
4. 错误配置或冲突请求拒绝，过期快照返回 409，超范围返回 422，错误回包返回 502，超时返回 504。不会改投其他模型。确定性核心保留动作准入、存档边界、剧情打断、强制恢复和编译执行权。
5. [千问适配器](../tools/StardewAI.ExperimentalStudent/worker.py)使用 Python 3.11、NumPy 和 llama-cpp-python 0.3.37。参数为 `["-B","-u","<worker.py绝对路径>","<配置文件绝对路径>"]`。配置含同一 `id`、`version`、`model`、`modelSha256`、`head`、`headSha256`、`architecture`（qwen3 或 qwen3moe）、`layers`（GPU 层数，0 表示 CPU）。可选 `pythonPaths` 和 Windows `dllPaths` 为本机依赖目录数组。GGUF 必须与经过验证的 NPZ 评分头配套。评分头提供 `columns`、`nscale`、`hscale`、`hybrid`，只读取隐藏向量与结构化数值，不生成回答。仓库不含权重。对应身份见[机器记录](../experiments/r2-lab-evidence/20261219/student-switch-probe.json)。
