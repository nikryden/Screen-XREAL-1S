using System.Net.Sockets;

namespace XrealScreen.Device.XrealOne;

/// <summary>
/// Client for the glasses' control port (52999): sends GET requests and the few SET requests in
/// <see cref="ControlSetting"/>, and waits for the reply with the same command and transaction id;
/// other messages (key events) are skipped.
/// </summary>
public sealed class XrealControlClient : IAsyncDisposable
{
    /// <summary>Largest reply accepted (the calibration JSON is ~220 KB).</summary>
    public const int MaxReplyBytes = 4 * 1024 * 1024;

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _nextTransactionId;

    private XrealControlClient(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
    }

    public static async Task<XrealControlClient> ConnectAsync(OneEndpoints? endpoints, TimeSpan timeout, CancellationToken cancellationToken)
    {
        endpoints ??= OneEndpoints.Default;
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(timeout);
            await client.ConnectAsync(endpoints.Host, endpoints.ControlPort, connectCts.Token).ConfigureAwait(false);
            return new XrealControlClient(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public Task<string> GetSoftwareVersionAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        GetStringAsync(ControlCommand.GetSoftwareVersion, timeout, cancellationToken);

    public Task<string> GetDspVersionAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        GetStringAsync(ControlCommand.GetDspVersion, timeout, cancellationToken);

    public Task<string> GetSerialNumberAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        GetStringAsync(ControlCommand.GetId, timeout, cancellationToken);

    /// <summary>Factory calibration JSON (cameras, IMU, display).</summary>
    public Task<string> GetConfigJsonAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        GetStringAsync(ControlCommand.GetConfig, timeout, cancellationToken);

    /// <summary>Display brightness 0–9.</summary>
    public Task SetBrightnessAsync(int level, TimeSpan timeout, CancellationToken cancellationToken) =>
        SetAsync(ControlSetting.Brightness, level, timeout, cancellationToken);

    /// <summary>Electrochromic dimmer: 0 clear, 1 middle, 2 dark.</summary>
    public Task SetDimmerAsync(int level, TimeSpan timeout, CancellationToken cancellationToken) =>
        SetAsync(ControlSetting.Dimmer, level, timeout, cancellationToken);

    /// <summary>One picture, not side-by-side stereo.</summary>
    public Task SetSingleImageAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        SetAsync(ControlSetting.DisplayInputMode, 0, timeout, cancellationToken);

    /// <summary>Glasses buttons stay enabled. This does not switch Anchor and Follow.</summary>
    public Task SetButtonsEnabledAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        SetAsync(ControlSetting.SceneMode, 0, timeout, cancellationToken);

    /// <summary>Colour camera start (0x2781): HEVC video then streams on <see cref="OneEndpoints.ColourVideoPort"/>. Connect that port first.</summary>
    public const ushort ColourCameraStart = 0x2781;

    /// <summary>Colour camera stop (0x2782).</summary>
    public const ushort ColourCameraStop = 0x2782;

    /// <summary>Starts the colour camera (request body 1A 00, reply 22 00; [verified-hw] 1S software 2.1.0, 2026-11-28).</summary>
    public async Task StartColourCameraAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        ControlWire.ParseStatus(await ExchangeAsync(ColourCameraStart, [0x1A, 0x00], timeout, cancellationToken).ConfigureAwait(false));

    /// <summary>Stops the colour camera.</summary>
    public async Task StopColourCameraAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        ControlWire.ParseStatus(await ExchangeAsync(ColourCameraStop, [0x1A, 0x00], timeout, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Sends one allowed setting. A value outside <see cref="ControlSetting.Min"/>–<see cref="ControlSetting.Max"/>
    /// throws before anything is sent; a reply with a non-zero status throws <see cref="InvalidDataException"/>.
    /// </summary>
    public async Task SetAsync(ControlSetting setting, int value, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentOutOfRangeException.ThrowIfLessThan(value, setting.Min);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, setting.Max);
        byte[] body = await ExchangeAsync(setting.Command, ControlWire.EncodeSetNumberBody(value), timeout, cancellationToken).ConfigureAwait(false);
        ControlWire.ParseStatus(body);
    }

    /// <summary>Sends a GET request and returns the string reply.</summary>
    public async Task<string> GetStringAsync(ushort command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        byte[] body = await ExchangeAsync(command, ControlWire.GetPropertyBody.ToArray(), timeout, cancellationToken).ConfigureAwait(false);
        return ControlWire.ParseString(body);
    }

    private async Task<byte[]> ExchangeAsync(ushort command, byte[] requestBody, TimeSpan timeout, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            int transactionId = Interlocked.Increment(ref _nextTransactionId) & int.MaxValue;
            transactionId = transactionId == 0 ? 1 : transactionId;
            await _stream.WriteAsync(ControlWire.EncodeRequest(command, transactionId, requestBody), cts.Token).ConfigureAwait(false);

            while (true)
            {
                var message = await ControlWire.ReadAsync(_stream, MaxReplyBytes, cts.Token).ConfigureAwait(false)
                    ?? throw new IOException("The glasses closed the control connection.");
                if (message.Magic == command && message.TransactionId == transactionId)
                {
                    return message.Body;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No reply to control command 0x{command:X4} within {timeout.TotalSeconds:F1} s.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync().ConfigureAwait(false);
        _client.Dispose();
        _gate.Dispose();
    }
}
