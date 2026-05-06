using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using SessionMaster.Data;

namespace SessionMaster.Tools;

[McpServerToolType]
public class ContextTools
{
    private readonly SessionStore _store;
    private readonly SessionFolderReader _folders;

    public ContextTools(SessionStore store, SessionFolderReader folders)
    {
        _store = store;
        _folders = folders;
    }

    [McpServerTool(Name = "get_session_context"), Description("Retrieve a past session's knowledge as context for the current conversation. Returns a formatted block the LLM can use to understand what happened in that session.")]
    public string GetSessionContext(
        [Description("Full or partial (8+ chars) session UUID")] string sessionId,
        [Description("Detail level: 'brief' (summary only), 'standard' (+ checkpoints), 'full' (+ key turns). Default: 'standard'")] string detail = "standard")
    {
        var fullId = Helpers.ResolveSessionId(_store, _folders, sessionId);
        var info = _folders.ReadWorkspaceYaml(fullId);
        if (info == null)
            return $"Could not read session {sessionId}.";

        var sb = new StringBuilder();
        sb.AppendLine("<session_context>");
        sb.AppendLine($"## Prior Session: {info.Summary ?? "Untitled"}");
        sb.AppendLine($"- Repository: {info.Repository ?? "N/A"} | Branch: {info.Branch ?? "N/A"}");
        sb.AppendLine($"- Working directory: {info.Cwd ?? "N/A"}");
        sb.AppendLine($"- Date: {info.CreatedAt:yyyy-MM-dd} to {info.UpdatedAt:yyyy-MM-dd}");

        var checkpoints = _store.GetCheckpoints(fullId);

        if (detail == "brief")
        {
            // Just the latest checkpoint overview or summary
            if (checkpoints.Count > 0)
            {
                var latest = checkpoints[^1];
                sb.AppendLine();
                sb.AppendLine($"### Latest State: {latest.Title}");
                if (latest.Overview != null) sb.AppendLine(latest.Overview);
            }
        }
        else
        {
            // Standard and full: all checkpoints
            if (checkpoints.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### What Was Accomplished");
                foreach (var cp in checkpoints)
                {
                    sb.AppendLine($"\n**Checkpoint #{cp.Number}: {cp.Title}**");
                    if (cp.Overview != null) sb.AppendLine(cp.Overview);
                    if (cp.WorkDone != null)
                    {
                        sb.AppendLine("\nWork done:");
                        sb.AppendLine(cp.WorkDone);
                    }
                    if (cp.NextSteps != null)
                    {
                        sb.AppendLine("\nNext steps:");
                        sb.AppendLine(cp.NextSteps);
                    }
                }
            }

            // Files changed
            var files = _store.GetSessionFiles(fullId);
            if (files.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### Files Changed");
                foreach (var f in files.Take(50))
                    sb.AppendLine($"- `{f.FilePath}` ({f.ToolName})");
            }

            // Linked refs
            var refs = _store.GetSessionRefs(fullId);
            if (refs.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### Linked References");
                foreach (var r in refs)
                    sb.AppendLine($"- {r.RefType}: {r.RefValue}");
            }

            // Full: include key conversation turns
            if (detail == "full")
            {
                var turns = _store.GetTurns(fullId, take: 200);
                if (turns.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("### Key Conversation Turns");

                    // Include first, last, and any turns with substantial content
                    var keyTurns = SelectKeyTurns(turns);
                    foreach (var t in keyTurns)
                    {
                        sb.AppendLine($"\n**Turn {t.TurnIndex} (User):**");
                        sb.AppendLine(Helpers.Truncate(t.UserMessage, 500));
                        if (t.AssistantResponse != null)
                        {
                            sb.AppendLine($"\n**Turn {t.TurnIndex} (Assistant):**");
                            sb.AppendLine(Helpers.Truncate(t.AssistantResponse, 500));
                        }
                    }
                }
            }

            // Unfinished work from latest checkpoint
            if (checkpoints.Count > 0 && checkpoints[^1].NextSteps != null)
            {
                sb.AppendLine();
                sb.AppendLine("### Unfinished Work / Next Steps");
                sb.AppendLine(checkpoints[^1].NextSteps);
            }
        }

        sb.AppendLine("</session_context>");
        return sb.ToString();
    }

    private static List<TurnInfo> SelectKeyTurns(List<TurnInfo> turns)
    {
        if (turns.Count <= 6) return turns;

        var key = new List<TurnInfo> { turns[0] };

        // Pick a few evenly-spaced middle turns
        var step = turns.Count / 4;
        for (int i = step; i < turns.Count - 1; i += step)
            key.Add(turns[i]);

        key.Add(turns[^1]);
        return key.DistinctBy(t => t.TurnIndex).OrderBy(t => t.TurnIndex).ToList();
    }
}
