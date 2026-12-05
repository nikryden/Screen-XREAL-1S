using System.Drawing;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using XrealScreen.Device.XrealOne;
using XrealScreen.Vision.Video;

namespace XrealScreen.Host.Hands;

/// <summary>Which XREAL Eye picture hand control uses.</summary>
public enum HandCameraKind
{
    /// <summary>Colour camera, HEVC 1280×720 at 30 fps, decoded to grayscale (works on firmware 2.1.0; needs the HEVC Video Extensions).</summary>
    Colour,

    /// <summary>Grayscale feed on port 52997, 504×378 at 15 fps (silent on firmware 2.1.0, [verified-hw] 2026-11-28).</summary>
    Grayscale,
}

/// <summary>Camera frames for hand control, whichever camera is used.</summary>
public static class HandCamera
{
    /// <summary>Picture size of each camera (calibrations are tied to it).</summary>
    public static Size FrameSize(HandCameraKind kind) => kind == HandCameraKind.Colour ? new Size(1280, 720) : new Size(504, 378);

    /// <summary>Grayscale frames until cancelled or the stream fails (<see cref="IOException"/>: retry). Dispose each frame.</summary>
    /// <exception cref="NotSupportedException">Colour camera without an HEVC decoder on this PC (no point retrying).</exception>
    public static IAsyncEnumerable<EyeFrame> ReadAsync(HandCameraKind kind, OneEndpoints endpoints, CancellationToken cancellationToken) =>
        kind == HandCameraKind.Colour
            ? ReadColourAsync(endpoints, cancellationToken)
            : new XrealEyeCameraSource(new XrealEyeCameraOptions { Endpoints = endpoints }).ReadAsync(cancellationToken);

    /// <summary>
    /// Reads <paramref name="source"/> on its own task (so every frame is still decoded) and yields only the newest frame:
    /// frames that arrive while the reader is busy replace the waiting one and are disposed. Without this, frames queued
    /// up whenever tracking took longer than a frame and the hand lagged 1–2 s behind (user, 2026-12-02).
    /// </summary>
    /// <param name="skipped">Counts the frames that were never yielded (read it with <see cref="Interlocked.Read(ref long)"/>).</param>
    public static async IAsyncEnumerable<EyeFrame> LatestAsync(IAsyncEnumerable<EyeFrame> source, StrongBox<long> skipped, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(skipped);
        var latest = Channel.CreateBounded<EyeFrame>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true },
            dropped =>
            {
                dropped.Dispose();
                Interlocked.Increment(ref skipped.Value);
            });
        using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pump = PumpAsync(source, latest.Writer, pumpCts.Token);
        try
        {
            await foreach (var frame in latest.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return frame;
            }

            await pump.ConfigureAwait(false); // the source failed: rethrow its error
        }
        finally
        {
            await pumpCts.CancelAsync().ConfigureAwait(false);
            try
            {
                await pump.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or NotSupportedException)
            {
                // already reported above, or cancelled on purpose
            }

            while (latest.Reader.TryRead(out var left))
            {
                left.Dispose();
            }
        }
    }

    private static async Task PumpAsync(IAsyncEnumerable<EyeFrame> source, ChannelWriter<EyeFrame> writer, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var frame in source.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (!writer.TryWrite(frame))
                {
                    frame.Dispose(); // reader gone
                }
            }

            writer.TryComplete();
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex); // the reader sees the same error
            throw;
        }
    }

    private static async IAsyncEnumerable<EyeFrame> ReadColourAsync(OneEndpoints endpoints, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using (var decoder = new HevcGrayDecoder())
        {
            var source = new XrealColourCameraSource(new XrealColourCameraOptions { Endpoints = endpoints });
            var decoded = new List<EyeFrame>(2);
            await foreach (var message in source.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    decoder.Decode(message.AccessUnit, message.TimestampNs, (pixels, width, height, stride, timestampNs) =>
                        decoded.Add(new EyeFrame(timestampNs, width, height, stride, pixels)));
                }
                catch (SharpGen.Runtime.SharpGenException ex)
                {
                    throw new IOException($"HEVC decoding failed ({ex.Message}); restarting the camera.", ex); // fresh decoder on reconnect
                }
                foreach (var frame in decoded)
                {
                    yield return frame;
                }

                decoded.Clear();
            }
        }
    }
}
