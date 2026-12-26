using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.GoalConditionedBootstrap;

internal static partial class BootstrapSelfTest
{
    public static void RunAcquisitionRouteDispatch()
    {
        var snapshot = AcquisitionDispatchSnapshot();
        var ranked = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            new CandidateOptionAvailabilityEvaluator().Evaluate(
                snapshot,
                new[] { "foraging.harvest_bushes" },
                true));
        var requirement = BushRequirement();
        var ledger = new StrategyCommitmentLedger
        {
            LedgerId = "ledger.dispatch.self-test",
            Revision = 1,
            SourceStateHash = snapshot.StateHash
        };
        var rebuilt = AcquisitionRouteDispatchCompilationBuilder
            .RebuildVerifiedCurrentCandidates(
                snapshot,
                ledger,
                "grandpa.stage1.21_points",
                requirement,
                new[] { "foraging.harvest_bushes" },
                ranked,
                out var rebuildReasons);
        Require(rebuilt.Length == ranked.Length && rebuildReasons.Length == 0,
            "Untampered live ranking did not reproduce from the transparent snapshot.");
        VerifyMonsterDropRankingRebuild();
        VerifyRadioactiveOreRankingRebuild();
        VerifyBushCurrentRouteCandidateIndex();
        VerifyArtifactSpotCurrentRouteCandidateIndex();
        VerifyCommunityCenterRewardCurrentRouteCandidateIndex();
        var driftedRanking = ranked.Select(CloneCandidate).ToArray();
        driftedRanking[0].Parameters = driftedRanking[0].Parameters
            .Select(parameter => parameter.Name == "target_tile_x"
                ? new SmallModelActionParameter
                {
                    Name = parameter.Name,
                    Value = "999"
                }
                : parameter)
            .ToArray();
        var rejected = AcquisitionRouteDispatchCompilationBuilder
            .RebuildVerifiedCurrentCandidates(
                snapshot,
                ledger,
                "grandpa.stage1.21_points",
                requirement,
                new[] { "foraging.harvest_bushes" },
                driftedRanking,
                out var driftReasons);
        Require(rejected.Length == 0 && driftReasons.Contains(
                "ranking_endpoint_candidate_evidence_mismatch",
                StringComparer.Ordinal),
            "A ranking with drifted transparent candidate evidence was admitted.");

        var source = ranked.Single(value => value.Kind == "harvest_bush");
        source.Rank = 999;
        source.Score = 999_999;
        source.ModelScore = 999_999;
        source.ExpectedReward = 999_999;
        source.EstimatedTicks = 120;
        var faster = CloneCandidate(source);
        faster.CandidateId += ":faster";
        faster.Rank = 10_000;
        faster.Score = -999_999;
        faster.ModelScore = -999_999;
        faster.ExpectedReward = -999_999;
        faster.EstimatedTicks = 60;

        var lowered = BushLowering();
        var matches = AcquisitionRouteDispatchCompilationBuilder
            .SelectCandidates(
                requirement,
                lowered,
                snapshot,
                new[] { source, faster });
        Require(matches.Length == 2 &&
                matches[0].Candidate.CandidateId == faster.CandidateId,
            "Acquisition dispatch selection used learner rank or score instead of deterministic live cost.");

        var compilation = AcquisitionRouteDispatchCompilationBuilder.Compile(
            "grandpa.stage1.21_points",
            requirement,
            lowered,
            matches[0],
            snapshot,
            ledger,
            "portfolio.dispatch.self-test",
            1,
            new string('a', 64));
        Require(compilation.DispatchReady &&
                compilation.ActionQueue is not null &&
                compilation.ActionQueue.Status == "pending" &&
                compilation.SelectedRouteOptionRole ==
                    "terminal_transition" &&
                compilation.TerminalReceiptEligible &&
                !compilation.FreshReplanRequiredAfterSuccess &&
                !compilation.UsesLearnerRankOrScore &&
                !compilation.FormalTrainingAuthorized,
            "Exact source-bound acquisition route did not compile to a pending native queue.");
        var queue = compilation.ActionQueue ?? throw new InvalidDataException(
            "Acquisition dispatch self-test queue is null.");
        var item = queue.Items.Single();
        Require(item.OptionId == "executor.harvest_bush" &&
                item.NormalizedCommand.CommandType == "compiled_action_steps" &&
                item.NormalizedCommand.Parameters.Any(value =>
                    value.Name == "acquisition_endpoint_option_id" &&
                    value.Value == "foraging.harvest_bushes") &&
                item.NormalizedCommand.Parameters.Any(value =>
                    value.Name == "acquisition_source_candidate_id" &&
                    value.Value == faster.CandidateId),
            "Expanded native queue lost its authoritative route lineage.");
        VerifySequentialNonReboundQueueReceipt(
            snapshot,
            queue,
            faster.CandidateId);

        VerifyCropPlantingSupportingTransition();
        VerifyMachineInputSupportingTransition();
        VerifyMachineCapacitySupportingTransition();
        VerifyShopPurchaseStageRoles(requirement, lowered, snapshot, source);
        VerifyShopPurchaseSupportingQueueShapes();

