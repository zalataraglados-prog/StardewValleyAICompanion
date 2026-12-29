using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Delegates;
using StardewValley.Extensions;
using StardewValley.GameData;
using StardewValley.GameData.Locations;
using StardewValley.Internal;
using StardewValley.Locations;
using StardewValley.Tools;

namespace StardewAI.TransparentBridge.Adapters;

public sealed partial class FishingReadAdapter : ReadAdapterBase
{
    private static (int Width, int Height)? MapDimensions(GameLocation location)
    {
        var layers = location.map?.Layers.Cast<xTile.Layers.Layer>().ToArray();
        if (layers is null || layers.Length == 0)
        {
            return null;
        }

        var width = layers.Max(layer => layer.LayerWidth);
        var height = layers.Max(layer => layer.LayerHeight);
        return width > 0 && height > 0 ? (width, height) : null;
    }

    private static FishingTileReadRow[] ReadFishableTiles(GameLocation location, int width, int height, bool canFishHere)
    {
        if (!canFishHere)
        {
            return Array.Empty<FishingTileReadRow>();
        }

        return FishingTileScanner.Scan(
            width,
            height,
            location.isTileFishable,
            (x, y) => FishingRod.distanceToLand(x, y, location),
            (x, y) =>
            {
                if (!location.TryGetFishAreaForTile(new Microsoft.Xna.Framework.Vector2(x, y), out var areaId, out _))
                {
                    return new FishingAreaRead(null, null);
                }

                return new FishingAreaRead(areaId, location.GetFishingAreaDisplayName(areaId));
            });
    }

