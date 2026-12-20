using System.Reflection;

namespace DeskPanel.Agent;

/// <summary>Version stamped at build time from the repository's VERSION file.</summary>
public static class AgentInfo
{
    public static string Version { get; } = ReadVersion();

    public static string Os =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    private static string ReadVersion()
    {
        var informational = typeof(AgentInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        // The SDK appends "+<commit>" to the informational version; phones only need the release number.
        return informational?.Split('+')[0] ?? "0.0.0";
    }
}
