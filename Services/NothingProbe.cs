// Quick handshake: connect the Nothing control channel, ask battery, expect 0x4007/0xE001.

using NothingBuds.Bluetooth;

namespace NothingBuds.Services;

/// <summary>IsNothing: answered like Nothing buds. Error: why the control channel could not be used.</summary>
public sealed record ProbeResult(bool IsNothing, string? Error);

public static class NothingProbe
{
    public static async Task<bool> IsNothingDeviceAsync(string mac, int timeoutMs = 4500)
        => (await ProbeAsync(mac, timeoutMs)).IsNothing;

    public static async Task<ProbeResult> ProbeAsync(string mac, int timeoutMs = 4500)
    {
        // Disposing rf also aborts a connect() still pending, so nothing is left holding the channel.
        using var rf = new RfcommClient();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(ushort cmd, byte[] _) {
            if (cmd == Cmd.RespBattery || cmd == Cmd.EventBattery)
                tcs.TrySetResult(true);
        }
        rf.FrameReceived += Handler;
        try
        {
            // connect() on an AF_BTH socket can block past its select() timeout: enforce a hard limit.
            var connect = Task.Run(() => rf.Connect(mac, 15, Math.Min(timeoutMs, 4000)));
            if (await Task.WhenAny(connect, Task.Delay(3 * timeoutMs)) != connect)
            {
                Log.Info($"Probe {mac}: connect hung, aborted");
                return new ProbeResult(false, "timeout");
            }
            await connect;
            rf.Send(Cmd.Battery);
            using var cts = new CancellationTokenSource(timeoutMs);
            using (cts.Token.Register(() => tcs.TrySetResult(false)))
            {
                bool ok = await tcs.Task;
                if (!ok) Log.Info($"Probe {mac}: connected but no answer");
                return new ProbeResult(ok, ok ? null : "no answer");
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Probe {mac}: {ex.Message}");
            bool busy = ex.Message.Contains("10048") || ex.Message.Contains("timed out");
            return new ProbeResult(false, busy ? "busy" : ex.Message);
        }
    }
}
