using StardewValley;

namespace StardewAI.SharedNative;

// A ref struct keeps temporary Game1.random replacement inside one synchronous update.
// The projection chooses its own source only after this scope has captured the original.
internal readonly ref struct NativePreviewRandomScope
{
    private readonly Random liveRandom;

    public NativePreviewRandomScope() => liveRandom = Game1.random;

    public void Dispose() => Game1.random = liveRandom;
}
