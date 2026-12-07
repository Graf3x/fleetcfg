using System.Text.Json.Serialization;

namespace Fleetcfg.Wire;

internal sealed record SyncResult(string Target, string Outcome, string? Message = null);
internal sealed record SyncRequest(string Host, string Os, string Version, string? Commit,
    SyncResult[] Results, string[] Pending, string[] Names, string? DesiredCommit = null, string? DesiredVersion = null);
internal sealed record SyncReply(Dictionary<string, string> Secrets);

internal static class SyncFields
{
    public static bool IsName(string? text) => text is { Length: > 0 and <= 128 } &&
        (char.IsAsciiLetter(text[0]) || text[0] == '_') && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    internal const string MissingSecretPrefix = "secret delivery failed: ";

    public static bool IsOutcome(string? value) =>
        value is "unchanged" or "created" or "updated" or "removed" or "skipped" or "refused" or "failed";
    public static bool IsPending(string? value) =>
        value is "t3: restart pending" or "stale" or "hub unavailable" or "secret delivery failed";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(SyncRequest))]
[JsonSerializable(typeof(SyncReply))]
internal partial class SyncJson : JsonSerializerContext;
