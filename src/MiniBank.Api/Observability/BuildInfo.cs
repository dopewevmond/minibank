using System.Reflection;

namespace MiniBank.Api.Observability;

/// <summary>
/// Identifies the running build, served at <c>GET /version</c>. The .NET SDK appends the
/// <c>SourceRevisionId</c> MSBuild property to the informational version as <c>+&lt;commit&gt;</c>;
/// the Docker build sets it from the <c>GIT_SHA</c> build argument.
/// </summary>
public sealed record BuildInfo(string Version, string Commit)
{
    public const string UnknownCommit = "unknown";

    public static BuildInfo FromAssembly(Assembly assembly) =>
        Parse(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static BuildInfo Parse(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return new BuildInfo("unknown", UnknownCommit);
        }

        var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        if (plus < 0 || plus == informationalVersion.Length - 1)
        {
            return new BuildInfo(informationalVersion.TrimEnd('+'), UnknownCommit);
        }

        return new BuildInfo(informationalVersion[..plus], informationalVersion[(plus + 1)..]);
    }
}
