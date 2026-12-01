using System.Text.Json;
using AcidBoy.Online;

namespace AcidBoy.Server.Admin;

/// <summary>Describes stored result payloads for staff, naming both players (payloads say "host"/"guest").</summary>
public static class ResultText
{
    public static string Describe(ResultKind kind, string? payload, string hostName, string guestName)
    {
        if (payload is null) return kind.ToString();
        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(payload);
            string Name(string side) => side == PvpPayload.Host ? hostName : guestName;
            return kind switch
            {
                ResultKind.Trade => $"Trade: {hostName} gave {Mon(json, PvpPayload.Host)}, {guestName} gave {Mon(json, PvpPayload.Guest)}",
                ResultKind.Battle or ResultKind.Set =>
                    (kind == ResultKind.Set ? "Set" : json.TryGetProperty("round", out var r) && r.ValueKind == JsonValueKind.Number ? $"Round {r.GetInt32()}" : "Battle")
                    + ": " + (json.GetProperty("winner").GetString() is PvpPayload.Draw or null ? "draw" : $"{Name(json.GetProperty("winner").GetString()!)} won")
                    + Score(json) + Leads(json, hostName, guestName),
                _ => kind.ToString(),
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return kind.ToString();
        }
    }

    private static string Score(JsonElement json) =>
        json.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Object
            ? $" ({s.GetProperty(PvpPayload.Host).GetInt32()}-{s.GetProperty(PvpPayload.Guest).GetInt32()})" : "";

    private static string Leads(JsonElement json, string hostName, string guestName) =>
        json.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object
        && d.TryGetProperty(PvpPayload.Host, out var h) && d.TryGetProperty(PvpPayload.Guest, out var g)
        && h.TryGetProperty("lead", out var a) && g.TryGetProperty("lead", out var b)
            ? $" · {hostName}'s {a.GetString()} vs {guestName}'s {b.GetString()}" : "";

    private static string Mon(JsonElement json, string side)
    {
        var mon = json.GetProperty(side);
        string name = mon.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s ? s : $"#{mon.GetProperty("species").GetInt32()}";
        return $"{name} (Lv {mon.GetProperty("level").GetInt32()})";
    }

    public static string EndReason(MatchEndReason? reason) => reason switch
    {
        null => "Still linked",
        MatchEndReason.Clean => "Unplugged normally",
        MatchEndReason.Disconnect => "Connection dropped",
        MatchEndReason.Timeout => "No traffic (timeout)",
        MatchEndReason.NeverConnected => "Never connected",
        MatchEndReason.Moderated => "Ended by a moderator",
        _ => "Server problem",
    };

    public static string Duration(DateTimeOffset start, DateTimeOffset? end)
    {
        if (end is not { } e) return "in progress";
        var span = e - start;
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes:D2}m" : $"{span.Minutes}m {span.Seconds:D2}s";
    }
}
