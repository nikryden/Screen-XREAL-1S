using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;

namespace XrealScreen.Vision.Hands;

/// <summary>Where the time of the last <see cref="HandTracker.Process"/> call went, milliseconds.</summary>
public readonly record struct HandTiming(double BlurMs, double PalmMs, double LandmarksMs)
{
    public double TotalMs => BlurMs + PalmMs + LandmarksMs;
}

public sealed record HandTrackerOptions
{
    /// <summary>Folder with <c>palm.onnx</c> and <c>landmarks.onnx</c> (made by <c>tools/Convert-HandModels.ps1</c>).</summary>
    public required string ModelDirectory { get; init; }

    /// <summary>Palm detector score needed to start tracking (MediaPipe default 0.5).</summary>
    public float MinPalmScore { get; init; } = 0.5f;

    /// <summary>Landmark presence needed to keep tracking; 0.3 measured best on the Eye at 15 fps (2026-10-31).</summary>
    public float MinPresence { get; init; } = 0.3f;

    /// <summary>
    /// A hand followed for a few frames is kept down to this presence for up to <see cref="MaxWeakFrames"/> frames in a
    /// row (marked <see cref="HandResult.Weak"/>): a hand turned on its side scores low, and once dropped the palm
    /// detector only finds it again when it is flat (user, 2026-12-02: "I need to open my hand").
    /// </summary>
    public float KeepPresence { get; init; } = 0.05f;

    /// <summary>Weak frames in a row before the hand is dropped (30 = 1 s at 30 fps; 0.5 s still lost a hand turned on its side, user 2026-12-03).</summary>
    public int MaxWeakFrames { get; init; } = 30;

    /// <summary>
    /// Part of the hand's last movement added to its region for the next frame, so a fast hand stays inside the region
    /// (0 = MediaPipe's behaviour; user 2026-12-03: fast moves still lost the hand now and then).
    /// </summary>
    public float RegionLead { get; init; } = 0.5f;

    /// <summary>Smooth the returned landmarks with a One Euro filter (tracking itself uses the raw landmarks).</summary>
    public bool Smooth { get; init; } = true;

    public float SmoothMinCutoffHz { get; init; } = 1.5f;

    public float SmoothBeta { get; init; } = 0.02f;

    /// <summary>Hands to follow at the start, 1 or 2 (<see cref="HandTracker.MaxHands"/> can change it later).</summary>
    public int MaxHands { get; init; } = 1;

    /// <summary>
    /// While fewer than the wanted hands are tracked, look for another one every this many frames on the CPU (the palm
    /// detector costs about one landmark run there). On the graphics card it looks every frame (~1–2 ms).
    /// </summary>
    public int SearchInterval { get; init; } = 3;

    /// <summary>
    /// Run the models on the graphics card (DirectML) when one is usable; otherwise, or when false, on the CPU. Measured
    /// 2026-12-02 (RTX 5060 Ti vs i5-12400F, 2 threads): palm 8.0 → 0.9 ms, landmarks 4.6 → 0.7 ms, CPU time per
    /// landmark run 10.5 → 0.3 ms; outputs equal to 1e-4 px.
    /// </summary>
    public bool UseGpu { get; init; } = true;

    /// <summary>CPU threads per model run (CPU only); 1–2 keeps the rest of the PC responsive.</summary>
    public int Threads { get; init; } = 2;
}

/// <summary>
/// Hand tracker on 8-bit grayscale camera frames (ADR-0016): blur → palm detection (only while fewer than
/// <see cref="MaxHands"/> hands are tracked) → 21 landmarks in each hand region → regions for the next frame.
/// Follows one hand unless <see cref="MaxHands"/> is raised. Not thread-safe: one caller at a time.
/// </summary>
public sealed class HandTracker : IDisposable
{
    public const string PalmModelFile = "palm.onnx";
    public const string LandmarkModelFile = "landmarks.onnx";
    private const int LandmarkInputSize = 224;
    private const float HandednessSmoothing = 0.3f;
    private const int EstablishedFrames = 3;

