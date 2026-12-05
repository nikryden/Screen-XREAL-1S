using System.Net.Sockets;

namespace XrealScreen.Device.XrealOne;

/// <summary>A glasses stream failed with a message that already says which stream and what to do.</summary>
internal sealed class GlassesLinkException : IOException
{
    public GlassesLinkException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>TCP helpers shared by the glasses stream sources.</summary>
internal static class GlassesTcp
{
    /// <summary>
    /// Connects within <paramref name="timeout"/>. A timeout becomes a <see cref="GlassesLinkException"/> with
    /// a hint, not a bare "operation canceled": the glasses' USB network can stop answering while the
    /// picture keeps working ([verified-hw] XREAL 1S, 2026-12-05, docs/findings/xreal-1s-hardware.md).
    /// </summary>
    /// <param name="stream">Name for messages, e.g. "IMU stream".</param>
    /// <exception cref="GlassesLinkException">No answer within <paramref name="timeout"/>.</exception>
    public static async Task ConnectAsync(TcpClient client, string host, int port, TimeSpan timeout, string stream, CancellationToken cancellationToken)
    {
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(timeout);
        try
        {
            await client.ConnectAsync(host, port, connectCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GlassesLinkException(
                $"{stream}: no answer from the glasses at {host}:{port} within {timeout.TotalSeconds:0.#} s. "
                + "Either they are unplugged, or their USB network stopped: unplug and replug the USB cable, or restart the glasses.",
                ex);
        }
    }

    /// <summary>
    /// Reads like <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/>, but throws when nothing
    /// arrives within <paramref name="stallTimeout"/>: a TCP read on a silent link otherwise waits forever.
    /// <paramref name="stallCts"/> must be linked to <paramref name="cancellationToken"/>; its timer is re-armed
    /// on every call, so one source serves the whole stream (no allocation per read).
    /// </summary>
    /// <param name="stream">Name for messages, e.g. "IMU stream".</param>
    /// <exception cref="GlassesLinkException">No data within <paramref name="stallTimeout"/>.</exception>
    public static async ValueTask<int> ReadOrStallAsync(NetworkStream networkStream, Memory<byte> buffer, CancellationTokenSource stallCts, TimeSpan stallTimeout, string stream, CancellationToken cancellationToken)
    {
        stallCts.CancelAfter(stallTimeout);
        try
        {
            return await networkStream.ReadAsync(buffer, stallCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GlassesLinkException(
                $"{stream}: the glasses stopped sending (nothing for {stallTimeout.TotalSeconds:0.#} s). Reconnecting; if it keeps failing, unplug and replug the USB cable.",
                ex);
        }
    }
}
