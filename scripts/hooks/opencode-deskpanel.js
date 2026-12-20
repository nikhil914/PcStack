// OpenCode plugin: asks the DeskPanel phone before OpenCode runs a tool that needs permission.
// Copy to .opencode/plugin/ (project) or ~/.config/opencode/plugin/ (all projects).
// When the agent is not running or no phone answers, OpenCode keeps its own prompt.
export const DeskPanel = async () => ({
  "permission.ask": async (input, output) => {
    const preview = [input.title, input.pattern].flat().filter(Boolean).join(" ") || input.type || "OpenCode tool";
    try {
      const response = await fetch("http://127.0.0.1:8765/api/v1/hooks/opencode", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ source: "opencode", commandPreview: preview.slice(0, 2000), toolName: input.type }),
        signal: AbortSignal.timeout(35000),
      });
      const result = await response.json();
      if (result.permission === "allow" || result.permission === "deny") {
        output.status = result.permission;
      }
    } catch {
      // Agent not running: leave the decision to OpenCode.
    }
  },
});
