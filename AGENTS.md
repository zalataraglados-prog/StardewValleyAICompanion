# StardewAI 项目接续

先查[当前工作](docs/CURRENT_WORK_CN.md) 和 [当前状态](docs/CURRENT_STATUS_CN.md) 顶部有效条目，再按[文档总目录](docs/DOCUMENTATION_INDEX_CN.md)找归属文件。保留用户声明的暂停状态和任务范围。历史启动命令、旧队列和已通过的局部测试都不能恢复暂停的任务。

## 涉及游戏决策、执行或验收的改动

- 开工先读[玩法纠错与交接](docs/DOCUMENTATION_MAINTENANCE_CN.md#gameplay-review)。Teacher 的当前顺序只在[实验室计划](docs/LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-recovery-20261231)维护。
- Teacher 与千问共用套件的工作先按[同一计划](docs/LABORATORY_PREEXPERIMENT_PLAN_CN.md#teacher-recovery-20261231)独立验收。分别记录套件故障与引擎取舍，受影响的结果不得用于评分或学习。
- 先写游戏里该发生什么、什么情况下必须拒绝、依据来自哪里。按游戏机制找同类动作，沿实际调用检查**漏掉的合法选择**与**放过的非法选择**。保留硬约束和原有扩展入口。
- 交付按[变更说明](.github/pull_request_template.md)写明实际验证范围、最早分歧和剩余问题。用工具直接建 PR 时也沿用这些问题。技术事实公开，原始存档、个人信息和内部协作记录留在仓库外。
- 编辑和交接遵守[文档规范](docs/DOCUMENTATION_MAINTENANCE_CN.md)。普通文档、构建和无关改动说明各自的验证即可，无需启动游戏。
