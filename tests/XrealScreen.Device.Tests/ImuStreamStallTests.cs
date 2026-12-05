using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using XrealScreen.Device.XrealOne;

namespace XrealScreen.Device.Tests;

/// <summary>
/// The glasses' USB network can go silent mid-session without closing the connection
/// ([verified-hw] XREAL 1S, 2026-12-05). The IMU source must turn that into an error so callers reconnect.
/// </summary>
public class ImuStreamStallTests
{
    [Fact]
    public async Task SilentStream_FailsAfterStallTimeout()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var source = new XrealOneImuSource(Options(listener, TimeSpan.FromMilliseconds(300)));
        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Server: send three reports, then keep the connection open but silent.
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(serverCts.Token);
            var stream = client.GetStream();
            for (int i = 0; i < 3; i++)
            {
                await stream.WriteAsync(ReportBuilder.Build(OneReportType.Imu, (ulong)(i + 1) * 1_000_000, Vector3.Zero, Vector3.UnitZ), serverCts.Token);
            }

            await Task.Delay(Timeout.Infinite, serverCts.Token);
        }, serverCts.Token);

        int samples = 0;
        var clock = Stopwatch.StartNew();
        var error = await Assert.ThrowsAnyAsync<IOException>(async () =>
        {
            await foreach (var _ in source.ReadAsync(ct))
            {
                samples++;
            }
        });

        Assert.Equal(3, samples);
        Assert.Contains("stopped sending", error.Message, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");

        await serverCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server);
    }

    [Fact]
    public async Task SteadyStream_DoesNotStall()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var source = new XrealOneImuSource(Options(listener, TimeSpan.FromMilliseconds(300)));

        // Server: one report every 50 ms for about a second, then close.
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            var stream = client.GetStream();
            for (int i = 0; i < 20; i++)
            {
                await stream.WriteAsync(ReportBuilder.Build(OneReportType.Imu, (ulong)(i + 1) * 1_000_000, Vector3.Zero, Vector3.UnitZ), ct);
                await Task.Delay(50, ct);
            }
        }, ct);

        int samples = 0;
        await foreach (var _ in source.ReadAsync(ct))
        {
            samples++;
        }

        await server;
        Assert.Equal(20, samples);
    }

    private static XrealOneImuOptions Options(TcpListener listener, TimeSpan stall) => new()
    {
        Endpoints = OneEndpoints.Default with { Host = "127.0.0.1", StreamPort = ((IPEndPoint)listener.LocalEndpoint).Port },
        StallTimeout = stall,
    };
}
