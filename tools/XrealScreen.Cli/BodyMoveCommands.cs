using System.CommandLine;
using System.Globalization;
using XrealScreen.Core.Gaming;
using XrealScreen.Core.Tracking;
using XrealScreen.Device.XrealOne;

namespace XrealScreen.Cli;

/// <summary><c>xrs imu moves</c>: replays a raw recording through the tracker and the body-move detector (M10 G2).</summary>
internal static class BodyMoveCommands
{
    private static readonly Dictionary<string, BodyMove> Expected = new(StringComparer.Ordinal)
    {
        ["step_forward"] = BodyMove.StepForward, ["step_back"] = BodyMove.StepBack,
        ["step_left"] = BodyMove.StepLeft, ["step_right"] = BodyMove.StepRight,
        ["lean_forward"] = BodyMove.StepForward, ["lean_back"] = BodyMove.StepBack,
        ["lean_left"] = BodyMove.StepLeft, ["lean_right"] = BodyMove.StepRight,
        ["crouch"] = BodyMove.Crouch, ["stand_up"] = BodyMove.StandUp,
    };

    public static Command Create()
    {
        var input = new Argument<string>("xrcap") { Description = "Raw recording; labels from <name>.labels.csv next to it (tools/Record-ImuMoves.ps1)." };
        var sign = new Option<float>("--sign") { DefaultValueFactory = _ => new BodyMoveSettings().AccelSign };
        var start = new Option<float>("--start") { Description = "Start acceleration, m/s².", DefaultValueFactory = _ => new BodyMoveSettings().StartAccel };
        var minStep = new Option<float>("--min-step") { Description = "Metres.", DefaultValueFactory = _ => new BodyMoveSettings().MinStep };
        var maxTilt = new Option<float>("--max-tilt") { Description = "°/s.", DefaultValueFactory = _ => new BodyMoveSettings().MaxTiltDps };
        var minSec = new Option<float>("--min-seconds") { DefaultValueFactory = _ => new BodyMoveSettings().MinSeconds };
        var stepSec = new Option<float>("--step-seconds") { Description = "Longest capture of a step.", DefaultValueFactory = _ => new BodyMoveSettings().StepMaxSeconds };
        var maxSec = new Option<float>("--max-seconds") { DefaultValueFactory = _ => new BodyMoveSettings().MaxSeconds };
        var restAccel = new Option<float>("--rest-accel") { DefaultValueFactory = _ => new BodyMoveSettings().RestAccel };
        var restSec = new Option<float>("--rest-seconds") { DefaultValueFactory = _ => new BodyMoveSettings().RestSeconds };
        var maxTurn = new Option<float>("--max-turn") { Description = "°/s.", DefaultValueFactory = _ => new BodyMoveSettings().MaxTurnDps };
        var verbose = new Option<bool>("--events") { Description = "Print every event." };
        var cut = new Option<string?>("--cut") { Description = "Also write the samples from --from for --seconds to this .xrimu (test fixture)." };
        var from = new Option<string?>("--from") { Description = "UTC time of day, e.g. 13:55:50." };
        var seconds = new Option<double>("--seconds") { DefaultValueFactory = _ => 20 };
        var command = new Command("moves", "Replay a recording through the body-move detector (steps, crouch, walk in place) and score it against its labels.")
        {
            input, sign, start, minStep, maxTilt, maxTurn, minSec, maxSec, stepSec, restAccel, restSec, verbose, cut, from, seconds,
        };
        command.SetAction(async (parse, ct) =>
        {
            var settings = new BodyMoveSettings
            {
                AccelSign = parse.GetValue(sign),
                StartAccel = parse.GetValue(start),
                MinStep = parse.GetValue(minStep),
                MaxTiltDps = parse.GetValue(maxTilt),
                MaxTurnDps = parse.GetValue(maxTurn),
                MinSeconds = parse.GetValue(minSec),
                MaxSeconds = parse.GetValue(maxSec),
                StepMaxSeconds = parse.GetValue(stepSec),
                RestAccel = parse.GetValue(restAccel),
                RestSeconds = parse.GetValue(restSec),
            };
            string path = parse.GetValue(input)!;
            var result = await ReplayAsync(path, settings, ct).ConfigureAwait(false);
            if (parse.GetValue(cut) is { } cutPath && parse.GetValue(from) is { } fromText)
            {
                var day = result.Events.Count > 0 ? result.Events[0].Utc.Date : DateTime.UtcNow.Date;
                var t0 = day + TimeSpan.Parse(fromText, CultureInfo.InvariantCulture);
                var t1 = t0.AddSeconds(parse.GetValue(seconds));
                var meta = new Dictionary<string, string> { ["source"] = Path.GetFileName(path), ["from"] = t0.ToString("O", CultureInfo.InvariantCulture), ["seconds"] = parse.GetValue(seconds).ToString(CultureInfo.InvariantCulture) };
                await Core.Recording.XrimuFile.WriteAsync(cutPath, result.Samples_.Where(x => x.Utc >= t0 && x.Utc < t1).Select(x => x.Sample).ToAsyncEnumerable(), meta, ct).ConfigureAwait(false);
                foreach (var e in result.Events.Where(e => e.Utc >= t0 && e.Utc < t1))
                {
                    Console.WriteLine($"in cut: {e.Utc:HH:mm:ss.fff} {e.Event.Move}");
                }
            }

            string labelsPath = Path.ChangeExtension(path, null) + ".labels.csv";
            if (parse.GetValue(verbose))
            {
                foreach (var e in result.Events)
                {
                    Console.WriteLine($"{e.Utc:HH:mm:ss.fff} {e.Event.Move,-12} fwd {e.Event.Forward:+0.00;-0.00} left {e.Event.Left:+0.00;-0.00} up {e.Event.Up:+0.00;-0.00} tilt {e.Event.MaxTiltDps:0}");
                }
            }

            Console.WriteLine($"{result.Samples} samples, {result.Events.Count} moves, {result.Rejected} rejected as nods/looks; decision after {(result.Events.Count > 0 ? result.Events.Average(e => e.Event.Seconds) : 0):0.00} s on average (max {(result.Events.Count > 0 ? result.Events.Max(e => e.Event.Seconds) : 0):0.00})");
            if (File.Exists(labelsPath))
            {
                Score(result, ReadLabels(labelsPath));
            }

            return 0;
        });
        return command;
    }

