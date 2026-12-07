using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Fleetcfg.Wire;

namespace Fleetcfg;

internal static partial class ServiceEnvironment
{
    private const string Marker = "# fleetcfg owns ";
    private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] Reserved = ["PATH", "T3CODE_HOME", "T3_BOOT_SERVICE_UNIT"];
    internal static bool AllowedName(string name) => SyncFields.IsName(name) && !Reserved.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal static void CheckName(string name)
    {
        if (!SyncFields.IsName(name)) throw new DeliveryException("invalid secret name");
        if (!AllowedName(name)) throw new DeliveryException($"reserved name {name}");
    }

    internal static void Validate(Dictionary<string,string> values)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            CheckName(name);
            if (!seen.Add(name) || string.IsNullOrEmpty(value) ||
                !value.All(c => char.IsAsciiLetterOrDigit(c) || "_./+=:@-".Contains(c)))
                throw new DeliveryException($"unsupported delivery for {name}");
        }
    }

    internal static bool Merge(HostContext host, State state, Dictionary<string,string> values, string[]? missing = null)
    {
        Validate(values);
        string path = host.Expand("~/.t3/service.env");
        if (!File.Exists(path) && values.Count == 0) { state.OwnedEnvNames = []; return false; }
        byte[] prior = File.Exists(path) ? File.ReadAllBytes(path) : [];
        string original;
        try { original = Utf8.GetString(prior); }
        catch (DecoderFallbackException) { throw new DeliveryException("unrecognized service.env encoding"); }
        var nextOwned = values.Keys.ToHashSet(StringComparer.Ordinal);
        string changed = Rewrite(original, state.OwnedEnvNames, values, missing ?? [], nextOwned);
        if (changed != original) WritePrivate(path, Utf8.GetBytes(changed));
        else if (values.Count > 0 || state.OwnedEnvNames.Count > 0) EnsurePrivate(path);
        state.OwnedEnvNames = nextOwned.Order(StringComparer.Ordinal).ToList();
        // TODO(F5, DEPENDS ON S5): add desktop user-environment delivery here only if the launcher probe requires it.
        return changed != original;
    }

    // Names in the ledger authorize replacements. Mark newly inserted assignments as well, so a
    // crash between the atomic file replacement and ledger save cannot orphan the assignment.
    private static string Rewrite(string original, List<string> owned, Dictionary<string,string> values,
        string[] missing, HashSet<string> nextOwned)
    {
        var output = new StringBuilder();
        int pos = 0;
        if (original.StartsWith('\uFEFF')) { output.Append('\uFEFF'); pos++; }
        string newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" :
            original.Contains('\n') ? "\n" : Environment.NewLine;
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string? marked = null;
        string? markerLine = null;
        while (pos < original.Length)
        {
            int start = pos;
            int end = original.IndexOf('\n', start);
            pos = end < 0 ? original.Length : end + 1;
            string raw = original[start..pos];
            string line = raw.TrimEnd('\r','\n');
            string eol = raw[line.Length..];
            if (line.StartsWith(Marker, StringComparison.Ordinal) && marked is null)
            {
                marked = line[Marker.Length..];
                markerLine = raw;
                continue;
            }
            var m = Assignment().Match(line);
            string name = m.Groups[1].Value;
            if (marked is not null && (!m.Success || marked != name))
                throw new DeliveryException("ambiguous ownership marker in service.env");
            if (!m.Success) { output.Append(raw); continue; }

            var rhs = line[m.Length..].TrimStart();
            // parseEnv allows multiline quoted values. Never interpret an interior line as an assignment.
            if (rhs.Length > 0 && rhs[0] is '"' or '\'' or '\u0060')
            {
                int afterQuote = original.IndexOf(rhs[0], start + line.Length - rhs.Length + 1);
                if (afterQuote < 0) throw new DeliveryException("incomplete quoted assignment in service.env");
                if (afterQuote >= pos)
                {
                    if (marked is not null || owned.Contains(name) || values.ContainsKey(name))
                        throw new DeliveryException($"ambiguous assignment for {name}");
                    end = original.IndexOf('\n', afterQuote);
                    pos = end < 0 ? original.Length : end + 1;
                    output.Append(original, start, pos - start);
                    continue;
                }
            }
            bool managed = marked is not null || owned.Contains(name, StringComparer.Ordinal);
            bool granted = values.TryGetValue(name, out var value);
            if (!managed && !granted)
            {
                if (OperatingSystem.IsWindows() && values.Keys.Any(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new DeliveryException($"ambiguous assignment for {name}");
                output.Append(raw);
                continue;
            }
            CheckName(name);
            if (!managed || !seen.Add(name)) throw new DeliveryException($"conflicting assignment for {name}");
            // Only our simple assignments are replaceable. Preserve hand-edited comments and complex syntax verbatim on conflict.
            if (!SimpleAssignment().IsMatch(line)) throw new DeliveryException($"ambiguous assignment for {name}");
            if (granted)
            {
                if (markerLine is not null) output.Append(markerLine);
                output.Append(name).Append("=\"").Append(value).Append('"').Append(eol);
            }
            else if (missing.Contains(name, StringComparer.Ordinal))
            {
                output.Append(markerLine).Append(raw);
                nextOwned.Add(name);
            }
            marked = markerLine = null;
        }
        if (marked is not null) throw new DeliveryException("incomplete ownership marker in service.env");
        foreach (var (name,value) in values.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (seen.Contains(name)) continue;
            if (output.Length > 0 && output[^1] is not ('\n' or '\uFEFF')) output.Append(newline);
            output.Append(Marker).Append(name).Append(newline).Append(name).Append("=\"").Append(value).Append('"').Append(newline);
        }
        return output.ToString();
    }

    [GeneratedRegex(@"^\s*(?:export\s+)?([A-Za-z_][A-Za-z0-9_.-]*)\s*(?:=|:\s+)")]
    private static partial Regex Assignment();
    [GeneratedRegex("""\A[A-Za-z_][A-Za-z0-9_]*="?[A-Za-z0-9_./+=:@-]*"?\z""")]
    private static partial Regex SimpleAssignment();

    private static void WritePrivate(string path, byte[] bytes)
    {
        var dir = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = Path.Combine(dir.FullName, ".service.env-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = OperatingSystem.IsWindows()
                ? new FileInfo(temp).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None,
                    4096, FileOptions.None, PrivateAcl())
                : new FileStream(temp, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
                    Share = FileShare.None, UnixCreateMode = PrivateMode }))
            {
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(stream.SafeFileHandle, PrivateMode);
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static void EnsurePrivate(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (File.GetUnixFileMode(path) != PrivateMode) File.SetUnixFileMode(path, PrivateMode);
            return;
        }
        var file = new FileInfo(path);
        var acl = file.GetAccessControl();
        var desired = PrivateAcl();
        const AccessControlSections access = AccessControlSections.Access;
        if (acl.GetSecurityDescriptorSddlForm(access) != desired.GetSecurityDescriptorSddlForm(access))
            file.SetAccessControl(desired);
    }

    [SupportedOSPlatform("windows")]
    private static FileSecurity PrivateAcl()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User ?? throw new IOException("Missing user SID"),
            FileSystemRights.FullControl, AccessControlType.Allow));
        return acl;
    }

    internal static void RestartPending(State state, DateTimeOffset? change, DateTimeOffset now, DateTimeOffset? start)
    {
        state.Pending.RemoveAll(s => s == Engine.T3RestartPending);
        if (change is not null) state.RestartInputChangedAt = change;
        if (state.RestartInputChangedAt is not { } last) return;
        if (start is { } started ? started < last : now - last < TimeSpan.FromHours(24))
            state.Pending.Add(Engine.T3RestartPending);
        else state.RestartInputChangedAt = null;
    }
}
