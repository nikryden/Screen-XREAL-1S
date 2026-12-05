using System.Globalization;
using System.CommandLine;
using System.Diagnostics;
using XrealScreen.Device.XrealOne;

namespace XrealScreen.Cli;

/// <summary>XREAL Eye grayscale feed (camera port 52997), M9 E0. Recordings show the room: keep them out of the repo.</summary>
internal static class CameraCommands
{
    public static Command Create()
    {
        var camera = new Command("camera", "XREAL Eye camera feed (grayscale, 60 fps): snapshot, record, live statistics.");
        camera.Subcommands.Add(CreateSnapshot());
        camera.Subcommands.Add(CreateRecord());
        camera.Subcommands.Add(CreateLive());
        camera.Subcommands.Add(CreateColour());
        return camera;
    }

    private static Option<string> HostOption() => new("--host") { Description = "Glasses IP.", DefaultValueFactory = _ => OneEndpoints.Default.Host };

    private static XrealEyeCameraSource CreateSource(string host) =>
        new(new XrealEyeCameraOptions { Endpoints = OneEndpoints.Default with { Host = host } });

    private static Command CreateSnapshot()
    {
        var output = new Option<string>("--out") { Description = "PNG path (default: Pictures\\XrealScreen\\Eye <time>.png)." };
        var host = HostOption();
        var command = new Command("snapshot", "Save one camera frame as a PNG.") { output, host };
        command.SetAction(async (parse, ct) =>
        {
            string path = parse.GetValue(output) ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "XrealScreen", $"Eye {DateTime.Now:yyyy-MM-dd HHmmss}.png");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await foreach (var frame in CreateSource(parse.GetValue(host)!).ReadAsync(cts.Token).ConfigureAwait(false))
                {
                    using (frame)
                    {
                        GrayPng.Write(path, frame.Width, frame.Height, frame.ToPackedArray());
                        Console.WriteLine($"{frame.Width}x{frame.Height} frame (device {frame.TimestampNs / 1e9:F3} s) → {path}");
                        return 0;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                Console.WriteLine($"No camera frame: {ex.Message}. Is the XREAL Eye attached?");
            }

            return 2;
        });
        return command;
    }

    private static Command CreateRecord()
    {
        var seconds = new Option<double>("--seconds") { Description = "Recording length.", DefaultValueFactory = _ => 10 };
        var output = new Option<string>("--out") { Description = "Output .xrcam path.", Required = true };
        var every = new Option<int>("--every") { Description = "Keep every Nth frame (1 = 60 fps, 2 = 30 fps). ~11 MB/s at 1.", DefaultValueFactory = _ => 2 };
        var note = new Option<string>("--note") { Description = "Free text stored in metadata.", DefaultValueFactory = _ => "" };
        var host = HostOption();
        var command = new Command("record", "Record camera frames to an .xrcam file (shows your surroundings: keep it private).") { seconds, output, every, note, host };
        command.SetAction(async (parse, ct) =>
        {
            string path = parse.GetValue(output)!;
            int keep = Math.Max(1, parse.GetValue(every));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string meta = $"created={DateTime.UtcNow:O} every={keep} machine={Environment.MachineName} note={parse.GetValue(note)}";
            await using var writer = await XrcamWriter.CreateAsync(path, meta, ct).ConfigureAwait(false);
            var source = CreateSource(parse.GetValue(host)!);
            Console.WriteLine($"Recording {parse.GetValue(seconds)} s (every {keep}. frame) → {path}");
            var stats = await RunAsync(source, parse.GetValue(seconds), async (frame, index) =>
            {
                if (index % keep == 0)
                {
                    await writer.WriteAsync(frame, DateTime.UtcNow, ct).ConfigureAwait(false);
                }
            }, ct).ConfigureAwait(false);
            Console.WriteLine($"wrote {writer.FramesWritten} frames");
            return stats.Print(source);
        });
        return command;
    }

