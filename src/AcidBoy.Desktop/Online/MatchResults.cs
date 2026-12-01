using System.Text.Json;
using AcidBoy.Online;

namespace AcidBoy.Desktop.Online;

/// <summary>Turns stored result payloads into short descriptions from the viewing player's side.</summary>
internal static class MatchResults
{
    public static string Describe(MatchResultDto result, MatchSummaryDto match) => Describe(result.Kind, result.Payload, match.WasHost);

    public static string Describe(ResultKind kind, string payload, bool wasHost)
    {
        string me = wasHost ? PvpPayload.Host : PvpPayload.Guest, them = wasHost ? PvpPayload.Guest : PvpPayload.Host;
        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(payload);
            return kind switch
            {
                ResultKind.Trade => $"Trade: gave {Mon(json, me)}, got {Mon(json, them)}",
                ResultKind.Battle => $"{Label(json)}: {Outcome(json, me)}{Score(json, me, them)}{Leads(json, me, them)}",
                ResultKind.Set => $"Set: {Outcome(json, me)}{Score(json, me, them)}",
                _ => kind.ToString(),
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return kind.ToString();
        }
    }

    /// <summary>"You won the set 5-3 (Tetris)" and similar, for a toast when a set ends.</summary>
    public static string? SetAnnouncement(string payload, bool wasHost)
    {
        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(payload);
            string me = wasHost ? PvpPayload.Host : PvpPayload.Guest, them = wasHost ? PvpPayload.Guest : PvpPayload.Host;
            string game = json.TryGetProperty("game", out var g) ? GameKeys.NameOf(g.GetString()) : "";
            string score = json.TryGetProperty("score", out var s) ? $" {s.GetProperty(me).GetInt32()}-{s.GetProperty(them).GetInt32()}" : "";
            string what = json.GetProperty("winner").GetString() switch
            {
                PvpPayload.Draw => "The set ended in a draw",
                var w when w == me => "You won the set",
                _ => "You lost the set",
            };
            return $"{what}{score}{(game.Length > 0 ? $" ({game})" : "")}";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string Label(JsonElement json) =>
        json.TryGetProperty("round", out var r) && r.ValueKind == JsonValueKind.Number ? $"Round {r.GetInt32()}" : "Battle";

    private static string Outcome(JsonElement json, string me) => json.GetProperty("winner").GetString() switch
    {
        PvpPayload.Draw => "draw",
        var winner when winner == me => "you won",
        _ => "you lost",
    };

    private static string Score(JsonElement json, string me, string them) =>
        json.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Object
            ? $" ({s.GetProperty(me).GetInt32()}-{s.GetProperty(them).GetInt32()})" : "";

    private static string Leads(JsonElement json, string me, string them) =>
        json.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object
        && d.TryGetProperty(me, out var mine) && d.TryGetProperty(them, out var theirs)
        && mine.TryGetProperty("lead", out var a) && theirs.TryGetProperty("lead", out var b)
            ? $", {a.GetString()} vs {b.GetString()}" : "";

    private static string Mon(JsonElement json, string side)
    {
        var mon = json.GetProperty(side);
        string name = mon.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s ? s : $"#{mon.GetProperty("species").GetInt32()}";
        return $"{name} (Lv {mon.GetProperty("level").GetInt32()})";
    }
}
