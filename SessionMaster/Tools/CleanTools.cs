using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using SessionMaster.Data;

namespace SessionMaster.Tools;

[McpServerToolType]
public class CleanTools
{
    private readonly SessionStore _store;
    private readonly SessionFolderReader _folders;

    public CleanTools(SessionStore store, SessionFolderReader folders)
    {
        _store = store;
        _folders = folders;
    }

    [McpServerTool(Name = "clean_sessions"), Description("Archive old or empty sessions. Moves them to ~/.copilot/session-archive/ (soft delete). Never touches active sessions.")]
    public string CleanSessions(
        [Description("ISO-8601 date or duration like '30d', '7d' — archive sessions older than this")] string? olderThan = null,
        [Description("Only archive sessions with zero turns (default: false)")] bool emptyOnly = false,
        [Description("Preview what would be archived (default: true)")] bool dryRun = true)
    {
        if (olderThan == null && !emptyOnly)
            return "Provide at least one filter: `olderThan` or `emptyOnly: true`.";

        DateTime? cutoff = null;
        if (olderThan != null)
        {
            // Try as duration first (e.g. "30d")
            var duration = Helpers.ParseDuration(olderThan);
            if (duration != null)
                cutoff = DateTime.UtcNow - duration.Value;
            else if (DateTime.TryParse(olderThan, out var parsed))
                cutoff = parsed.ToUniversalTime();
            else
                return $"Could not parse '{olderThan}' as a date or duration (use ISO-8601 or formats like '30d', '7d', '2w').";
        }

        var allSessions = _folders.ListAllSessions();
        var candidates = new List<SessionInfo>();

        foreach (var session in allSessions)
        {
            if (session.IsActive) continue; // never touch active sessions

            bool matches = true;
            if (cutoff != null && session.UpdatedAt != null && session.UpdatedAt.Value.ToUniversalTime() >= cutoff)
                matches = false;
            if (cutoff != null && session.UpdatedAt == null)
                matches = true; // no date = probably old

            if (emptyOnly)
            {
                var turns = _folders.CountTurns(session.Id);
                if (turns > 0) matches = false;
            }

            if (matches) candidates.Add(session);
        }

        if (candidates.Count == 0)
            return "No sessions match the cleanup criteria.";

        var sb = new StringBuilder();

        if (dryRun)
        {
            sb.AppendLine($"**Dry run** — would archive {candidates.Count} session(s):\n");
            sb.AppendLine("| ID | Summary | Updated | Turns |");
            sb.AppendLine("|----------|---------|---------|-------|");
            foreach (var s in candidates.Take(50))
            {
                var turns = _folders.CountTurns(s.Id);
                sb.AppendLine($"| {Helpers.ShortId(s.Id)} | {Helpers.Truncate(s.Summary, 35)} | {Helpers.FormatAge(s.UpdatedAt)} | {turns} |");
            }
            if (candidates.Count > 50)
                sb.AppendLine($"\n...and {candidates.Count - 50} more.");
            sb.AppendLine($"\nCall again with `dryRun: false` to archive these sessions.");
        }
        else
        {
            int archived = 0;
            var errors = new List<string>();

            foreach (var s in candidates)
            {
                try
                {
                    _folders.MoveToArchive(s.Id);
                    archived++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{Helpers.ShortId(s.Id)}: {ex.Message}");
                }
            }

            sb.AppendLine($"✅ Archived {archived} session(s) to `{_folders.ArchivePath}`");
            if (errors.Count > 0)
            {
                sb.AppendLine($"\n⚠️ {errors.Count} error(s):");
                foreach (var e in errors)
                    sb.AppendLine($"  - {e}");
            }
        }

        return sb.ToString();
    }

    [McpServerTool(Name = "archive_session"), Description("Archive a specific session by moving it to ~/.copilot/session-archive/. The session can be recovered later.")]
    public string ArchiveSession(
        [Description("Full or partial (8+ chars) session UUID to archive")] string sessionId)
    {
        var fullId = Helpers.ResolveSessionId(_store, _folders, sessionId);

        if (_folders.IsActive(fullId))
            return $"Session {Helpers.ShortId(fullId)} is currently active (in use). Cannot archive an active session.";

        var info = _folders.ReadWorkspaceYaml(fullId);
        var summary = info?.Summary ?? "Untitled";

        try
        {
            _folders.MoveToArchive(fullId);
            return $"✅ Archived session `{Helpers.ShortId(fullId)}` ({summary}) to `{_folders.ArchivePath}`";
        }
        catch (Exception ex)
        {
            return $"❌ Failed to archive session: {ex.Message}";
        }
    }
}
