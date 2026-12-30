using StardewAI.Contracts.Training;
using StardewAI.RuntimePrimitives;
using StardewModdingAPI;
using StardewValley;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private sealed partial class NativeCollectionObservation
    {
        private const int MaximumCollections = 256;
        private const int MaximumDebrisRows = 512;
        private const int MaximumChunkIds = 4096;
        private static readonly string SessionId = Guid.NewGuid().ToString("N");
        private static readonly WeakNativeReferenceIds ReferenceIds = new();
        [ThreadStatic] private static NativeCollectionObservation? current;
        private readonly TrainingExecutionRequest request;
        private readonly ActionOriginOutputCapture capture;
        private readonly Farmer farmer;
        private readonly int threadId = Environment.CurrentManagedThreadId;
        private readonly long beforeTick = Game1.ticks;
        private readonly int connectorDay;
        private readonly HashSet<string> diagnostics = new(StringComparer.Ordinal);
        private readonly BoundedNativeObservationBuffer<ActionOriginCollectionObservation> collections = new(MaximumCollections);
        private readonly ActionOriginObservedDebris[] beforeDebris;
        private CollectionContext? collection;
        private int collectionCount;
        private int admissionCount;
        private int remainingChunkIds = MaximumChunkIds;
        private int remainingPayloadCharacters = 1024 * 1024;
        private bool active = true;

        internal NativeCollectionObservation(TrainingExecutionRequest request, ActionOriginOutputCapture capture)
        {
            this.request = request; this.capture = capture; farmer = Game1.player;
            if (request.ActionOriginConnectorPickups)
            {
                connectorDay = Game1.Date.TotalDays;
                if (capture.Location.NameOrUniqueName != request.LocationId || !ReferenceEquals(farmer.currentLocation, capture.Location))
                    Reject("connector_source_changed");
            }
            beforeDebris = ReadDebris(capture.Location);
        }

        internal static void Begin(NativeCollectionObservation value)
        {
            if (current is not null) throw new InvalidOperationException("Native output observation already owns this thread.");
            current = value;
        }

        internal static bool CanCapture(GameLocation location, Farmer actor)
        {
            if (location.debris.Count > MaximumDebrisRows || actor.Items.Count > MaximumDebrisRows) return false;
            var chunks = MaximumChunkIds;
            foreach (var debris in location.debris)
            {
                if (debris.Chunks.Count > chunks) return false;
                chunks -= debris.Chunks.Count;
            }
            return true;
        }

        internal void Stop()
        {
            StopToolInputs();
            active = false;
            if (ReferenceEquals(current, this)) current = null;
            collection = null;
        }

        private void Reject(string reason)
        {
            if (diagnostics.Count < 16) diagnostics.Add(reason);
        }

        internal bool AtConnectorDestination() =>
            request.ActionOriginConnectorPickups && Context.IsWorldReady && Game1.Date.TotalDays == connectorDay &&
            ReferenceEquals(Game1.player, farmer) && ReferenceEquals(farmer.currentLocation, Game1.currentLocation) &&
            !ReferenceEquals(Game1.currentLocation, capture.Location) && capture.Location.NameOrUniqueName == request.LocationId &&
            Game1.currentLocation.NameOrUniqueName == request.ExpectedTargetLocation;

        internal ActionOriginObservationReceipt Finish(ActionOriginOutputCapture original)
        {
            if (!ReferenceEquals(original, capture) || !ReferenceEquals(current, this) ||
                Environment.CurrentManagedThreadId != threadId || collection is not null)
                Reject("observation_context_incomplete");
            var arrived = AtConnectorDestination();
            var inventoryPayloadAfter = request.ActionOriginInventoryPayload ? CaptureInventoryPayload(arrived) : null;
            var tillingMetadataAfter = request.ActionOriginTillingResources ? CaptureTillingToolMetadata() : null;
            var wateringMetadataAfter = request.ActionOriginWateringResources ? CaptureWateringToolMetadata() : null;
            var wateringCalls = request.ActionOriginWateringResources ? wateringMetadataCalls.Snapshot() : null;
            Stop();
            if (wateringCalls is not null && wateringCalls.Any(row => row.Completed != true))
                Reject("watering_metadata_native_return_missing");
            if (collections.Snapshot().Any(row => row.NativeReturn is null || row.InventoryAdmissions.Any(admission => admission.NativeReturn is null)))
                Reject("observation_native_return_missing");
            var sameLocation = Context.IsWorldReady && ReferenceEquals(Game1.currentLocation, capture.Location) &&
                ReferenceEquals(Game1.player, farmer);
            // Only the original location object can witness what remained after the warp.
            if (!sameLocation && !arrived) Reject("observation_location_or_actor_changed");
            var afterDebris = sameLocation || arrived ? ReadDebris(capture.Location) : Array.Empty<ActionOriginObservedDebris>();
            var boundedInventory = (sameLocation || arrived) && farmer.Items.Count <= MaximumDebrisRows;
            if (!boundedInventory) Reject("observation_inventory_limit_or_context_changed");
            return new ActionOriginObservationReceipt
            {
                ScopeId = request.ActionOriginObservationScopeId!, CaptureSessionId = SessionId,
                RunId = request.RunId, QueueId = request.QueueId, QueueItemId = request.QueueItemId,
                RequestNonce = request.RequestNonce, BeforeStateHash = request.BeforeStateHash,
                LocationId = capture.Location.NameOrUniqueName, BeforeGameTick = beforeTick, AfterGameTick = Game1.ticks,
                Status = diagnostics.Count == 0 ? "observed" : "unavailable", Diagnostics = diagnostics.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                BeforeDebris = beforeDebris, AfterDebris = afterDebris,
                ConnectorOriginRemainingGroups = arrived ? afterDebris.Length : null,
                InventoryBefore = InventoryRows(capture.InventoryBefore),
                InventoryAfter = boundedInventory ? InventoryRows(CaptureInventoryItemCounts()) : Array.Empty<ActionOriginInventoryCount>(),
                Collections = collections.Snapshot().OrderBy(row => row.Ordinal).ToArray(),
                InventoryPayloadBefore = inventoryPayloadBefore, InventoryPayloadAfter = inventoryPayloadAfter,
                TillingToolMetadataBefore = tillingMetadataBefore, TillingToolMetadataAfter = tillingMetadataAfter,
                WateringToolMetadataBefore = wateringMetadataBefore, WateringToolMetadataAfter = wateringMetadataAfter,
                WateringToolMetadataCalls = wateringCalls,
                ClearanceToolCalls = request.ActionOriginToolInputs ? toolCalls.Snapshot() : null
            };
        }

        private static ActionOriginInventoryCount[] InventoryRows(IReadOnlyDictionary<ActionOriginItemKey, int> rows) => rows
            .OrderBy(pair => pair.Key.QualifiedItemId, StringComparer.Ordinal).ThenBy(pair => pair.Key.Quality)
            .Select(pair => new ActionOriginInventoryCount
            { QualifiedItemId = pair.Key.QualifiedItemId, Quality = pair.Key.Quality, Quantity = pair.Value }).ToArray();

        private ActionOriginObservedDebris[] ReadDebris(GameLocation location)
        {
            var rows = new List<ActionOriginObservedDebris>();
            foreach (var debris in location.debris)
            {
                if (rows.Count == MaximumDebrisRows) { Reject("observation_debris_limit_exceeded"); break; }
                rows.Add(ReadDebris(debris));
            }
            return rows.ToArray();
        }

        private ActionOriginObservedDebris ReadDebris(Debris debris)
        {
            if (debris.GetType() != typeof(Debris)) Reject("observation_custom_debris_runtime_type");
            var raw = CaptureDebrisRawState(debris);
            if (raw is null && debris.Chunks.Count > remainingChunkIds) Reject("observation_chunk_limit_exceeded");
            var chunks = raw is null ? debris.Chunks.Take(remainingChunkIds).Select(chunk => ReferenceIds.For(chunk)).ToArray()
                : raw.Chunks.Select(chunk => ReferenceIds.For(chunk.Reference)).ToArray();
            remainingChunkIds -= chunks.Length;
            var held = raw?.Identity.HeldItem;
            return new ActionOriginObservedDebris
            {
                DebrisId = ReferenceIds.For(debris), RuntimeType = debris.GetType().FullName ?? debris.GetType().Name,
                DebrisType = raw is null ? debris.debrisType.Value.ToString() : ((Debris.DebrisType)raw.Identity.DebrisType).ToString(),
                ChunkType = raw?.Identity.ChunkType ?? debris.chunkType.Value,
                RawItemId = raw is null ? debris.itemId.Value ?? string.Empty : raw.Identity.ItemId ?? string.Empty,
                ItemQuality = raw?.Identity.ItemQuality ?? debris.itemQuality,
                HeldItemStack = raw is null ? debris.item?.Stack : held?.Stack,
                HeldItem = raw is null ? (debris.item is null ? null : ReadItem(debris.item)) : (held is null ? null : ReadItem(held)),
                ChunkIds = chunks, RawState = raw is null ? null : ReadDebrisRawPayload(raw)
            };
        }

        private ActionOriginObservedItem ReadItem(Item item)
        {
            if (item.GetType() != typeof(StardewValley.Object))
            {
                Reject("observation_item_runtime_type_not_supported");
                return new ActionOriginObservedItem { RuntimeType = item.GetType().FullName ?? item.GetType().Name };
            }
            var result = new ActionOriginObservedItem
            {
                RuntimeType = item.GetType().FullName!, QualifiedItemId = item.QualifiedItemId, Quality = item.Quality
            };
            var objectItem = (StardewValley.Object)item;
            if (objectItem.heldObject.Value is not null || objectItem.lastInputItem.Value is not null)
            { Reject("observation_nested_item_graph_not_supported"); return result; }
            if (remainingPayloadCharacters == 0) { Reject("observation_item_payload_limit_exceeded"); return result; }
            using var writer = new CappedNativeObservationWriter(Math.Min(65536, remainingPayloadCharacters));
            try
            {
                // Observe the live payload: getOne() constructs Object and consumes native RNG.
                var payload = NativeLiveItemPayloadCapture.CaptureWithWriter(item, writer, Math.Min(65536, remainingPayloadCharacters));
                result.SerializedStateXml = payload.Xml;
                remainingPayloadCharacters -= result.SerializedStateXml.Length;
                result.SerializedStateSha256 = payload.Sha256;
            }
            catch (Exception error)
            {
                remainingPayloadCharacters = 0;
                Reject(writer.LimitExceeded ? "observation_item_payload_limit_exceeded" : "observation_item_payload_failed:" + error.GetType().Name);
            }
            return result;
        }

        private static int InventoryCount(Farmer actor, ActionOriginObservedItem item) => actor.Items.Where(value => value is not null &&
            value.QualifiedItemId == item.QualifiedItemId && value.Quality == item.Quality).Sum(value => value!.Stack);
    }
}
