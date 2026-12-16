using System.Reflection;
using System.Text.RegularExpressions;

namespace ChatAvi;

// Only the workflow stamps a repository and a run.attempt pair. Never consult
// local settings, a git remote or process environment to enable updates.
internal sealed record RelayRelease(string Repository, Version Build)
{
    internal const string AssetName = "ChatAvi-Relay-win-x64.zip";
    internal const string ExecutableName = "ChatAvi Relay.exe";
    internal string ProductVersion => $"1.0.0-relay.{Build}";
    internal Uri Latest => new($"https://api.github.com/repos/{Repository}/releases/latest");
    internal Uri Download => new($"https://github.com/{Repository}/releases/download/relay-{Build}/{AssetName}");

    // The release stamp belongs to the WinUI executable. The shared library
    // has identical metadata in developer builds and distribution packages.
    internal static RelayRelease? FromAssembly(Assembly application)
    {
        var attributes = application.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();
        string? Value(string key) => attributes.FirstOrDefault(a => a.Key == key)?.Value;
        return Parse(Value("RelayRepository"), Value("RelayBuild"));
    }

    internal static RelayRelease? Parse(string? repository, string? build)
    {
        if (repository == null || !Regex.IsMatch(repository, @"\A[A-Za-z0-9-]+/[A-Za-z0-9_.-]+\z") ||
            repository.EndsWith("/.") || repository.EndsWith("/..")) return null;
        if (!Version.TryParse(build, out var version) || version.Build != -1 ||
            version.Major < 1 || version.Minor < 1 || version.ToString() != build) return null;
        return new(repository, version);
    }
}
