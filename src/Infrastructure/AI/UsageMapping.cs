using Microsoft.Extensions.AI;
using RAGNavigator.Contracts;

namespace RAGNavigator.Infrastructure.AI;

internal static class UsageMapping
{
    internal static Usage ToSingleCall(UsageDetails? details) =>
        new(ToCount(details?.InputTokenCount), ToCount(details?.OutputTokenCount), ModelCalls: 1,
            CachedInputTokens: details?.CachedInputTokenCount is { } cached ? ToCount(cached) : null);

    private static int ToCount(long? count) => (int)Math.Clamp(count.GetValueOrDefault(), 0, int.MaxValue);
}
