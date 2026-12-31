using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nexus.Shared.Web;

/// <summary>Cleans a layout sent by the tablet, keeping only known settings with sensible values.</summary>
public static class LayoutRules
{
    public static readonly string[] Views = ["deck", "map", "fates", "teleports", "activities", "social", "audio", "apps", "monitor"];
    public static readonly string[] Accents = ["aether", "gold", "ember", "leaf", "violet"];
    public static readonly string[] MapLayers = ["fates", "party"];
    /// <summary>Activity places, which are shown only when chosen.</summary>
    public static readonly string[] MapExtras = ["quest", "open", "bill", "log", "vista", "gather", "fish"];

    public static JsonElement? Clean(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var o = Arrangement(e);
        o["rail"] = Str(e, "rail") == "right" ? "right" : "left";
        o["accent"] = Accents.Contains(Str(e, "accent")) ? Str(e, "accent") : "aether";
        o["size"] = Str(e, "size") is "s" or "l" ? Str(e, "size") : "m";
        o["motion"] = !(e.TryGetProperty("motion", out var m) && m.ValueKind == JsonValueKind.False);
        o["zoneView"] = Str(e, "zoneView") is "center" or "follow" ? Str(e, "zoneView") : "fit";
        o["partyNames"] = !(e.TryGetProperty("partyNames", out var pn) && pn.ValueKind == JsonValueKind.False);
        o["spoilers"] = e.TryGetProperty("spoilers", out var sp) && sp.ValueKind == JsonValueKind.True;
        var hide = new JsonArray();
        if (e.TryGetProperty("mapHide", out var mh) && mh.ValueKind == JsonValueKind.Array)
            foreach (var l in MapLayers.Where(l => mh.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == l))) hide.Add(l);
        o["mapHide"] = hide;
        var show = new JsonArray();
        if (e.TryGetProperty("mapShow", out var ms) && ms.ValueKind == JsonValueKind.Array)
            foreach (var l in MapExtras.Where(l => ms.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == l))) show.Add(l);
        else { show.Add("quest"); show.Add("open"); show.Add("bill"); }
        o["mapShow"] = show;
        var presets = new JsonArray();
        if (e.TryGetProperty("presets", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var p in ps.EnumerateArray().Take(6))
            {
                if (p.ValueKind != JsonValueKind.Object || Str(p, "name") is not { Length: > 0 } name) continue;
                var a = Arrangement(p);
                a["name"] = name.Length > 24 ? name[..24] : name;
                presets.Add(a);
            }
        o["presets"] = presets;
        return JsonSerializer.SerializeToElement(o);
    }

    private static JsonObject Arrangement(JsonElement e)
    {
        var a = View(e, "a", "deck");
        var b = View(e, "b", a == "map" ? "fates" : "map");
        var ratio = e.TryGetProperty("ratio", out var r) && r.TryGetDouble(out var d) && double.IsFinite(d) ? Math.Clamp(Math.Round(d, 3), 0.3, 0.7) : 0.6;
        return new JsonObject { ["mode"] = Str(e, "mode") == "split" && a != b ? "split" : "single", ["a"] = a, ["b"] = b, ["ratio"] = ratio };
    }

    private static string View(JsonElement e, string k, string fallback) => Views.Contains(Str(e, k)) ? Str(e, k)! : fallback;
    private static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
