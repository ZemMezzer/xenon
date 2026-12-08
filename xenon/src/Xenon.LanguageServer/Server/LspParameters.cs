using System.Text.Json;
using Xenon.LanguageServer.Protocol;

namespace Xenon.LanguageServer;

internal static class LspParameters
{
    internal static JsonRpcException InvalidParams(string message) => new(LspErrorCodes.InvalidParams, message);

    internal static JsonElement RequireObject(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Object
            ? property : throw InvalidParams($"'{name}' must be an object.");

    internal static string RequireString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()! : throw InvalidParams($"'{name}' must be a string.");

    internal static int RequireInt32(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out int result)
            ? result : throw InvalidParams($"'{name}' must be a 32-bit integer.");

    internal static string RequireDocumentUri(JsonElement document)
    {
        string uri = RequireString(document, "uri");
        try { _ = DocumentUri.ToNormalizedPath(uri); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw InvalidParams(error.Message);
        }
        return uri;
    }

    internal static LspPosition ReadPosition(JsonElement value) =>
        new(RequireInt32(value, "line"), RequireInt32(value, "character"));

    internal static LspRange ReadRange(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw InvalidParams("range must be an object.");
        return new LspRange(ReadPosition(RequireObject(value, "start")),
            ReadPosition(RequireObject(value, "end")));
    }
}