    private static object ReadSpawnRules(
        GameLocation location,
        Farmer player,
        FishingRod? selectedRod,
        FishingTileReadRow[] fishableTiles,
        bool deferPlayerPositionToTerminalStand = false)
    {
        var defaultData = Game1.locationData.TryGetValue("Default", out var defaultLocationData)
            ? defaultLocationData
            : null;
        var locationData = location.GetData();
        var locationDataKey = location is MineShaft ? "UndergroundMine" : location.NameOrUniqueName;
        var fishData = DataLoader.Fish(Game1.content);
        var season = Game1.GetSeasonForLocation(location).ToString();
        var bait = selectedRod?.GetBait();
        var hasMagicBait = selectedRod?.HasMagicBait() == true;
        var hasCuriosityLure = selectedRod?.HasCuriosityLure() == true;
        var targetedFishId = bait?.QualifiedItemId == "(O)SpecificBait"
            && bait.preservedParentSheetIndex.Value is not null
                ? "(O)" + bait.preservedParentSheetIndex.Value
                : null;
        var usesTrainingRod = selectedRod?.QualifiedItemId == "(T)TrainingRod";
        var isTutorialCatch = player.fishCaught.Length == 0;
        var preciseFishCaught = player.stats.Get("PreciseFishCaught");
        var tileIndices = fishableTiles
            .Select((tile, index) => (tile, index))
            .ToDictionary(pair => (pair.tile.TileX, pair.tile.TileY), pair => pair.index);
        var sources = new List<(string Source, IReadOnlyList<SpawnFishData> Rules)>();
        if (defaultData?.Fish is { Count: > 0 })
        {
            sources.Add(("Data/Locations:Default", defaultData.Fish));
        }
        if (locationData?.Fish is { Count: > 0 })
        {
            sources.Add(($"Data/Locations:{locationDataKey}", locationData.Fish));
        }

        var rows = new List<object>();
        var unresolvedRules = new List<string>();
        foreach (var source in sources)
        {
            for (var sourceIndex = 0; sourceIndex < source.Rules.Count; sourceIndex++)
            {
                var spawn = source.Rules[sourceIndex];
                var ruleKey = $"{source.Source}#{sourceIndex}:{spawn.Id}";
                var seed = StableSeed($"{location.NameOrUniqueName}|{Game1.year}|{Game1.currentSeason}|{Game1.dayOfMonth}|{Game1.timeOfDay}|{ruleKey}");
                var conditionRandom = new Random(seed);
                var ignoreQueryKeys = hasMagicBait ? GameStateQuery.MagicBaitIgnoreQueryKeys : null;
                var conditionMet = string.IsNullOrWhiteSpace(spawn.Condition)
                    || GameStateQuery.CheckConditions(
                        spawn.Condition,
                        location,
                        null,
                        null,
                        null,
                        conditionRandom,
                        ignoreQueryKeys);
                var conditionProbabilityResolved =
                    IsConditionResolvedForTerminalProbability(spawn.Condition);
                var conditionFalseStableDuringRepeatedCasts =
                    IsConditionFalseStableDuringRepeatedCasts(
                        spawn.Condition,
                        location,
                        player,
                        conditionRandom,
                        ignoreQueryKeys);
                var ruleSpec = new FishingRuleEligibilitySpec
                {
                    Season = spawn.Season?.ToString(),
                    FishAreaId = spawn.FishAreaId,
                    BobberPosition = ReadRectangle(spawn.BobberPosition),
                    PlayerPosition = deferPlayerPositionToTerminalStand
                        ? null
                        : ReadRectangle(spawn.PlayerPosition),
                    MinFishingLevel = spawn.MinFishingLevel,
                    MinDistanceFromShore = spawn.MinDistanceFromShore,
                    MaxDistanceFromShore = spawn.MaxDistanceFromShore,
                    RequireMagicBait = spawn.RequireMagicBait,
                    ConditionMet = conditionMet
                };
                var eligibility = FishingSpawnRuleEvaluator.Evaluate(
                    ruleSpec,
                    new FishingRuleEligibilityContext
                    {
                        Season = season,
                        PlayerTileX = player.TilePoint.X,
                        PlayerTileY = player.TilePoint.Y,
                        FishingLevel = player.FishingLevel,
                        HasMagicBait = hasMagicBait
                    },
                    fishableTiles);
                var targetedByBait = spawn.ItemId is not null && spawn.ItemId == targetedFishId;
                var chanceRandom = new Random(seed ^ 0x45D9F3B);
                var spawnChance = spawn.GetChance(
                    hasCuriosityLure,
                    player.DailyLuck,
                    player.LuckLevel,
                    (value, modifiers, mode) => Utility.ApplyQuantityModifiers(
                        value,
                        modifiers,
                        mode,
                        location,
                        player,
                        null,
                        null,
                        chanceRandom),
                    targetedByBait);
                var spawnChanceProbabilityResolved =
                    spawn.ChanceModifiers is not { Count: > 0 };
                var seededSpawnRollPassed = spawn.UseFishCaughtSeededRandom &&
                                            spawnChanceProbabilityResolved
                    ? Utility.CreateRandom(
                            Game1.uniqueIDForThisGame,
                            preciseFishCaught * 859)
                        .NextBool(spawnChance)
                    : (bool?)null;
                var outputProjections = ReadSpawnOutputs(
                    spawn,
                    player,
                    location,
                    fishData,
                    eligibility.EligibleTiles,
                    hasMagicBait,
                    hasCuriosityLure,
                    targetedFishId,
                    usesTrainingRod,
                    isTutorialCatch,
                    seed);
                if (outputProjections.Any(output => !output.ResolutionComplete))
                {
                    unresolvedRules.Add(ruleKey);
                }
                var outputs = outputProjections.Select(output => output.Value).ToArray();

                rows.Add(new
                {
                    rule_key = ruleKey,
                    source = source.Source,
                    source_index = sourceIndex,
                    id = spawn.Id,
                    precedence = spawn.Precedence,
                    same_precedence_order = "randomized_by_game_at_catch_time",
                    item_id = spawn.ItemId,
                    random_item_ids = spawn.RandomItemId?.ToArray() ?? Array.Empty<string>(),
                    item_selection_mode = spawn.RandomItemId is { Count: > 0 } ? "random_item_id" : "item_id",
                    per_item_condition = spawn.PerItemCondition,
                    condition = spawn.Condition,
                    condition_met = conditionMet,
                    condition_evaluation = conditionProbabilityResolved
                        ? "exact_without_unseeded_random"
                        : "non_mutating_local_rng_preview_not_probability_evidence",
                    condition_probability_resolved = conditionProbabilityResolved,
                    condition_met_for_probability = conditionProbabilityResolved
                        ? conditionMet
                        : (bool?)null,
                    condition_false_stable_during_repeated_casts =
                        !conditionMet &&
                        conditionFalseStableDuringRepeatedCasts,
                    condition_preview_seed = seed,
                    season = spawn.Season?.ToString(),
                    fish_area_id = spawn.FishAreaId,
                    bobber_position = ReadRectangle(spawn.BobberPosition),
                    player_position = ReadRectangle(spawn.PlayerPosition),
                    player_position_requires_terminal_stand_check =
                        deferPlayerPositionToTerminalStand &&
                        spawn.PlayerPosition.HasValue,
                    min_fishing_level = spawn.MinFishingLevel,
                    min_distance_from_shore = spawn.MinDistanceFromShore,
                    max_distance_from_shore = spawn.MaxDistanceFromShore,
                    require_magic_bait = spawn.RequireMagicBait,
                    catch_limit = spawn.CatchLimit,
                    can_use_training_rod = spawn.CanUseTrainingRod,
                    is_boss_fish = spawn.IsBossFish,
                    set_flag_on_catch = spawn.SetFlagOnCatch,
                    ignore_fish_data_requirements = spawn.IgnoreFishDataRequirements,
                    can_be_inherited = spawn.CanBeInherited,
                    use_fish_caught_seeded_random = spawn.UseFishCaughtSeededRandom,
                    base_spawn_chance = spawn.Chance,
                    effective_spawn_chance_preview = spawnChance,
                    spawn_chance_probability_resolved =
                        spawnChanceProbabilityResolved,
                    spawn_probability_kind = spawn.UseFishCaughtSeededRandom
                        ? "deterministic_fish_caught_seed"
                        : "independent_game_rng",
                    spawn_chance_roll_pending = !spawn.UseFishCaughtSeededRandom,
                    seeded_spawn_roll_resolved =
                        spawn.UseFishCaughtSeededRandom &&
                        spawnChanceProbabilityResolved,
                    seeded_spawn_roll_passed = seededSpawnRollPassed,
                    seeded_spawn_roll_save_id = spawn.UseFishCaughtSeededRandom
                        ? Game1.uniqueIDForThisGame
                        : (ulong?)null,
                    seeded_spawn_roll_precise_fish_caught = spawn.UseFishCaughtSeededRandom
                        ? preciseFishCaught
                        : (uint?)null,
                    seeded_spawn_roll_multiplier = spawn.UseFishCaughtSeededRandom
                        ? 859
                        : (int?)null,
                    apply_daily_luck = spawn.ApplyDailyLuck,
                    curiosity_lure_buff = spawn.CuriosityLureBuff,
                    specific_bait_buff = spawn.SpecificBaitBuff,
                    specific_bait_multiplier = spawn.SpecificBaitMultiplier,
                    chance_boost_per_luck_level = spawn.ChanceBoostPerLuckLevel,
                    chance_modifier_mode = spawn.ChanceModifierMode.ToString(),
                    chance_modifiers = ReadQuantityModifiers(spawn.ChanceModifiers),
                    eligible_before_random_rolls = eligibility.EligibleBeforeRandomRolls,
                    blocking_reasons = eligibility.BlockingReasons,
                    eligible_fishable_tile_indices = eligibility.EligibleTiles
                        .Select(tile => tileIndices[(tile.TileX, tile.TileY)])
                        .ToArray(),
                    outputs
                });
            }
        }

        return new
        {
            location_id = location.NameOrUniqueName,
            default_rule_count = defaultData?.Fish?.Count ?? 0,
            location_rule_count = locationData?.Fish?.Count ?? 0,
            combined_rule_count = rows.Count,
            inventory_complete = true,
            ordering_policy = "precedence_then_runtime_rng_within_precedence",
            evaluation_context = new
            {
                season,
                time_of_day = Game1.timeOfDay,
                is_raining = location.IsRainingHere(),
                player_tile_x = player.TilePoint.X,
                player_tile_y = player.TilePoint.Y,
                player_position_eligibility_mode = deferPlayerPositionToTerminalStand
                    ? "deferred_to_explicit_terminal_stand"
                    : "current_player_tile",
                fishing_level = player.FishingLevel,
                base_fishing_level = player.fishingLevel.Value,
                fishing_level_buff =
                    player.FishingLevel - player.fishingLevel.Value,
                luck_level = player.LuckLevel,
                daily_luck = player.DailyLuck,
                selected_rod_qualified_item_id = selectedRod?.QualifiedItemId,
                selected_bait_qualified_item_id = bait?.QualifiedItemId,
                selected_bait_stack = bait?.Stack,
                has_magic_bait = hasMagicBait,
                has_curiosity_lure = hasCuriosityLure,
                targeted_fish_qualified_item_id = targetedFishId,
                uses_training_rod = usesTrainingRod,
                is_tutorial_catch = isTutorialCatch,
                tutorial_fallback = isTutorialCatch ? TutorialFallbackExperience(fishData, player) : null,
                unique_game_id = Game1.uniqueIDForThisGame,
                precise_fish_caught = preciseFishCaught,
                context_mode = "selected_rod_for_next_cast"
            },
            random_policy = new
            {
                consumes_game_rng = false,
                chance_rolls_executed = false,
                previews_use_stable_local_rng = true
            },
            item_query_resolution_complete = unresolvedRules.Count == 0,
            unresolved_rule_keys = unresolvedRules.ToArray(),
            rules = rows.ToArray()
        };
    }

