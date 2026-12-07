namespace Fleetcfg.Tests;

/// <summary>Maps binary path to "--version" output. Unknown paths return null (could not run).</summary>
public sealed class FakeProbe : IToolProbe
{
    public Dictionary<string, string> Outputs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Calls { get; } = [];

    public string? VersionOutput(string path)
    {
        Calls.Add(path);
        return Outputs.TryGetValue(path, out string? o) ? o : null;
    }
}
