using System.Text.Json;

namespace Drop;

/// The sidebar's order and groups, as the JSON text the page makes (Web\js\sidebar.js):
/// {"v":1,"items":["home",{"id":"g1","name":"Tools","icon":"wrench","open":true,"items":["boost","maint"]},"settings"]}
/// The page drops pages it doesn't know and adds the ones that are missing, so a layout from another version is safe.
public static class SidebarLayout
{
    private const int MaxLength = 16_000;

    /// The layout if it can be used, otherwise "" (the default order, no groups).
    public static string Known(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxLength) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? json : "";
        }
        catch (JsonException) { return ""; }
    }
}
