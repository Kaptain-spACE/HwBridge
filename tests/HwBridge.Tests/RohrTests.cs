using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HwBridge.Tests;

public abstract class RohrTestBasis
{
    protected readonly string _name = "HwBridge.Test." + Guid.NewGuid().ToString("N");
    protected static readonly SecurityIdentifier Ich = WindowsIdentity.GetCurrent().User!;

    private protected static Schnappschuss Gross() => Proben.Stand(DateTimeOffset.Now,
        [.. Enumerable.Range(0, 3000).Select(i => Proben.Punkt($"/x/{i}", "Gerät mit Ümläuten", $"Sensor {i}", wert: i % 7 == 0 ? null : i))]);
}

public class RohrTests : RohrTestBasis
{
    [Fact]
    public async Task Ohne_Werte_getrennt_heisst_startet_gerade_und_ist_kein_Absturz()
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BedienenAsync(_name, Ich, () => null, ende.Token);
        await using var rohr = new NamedPipeClientStream(".", _name, PipeDirection.In, PipeOptions.Asynchronous);
        await rohr.ConnectAsync(3000);
        await Task.Delay(300);
        Assert.Throws<InvalidOperationException>(() => rohr.GetAccessControl()); // Das ist der Fall, um den es geht.
        Assert.Equal(Hindernis.NochKeineWerte, Assert.Throws<NichtBereitException>(() => Rohr.HerkunftPruefen(rohr)).Grund);
        ende.Cancel();
        await server;
    }

    [Fact]
    public async Task Ein_grosser_Stand_kommt_mehrfach_und_gleichzeitig_vollstaendig_an()
    {
        using var ende = new CancellationTokenSource();
        var stand = Gross();
        var server = Rohr.BedienenAsync(_name, Ich, () => stand, ende.Token);

        var antworten = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Rohr.HolenAsync(_name, CancellationToken.None, herkunftPruefen: false)));
        Assert.All(antworten, a =>
        {
            Assert.Equal(stand.Time, a.Time);
            Assert.Equal(stand.Sensors, a.Sensors);
        });

        ende.Cancel();
        await server;
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task Ueber_das_Netzwerk_ist_nichts_zu_lesen(string rechner)
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BedienenAsync(_name, Ich, Gross, ende.Token);
        await using (var fern = new NamedPipeClientStream(rechner, _name, PipeDirection.In))
            await Assert.ThrowsAnyAsync<Exception>(() => fern.ConnectAsync(1500));
        // Gegenprobe: Lokal geht es weiterhin.
        Assert.NotEmpty((await Rohr.HolenAsync(_name, CancellationToken.None, herkunftPruefen: false)).Sensors);
        ende.Cancel();
        await server;
    }

    [Fact]
    public async Task Ein_anderer_Benutzer_darf_nicht_lesen()
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BedienenAsync(_name, new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null), Gross, ende.Token);
        await Assert.ThrowsAsync<NichtBereitException>(() => Rohr.HolenAsync(_name, CancellationToken.None, herkunftPruefen: false));
        ende.Cancel();
        await server;
    }

    [Fact]
    public async Task Werte_von_einem_Programm_ohne_Adminrechte_werden_verworfen()
    {
        // Besitzer ausdrücklich setzen: In einer Admin-Konsole gehörte die Pipe sonst den Administratoren.
        var rechte = new PipeSecurity();
        rechte.SetOwner(Ich);
        rechte.AddAccessRule(new PipeAccessRule(Ich, PipeAccessRights.FullControl, AccessControlType.Allow));
        await using var falsche = NamedPipeServerStreamAcl.Create(
            _name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, rechte);
        var verbunden = falsche.WaitForConnectionAsync();
        var e = await Assert.ThrowsAsync<NichtBereitException>(() => Rohr.HolenAsync(_name, CancellationToken.None));
        Assert.Contains("posing", e.Message);
        await verbunden;
    }

    [Fact]
    public async Task Ein_zweiter_Hintergrundteil_wird_abgewiesen()
    {
        using var ende = new CancellationTokenSource();
        var erster = Rohr.BedienenAsync(_name, Ich, () => null, ende.Token);
        await Assert.ThrowsAnyAsync<Exception>(() => Rohr.BedienenAsync(_name, Ich, () => null, ende.Token));
        ende.Cancel();
        await erster;
    }

    [Fact]
    public async Task Der_Server_nimmt_keine_Eingaben_an()
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BedienenAsync(_name, Ich, () => null, ende.Token);
        await using var schreiber = new NamedPipeClientStream(".", _name, PipeDirection.InOut);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => schreiber.ConnectAsync(2000));
        ende.Cancel();
        await server;
    }

    [Fact]
    public async Task Ohne_ersten_Messwert_kommt_ein_eigener_Hinweis()
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BedienenAsync(_name, Ich, () => null, ende.Token);
        var e = await Assert.ThrowsAsync<NichtBereitException>(() => Rohr.HolenAsync(_name, CancellationToken.None, herkunftPruefen: false));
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
        var server = Rohr.BedienenAsync(_name, Ich, Gross, ende.Token);
        await using var stur = new NamedPipeClientStream(".", _name, PipeDirection.In);
        await stur.ConnectAsync(2000);

        await Task.Delay(TimeSpan.FromSeconds(6));
        Assert.Equal(3000, (await Rohr.HolenAsync(_name, CancellationToken.None, herkunftPruefen: false)).Sensors.Count);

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
        var e = await Assert.ThrowsAsync<NichtBereitException>(() => Rohr.HolenAsync(_name, CancellationToken.None, herkunftPruefen: false));
        Assert.Contains("'HwBridge starten'", e.Message); // heißt im Setup genauso
    }
}