    private readonly HandTrackerOptions _options;
    private readonly InferenceSession _palm;
    private readonly InferenceSession _landmarks;
    private readonly RunOptions _runOptions = new();
    private readonly float[] _palmInput = new float[PalmDecoder.InputSize * PalmDecoder.InputSize * 3];
    private readonly float[] _landmarkInput = new float[LandmarkInputSize * LandmarkInputSize * 3];
    private readonly List<Track> _tracks = [];
    private float[] _blurred = [];
    private int _framesSinceSearch;
    private int _nextTrackId = 1;
    private int _maxHands = 1;

    public HandTracker(HandTrackerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        string palmPath = ModelPath(options.ModelDirectory, PalmModelFile);
        string landmarkPath = ModelPath(options.ModelDirectory, LandmarkModelFile);
        if (options.UseGpu && TryCreateGpu(palmPath, landmarkPath) is { } gpu)
        {
            (_palm, _landmarks) = gpu;
            OnGpu = true;
        }
        else
        {
            using var sessionOptions = new SessionOptions { IntraOpNumThreads = options.Threads, InterOpNumThreads = 1 };
            _palm = new InferenceSession(palmPath, sessionOptions);
            _landmarks = new InferenceSession(landmarkPath, sessionOptions);
        }

        MaxHands = options.MaxHands;
    }

    /// <summary>True when the models run on the graphics card.</summary>
    public bool OnGpu { get; }

    /// <summary>Why the graphics card is not used, when <see cref="HandTrackerOptions.UseGpu"/> was asked for (null otherwise).</summary>
    public string? GpuError { get; private set; }

    private (InferenceSession Palm, InferenceSession Landmarks)? TryCreateGpu(string palmPath, string landmarkPath)
    {
        InferenceSession? palm = null;
        try
        {
            // DirectML needs sequential execution and no memory pattern (ONNX Runtime DirectML docs)
            using var gpuOptions = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
            gpuOptions.AppendExecutionProvider_DML(0);
            palm = new InferenceSession(palmPath, gpuOptions);
            return (palm, new InferenceSession(landmarkPath, gpuOptions));
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException)
        {
            palm?.Dispose();
            GpuError = ex.Message; // no DirectX 12 graphics card or driver: the CPU does the work
            return null;
        }
    }

    /// <summary>True when both model files exist in <paramref name="directory"/>.</summary>
    public static bool ModelsExist(string directory) =>
        File.Exists(Path.Combine(directory, PalmModelFile)) && File.Exists(Path.Combine(directory, LandmarkModelFile));

    /// <summary>How many hands to follow, 1 or 2; may change between frames (lowering it drops the newest hands).</summary>
    public int MaxHands
    {
        get => _maxHands;
        set
        {
            _maxHands = Math.Clamp(value, 1, 2);
            if (_tracks.Count > _maxHands)
            {
                _tracks.RemoveRange(_maxHands, _tracks.Count - _maxHands);
            }
        }
    }

    /// <summary>Time split of the last frame.</summary>
    public HandTiming LastTiming { get; private set; }

    /// <summary>Palm detector runs since creation (each one costs about as much as a landmark run).</summary>
    public int PalmRuns { get; private set; }

    /// <summary>Tracks the hands in one frame; returns the first (longest-tracked) hand, or null when no hand is found.</summary>
    public HandResult? Process(ReadOnlySpan<byte> pixels, int width, int height, int stride, ulong timestampNs) =>
        ProcessHands(pixels, width, height, stride, timestampNs) is [var first, ..] ? first : null;

