using System.Buffers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using XrealScreen.Core.Abstractions;
using XrealScreen.Core.Tracking;

namespace XrealScreen.Device.XrealOne;

public sealed record XrealOneImuOptions
{
    public OneEndpoints Endpoints { get; init; } = OneEndpoints.Default;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The stream fails with an <see cref="IOException"/> when no bytes arrive for this long (the glasses
    /// send about 1000 reports a second). Without it a silent link froze tracking with no error
    /// ([verified-hw] XREAL 1S, 2026-12-05).
    /// </summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// Sensor frame is X right, Y down, Z forward for both gyro and accel; the tracker body
    /// frame is X forward, Y left, Z up. [verified-hw] XREAL 1S fw 15.01.03.522, 2026-09-26.
    /// </summary>
    public static AxisMap SensorToBody { get; } = AxisMap.Parse("+z,-x,-y");

    /// <summary>Sensor → body mapping for the gyro.</summary>
    public AxisMap GyroAxes { get; init; } = SensorToBody;

    /// <summary>Sensor → body mapping for the accelerometer (same frame as the gyro).</summary>
    public AxisMap AccelAxes { get; init; } = SensorToBody;

    /// <summary>Optional tap for raw bytes (e.g. an <see cref="XrcapWriter"/>).</summary>
    public Func<DateTime, ReadOnlyMemory<byte>, CancellationToken, ValueTask>? RawTap { get; init; }
}

/// <summary>Streams IMU samples from One-series glasses over TCP (stream port).</summary>
public sealed class XrealOneImuSource : IImuSource
{
    private readonly XrealOneImuOptions _options;

    public XrealOneImuSource(XrealOneImuOptions? options = null) => _options = options ?? new XrealOneImuOptions();

    public string Name => $"XREAL One-series @ {_options.Endpoints.Host}:{_options.Endpoints.StreamPort}";

    public OneReportFramer Framer { get; } = new();

    public async IAsyncEnumerable<ImuSample> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<ImuSample>(new BoundedChannelOptions(4096)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest,
        });

        var pump = PumpAsync(channel.Writer, cancellationToken);
        await foreach (var sample in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return sample;
        }

        await pump.ConfigureAwait(false);
    }

    private async Task PumpAsync(ChannelWriter<ImuSample> writer, CancellationToken cancellationToken)
    {
        Exception? error = null;
        try
        {
            using var client = new TcpClient { NoDelay = true };
            await GlassesTcp.ConnectAsync(client, _options.Endpoints.Host, _options.Endpoints.StreamPort, _options.ConnectTimeout, "IMU stream", cancellationToken).ConfigureAwait(false);

            await using var stream = client.GetStream();
            using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    int read = await GlassesTcp.ReadOrStallAsync(stream, buffer, stallCts, _options.StallTimeout, "IMU stream", cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    if (_options.RawTap is { } tap)
                    {
                        await tap(DateTime.UtcNow, buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }

                    Framer.Append(buffer.AsSpan(0, read), report =>
                    {
                        if (report.Type == OneReportType.Imu)
                        {
                            writer.TryWrite(ToSample(report, _options));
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
        catch (GlassesLinkException ex)
        {
            error = ex;
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
        {
            error = new IOException($"IMU stream {_options.Endpoints.Host}:{_options.Endpoints.StreamPort} failed: {ex.Message}", ex);
        }
        finally
        {
            writer.TryComplete(error);
        }
    }

    public static ImuSample ToSample(in OneReport report, XrealOneImuOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new ImuSample(
            (long)report.TimestampNs,
            options.GyroAxes.Apply(report.Gyro),
            options.AccelAxes.Apply(report.Accel),
            report.TemperatureC);
    }
}
