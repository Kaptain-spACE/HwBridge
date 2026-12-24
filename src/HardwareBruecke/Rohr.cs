using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace HardwareBruecke;

/// <summary>
/// Die interne Verbindung zwischen Hintergrundteil und MCP-Teil: eine Named Pipe.
/// Der Hintergrundteil hat Adminrechte und nimmt deshalb bewusst KEINE Eingaben an. Er schreibt
/// jedem Verbundenen den letzten Schnappschuss und trennt.
/// </summary>
internal static class Rohr
{
    public const string Name = "HardwareBruecke.v1";
    private static readonly TimeSpan Frist = TimeSpan.FromSeconds(5);

    public static async Task BedienenAsync(string name, Func<Schnappschuss?> quelle, CancellationToken ende)
    {
        await using var rohr = Erstellen(name);
        while (!ende.IsCancellationRequested)
        {
            try
            {
                await rohr.WaitForConnectionAsync(ende);
                if (quelle() is { } stand)
                {
                    using var frist = CancellationTokenSource.CreateLinkedTokenSource(ende);
                    frist.CancelAfter(Frist);
                    await rohr.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(stand, Json.Optionen), frist.Token);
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

    private static NamedPipeServerStream Erstellen(string name)
    {
        var rechte = new PipeSecurity();
        using var ich = WindowsIdentity.GetCurrent();
        // Der eigene Benutzer darf nur lesen, Zugriffe über das Netzwerk sind gesperrt.
        rechte.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        rechte.AddAccessRule(new PipeAccessRule(ich.User!, PipeAccessRights.Read, AccessControlType.Allow));

        // FirstPipeInstance: schlägt fehl, wenn der Name schon vergeben ist. Damit läuft immer nur
        // ein Hintergrundteil, und niemand kann sich unbemerkt davorsetzen.
        return NamedPipeServerStreamAcl.Create(
            name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 256 * 1024, rechte);
    }

    public static async Task<Schnappschuss> HolenAsync(string name, CancellationToken ende)
    {
        using var frist = CancellationTokenSource.CreateLinkedTokenSource(ende);
        frist.CancelAfter(Frist);
        try
        {
            await using var rohr = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
            await rohr.ConnectAsync(frist.Token);
            using var puffer = new MemoryStream();
            await rohr.CopyToAsync(puffer, frist.Token);
            if (puffer.Length == 0)
                throw new NichtBereitException("The background reader has just started and has no readings yet. Try again in a few seconds.");
            var stand = JsonSerializer.Deserialize<Schnappschuss>(puffer.ToArray(), Json.Optionen)!;
            if (stand.Schema != Schnappschuss.AktuellesSchema)
                throw new NichtBereitException("The background reader and the MCP server have different versions. Run the setup script again and restart the client.");
            return stand;
        }
        catch (Exception e) when (
            (e is OperationCanceledException && !ende.IsCancellationRequested) ||
            e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new NichtBereitException(
                "The background sensor reader is not reachable. It is the scheduled task 'HardwareBruecke' and normally starts " +
                "at logon. The user can start it with: schtasks /run /tn HardwareBruecke . Sensor values are unknown until then. " +
                $"({e.GetType().Name})");
        }
    }
}

internal sealed class NichtBereitException(string text) : Exception(text);