    /// <summary>
    /// Tracks up to <see cref="MaxHands"/> hands in one frame. The list is in tracking order: the hand followed longest
    /// comes first and keeps its <see cref="HandResult.TrackId"/> while it stays in view.
    /// </summary>
    public IReadOnlyList<HandResult> ProcessHands(ReadOnlySpan<byte> pixels, int width, int height, int stride, ulong timestampNs)
    {
        if (_blurred.Length != width * height)
        {
            _blurred = new float[width * height];
        }

        long t0 = Stopwatch.GetTimestamp();
        ImageOps.Blur3x3(pixels, width, height, stride, _blurred);
        double blurMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        double palmMs = 0;

        // look for hands every frame while none is tracked, otherwise every few frames for one more
        _framesSinceSearch++;
        int searchInterval = OnGpu ? 1 : _options.SearchInterval;
        if (_tracks.Count == 0 || (_tracks.Count < _maxHands && _framesSinceSearch >= searchInterval))
        {
            _framesSinceSearch = 0;
            long t1 = Stopwatch.GetTimestamp();
            foreach (var region in DetectPalms(width, height, _maxHands))
            {
                if (_tracks.Count < _maxHands && !_tracks.Exists(t => HandRoi.SameHand(t.Region, region)))
                {
                    _tracks.Add(new Track(region, _nextTrackId++, _options));
                }
            }

            palmMs = Stopwatch.GetElapsedTime(t1).TotalMilliseconds;
        }

        long t2 = Stopwatch.GetTimestamp();
        var results = new List<HandResult>(_tracks.Count);
        for (int i = 0; i < _tracks.Count; i++)
        {
            var track = _tracks[i];
            var (raw, presence, handedness) = RunLandmarks(width, height, track.Region);
            bool strong = presence >= _options.MinPresence;
            bool keepWeak = track.Frames >= EstablishedFrames && presence >= _options.KeepPresence && track.WeakFrames < _options.MaxWeakFrames;
            RotatedRect? next = strong || keepWeak ? HandRoi.FromLandmarks(raw) : null;

            // a hand that is lost, or that a longer-tracked hand's region has landed on, stops being tracked
            if (next is not { } nextRegion || IsTrackedEarlier(i, nextRegion))
            {
                _tracks.RemoveAt(i--);
                continue;
            }

            track.Handedness = track.Frames == 0 ? handedness : track.Handedness + HandednessSmoothing * (handedness - track.Handedness);
            var region = track.Region;
            bool fromDetection = track.Frames == 0;
            track.Frames++;
            track.WeakFrames = strong ? 0 : track.WeakFrames + 1;
            track.Region = strong ? Lead(track, nextRegion) : nextRegion;
            results.Add(new HandResult(_options.Smooth ? track.Smooth(raw, timestampNs) : raw, presence, track.Handedness, region, fromDetection, timestampNs)
            {
                TrackId = track.Id,
                Weak = !strong,
            });
        }

        LastTiming = new HandTiming(blurMs, palmMs, Stopwatch.GetElapsedTime(t2).TotalMilliseconds);
        return results;
    }

    /// <summary>
    /// Moves the next region on by <see cref="HandTrackerOptions.RegionLead"/> of the hand's last movement (at most a
    /// quarter region), so a fast hand is still inside it in the next frame.
    /// </summary>
    private RotatedRect Lead(Track track, RotatedRect next)
    {
        var last = track.LastCenter;
        track.LastCenter = (next.CenterX, next.CenterY);
        return Lead(next, last, _options.RegionLead);
    }

    internal static RotatedRect Lead(RotatedRect next, (float X, float Y)? previousCenter, float lead)
    {
        if (previousCenter is not { } previous || lead <= 0)
        {
            return next;
        }

        float dx = (next.CenterX - previous.X) * lead, dy = (next.CenterY - previous.Y) * lead;
        float max = next.Size / 4, length = MathF.Sqrt(dx * dx + dy * dy);
        if (length > max)
        {
            dx *= max / length;
            dy *= max / length;
        }

        return next with { CenterX = next.CenterX + dx, CenterY = next.CenterY + dy };
    }

    /// <summary>Forgets the tracked hands (next frame runs the palm detector).</summary>
    public void Reset() => _tracks.Clear();

    private bool IsTrackedEarlier(int index, RotatedRect region)
    {
        for (int j = 0; j < index; j++)
        {
            if (HandRoi.SameHand(_tracks[j].Region, region))
            {
                return true;
            }
        }

        return false;
    }

