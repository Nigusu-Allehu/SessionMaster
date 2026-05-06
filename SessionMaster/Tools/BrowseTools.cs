using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using SessionMaster.Data;

namespace SessionMaster.Tools;

[McpServerToolType]
public class BrowseTools
{
    private readonly SessionStore _store;
    private readonly SessionFolderReader _folders;

    public BrowseTools(SessionStore store, SessionFolderReader folders)
    {
        _store = store;
        _folders = folders;
    }

    [McpServerTool(Name = "list_sessions"), Description("List Copilot CLI sessions with filtering and sorting. Returns a table of sessions with ID, summary, repo, branch, and status.")]
    public string ListSessions(
        [Description("Filter by repository name (substring match)")] string? repository = null,
        [Description("Filter by branch name (substring match)")] string? branch = null,
        [Description("Filter: 'active' (in-use), 'inactive', or null for all")] string? status = null,
        [Description("ISO-8601 date — only sessions updated after this")] string? since = null,
        [Description("Max results (default: 20)")] int take = 20,
        [Description("Sort by 'updated' (default) or 'created'")] string sortBy = "updated")
    {
        var sessions = _folders.ListAllSessions();

        // Apply filters
        if (repository != null)
            sessions = sessions.Where(s =>
                (s.Repository ?? "").Contains(repository, StringComparison.OrdinalIgnoreCase) ||
                (s.Summary ?? "").Contains(repository, StringComparison.OrdinalIgnoreCase)).ToList();

        if (branch != null)
            sessions = sessions.Where(s =>
                (s.Branch ?? "").Contains(branch, StringComparison.OrdinalIgnoreCase)).ToList();

        if (status == "active")
            sessions = sessions.Where(s => s.IsActive).ToList();
        else if (status == "inactive")
            sessions = sessions.Where(s => !s.IsActive).ToList();

        if (since != null && DateTime.TryParse(since, out var sinceDate))
            sessions = sessions.Where(s => s.UpdatedAt >= sinceDate).ToList();

        // Sort
        sessions = sortBy == "created"
            ? sessions.OrderByDescending(s => s.CreatedAt).ToList()
            : sessions.OrderByDescending(s => s.UpdatedAt).ToList();

        // Enrich with turn counts
        var enriched = sessions.Take(take).Select(s => s with
        {
            TurnCount = _folders.CountTurns(s.Id)
        }).ToList();

        if (enriched.Count == 0)
            return "No sessions found matching the filters.";

        return $"Found {sessions.Count} sessions (showing {enriched.Count}):\n\n{Helpers.FormatSessionTable(enriched)}";
    }

    [McpServerTool(Name = "search_sessions"), Description("Full-text search across session content. Searches messages, checkpoints, and files using FTS5.")]
    public string SearchSessions(
        [Description("Search terms (supports FTS5 OR/AND syntax)")] string query,
        [Description("Scope: 'messages', 'checkpoints', 'files', or 'all' (default)")] string scope = "all",
        [Description("Max results (default: 10)")] int take = 10)
    {
        var results = _store.Search(query, scope, take);

        if (results.Count == 0)
            return $"No sessions found matching '{query}'.";

        var sb = new StringBuilder();
        sb.AppendLine($"Found {results.Count} results for '{query}':\n");
        sb.AppendLine("| Session ID | Summary | Source | Snippet |");
        sb.AppendLine("|------------|---------|--------|---------|");

        // Group by session to deduplicate
        var grouped = results.GroupBy(r => r.SessionId).Take(take);
        foreach (var group in grouped)
        {
            var best = group.First();
            sb.AppendLine($"| {Helpers.ShortId(group.Key)} | {Helpers.Truncate(best.Summary, 35)} | {best.SourceType} | {Helpers.Truncate(best.Snippet, 60)} |");
        }

        return sb.ToString();
    }

    [McpServerTool(Name = "get_session_summary"), Description("Get a detailed summary of a single session including metadata, checkpoints, files changed, and linked refs.")]
    public string GetSessionSummary(
        [Description("Full or partial (8+ chars) session UUID")] string sessionId)
    {
        var fullId = Helpers.ResolveSessionId(_store, _folders, sessionId);
        var info = _folders.ReadWorkspaceYaml(fullId);
        if (info == null)
            return $"Could not read session {sessionId}.";

        info = info with { TurnCount = _folders.CountTurns(fullId) };

        var checkpoints = _store.GetCheckpoints(fullId);
        var files = _store.GetSessionFiles(fullId);
        var refs = _store.GetSessionRefs(fullId);
        var turns = _store.GetTurns(fullId, take: 200);

        var sb = new StringBuilder();
        sb.AppendLine($"# Session: {info.Summary ?? "Untitled"}");
        sb.AppendLine();
        sb.AppendLine("## Metadata");
        sb.AppendLine($"- **ID:** `{fullId}`");
        sb.AppendLine($"- **Repository:** {info.Repository ?? "N/A"}");
        sb.AppendLine($"- **Branch:** {info.Branch ?? "N/A"}");
        sb.AppendLine($"- **Working Dir:** {info.Cwd ?? "N/A"}");
        sb.AppendLine($"- **Created:** {info.CreatedAt:u}");
        sb.AppendLine($"- **Updated:** {info.UpdatedAt:u}");
        sb.AppendLine($"- **Status:** {(info.IsActive ? "🟢 Active" : "⚪ Inactive")}");
        sb.AppendLine($"- **Turns:** {info.TurnCount}");

        if (checkpoints.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Checkpoints");
            foreach (var cp in checkpoints)
            {
                sb.AppendLine($"### #{cp.Number}: {cp.Title}");
                if (cp.Overview != null)
                    sb.AppendLine(Helpers.Truncate(cp.Overview, 500));
            }
        }

        if (turns.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## First User Message");
            sb.AppendLine(Helpers.Truncate(turns[0].UserMessage, 300));

            if (turns.Count > 1)
            {
                sb.AppendLine();
                sb.AppendLine("## Last User Message");
                sb.AppendLine(Helpers.Truncate(turns[^1].UserMessage, 300));
            }
        }

        if (files.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"## Files Touched ({files.Count})");
            foreach (var f in files.Take(30))
                sb.AppendLine($"- `{f.FilePath}` ({f.ToolName})");
            if (files.Count > 30)
                sb.AppendLine($"- ...and {files.Count - 30} more");
        }

        if (refs.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Linked Refs");
            foreach (var r in refs)
                sb.AppendLine($"- {r.RefType}: {r.RefValue}");
        }

        // Artifact files on disk
        var artifacts = _folders.ListArtifactFiles(fullId);
        if (artifacts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Session Artifacts");
            foreach (var a in artifacts)
                sb.AppendLine($"- `{a}`");
        }

        return sb.ToString();
    }
}
