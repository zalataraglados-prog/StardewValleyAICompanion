# Skill Experience Source Audit

Scope: vanilla runtime `gainExperience` call sites from the local Stardew Valley decompile. This is an implementation inventory, not a claim that every source is already a candidate or runtime-verified.

<a id="xp-review-20261231"></a>

## 练级首批验收示例

**2026-12-31T01:40:43+08:00（北京时间，合入后生效）** · 对照主线 `13c0fca5`、[复盘 A01–D01](TEACHER_REPAIR_REVIEW_20261231_CN.md#findings)与[样本范围及来源指纹](../experiments/r2-lab-evidence/20261231/teacher-workflow-review.json)。后者的 Git 原文 SHA-256 为 `2e3099b724a44896ffe329cf333c6008e674ca630c1d32aa304958efb59b5a73`。本节整理既有记录，不表示已改生产代码。

| 从哪里查 | 这次能确认什么 | 恢复工作后要补什么 |
| --- | --- | --- |
| 从游戏找会给经验的行为 | 原版 1.6.15 的 57 处调用中，45 处游戏机制分布在 25 个方法，另有 11 处调试、1 处通信转发。传给技能函数的数值要继续查到接收端实际生效为止 | 从每种收益回查产生它的动作、条件、默认日程和执行结果。检查动物手动抚摸等根本没被单列的行为。区分调试、转发、实际零增量和玩家授权，不把所有调用都开放成自主动作 |
| 从日程反查输入 | 练级目录列 21 个选项。专项表中 123 行有 97 行可单独对比，覆盖 18 个选项。26 行依赖原任务参数，单列保留。可比记录里 48 行符合本次同地图时限拒绝的判据，含校准动作，不能计成 48 个独立缺陷 | `mining.reach_depth` 须带回原任务核查。`farm.load_supported_machine_input`、`executor.break_current_location_resource_clump` 在本表无单项样本。先查它们实际用途及授权，不能用其他选项的通过结果代替 |
| 用实物核对结果 | 春二第 5 轮只验证过单项资格。第 6、8 轮的两次实际砍树分别让采集经验增加 16 点。两轮单独对照均为原样拒绝、只补时间拒绝、只传成功条件拒绝、两者齐全才可选 | 由真实候选生成器传递条件，不在验收输入中手填答案。核对正常日程、重排、专项比较、执行结果。树干、树桩、中断分别计，不能把 16 固定给所有树 |
| 查反例和以后会不会再漏 | 现有正例能说明缺了哪项输入，还没证明正式日程已经修好 | 拿够时间与不够时间、可达与不可达、能装下与满包的相邻状态作对照。带入至少一种其他采集动作。保留校准隔离、资源预留和现有[退出条件](#exit-conditions)。用实际测试发现及执行记录确认新的回归会被运行 |

统计时每一种来源、每一个选项、每条样本分别计数。三者有多对多关系，不能相除得到完成率。这里仅列已核对的范围，后续新增选项、遗漏来源以及同类复发按[交接规范](DOCUMENTATION_MAINTENANCE_CN.md#gameplay-review)接续。

<!-- audit_invalidation: scope=下表将钓鱼宝箱、普通矿石及巨型作物的幸运调用视为生效经验，以及将候选字段齐全视作练级已接通的解读; invalidated_at=2026-12-31T01:40:43+08:00; superseded_by=skill-experience-source-audit.md#xp-review-20261231; reason=原版接收端忽略技能5且专项证据不覆盖每日入口; historical_only=true -->
> **2026-12-31T01:40:43+08:00 局部修正。** 下表保留原版动作、早期专项结果和仍待实机验证的范围。幸运调用不会增加实际幸运经验。真实采矿、钓鱼、掉落及幸运对概率的作用分别核对。树、地上采集等行的已覆盖说明限于当时所测，不能据此断定每日练级方向可选。

## Covered Candidate Families

| native source | skills | current coverage |
|---|---|---|
| `FishingRod.pullFishFromWater` and fishing treasure completion | Fishing, conditional Luck | transparent bounded candidate evidence and observed runtime deltas |
| `GameLocation.breakStone` and `MineShaft.checkStoneForItems` | Mining, conditional Luck | transparent current-stone bounds in rolling mining candidates |
| `GameLocation.monsterDrop` | Combat | exact current native-monster candidate evidence |
| `Crop.harvest` | Farming or Foraging | exact current ordinary crop candidate evidence; hoe-harvest ginger stays outside this executor |
| `Crop.hitWithHoe` / `HoeDirt.performToolAction` ginger branch | Foraging | exact current ginger identity, Hoe slot, energy, `(O)829 x1` debris, soil after-state, and `+7` XP flow through a dedicated candidate/compiler/native-tool chain. Hidden/silent isolated matrix passed dry standard-tool collection, rainy Efficient full-inventory world-debris retention, and insufficient-energy upstream exclusion on 2026-07-30. |
| `Bush.performUseAction` / `Bush.shake` | Foraging for ordinary berries; none for tea/walnut branches | every exact current `largeTerrainFeatures` Bush exposes footprint, size/age/shelter/readiness/bloom/cooldown, branch, exact output, Botanist quality, `1 + ForagingLevel / 4` berry quantity and matching XP, and golden-walnut tracker key; candidate/compiler bind a reachable perimeter action tile; runtime uses native `checkAction` and verifies offset, combined debris/inventory output, XP, and nut tracker without direct mutation. Hidden/silent isolated 2026-07-30 matrix passed ordinary quality-zero berries, Botanist iridium berries, tea, mutex-backed golden walnut, already-collected exclusion, and shake-cooldown exclusion. |
| `GiantCrop.performToolAction` | Luck | exact current complete-giant-crop evidence |
| `Tree.performToolAction` / `performTreeFall` | Foraging | exact current tree/moss evidence |
| ordinary stump and hollow-log `ResourceClump.performToolAction` | Foraging | exact farm resource-clump evidence |
| spawned-object `GameLocation.checkAction` / `OnHarvestedForage` | Farming and/or Foraging | exact current pickup evidence |
| twig and artifact/seed-spot `Object.performToolAction` | Foraging | exact current typed-clear evidence; eligible unseen-secret-note artifact outcomes remain fail-closed |
| `CrabPot.checkForAction` | Fishing | exact ready output, deterministic `Book_Crabbing` doubling, inventory gate, `+5` XP, bait/reset state, and native interaction evidence; the ambient RNG catch-size argument is recorded at execution |
| `MilkPail.DoFunction`, `Shears.DoFunction`, and compatible `FarmAnimal` interaction | Farming | all outdoor and animal-house animals expose live eligibility, output quality/unit state, Animal Cracker quantity, tool slot, inventory gate, stats, `-4` energy, `+5` friendship, and `+5` Farming XP; candidate, compiler rebind, moving-target native executor, and both isolated tool smokes are verified |
| `Pan.DoFunction` / `Pan.getPanItems` | Mining and Foraging | active ore point, exact Pan upgrade/enchantments, luck/DaysPlayed/TimesPanned inputs, native deterministic reward multiset, aggregate inventory acceptance, direct ore/diamond receipt stats, Mining XP, Foraging XP, and post-use point status are projected; generic `Farmer.OnItemReceived` quest/special-order/collection callbacks and upgraded-Pan respawn use explicit runtime-observed status; compiler rebind and native copper/steel smokes are verified |
| `FishPond.doAction` output harvest and `ResolveNeeds` request completion | Fishing | every exact vanilla pond exposes output/request branch priority, edge interaction geometry, output unit-state/inventory acceptance, toolbar-bound request items, population-gate before/after state, and exact Fishing XP (`10 + floor(output price * 0.04)` or `20 + SpawnTime * 5`); compiler rebind, native `GameLocation.checkAction`, inventory/pond/XP verification, and isolated output/request smokes are verified; generic output receipt callbacks remain explicitly runtime-observed |
| mine treasure `Chest` collection | Luck call site, effective XP zero | every loaded ordinary-Mine/Skull-Cavern reward chest exposes exact chest/reward identity and native lifecycle; candidate/compiler/runtime chain is implemented. Decompiled `gainExperience(5, 25 + mineLevel)` is ignored by `Farmer.gainExperience` for skill 5, so the exact observed Luck XP delta is zero rather than a trainable skill gain. Hidden/silent isolated matrix `runtime-mine-reward-chest-smoke-20260730-004220` passed an ordinary/remixed reward, the floor-100 Stardrop, and a forced two-chest Skull Cavern layout. Quarry Mine and Volcano rewards remain separate action families. |
| Green Rain bush-like `ResourceClump` destruction | Foraging | every exact loaded vanilla index-44/46 clump exposes footprint, Axe slot/damage/hits, exact `+15` XP, day/save/anchor-seeded Moss/Fiber/Mossy Seed outputs, and bounded global-RNG secret-note probability without consuming RNG; candidate/compiler/native executor rebind and verify deterministic effects; hidden isolated ordinary and special-order task-attached runtime validation passed |
| machine `ExperienceGainOnHarvest` | data-selected skill(s) | every loaded machine row exposes the raw token string, every parsed/skipped pair, aggregate effective deltas for all vanilla skill indexes, Luck/nonpositive sink behavior, and the exact order-sensitive Mastery XP delta. Ready-output candidates preserve structured multi-skill JSON; compiler and runtime reparse current machine data and verify all six experience slots plus `MasteryExp`. Hidden/silent isolated vanilla matrix `runtime-machine-output-smoke-20260729-234047` passed a real native-configured machine plus no-config, mixed valid/invalid token, Luck/nonpositive sink, and order-sensitive Mastery-threshold cases. |
| `Object.readBook` through `Object.performUseAction` | one skill, skills 0-4, or no skill depending on current item branch | every inventory category `-102/-103` object exposes the exact native branch: skill book `250`, repeated tagged power book `100`, repeated untagged power book `20` to skills 0-4, Purple Book `250` to skills 0-4, first power-book stat/mail/Well Read consequences, or first Queen of Sauce recipe set. Native tag enumeration order, sequential Mastery XP, permanent skill-level transitions, ordered `newLevels` additions, one-item consumption, Well Read achievement/hatter-mail/dialogue side effects, and custom override blocks are preserved through candidate/compiler/runtime. A bounded wait follows the native one-second reading animation before another action may run. Hidden/silent isolated vanilla matrix `runtime-book-reading-smoke-20260729-220458` passed all six branches plus Well Read; custom override and blocked-gate runtime negatives remain pending. |

## Remaining Runtime Validation

<!-- audit_invalidation: scope=Remaining Runtime Validation 首句关于没有遗漏机制的结论; invalidated_at=2026-12-31T01:40:43+08:00; superseded_by=skill-experience-source-audit.md#xp-review-20261231; reason=FarmAnimal.pet 首次有效手动抚摸的耕种经验未作为独立日常工作覆盖，既有动物产物和管理操作不能替代; historical_only=true -->
> **2026-12-31T01:40:43+08:00 部分失效（合入后生效）。** 以下“没有遗漏机制”的旧结论撤回。手动日常抚摸与挤奶、剪毛、改名、出售是不同的事。详见[本次复核](#xp-review-20261231)与 [D01](TEACHER_REPAIR_REVIEW_20261231_CN.md#findings)。旧测试和原生验收要求保留。

The local-decompile non-debug `gainExperience` call-site enumeration has no remaining mechanical candidate family. Static coverage is not runtime completion: focused/full regression and isolated native smokes for the runtime-pending rows above are still required.

## Non-Policy Sources

- `DebugCommands` XP calls are fixture/debug-only and must never become policy candidates.
- `Multiplayer.globalChatInfoMessage` XP forwarding is transport for an already selected source, not a separate action family.
- `Farmer.gainExperience` is the sink, not a source.

## Exit Conditions

1. Every non-debug vanilla call site above maps to a covered candidate family or an explicit unavailable reason derived from current state.
2. Every enabled candidate carries structured skill id, minimum, maximum, condition, and projection status fields; multi-skill actions carry one row per skill.
3. The action compiler rebinds those fields from a fresh snapshot.
4. Runtime records observed before/after XP for every projected skill and keeps executor failures out of strategy reward.
5. Focused and full regressions plus isolated native smokes pass before `family_coverage_partial` can become complete.
