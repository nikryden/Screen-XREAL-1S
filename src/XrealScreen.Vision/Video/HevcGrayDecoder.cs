using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace XrealScreen.Vision.Video;

/// <summary>A decoded picture's luma (Y) plane: an 8-bit grayscale image, valid only during the callback.</summary>
public delegate void GrayFrameHandler(ReadOnlySpan<byte> pixels, int width, int height, int stride, ulong timestampNs);

/// <summary>
/// Decodes an HEVC (H.265) Annex-B stream to grayscale with the Windows Media Foundation HEVC decoder (the
/// "HEVC Video Extensions" from the Microsoft Store must be installed). Used for the XREAL Eye colour camera
/// (1280×720, 30 fps): only the luma plane of the NV12 output is kept, which is what hand tracking needs.
/// Not thread-safe: call <see cref="Decode"/> from one thread.
/// </summary>
public sealed unsafe class HevcGrayDecoder : IDisposable
{
    private const uint SyncMft = 0x1, LocalMft = 0x4, SortAndFilter = 0x40;
    private const int NotAccepting = unchecked((int)0xC00D36B5);
    private const int NeedMoreInput = unchecked((int)0xC00D6D72);
    private const int StreamChange = unchecked((int)0xC00D6D61);
    private const int ProvidesSamples = 0x100;
    private static readonly Guid Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");
    private static int s_started;

    private readonly IMFTransform _decoder;
    private int _width;
    private int _height;
    private int _stride;
    private int _outputSize;
    private bool _providesSamples;
    private bool _disposed;

