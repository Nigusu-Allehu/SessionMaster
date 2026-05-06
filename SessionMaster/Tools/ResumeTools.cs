using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using SessionMaster.Data;

namespace SessionMaster.Tools;

[McpServerToolType]
public class ResumeTools
{
    private readonly SessionStore _store;
    private readonly SessionFolderReader _folders;

    public ResumeTools(SessionStore store, SessionFolderReader folders)
    {
        _store = store;
        _folders = folders;
    }

    [McpServerTool(Name = "resume_session"), Description("Find a session by topic or ID and return the command to resume it. Does not auto-execute — returns the CLI command for the user to run.")]
    public string ResumeSession(
        [Description("Full or partial session UUID")] string? sessionId = null,
        [Description("Search term to find the session by topic")] string? topic = null)
    {
        if (sessionId == null && topic == null)
            return "Provide either a sessionId or a topic to search for.";

        if (sessionId != null)
        {
            var fullId = Helpers.ResolveSessionId(_store, _folders, sessionId);
            var info = _folders.ReadWorkspaceYaml(fullId);
            var summary = info?.Summary ?? "Unknown session";

            return $"**Session found:** {summary}\n\n" +
                   $"Run this command to resume:\n```\ncopilot --resume={fullId}\n```";
        }

        // Search by topic
        var results = _store.Search(topic!, "all", 5);
        if (results.Count == 0)
            return $"No sessions found matching topic '{topic}'.";

        // Group by session
        var grouped = results.GroupBy(r => r.SessionId).ToList();

        if (grouped.Count == 1)
        {
            var fullId = grouped[0].Key;
            var info = _folders.ReadWorkspaceYaml(fullId);
            var summary = info?.Summary ?? grouped[0].First().Summary ?? "Unknown";

            return $"**Session found:** {summary}\n\n" +
                   $"Run this command to resume:\n```\ncopilot --resume={fullId}\n```";
        }

        // Ambiguous — present candidates
        var sb = new StringBuilder();
        sb.AppendLine($"Found {grouped.Count} sessions matching '{topic}'. Pick one:\n");
        sb.AppendLine("| # | ID | Summary |");
        sb.AppendLine("|---|----------|---------|");
        int idx = 1;
        foreach (var g in grouped)
        {
            var info = _folders.ReadWorkspaceYaml(g.Key);
            var summary = info?.Summary ?? g.First().Summary ?? "Unknown";
            sb.AppendLine($"| {idx++} | {Helpers.ShortId(g.Key)} | {Helpers.Truncate(summary, 50)} |");
        }
        sb.AppendLine($"\nCall `resume_session` again with the specific session ID to get the resume command.");

        return sb.ToString();
    }
}
