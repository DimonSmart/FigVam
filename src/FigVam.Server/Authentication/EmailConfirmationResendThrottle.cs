using System.Collections.Concurrent;

namespace FigVam.Server.Authentication;

/// <summary>Limits unauthenticated confirmation resends for each existing account.</summary>
public sealed class EmailConfirmationResendThrottle
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, DateTimeOffset> nextAllowed = new(StringComparer.Ordinal);

    public bool TryAcquire(string userId)
    {
        var now = DateTimeOffset.UtcNow;
        while (true)
        {
            if (nextAllowed.TryGetValue(userId, out var previous))
            {
                if (previous > now) return false;
                if (nextAllowed.TryUpdate(userId, now.Add(Cooldown), previous)) return true;
            }
            else if (nextAllowed.TryAdd(userId, now.Add(Cooldown)))
                return true;
        }
    }
}
