using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Dsp;
using NAudio.Wave;
using Newtonsoft.Json;

namespace BiliNetEaseIntegratedApp
{
    /// <summary>
    /// Captures the Windows output device via WASAPI loopback and exposes a
    /// lightweight FFT spectrum + waveform frame for the OBS browser source.
    /// </summary>
    internal sealed class AudioSpectrumService : IDisposable
    {
        private const int FftSize = 1024;
        private const int FftLog = 10;
        private const int BandCount = 64;
        private const int WaveCount = 96;

        private readonly object _gate = new object();
        private readonly float[] _bands = new float[BandCount];
        private readonly float[] _wave = new float[WaveCount];
        private readonly float[] _window = new float[FftSize];
        private readonly Complex[] _fft = new Complex[FftSize];
        private readonly Action<string>? _log;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private Task? _monitorTask;
        private WasapiLoopbackCapture? _capture;
        private int _windowPos;
        private int _sampleRate;
        private int _channels;
        private int _bitsPerSample;
        private bool _capturing;
        private bool _disposed;
        private string _error = "";
        private DateTime _lastFrameAt = DateTime.MinValue;
        private long _frames;
        private string _lastLoggedError = "";

        public AudioSpectrumService(Action<string>? log = null)
        {
            _log = log;
        }

        public void Start()
        {
            if (_monitorTask != null) return;
            _monitorTask = Task.Run(MonitorLoopAsync);
        }