    private static bool IsConditionResolvedForTerminalProbability(string? condition)
    {
        if (string.IsNullOrWhiteSpace(condition) ||
            string.Equals(condition, "TRUE", StringComparison.Ordinal) ||
            string.Equals(condition, "FALSE", StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            return GameStateQuery.Parse(condition).All(parsed =>
            {
                if (!string.IsNullOrWhiteSpace(parsed.Error) ||
                    parsed.Query.Length == 0 ||
                    parsed.Resolver?.Method.DeclaringType !=
                    typeof(GameStateQuery.DefaultResolvers))
                {
                    return false;
                }

                var key = parsed.Query[0];
                if (string.Equals(key, "RANDOM", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                if (!string.Equals(key, "ANY", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                return parsed.Query.Skip(1)
                    .All(IsConditionResolvedForTerminalProbability);
            });
        }
        catch
        {
            return false;
        }
    }

    private static bool IsConditionFalseStableDuringRepeatedCasts(
        string? condition,
        GameLocation location,
        Farmer player,
        Random random,
        HashSet<string>? ignoreQueryKeys)
    {
        if (string.Equals(condition, "FALSE", StringComparison.Ordinal))
        {
            return true;
        }
        if (string.IsNullOrWhiteSpace(condition) ||
            string.Equals(condition, "TRUE", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            var context = new GameStateQueryContext(
                location,
                player,
                null,
                null,
                random,
                ignoreQueryKeys);
            return GameStateQuery.Parse(condition).Any(parsed =>
                IsStableFalseClause(parsed, context, ignoreQueryKeys));
        }
        catch
        {
            return false;
        }
    }

    private static bool IsStableFalseClause(
        GameStateQuery.ParsedGameStateQuery parsed,
        GameStateQueryContext context,
        HashSet<string>? ignoreQueryKeys)
    {
        if (!string.IsNullOrWhiteSpace(parsed.Error) ||
            parsed.Query.Length == 0 ||
            parsed.Resolver?.Method.DeclaringType !=
                typeof(GameStateQuery.DefaultResolvers) ||
            ignoreQueryKeys?.Contains(parsed.Query[0]) == true)
        {
            return false;
        }

        var key = parsed.Query[0];
        var stableForEitherValue =
            string.Equals(key, "TRUE", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(key, "FALSE", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                key,
                "IS_FESTIVAL_DAY",
                StringComparison.OrdinalIgnoreCase);
        var stableOnlyWhileFalse = !parsed.Negated &&
            string.Equals(
                key,
                "PLAYER_SPECIAL_ORDER_RULE_ACTIVE",
                StringComparison.OrdinalIgnoreCase) &&
            parsed.Query.Length >= 3 &&
            (string.Equals(
                    parsed.Query[1],
                    "Current",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(
                    parsed.Query[1],
                    "Target",
                    StringComparison.OrdinalIgnoreCase));
        if (!stableForEitherValue && !stableOnlyWhileFalse)
        {
            return false;
        }

        var value = parsed.Resolver(parsed.Query, context);
        return value == parsed.Negated;
    }

}
