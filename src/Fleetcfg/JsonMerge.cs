using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fleetcfg;

/// <summary>
/// Managed-key merge. A fragment's leaves are owned: scalars, arrays, and every child of a "mcpServers" object
/// (owned whole). An empty object declares nothing: owning it would mean owning, and later pruning, whatever the
/// user puts inside. Leaves are addressed by JSON Pointer (RFC 6901), e.g. "/permissions/allow".
/// </summary>
public static class JsonMerge
{
    private static readonly JsonDocumentOptions Strict = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        AllowDuplicateProperties = false, // "a" twice is ambiguous: which value is managed? A config error, not a crash.
    };

    /// <summary>Parses strict JSON (no comments, no trailing commas, no duplicate names) whose root is an object. Throws JsonException.</summary>
    public static JsonObject ParseObject(string text, string what)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text, documentOptions: Strict);
        }
        catch (JsonException e)
        {
            throw new JsonException($"{what}: {e.Message}", e);
        }
        return node as JsonObject ?? throw new JsonException($"{what}: root is not a JSON object");
    }

    /// <summary>2-space indented UTF-8, non-ASCII left readable, trailing newline.</summary>
    public static byte[] Serialize(JsonObject root) => Serialize(root, null, new HashSet<string>());

    /// <summary>
    /// Like <see cref="Serialize(JsonObject)"/>, but each top-level member that is not in <paramref name="touchedKeys"/>
    /// and existed in <paramref name="originalText"/> is written with its original value bytes, so content the user
    /// wrote by hand keeps its exact formatting and escaping.
    /// </summary>
    public static byte[] Serialize(JsonObject root, string? originalText, IReadOnlySet<string> touchedKeys)
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        if (originalText is not null)
        {
            using JsonDocument doc = JsonDocument.Parse(originalText, Strict);
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                raw[p.Name] = p.Value.GetRawText();
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions
               {
                   Indented = true,
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
        {
            w.WriteStartObject();
            foreach ((string key, JsonNode? value) in root)
            {
                w.WritePropertyName(key);
                if (!touchedKeys.Contains(key) && raw.TryGetValue(key, out string? original))
                    w.WriteRawValue(original);
                else if (value is null)
                    w.WriteNullValue();
                else
                    value.WriteTo(w);
            }
            w.WriteEndObject();
        }
        return [.. buffer.WrittenSpan, (byte)'\n'];
    }

    /// <summary>
    /// The owned leaves of a fragment, in document order. Throws JsonException if a "mcpServers" is not an object or a
    /// member name is empty (its pointer would be "/", which this model doesn't support).
    /// </summary>
    public static List<(string Pointer, JsonNode? Value)> Leaves(JsonObject fragment)
    {
        var leaves = new List<(string, JsonNode?)>();
        Collect(fragment, "", ownedWhole: false, leaves);
        return leaves;
    }

    private static void Collect(JsonObject obj, string prefix, bool ownedWhole, List<(string, JsonNode?)> leaves)
    {
        foreach ((string key, JsonNode? value) in obj)
        {
            string ptr = prefix + "/" + Escape(key);
            if (key.Length == 0)
                throw new JsonException($"{ptr}: empty member names are not supported");
            if (ownedWhole)
                leaves.Add((ptr, CheckNames(value, ptr)));
            else if (key == "mcpServers" && value is not JsonObject)
                throw new JsonException($"{ptr} must be an object of named servers");
            else if (value is not JsonObject child)
                leaves.Add((ptr, CheckNames(value, ptr)));
            else if (child.Count > 0)
                Collect(child, ptr, ownedWhole: key == "mcpServers", leaves);
        }
    }

    /// <summary>Rejects an empty member name anywhere inside a leaf value (array elements, wholly owned objects).</summary>
    private static JsonNode? CheckNames(JsonNode? node, string ptr)
    {
        switch (node)
        {
            case JsonObject o:
                foreach ((string key, JsonNode? v) in o)
                {
                    if (key.Length == 0) throw new JsonException($"{ptr}/: empty member names are not supported");
                    CheckNames(v, ptr + "/" + Escape(key));
                }
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++) CheckNames(a[i], $"{ptr}/{i}");
                break;
        }
        return node;
    }

    /// <summary>The top-level member a pointer lives under: "/permissions/allow" gives "permissions".</summary>
    public static string TopKey(string pointer) => Split(pointer)[0];

    /// <summary>Sets the node at pointer, creating (or replacing non-object) parents. No-op if already equal.</summary>
    public static void Set(JsonObject root, string pointer, JsonNode? value)
    {
        string[] keys = Split(pointer);
        JsonObject cur = root;
        for (int i = 0; i < keys.Length - 1; i++)
        {
            if (cur[keys[i]] is JsonObject next)
            {
                cur = next;
            }
            else
            {
                var created = new JsonObject();
                cur[keys[i]] = created;
                cur = created;
            }
        }
        string last = keys[^1];
        if (cur.TryGetPropertyValue(last, out JsonNode? existing) && JsonNode.DeepEquals(existing, value)) return;
        cur[last] = value?.DeepClone();
    }

    /// <summary>Removes the node at pointer if present, then removes parent objects left empty by that.</summary>
    public static void Remove(JsonObject root, string pointer)
    {
        string[] keys = Split(pointer);
        var chain = new List<(JsonObject Parent, string Key)>();
        JsonObject cur = root;
        for (int i = 0; i < keys.Length - 1; i++)
        {
            if (cur[keys[i]] is not JsonObject next) return;
            chain.Add((cur, keys[i]));
            cur = next;
        }
        if (!cur.Remove(keys[^1])) return;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            (JsonObject parent, string key) = chain[i];
            if (parent[key] is JsonObject { Count: 0 }) parent.Remove(key);
            else break;
        }
    }

    public static string Escape(string key) => key.Replace("~", "~0").Replace("/", "~1");

    private static string[] Split(string pointer)
    {
        if (!pointer.StartsWith('/') || pointer.Length < 2)
            throw new ArgumentException($"not a JSON Pointer to a member: {pointer}", nameof(pointer));
        return pointer[1..].Split('/').Select(k => k.Replace("~1", "/").Replace("~0", "~")).ToArray();
    }
}