    private sealed record Replay(long Samples, int Rejected, List<(DateTime Utc, BodyMoveEvent Event)> Events, List<(DateTime Utc, float Bounce, float Roll)> Trace, List<(DateTime Utc, Core.Tracking.ImuSample Sample)> Samples_);

    private static async Task<Replay> ReplayAsync(string path, BodyMoveSettings settings, CancellationToken ct)
    {
        var tracker = new HeadTracker();
        var detector = new BodyMoveDetector(settings);
        var framer = new OneReportFramer();
        var options = new XrealOneImuOptions();
        var events = new List<(DateTime, BodyMoveEvent)>();
        var trace = new List<(DateTime, float, float)>();
        var all = new List<(DateTime, ImuSample)>();
        long samples = 0;
        await foreach (var chunk in XrcapReader.ReadAsync(path, ct).ConfigureAwait(false))
        {
            framer.Append(chunk.Data, report =>
            {
                if (report.Type != OneReportType.Imu)
                {
                    return;
                }

                var sample = XrealOneImuSource.ToSample(report, options);
                all.Add((chunk.ReceivedUtc, sample));
                var pose = tracker.Update(sample);
                if (detector.Update(sample, pose) is { } e)
                {
                    events.Add((chunk.ReceivedUtc, e));
                }

                if (samples++ % 50 == 0)
                {
                    trace.Add((chunk.ReceivedUtc, detector.WalkInPlaceRms, pose.RollDegrees));
                }
            });
        }

        return new Replay(samples, detector.Rejected, events, trace, all);
    }

    private static List<(DateTime Utc, string Label, double Seconds)> ReadLabels(string path) =>
        [.. File.ReadLines(path).Skip(1).Select(l => l.Split(','))
            .Select(p => (DateTime.Parse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime(), p[1], double.Parse(p[3], CultureInfo.InvariantCulture)))];

    private static void Score(Replay result, List<(DateTime Utc, string Label, double Seconds)> labels)
    {
        var right = new Dictionary<string, int>(StringComparer.Ordinal);
        var count = new Dictionary<string, int>(StringComparer.Ordinal);
        var other = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var bounce = new Dictionary<string, List<float>>(StringComparer.Ordinal);
        var roll = new Dictionary<string, List<float>>(StringComparer.Ordinal);
        foreach (var (t0, label, seconds) in labels)
        {
            var t1 = t0.AddSeconds(seconds);
            var got = result.Events.Where(e => e.Utc >= t0 && e.Utc < t1).Select(e => e.Event.Move).ToList();
            count[label] = count.GetValueOrDefault(label) + 1;
            bool hit = Expected.TryGetValue(label, out var want) && got.Remove(want);
            right[label] = right.GetValueOrDefault(label) + (hit ? 1 : 0);
            if (got.Count > 0)
            {
                (other.TryGetValue(label, out var list) ? list : other[label] = []).AddRange(got.Select(m => m.ToString()));
            }

            var window = result.Trace.Where(x => x.Utc >= t0.AddSeconds(0.5) && x.Utc < t1).ToList();
            if (window.Count > 0)
            {
                (bounce.TryGetValue(label, out var b) ? b : bounce[label] = []).Add(window.Max(x => x.Bounce));
                float r0 = window[0].Roll;
                (roll.TryGetValue(label, out var r) ? r : roll[label] = []).Add(window.Max(x => MathF.Abs(x.Roll - r0)));
            }
        }

        Console.WriteLine($"{"label",-20} right  extra moves (wrong or unwanted)            max bounce  max roll change");
        foreach (var label in count.Keys)
        {
            string ok = Expected.ContainsKey(label) ? $"{right[label],2}/{count[label],-2}" : "  -  ";
            string extra = other.TryGetValue(label, out var list)
                ? string.Join(" ", list.GroupBy(m => m, StringComparer.Ordinal).Select(g => $"{g.Key}×{g.Count()}"))
                : "";
            string b = bounce.TryGetValue(label, out var bl) ? $"{bl.Average(),5:0.00}" : "    -";
            string r = roll.TryGetValue(label, out var rl) ? $"{rl.Average(),5:0}°" : "    -";
            Console.WriteLine($"{label,-20} {ok}  {extra,-42} {b}       {r}");
        }
    }
}
