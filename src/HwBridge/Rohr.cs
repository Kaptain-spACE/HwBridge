using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace HwBridge;

/// <summary>
/// Die interne Verbindung zwischen Hintergrundteil und MCP-Teil: eine Named Pipe.
/// Der Hintergrundteil läuft als Systemkonto und nimmt deshalb bewusst KEINE Eingaben an. Er schreibt
/// jedem Verbundenen, was er hat, und trennt. Der Verlauf hat eine eigene Pipe, weil niemand sagen kann, was er möchte.
/// </summary>
internal static partial class Rohr
{
    public const string Name = "HwBridge.v1", VerlaufName = "HwBridge.Verlauf.v1";
    private static readonly TimeSpan Frist = TimeSpan.FromSeconds(5);

    public static Task BedienenAsync(string name, SecurityIdentifier leser, Func<Schnappschuss?> quelle, CancellationToken ende) =>
        BytesBedienenAsync(name, leser, () => quelle() is { } stand ? JsonSerializer.SerializeToUtf8Bytes(stand, Json.Optionen) : null, ende);

    public static async Task BytesBedienenAsync(
        string name, SecurityIdentifier leser, Func<byte[]?> quelle, CancellationToken ende)
    {
        await using var rohr = Erstellen(name, leser);
        while (!ende.IsCancellationRequested)
        {
            try
            {
                await rohr.WaitForConnectionAsync(ende);
                if (quelle() is { } daten)
                {
                    using var frist = CancellationTokenSource.CreateLinkedTokenSource(ende);
                    frist.CancelAfter(Frist);
                    await rohr.WriteAsync(daten, frist.Token);
                    // Ohne diese Wartezeit verwirft das Trennen, was noch nicht gelesen ist. Wer nicht
                    // liest, wird nach der Frist getrennt; das beendet auch das Warten.
                    var gelesen = Task.Run(rohr.WaitForPipeDrain, CancellationToken.None);
                    await Task.WhenAny(gelesen, Task.Delay(Frist, ende));
                    _ = gelesen.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                }
            }
            catch (OperationCanceledException) when (ende.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
                // Gegenstelle weg oder zu langsam: nächste Verbindung.
            }

            try { rohr.Disconnect(); }
            catch (Exception e) when (e is InvalidOperationException or IOException) { }
        }
    }

    private static unsafe NamedPipeServerStream Erstellen(string name, SecurityIdentifier leser)
    {
        const uint nurAusgabe = 0x2, ersteInstanz = 0x00080000, asynchron = 0x40000000;
        const uint keineFernzugriffe = 0x8;

        // Nur der angegebene Benutzer darf verbinden, und nur lesend.
        var rechte = new PipeSecurity();
        rechte.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        rechte.AddAccessRule(new PipeAccessRule(leser, PipeAccessRights.Read, AccessControlType.Allow));

        // Direkt über Windows, weil .NET die Sperre für Fernzugriffe nicht anbietet.
        // ersteInstanz: schlägt fehl, wenn der Name schon vergeben ist. Damit läuft immer nur ein
        // Hintergrundteil, und niemand kann sich unbemerkt davorsetzen.
        fixed (byte* beschreibung = rechte.GetSecurityDescriptorBinaryForm())
        {
            var sicherheit = new Sicherheitsangaben { Laenge = sizeof(Sicherheitsangaben), Beschreibung = beschreibung };
            var griff = CreateNamedPipe($@"\\.\pipe\{name}", nurAusgabe | ersteInstanz | asynchron, keineFernzugriffe,
                1, 256 * 1024, 0, 0, &sicherheit);
            if (griff.IsInvalid)
            {
                var fehler = Marshal.GetLastPInvokeError();
                griff.Dispose();
                throw new IOException($"Pipe {name}: {Marshal.GetPInvokeErrorMessage(fehler)}");
            }
            return new NamedPipeServerStream(PipeDirection.Out, isAsync: true, isConnected: false, griff);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Sicherheitsangaben
    {
        public int Laenge;
        public byte* Beschreibung;
        public int Vererben;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial SafePipeHandle CreateNamedPipe(string name, uint zugriff, uint art, uint hoechstens,
        uint ausgabePuffer, uint eingabePuffer, uint frist, Sicherheitsangaben* sicherheit);

    /// <summary>
    /// Ein Programm ohne Adminrechte kann eine Pipe gleichen Namens anlegen, aber sie gehört dann nicht
    /// den Administratoren. So bekommt die KI keine untergeschobenen Werte.
    /// </summary>
    internal static void HerkunftPruefen(NamedPipeClientStream rohr)
    {
        SecurityIdentifier? besitzer;
        try
        {
            besitzer = rohr.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        }
        catch (InvalidOperationException)
        {
            // Ohne Werte trennt der Hintergrundteil sofort, manchmal noch vor dieser Prüfung.
            throw NochKeineWerte();
        }
        if (besitzer is null || !(besitzer.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || besitzer.IsWellKnown(WellKnownSidType.LocalSystemSid)))
            throw new NichtBereitException("Another program without administrator rights is posing as the background sensor reader. Its data was rejected. Tell the user.", Hindernis.FremdeQuelle);
    }

    private static NichtBereitException NochKeineWerte() =>
        new("The background reader has just started and has no readings yet. Try again in a few seconds.", Hindernis.NochKeineWerte);

    internal static NichtBereitException AndereFassung() =>
        new("The background reader and the MCP server have different versions. Run HwBridge-Setup.exe again and restart the client.", Hindernis.AndereFassung);

    public static Task<Schnappschuss> HolenAsync(string name, CancellationToken ende, bool herkunftPruefen = true) =>
        HolenAsync(name, daten =>
        {
            var stand = JsonSerializer.Deserialize<Schnappschuss>(daten, Json.Optionen)!;
            return stand.Schema == Schnappschuss.AktuellesSchema ? stand : throw AndereFassung();
        }, ende, herkunftPruefen);

    public static Task<Aufzeichnung> VerlaufHolenAsync(string name, CancellationToken ende, bool herkunftPruefen = true) =>
        HolenAsync(name, Aufzeichnung.Aus, ende, herkunftPruefen);

    private static async Task<T> HolenAsync<T>(string name, Func<byte[], T> lesen, CancellationToken ende, bool herkunftPruefen)
    {
        using var frist = CancellationTokenSource.CreateLinkedTokenSource(ende);
        frist.CancelAfter(Frist);
        try
        {
            await using var rohr = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
            await rohr.ConnectAsync(frist.Token);
            if (herkunftPruefen) HerkunftPruefen(rohr);
            using var puffer = new MemoryStream();
            await rohr.CopyToAsync(puffer, frist.Token);
            if (puffer.Length == 0)
                throw NochKeineWerte();
            return lesen(puffer.ToArray());
        }
        catch (Exception e) when (
            (e is OperationCanceledException && !ende.IsCancellationRequested) ||
            e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new NichtBereitException(
                "The background sensor reader is not reachable. It is the scheduled task 'HwBridge' and normally starts " +
                "at logon. The user may have ended it on purpose. They can start it with the Start menu entry 'HwBridge starten', which asks for administrator rights. Sensor values are unknown until then. " +
                $"({e.GetType().Name})", Hindernis.NichtErreichbar);
        }
    }
}

internal enum Hindernis { NichtErreichbar, NochKeineWerte, AndereFassung, FremdeQuelle }

/// <summary>Der Text ist für die KI (Englisch), der Grund für das Symbol.</summary>
internal sealed class NichtBereitException(string text, Hindernis grund) : Exception(text)
{
    public Hindernis Grund { get; } = grund;
}