    private List<RotatedRect> DetectPalms(int width, int height, int maxCount)
    {
        PalmRuns++;
        var letterbox = HandRoi.Letterbox(width, height);
        ImageOps.SampleToTensor(_blurred, width, height, letterbox, PalmDecoder.InputSize, _palmInput);
        using var input = OrtValue.CreateTensorValueFromMemory(_palmInput, [1, PalmDecoder.InputSize, PalmDecoder.InputSize, 3]);
        using var outputs = _palm.Run(_runOptions, [_palm.InputNames[0]], [input], _palm.OutputNames);
        // outputs: regressors [1, 2016, 18], score logits [1, 2016, 1]
        var palms = PalmDecoder.DecodeAll(outputs[0].GetTensorDataAsSpan<float>(), outputs[1].GetTensorDataAsSpan<float>(), _options.MinPalmScore, maxCount);
        return [.. palms.Select(p => HandRoi.FromPalm(p, letterbox))];
    }

    private (HandPoint[] Landmarks, float Presence, float Handedness) RunLandmarks(int width, int height, RotatedRect region)
    {
        ImageOps.SampleToTensor(_blurred, width, height, region, LandmarkInputSize, _landmarkInput);
        using var input = OrtValue.CreateTensorValueFromMemory(_landmarkInput, [1, LandmarkInputSize, LandmarkInputSize, 3]);
        using var outputs = _landmarks.Run(_runOptions, [_landmarks.InputNames[0]], [input], _landmarks.OutputNames);
        // outputs: landmarks [1, 63] in crop pixels, presence [1, 1] (probability), handedness [1, 1], world landmarks [1, 63]
        var points = outputs[0].GetTensorDataAsSpan<float>();
        float presence = outputs[1].GetTensorDataAsSpan<float>()[0];
        float handedness = outputs[2].GetTensorDataAsSpan<float>()[0];
        var landmarks = new HandPoint[HandJoint.Count];
        for (int j = 0; j < HandJoint.Count; j++)
        {
            var (x, y) = region.ToImage(points[j * 3] / LandmarkInputSize, points[j * 3 + 1] / LandmarkInputSize);
            landmarks[j] = new HandPoint(x, y, points[j * 3 + 2] / LandmarkInputSize * region.Size);
        }

        return (landmarks, presence, handedness);
    }

    /// <summary>One followed hand: its region for the next frame and its own smoothing filters.</summary>
    private sealed class Track(RotatedRect region, int id, HandTrackerOptions options)
    {
        private readonly OneEuroFilter[] _filters =
            [.. Enumerable.Range(0, HandJoint.Count * 2).Select(_ => new OneEuroFilter(options.SmoothMinCutoffHz, options.SmoothBeta))];

        public RotatedRect Region { get; set; } = region;

        /// <summary>Centre of the last region found from confident landmarks (before the lead was added).</summary>
        public (float X, float Y)? LastCenter { get; set; }

        public int Id { get; } = id;

        public int Frames { get; set; }

        public float Handedness { get; set; }

        public int WeakFrames { get; set; }

        public HandPoint[] Smooth(HandPoint[] raw, ulong timestampNs)
        {
            double t = timestampNs / 1e9;
            var smoothed = new HandPoint[raw.Length];
            for (int j = 0; j < raw.Length; j++)
            {
                smoothed[j] = new HandPoint(_filters[2 * j].Filter(raw[j].X, t), _filters[2 * j + 1].Filter(raw[j].Y, t), raw[j].Z);
            }

            return smoothed;
        }
    }

    private static string ModelPath(string directory, string file)
    {
        string path = Path.Combine(directory, file);
        return File.Exists(path) ? path : throw new FileNotFoundException($"Hand model missing: {path}. Run tools/Convert-HandModels.ps1.", path);
    }

    public void Dispose()
    {
        _palm.Dispose();
        _landmarks.Dispose();
        _runOptions.Dispose();
    }
}
