namespace Quicklight.Core.Ai;

/// <summary>What a tool can do: only read, change something that can be put back, or change something that cannot.</summary>
public enum ToolRisk { Read, Write, Irreversible }

/// <summary>The Qutra permission setting: what runs without asking. Manual asks for everything; Read runs reading tools;
/// Auto also runs Write tools; Autonomous runs everything. A request touching a sensitive file always asks.</summary>
public enum PermissionLevel { Manual, Read, Auto, Autonomous }

/// <summary>One action for the confirmation card.</summary>
public sealed record ConsentRequest(string Summary, ToolRisk Risk, bool Sensitive = false);

public static class Permission
{
    /// <summary>"manual" "read" "auto" "autonomous"; anything else is Read (the default).</summary>
    public static PermissionLevel Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "manual" => PermissionLevel.Manual,
        "auto" => PermissionLevel.Auto,
        "autonomous" => PermissionLevel.Autonomous,
        _ => PermissionLevel.Read,
    };

    public static string Name(PermissionLevel level) => level switch
    {
        PermissionLevel.Manual => "manual",
        PermissionLevel.Auto => "auto",
        PermissionLevel.Autonomous => "autonomous",
        _ => "read",
    };

    public static bool NeedsConsent(PermissionLevel level, ToolRisk risk, bool sensitive) => sensitive || level switch
    {
        PermissionLevel.Manual => true,
        PermissionLevel.Read => risk != ToolRisk.Read,
        PermissionLevel.Auto => risk == ToolRisk.Irreversible,
        _ => false,
    };
}

/// <summary>
/// Wraps the UI's <see cref="IConsent"/> and, by the permission level, allows at once or asks. When Autonomous allows an
/// irreversible action without asking, <paramref name="autoApproved"/> gets its summary so the user can see it happened.
/// </summary>
public sealed class PermissionGate(IConsent ui, Func<PermissionLevel> level, Action<string>? autoApproved = null) : IConsent
{
    public async Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct)
    {
        if (Permission.NeedsConsent(level(), request.Risk, request.Sensitive)) return await ui.ConfirmAsync(request, ct);
        if (request.Risk == ToolRisk.Irreversible) autoApproved?.Invoke(request.Summary);
        return true;
    }
}
