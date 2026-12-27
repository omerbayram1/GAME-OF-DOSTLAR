using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SharpAvi.Codecs;
using SharpAvi.Output;

namespace GameLoopPerformance;

public sealed record RecordingTarget(
    string Name,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsWindow);

public sealed record RecordingQuality(
    string Name,
    int FramesPerSecond,
    int MaximumWidth,
    int MaximumHeight,
    int JpegQuality);

public sealed record RecordingOptions(
    RecordingTarget Target,
    RecordingQuality Quality,
    bool RecordSystemAudio,
    bool RecordMicrophone,
    double SystemAudioLevel,
    double MicrophoneLevel,
    string OutputPath);

public sealed class ScreenRecordingService : IDisposable
{
    private readonly ConcurrentQueue<Exception> _audioErrors = new();
    private readonly RecordingMixer _mixer = new();
    private CancellationTokenSource? _captureCancellation;
    private Task? _captureTask;
    private WasapiLoopbackCapture? _loopbackCapture;
    private WasapiCapture? _microphoneCapture;
    private string? _outputPath;
    private bool _disposed;

    public bool IsRecording { get; private set; }

    public static IReadOnlyList<RecordingTarget> GetTargets()
    {
        var targets = new List<RecordingTarget>();
        var monitorIndex = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr _, IntPtr __, ref Rect rect, IntPtr ___) =>
        {
            monitorIndex++;
            targets.Add(new RecordingTarget(
                monitorIndex == 1 ? $"Birincil/monitor {monitorIndex}" : $"Monitor {monitorIndex}",
                rect.Left,
                rect.Top,
                rect.Right - rect.Left,
                rect.Bottom - rect.Top,
                false));
            return true;
        }, IntPtr.Zero);

        var windows = new List<RecordingTarget>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle))
            {
                return true;
            }

            var length = GetWindowTextLength(handle);
            if (length <= 0)
            {
                return true;
            }

            var text = new string('\0', length + 1);
            GetWindowText(handle, text, text.Length);
            var title = text.TrimEnd('\0');
            if (string.IsNullOrWhiteSpace(title) || !GetWindowRect(handle, out var rect))
            {
                return true;
            }

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width >= 320 && height >= 240)
            {
                windows.Add(new RecordingTarget(title, rect.Left, rect.Top, width, height, true));
            }

            return true;
        }, IntPtr.Zero);

        targets.AddRange(windows
            .DistinctBy(static target => target.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static target => target.Name, StringComparer.OrdinalIgnoreCase));
        return targets;
    }

    public static IReadOnlyList<RecordingQuality> Qualities { get; } =
    [
        new("Ekonomik · 15 FPS · 720p", 15, 1280, 720, 55),
        new("Dengeli · 30 FPS · 1080p", 30, 1920, 1080, 75),
        new("Yüksek · 30 FPS · Orijinal", 30, 7680, 4320, 90)
    ];

    public void Start(RecordingOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRecording)
        {
            throw new InvalidOperationException("Ekran kaydı zaten çalışıyor.");
        }

        if (options.Target.Width <= 0 || options.Target.Height <= 0)
        {
            throw new ArgumentException("Geçersiz kayıt alanı.");
        }

        var directory = Path.GetDirectoryName(options.OutputPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(options.OutputPath))
        {
            throw new IOException("Aynı kayıt dosyası zaten mevcut.");
        }

        _captureCancellation = new CancellationTokenSource();
        try
        {
            StartAudio(options);
            _outputPath = options.OutputPath;
            _captureTask = Task.Run(() => CaptureAsync(options, _captureCancellation.Token));
            IsRecording = true;
        }
        catch
        {
            StopAudio();
            _captureCancellation.Dispose();
            _captureCancellation = null;
            throw;
        }
    }

    public async Task<string> StopAsync()
    {
        if (!IsRecording)
        {
            throw new InvalidOperationException("Kayıt çalışmıyor.");
        }

        IsRecording = false;
        try
        {
            _captureCancellation?.Cancel();
            StopAudio();
            if (_captureTask is not null)
            {
                await _captureTask;
            }

            if (_audioErrors.TryDequeue(out var error))
            {
                throw new InvalidOperationException("Ses kaydı sırasında hata oluştu.", error);
            }

            return _outputPath ?? throw new InvalidOperationException("Kayıt dosyasının yolu bulunamadı.");
        }
        finally
        {
            _captureTask = null;
            _captureCancellation?.Dispose();
            _captureCancellation = null;
            _outputPath = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (IsRecording)
        {
            _captureCancellation?.Cancel();
            StopAudio();
        }

        _captureCancellation?.Dispose();
    }

    private void StartAudio(RecordingOptions options)
    {
        _mixer.Reset();
        _audioErrors.Clear();

        if (options.RecordSystemAudio)
        {
            try
            {
                _loopbackCapture = new WasapiLoopbackCapture();
                _loopbackCapture.RecordingStopped += (_, eventArgs) =>
                {
                    if (eventArgs.Exception is not null)
                    {
                        _audioErrors.Enqueue(eventArgs.Exception);
                    }
                };
                var loopbackFormat = _loopbackCapture.WaveFormat;
                _loopbackCapture.DataAvailable += (_, eventArgs) =>
                {
                    try
                    {
                        var samples = ConvertToStereo48K(
                            eventArgs.Buffer,
                            eventArgs.BytesRecorded,
                            loopbackFormat,
                            options.SystemAudioLevel);
                        _mixer.AddSystem(samples);
                    }
                    catch (Exception exception)
                    {
                        _audioErrors.Enqueue(exception);
                    }
                };
                _loopbackCapture.StartRecording();
            }
            catch
            {
                _loopbackCapture?.Dispose();
                _loopbackCapture = null;
                throw;
            }
        }

        if (options.RecordMicrophone)
        {
            try
            {
                _microphoneCapture = new WasapiCapture();
                _microphoneCapture.ShareMode = AudioClientShareMode.Shared;
                _microphoneCapture.RecordingStopped += (_, eventArgs) =>
                {
                    if (eventArgs.Exception is not null)
                    {
                        _audioErrors.Enqueue(eventArgs.Exception);
                    }
                };
                var microphoneFormat = _microphoneCapture.WaveFormat;
                _microphoneCapture.DataAvailable += (_, eventArgs) =>
                {
                    try
                    {
                        var samples = ConvertToStereo48K(
                            eventArgs.Buffer,
                            eventArgs.BytesRecorded,
                            microphoneFormat,
                            options.MicrophoneLevel);
                        _mixer.AddMicrophone(samples);
                    }
                    catch (Exception exception)
                    {
                        _audioErrors.Enqueue(exception);
                    }
                };
                _microphoneCapture.StartRecording();
            }
            catch
            {
                _microphoneCapture?.Dispose();
                _microphoneCapture = null;
                throw;
            }
        }
    }

    private void StopAudio()
    {
        try
        {
            _loopbackCapture?.StopRecording();
        }
        finally
        {
            _loopbackCapture?.Dispose();
            _loopbackCapture = null;
        }

        try
        {
            _microphoneCapture?.StopRecording();
        }
        finally
        {
            _microphoneCapture?.Dispose();
            _microphoneCapture = null;
        }
    }

    private async Task CaptureAsync(RecordingOptions options, CancellationToken cancellationToken)
    {
        var targetWidth = options.Target.Width;
        var targetHeight = options.Target.Height;
        ScaleDimensions(
            ref targetWidth,
            ref targetHeight,
            options.Quality.MaximumWidth,
            options.Quality.MaximumHeight);
        targetWidth -= targetWidth % 2;
        targetHeight -= targetHeight % 2;
        if (targetWidth < 2 || targetHeight < 2)
        {
            throw new InvalidOperationException("Kayıt çözünürlüğü geçersiz.");
        }

        using var writer = new AviWriter(options.OutputPath)
        {
            FramesPerSecond = options.Quality.FramesPerSecond
        };
        IAviVideoStream videoStream = writer.AddMJpegWpfVideoStream(
            targetWidth,
            targetHeight,
            options.Quality.JpegQuality);
        IAviAudioStream? audioStream = null;
        if (options.RecordSystemAudio || options.RecordMicrophone)
        {
            audioStream = writer.AddAudioStream(2, 48000, 16);
        }

        var frameInterval = TimeSpan.FromMilliseconds(1000d / options.Quality.FramesPerSecond);
        var audioFramesPerChunk = 48000 / options.Quality.FramesPerSecond;
        using var sourceBitmap = new Bitmap(
            options.Target.Width,
            options.Target.Height,
            PixelFormat.Format32bppArgb);
        using var captureBitmap = new Bitmap(
            targetWidth,
            targetHeight,
            PixelFormat.Format32bppArgb);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frameStart = Stopwatch.GetTimestamp();
                using (var sourceGraphics = Graphics.FromImage(sourceBitmap))
                {
                    sourceGraphics.CopyFromScreen(
                        options.Target.Left,
                        options.Target.Top,
                        0,
                        0,
                        new Size(options.Target.Width, options.Target.Height),
                        CopyPixelOperation.SourceCopy);
                }

                if (sourceBitmap.Width != captureBitmap.Width || sourceBitmap.Height != captureBitmap.Height)
                {
                    using var captureGraphics = Graphics.FromImage(captureBitmap);
                    captureGraphics.InterpolationMode =
                        System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    captureGraphics.DrawImage(
                        sourceBitmap,
                        new Rectangle(0, 0, captureBitmap.Width, captureBitmap.Height));
                }
                else
                {
                    using var captureGraphics = Graphics.FromImage(captureBitmap);
                    captureGraphics.DrawImageUnscaled(sourceBitmap, 0, 0);
                }

                var frame = CaptureTopDownBgr32(captureBitmap);
                videoStream.WriteFrame(true, frame, 0, frame.Length);

                if (audioStream is not null)
                {
                    var pcm = _mixer.TakePcm16Stereo(audioFramesPerChunk);
                    audioStream.WriteBlock(pcm, 0, pcm.Length);
                }

                var elapsed = Stopwatch.GetElapsedTime(frameStart);
                if (elapsed < frameInterval)
                {
                    await Task.Delay(frameInterval - elapsed, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            writer.Close();
        }
    }

    private static void ScaleDimensions(ref int width, ref int height, int maximumWidth, int maximumHeight)
    {
        var widthScale = (double)maximumWidth / width;
        var heightScale = (double)maximumHeight / height;
        var scale = Math.Min(1d, Math.Min(widthScale, heightScale));
        if (scale < 1d)
        {
            width = (int)Math.Round(width * scale);
            height = (int)Math.Round(height * scale);
        }
    }

    private static byte[] CaptureTopDownBgr32(Bitmap source)
    {
        var rect = new Rectangle(0, 0, source.Width, source.Height);
        var data = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var frame = new byte[data.Stride * source.Height];
            Marshal.Copy(data.Scan0, frame, 0, frame.Length);
            if (data.Stride == source.Width * 4)
            {
                return frame;
            }

            var compact = new byte[source.Width * 4 * source.Height];
            for (var y = 0; y < source.Height; y++)
            {
                Array.Copy(frame, y * data.Stride, compact, y * source.Width * 4, source.Width * 4);
            }

            return compact;
        }
        finally
        {
            source.UnlockBits(data);
        }
    }

    private static float[] ConvertToStereo48K(
        byte[] buffer,
        int bytesRecorded,
        WaveFormat format,
        double level)
    {
        if (bytesRecorded <= 0)
        {
            return [];
        }

        format = format.AsStandardWaveFormat();
        if (format.Channels < 1 || format.SampleRate <= 0 ||
            !((format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32) ||
              (format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample is 16 or 32)))
        {
            throw new NotSupportedException($"Desteklenmeyen ses biçimi: {format}");
        }

        var blockAlign = format.BlockAlign;
        var frames = bytesRecorded / blockAlign;
        if (frames == 0)
        {
            return [];
        }
        var output = new float[frames * 2];
        for (var frame = 0; frame < frames; frame++)
        {
            var offset = frame * blockAlign;
            float left;
            float right;
            if (format.Encoding == WaveFormatEncoding.IeeeFloat)
            {
                left = format.Channels >= 1 ? BitConverter.ToSingle(buffer, offset) : 0f;
                right = format.Channels >= 2 ? BitConverter.ToSingle(buffer, offset + 4) : left;
            }
            else
            {
                if (format.BitsPerSample == 16)
                {
                    left = BitConverter.ToInt16(buffer, offset) / 32768f;
                    right = format.Channels >= 2
                        ? BitConverter.ToInt16(buffer, offset + 2) / 32768f
                        : left;
                }
                else if (format.BitsPerSample == 32)
                {
                    left = BitConverter.ToInt32(buffer, offset) / 2147483648f;
                    right = format.Channels >= 2
                        ? BitConverter.ToInt32(buffer, offset + 4) / 2147483648f
                        : left;
                }
                else
                {
                    left = 0f;
                    right = 0f;
                }
            }

            output[frame * 2] = left * (float)level;
            output[frame * 2 + 1] = right * (float)level;
        }

        if (format.SampleRate == 48000)
        {
            return output;
        }

        var targetFrames = (int)Math.Round(frames * 48000d / format.SampleRate);
        var resampled = new float[targetFrames * 2];
        for (var frame = 0; frame < targetFrames; frame++)
        {
            var sourcePosition = frame * format.SampleRate / 48000d;
            var sourceIndex = Math.Min(frames - 1, (int)sourcePosition);
            resampled[frame * 2] = output[sourceIndex * 2];
            resampled[frame * 2 + 1] = output[sourceIndex * 2 + 1];
        }

        return resampled;
    }

    private sealed class RecordingMixer
    {
        private const int MaximumBufferedSamples = 48000 * 2 * 5;
        private readonly object _lock = new();
        private readonly List<float> _system = new();
        private readonly List<float> _microphone = new();

        public void Reset()
        {
            lock (_lock)
            {
                _system.Clear();
                _microphone.Clear();
            }
        }

        public void AddSystem(float[] samples)
        {
            lock (_lock)
            {
                _system.AddRange(samples);
                if (_system.Count > MaximumBufferedSamples)
                {
                    _system.RemoveRange(0, _system.Count - MaximumBufferedSamples);
                }
            }
        }

        public void AddMicrophone(float[] samples)
        {
            lock (_lock)
            {
                _microphone.AddRange(samples);
                if (_microphone.Count > MaximumBufferedSamples)
                {
                    _microphone.RemoveRange(0, _microphone.Count - MaximumBufferedSamples);
                }
            }
        }

        public byte[] TakePcm16Stereo(int frameCount)
        {
            lock (_lock)
            {
                var output = new byte[frameCount * 4];
                for (var frame = 0; frame < frameCount; frame++)
                {
                    var systemIndex = frame * 2;
                    var micIndex = frame * 2;
                    var left = systemIndex < _system.Count ? _system[systemIndex] : 0f;
                    var right = systemIndex + 1 < _system.Count ? _system[systemIndex + 1] : left;
                    left += micIndex < _microphone.Count ? _microphone[micIndex] : 0f;
                    right += micIndex + 1 < _microphone.Count ? _microphone[micIndex + 1] : micIndex < _microphone.Count ? _microphone[micIndex] : 0f;

                    var leftSample = (short)Math.Clamp(left * 32767f, short.MinValue, short.MaxValue);
                    var rightSample = (short)Math.Clamp(right * 32767f, short.MinValue, short.MaxValue);
                    var outputIndex = frame * 4;
                    output[outputIndex] = (byte)(leftSample & 0xff);
                    output[outputIndex + 1] = (byte)((leftSample >> 8) & 0xff);
                    output[outputIndex + 2] = (byte)(rightSample & 0xff);
                    output[outputIndex + 3] = (byte)((rightSample >> 8) & 0xff);
                }

                var systemToRemove = Math.Min(_system.Count, frameCount * 2);
                if (systemToRemove > 0)
                {
                    _system.RemoveRange(0, systemToRemove);
                }

                var micToRemove = Math.Min(_microphone.Count, frameCount * 2);
                if (micToRemove > 0)
                {
                    _microphone.RemoveRange(0, micToRemove);
                }

                return output;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsDelegate callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr handle, string buffer, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clip, MonitorEnumDelegate callback, IntPtr data);

    private delegate bool EnumWindowsDelegate(IntPtr handle, IntPtr lParam);
    private delegate bool MonitorEnumDelegate(IntPtr handle, IntPtr deviceContext, ref Rect rect, IntPtr lParam);
}
