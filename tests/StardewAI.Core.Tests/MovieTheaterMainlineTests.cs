using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed class MovieTheaterMainlineTests
{
    private const string HighOption = "social.watch_movie";
    private const string LowOption = "executor.watch_movie";
    private const string NativeContract =
        "NPC_ticket_native_invite_then_Town_Theater_Entrance_yes_then_optional_MovieTheater_Concessions_ShopMenu_then_Theater_Doors_mutex_ready_native_MovieTheaterScreening_event_and_week_friendship_receipt";

    [Theory]
    [InlineData("invite", "watch_movie_invite_guest")]
    [InlineData("enter", "watch_movie_enter")]
    [InlineData("concession", "watch_movie_concession")]
    [InlineData("screening", "watch_movie_screening")]
    public void BoundObjectiveCompilesExactlyOneFreshNativeStage(string state, string expectedKind)
    {
        var snapshot = Snapshot(state);
        var candidate = Assert.Single(Assert.Single(Evaluate(snapshot).Options).EventCandidates);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal(expectedKind, candidate.Kind);
        AssertParameter(candidate.Parameters, "continuation.movie_objective_key", "spring_movie_0:Abigail:Popcorn");
        AssertParameter(candidate.Parameters, "native_contract", NativeContract);

        var plan = new DailyPlanCompiler().Compile(new[] { Prediction(candidate) }, snapshot.StateHash);
        var planStep = Assert.Single(plan.Steps);
        Assert.Equal(expectedKind == "watch_movie_wait_guest" ? "wait_ticks" : "watch_movie", planStep.Kind);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal(LowOption, item.OptionId);
        Assert.Equal("watch_movie", Assert.Single(item.NormalizedCommand.Steps).StepType);
    }

    [Theory]
    [InlineData(1, 1, false, true)]
    [InlineData(1, 0, false, false)]
    [InlineData(1, 2, false, false)]
    [InlineData(2, 2, false, true)]
    [InlineData(2, 2, true, true)]
    [InlineData(2, 1, true, false)]
    [InlineData(1, 1, true, false)]
    public void NativeTicketCheckPrecedesTheIrreversibleClick(int before, int current, bool inviting, bool allowed) =>
        Assert.Equal(allowed, NativeMoviePayment.TicketsMatch(before, current, inviting));

    [Theory]
    [InlineData("__alone__", null, false, false, false, true)]
    [InlineData("__alone__", "Sam", false, true, false, false)]
    [InlineData("Sam", null, false, false, false, false)]
    [InlineData("Sam", "Sam", false, true, false, true)]
    [InlineData("Sam", "Sam", false, false, false, false)]
    [InlineData("Sam", "Sam", true, true, false, false)]
    [InlineData("Sam", "Sam", true, true, true, true)]
    [InlineData("Sam", "Sam", false, true, true, false)]
    [InlineData("Sam", "Alex", true, true, true, false)]
    public void OnlyTheAuthorizedVisitCanSpend(string guest, string? invited, bool fulfilled,
        bool first, bool concession, bool allowed) =>
        Assert.Equal(allowed, NativeMoviePayment.InvitationMatches(guest, invited, fulfilled, first, concession));

    [Fact]
    public void ConcessionUsesTheCompiledGuestQuoteAndOriginalBalance()
    {
        var snapshot = Snapshot("concession");
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), Evaluate(snapshot)), snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        var request = LiveRequestFactory.Build(new(), JsonSerializer.SerializeToNode(item)!.AsObject(),
            snapshot.StateHash, queue.QueueId, item.OptionId);
        var quote = Assert.IsType<int>(request.Price);
        Assert.Equal(120, quote);
        Assert.True(NativeMoviePayment.ConcessionMatches(quote, 120, 120, 120, 120));
        Assert.False(NativeMoviePayment.ConcessionMatches(quote, 150, 150, 200, 200));
        Assert.False(NativeMoviePayment.ConcessionMatches(quote, 120, 150, 200, 200));
        Assert.False(NativeMoviePayment.ConcessionMatches(quote, 120, 120, 200, 201));
        Assert.False(NativeMoviePayment.ConcessionMatches(quote, 120, 120, 119, 119));
        var parameters = Assert.Single(plan.Steps).Parameters;
        parameters[Array.FindIndex(parameters, row => row.Name == "price")] = P("price", "150");
        var rejected = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Contains("movie_concession_projection_drifted", Assert.Single(rejected.Items).BlockingReasons);
    }

    [Fact]
    public void MovieLeaseBuysTheDeficitOneReceiptAtATimeBeforeClosingAndInviting()
    {
        var attempted = new HashSet<string>();
        JsonObject? objective = null;
        foreach (var held in new[] { 0, 1, 2 })
        {
            var snapshot = BoxOffice(held);
            var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), Evaluate(snapshot), "daily.closed_loop");
            var row = Assert.Single(ranked);
            Assert.Equal(held == 2 ? "recovery_close_menu" : "buy_shop_item", row.Kind);
            var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
            var queue = new ActionQueueCompiler().Compile(plan, snapshot);
            Assert.True(queue.Status == "pending",
                string.Join(";", queue.Items.SelectMany(x => x.BlockingReasons.Concat(x.MissingStateFactors))));
            var compiled = JsonSerializer.SerializeToNode(queue)!.AsObject();
            var ranking = new JsonObject { ["ranked_event_candidates"] = JsonSerializer.SerializeToNode(ranked) };
            var locked = Assert.Single(SelectedQueueDecisionLease.Create(compiled, ranking).Candidates);
            Assert.Equal("movie_theater", locked.ObjectiveContinuation!["kind"]!.GetValue<string>());
            objective ??= locked.ObjectiveContinuation;
            Assert.True(JsonNode.DeepEquals(objective, locked.ObjectiveContinuation));
            Assert.Single(QueueReplanFilter.FilterRankedCandidates(ranking["ranked_event_candidates"]!.AsArray(), objective));
            var item = compiled["items"]![0]!.AsObject();
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(item, objective, "applied", null, true));
            Assert.True(attempted.Add(QueueReplanFilter.SemanticQueueItemKey(item)));
            if (held != 2)
            {
                Assert.Equal(1, row.Quantity);
                Assert.Equal("executor.buy_shop_item", queue.Items[0].OptionId);
                AssertParameter(plan.Steps[0].Parameters, "expected_stock_id", "ticket");
                AssertParameter(plan.Steps[0].Parameters, "continuation.movie_tickets_missing", (2 - held).ToString());
                var receipt = JsonNode.Parse("""
                    {"option_id":"executor.buy_shop_item","status":"applied","primitive_verification_status":"verified",
                     "changed_facts":[{"path":"player.money","before":4000,"after":3000},
                                      {"path":"player.inventory.(O)809.count","before":0,"after":1}]}
                    """)!.AsObject();
                receipt["changed_facts"]![1]!["before"] = held;
                receipt["changed_facts"]![1]!["after"] = held + 1;
                var after = JsonSerializer.SerializeToNode(BoxOffice(held + 1))!.AsObject();
                Assert.False(QueueReplanFilter.MoviePurchaseNeedsReconciliation(item, receipt, after, true));
                Assert.True(QueueReplanFilter.MoviePurchaseNeedsReconciliation(item, receipt, after, false));
                Assert.True(QueueReplanFilter.MoviePurchaseNeedsReconciliation(item, receipt, JsonSerializer.SerializeToNode(snapshot)!.AsObject(), true));
                receipt["changed_facts"]![0]!["after"] = 2900;
                Assert.True(QueueReplanFilter.MoviePurchaseNeedsReconciliation(item, receipt, after, true));
            }
            else Assert.Equal("executor.close_menu", Assert.Single(queue.Items).OptionId);
        }
        Assert.Equal("watch_movie_invite_guest", Assert.Single(Evaluate(Snapshot("invite")).Options[0].EventCandidates).Kind);
    }

    [Theory]
    [InlineData("wrong_shop")]
    [InlineData("short_cash")]
    [InlineData("short_stock")]
    [InlineData("ambiguous")]
    [InlineData("wrong_product")]
    [InlineData("price_changed")]
    [InlineData("no_concession_money")]
    public void MovieCannotSpendOnAnUnboundOrIncompleteVisit(string fault) =>
        Assert.Empty(Evaluate(BoxOffice(0, fault)).Options[0].EventCandidates);

    [Theory]
    [InlineData(0, 2, 2120, true)]
    [InlineData(1, 1, 1120, true)]
    [InlineData(0, 1, 2120, false)]
    [InlineData(0, 2, 2119, false)]
    [InlineData(1, 1, 1119, false)]
    public void BeforeDepartureBothTicketsAndBoundConcessionMustFit(int held, int stock, int cash, bool depart)
    {
        var preview = CandidateOptionAvailabilityEvaluatorTests.BuyPreviewSnapshot(JsonSerializer.Serialize(new
        {
            item_id = "809", qualified_item_id = "(O)809", stack = 1, quality = 0, synced_key = "ticket",
            price = 1000, stock, infinite_stock = false, currency_balance = cash,
            executor_purchase_preview_enabled = true, executor_block_reasons = Array.Empty<string>()
        }), currentTime: 1000, shopId: "BoxOffice");
        var source = BoxOffice(held);
        var player = JsonSerializer.SerializeToNode(preview.State["player"])!;
        player["movie_theater"] = JsonSerializer.SerializeToNode(source.State["player"].GetProperty("movie_theater"));
        player["money"]!["value"] = cash;
        player["inventory"] = JsonSerializer.SerializeToNode(source.State["player"].GetProperty("inventory"));
        preview.State["player"] = player.Deserialize<JsonElement>();
        preview.State["npcs"] = source.State["npcs"];
        preview.StateHash = SnapshotHash.ComputeStateHash(preview.State);

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), Evaluate(preview), "daily.closed_loop");
        if (!depart)
        {
            Assert.Empty(ranked);
            return;
        }
        var plan = new DailyPlanCompiler().Compile(ranked, preview.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("traverse_connector", step.Kind);
        AssertParameter(step.Parameters, "continuation.movie_tickets_missing", (2 - held).ToString());
        AssertParameter(step.Parameters, "continuation.movie_concession_id", "Popcorn");
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, preview).Status);
    }

    [Theory]
    [InlineData("invite", "movie_guest_already_invited_by_someone")]
    [InlineData("invite", "player_already_invited_movie_guest")]
    [InlineData("enter", "movie_guest_rejects_current_movie")]
    [InlineData("concession", "movie_guest_already_watched_this_week")]
    public void InvitationNeverOverridesOtherGuestRestrictions(string stage, string reason)
    {
        var snapshot = Snapshot(stage);
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        var guest = player["movie_theater"]!["value"]!["guest_options"]![0]!;
        guest["blocked_reasons"]!.AsArray().Add(reason);
        guest["can_invite_now"] = false;
        snapshot.State["player"] = player.Deserialize<JsonElement>();
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        Assert.Empty(Evaluate(snapshot).Options[0].EventCandidates);
    }

    [Fact]
    public void MissingSecondTicketReservesTimeWithoutSchedulingDuplicatePayment()
    {
        var snapshot = BoxOffice(0);
        var rows = new EventCandidateRanker().Rank(new BaselineTrainingReport(), Evaluate(snapshot), "daily.closed_loop");
        var compiler = new DailyPlanCompiler();
        var shortPlan = compiler.CompileWithJointCalendar(rows, snapshot.StateHash, 1000, availableMinutes: 2);
        Assert.Empty(shortPlan.Steps);
        Assert.Contains("aggregate_time_budget_exceeded", Assert.Single(shortPlan.CandidateAudit).Reasons);
        var fits = compiler.CompileWithJointCalendar(rows, snapshot.StateHash, 1000, availableMinutes: 3);
        Assert.Equal(["buy_shop_item", "close_menu"], fits.Steps.Select(s => s.Kind));
    }

    [Fact]
    public void InvitedGuestRequiresOnlyOneTicketAndTheMenuTimerIsRespected()
    {
        var invited = BoxOffice(0, "invited");
        var candidate = Assert.Single(Evaluate(invited).Options[0].EventCandidates);
        AssertParameter(candidate.Parameters, "continuation.movie_tickets_missing", "1");
        var waiting = BoxOffice(0, "timer");
        var rows = new EventCandidateRanker().Rank(new BaselineTrainingReport(), Evaluate(waiting), "daily.closed_loop");
        var plan = new DailyPlanCompiler().Compile(rows, waiting.StateHash);
        Assert.Equal("wait_ticks", plan.Steps[0].Kind);
    }

    private static SnapshotEnvelope BoxOffice(int held, string fault = "")
    {
        var snapshot = Snapshot(fault == "invited" ? "enter" : "invite");
        var state = JsonSerializer.SerializeToNode(snapshot.State)!.AsObject();
        var player = state["player"]!;
        var movie = player["movie_theater"]!["value"]!;
        movie["movie_ticket_count"] = held;
        movie["movie_ticket_slots"] = held == 0 ? new JsonArray() :
            new JsonArray(new JsonObject { ["slot_index"] = 0, ["stack"] = held });
        var cash = fault switch { "short_cash" => 1000, "invited" => 1120, "no_concession_money" => 2000, _ => 4000 };
        player["money"]!["value"] = cash;
        player["seed_inventory"] = JsonSerializer.SerializeToNode(Field(Array.Empty<object>()));
        state["farm"] = JsonSerializer.SerializeToNode(new { crop_catalog = Field(Array.Empty<object>()) });
        state["time"] = JsonSerializer.SerializeToNode(new { time = Field(1000), season = Field("spring") });
        var price = fault == "price_changed" ? 1001 : 1000;
        var wait = fault == "timer";
        var entry = new
        {
            item_id = "809", qualified_item_id = fault == "wrong_product" ? "(O)710" : "(O)809",
            display_name = "Movie Ticket", price, total_price_for_one_purchase = price,
            stock = fault == "short_stock" ? 1 : 2, infinite_stock = false, synced_key = "ticket", stack = 1, quality = 0,
            currency_balance = cash, trade_item = (string?)null, is_recipe = false, action_when_purchased_may_discard_or_mutate = false,
            executor_purchase_enabled = !wait, executor_block_reasons = wait ? new[] { "shop_menu_safety_timer_active" } : Array.Empty<string>(),
            can_buy_item = true, can_afford_one_with_currency = true, can_afford_one_with_trade_item = true, could_inventory_accept = true
        };
        state["menus"] = JsonSerializer.SerializeToNode(new
        {
            active_menu = Field(new { is_open = true, type = "ShopMenu" }),
            sleep_prompt_context = Field(new { prompt_open = false }),
            menu_specific_state = Field(new { kind = "shop", shop_id = fault == "wrong_shop" ? "FishShop" : "BoxOffice",
                held_item_present = false, read_only = false, safety_timer = wait ? 250 : 0 }),
            shop_stock = Field(new { shop_id = "BoxOffice", currency = 0, shop_on_purchase_present = false,
                read_only = false, held_item_present = false, executor_purchase_enabled = !wait, safety_timer = wait ? 250 : 0,
                entries = fault == "ambiguous" ? new[] { entry, entry } : new[] { entry } })
        });
        snapshot.State = state.Deserialize<Dictionary<string, JsonElement>>()!;
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    [Fact]
    public void InsideTheaterDoesNotRequireAThirdTicketBeforeConcessionOrScreening()
    {
        foreach (var state in new[] { "concession", "screening" })
        {
            var candidate = Assert.Single(Assert.Single(Evaluate(Snapshot(state)).Options).EventCandidates);
            Assert.DoesNotContain("buy_shop_item", candidate.Kind, StringComparison.Ordinal);
            Assert.DoesNotContain(candidate.Parameters,
                parameter => parameter.Name == "continuation.shop_id" && parameter.Value == "BoxOffice");
        }
    }

    [Fact]
    public void ClosedHoursAndProjectionDriftFailBeforeRuntime()
    {
        Assert.Empty(Assert.Single(Evaluate(Snapshot("invite", timeOfDay: 2200)).Options).EventCandidates);

        var original = Snapshot("screening");
        var candidate = Assert.Single(Assert.Single(Evaluate(original).Options).EventCandidates);
        var plan = new DailyPlanCompiler().Compile(new[] { Prediction(candidate) }, original.StateHash);
        var drifted = Snapshot("screening", fingerprint: new string('b', 64));
        plan.StateHash = drifted.StateHash;
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, drifted).Items);
        Assert.Contains("movie_theater_projection_drifted_or_closed", item.BlockingReasons);
    }

    [Fact]
    public void EndpointStageNeverBindsAnUnavailableAdjacentStand()
    {
        var snapshot = Snapshot("concession", reachableEndpointStand: false);
        Assert.Empty(Assert.Single(Evaluate(snapshot).Options).EventCandidates);
    }

    [Fact]
    public void RuntimePathUsesOnlyNativeMutationEntryPoints()
    {
        Assert.True(RuntimeTestHarnessDispatchCatalog.IsSupported(LowOption));
        Assert.False(PendingSemanticActionCatalog.TryGet(HighOption, out _));
        Assert.False(PendingSemanticActionCatalog.TryGet(LowOption, out _));
        var high = OptionCapabilityRegistrySource.GetRequired(HighOption);
        var low = OptionCapabilityRegistrySource.GetRequired(LowOption);
        Assert.Equal(new[] { "EVD-321" }, high.ReadEvidenceIds);
        Assert.Equal(new[] { "EVD-321" }, high.RuntimeEvidenceIds);
        Assert.Equal(new[] { "EVD-321" }, low.ReadEvidenceIds);
        Assert.Equal(new[] { "EVD-321" }, low.RuntimeEvidenceIds);
        Assert.True(TrainingEligibilityPolicy.IsEligible(high));
        Assert.False(TrainingEligibilityPolicy.IsEligible(low));
        Assert.Contains(HighOption, OptionCapabilityRegistrySource.TrainingAllowlist);
        Assert.DoesNotContain(LowOption, OptionCapabilityRegistrySource.TrainingAllowlist);

        var root = FindRepositoryRoot();
        var runtime = File.ReadAllText(Path.Combine(
            root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovieTheater.cs"));
        var dispatch = File.ReadAllText(Path.Combine(
            root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.cs"));
        var supported = File.ReadAllText(Path.Combine(
            root, "tools", "StardewAI.RuntimeTestHarness", "ModEntry.SupportedOptions.cs"));
        var bridge = File.ReadAllText(Path.Combine(
            root, "src", "StardewAI.TransparentBridge", "Adapters", "PlayerReadAdapter.MovieTheater.cs"));
        Assert.Contains("debug.setup_movie_theater", dispatch, StringComparison.Ordinal);
        Assert.Contains("debug.setup_movie_theater", supported, StringComparison.Ordinal);
        Assert.Contains("invitedNpcsByName", bridge, StringComparison.Ordinal);
        Assert.Contains("Game1.getCharacterFromName", bridge, StringComparison.Ordinal);
        Assert.Contains("movie.Tags?.OrderBy", bridge, StringComparison.Ordinal);
        Assert.Contains("active.Location.checkAction", runtime, StringComparison.Ordinal);
        Assert.Contains("shop.receiveLeftClick", runtime, StringComparison.Ordinal);
        Assert.Contains("dialogue.receiveLeftClick", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("skipEvent(", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("MovieTheater.Invite(", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("movieInvitations.Add", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("lastSeenMovieWeek.Set", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("changeFriendship", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("movieMutex.ReleaseLock", runtime, StringComparison.Ordinal);
    }

    private static OptionAvailabilityEnvelope Evaluate(SnapshotEnvelope snapshot) =>
        new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[]
        {
            new OptionAvailabilityCandidate
            {
                OptionId = HighOption,
                InvocationSource = OptionInvocationSource.Policy,
                Parameters = new[]
                {
                    P("continuation.movie_id", "spring_movie_0"),
                    P("continuation.movie_guest_name", "Abigail"),
                    P("continuation.movie_concession_id", "Popcorn")
                }
            }
        }, includeExecutorCalibrationOptions: true);

    private static SnapshotEnvelope Snapshot(
        string stage,
        int timeOfDay = 1000,
        string? fingerprint = null,
        bool reachableEndpointStand = true)
    {
        fingerprint ??= new string('a', 64);
        var inside = stage is "concession" or "screening";
        var invitation = stage == "invite"
            ? null
            : new
            {
                farmer_id = 50L,
                guest_name = "Abigail",
                fulfilled = inside,
                purchased_concession_id = stage == "screening" ? "Popcorn" : string.Empty
            };
        var projection = new
        {
            schema_version = "movie_theater.v1",
            projection_status = "complete_locked_base_1.6.15",
            projection_fingerprint = fingerprint,
            invocation_policy = "autonomous_social_value_with_explicit_alone_variant",
            native_contract = NativeContract,
            theater_unlocked = true,
            festival_day = false,
            time_of_day = timeOfDay,
            total_week = 8,
            player_last_seen_movie_week = 7,
            player_watched_this_week = false,
            movie_ticket_count = stage switch { "invite" => 2, "enter" => 1, _ => 0 },
            movie_ticket_slots = stage switch
            {
                "invite" => new[] { new { slot_index = 0, stack = 2 } },
                "enter" => new[] { new { slot_index = 0, stack = 1 } },
                _ => Array.Empty<object>()
            },
            movie_id = "spring_movie_0",
            movie_mutex_locked = false,
            movie_mutex_held_by_local_player = false,
            current_invitation = invitation,
            guest_options = new[]
            {
                new
                {
                    guest_name = "Abigail", location_id = "Town", tile_x = 11, tile_y = 10,
                    can_invite_now = invitation is null, movie_friendship_effective = 100,
                    friendship_points_before = 1000, last_seen_movie_week = 7,
                    blocked_reasons = invitation is null ? Array.Empty<string>() : new[]
                    {
                        "two_movie_tickets_required_for_new_guest_objective",
                        "player_already_invited_movie_guest", "movie_guest_already_invited_by_someone"
                    },
                    concessions = new[]
                    {
                        new { concession_id = "Popcorn", friendship_effective = 50, price = 120 }
                    }
                }
            },
            entrance_action_tiles = new[]
            {
                new
                {
                    tile_x = 11, tile_y = 10, action_raw = "Theater_Entrance", action_token = "Theater_Entrance",
                    stand_tiles = new[]
                    {
                        new { tile_x = 10, tile_y = 10, map_passable = true, occupied = false,
                            path_reachable = reachableEndpointStand, path_length = 0, available = reachableEndpointStand }
                    }
                }
            },
            concession_action_tiles = new[]
            {
                new
                {
                    tile_x = 14, tile_y = 10, action_raw = "Concessions", action_token = "Concessions",
                    stand_tiles = new[]
                    {
                        new { tile_x = 13, tile_y = 10, map_passable = true, occupied = false,
                            path_reachable = reachableEndpointStand, path_length = 3, available = reachableEndpointStand }
                    }
                }
            },
            screening_door_action_tiles = new[]
            {
                new
                {
                    tile_x = 14, tile_y = 10, action_raw = "Theater_Doors", action_token = "Theater_Doors",
                    stand_tiles = new[]
                    {
                        new { tile_x = 13, tile_y = 10, map_passable = true, occupied = false,
                            path_reachable = reachableEndpointStand, path_length = 3, available = reachableEndpointStand }
                    }
                }
            }
        };
        var location = inside ? "MovieTheater" : "Town";
        var json = JsonSerializer.Serialize(new
        {
            player = new
            {
                location_id = Field(location),
                tile_x = Field(10),
                tile_y = Field(10),
                money = Field(5000),
                inventory = Field(Array.Empty<object>()),
                movie_theater = Field(projection)
            },
            npcs = new
            {
                friendships = Field(Array.Empty<object>())
            },
            locations = new
            {
                collision_grid = Field(new
                {
                    location_id = location,
                    width = 40,
                    height = 30,
                    notable_tiles = Array.Empty<object>()
                }),
                route_connectors = Field(Array.Empty<object>()),
                route_graph = Field(new { status = "complete", edges = Array.Empty<object>() }),
                shops = Field(Array.Empty<object>())
            },
            menus = new { active_menu = Field(new { is_open = false, type = "none" }) }
        }, JsonOptions);
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            SchemaVersion = "transparent_state.v1",
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-08-31T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static object Field(object? value) => new
    {
        value,
        status = "available",
        source = new { kind = "game_object", path = "test" },
        adapter = "test",
        read_at_tick = 1,
        confidence = 1
    };

    private static PolicyEventCandidatePrediction Prediction(EventCandidate candidate) => new()
    {
        CandidateId = candidate.CandidateId,
        OptionId = HighOption,
        Kind = candidate.Kind,
        Available = candidate.Available,
        LocationId = candidate.LocationId,
        TileX = candidate.TileX,
        TileY = candidate.TileY,
        ExpectedEffect = candidate.ExpectedEffect,
        EstimatedTicks = candidate.EstimatedTicks,
        Parameters = candidate.Parameters
    };

    private static SmallModelActionParameter P(string name, string value) => new() { Name = name, Value = value };

    private static void AssertParameter(SmallModelActionParameter[] parameters, string name, string value) =>
        Assert.Contains(parameters, parameter => parameter.Name == name && parameter.Value == value);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
