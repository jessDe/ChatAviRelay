namespace ChatAvi;

// The desktop app and test host have different entry assemblies. Always load
// the avatar assets and reader scripts from the assembly that owns them.
internal static class RelayResources
{
    internal static Stream Open(string name) =>
        typeof(RelayResources).Assembly.GetManifestResourceStream("ChatAvi." + name)
        ?? throw new InvalidDataException($"Missing embedded relay resource '{name}'.");

    internal static string ReadText(string name)
    {
        using var reader = new StreamReader(Open(name));
        return reader.ReadToEnd();
    }
}
