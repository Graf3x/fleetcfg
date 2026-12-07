namespace Fleetcfg;

/// <summary>The manifest or the commit is unusable. Nothing has been written.</summary>
public class ManifestException(string message) : Exception(message);

/// <summary>One or more commit-level validation errors. The whole commit is rejected.</summary>
public sealed class CommitInvalidException(IReadOnlyList<string> errors)
    : ManifestException("invalid commit:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => "  - " + e)))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}
