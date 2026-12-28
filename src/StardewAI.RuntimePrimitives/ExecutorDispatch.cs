using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace StardewAI.RuntimePrimitives
{
    public static class ExecutorDispatch
    {
        public static bool TryTake<T>(ConcurrentQueue<T> queue, bool idlePauseApplied,
            bool holdingStoryEvent, [MaybeNullWhen(false)] out T request)
            where T : class
        {
            // A request can arrive after UpdateTicking paused an empty queue. Leave it
            // queued so the next UpdateTicking releases that pause before dispatch.
            // Story events deliberately hold their exact command until dispatch.
            if (idlePauseApplied && !holdingStoryEvent)
            {
                request = null;
                return false;
            }

            return queue.TryDequeue(out request);
        }
    }
}
