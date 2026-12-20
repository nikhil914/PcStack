using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskPanel.Agent.Hooks;

/// <summary>
/// Reads each tool's own hook payload and writes the answer in that tool's format.
/// Claude Code: PreToolUse JSON (tool_name, tool_input), answered with hookSpecificOutput.permissionDecision.
/// Cursor: beforeShellExecution / beforeMCPExecution JSON (command or tool_name), answered with permission.
/// OpenCode and older callers: {source, commandPreview, toolName}, answered with the generic HookResponse.
/// An empty object (or empty body for Claude Code) means "no opinion", so the tool keeps its own prompt.
/// </summary>
public static class HookAdapters
{
    public static readonly string[] Sources = ["claude-code", "cursor", "opencode"];

    public static string Preview(JsonObject body)
    {
        if (Text(body, "commandPreview") is { Length: > 0 } preview)
        {
            return preview;
        }

        if (Text(body, "command") is { Length: > 0 } command)
        {
            return command;
        }

        var tool = Text(body, "tool_name") ?? Text(body, "toolName") ?? "";
        var input = body["tool_input"] ?? body["toolInput"] ?? body["input"];
        if (input is JsonObject inputObject && Text(inputObject, "command") is { Length: > 0 } inner)
        {
            return tool is "Bash" or "" ? inner : $"{tool}: {inner}";
        }

        var args = input?.ToJsonString() ?? "";
        return string.IsNullOrEmpty(tool) ? args : string.IsNullOrEmpty(args) ? tool : $"{tool} {args}";
    }

    /// <summary>Response body for the tool, or null for an empty 200 (Claude Code's "no decision").</summary>
    public static object? Format(string source, HookResponse result) => source switch
    {
        "claude-code" when result.FailOpen => null,
        "claude-code" => new
        {
            hookSpecificOutput = new
            {
                hookEventName = "PreToolUse",
                permissionDecision = result.Permission,
                permissionDecisionReason = result.Permission == "deny" ? "Denied on DeskPanel" : "Approved on DeskPanel"
            }
        },
        "cursor" when result.FailOpen => new { },
        "cursor" => new
        {
            permission = result.Permission,
            user_message = result.Permission == "deny" ? "Denied on DeskPanel" : "Approved on DeskPanel",
            agent_message = result.Permission == "deny" ? "The user denied this command on their DeskPanel." : null
        },
        _ => result
    };

    private static string? Text(JsonObject body, string name) =>
        body[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
