using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HardwareBruecke;

/// <summary>Ein Sensor mit aktuellem Wert und Statistik seit Start des Hintergrundteils.</summary>
internal sealed record Messpunkt(
    string Id,
    string Hardware,
    string Name,
    string Type,
    string Unit,
    double? Value,
    double? Min = null,
    double? Max = null,
    double? Avg = null,
    string? Note = null);

/// <summary>Alles, was der Hintergrundteil über die Pipe herausgibt.</summary>
internal sealed record Schnappschuss(
    int Schema,
    DateTimeOffset Time,
    DateTimeOffset Started,
    double IntervalSeconds,
    bool Elevated,
    string? PawnIo,
    IReadOnlyList<string> Problems,
    IReadOnlyList<Messpunkt> Sensors)
{
    public const int AktuellesSchema = 1;
}

internal static class Json
{
    public static readonly JsonSerializerOptions Optionen = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Umlaute und Sonderzeichen lesbar lassen; die Ausgabe geht nie in HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Text(object wert) => JsonSerializer.Serialize(wert, Optionen);
}