    private static Command CreateLive()
    {
        var seconds = new Option<double>("--seconds") { Description = "How long to measure (300 = the E0 five-minute check).", DefaultValueFactory = _ => 10 };
        var host = HostOption();
        var command = new Command("live", "Receive the feed and report frame rate, gaps and brightness once per second.") { seconds, host };
        command.SetAction(async (parse, ct) =>
        {
            var source = CreateSource(parse.GetValue(host)!);
            long lastPrint = 0;
            var sw = Stopwatch.StartNew();
            var stats = await RunAsync(source, parse.GetValue(seconds), (frame, index) =>
            {
                if (sw.ElapsedMilliseconds - lastPrint >= 1000)
                {
                    lastPrint = sw.ElapsedMilliseconds;
                    long sum = 0;
                    foreach (byte b in frame.Pixels)
                    {
                        sum += b;
                    }

                    Console.WriteLine($"  {sw.Elapsed.TotalSeconds,6:F1} s  frames={index + 1,6}  {frame.Width}x{frame.Height}  mean={sum / (double)frame.Pixels.Length,5:F1}");
                }

                return ValueTask.CompletedTask;
            }, ct).ConfigureAwait(false);
            return stats.Print(source);
        });
        return command;
    }

    private sealed class FeedStats
    {
        public long Frames;
        public ulong FirstNs;
        public ulong LastNs;
        public string? Error;

        /// <summary>Device-clock intervals between frames, ms.</summary>
        public List<double> IntervalsMs { get; } = [];

        public int Print(XrealEyeCameraSource source)
        {
            double span = (LastNs - FirstNs) / 1e9;
            double fps = span > 0 ? (Frames - 1) / span : 0;
            // The glasses change the frame rate themselves (60 fps with Gesture Control on, 15 fps off), so a gap is an
            // interval clearly longer than the typical one, not a fixed threshold.
            double median = IntervalsMs.Count > 0 ? IntervalsMs.Order().ElementAt(IntervalsMs.Count / 2) : 0;
            long gaps = IntervalsMs.Count(ms => ms > median * 1.5);
            Console.WriteLine($"framer: {source.Framer.Stats} readerDrops={source.DroppedFrames}");
            Console.WriteLine($"frames={Frames} deviceSpan={span:F1}s fps={fps:F2} typicalInterval={median:F1}ms gaps(>1.5x)={gaps} maxInterval={(IntervalsMs.Count > 0 ? IntervalsMs.Max() : 0):F1}ms");
            if (Error is not null)
            {
                Console.WriteLine($"stream error: {Error}");
            }

            bool ok = Frames > 0 && gaps == 0 && source.DroppedFrames == 0 && Error is null;
            Console.WriteLine(ok ? $"RESULT: OK, no dropped frames at {fps:F0} fps." : Frames == 0 ? "RESULT: no frames. Is the XREAL Eye attached?" : "RESULT: frames were dropped (see gaps).");
            if (ok && fps < 50)
            {
                Console.WriteLine("        The glasses sent fewer than 60 fps: they send 15 fps while their Gesture Control is off.");
            }

            return ok ? 0 : 3;
        }
    }

