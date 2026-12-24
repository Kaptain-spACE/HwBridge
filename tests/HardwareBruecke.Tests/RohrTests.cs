using System.IO.Pipes;

namespace HardwareBruecke.Tests;

public abstract class RohrTestBasis
{
    protected readonly string _name = "HardwareBruecke.Test." + Guid.NewGuid().ToString("N");

    private protected static Schnappschuss Gross() => Proben.Stand(DateTimeOffset.Now,
        [.. Enumerable.Range(0, 3000).Select(i => Proben.Punkt($"/x/{i}", "Gerät mit Ümläuten", $"Sensor {i}", wert: i % 7 == 0 ? null : i))]);
}

public class RohrTests : RohrTestBasis
{
    [Fact]
    public async Task Ein_grosser_Stand_kommt_mehrfach_und_gleichzeitig_vollstaendig_an()
    {
        using var ende = new CancellationTokenSource();
        var stand = Gross();
        var server = Rohr.BedienenAsync(_name, () => stand, ende.Token);

        var antworten = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Rohr.HolenAsync(_name, CancellationToken.None)));
        Assert.All(antworten, a =>
        {
            Assert.Equal(stand.Time, a.Time);
            Assert.Equal(stand.Sensors, a.Sensors);
        });

        ende.Cancel();
        await server;
    }

    [Fact]
    public async Task Ein_zweiter_Hintergrundteil_wird_abgewiesen()
    {
        using var ende = new CancellationTokenSource();
        var erster = Rohr.BedienenAsync(_name, () => null, ende.Token);
        await Assert.ThrowsAnyAsync<Exception>(() => Rohr.BedienenAsync(_name, () => null, ende.Token));
        ende.Cancel();
        await erster;
    }

    [Fact]
    public async Task Der_Server_nimmt_keine_Eingaben_an()
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BedienenAsync(_name, () => null, ende.Token);
        await using var schreiber = new NamedPipeClientStream(".", _name, PipeDirection.InOut);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => schreiber.ConnectAsync(2000));
        ende.Cancel();
        await server;
    }

    [Fact]
    public async Task Ohne_ersten_Messwert_kommt_ein_eigener_Hinweis()
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BedienenAsync(_name, () => null, ende.Token);
        var e = await Assert.ThrowsAsync<NichtBereitException>(() => Rohr.HolenAsync(_name, CancellationToken.None));
        Assert.Contains("just started", e.Message);
        ende.Cancel();
        await server;
    }
}

/// <summary>Eigene Klasse, damit die Wartezeit neben den anderen Tests läuft.</summary>
public class RohrFristTests : RohrTestBasis
{
    [Fact]
    public async Task Wer_verbindet_und_nicht_liest_blockiert_die_anderen_nicht_dauerhaft()
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BedienenAsync(_name, Gross, ende.Token);
        await using var stur = new NamedPipeClientStream(".", _name, PipeDirection.In);
        await stur.ConnectAsync(2000);

        await Task.Delay(TimeSpan.FromSeconds(6));
        Assert.Equal(3000, (await Rohr.HolenAsync(_name, CancellationToken.None)).Sensors.Count);

        ende.Cancel();
        await server;
    }
}

/// <summary>Eigene Klasse, damit die Wartezeit neben den anderen Tests läuft.</summary>
public class RohrOhneServerTests : RohrTestBasis
{
    [Fact]
    public async Task Ohne_Hintergrundteil_kommt_eine_verstaendliche_Meldung()
    {
        var e = await Assert.ThrowsAsync<NichtBereitException>(() => Rohr.HolenAsync(_name, CancellationToken.None));
        Assert.Contains("schtasks /run", e.Message);
    }
}
