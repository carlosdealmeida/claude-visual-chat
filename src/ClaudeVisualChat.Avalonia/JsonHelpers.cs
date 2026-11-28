using System.Text.Json;

namespace ClaudeVisualChat;

/// <summary>Reads a property of a JSON object by its kind; a property that is missing, or of another kind, gives null (or false).</summary>
/// <remarks>The four the conversation uses, of the helpers ClaudeCliProtocol keeps to itself.</remarks>
internal static class JsonHelpers
{
    public static JsonElement? Prop(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        return el.TryGetProperty(name, out var value) ? value : (JsonElement?)null;
    }

    public static string? Str(JsonElement el, string name)
    {
        var p = Prop(el, name);
        return p != null && p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
    }

    public static bool Bool(JsonElement el, string name)
    {
        var p = Prop(el, name);
        return p != null && p.Value.ValueKind == JsonValueKind.True;
    }

    public static long? Long(JsonElement el, string name)
    {
        var p = Prop(el, name);
        if (p == null || p.Value.ValueKind != JsonValueKind.Number) return null;
        return p.Value.TryGetInt64(out var l) ? l : (long)p.Value.GetDouble();
    }
}