    private static async Task<FeedStats> RunAsync(XrealEyeCameraSource source, double seconds, Func<EyeFrame, long, ValueTask> onFrame, CancellationToken ct)
    {
        var stats = new FeedStats();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            await foreach (var frame in source.ReadAsync(cts.Token).ConfigureAwait(false))
            {
                using (frame)
                {
                    if (stats.Frames == 0)
                    {
                        stats.FirstNs = frame.TimestampNs;
                    }
                    else
                    {
                        stats.IntervalsMs.Add((frame.TimestampNs - stats.LastNs) / 1e6);
                    }

                    stats.LastNs = frame.TimestampNs;
                    await onFrame(frame, stats.Frames).ConfigureAwait(false);
                    stats.Frames++;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
        catch (IOException ex)
        {
            stats.Error = ex.Message;
        }

        return stats;
    }

    private static Command CreateColour()
    {
        var seconds = new Option<double>("--seconds") { Description = "How long to receive.", DefaultValueFactory = _ => 5 };
        var output = new Option<string?>("--out") { Description = "Save the HEVC stream (Annex-B .hevc; shows your surroundings: keep it private) and <out>.frames.csv (camera time, PC time per message)." };
        var png = new Option<string?>("--png") { Description = "Decode to grayscale (HEVC Video Extensions needed) and save the last picture as PNG (shows your surroundings: keep it private)." };
        var command = new Command("colour", "Colour camera (firmware 2.1.0+): start it over the control port, receive HEVC on 52995, report rate and counters, stop it.") { seconds, output, png };
        command.SetAction(async (parse, ct) =>
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(parse.GetValue(seconds)));
            string? path = parse.GetValue(output);
            string? pngPath = parse.GetValue(png);
            using var decoder = pngPath is null ? null : new XrealScreen.Vision.Video.HevcGrayDecoder();
            byte[]? last = null;
            int lastWidth = 0, lastHeight = 0;
            double decodeMs = 0;
            await using var file = path is null ? null : File.Create(path);
            await using var frames = path is null ? null : new StreamWriter(path + ".frames.csv");
            if (frames is not null)
            {
                await frames.WriteLineAsync("index,camera_ns,counter,utc,bytes").ConfigureAwait(false);
            }
            var source = new XrealColourCameraSource();
            long count = 0, bytes = 0, counterGaps = 0;
            ulong firstTs = 0, lastTs = 0;
            uint? lastCounter = null;
            try
            {
                await foreach (var m in source.ReadAsync(cts.Token).ConfigureAwait(false))
                {
                    if (count == 0)
                    {
                        firstTs = m.TimestampNs;
                        Console.WriteLine($"first message: {m.AccessUnit.Length} bytes, NAL type {(m.AccessUnit[4] >> 1) & 0x3F}, timestamp {m.TimestampNs}, counter {m.Counter}");
                    }

                    counterGaps += lastCounter is { } c && m.Counter != c + 1 && m.Counter != c ? 1 : 0;
                    lastCounter = m.Counter;
                    lastTs = m.TimestampNs;
                    count++;
                    bytes += m.AccessUnit.Length;
                    if (file is not null)
                    {
                        await file.WriteAsync(m.AccessUnit, cts.Token).ConfigureAwait(false);
                        await frames!.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{count - 1},{m.TimestampNs},{m.Counter},{DateTime.UtcNow:O},{m.AccessUnit.Length}")).ConfigureAwait(false);
                    }

                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    decoder?.Decode(m.AccessUnit, m.TimestampNs, (pixels, w, h, stride, _) =>
                    {
                        last = new byte[w * h];
                        for (int y = 0; y < h; y++)
                        {
                            pixels.Slice(y * stride, w).CopyTo(last.AsSpan(y * w));
                        }

                        (lastWidth, lastHeight) = (w, h);
                    });
                    decodeMs += System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }
            catch (IOException ex)
            {
                Console.WriteLine($"Colour camera failed: {ex.Message}");
                return 3;
            }

            double span = (lastTs - firstTs) / 1e9;
            Console.WriteLine($"{count} messages, {bytes / 1e6:F1} MB, camera time {span:F2} s, {(span > 0 ? (count - 1) / span : 0):F1} messages/s, {(span > 0 ? bytes * 8 / span / 1e6 : 0):F1} Mbit/s, counter gaps {counterGaps}, skipped {source.Framer.Skipped}");
            if (decoder is not null)
            {
                Console.WriteLine($"decoded {decoder.Decoded} pictures {lastWidth}×{lastHeight}, {decodeMs / Math.Max(1, count):F1} ms per message");
                if (last is not null)
                {
                    GrayPng.Write(pngPath!, lastWidth, lastHeight, last);
                    Console.WriteLine($"saved {pngPath}");
                }
            }

            return count > 0 ? 0 : 3;
        });
        return command;
    }
}
