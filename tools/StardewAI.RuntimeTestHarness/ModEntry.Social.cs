using HarmonyLib;
using Microsoft.Xna.Framework;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using StardewAI.Contracts.Training;
using StardewAI.SharedNative;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.GameData.Crops;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using XnaRectangle = Microsoft.Xna.Framework.Rectangle;
using TileLocation = xTile.Dimensions.Location;
using TileRectangle = xTile.Dimensions.Rectangle;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry : Mod
{
    private TrainingExecutionResult ExecuteSocialInteract(TrainingExecutionRequest request)
    {
        var reasons = ValidateExecutionRequest(request);
        if (reasons.Count > 0)
        {
            return BuildSocialBlockedResult(request, false, null, "social_interact", reasons.ToArray());
        }

        var npcName = request.SocialNpcName;
        var actionKind = request.SocialActionKind;
        if (string.IsNullOrWhiteSpace(npcName))
        {
            return BuildSocialBlockedResult(request, false, null, "social_interact", "social_npc_name_required");
        }
        if (actionKind is not ("talk" or "gift" or "bouquet" or "propose_marriage" or "propose_roommate"))
        {
            return BuildSocialBlockedResult(request, false, null, "social_interact", "social_action_kind_not_supported");
        }

        if (string.IsNullOrWhiteSpace(request.LocationId))
        {
            return BuildSocialBlockedResult(request, false, null, "social_interact", "social_location_id_required");
        }

        if (!string.Equals(Game1.currentLocation.NameOrUniqueName, request.LocationId, StringComparison.Ordinal))
        {
            return BuildSocialBlockedResult(request, false, null, "social_interact", "social_location_id_mismatch");
        }

        if (Game1.activeClickableMenu is not null)
        {
            return BuildSocialBlockedResult(request, false, null, "social_interact", "social_interact_menu_must_be_clear");
        }

        if (!request.SocialObservedNpcTileX.HasValue || !request.SocialObservedNpcTileY.HasValue)
        {
            return BuildSocialBlockedResult(request, false, null, "social_interact", "social_npc_coordinates_required");
        }

        var npc = Game1.currentLocation.characters
            .FirstOrDefault(character => string.Equals(character.Name, npcName, StringComparison.Ordinal));
        if (npc is null)
        {
            return BuildSocialBlockedResult(request, false, null, "social_interact", "social_npc_not_in_current_location");
        }

        var npcTile = npc.TilePoint;
        if (npcTile.X != request.SocialObservedNpcTileX.Value ||
            npcTile.Y != request.SocialObservedNpcTileY.Value)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_npc_moved_from_observed_tile");
        }

        if (!npc.IsVillager)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_npc_not_ordinary_villager");
        }

        if (npc.IsMonster)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_npc_is_monster");
        }

        if (npc.IsInvisible)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_npc_invisible");
        }

        if (npc.isSleeping.Value)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_npc_sleeping");
        }

        if (!npc.CanSocialize)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_npc_cannot_socialize");
        }

        var playerTile = Game1.player.TilePoint;
        if (Math.Abs(playerTile.X - npcTile.X) + Math.Abs(playerTile.Y - npcTile.Y) != 1)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_player_not_adjacent_to_npc");
        }

        var actionTargetRectangle = new XnaRectangle(npcTile.X * 64, npcTile.Y * 64, 64, 64);
        if (!npc.GetBoundingBox().Intersects(actionTargetRectangle))
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_npc_not_intersecting_action_target_rectangle");
        }

        if (actionKind == "talk" && Game1.player.ActiveObject is not null)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_talk_active_object_must_be_cleared_first");
        }

        var beforeNpcLocation = Game1.currentLocation.NameOrUniqueName;
        var beforeNpcTile = npc.TilePoint;
        var beforeNpcVisible = !npc.IsInvisible;
        var beforeNpcSleeping = npc.isSleeping.Value;
        var beforeNpcOrdinary = npc.IsVillager && !npc.IsMonster;
        var beforePlayerTile = Game1.player.TilePoint;
        var beforeFacing = Game1.player.FacingDirection;
        var beforeSelectedSlot = Game1.player.CurrentToolIndex;
        var beforeMenuOpen = Game1.activeClickableMenu is not null;
        var beforeMenuType = Game1.activeClickableMenu?.GetType().Name ?? "none";
        var beforeDialogueOpen = Game1.dialogueUp;
        var beforeDialogueSpeakerName = Game1.currentSpeaker?.Name ?? string.Empty;
        var beforeDialogue = ReadExistingSocialDialogue(npc);
        var (beforeDialogueCount, beforeDialogueKey) = beforeDialogue;

        var beforeTalkedToToday = false;
        var beforeGiftsToday = 0;
        var beforeGiftsThisWeek = 0;
        var beforePoints = 0;
        var beforeFriendshipRowExists = false;
        var beforeFriendshipStatus = string.Empty;
        bool? beforeRoommateMarriage = null;
        int? beforeWeddingDate = null;
        if (Game1.player.friendshipData.TryGetValue(npcName, out var friendshipEntry))
        {
            beforeFriendshipRowExists = true;
            beforeTalkedToToday = friendshipEntry.TalkedToToday;
            beforeGiftsToday = friendshipEntry.GiftsToday;
            beforeGiftsThisWeek = friendshipEntry.GiftsThisWeek;
            beforePoints = friendshipEntry.Points;
            beforeFriendshipStatus = friendshipEntry.Status.ToString();
            beforeRoommateMarriage = friendshipEntry.RoommateMarriage;
            beforeWeddingDate = friendshipEntry.WeddingDate?.TotalDays;
        }
        var beforeSpouse = Game1.player.spouse ?? string.Empty;

        int? expectedFriendshipDelta = null;
        if (actionKind is "talk" or "gift")
        {
            if (!int.TryParse(request.SocialExpectedFriendshipDelta, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedExpectedDelta))
            {
                return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_expected_friendship_delta_required_or_malformed");
            }
            expectedFriendshipDelta = parsedExpectedDelta;
        }
        if (actionKind == "talk" && request.SocialExpectedTalkedToTodayBefore.HasValue &&
            request.SocialExpectedTalkedToTodayBefore.Value != beforeTalkedToToday)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_talked_to_today_precondition_mismatch");
        }
        if (actionKind == "talk" && beforeTalkedToToday)
        {
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_talk_already_completed_today");
        }

        var finalGreetings = actionKind == "talk"
            ? NativeSocialGreeting.Pending(Game1.player).Where(q => NativeSocialGreeting.IsFinal(q, npcName)).ToArray()
            : Array.Empty<StardewValley.Quests.SocializeQuest>();
        var talk = actionKind == "talk"
            ? NativeSocialGreeting.Project(npc, Game1.player, beforePoints, finalGreetings.Length)
            : default;
        if (actionKind == "talk" && expectedFriendshipDelta != talk.Total)
            return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_talk_projection_changed");
        var otherPoints = finalGreetings.Length == 0 ? null : Game1.player.friendshipData.Keys
            .ToDictionary(name => name, name => Game1.player.friendshipData[name].Points, StringComparer.Ordinal);

        int? beforeGiftStack = null;
        string beforeGiftItemId = string.Empty;
        int? beforeGiftQuality = null;
        int? beforeGiftSlot = null;

        if (actionKind != "talk")
        {
            var slotIndex = request.SocialGiftSlotIndex ?? -1;
            if (slotIndex < 0 || slotIndex >= Game1.player.Items.Count)
            {
                return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_gift_slot_index_invalid");
            }

            var item = Game1.player.Items[slotIndex];
            if (item is null)
            {
                return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_gift_slot_empty");
            }

            if (!string.IsNullOrWhiteSpace(request.SocialGiftQualifiedItemId) &&
                !string.Equals(item.QualifiedItemId, request.SocialGiftQualifiedItemId, StringComparison.OrdinalIgnoreCase))
            {
                return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_gift_item_id_mismatch");
            }

            if (item.Stack <= 0)
            {
                return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_gift_stack_empty");
            }

            if (actionKind == "gift" && !npc.CanReceiveGifts())
            {
                return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_npc_cannot_receive_gifts");
            }

            if (actionKind == "gift")
            {
                var isStardropTea = string.Equals(item.QualifiedItemId, "(O)StardropTea", StringComparison.Ordinal);
                var isSpouse = string.Equals(Game1.player.spouse, npcName, StringComparison.Ordinal);
                var isBirthday = npc.isBirthday();
                var dailyExhausted = beforeGiftsToday >= 1;
                var weeklyExhausted = beforeGiftsThisWeek >= 2;
                if (dailyExhausted && !isStardropTea)
                {
                    return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_gift_daily_limit_exhausted");
                }
                if (weeklyExhausted && !isSpouse && !isBirthday && !isStardropTea)
                {
                    return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_gift_weekly_limit_exhausted");
                }
            }
            else
            {
                var partnershipReasons = PartnershipRuntimeBlockReasons(actionKind, npc, item, friendshipEntry);
                if (partnershipReasons.Length > 0)
                {
                    return BuildSocialBlockedResult(request, true, npc, "social_interact", partnershipReasons);
                }
            }

            beforeGiftStack = item.Stack;
            beforeGiftItemId = item.QualifiedItemId;
            beforeGiftQuality = (item as StardewValley.Object)?.Quality;
            beforeGiftSlot = slotIndex;
        }

        var before = new SocialObservation(
            Npc: new(
                Present: true,
                Location: beforeNpcLocation,
                Tile: beforeNpcTile,
                Visible: beforeNpcVisible,
                Sleeping: beforeNpcSleeping,
                Ordinary: beforeNpcOrdinary),
            Player: new(
                Tile: beforePlayerTile,
                Facing: beforeFacing,
                SelectedSlot: beforeSelectedSlot),
            Menu: new(
                Open: beforeMenuOpen,
                Type: beforeMenuType,
                DialogueOpen: beforeDialogueOpen,
                DialogueCount: beforeDialogueCount,
                DialogueKey: beforeDialogueKey,
                DialogueSpeakerName: beforeDialogueSpeakerName),
            Friendship: new(
                Points: beforePoints,
                TalkedToToday: beforeTalkedToToday,
                GiftsToday: beforeGiftsToday,
                GiftsThisWeek: beforeGiftsThisWeek,
                RowExists: beforeFriendshipRowExists),
            Gift: new(
                Stack: beforeGiftStack,
                ItemId: beforeGiftItemId,
                Quality: beforeGiftQuality,
                Slot: beforeGiftSlot));

        var startTicks = Game1.ticks;
        var startedAt = DateTimeOffset.UtcNow.ToString("O");

        if (actionKind != "talk" && beforeGiftSlot.HasValue)
        {
            Game1.player.CurrentToolIndex = beforeGiftSlot.Value;

            var item = Game1.player.Items[beforeGiftSlot.Value];
            if (Game1.player.ActiveObject is null ||
                Game1.player.ActiveObject.QualifiedItemId != item?.QualifiedItemId ||
                Game1.player.ActiveObject.Stack != (item?.Stack ?? 0))
            {
                Game1.player.CurrentToolIndex = beforeSelectedSlot;
                return BuildSocialBlockedResult(request, true, npc, "social_interact", "social_gift_active_object_not_selected");
            }
        }

        Game1.player.faceDirection(DirectionTo(beforePlayerTile, npcTile));

        var viewportRect = new TileRectangle(Game1.viewport.X, Game1.viewport.Y, Game1.viewport.Width, Game1.viewport.Height);
        var handled = Game1.currentLocation.checkAction(
            new TileLocation(npcTile.X, npcTile.Y),
            viewportRect,
            Game1.player);

        var endTicks = Game1.ticks;
        var actualTicks = Math.Max(0, endTicks - startTicks);
        var completedAt = DateTimeOffset.UtcNow.ToString("O");

        var afterFacing = Game1.player.FacingDirection;
        var afterSelectedSlot = Game1.player.CurrentToolIndex;
        var afterMenuOpen = Game1.activeClickableMenu is not null;
        var afterMenuType = Game1.activeClickableMenu?.GetType().Name ?? "none";
        var afterDialogueOpen = Game1.dialogueUp;
        var afterDialogueSpeakerName = Game1.currentSpeaker?.Name ?? string.Empty;

        var afterNpcMember = Game1.currentLocation.characters
            .FirstOrDefault(character => string.Equals(character.Name, npcName, StringComparison.Ordinal));
        var afterNpcPresent = afterNpcMember is not null;
        var afterNpcLocation = afterNpcPresent ? Game1.currentLocation.NameOrUniqueName : string.Empty;
        var afterNpcTile = afterNpcMember is not null ? afterNpcMember.TilePoint : (Point?)null;
        var afterNpcVisible = afterNpcMember is not null ? !afterNpcMember.IsInvisible : (bool?)null;
        var afterNpcSleeping = afterNpcMember is not null ? afterNpcMember.isSleeping.Value : (bool?)null;
        var afterNpcOrdinary = afterNpcMember is not null ? afterNpcMember.IsVillager && !afterNpcMember.IsMonster : (bool?)null;
        var afterPlayerTile = Game1.player.TilePoint;
        var afterDialogue = ReadExistingSocialDialogue(afterNpcMember);
        var (afterDialogueCount, afterDialogueKey) = afterDialogue;
        var hasDialogueChange = afterDialogue.ChangedFrom(beforeDialogue) ||
            afterDialogueOpen != beforeDialogueOpen ||
            !string.Equals(afterDialogueSpeakerName, beforeDialogueSpeakerName, StringComparison.Ordinal);

        var afterTalkedToToday = false;
        var afterGiftsToday = 0;
        var afterGiftsThisWeek = 0;
        var afterPoints = 0;
        var afterFriendshipRowExists = false;
        var afterFriendshipStatus = string.Empty;
        bool? afterRoommateMarriage = null;
        int? afterWeddingDate = null;
        if (Game1.player.friendshipData.TryGetValue(npcName, out var afterFriendshipEntry))
        {
            afterFriendshipRowExists = true;
            afterTalkedToToday = afterFriendshipEntry.TalkedToToday;
            afterGiftsToday = afterFriendshipEntry.GiftsToday;
            afterGiftsThisWeek = afterFriendshipEntry.GiftsThisWeek;
            afterPoints = afterFriendshipEntry.Points;
            afterFriendshipStatus = afterFriendshipEntry.Status.ToString();
            afterRoommateMarriage = afterFriendshipEntry.RoommateMarriage;
            afterWeddingDate = afterFriendshipEntry.WeddingDate?.TotalDays;
        }
        var afterSpouse = Game1.player.spouse ?? string.Empty;

        int? afterGiftStack = null;
        string afterGiftItemId = string.Empty;
        int? afterGiftQuality = null;
        int? afterGiftSlot = null;

        if (actionKind != "talk" && beforeGiftSlot.HasValue && beforeGiftSlot.Value < Game1.player.Items.Count)
        {
            var afterItem = Game1.player.Items[beforeGiftSlot.Value];
            afterGiftStack = afterItem?.Stack;
            afterGiftItemId = afterItem?.QualifiedItemId ?? string.Empty;
            afterGiftQuality = (afterItem as StardewValley.Object)?.Quality;
            afterGiftSlot = beforeGiftSlot.Value;
        }

        var after = new SocialObservation(
            Npc: new(
                Present: afterNpcPresent,
                Location: afterNpcLocation,
                Tile: afterNpcTile,
                Visible: afterNpcVisible,
                Sleeping: afterNpcSleeping,
                Ordinary: afterNpcOrdinary),
            Player: new(
                Tile: afterPlayerTile,
                Facing: afterFacing,
                SelectedSlot: afterSelectedSlot),
            Menu: new(
                Open: afterMenuOpen,
                Type: afterMenuType,
                DialogueOpen: afterDialogueOpen,
                DialogueCount: afterDialogueCount,
                DialogueKey: afterDialogueKey,
                DialogueSpeakerName: afterDialogueSpeakerName),
            Friendship: new(
                Points: afterPoints,
                TalkedToToday: afterTalkedToToday,
                GiftsToday: afterGiftsToday,
                GiftsThisWeek: afterGiftsThisWeek,
                RowExists: afterFriendshipRowExists),
            Gift: new(
                Stack: afterGiftStack,
                ItemId: afterGiftItemId,
                Quality: afterGiftQuality,
                Slot: afterGiftSlot));

        TrainingExecutionResult Receipt(SocialVerdict verdict) =>
            BuildSocialInteractResult(request, handled, npcName, before, after, verdict,
                startedAt, completedAt, actualTicks);

        if (actionKind == "talk" && !handled)
        {
            return Receipt(new SocialVerdict(
                Status: "blocked",
                "observed_mismatch", new[] { "native_checkAction_not_handled_for_talk" },
                "native_checkAction_not_handled_for_talk", "executor_calibration"));
        }

        if (actionKind == "talk" && handled)
        {
            var completed = finalGreetings.Count(q => q.completed.Value && q.whoToGreet.Count == 0);
            var friendshipDeltaMatches = talk.Matches(expectedFriendshipDelta, afterPoints - beforePoints,
                completed, afterTalkedToToday);
            var hasTalkChange = afterTalkedToToday != beforeTalkedToToday;
            var hasFriendshipChange = afterPoints != beforePoints;
            var socialTransitionObserved = hasTalkChange || hasDialogueChange || hasFriendshipChange ||
                afterMenuOpen != beforeMenuOpen ||
                afterMenuType != beforeMenuType;

            if (!socialTransitionObserved || !friendshipDeltaMatches)
            {
                return Receipt(new SocialVerdict(
                    Status: "blocked",
                    "observed_mismatch", new[] { friendshipDeltaMatches ? "native_handled_but_no_social_transition_observed" : "social_friendship_delta_mismatch" },
                    friendshipDeltaMatches ? "native_handled_but_no_social_transition_observed" : "social_friendship_delta_mismatch", "executor_calibration"));
            }

            var result = Receipt(new SocialVerdict(
                Status: "applied",
                "verified", new[] { "native_talk_handled", "observable_social_transition", "exact_friendship_delta_verified" },
                string.Empty, string.Empty));
            if (otherPoints is not null)
            {
                SocialGreetingReceipt.Append(result, talk, finalGreetings.Select(q =>
                    (q.id.Value, Game1.player.questLog.Contains(q))).ToArray(), otherPoints,
                    name => Game1.player.friendshipData.TryGetValue(name, out var other) ? other.Points : null);
            }
            return result;
        }

        if (actionKind is "bouquet" or "propose_marriage" or "propose_roommate")
        {
            var itemConsumed = beforeGiftStack.HasValue &&
                ((!afterGiftStack.HasValue && beforeGiftStack.Value == 1) ||
                    (afterGiftStack.HasValue &&
                        string.Equals(afterGiftItemId, beforeGiftItemId, StringComparison.Ordinal) &&
                        afterGiftStack.Value == beforeGiftStack.Value - 1));
            var transitionVerified = actionKind == "bouquet"
                ? string.Equals(afterFriendshipStatus, "Dating", StringComparison.Ordinal) &&
                    !string.Equals(beforeFriendshipStatus, "Dating", StringComparison.Ordinal)
                : string.Equals(afterFriendshipStatus, "Engaged", StringComparison.Ordinal) &&
                    string.Equals(afterSpouse, npcName, StringComparison.Ordinal) &&
                    afterWeddingDate.HasValue && afterWeddingDate.Value > Game1.Date.TotalDays &&
                    afterRoommateMarriage == (actionKind == "propose_roommate");
            var verified = handled && itemConsumed && transitionVerified;
            var result = Receipt(new SocialVerdict(
                Status: verified ? "applied" : "blocked",
                verified ? "verified" : "observed_mismatch",
                verified
                    ? new[] { "native_partnership_branch_handled", "exact_one_relationship_item_consumed", "relationship_transition_verified" }
                    : new[] { handled ? "native_partnership_transition_incomplete" : "native_checkAction_not_handled_for_partnership" },
                verified ? string.Empty : "native_partnership_transition_incomplete",
                "evaluation_only"));
            result.PartnershipFriendshipStatusBefore = beforeFriendshipStatus;
            result.PartnershipFriendshipStatusAfter = afterFriendshipStatus;
            result.PartnershipSpouseBefore = beforeSpouse;
            result.PartnershipSpouseAfter = afterSpouse;
            result.PartnershipRoommateMarriageBefore = beforeRoommateMarriage;
            result.PartnershipRoommateMarriageAfter = afterRoommateMarriage;
            result.PartnershipWeddingDateTotalDaysBefore = beforeWeddingDate;
            result.PartnershipWeddingDateTotalDaysAfter = afterWeddingDate;
            return result;
        }

        if (actionKind == "gift" && !handled)
        {
            return Receipt(new SocialVerdict(
                Status: "blocked",
                "observed_mismatch", new[] { "native_checkAction_not_handled_for_gift" },
                "native_checkAction_not_handled_for_gift", "executor_calibration"));
        }

        if (actionKind == "gift")
        {
            bool itemConsumed;
            if (!afterGiftStack.HasValue)
            {
                itemConsumed = beforeGiftStack.HasValue && beforeGiftStack.Value == 1;
            }
            else
            {
                itemConsumed = beforeGiftStack.HasValue &&
                    string.Equals(afterGiftItemId, beforeGiftItemId, StringComparison.Ordinal) &&
                    afterGiftStack.Value == beforeGiftStack.Value - 1;
            }

            if (!itemConsumed && afterGiftStack.HasValue && afterGiftStack.Value > 0 &&
                beforeGiftSlot.HasValue && beforeGiftSlot.Value < Game1.player.Items.Count)
            {
                var slotItem = Game1.player.Items[beforeGiftSlot.Value];
                if (slotItem is not null &&
                    !string.Equals(slotItem.QualifiedItemId, beforeGiftItemId, StringComparison.Ordinal))
                {
                    itemConsumed = false;
                }
            }

            var hasFriendshipChange = afterPoints != beforePoints;
            var hasGiftCounterChange = afterGiftsToday != beforeGiftsToday || afterGiftsThisWeek != beforeGiftsThisWeek;
            var hasSocialEffect = hasDialogueChange || hasFriendshipChange || hasGiftCounterChange ||
                afterMenuOpen != beforeMenuOpen || afterMenuType != beforeMenuType;

            if (!itemConsumed && handled)
            {
                return Receipt(new SocialVerdict(
                    Status: "blocked",
                    "observed_mismatch", new[] { "native_handled_but_gift_item_not_consumed" },
                    "native_handled_but_gift_item_not_consumed", "executor_calibration"));
            }

            var friendshipDeltaMatches = expectedFriendshipDelta.HasValue &&
                afterPoints - beforePoints == expectedFriendshipDelta.Value;
            var verified = handled && itemConsumed && hasSocialEffect && friendshipDeltaMatches;
            return Receipt(new SocialVerdict(
                Status: verified ? "applied" : "blocked",
                verified ? "verified" : "observed_mismatch",
                verified ? new[] { "native_gift_handled", "exact_one_item_consumed", "observable_social_effect", "exact_friendship_delta_verified" }
                    : new[] { friendshipDeltaMatches ? "native_gift_handled_but_incomplete_verification" : "social_friendship_delta_mismatch" },
                verified ? string.Empty : friendshipDeltaMatches ? "native_gift_handled_but_incomplete_verification" : "social_friendship_delta_mismatch",
                "executor_calibration"));
        }

        return BuildSocialBlockedResult(request, true, null, "social_interact", "social_unexpected_state_after_interact");
    }

    private static string[] PartnershipRuntimeBlockReasons(string actionKind, NPC npc, Item item, Friendship? friendship)
    {
        var reasons = new List<string>();
        if (friendship is null)
        {
            reasons.Add("partnership_friendship_row_missing");
            return reasons.ToArray();
        }

        var playerCommitted = Game1.player.isMarriedOrRoommates() || Game1.player.isEngaged();
        if (actionKind == "bouquet")
        {
            if (item.QualifiedItemId != "(O)458") reasons.Add("partnership_bouquet_item_mismatch");
            if (!npc.datable.Value) reasons.Add("partnership_target_not_datable");
            if (npc.isMarriedOrEngaged()) reasons.Add("partnership_target_already_committed");
            if (friendship.IsDating()) reasons.Add("partnership_already_dating");
            if (friendship.IsDivorced()) reasons.Add("partnership_divorced_target_rejects_bouquet");
            if (friendship.Points < 2000) reasons.Add("partnership_bouquet_requires_2000_points");
        }
        else if (actionKind == "propose_marriage")
        {
            if (item.QualifiedItemId != "(O)460") reasons.Add("partnership_mermaid_pendant_item_mismatch");
            if (!npc.datable.Value) reasons.Add("partnership_target_not_datable");
            if (npc.isMarriedOrEngaged()) reasons.Add("partnership_target_already_committed");
            if (friendship.IsDivorced()) reasons.Add("partnership_divorced_target_rejects_proposal");
            if (friendship.Points < 2500) reasons.Add("partnership_marriage_proposal_requires_2500_points");
            if (playerCommitted) reasons.Add("partnership_player_already_committed");
            if (Game1.player.HouseUpgradeLevel < 1) reasons.Add("partnership_proposal_requires_house_upgrade");
        }
        else
        {
            var expectedTag = ItemContextTagManager.SanitizeContextTag("propose_roommate_" + npc.Name);
            if (!item.HasContextTag(expectedTag)) reasons.Add("partnership_roommate_item_context_tag_mismatch");
            if (npc.Name != "Krobus") reasons.Add("partnership_vanilla_roommate_target_must_be_krobus");
            if (npc.isMarriedOrEngaged()) reasons.Add("partnership_target_already_committed");
            if (friendship.Points / NPC.friendshipPointsPerHeartLevel < 10) reasons.Add("partnership_roommate_proposal_requires_10_hearts");
            if (playerCommitted) reasons.Add("partnership_player_already_committed");
            if (Game1.player.HouseUpgradeLevel < 1) reasons.Add("partnership_proposal_requires_house_upgrade");
        }

        return reasons.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static SocialDialogueReceipt ReadExistingSocialDialogue(NPC? npc) =>
        SocialDialogueReceipt.Read(npc?.TemporaryDialogue, Game1.npcDialogues,
            npc is { IsVillager: true } ? npc.Name : null, static line => line?.TranslationKey);

    private static TrainingExecutionResult BuildSocialBlockedResult(
        TrainingExecutionRequest request, bool npcResolved, NPC? npc, string primitiveKind, params string[] reasons)
    {
        var safePlayer = Context.IsWorldReady ? Game1.player : null;
        var safeLocation = Context.IsWorldReady ? Game1.currentLocation : null;
        var allReasons = new List<string>(reasons);

        if (!Context.IsWorldReady)
        {
            allReasons.Insert(0, "world_not_ready");
        }

        var npcName = request.SocialNpcName ?? string.Empty;

        var beforePoints = 0;
        var beforeTalkedToToday = false;
        var beforeGiftsToday = 0;
        var beforeGiftsThisWeek = 0;
        bool? beforeFriendshipRowExists = null;
        if (npcResolved && !string.IsNullOrWhiteSpace(npcName) && safePlayer is not null &&
            safePlayer.friendshipData.TryGetValue(npcName, out var beforeFriendshipEntry))
        {
            beforeFriendshipRowExists = true;
            beforePoints = beforeFriendshipEntry.Points;
            beforeTalkedToToday = beforeFriendshipEntry.TalkedToToday;
            beforeGiftsToday = beforeFriendshipEntry.GiftsToday;
            beforeGiftsThisWeek = beforeFriendshipEntry.GiftsThisWeek;
        }
        else if (npcResolved && !string.IsNullOrWhiteSpace(npcName) && safePlayer is not null)
        {
            beforeFriendshipRowExists = false;
        }

        int? beforeGiftStack = null;
        string beforeGiftItemId = string.Empty;
        int? beforeGiftQuality = null;
        int? beforeGiftSlot = null;
        if (request.SocialActionKind == "gift" && request.SocialGiftSlotIndex.HasValue && safePlayer is not null)
        {
            var slotIndex = request.SocialGiftSlotIndex.Value;
            if (slotIndex >= 0 && slotIndex < safePlayer.Items.Count)
            {
                var item = safePlayer.Items[slotIndex];
                if (item is not null)
                {
                    beforeGiftStack = item.Stack;
                    beforeGiftItemId = item.QualifiedItemId;
                    beforeGiftQuality = (item as StardewValley.Object)?.Quality;
                    beforeGiftSlot = slotIndex;
                }
            }
        }

        var (beforeDialogueCount, beforeDialogueKey) = ReadExistingSocialDialogue(npc);

        var safePlayerTile = safePlayer?.TilePoint;
        var safeLocationName = safeLocation?.NameOrUniqueName ?? string.Empty;

        return new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = "blocked",
            FeedbackAvailable = true,
            StartedAt = DateTimeOffset.UtcNow.ToString("O"),
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            ActualTicks = 0,
            PrimitiveKind = primitiveKind,
            PrimitiveVerificationStatus = "blocked",
            PrimitiveVerificationReasons = allReasons.ToArray(),
            RequestedEffect = SocialInteractRequestedEffect(request),
            ObservedEffect = SocialInteractObservedEffect(),
            BlockReasons = allReasons.ToArray(),
            FailureCategory = allReasons.Count > 0 ? allReasons[0] : string.Empty,
            TrainingImpactScope = "executor_calibration",
            SocialActionKind = request.SocialActionKind ?? string.Empty,
            SocialNpcName = npcName,
            SocialNativeHandled = false,
            SocialNpcPresentBefore = npcResolved ? true : null,
            SocialNpcPresentAfter = npcResolved ? true : null,
            SocialNpcLocationBefore = npcResolved && safeLocation is not null ? (npc?.currentLocation?.NameOrUniqueName ?? safeLocationName) : string.Empty,
            SocialNpcLocationAfter = npcResolved && safeLocation is not null ? (npc?.currentLocation?.NameOrUniqueName ?? safeLocationName) : string.Empty,
            SocialNpcTileXBefore = npcResolved && npc is not null ? npc.TilePoint.X : null,
            SocialNpcTileYBefore = npcResolved && npc is not null ? npc.TilePoint.Y : null,
            SocialNpcTileXAfter = npcResolved && npc is not null ? npc.TilePoint.X : null,
            SocialNpcTileYAfter = npcResolved && npc is not null ? npc.TilePoint.Y : null,
            SocialNpcVisibleBefore = npcResolved && npc is not null ? !npc.IsInvisible : null,
            SocialNpcVisibleAfter = npcResolved && npc is not null ? !npc.IsInvisible : null,
            SocialNpcSleepingBefore = npcResolved && npc is not null ? npc.isSleeping.Value : null,
            SocialNpcSleepingAfter = npcResolved && npc is not null ? npc.isSleeping.Value : null,
            SocialNpcOrdinaryBefore = npcResolved && npc is not null ? npc.IsVillager && !npc.IsMonster : null,
            SocialNpcOrdinaryAfter = npcResolved && npc is not null ? npc.IsVillager && !npc.IsMonster : null,
            SocialPlayerTileXBefore = safePlayerTile?.X,
            SocialPlayerTileYBefore = safePlayerTile?.Y,
            SocialPlayerFacingBefore = safePlayer?.FacingDirection,
            SocialPlayerSelectedSlotBefore = safePlayer?.CurrentToolIndex,
            SocialPlayerTileXAfter = safePlayerTile?.X,
            SocialPlayerTileYAfter = safePlayerTile?.Y,
            SocialPlayerFacingAfter = safePlayer?.FacingDirection,
            SocialPlayerSelectedSlotAfter = safePlayer?.CurrentToolIndex,
            SocialMenuOpenBefore = Game1.activeClickableMenu is not null,
            SocialMenuTypeBefore = Game1.activeClickableMenu?.GetType().Name ?? "none",
            SocialDialogueOpenBefore = Game1.dialogueUp,
            SocialCurrentDialogueSpeakerNameBefore = Game1.currentSpeaker?.Name ?? string.Empty,
            SocialCurrentDialogueCountBefore = beforeDialogueCount,
            SocialCurrentDialogueKeyBefore = beforeDialogueKey,
            SocialMenuOpenAfter = Game1.activeClickableMenu is not null,
            SocialMenuTypeAfter = Game1.activeClickableMenu?.GetType().Name ?? "none",
            SocialDialogueOpenAfter = Game1.dialogueUp,
            SocialCurrentDialogueSpeakerNameAfter = Game1.currentSpeaker?.Name ?? string.Empty,
            SocialCurrentDialogueCountAfter = beforeDialogueCount,
            SocialCurrentDialogueKeyAfter = beforeDialogueKey,
            SocialFriendshipPointsBefore = beforeFriendshipRowExists == true ? beforePoints : null,
            SocialFriendshipPointsAfter = beforeFriendshipRowExists == true ? beforePoints : null,
            SocialTalkedToTodayBefore = beforeFriendshipRowExists == true ? beforeTalkedToToday : null,
            SocialTalkedToTodayAfter = beforeFriendshipRowExists == true ? beforeTalkedToToday : null,
            SocialGiftsTodayBefore = beforeFriendshipRowExists == true ? beforeGiftsToday : null,
            SocialGiftsTodayAfter = beforeFriendshipRowExists == true ? beforeGiftsToday : null,
            SocialGiftsThisWeekBefore = beforeFriendshipRowExists == true ? beforeGiftsThisWeek : null,
            SocialGiftsThisWeekAfter = beforeFriendshipRowExists == true ? beforeGiftsThisWeek : null,
            SocialFriendshipRowExistsBefore = beforeFriendshipRowExists,
            SocialFriendshipRowExistsAfter = beforeFriendshipRowExists,
            SocialGiftItemIdBefore = beforeGiftItemId,
            SocialGiftItemIdAfter = beforeGiftItemId,
            SocialGiftStackBefore = beforeGiftStack,
            SocialGiftStackAfter = beforeGiftStack,
            SocialGiftQualityBefore = beforeGiftQuality,
            SocialGiftQualityAfter = beforeGiftQuality,
            SocialGiftSlotBefore = beforeGiftSlot,
            SocialGiftSlotAfter = beforeGiftSlot
        };
    }

    private readonly record struct SocialNpcObservation(
        bool Present, string Location, Point? Tile, bool? Visible, bool? Sleeping, bool? Ordinary);

    private readonly record struct SocialPlayerObservation(
        Point Tile, int Facing, int SelectedSlot);

    private readonly record struct SocialMenuObservation(
        bool Open, string Type, bool DialogueOpen, int? DialogueCount, string DialogueKey, string DialogueSpeakerName);

    private readonly record struct SocialFriendshipObservation(
        int Points, bool TalkedToToday, int GiftsToday, int GiftsThisWeek, bool RowExists);

    private readonly record struct SocialGiftObservation(
        int? Stack, string ItemId, int? Quality, int? Slot);

    private readonly record struct SocialObservation(
        SocialNpcObservation Npc,
        SocialPlayerObservation Player,
        SocialMenuObservation Menu,
        SocialFriendshipObservation Friendship,
        SocialGiftObservation Gift);

    private readonly record struct SocialVerdict(
        string Status, string VerificationStatus, string[] VerificationReasons,
        string FailureCategory, string TrainingImpactScope);

    private static TrainingExecutionResult BuildSocialInteractResult(
        TrainingExecutionRequest request, bool handled, string npcName,
        SocialObservation before, SocialObservation after, SocialVerdict verdict,
        string startedAt, string completedAt, int actualTicks)
    {
        var afterNpcPresent = after.Npc.Present;
        var result = new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = verdict.Status,
            FeedbackAvailable = true,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            ActualTicks = actualTicks,
            PrimitiveKind = "social_interact",
            PrimitiveVerificationStatus = verdict.VerificationStatus,
            PrimitiveVerificationReasons = verdict.VerificationReasons,
            RequestedEffect = SocialInteractRequestedEffect(request),
            ObservedEffect = SocialInteractObservedEffect(),
            BlockReasons = verdict.Status == "blocked" ? verdict.VerificationReasons : Array.Empty<string>(),
            FailureCategory = verdict.FailureCategory,
            TrainingImpactScope = verdict.TrainingImpactScope,
            SocialNpcName = npcName,
            SocialNpcPresentBefore = before.Npc.Present,
            SocialNpcPresentAfter = afterNpcPresent,
            SocialNpcLocationBefore = before.Npc.Location,
            SocialNpcLocationAfter = afterNpcPresent ? after.Npc.Location : string.Empty,
            SocialNpcTileXBefore = before.Npc.Tile?.X,
            SocialNpcTileYBefore = before.Npc.Tile?.Y,
            SocialNpcTileXAfter = afterNpcPresent ? after.Npc.Tile?.X : null,
            SocialNpcTileYAfter = afterNpcPresent ? after.Npc.Tile?.Y : null,
            SocialNpcVisibleBefore = before.Npc.Visible,
            SocialNpcVisibleAfter = afterNpcPresent ? after.Npc.Visible : null,
            SocialNpcSleepingBefore = before.Npc.Sleeping,
            SocialNpcSleepingAfter = afterNpcPresent ? after.Npc.Sleeping : null,
            SocialNpcOrdinaryBefore = before.Npc.Ordinary,
            SocialNpcOrdinaryAfter = afterNpcPresent ? after.Npc.Ordinary : null,
            SocialPlayerTileXBefore = before.Player.Tile.X,
            SocialPlayerTileYBefore = before.Player.Tile.Y,
            SocialPlayerTileXAfter = after.Player.Tile.X,
            SocialPlayerTileYAfter = after.Player.Tile.Y,
            SocialPlayerFacingBefore = before.Player.Facing,
            SocialPlayerFacingAfter = after.Player.Facing,
            SocialPlayerSelectedSlotBefore = before.Player.SelectedSlot,
            SocialPlayerSelectedSlotAfter = after.Player.SelectedSlot,
            SocialActionKind = request.SocialActionKind,
            SocialNativeHandled = handled,
            SocialGiftItemIdBefore = before.Gift.ItemId,
            SocialGiftItemIdAfter = after.Gift.ItemId,
            SocialGiftStackBefore = before.Gift.Stack,
            SocialGiftStackAfter = after.Gift.Stack,
            SocialGiftQualityBefore = before.Gift.Quality,
            SocialGiftQualityAfter = after.Gift.Quality,
            SocialGiftSlotBefore = before.Gift.Slot,
            SocialGiftSlotAfter = after.Gift.Slot,
            SocialFriendshipPointsBefore = before.Friendship.Points,
            SocialFriendshipPointsAfter = after.Friendship.Points,
            SocialTalkedToTodayBefore = before.Friendship.TalkedToToday,
            SocialTalkedToTodayAfter = after.Friendship.TalkedToToday,
            SocialGiftsTodayBefore = before.Friendship.GiftsToday,
            SocialGiftsTodayAfter = after.Friendship.GiftsToday,
            SocialGiftsThisWeekBefore = before.Friendship.GiftsThisWeek,
            SocialGiftsThisWeekAfter = after.Friendship.GiftsThisWeek,
            SocialMenuOpenBefore = before.Menu.Open,
            SocialMenuOpenAfter = after.Menu.Open,
            SocialMenuTypeBefore = before.Menu.Type,
            SocialMenuTypeAfter = after.Menu.Type,
            SocialDialogueOpenBefore = before.Menu.DialogueOpen,
            SocialDialogueOpenAfter = after.Menu.DialogueOpen,
            SocialCurrentDialogueCountBefore = before.Menu.DialogueCount,
            SocialCurrentDialogueCountAfter = afterNpcPresent ? after.Menu.DialogueCount : null,
            SocialCurrentDialogueKeyBefore = before.Menu.DialogueKey,
            SocialCurrentDialogueKeyAfter = after.Menu.DialogueKey,
            SocialCurrentDialogueSpeakerNameBefore = before.Menu.DialogueSpeakerName,
            SocialCurrentDialogueSpeakerNameAfter = after.Menu.DialogueSpeakerName,
            SocialFriendshipRowExistsBefore = before.Friendship.RowExists,
            SocialFriendshipRowExistsAfter = after.Friendship.RowExists
        };

        var changedFacts = new List<SimulatedFactChange>();
        if (after.Menu.Open != before.Menu.Open)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "menus.active_menu.is_open", Before = before.Menu.Open.ToString().ToLowerInvariant(), After = after.Menu.Open.ToString().ToLowerInvariant() });
        }
        if (!string.Equals(after.Menu.Type, before.Menu.Type, StringComparison.Ordinal))
        {
            changedFacts.Add(new SimulatedFactChange { Path = "menus.active_menu.type", Before = before.Menu.Type, After = after.Menu.Type });
        }
        if (after.Menu.DialogueOpen != before.Menu.DialogueOpen)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "menus.dialogue.is_open", Before = before.Menu.DialogueOpen.ToString().ToLowerInvariant(), After = after.Menu.DialogueOpen.ToString().ToLowerInvariant() });
        }
        if (!string.Equals(after.Menu.DialogueSpeakerName, before.Menu.DialogueSpeakerName, StringComparison.Ordinal))
        {
            changedFacts.Add(new SimulatedFactChange { Path = "menus.dialogue.speaker_name", Before = before.Menu.DialogueSpeakerName, After = after.Menu.DialogueSpeakerName });
        }
        if (after.Player.Facing != before.Player.Facing)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "player.facing_direction", Before = before.Player.Facing.ToString(), After = after.Player.Facing.ToString() });
        }
        if (after.Player.SelectedSlot != before.Player.SelectedSlot)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "player.current_tool_index", Before = before.Player.SelectedSlot.ToString(), After = after.Player.SelectedSlot.ToString() });
        }
        if (after.Friendship.Points != before.Friendship.Points)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "npcs.friendships." + npcName + ".points", Before = before.Friendship.Points.ToString(), After = after.Friendship.Points.ToString() });
        }
        if (after.Friendship.TalkedToToday != before.Friendship.TalkedToToday)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "npcs.friendships." + npcName + ".talked_to_today", Before = before.Friendship.TalkedToToday.ToString().ToLowerInvariant(), After = after.Friendship.TalkedToToday.ToString().ToLowerInvariant() });
        }
        if (after.Friendship.GiftsToday != before.Friendship.GiftsToday)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "npcs.friendships." + npcName + ".gifts_today", Before = before.Friendship.GiftsToday.ToString(), After = after.Friendship.GiftsToday.ToString() });
        }
        if (after.Friendship.GiftsThisWeek != before.Friendship.GiftsThisWeek)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "npcs.friendships." + npcName + ".gifts_this_week", Before = before.Friendship.GiftsThisWeek.ToString(), After = after.Friendship.GiftsThisWeek.ToString() });
        }
        if (after.Friendship.RowExists != before.Friendship.RowExists)
        {
            changedFacts.Add(new SimulatedFactChange { Path = "npcs.friendships." + npcName + ".row_exists", Before = before.Friendship.RowExists.ToString().ToLowerInvariant(), After = after.Friendship.RowExists.ToString().ToLowerInvariant() });
        }
        SocialGiftReceipt.AppendSlotChanges(changedFacts, result);
        if (changedFacts.Count > 0)
        {
            result.ChangedFacts = changedFacts.ToArray();
        }

        return result;
    }

    private static string SocialInteractRequestedEffect(TrainingExecutionRequest request)
    {
        var kind = string.IsNullOrWhiteSpace(request.SocialActionKind) ? "missing" : request.SocialActionKind;
        var npcName = string.IsNullOrWhiteSpace(request.SocialNpcName) ? "missing" : request.SocialNpcName;
        var effect = "social.kind=" + kind + ";npc=" + npcName;
        if (kind == "gift")
        {
            effect += ";slot=" + (request.SocialGiftSlotIndex?.ToString() ?? "missing") +
                ";item=" + (string.IsNullOrWhiteSpace(request.SocialGiftQualifiedItemId) ? "missing" : request.SocialGiftQualifiedItemId);
        }
        if (kind is "talk" or "gift")
        {
            effect += ";expected_friendship_delta=" + (string.IsNullOrWhiteSpace(request.SocialExpectedFriendshipDelta) ? "missing" : request.SocialExpectedFriendshipDelta);
        }
        return effect;
    }

    private static string SocialInteractObservedEffect()
    {
        var safePlayer = Context.IsWorldReady ? Game1.player : null;
        var safeLocation = Context.IsWorldReady ? Game1.currentLocation : null;

        return "location=" + (safeLocation?.NameOrUniqueName ?? "none") +
            ";player.tile=" + (safePlayer?.TilePoint.X.ToString() ?? "none") + "," + (safePlayer?.TilePoint.Y.ToString() ?? "none") +
            ";menus.active_menu.is_open=" + (Game1.activeClickableMenu is not null).ToString().ToLowerInvariant() +
            ";menus.active_menu.type=" + (Game1.activeClickableMenu?.GetType().Name ?? "none") +
            ";dialogue_up=" + Game1.dialogueUp.ToString().ToLowerInvariant();
    }
}