        private async Task MonitorLoopAsync()
        {
            while (!_cts.IsCancellationRequested && !_disposed)
            {
                if (_capture == null) TryStartCapture();
                try { await Task.Delay(3000, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void TryStartCapture()
        {
            WasapiLoopbackCapture? capture = null;
            try
            {
                capture = new WasapiLoopbackCapture();
                var fmt = capture.WaveFormat;
                lock (_gate)
                {
                    _sampleRate = fmt.SampleRate;
                    _channels = Math.Max(1, fmt.Channels);
                    _bitsPerSample = fmt.BitsPerSample;
                    _windowPos = 0;
                    Array.Clear(_window, 0, _window.Length);
                    _capture = capture;
                    _capturing = true;
                    _error = "";
                }
                capture.DataAvailable += OnDataAvailable;
                capture.RecordingStopped += OnRecordingStopped;
                capture.StartRecording();
                _lastLoggedError = "";
            }
            catch (Exception ex)
            {
                capture?.Dispose();
                lock (_gate)
                {
                    _capture = null;
                    _capturing = false;
                    _error = ex.GetType().Name + ":" + ex.Message;
                }
                string err = ex.GetType().Name + ":" + ex.Message;
                if (!string.Equals(err, _lastLoggedError, StringComparison.Ordinal))
                {
                    _lastLoggedError = err;
                    _log?.Invoke("[频谱] 音频回环启动失败: " + err);
                }
            }
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            WasapiLoopbackCapture? stopped = sender as WasapiLoopbackCapture;
            if (stopped != null)
            {
                try { stopped.DataAvailable -= OnDataAvailable; } catch { }
                try { stopped.RecordingStopped -= OnRecordingStopped; } catch { }
                try { stopped.Dispose(); } catch { }
            }
            lock (_gate)
            {
                if (ReferenceEquals(_capture, stopped)) _capture = null;
                _capturing = false;
                if (e.Exception != null) _error = e.Exception.GetType().Name + ":" + e.Exception.Message;
            }
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            if (e.BytesRecorded <= 0) return;
            int channels, bits, sampleRate;
            lock (_gate)
            {
                channels = Math.Max(1, _channels);
                bits = _bitsPerSample;
                sampleRate = _sampleRate;
            }
            if (channels <= 0 || sampleRate <= 0) return;
            int bytesPerSample = Math.Max(1, bits / 8);
            int frameSize = bytesPerSample * channels;
            if (frameSize <= 0) return;

            int frames = e.BytesRecorded / frameSize;
            if (frames <= 0) return;

            for (int frame = 0; frame < frames; frame++)
            {
                int offset = frame * frameSize;
                float mono = 0;
                for (int ch = 0; ch < channels; ch++)
                {
                    int p = offset + ch * bytesPerSample;
                    if (bits == 32)
                        mono += BitConverter.ToSingle(e.Buffer, p);
                    else if (bits == 16)
                        mono += BitConverter.ToInt16(e.Buffer, p) / 32768f;
                    else if (bits == 24)
                    {
                        int v = e.Buffer[p] | (e.Buffer[p + 1] << 8) | (e.Buffer[p + 2] << 16);
                        if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                        mono += v / 8388608f;
                    }
                    else
                        mono += BitConverter.ToInt32(e.Buffer, p) / 2147483648f;
                }
                mono /= channels;
                if (float.IsNaN(mono) || float.IsInfinity(mono)) mono = 0;
                _window[_windowPos++] = mono;
                if (_windowPos >= FftSize)
                {
                    _windowPos = 0;
                    ProcessWindow(sampleRate);
                }
            }
        }

        private void ProcessWindow(int sampleRate)
        {
            float[] waveTarget = new float[WaveCount];
            for (int i = 0; i < WaveCount; i++)
            {
                int start = i * FftSize / WaveCount;
                int end = Math.Max(start + 1, (i + 1) * FftSize / WaveCount);
                float sum = 0;
                for (int j = start; j < end && j < FftSize; j++) sum += _window[j];
                waveTarget[i] = Math.Clamp(sum / Math.Max(1, end - start) * 1.4f, -1f, 1f);
            }

            for (int i = 0; i < FftSize; i++)
            {
                double window = 0.54 - 0.46 * Math.Cos(2.0 * Math.PI * i / (FftSize - 1));
                _fft[i].X = (float)(_window[i] * window);
                _fft[i].Y = 0;
            }
            FastFourierTransform.FFT(true, FftLog, _fft);

            double fMin = 40.0;
            double fMax = Math.Max(2000.0, Math.Min(16000.0, sampleRate / 2.0));
            double ratio = fMax / fMin;
            int half = FftSize / 2;
            float[] bandTargets = new float[BandCount];
            for (int band = 0; band < BandCount; band++)
            {
                double f0 = fMin * Math.Pow(ratio, (double)band / BandCount);
                double f1 = fMin * Math.Pow(ratio, (double)(band + 1) / BandCount);
                int b0 = Math.Clamp((int)Math.Floor(f0 * FftSize / sampleRate), 1, half - 1);
                int b1 = Math.Clamp((int)Math.Ceiling(f1 * FftSize / sampleRate), b0 + 1, half);
                double maxMag = 0;
                for (int bin = b0; bin < b1 && bin < half; bin++)
                {
                    double re = _fft[bin].X;
                    double im = _fft[bin].Y;
                    // NAudio's FastFourierTransform is normalized by its input length.
                    double mag = Math.Sqrt(re * re + im * im);
                    if (mag > maxMag) maxMag = mag;
                }
                double scaled = Math.Clamp(maxMag * 4.2, 0.0, 1.0);
                bandTargets[band] = (float)Math.Pow(scaled, 0.55);
            }

            lock (_gate)
            {
                for (int i = 0; i < BandCount; i++)
                {
                    float prev = _bands[i];
                    float target = bandTargets[i];
                    _bands[i] = target > prev ? prev + (target - prev) * 0.65f : prev * 0.86f;
                    if (_bands[i] < 0.002f) _bands[i] = 0;
                }
                for (int i = 0; i < WaveCount; i++)
                    _wave[i] = _wave[i] * 0.55f + waveTarget[i] * 0.45f;
                _lastFrameAt = DateTime.UtcNow;
                _frames++;
            }
        }

        public string GetFrameJson()
        {
            float[] bands = new float[BandCount];
            float[] wave = new float[WaveCount];
            bool capturing;
            string error;
            int sampleRate;
            lock (_gate)
            {
                capturing = _capturing;
                error = _error;
                sampleRate = _sampleRate;
                bool stale = _lastFrameAt == DateTime.MinValue || (DateTime.UtcNow - _lastFrameAt).TotalSeconds > 1.5;
                if (!stale)
                {
                    Array.Copy(_bands, bands, BandCount);
                    Array.Copy(_wave, wave, WaveCount);
                }
            }
            return JsonConvert.SerializeObject(new
            {
                ok = true,
                capturing,
                active = capturing,
                sampleRate,
                error,
                bands,
                wave,
                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            WasapiLoopbackCapture? capture;
            lock (_gate)
            {
                capture = _capture;
                _capture = null;
                _capturing = false;
            }
            try { capture?.StopRecording(); } catch { }
            try { capture?.Dispose(); } catch { }
            try { _monitorTask?.Wait(1000); } catch { }
            try { _cts.Dispose(); } catch { }
        }
    }
}
