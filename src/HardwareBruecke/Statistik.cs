namespace HardwareBruecke;

/// <summary>Minimum, Maximum und Mittel eines Sensors; fehlende Werte zählen nicht mit.</summary>
internal sealed class Statistik
{
    private double _summe;
    private long _anzahl;

    public double? Min { get; private set; }
    public double? Max { get; private set; }
    public double? Mittel => _anzahl == 0 ? null : Math.Round(_summe / _anzahl, 3);

    public void Aufnehmen(double? wert)
    {
        if (wert is not { } w) return;
        _summe += w;
        _anzahl++;
        Min = Min is { } min ? Math.Min(min, w) : w;
        Max = Max is { } max ? Math.Max(max, w) : w;
    }
}
