using System.Text.Json.Nodes;

namespace Quicklight.Core.Ai;

/// <param name="Schema">JSON Schema of the parameters (an object schema).</param>
/// <param name="Risk">What the permission level (<see cref="PermissionGate"/>) weighs before the tool runs.</param>
/// <param name="AsksItself">The tool asks the gate inside (after validating, or per action), so the session does not ask first.</param>
public sealed record AgentTool(string Name, string Description, JsonObject Schema, ToolRisk Risk, bool AsksItself = false)
{
    public bool ReadOnly => Risk == ToolRisk.Read;
}

/// <summary>A set of tools the model may call (computer control, the MCP search tools).</summary>
public interface IAgentTools
{
    IReadOnlyList<AgentTool> Tools { get; }

    /// <summary>Lower comes first in the list the model sees, and the model is told to use the first that can do the job.</summary>
    int Priority => 50;

    /// <summary>The result as text for the model. Failures are returned as text too, so the model can react to them.</summary>
    Task<string> CallAsync(string name, JsonObject args, CancellationToken ct);

    /// <summary>One short Korean line for the consent dialog, e.g. "메모장에서 '저장' 버튼 클릭".</summary>
    string Describe(string name, JsonObject args);

    /// <summary>A sensitive file the call touches that its arguments do not name as a path (a command line), else null.
    /// The session already checks every path in the arguments (<see cref="SensitiveFiles.InArgs"/>).</summary>
    string? SensitiveTarget(string name, JsonObject args) => null;
}

/// <summary>Asks the user before a tool runs (the UI's card), or decides by the permission level (<see cref="PermissionGate"/>).</summary>
public interface IConsent
{
    Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct);
}