    /// <exception cref="NotSupportedException">No HEVC decoder is installed.</exception>
    public HevcGrayDecoder(int width = 1280, int height = 720)
    {
        if (Interlocked.Exchange(ref s_started, 1) == 0)
        {
            MediaFactory.MFStartup();
        }

        _decoder = CreateDecoder() ?? throw new NotSupportedException(
            "No HEVC video decoder found. Install \"HEVC Video Extensions\" from the Microsoft Store.");
        using (var input = MediaFactory.MFCreateMediaType())
        {
            input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            input.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Hevc);
            input.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)(uint)width << 32) | (uint)height);
            _decoder.SetInputType(0, input, 0);
        }

        SelectNv12Output();
        _decoder.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
        _decoder.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
    }

    /// <summary>Pictures decoded so far.</summary>
    public long Decoded { get; private set; }

    /// <summary>True when a decoder can be created on this PC.</summary>
    public static bool IsAvailable()
    {
        try
        {
            using var decoder = new HevcGrayDecoder();
            return true;
        }
        catch (Exception ex) when (ex is NotSupportedException or COMException or SharpGen.Runtime.SharpGenException)
        {
            return false;
        }
    }

    /// <summary>Decodes one access unit (Annex-B, starting with 00 00 00 01); calls <paramref name="onFrame"/> for each finished picture.</summary>
    public void Decode(ReadOnlySpan<byte> accessUnit, ulong timestampNs, GrayFrameHandler onFrame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(onFrame);
        using var sample = CreateSample(accessUnit, timestampNs);
        try
        {
            _decoder.ProcessInput(0, sample, 0);
        }
        catch (SharpGen.Runtime.SharpGenException ex) when (ex.ResultCode.Code == NotAccepting)
        {
            Drain(onFrame);
            _decoder.ProcessInput(0, sample, 0);
        }

        Drain(onFrame);
    }

    /// <summary>MFT_OUTPUT_DATA_BUFFER, marshalled by hand (see <see cref="ProcessOutput"/>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOutputBuffer
    {
        public uint StreamId;
        public IntPtr Sample;
        public uint Status;
        public IntPtr Events;
    }

    private void Drain(GrayFrameHandler onFrame)
    {
        while (true)
        {
            IMFSample? ours = _providesSamples ? null : CreateOutputSample();
            var buffer = new NativeOutputBuffer { Sample = ours?.NativePointer ?? IntPtr.Zero };
            int hr = ProcessOutput(ref buffer);
            if (buffer.Events != IntPtr.Zero)
            {
                Marshal.Release(buffer.Events);
            }

            // exactly one owner per sample: ours (we created it) or one the decoder handed us with its own reference
            IMFSample? theirs = buffer.Sample != IntPtr.Zero && buffer.Sample != ours?.NativePointer ? new IMFSample(buffer.Sample) : null;
            try
            {
                if (hr == NeedMoreInput)
                {
                    return;
                }

                if (hr == StreamChange)
                {
                    SelectNv12Output();
                    continue;
                }

                Marshal.ThrowExceptionForHR(hr);
                if ((theirs ?? ours) is { } decoded)
                {
                    Emit(decoded, onFrame);
                }
            }
            finally
            {
                theirs?.Dispose();
                ours?.Dispose();
            }
        }
    }

    /// <summary>
    /// IMFTransform::ProcessOutput through the vtable (slot 25). Vortice's OutputDataBuffer wraps the returned sample
    /// in a second managed object without its own reference, so disposing both released it twice and crashed the
    /// runtime (ExecutionEngineException, user 2026-11-28).
    /// </summary>
    private int ProcessOutput(ref NativeOutputBuffer buffer)
    {
        IntPtr self = _decoder.NativePointer;
        var vtable = *(IntPtr**)self;
        var call = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, NativeOutputBuffer*, uint*, int>)vtable[25];
        uint status;
        fixed (NativeOutputBuffer* p = &buffer)
        {
            return call(self, 0, 1, p, &status);
        }
    }

    private void Emit(IMFSample sample, GrayFrameHandler onFrame)
    {
        ulong timestampNs = (ulong)Math.Max(0, sample.SampleTime) * 100;
        using var contiguous = sample.ConvertToContiguousBuffer();
        contiguous.Lock(out IntPtr data, out _, out int length);
        try
        {
            int needed = _stride * _height;
            if (length >= needed)
            {
                Decoded++;
                onFrame(new ReadOnlySpan<byte>((void*)data, needed), _width, _height, _stride, timestampNs);
            }
        }
        finally
        {
            contiguous.Unlock();
        }
    }

    private static IMFSample CreateSample(ReadOnlySpan<byte> data, ulong timestampNs)
    {
        var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out IntPtr target, out _, out _);
        data.CopyTo(new Span<byte>((void*)target, data.Length));
        buffer.Unlock();
        buffer.CurrentLength = data.Length;
        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        buffer.Dispose();
        sample.SampleTime = (long)(timestampNs / 100);
        return sample;
    }

    private IMFSample CreateOutputSample()
    {
        var buffer = MediaFactory.MFCreateMemoryBuffer(_outputSize);
        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        buffer.Dispose();
        return sample;
    }

    private void SelectNv12Output()
    {
        for (int i = 0; ; i++)
        {
            IMFMediaType type;
            try
            {
                type = _decoder.GetOutputAvailableType(0, i);
            }
            catch (SharpGen.Runtime.SharpGenException)
            {
                throw new NotSupportedException("The HEVC decoder offers no NV12 output.");
            }

            using (type)
            {
                if (type.GetGUID(MediaTypeAttributeKeys.Subtype) != Nv12)
                {
                    continue;
                }

                _decoder.SetOutputType(0, type, 0);
                ulong size = type.GetUInt64(MediaTypeAttributeKeys.FrameSize);
                _width = (int)(size >> 32);
                _height = (int)(size & 0xFFFF_FFFF);
                _stride = _width;
                try
                {
                    _stride = Math.Abs((int)type.GetUInt32(MediaTypeAttributeKeys.DefaultStride));
                }
                catch (SharpGen.Runtime.SharpGenException)
                {
                    // no stride attribute: tightly packed
                }

                var info = _decoder.GetOutputStreamInfo(0);
                _providesSamples = (info.Flags & ProvidesSamples) != 0;
                _outputSize = Math.Max(info.Size, (_stride * _height * 3) / 2);
                return;
            }
        }
    }

    private static IMFTransform? CreateDecoder()
    {
        var input = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.Hevc };
        MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoDecoder, SyncMft | LocalMft | SortAndFilter, input, null, out IntPtr array, out uint count);
        if (array == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            IMFTransform? found = null;
            for (int i = 0; i < count; i++)
            {
                using var activate = new IMFActivate(Marshal.ReadIntPtr(array, i * IntPtr.Size));
                if (found is null)
                {
                    activate.ActivateObject(typeof(IMFTransform).GUID, out IMFTransform? transform).CheckError();
                    found = transform;
                }
            }

            return found;
        }
        finally
        {
            Marshal.FreeCoTaskMem(array);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _decoder.Dispose();
    }
}