        var invalidSource = requirement with
        {
            RouteKind = "native_geode_default_drop",
            SourceId = "Utility.getTreasureFromGeode"
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    invalidSource,
                    lowered,
                    snapshot,
                    new[] { faster }).Length == 0,
            "A same-item candidate from the wrong authoritative source was admitted.");

        var animalCandidate = CloneCandidate(faster);
        animalCandidate.OptionId = "farm.collect_animal_products";
        animalCandidate.Kind = "collect_animal_product";
        animalCandidate.QualifiedItemId = "(O)184";
        animalCandidate.Parameters = animalCandidate.Parameters
            .Where(parameter => parameter.Name !=
                "authoritative_route_sources_json")
            .Concat(new[]
            {
                new SmallModelActionParameter
                {
                    Name = "authoritative_route_sources_json",
                    Value = "[{\"route_kind\":\"native_farm_animal_produce\",\"source_id\":\"farm_animal:White Cow:0\",\"qualified_item_id\":\"(O)184\"}]"
                }
            }).ToArray();
        var animalRequirement = requirement with
        {
            QualifiedItemId = "(O)184",
            RouteKind = "native_farm_animal_produce",
            SourceId = "farm_animal:White Cow:0"
        };
        var animalLowering = lowered with
        {
            RouteKind = animalRequirement.RouteKind,
            SourceId = animalRequirement.SourceId,
            EndpointOptionIds = new[] { "farm.collect_animal_products" }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    animalRequirement,
                    animalLowering,
                    snapshot,
                    new[] { animalCandidate }).Length == 1,
            "A rebuilt candidate with exact typed route source was rejected.");
        var duplicateSourceParameterCandidate = CloneCandidate(animalCandidate);
        duplicateSourceParameterCandidate.Parameters =
            duplicateSourceParameterCandidate.Parameters.Concat(new[]
            {
                Parameter(
                    "authoritative_route_sources_json",
                    "[{\"route_kind\":\"native_farm_animal_produce\",\"source_id\":\"farm_animal:White Cow:0\",\"qualified_item_id\":\"(O)184\"}]")
            }).ToArray();
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    animalRequirement,
                    animalLowering,
                    snapshot,
                    new[] { duplicateSourceParameterCandidate }).Length == 0,
            "A candidate with duplicate same-value source parameters was admitted.");
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    animalRequirement with
                    {
                        RouteKind = "native_farm_animal_deluxe_produce"
                    },
                    animalLowering,
                    snapshot,
                    new[] { animalCandidate }).Length == 0,
            "A regular animal product source was accepted as deluxe produce.");
        var ambiguousAnimalCandidate = CloneCandidate(animalCandidate);
        ambiguousAnimalCandidate.Parameters = ambiguousAnimalCandidate.Parameters
            .Select(parameter =>
                parameter.Name == "authoritative_route_sources_json"
                    ? Parameter(
                        parameter.Name,
                        "[{\"route_kind\":\"native_farm_animal_produce\",\"source_id\":\"farm_animal:White Cow:0\",\"qualified_item_id\":\"(O)184\"},{\"route_kind\":\"native_farm_animal_produce\",\"source_id\":\"farm_animal:Brown Cow:0\",\"qualified_item_id\":\"(O)184\"}]")
                    : parameter)
            .ToArray();
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    animalRequirement,
                    animalLowering,
                    snapshot,
                    new[] { ambiguousAnimalCandidate }).Length == 0,
            "A candidate with ambiguous same-item source rows was admitted.");

        var broadChopCandidate = CloneCandidate(faster);
        broadChopCandidate.OptionId = "foraging.chop_wild_tree";
        broadChopCandidate.Kind = "clear_obstacle_tile";
        broadChopCandidate.QualifiedItemId = string.Empty;
        broadChopCandidate.Parameters = broadChopCandidate.Parameters
            .Where(parameter => parameter.Name !=
                "authoritative_route_sources_json")
            .Concat(new[]
            {
                Parameter(
                    "authoritative_route_sources_json",
                    "[{\"route_kind\":\"native_wild_tree_chop_drop\",\"source_id\":\"wild_tree:1:0\",\"qualified_item_id\":\"(O)92\"}]")
            }).ToArray();
        var chopRequirement = requirement with
        {
            QualifiedItemId = "(O)92",
            RouteKind = "native_wild_tree_chop_drop",
            SourceId = "wild_tree:1:0"
        };
        var chopLowering = lowered with
        {
            RouteKind = chopRequirement.RouteKind,
            SourceId = chopRequirement.SourceId,
            EndpointOptionIds = new[] { "foraging.chop_wild_tree" }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    chopRequirement,
                    chopLowering,
                    snapshot,
                    new[] { broadChopCandidate }).Length == 1,
            "A broad native chop candidate did not inherit its unique exact output identity.");
        var contradictoryChopCandidate = CloneCandidate(broadChopCandidate);
        contradictoryChopCandidate.QualifiedItemId = "(O)388";
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    chopRequirement,
                    chopLowering,
                    snapshot,
                    new[] { contradictoryChopCandidate }).Length == 0,
            "A broad native chop source overrode a contradictory candidate item identity.");

        var locationFishingCandidate = CloneCandidate(faster);
        locationFishingCandidate.OptionId = "fishing.catch_fish";
        locationFishingCandidate.Kind = "catch_fish";
        locationFishingCandidate.QualifiedItemId = string.Empty;
        locationFishingCandidate.Parameters = new[]
        {
            Parameter("outcome_distribution_complete", "true"),
            Parameter(
                "outcome_distribution_json",
                "[{\"source_kind\":\"rule\",\"source_key\":\"Data/Locations:Town#3:0\",\"qualified_item_id\":\"(O)388\"},{\"source_kind\":\"rule\",\"source_key\":\"Data/Locations:Town#3:1\",\"qualified_item_id\":\"(O)390\"}]")
        };
        var locationFishingRequirement = requirement with
        {
            QualifiedItemId = "(O)388",
            RouteKind = "native_location_fish_spawn",
            SourceId = "location_fish:Town:3"
        };
        var locationFishingLowering = lowered with
        {
            RouteKind = locationFishingRequirement.RouteKind,
            SourceId = locationFishingRequirement.SourceId,
            EndpointOptionIds = new[] { "fishing.catch_fish" }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    locationFishingRequirement,
                    locationFishingLowering,
                    snapshot,
                    new[] { locationFishingCandidate }).Length == 1,
            "A complete non-fish location fishing outcome was rejected.");
        var missingFishCatalogSnapshot = AcquisitionDispatchSnapshot();
        missingFishCatalogSnapshot.State.Remove("world_progress");
        missingFishCatalogSnapshot.StateHash = SnapshotHash.ComputeStateHash(
            missingFishCatalogSnapshot.State);
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    locationFishingRequirement,
                    locationFishingLowering,
                    missingFishCatalogSnapshot,
                    new[] { locationFishingCandidate }).Length == 0,
            "A location fishing outcome was admitted without a fish catalog.");
        var incompleteFishCatalogSnapshot = AcquisitionDispatchSnapshot();
        var incompleteWorld = JsonNode.Parse(
            incompleteFishCatalogSnapshot.State["world_progress"]
                .GetRawText())!.AsObject();
        incompleteWorld["fish_collection_progress"]!["value"]!
            ["eligible_species_count"] = 2;
        incompleteFishCatalogSnapshot.State["world_progress"] =
            JsonSerializer.SerializeToElement(
                incompleteWorld,
                JsonDefaults.Options);
        incompleteFishCatalogSnapshot.StateHash = SnapshotHash.ComputeStateHash(
            incompleteFishCatalogSnapshot.State);
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    locationFishingRequirement,
                    locationFishingLowering,
                    incompleteFishCatalogSnapshot,
                    new[] { locationFishingCandidate }).Length == 0,
            "An incomplete fish catalog was treated as authoritative absence.");
        var emptyFishCatalogSnapshot = AcquisitionDispatchSnapshot();
        var emptyWorld = JsonNode.Parse(
            emptyFishCatalogSnapshot.State["world_progress"]
                .GetRawText())!.AsObject();
        emptyWorld["fish_collection_progress"]!["value"] = new JsonObject
        {
            ["eligible_species_count"] = 0,
            ["items"] = new JsonArray()
        };
        emptyFishCatalogSnapshot.State["world_progress"] =
            JsonSerializer.SerializeToElement(
                emptyWorld,
                JsonDefaults.Options);
        emptyFishCatalogSnapshot.StateHash = SnapshotHash.ComputeStateHash(
            emptyFishCatalogSnapshot.State);
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    locationFishingRequirement,
                    locationFishingLowering,
                    emptyFishCatalogSnapshot,
                    new[] { locationFishingCandidate }).Length == 0,
            "An empty fish catalog was treated as authoritative absence.");
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    locationFishingRequirement with
                    {
                        SourceId = "location_fish:Town:2"
                    },
                    locationFishingLowering,
                    snapshot,
                    new[] { locationFishingCandidate }).Length == 0,
            "A non-fish location fishing outcome from the wrong source row was admitted.");
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    locationFishingRequirement with
                    {
                        QualifiedItemId = "(O)393"
                    },
                    locationFishingLowering,
                    snapshot,
                    new[] { locationFishingCandidate }).Length == 0,
            "A non-fish location fishing outcome with the wrong item was admitted.");

        var geodeCandidate = CloneCandidate(animalCandidate);
        geodeCandidate.OptionId = "processing.crack_geode";
        geodeCandidate.Kind = "crack_geode";
        geodeCandidate.QualifiedItemId = "(O)535";
        geodeCandidate.Parameters = geodeCandidate.Parameters
            .Where(parameter => parameter.Name !=
                "authoritative_route_sources_json")
            .Concat(new[]
            {
                Parameter("geode_expected_output_qid", "(O)538"),
                Parameter(
                    "authoritative_route_sources_json",
                    "[{\"route_kind\":\"native_geode_drop\",\"source_id\":\"geode:535:0:random:0\",\"qualified_item_id\":\"(O)538\"}]")
            }).ToArray();
        var geodeRequirement = requirement with
        {
            QualifiedItemId = "(O)538",
            RouteKind = "native_geode_drop",
            SourceId = "geode:535:0:random:0"
        };
        var geodeLowering = lowered with
        {
            RouteKind = geodeRequirement.RouteKind,
            SourceId = geodeRequirement.SourceId,
            EndpointOptionIds = new[] { "processing.crack_geode" }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    geodeRequirement,
                    geodeLowering,
                    snapshot,
                    new[] { geodeCandidate }).Length == 1,
            "A geode input candidate did not bind its exact projected output source.");
        var wrongGeodeOutput = CloneCandidate(geodeCandidate);
        wrongGeodeOutput.Parameters = wrongGeodeOutput.Parameters
            .Select(parameter => parameter.Name ==
                "geode_expected_output_qid"
                ? Parameter(parameter.Name, "(O)542")
                : parameter)
            .ToArray();
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    geodeRequirement,
                    geodeLowering,
                    snapshot,
                    new[] { wrongGeodeOutput }).Length == 0,
            "A geode candidate with the wrong projected output was admitted.");

        var machineSources = new[]
        {
            new
            {
                RouteKind = "machine_output",
                SourceId = "machine:(BC)13:rule:Default_CopperOre",
                QualifiedItemId = "(O)334"
            },
            new
            {
                RouteKind = "native_machine_item_query_output",
                SourceId = "machine:(BC)13:rule:0:output:0",
                QualifiedItemId = "(O)334"
            },
            new
            {
                RouteKind = "native_machine_flavored_output",
                SourceId = "machine:(BC)10:rule:0:output:0",
                QualifiedItemId = "(O)340"
            }
        };
        foreach (var machineSource in machineSources)
        {
            var machineCandidate = CloneCandidate(animalCandidate);
            machineCandidate.OptionId = "farm.collect_machine_outputs";
            machineCandidate.Kind = "collect_machine_output_tile";
            machineCandidate.QualifiedItemId =
                machineSource.QualifiedItemId;
            machineCandidate.Parameters = machineCandidate.Parameters
                .Where(parameter => parameter.Name !=
                    "authoritative_route_sources_json")
                .Concat(new[]
                {
                    Parameter(
                        "authoritative_route_sources_json",
                        "[{\"route_kind\":\"" +
                        machineSource.RouteKind +
                        "\",\"source_id\":\"" +
                        machineSource.SourceId +
                        "\",\"qualified_item_id\":\"" +
                        machineSource.QualifiedItemId + "\"}]")
                }).ToArray();
            var machineRequirement = requirement with
            {
                QualifiedItemId = machineSource.QualifiedItemId,
                RouteKind = machineSource.RouteKind,
                SourceId = machineSource.SourceId
            };
            var machineLowering = lowered with
            {
                RouteKind = machineRequirement.RouteKind,
                SourceId = machineRequirement.SourceId,
                EndpointOptionIds = new[]
                {
                    "farm.collect_machine_outputs"
                }
            };
            Require(AcquisitionRouteDispatchCompilationBuilder
                    .SelectCandidates(
                        machineRequirement,
                        machineLowering,
                        snapshot,
                        new[] { machineCandidate }).Length == 1,
                "An exact ordinary machine output source was rejected: " +
                machineSource.RouteKind);
        }

        var monsterCandidate = CloneCandidate(animalCandidate);
        monsterCandidate.OptionId = "mining.reach_depth";
        monsterCandidate.Kind = "mining_combat_training_plan_envelope";
        monsterCandidate.QualifiedItemId = string.Empty;
        monsterCandidate.Parameters = monsterCandidate.Parameters
            .Where(parameter => parameter.Name !=
                "authoritative_route_sources_json")
            .Concat(new[]
            {
                Parameter(
                    "authoritative_route_sources_json",
                    "[{\"route_kind\":\"native_monster_drop_table\",\"source_id\":\"monster:Dust Spirit\",\"qualified_item_id\":\"(O)382\"}]")
            }).ToArray();
        var monsterRequirement = requirement with
        {
            QualifiedItemId = "(O)382",
            RouteKind = "native_monster_drop_table",
            SourceId = "monster:Dust Spirit"
        };
        var monsterLowering = lowered with
        {
            RouteKind = monsterRequirement.RouteKind,
            SourceId = monsterRequirement.SourceId,
            EndpointOptionIds = new[] { "mining.reach_depth" }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    monsterRequirement,
                    monsterLowering,
                    snapshot,
                    new[] { monsterCandidate }).Length == 1,
            "An exact selected-monster Data/Monsters source was rejected.");

        var radioactiveNodeCandidate = CloneCandidate(monsterCandidate);
        radioactiveNodeCandidate.Kind = "mining_reach_depth_plan_envelope";
        radioactiveNodeCandidate.QualifiedItemId = string.Empty;
        radioactiveNodeCandidate.Parameters =
            radioactiveNodeCandidate.Parameters
                .Where(parameter => parameter.Name !=
                    "authoritative_route_sources_json")
                .Concat(new[]
                {
                    Parameter("acquisition_target_route_kind", string.Empty),
                    Parameter("acquisition_target_source_id", string.Empty),
                    Parameter(
                        "acquisition_target_qualified_item_id",
                        string.Empty),
                    Parameter("qualified_item_id", "(O)95"),
                    Parameter(
                        "authoritative_route_sources_json",
                        "[{\"route_kind\":\"native_radioactive_ore_node\",\"source_id\":\"GameLocation.breakStone\",\"qualified_item_id\":\"(O)909\"}]")
                }).ToArray();
        var radioactiveNodeRequirement = requirement with
        {
            QualifiedItemId = "(O)909",
            RouteKind = "native_radioactive_ore_node",
            SourceId = "GameLocation.breakStone"
        };
        var radioactiveNodeLowering = lowered with
        {
            RouteKind = radioactiveNodeRequirement.RouteKind,
            SourceId = radioactiveNodeRequirement.SourceId,
            EndpointOptionIds = new[] { "mining.reach_depth" }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    radioactiveNodeRequirement,
                    radioactiveNodeLowering,
                    snapshot,
                    new[] { radioactiveNodeCandidate }).Length == 1,
            "An exact selected radioactive ore node source was rejected " +
            "when empty acquisition placeholders represented no terminal " +
            "acquisition override.");

        var radioactiveNodePartialIntent = CloneCandidate(
            radioactiveNodeCandidate);
        radioactiveNodePartialIntent.Parameters =
            radioactiveNodePartialIntent.Parameters
                .Select(parameter => parameter.Name ==
                    "acquisition_target_route_kind"
                        ? Parameter(
                            parameter.Name,
                            radioactiveNodeRequirement.RouteKind)
                        : parameter)
                .ToArray();
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    radioactiveNodeRequirement,
                    radioactiveNodeLowering,
                    snapshot,
                    new[] { radioactiveNodePartialIntent }).Length == 0,
            "A radioactive ore node with a partial acquisition override " +
            "was selected.");

        var radioactiveNodeWrongSource = CloneCandidate(
            radioactiveNodeCandidate);
        radioactiveNodeWrongSource.Parameters =
            radioactiveNodeWrongSource.Parameters
                .Where(parameter => parameter.Name !=
                    "authoritative_route_sources_json")
                .Concat(new[]
                {
                    Parameter(
                        "authoritative_route_sources_json",
                        "[{\"route_kind\":\"native_radioactive_ore_node\",\"source_id\":\"spoofed.breakStone\",\"qualified_item_id\":\"(O)909\"}]")
                }).ToArray();
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    radioactiveNodeRequirement,
                    radioactiveNodeLowering,
                    snapshot,
                    new[] { radioactiveNodeWrongSource }).Length == 0,
            "A radioactive ore node with a spoofed authoritative source " +
            "was selected.");

        var radioactiveNodeWrongOutput = CloneCandidate(
            radioactiveNodeCandidate);
        radioactiveNodeWrongOutput.Parameters =
            radioactiveNodeWrongOutput.Parameters
                .Where(parameter => parameter.Name !=
                    "authoritative_route_sources_json")
                .Concat(new[]
                {
                    Parameter(
                        "authoritative_route_sources_json",
                        "[{\"route_kind\":\"native_radioactive_ore_node\",\"source_id\":\"GameLocation.breakStone\",\"qualified_item_id\":\"(O)390\"}]")
                }).ToArray();
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    radioactiveNodeRequirement,
                    radioactiveNodeLowering,
                    snapshot,
                    new[] { radioactiveNodeWrongOutput }).Length == 0,
            "A radioactive ore node with a spoofed authoritative output " +
            "was selected.");

        var buriedItemCandidate = CloneCandidate(monsterCandidate);
        buriedItemCandidate.Kind = "mining_buried_item_plan_envelope";
        buriedItemCandidate.Parameters = buriedItemCandidate.Parameters
            .Where(parameter => parameter.Name !=
                "authoritative_route_sources_json")
            .Concat(new[]
            {
                Parameter(
                    "authoritative_route_sources_json",
                    "[{\"route_kind\":\"native_mine_buried_item\",\"source_id\":\"MineShaft.checkForBuriedItem\",\"qualified_item_id\":\"(O)585\"}]")
            }).ToArray();
        var buriedItemRequirement = requirement with
        {
            QualifiedItemId = "(O)585",
            RouteKind = "native_mine_buried_item",
            SourceId = "MineShaft.checkForBuriedItem"
        };
        var buriedItemLowering = lowered with
        {
            RouteKind = buriedItemRequirement.RouteKind,
            SourceId = buriedItemRequirement.SourceId,
            EndpointOptionIds = new[] { "mining.reach_depth" }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    buriedItemRequirement,
                    buriedItemLowering,
                    snapshot,
                    new[] { buriedItemCandidate }).Length == 1,
            "An exact selected mine buried-item source was rejected.");

        var bundleRewardCandidate = CloneCandidate(animalCandidate);
        bundleRewardCandidate.OptionId = "community_center.donate_bundle_items";
        bundleRewardCandidate.Kind = "claim_community_center_bundle_reward";
        bundleRewardCandidate.QualifiedItemId = "(O)465";
        bundleRewardCandidate.Parameters = bundleRewardCandidate.Parameters
            .Where(parameter => parameter.Name !=
                "authoritative_route_sources_json")
            .Concat(new[]
            {
                Parameter(
                    "authoritative_route_sources_json",
                    "[{\"route_kind\":\"creates_reward_item\",\"source_id\":\"bundle:Pantry/0:reward\",\"qualified_item_id\":\"(O)465\"}]")
            }).ToArray();
        var bundleRewardRequirement = requirement with
        {
            QualifiedItemId = "(O)465",
            RouteKind = "creates_reward_item",
            SourceId = "bundle:Pantry/0:reward"
        };
        var bundleRewardLowering = lowered with
        {
            RouteKind = bundleRewardRequirement.RouteKind,
            SourceId = bundleRewardRequirement.SourceId,
            EndpointOptionIds = new[]
            {
                "community_center.donate_bundle_items"
            }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    bundleRewardRequirement,
                    bundleRewardLowering,
                    snapshot,
                    new[] { bundleRewardCandidate }).Length == 1,
            "An exact native Community Center bundle reward source was rejected.");

        var vaultPaymentCandidate = CloneCandidate(animalCandidate);
        vaultPaymentCandidate.OptionId = "community_center.donate_bundle_items";
        vaultPaymentCandidate.Kind = "pay_community_center_vault_bundle";
        vaultPaymentCandidate.QualifiedItemId = string.Empty;
        vaultPaymentCandidate.Parameters = vaultPaymentCandidate.Parameters
            .Where(parameter => parameter.Name !=
                "authoritative_route_sources_json")
            .Concat(new[]
            {
                Parameter(
                    "authoritative_route_sources_json",
                    "[{\"route_kind\":\"native_money_payment\",\"source_id\":\"money\",\"qualified_item_id\":\"\"}]")
            }).ToArray();
        var vaultPaymentRequirement = requirement with
        {
            QualifiedItemId = string.Empty,
            RouteKind = "native_money_payment",
            SourceId = "money"
        };
        var vaultPaymentLowering = lowered with
        {
            RouteKind = vaultPaymentRequirement.RouteKind,
            SourceId = vaultPaymentRequirement.SourceId,
            EndpointOptionIds = new[]
            {
                "community_center.donate_bundle_items"
            }
        };
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    vaultPaymentRequirement,
                    vaultPaymentLowering,
                    snapshot,
                    new[] { vaultPaymentCandidate }).Length == 1,
            "An exact native Community Center Vault money source was rejected.");

        var cookingSnapshot = AcquisitionDispatchCookingSnapshot();
        var cookingLedger = new StrategyCommitmentLedger
        {
            LedgerId = "ledger.dispatch.cooking.self-test",
            Revision = 1,
            SourceStateHash = cookingSnapshot.StateHash
        };
        var cookingIntent = new OptionAvailabilityCandidate
        {
            OptionId = "crafting.cook_recipe",
            ExplicitConfirmationGranted = true,
            Parameters = new[]
            {
                Parameter("recipe_name", "Fried Egg"),
                Parameter("craft_count", "1"),
                Parameter("cooking_reason", "full_shipment")
            }
        };
        var cookingRanked = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            new CandidateOptionAvailabilityEvaluator().Evaluate(
                cookingSnapshot,
                new[] { cookingIntent },
                includeExecutorCalibrationOptions: true,
                commitmentLedger: cookingLedger),
            "grandpa.stage1.21_points");
        var cookingRequirement = requirement with
        {
            QualifiedItemId = "(O)194",
            RouteKind = "recipe_output",
            SourceId = "cooking_recipe:Fried Egg"
        };
        var rebuiltCooking = AcquisitionRouteDispatchCompilationBuilder
            .RebuildVerifiedCurrentCandidates(
                cookingSnapshot,
                cookingLedger,
                "grandpa.stage1.21_points",
                cookingRequirement,
                new[] { "crafting.cook_recipe" },
                cookingRanked,
                out var cookingRebuildReasons);
        Require(rebuiltCooking.Length == cookingRanked.Length &&
                cookingRebuildReasons.Length == 0,
            "Exact recipe-output ranking did not reproduce from the transparent snapshot.");
        var driftedCooking = cookingRanked.Select(CloneCandidate).ToArray();
        driftedCooking[0].Parameters = driftedCooking[0].Parameters
            .Select(parameter => parameter.Name == "cooking_reason"
                ? Parameter("cooking_reason", "ranking_injected_reason")
                : parameter)
            .ToArray();
        var rejectedCooking = AcquisitionRouteDispatchCompilationBuilder
            .RebuildVerifiedCurrentCandidates(
                cookingSnapshot,
                cookingLedger,
                "grandpa.stage1.21_points",
                cookingRequirement,
                new[] { "crafting.cook_recipe" },
                driftedCooking,
                out var cookingDriftReasons);
        Require(rejectedCooking.Length == 0 && cookingDriftReasons.Contains(
                "ranking_endpoint_candidate_evidence_mismatch",
                StringComparer.Ordinal),
            "A ranking-injected cooking reason was admitted.");

        var spoofed = CloneCandidate(faster);
        spoofed.Parameters = spoofed.Parameters.Concat(new[]
        {
            new SmallModelActionParameter
            {
                Name = "acquisition_source_id",
                Value = requirement.SourceId
            }
        }).ToArray();
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    requirement,
                    lowered,
                    snapshot,
                    new[] { spoofed }).Length == 0,
            "A live candidate was allowed to inject acquisition lineage.");

        var endpoint = item.NormalizedCommand.Parameters.Single(value =>
            value.Name == "acquisition_endpoint_option_id");
        endpoint.Value = "farm.maintain_crops";
        var tamperReasons = AcquisitionRouteExecutionBindingBuilder
            .ValidateQueue(
                queue,
                compilation.GoalId,
                snapshot.StateHash,
                compilation.SelectedCandidateId,
                requirement,
                lowered,
                "portfolio.dispatch.self-test",
                1)
            .ToArray();
        Require(tamperReasons.Contains(
                "route_queue_option_outside_authoritative_route",
                StringComparer.Ordinal),
            "Tampered expanded-route lineage was not rejected.");

        endpoint.Value = "foraging.harvest_bushes";
        item.NormalizedCommand.CommandType = "option_request";
        var shapeReasons = AcquisitionRouteExecutionBindingBuilder
            .ValidateQueue(
                queue,
                compilation.GoalId,
                snapshot.StateHash,
                compilation.SelectedCandidateId,
                requirement,
                lowered,
                "portfolio.dispatch.self-test",
                1)
            .ToArray();
        Require(shapeReasons.Contains(
                "route_queue_command_binding_invalid",
                StringComparer.Ordinal),
            "An expanded primitive queue was accepted as a legacy option request.");
    }

    private static void VerifyShopPurchaseStageRoles(
        AcquisitionRouteTargetDateUnlock templateRequirement,
        AcquisitionRequirementRouteLowering templateLowering,
        SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction templateCandidate)
    {
        var requirement = templateRequirement with
        {
            QualifiedItemId = "(O)380",
            RouteKind = "sells",
            SourceId = "shop:Blacksmith"
        };
        var lowering = templateLowering with
        {
            RouteKind = requirement.RouteKind,
            SourceId = requirement.SourceId,
            EndpointOptionIds = new[] { "economy.buy_supplies" }
        };
        PolicyEventCandidatePrediction Candidate(string kind)
        {
            var candidate = CloneCandidate(templateCandidate);
            candidate.CandidateId = "shop-stage:" + kind;
            candidate.OptionId = "economy.buy_supplies";
            candidate.Kind = kind;
            candidate.QualifiedItemId = requirement.QualifiedItemId;
            candidate.ShopId = "Blacksmith";
            candidate.Quantity = 1;
            candidate.UnitPrice = 150;
            candidate.TotalValue = 150;
            candidate.Parameters = Array.Empty<SmallModelActionParameter>();
            return candidate;
        }

        var matches = AcquisitionRouteDispatchCompilationBuilder
            .SelectCandidates(
                requirement,
                lowering,
                snapshot,
                new[]
                {
                    Candidate("route_connector_tile"),
                    Candidate("interact_endpoint"),
                    Candidate("buy_shop_item"),
                    Candidate("purchase_service_gate")
                });
        Require(matches.Length == 3,
            "Shop acquisition admitted an unsupported stage or lost a valid stage.");
        Require(matches.Single(match => match.Candidate.Kind ==
                    "route_connector_tile").RouteOptionRole ==
                "supporting_transition" &&
                matches.Single(match => match.Candidate.Kind ==
                    "interact_endpoint").RouteOptionRole ==
                "supporting_transition" &&
                matches.Single(match => match.Candidate.Kind ==
                    "buy_shop_item").RouteOptionRole ==
                "terminal_transition",
            "Shop acquisition stage roles were not classified fail closed.");
    }

    private static void VerifyShopPurchaseSupportingQueueShapes()
    {
        static ActionQueueItem Item(string optionId) => new()
        {
            OptionId = optionId,
            NormalizedCommand = new NormalizedCommand
            {
                Parameters = new[]
                {
                    new SmallModelActionParameter
                    {
                        Name = "acquisition_support_purchase_stage",
                        Value = "shop_interaction"
                    }
                }
            }
        };

        var directShop = new[]
        {
            Item("executor.move_to_tile"),
            Item("executor.interact")
        };
        var dialogueShop = directShop.Append(
                Item("executor.choose_dialogue_response"))
            .ToArray();
        var routeOptions = Enumerable.Repeat(
                "economy.buy_supplies",
                dialogueShop.Length)
            .ToArray();
        Require(
            AcquisitionRouteExecutionBindingBuilder
                .SupportingTransitionQueueShapeValid(
                    directShop,
                    routeOptions.Take(directShop.Length).ToArray()) &&
            AcquisitionRouteExecutionBindingBuilder
                .SupportingTransitionQueueShapeValid(
                    dialogueShop,
                    routeOptions) &&
            AcquisitionRouteSupportingTransitionQueueShapes.Purchase(
                directShop) &&
            AcquisitionRouteSupportingTransitionQueueShapes.Purchase(
                dialogueShop),
            "Exact shop interaction support macros were not admitted.");

        var reordered = new[]
        {
            Item("executor.interact"),
            Item("executor.move_to_tile"),
            Item("executor.choose_dialogue_response")
        };
        Require(!AcquisitionRouteExecutionBindingBuilder
                .SupportingTransitionQueueShapeValid(reordered, routeOptions),
            "A reordered shop interaction support macro was admitted.");
        Require(!AcquisitionRouteSupportingTransitionQueueShapes.Purchase(
                reordered),
            "The shared receipt queue-shape gate admitted a reordered shop " +
            "interaction macro.");
        foreach (var alreadyAdjacent in new[]
                 {
                     new[] { Item("executor.interact") },
                     new[] { Item("executor.interact"), Item("executor.choose_dialogue_response") }
                 })
            Require(AcquisitionRouteSupportingTransitionQueueShapes.Purchase(alreadyAdjacent),
                "A shared-compiler shop interaction may omit its already-satisfied move.");
        Require(!AcquisitionRouteSupportingTransitionQueueShapes.Purchase(new[]
            { Item("executor.move_to_tile"), Item("executor.move_to_tile"), Item("executor.interact") }) &&
            !AcquisitionRouteSupportingTransitionQueueShapes.Purchase(new[]
            { Item("executor.choose_dialogue_response"), Item("executor.interact") }),
            "Optional movement must not admit duplicate movement or dialogue before interaction.");
    }

    private static PolicyEventCandidatePrediction CloneCandidate(
        PolicyEventCandidatePrediction source) =>
        JsonSerializer.Deserialize<PolicyEventCandidatePrediction>(
            JsonSerializer.Serialize(source, JsonDefaults.Options),
            JsonDefaults.Options) ?? throw new InvalidDataException(
            "Acquisition dispatch self-test candidate clone failed.");

    private static void VerifyCropPlantingSupportingTransition()
    {
        var snapshot = AcquisitionDispatchPlantingSnapshot();
        var requirement = CropRequirement();
        var lowering = CropLowering();
        var ledger = new StrategyCommitmentLedger
        {
            LedgerId = "ledger.dispatch.crop-support.self-test",
            SaveId = "support-receipt-save",
            PlayerId = "123",
            Revision = 2,
            SourceStateHash = snapshot.StateHash
        };
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "farm.maintain_crops" },
            includeExecutorCalibrationOptions: true,
            commitmentLedger: ledger);
        var ranked = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            availability,
            "grandpa.stage1.21_points");
        Require(ranked.Length > 0,
            "Crop support snapshot emitted no rankable candidate.");
        var rebuilt = AcquisitionRouteDispatchCompilationBuilder
            .RebuildVerifiedCurrentCandidates(
                snapshot,
                ledger,
                "grandpa.stage1.21_points",
                requirement,
                lowering.EndpointOptionIds,
                ranked,
                out var rebuildReasons);
        Require(rebuildReasons.Length == 0,
            "Crop support ranking did not reproduce from the transparent snapshot.");
        Require(AcquisitionRouteDispatchCompilationBuilder.SelectCandidates(
                    requirement,
                    lowering,
                    snapshot,
                    rebuilt).Length == 0,
            "A seed planting candidate was misclassified as a terminal crop receipt.");

        var support = AcquisitionRouteDispatchCompilationBuilder
            .SelectSupportingCandidates(
                requirement,
                lowering,
                rebuilt);
        Require(support.Length == 1 &&
                support[0].Candidate.Kind == "plant_seed_tile" &&
                support[0].RouteOptionRole == "supporting_transition",
            "The exact seed-to-harvest planting support was not selected uniquely: " +
            support.Length + ":" +
                string.Join(",", support.Select(value =>
                    value.Candidate.Kind + "/" + value.RouteOptionRole)));
        var supportCommit = VerifyCropPlantingSupportingRequest(
            snapshot,
            ledger,
            requirement,
            lowering,
            support);
        var wrongHarvest = CloneCandidate(support[0].Candidate);
        wrongHarvest.Parameters = wrongHarvest.Parameters
            .Select(parameter =>
                parameter.Name == "harvest_item_qualified_id"
                    ? Parameter(parameter.Name, "(O)188")
                    : parameter)
            .ToArray();
        Require(AcquisitionRouteDispatchCompilationBuilder
                .SelectSupportingCandidates(
                    requirement,
                    lowering,
                    new[] { wrongHarvest }).Length == 0,
            "A crop support candidate with the wrong harvest product was admitted.");

        var compilation =
            AcquisitionRouteSupportingTransitionCompilationBuilder.BuildCore(
            supportCommit.Request,
            supportCommit.CommitReceipt,
            requirement,
            lowering,
            snapshot,
            supportCommit.CommittedLedger,
            support,
            new string('b', 64),
            new string('c', 64),
            new string('a', 64));
        Require(compilation.DispatchReady &&
                compilation.Status ==
                    "ready_for_supporting_transition_dispatch" &&
                compilation.SelectedRouteOptionRole ==
                    "supporting_transition" &&
                !compilation.TerminalReceiptEligible &&
                compilation.FreshReplanRequiredAfterSuccess &&
                compilation.SupportReservationCommitVerified &&
                compilation.SupportRequestSha256 == new string('c', 64) &&
                compilation.SupportCommitReceiptSha256 ==
                    new string('a', 64) &&
                compilation.ActionQueue is not null &&
                compilation.ActionQueue.Items.Length == 1,
            "Crop planting support did not compile to one fresh-replan transition: " +
            string.Join(",", compilation.BlockingReasons) + "/" +
            string.Join(",", compilation.ActionQueue?.Items.SelectMany(i => i.BlockingReasons) ?? []));
        var unverifiedCommit = JsonSerializer.Deserialize<
            AcquisitionRouteSupportingTransitionCommitReceipt>(
            JsonSerializer.Serialize(
                supportCommit.CommitReceipt,
                JsonDefaults.Options),
            JsonDefaults.Options) ?? throw new InvalidDataException(
                "Support commit receipt clone failed.");
        unverifiedCommit.SupportReservationCommitVerified = false;
        var commitBypass =
            AcquisitionRouteSupportingTransitionCompilationBuilder.BuildCore(
                supportCommit.Request,
                unverifiedCommit,
                requirement,
                lowering,
                snapshot,
                supportCommit.CommittedLedger,
                support,
                new string('b', 64),
                new string('c', 64),
                new string('a', 64));
        Require(!commitBypass.DispatchReady &&
                commitBypass.BlockingReasons.Contains(
                    "support_commit_receipt_not_compilation_ready",
                    StringComparer.Ordinal),
            "An unverified support reservation commit reached compilation.");
        var queue = compilation.ActionQueue!;
        var seedLedger = supportCommit.CommittedLedger;
        var readiness = new ActionQueueDispatchReadinessService();
        bool CanDispatchSeed(StrategyCommitmentLedger current) =>
            readiness.Evaluate(queue, queue.Items.Single(), current, snapshot.StateHash, snapshot).Ready;
        Require(CanDispatchSeed(seedLedger), "Verified seed reservation failed dispatch.");
        var replay = new ActionQueueCompiler().Compile(compilation.CompiledPlan!, snapshot, seedLedger);
        Require(replay.Status == "blocked" && replay.Items.Single().BlockingReasons.Contains("acquisition_seed_claim_invalid"),
            "Ordinary compilation reused a seed claim from copied support parameters.");
        var changed = JsonSerializer.Deserialize<StrategyCommitmentLedger>(
            JsonSerializer.Serialize(seedLedger, JsonDefaults.Options), JsonDefaults.Options)!;
        changed.Revision++;
        Require(!CanDispatchSeed(changed), "Stale seed support ledger passed dispatch.");
        changed.Revision--;
        changed.MaterialReservations.Single().SourceDecisionId += ":other";
        Require(!CanDispatchSeed(changed), "Another route's seed reservation passed dispatch.");
        var supportRole = queue.Items.Single().NormalizedCommand.Parameters
            .Single(value =>
                value.Name == "acquisition_route_option_role");
        Require(supportRole.Value == "supporting_transition",
            "Crop planting support queue lost its nonterminal role lineage.");
        Require(!AcquisitionRouteExecutionBindingBuilder.ValidateQueue(
                    queue,
                    compilation.GoalId,
                    snapshot.StateHash,
                    compilation.SelectedCandidateId,
                    requirement,
                    lowering,
                    supportCommit.Request.SupportRequestId,
                    supportCommit.CommittedLedger.Revision,
                    "supporting_transition").Any(),
            "Crop planting support queue failed supporting-transition validation.");
        Require(AcquisitionRouteExecutionBindingBuilder.ValidateQueue(
                    queue,
                    compilation.GoalId,
                    snapshot.StateHash,
                    compilation.SelectedCandidateId,
                    requirement,
                    lowering,
                    supportCommit.Request.SupportRequestId,
                    supportCommit.CommittedLedger.Revision).Contains(
                        "route_queue_command_binding_invalid",
                        StringComparer.Ordinal),
            "A crop planting support queue was admitted as a terminal route queue.");
        VerifyCropPlantingSupportingReceipt(
            compilation,
            snapshot,
            supportCommit,
            requirement);
    }

    private static AcquisitionRouteTargetDateUnlock CropRequirement() => new(
        RouteOccurrenceId: "full_shipment:crop:parsnip",
        RequirementSetId: "full_shipment",
        RequirementId: "ship_parsnip",
        AlternativeIndex: 0,
        RouteIndex: 0,
        QualifiedItemId: "(O)24",
        MatchKind: "item_id",
        RequiredAmount: 1,
        MinimumQuality: 0,
        RouteKind: "harvests_as",
        UncertaintyMode: "deterministic_fresh_receipt",
        SourceId: "crop:472",
        SourceResolutionStatus: "resolved",
        CalendarAxisStatus: "resolved",
        StaticWindowMatchesTargetDate: true,
        MatchingWindows: new[]
        {
            new AuthoritativeCalendarSourceWindow
            {
                SourceKind = "Data/Crops",
                SourceKey = "472",
                Season = "spring",
                FirstTotalDay = 0,
                LastTotalDay = 27,
                TimeWindows = new[]
                {
                    new MasterAnglerTimeWindow
                    {
                        StartTime = 600,
                        EndTime = 2600
                    }
                },
                WeatherModes = new[] { "any" }
            }
        },
        UnlockAxisStatus: "resolved",
        UnlockAxisResolved: true,
        UnlockStateMatchesTargetDate: true,
        UnlockConditions: Array.Empty<AcquisitionUnlockConditionEvaluation>(),
        PendingCalendarConditions: Array.Empty<string>(),
        PendingStochasticConditions: Array.Empty<string>(),
        PendingResourceConditions: Array.Empty<string>(),
        PendingLocationConditions: Array.Empty<string>(),
        UnsupportedConditions: Array.Empty<string>(),
        BlockingReasons: Array.Empty<string>());

    private static AcquisitionRequirementRouteLowering CropLowering() => new(
        RouteKind: "harvests_as",
        SourceId: "crop:472",
        SourceAsset: "Data/Crops",
        SourcePath: "472.HarvestItemId",
        SupervisionMode: "policy_option",
        UncertaintyMode: "deterministic_fresh_receipt",
        RequiredDownstreamDependencyAxes: new[]
        {
            "facility_capacity",
            "resource_inputs",
            "processing_lead_time"
        },
        EndpointOptionIds: new[] { "farm.maintain_crops" },
        SupportingOptionIds: new[] { "economy.buy_supplies" },
        RuntimeAdmissionReady: true,
        TeacherAdmissionReady: true);

    private static AcquisitionRouteTargetDateUnlock BushRequirement() => new(
        RouteOccurrenceId: "full_shipment:bush:salmonberry",
        RequirementSetId: "full_shipment",
        RequirementId: "ship_salmonberry",
        AlternativeIndex: 0,
        RouteIndex: 0,
        QualifiedItemId: "(O)296",
        MatchKind: "item_id",
        RequiredAmount: 1,
        MinimumQuality: 0,
        RouteKind: "native_bush_shake",
        UncertaintyMode: "deterministic_fresh_receipt",
        SourceId: "Bush.GetShakeOffItem",
        SourceResolutionStatus: "resolved",
        CalendarAxisStatus: "resolved",
        StaticWindowMatchesTargetDate: true,
        MatchingWindows: Array.Empty<AuthoritativeCalendarSourceWindow>(),
        UnlockAxisStatus: "resolved",
        UnlockAxisResolved: true,
        UnlockStateMatchesTargetDate: true,
        UnlockConditions: Array.Empty<AcquisitionUnlockConditionEvaluation>(),
        PendingCalendarConditions: Array.Empty<string>(),
        PendingStochasticConditions: Array.Empty<string>(),
        PendingResourceConditions: Array.Empty<string>(),
        PendingLocationConditions: Array.Empty<string>(),
        UnsupportedConditions: Array.Empty<string>(),
        BlockingReasons: Array.Empty<string>());

    private static AcquisitionRequirementRouteLowering BushLowering() => new(
        RouteKind: "native_bush_shake",
        SourceId: "Bush.GetShakeOffItem",
        SourceAsset: "decompiled native method",
        SourcePath: "Season.Spring => (O)296",
        SupervisionMode: "policy_option",
        UncertaintyMode: "deterministic_fresh_receipt",
        RequiredDownstreamDependencyAxes: Array.Empty<string>(),
        EndpointOptionIds: new[] { "foraging.harvest_bushes" },
        SupportingOptionIds: Array.Empty<string>(),
        RuntimeAdmissionReady: true,
        TeacherAdmissionReady: true);

    private static void VerifyBushCurrentRouteCandidateIndex()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "stardewai-bush-index-" + Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(
                path,
                JsonSerializer.Serialize(
                    AcquisitionDispatchSnapshot(),
                    JsonDefaults.Options));
            var index = AcquisitionCurrentRouteCandidateIndex.Read(path);
            Require(index.TryFind(
                        "native_bush_shake",
                        "Bush.GetShakeOffItem",
                        "(O)296",
                        out var candidates,
                        out var blockingReasons) &&
                    blockingReasons.Length == 0 &&
                    candidates.Length == 1 &&
                    candidates[0].OptionId == "foraging.harvest_bushes" &&
                    candidates[0].LocationId == "Forest" &&
                    candidates[0].TargetTileX == 12 &&
                    candidates[0].TargetTileY == 10 &&
                    candidates[0].StandTileX == 11 &&
                    candidates[0].StandTileY == 10 &&
                    candidates[0].RouteDistanceTiles == 1 &&
                    candidates[0].TerminalActionTicks == 180 &&
                    candidates[0].TimingProjectionMode ==
                        "candidate_total_minus_route_distance" &&
                    candidates[0].EstimatedTicks == 240 &&
                    candidates[0].EnergyCost == 0,
                "The exact current bush did not enter the shared " +
                "authoritative-route candidate index.");

            var resolved = AcquisitionRouteCalendarResolutionBuilder
                .ResolveBushWindow(
                    "(O)296",
                    BushLowering(),
                    index,
                    224);
            Require(resolved.Status ==
                        "resolved_static_source_window_target_date_pending" &&
                    resolved.EvidenceClass ==
                        "current_native_bush_candidate_calendar" &&
                    resolved.Windows.Length == 1 &&
                    resolved.Windows[0].LocationId == "Forest" &&
                    resolved.Windows[0].Season == "spring" &&
                    resolved.Windows[0].FirstTotalDay == 15 &&
                    resolved.Windows[0].LastTotalDay == 15 &&
                    resolved.Windows[0].RequiresExistingLiveCandidateMatch &&
                    !resolved.Windows[0].StochasticOutcome,
                "The exact current bush did not receive a deterministic " +
                "current-candidate calendar window.");

            var tampered = AcquisitionRouteCalendarResolutionBuilder
                .ResolveBushWindow(
                    "(O)296",
                    BushLowering() with
                    {
                        SourcePath = "Season.Fall => (O)296"
                    },
                    index,
                    224);
            Require(tampered.Status ==
                        "blocked_authoritative_bush_source_invalid" &&
                    tampered.BlockingReasons.SequenceEqual(new[]
                    {
                        "bush_authoritative_source_identity_invalid"
                    }),
                "A tampered bush source path did not fail closed.");
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static void VerifyArtifactSpotCurrentRouteCandidateIndex()
    {
        var snapshot = ArtifactSpotDispatchSnapshot();
        var path = Path.Combine(
            Path.GetTempPath(),
            "stardewai-artifact-spot-index-" + Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(
                path,
                JsonSerializer.Serialize(snapshot, JsonDefaults.Options));
            var index = AcquisitionCurrentRouteCandidateIndex.Read(path);
            Require(index.TryFind(
                        "native_location_artifact_spot",
                        "location:Default:10",
                        "(O)330",
                        out var candidates,
                        out var blockingReasons) &&
                    blockingReasons.Length == 0 &&
                    candidates.Length == 1 &&
                    candidates[0].OptionId ==
                        "foraging.excavate_artifact_spots" &&
                    candidates[0].LocationId == "Farm" &&
                    candidates[0].TargetTileX == 12 &&
                    candidates[0].TargetTileY == 10 &&
                    candidates[0].MaxMovementTiles == 1 &&
                    candidates[0].MaxToolSwings == 1 &&
                    candidates[0].TerminalActionTicks == 60 &&
                    candidates[0].TimingProjectionMode ==
                        "explicit_terminal_action_ticks" &&
                    candidates[0].EstimatedTicks == 120 &&
                    candidates[0].EnergyCost == 2,
                "The exact current artifact spot did not enter the shared " +
                "authoritative-route candidate index with its mechanical budget.");
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static void VerifyCommunityCenterRewardCurrentRouteCandidateIndex()
    {
        var completePath = Path.Combine(
            Path.GetTempPath(),
            "stardewai-community-center-reward-index-" +
            Guid.NewGuid() + ".json");
        var incompletePath = Path.Combine(
            Path.GetTempPath(),
            "stardewai-community-center-reward-incomplete-" +
            Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(
                completePath,
                JsonSerializer.Serialize(
                    CommunityCenterRewardDispatchSnapshot(
                        exactDenominator: true),
                    JsonDefaults.Options));
            File.WriteAllText(
                incompletePath,
                JsonSerializer.Serialize(
                    CommunityCenterRewardDispatchSnapshot(
                        exactDenominator: false),
                    JsonDefaults.Options));

            var index = AcquisitionCurrentRouteCandidateIndex.Read(
                completePath);
            Require(index.TryFind(
                        "creates_reward_item",
                        "bundle:Bulletin Board/33:reward",
                        "(O)336",
                        out var candidates,
                        out var blockingReasons) &&
                    blockingReasons.Length == 0 &&
                    candidates.Length == 1 &&
                    candidates[0].OptionId ==
                        "community_center.donate_bundle_items" &&
                    candidates[0].LocationId == "CommunityCenter" &&
                    candidates[0].TargetTileX == 46 &&
                    candidates[0].TargetTileY == 12 &&
                    candidates[0].StandTileX == 46 &&
                    candidates[0].StandTileY == 13 &&
                    candidates[0].RouteDistanceTiles == 0 &&
                    candidates[0].TerminalActionTicks == 180 &&
                    candidates[0].TimingProjectionMode ==
                        "explicit_terminal_action_ticks" &&
                    candidates[0].EstimatedTicks == 180 &&
                    candidates[0].EnergyCost == 0,
                "The exact current Community Center reward did not enter " +
                "the shared authoritative-route candidate index.");

            var route = new AcquisitionRequirementRouteLowering(
                RouteKind: "creates_reward_item",
                SourceId: "bundle:Bulletin Board/33:reward",
                SourceAsset: "Data/Bundles",
                SourcePath: "payload.Bulletin Board/33[reward]",
                SupervisionMode: "policy_option",
                UncertaintyMode: "deterministic_fresh_receipt",
                RequiredDownstreamDependencyAxes: Array.Empty<string>(),
                EndpointOptionIds: new[]
                {
                    "community_center.donate_bundle_items"
                },
                SupportingOptionIds: Array.Empty<string>(),
                RuntimeAdmissionReady: true,
                TeacherAdmissionReady: true);
            var resolved = AcquisitionRouteCalendarResolutionBuilder
                .ResolveCommunityCenterRewardWindow(
                    "(O)336",
                    route,
                    index,
                    224);
            Require(resolved.Status ==
                        "resolved_static_source_window_target_date_pending" &&
                    resolved.EvidenceClass ==
                        "current_native_community_center_reward_candidate_calendar" &&
                    resolved.Windows.Length == 1 &&
                    resolved.Windows[0].LocationId == "CommunityCenter" &&
                    resolved.Windows[0].RequiresExistingLiveCandidateMatch &&
                    !resolved.Windows[0].StochasticOutcome,
                "The exact current Community Center reward did not receive " +
                "a deterministic current-candidate calendar window.");
            var tampered = AcquisitionRouteCalendarResolutionBuilder
                .ResolveCommunityCenterRewardWindow(
                    "(O)336",
                    route with
                    {
                        SourcePath =
                            "payload.Bulletin Board/34[reward]"
                    },
                    index,
                    224);
            Require(tampered.Status ==
                        "blocked_authoritative_community_center_reward_source_invalid" &&
                    tampered.BlockingReasons.SequenceEqual(new[]
                    {
                        "community_center_reward_authoritative_source_path_mismatch"
                    }),
                "A tampered Community Center reward source path did not " +
                "fail closed.");

            var incomplete = AcquisitionCurrentRouteCandidateIndex.Read(
                incompletePath);
            Require(!incomplete.TryFind(
                        "creates_reward_item",
                        "bundle:Bulletin Board/33:reward",
                        "(O)336",
                        out _,
                        out var incompleteReasons) &&
                    incompleteReasons.Contains(
                        "current_community_center_reward_terminal_evidence_incomplete",
                        StringComparer.Ordinal),
                "An incomplete Community Center denominator was accepted as " +
                "terminal current-candidate evidence.");
        }
        finally
        {
            if (File.Exists(completePath))
                File.Delete(completePath);
            if (File.Exists(incompletePath))
                File.Delete(incompletePath);
        }
    }

    private static SnapshotEnvelope CommunityCenterRewardDispatchSnapshot(
        bool exactDenominator)
    {
        const string json = """
        {
          "player":{
            "location_id":{"value":"CommunityCenter","status":"available"},
            "tile_x":{"value":46,"status":"available"},
            "tile_y":{"value":13,"status":"available"},
            "inventory":{"value":[],"status":"available"}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}},
          "locations":{"collision_grid":{"value":{"location_id":"CommunityCenter","width":60,"height":40,"notable_tiles":[]},"status":"available"}},
          "world_progress":{"community_center":{"value":{
            "route_state":"undecided",
            "can_read_junimo_text":true,
            "community_center_is_current_location":true,
            "bundle_data_row_count":1,
            "projected_bundle_row_count":1,
            "unavailable_bundle_row_count":0,
            "bundle_rows":[{
              "projection_status":"exact",
              "bundle_data_key":"Bulletin Board/33",
              "bundle_id":33,
              "area_id":5,
              "area_name":"Bulletin Board",
              "reward_available":true,
              "note_tile_x":46,
              "note_tile_y":11,
              "reward":{
                "projection_status":"exact",
                "action_status":"ready",
                "claim_mode":"junimo_note_present_button",
                "item_id":"336",
                "qualified_item_id":"(O)336",
                "runtime_type":"StardewValley.Object",
                "stack":5,
                "quality":0,
                "inventory_accepts_reward":true,
                "interaction_tile_x":46,
                "interaction_tile_y":12,
                "inventory_item_total_before":0,
                "inventory_item_total_after":5,
                "authoritative_route_sources":[{
                  "route_kind":"creates_reward_item",
                  "source_id":"bundle:Bulletin Board/33:reward",
                  "qualified_item_id":"(O)336"
                }]
              }
            }]
          },"status":"available"}}
        }
        """;
        var state = JsonSerializer.Deserialize<
            Dictionary<string, JsonElement>>(
            json,
            JsonDefaults.Options) ?? throw new InvalidDataException(
                "Community Center reward dispatch self-test snapshot is null.");
        if (!exactDenominator)
        {
            var progress = JsonNode.Parse(
                state["world_progress"].GetRawText())!.AsObject();
            progress["community_center"]!["value"]![
                "unavailable_bundle_row_count"] = 1;
            state["world_progress"] = JsonSerializer.SerializeToElement(
                progress,
                JsonDefaults.Options);
        }
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-10-13T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SnapshotEnvelope ArtifactSpotDispatchSnapshot()
    {
        const string outputItems =
            "[{\"qualifiedItemId\":\"(O)330\",\"quantity\":1}]";
        var json = $$$"""
        {
          "player": {
            "location_id":{"value":"Farm","status":"available"},
            "tile_x":{"value":10,"status":"available"},
            "tile_y":{"value":10,"status":"available"},
            "energy":{"value":270,"status":"available"},
            "inventory":{"value":[],"status":"available"}
          },
          "time":{"time":{"value":900,"status":"available"}},
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}},
          "current_location":{
            "map":{"value":{"id":"Farm"},"status":"available"},
            "objects":{"value":[{
              "tile_x":12,"tile_y":10,"qualified_item_id":"(O)590","name":"Artifact Spot","clear_kind":"artifact_spot",
              "clear_obstacle_executor_status":"ready","required_tool_kind":"hoe","tool_slot_index":2,"expected_tool_hits_to_clear":1,
              "harvest_experience_skill_id":"foraging","harvest_experience_on_success_min":15,"harvest_experience_on_success_max":15,
              "harvest_experience_condition":"native_hoe_digs_artifact_spot","harvest_experience_projection_status":"exact",
              "clear_output_projection_status":"exact","clear_output_items_json":{{{JsonSerializer.Serialize(outputItems)}}},
              "clear_authoritative_route_sources":[{"route_kind":"native_location_artifact_spot","source_id":"location:Default:10","qualified_item_id":"(O)330"}],
              "clear_output_qualified_item_id":"(O)330","clear_output_quantity_min":1,"clear_output_quantity_max":1,
              "artifact_spots_dug_before":4,"artifact_spots_dug_delta":1,"artifact_spots_dug_expected_after":5,
              "clear_terrain_feature_expected_after":"HoeDirt","defense_book_mail_before":0,"defense_book_mail_expected_after":0
            }],"status":"available"},
            "terrain_features":{"value":[],"status":"available"}
          },
          "locations":{
            "collision_grid":{"value":{"location_id":"Farm","width":100,"height":100,"notable_tiles":[]},"status":"available"},
            "route_action_branch_coverage":{"value":{"rows":[]},"status":"available"}
          }
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            json,
            JsonDefaults.Options) ?? throw new InvalidDataException(
            "Artifact-spot dispatch self-test snapshot is null.");
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-10-11T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SnapshotEnvelope AcquisitionDispatchSnapshot()
    {
        const string json = """
        {
          "time": {
            "total_days":{"value":15,"status":"available"},
            "season":{"value":"spring","status":"available"},
            "day":{"value":16,"status":"available"},
            "time":{"value":600,"status":"available"}
          },
          "player": {
            "location_id":{"value":"Forest","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x":{"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y":{"value":10,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "skills_detail":{"value":{"foraging":{"level":8}},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}},
          "current_location":{
            "debris":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "large_terrain_features":{"value":[{"tile_x":12,"tile_y":10,"runtime_type":"StardewValley.TerrainFeatures.Bush","bounding_tile_width":2,"bounding_tile_height":1,
              "is_bush":true,"bush_size":1,"bush_kind":"ordinary_berry","ready_for_harvest":true,"in_bloom":true,"tile_sheet_offset_before":1,"tile_sheet_offset_expected_after":0,
              "bush_harvest_status":"ready","bush_projection_status":"exact_from_native_bush_shake","bush_output_qualified_item_id":"(O)296",
              "bush_authoritative_route_sources":[{"route_kind":"native_bush_shake","source_id":"Bush.GetShakeOffItem","qualified_item_id":"(O)296"}],
              "bush_output_quantity_min":1,"bush_output_quantity_max":1,"bush_output_quality":0,
              "bush_foraging_experience_on_success_min":7,"bush_foraging_experience_on_success_max":7,
              "bush_nut_key":"","bush_nut_collected_before":false,"bush_nut_collected_expected_after":false}],
              "status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress":{
            "fish_collection_progress":{"value":{"eligible_species_count":1,"items":[{"qualified_item_id":"(O)128"}]},"status":"available"}
          },
          "locations":{
            "collision_grid":{"value":{"location_id":"Forest","width":100,"height":100,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage":{"value":{"rows":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            json,
            JsonDefaults.Options) ?? throw new InvalidDataException(
            "Acquisition dispatch self-test snapshot is null.");
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-09-25T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SnapshotEnvelope AcquisitionDispatchPlantingSnapshot()
    {
        const string json = """
        {
          "time": {
            "total_days":{"value":0,"status":"available"},
            "season":{"value":"spring","status":"available"},
            "weather":{"value":"sun","status":"available"}
          },
          "player": {
            "location_id":{"value":"Farm","status":"available"},
            "tile_x":{"value":4,"status":"available"},
            "tile_y":{"value":6,"status":"available"},
            "energy":{"value":270,"status":"available"},
            "inventory":{"value":[],"status":"available"},
            "seed_inventory":{"value":[{"slot_index":0,"item_id":"472","qualified_item_id":"(O)472","stack":3}],"status":"available"}
          },
          "current_location": {
            "crops":{"value":[],"status":"available"},
            "planting_context":{"value":{"location_id":"Farm","hoe_dirt_tiles":[{"tile_x":5,"tile_y":6,"has_crop":false,"seed_results":[{"slot_index":0,"seed_id":"472","hard_rule_allows_planting":true,"can_mature_before_season_end_with_paddy_if_eligible":true,"adjusted_grow_days_with_paddy_if_eligible":4,"days_remaining_in_season":20}]}]},"status":"available"}
          },
          "farm": {
            "crop_catalog":{"value":[{"seed_id":"472","harvest_item_id":"24","harvest_item_qualified_id":"(O)24","harvest_unit_sale_price":35,"harvest_min_stack":1,"harvest_max_stack":1,"harvest_max_increase_per_farming_level":0,"extra_harvest_chance":0,"harvest_min_quality":0,"harvest_max_quality":4,"harvest_method":"Grab","regrow_days":-1}],"status":"available"},
            "material_inventory_graph":{"value":{"schema_version":"material_inventory_graph.v1","status":"available","player_id":123,"inventory_nodes":[{"node_id":"player:123","inventory_kind":"player_inventory","supply_state":"available","actor_use_authorized":true,"slots":[{"slot_index":0,"qualified_item_id":"(O)472","stack":3,"quality":0,"sale_price":10}]}]},"status":"available"}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}},
          "locations":{
            "collision_grid":{"value":{"location_id":"Farm","width":100,"height":100,"notable_tiles":[]},"status":"available"},
            "route_action_branch_coverage":{"value":{"rows":[]},"status":"available"},
            "shops":{"value":{"shops":[]},"status":"available"}
          }
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            json,
            JsonDefaults.Options) ?? throw new InvalidDataException(
            "Crop support dispatch self-test snapshot is null.");
        return new SnapshotEnvelope
        {
            SaveId = new FieldEnvelope<string?>
            {
                Value = "support-receipt-save",
                Status = "available"
            },
            PlayerId = new FieldEnvelope<string?>
            {
                Value = "123",
                Status = "available"
            },
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-09-26T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SnapshotEnvelope AcquisitionDispatchCookingSnapshot()
    {
        const string ingredientRows =
            "[{\"requirement_id_or_category\":\"176\",\"required_count\":1,\"available_count_before_this_ingredient\":1,\"satisfied\":true,\"native_consumption_plan\":[{\"source_id\":\"kitchen-fridge:FarmHouse\",\"slot_index\":0,\"qualified_item_id\":\"(O)176\",\"amount\":1,\"unit_sale_price\":50,\"total_sale_value\":50}]}]";
        const string seasoningRows = "[]";
        var json = $$$"""
        {
          "player":{
            "location_id":{"value":"FarmHouse","status":"available"},
            "tile_x":{"value":4,"status":"available"},
            "tile_y":{"value":5,"status":"available"},
            "inventory":{"value":[],"status":"available"},
            "inventory_capacity":{"value":{"occupied_stacks":0,"empty_slots":12,"has_empty_slot":true},"status":"available"},
            "cooking":{"value":{
              "projection_status":"complete_learned_cooking_recipe_and_native_source_projection",
              "rows":[{
                "recipe_name":"Fried Egg","known_recipe":true,
                "cooking_source_id":"kitchen:FarmHouse:5,5","cooking_source_kind":"kitchen",
                "location_id":"FarmHouse","interaction_tile_x":5,"interaction_tile_y":5,
                "material_container_ids":["kitchen-fridge:FarmHouse"],
                "material_container_topology_json":"[\"kitchen-fridge:FarmHouse\"]",
                "output_item_id":"194","output_qualified_item_id":"(O)194","output_display_name":"Fried Egg",
                "output_count_per_craft":1,"output_quality":0,"output_order_data":"","recipes_cooked_before":0,
                "ingredient_rows":{{{ingredientRows}}},"ingredient_rows_json":{{{JsonSerializer.Serialize(ingredientRows)}}},
                "seasoning_rows":{{{seasoningRows}}},"seasoning_rows_json":{{{JsonSerializer.Serialize(seasoningRows)}}},
                "output_inventory_acceptance_after_material_consumption":true,
                "craft_candidate_status":"ready_for_native_cooking_page"
              }]
            },"status":"available"}
          },
          "locations":{
            "route_graph":{"value":{"edges":[]},"status":"available"},
            "collision_grid":{"value":{"location_id":"FarmHouse","width":40,"height":40,"notable_tiles":[]},"status":"available"}
          },
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}}
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            json) ?? throw new InvalidDataException(
            "Cooking dispatch self-test snapshot did not deserialize.");
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-09-25T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }
}
