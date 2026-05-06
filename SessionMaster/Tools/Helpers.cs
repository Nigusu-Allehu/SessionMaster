using System.Text;

namespace SessionMaster.Tools;

internal static class Helpers
{
    public static string ResolveSessionId(Data.SessionStore store, Data.SessionFolderReader folders, string partialId)
    {
        // Try exact match first
        if (folders.SessionExists(partialId))
            return partialId;

        // Try prefix match via the store
        var resolved = store.ResolveSessionId(partialId);
        if (resolved != null)
            return resolved;

        // Check for ambiguity
        var matches = store.FindSessionsByPrefix(partialId);
        if (matches.Count > 1)
            throw new ArgumentException(
                $"Ambiguous session ID '{partialId}' matches {matches.Count} sessions: {string.Join(", ", matches.Select(m => m[..8]))}. Provide more characters.");

        throw new ArgumentException($"No session found matching '{partialId}'.");
    }

    public static string ShortId(string fullId) =>
        fullId.Length >= 8 ? fullId[..8] : fullId;

    public static string FormatAge(DateTime? date)
    {
        if (date == null) return "unknown";
        var age = DateTime.UtcNow - date.Value.ToUniversalTime();
        return age.TotalDays switch
        {
            < 1 => $"{(int)age.TotalHours}h ago",
            < 7 => $"{(int)age.TotalDays}d ago",
            < 30 => $"{(int)(age.TotalDays / 7)}w ago",
            _ => $"{(int)(age.TotalDays / 30)}mo ago"
        };
    }

    public static string Truncate(string? text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= maxLen ? text : text[..(maxLen - 3)] + "...";
    }

    public static TimeSpan? ParseDuration(string duration)
    {
        if (string.IsNullOrWhiteSpace(duration)) return null;
        duration = duration.Trim().ToLowerInvariant();

        if (duration.EndsWith('d') && int.TryParse(duration[..^1], out var days))
            return TimeSpan.FromDays(days);
        if (duration.EndsWith('h') && int.TryParse(duration[..^1], out var hours))
            return TimeSpan.FromHours(hours);
        if (duration.EndsWith('w') && int.TryParse(duration[..^1], out var weeks))
            return TimeSpan.FromDays(weeks * 7);

        return null;
    }

    public static string FormatSessionTable(IEnumerable<Data.SessionInfo> sessions)
    {
        var sb = new StringBuilder();
        sb.AppendLine("| ID | Summary | Repository | Branch | Updated | Status | Turns |");
        sb.AppendLine("|----------|---------|------------|--------|---------|--------|-------|");
        foreach (var s in sessions)
        {
            sb.AppendLine($"| {ShortId(s.Id)} | {Truncate(s.Summary, 40)} | {Truncate(s.Repository, 20)} | {Truncate(s.Branch, 20)} | {FormatAge(s.UpdatedAt)} | {(s.IsActive ? "🟢" : "⚪")} | {s.TurnCount} |");
        }
        return sb.ToString();
    }
}
