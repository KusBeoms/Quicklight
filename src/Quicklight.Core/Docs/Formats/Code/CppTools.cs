using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>C++ (.cpp .cc .cxx .hpp …): <see cref="CTools"/> with the language and the standard (C++20) changed.</summary>
public class CppTools(IConsent? consent = null, Func<PermissionLevel>? level = null, Func<string, string?>? find = null) : CTools(consent, level, find)
{
    static readonly DocFormat[] Cpp = [DocFormat.Cpp];

    protected override string Prefix => "cpp";

    public override IReadOnlyList<DocFormat> Formats => Cpp;

    protected override string Language => "c++";

    protected override string[] Flags(Compiler c) => [.. base.Flags(c).Select(f => f.EndsWith("c17", StringComparison.Ordinal) ? f.Replace("c17", "c++20") : f)];
}
