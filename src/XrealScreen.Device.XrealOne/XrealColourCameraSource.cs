using System.Buffers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace XrealScreen.Device.XrealOne;

public sealed record XrealColourCameraOptions
{
    public OneEndpoints Endpoints { get; init; } = OneEndpoints.Default;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>No video for this long after the start = failure (the stream normally starts within a second).</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>Messages kept when the reader is slow. HEVC needs every message (P frames refer to earlier ones), so the stream fails instead of dropping.</summary>
    public int BufferedMessages { get; init; } = 120;
}

/// <summary>
/// The XREAL Eye's colour camera on the 1S (firmware 2.1.0, where the grayscale port 52997 stays silent):
/// connects the video port, starts the camera over the control port (0x2781) and yields HEVC access units;
/// stops the camera (0x2782) when enumeration ends. The camera runs only while <see cref="ReadAsync"/> is enumerated.
/// </summary>
public sealed class XrealColourCameraSource(XrealColourCameraOptions? options = null)
{
    private readonly XrealColourCameraOptions _options = options ?? new XrealColourCameraOptions();

    public ColourVideoFramer Framer { get; } = new();

    /// <exception cref="IOException">Connection failed, the stream stalled or the reader fell too far behind.</exception>
    public async IAsyncEnumerable<ColourVideoMessage> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<ColourVideoMessage>(new BoundedChannelOptions(_options.BufferedMessages)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pump = PumpAsync(channel.Writer, pumpCts.Token);
        try
        {
            await foreach (var message in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return message;
            }
        }
        finally
        {
            await pumpCts.CancelAsync().ConfigureAwait(false);
            await pump.ConfigureAwait(false);
        }
    }

    private async Task PumpAsync(ChannelWriter<ColourVideoMessage> writer, CancellationToken cancellationToken)
    {
        Exception? error = null;
        XrealControlClient? control = null;
        try
        {
            var endpoints = _options.Endpoints;
            using var video = new TcpClient { NoDelay = true, ReceiveBufferSize = 4 * 1024 * 1024 };
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connectCts.CancelAfter(_options.ConnectTimeout);
                await video.ConnectAsync(endpoints.Host, endpoints.ColourVideoPort, connectCts.Token).ConfigureAwait(false);
            }

            control = await XrealControlClient.ConnectAsync(endpoints, _options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
            try
            {
                // a program that crashed while the camera ran never sent its stop; the glasses accept a stop when off too
                await control.StopColourCameraAsync(_options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or TimeoutException)
            {
            }

            await control.StartColourCameraAsync(_options.ConnectTimeout, cancellationToken).ConfigureAwait(false);

            await using var stream = video.GetStream();
            var buffer = ArrayPool<byte>.Shared.Rent(512 * 1024);
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    stallCts.CancelAfter(_options.StallTimeout);
                    int read;
                    try
                    {
                        read = await stream.ReadAsync(buffer, stallCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new IOException($"No colour video for {_options.StallTimeout.TotalSeconds:F0} s.");
                    }

                    if (read == 0)
                    {
                        throw new IOException("The glasses closed the colour video connection.");
                    }

                    Framer.Append(buffer.AsSpan(0, read), message =>
                    {
                        if (!writer.TryWrite(message))
                        {
                            throw new IOException("Colour video reader fell behind; restarting the stream.");
                        }
                    });
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is SocketException or IOException or InvalidDataException or TimeoutException or OperationCanceledException)
        {
            error = ex as IOException ?? new IOException($"Colour camera: {ex.Message}", ex);
        }
        finally
        {
            if (control is not null)
            {
                try
                {
                    // always stop the camera, also after an error or cancellation
                    await control.StopColourCameraAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or InvalidDataException)
                {
                }

                await control.DisposeAsync().ConfigureAwait(false);
            }

            writer.TryComplete(error);
        }
    }
}
