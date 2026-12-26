using System.Collections.Concurrent;

namespace Hrms.Api.Security;

/// <summary>
/// Blocks password guessing. Only failures are counted, so a whole office behind one IP can still sign in.
/// Counters are per account and IP (an attacker elsewhere cannot lock a user out) plus a wider limit per IP.
/// </summary>
internal static class LoginAttemptGuard
{
    private const int MaxFailuresPerAccount = 5;
    private const int MaxFailuresPerIp = 50;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static readonly ConcurrentDictionary<string, (int Count, DateTime Start)> Failures = new();

    public static bool IsBlocked(HttpContext context, string? email) =>
        Count(AccountKey(context, email)) >= MaxFailuresPerAccount || Count(IpKey(context)) >= MaxFailuresPerIp;

    public static void RecordFailure(HttpContext context, string? email)
    {
        Increment(AccountKey(context, email));
        Increment(IpKey(context));

        if (Failures.Count > 8192)
        {
            var cutoff = DateTime.UtcNow - Window;
            foreach (var stale in Failures.Where(f => f.Value.Start < cutoff).Select(f => f.Key).ToList())
            {
                Failures.TryRemove(stale, out _);
            }
        }
    }

    public static void Reset(HttpContext context, string? email) =>
        Failures.TryRemove(AccountKey(context, email), out _);

    private static int Count(string key) =>
        Failures.TryGetValue(key, out var entry) && DateTime.UtcNow - entry.Start < Window ? entry.Count : 0;

    private static void Increment(string key)
    {
        var now = DateTime.UtcNow;
        Failures.AddOrUpdate(key, (1, now), (_, e) => now - e.Start < Window ? (e.Count + 1, e.Start) : (1, now));
    }

    private static string IpKey(HttpContext context) => $"ip:{context.Connection.RemoteIpAddress}";

    private static string AccountKey(HttpContext context, string? email) =>
        $"{IpKey(context)}|{email?.Trim().ToLowerInvariant()}";
}
