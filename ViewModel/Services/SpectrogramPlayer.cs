using NAudio.Wave;
using System;
using System.Diagnostics;
using System.IO;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// JIT-воспроизведение спектрограммы: PCM уже синтезирован в памяти,
    /// проигрываем фрагмент от текущей позиции плейхеда до конца холста.
    /// Вся работа с NAudio спрятана здесь, ViewModel получает только позицию.
    /// </summary>
    internal sealed class SpectrogramPlayer : IDisposable
    {
        private readonly Stopwatch _clock = new(); // Т.к. DateTime.Now имеет связь с системным временем, а Stopwatch нет.

        private WaveOutEvent? _waveOut; // доступ к аудио
        private RawSourceWaveStream? _playbackStream; // читаем Stream и играет в waveOut
        private MemoryStream? _pcmStream; // поток, преобразовывает из byte[] в Stream

        private int _startSample; // с какого семпла начинается прослушивание
        private int _totalSamples; // Чтобы перевести «позицию в сэмплах» в долю холста (0..1). Бин - насколько часто встречаются частоты, семпл - громкость в один момент времени (некая сумма бинов)
        private long _lastReportedSample; // Последняя позиция, которую сообщил _playbackStream.Position
        private double _lastReportAt; // Время (в секундах от _clock), когда последний раз обновился _lastReportedSample. Надо для гладкой позиции воспроизведения.

        public bool IsPlaying => _waveOut is not null;

        /// <summary>Позиция старта фрагмента, секунды.</summary>
        public double StartSeconds { get; private set; }

        /// <summary>Длительность фрагмента, секунды.</summary>
        public double SegmentSeconds { get; private set; } // для StatusText

        public event EventHandler<StoppedEventArgs>? Stopped; // для передачи во ViewModel

        /// <summary>Текущая позиция воспроизведения в долях холста (0..1).</summary> // для показа позиции плейхеда
        public double Fraction
        {
            get
            {
                if (_playbackStream is null || _totalSamples <= 1) return 0.0;

                long reported = _startSample + _playbackStream.Position / 2;
                double now = _clock.Elapsed.TotalSeconds;

                if (reported != _lastReportedSample)
                {
                    _lastReportedSample = reported;
                    _lastReportAt = now;
                }

                // Сглаживаем задержку буфера: буфер отдаёт позицию рывками,
                // между ними позицию считаем по часам.
                double extra = Math.Clamp(now - _lastReportAt, 0.0, 0.1);
                double position = Math.Min(
                    _totalSamples,
                    reported + extra * SpectrogramSynth.SampleRate);

                return Math.Clamp(position / _totalSamples, 0.0, 1.0);
            }
        }

        /// <summary>Начать воспроизведение с доли холста <paramref name="fromFraction"/>.</summary>
        public void Play(short[] pcm, double fromFraction)
        {
            ArgumentNullException.ThrowIfNull(pcm);

            Stop();

            int totalSamples = pcm.Length;
            if (totalSamples < 2) return;

            int startSample = Math.Clamp(
                (int)Math.Round(fromFraction * totalSamples), 0, Math.Max(0, totalSamples - 1));

            var segment = new byte[(totalSamples - startSample) * 2];
            Buffer.BlockCopy(pcm, startSample * 2, segment, 0, segment.Length);

            _pcmStream = new MemoryStream(segment, writable: false);
            _playbackStream = new RawSourceWaveStream(
                _pcmStream, new WaveFormat(SpectrogramSynth.SampleRate, 16, 1));

            var waveOut = new WaveOutEvent { DesiredLatency = 60, NumberOfBuffers = 3 };
            waveOut.PlaybackStopped += OnPlaybackStopped;

            try
            {
                waveOut.Init(_playbackStream);
                _waveOut = waveOut;      // поле до Play(): сбой в Play() не должен оставить устройство висеть
                waveOut.Play();
            }
            catch
            {
                waveOut.PlaybackStopped -= OnPlaybackStopped;
                waveOut.Dispose();
                _waveOut = null;
                _playbackStream.Dispose();
                _playbackStream = null;
                _pcmStream.Dispose();
                _pcmStream = null;
                throw;
            }

            _startSample = startSample;
            _totalSamples = totalSamples;
            _lastReportedSample = startSample;
            _lastReportAt = 0;
            _clock.Restart();

            StartSeconds = startSample / (double)SpectrogramSynth.SampleRate;
            SegmentSeconds = segment.Length / 2 / (double)SpectrogramSynth.SampleRate;
        }

        public void Stop()
        {
            _clock.Stop();
            _startSample = 0;
            _totalSamples = 0;

            var waveOut = _waveOut;
            _waveOut = null;
            if (waveOut is not null)
            {
                waveOut.PlaybackStopped -= OnPlaybackStopped;
                try { waveOut.Stop(); } catch { /* устройство уже закрыто */ }
                waveOut.Dispose();
            }

            _playbackStream?.Dispose();
            _playbackStream = null;
            _pcmStream?.Dispose();
            _pcmStream = null;
        }

        public void Dispose() => Stop();

        private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
        {
            // Событие приходит из аудиопотока — наружу отдаём как есть,
            // в UI-поток его переносит ViewModel.
            Stopped?.Invoke(this, e);
        }
    }

    /// <summary>
    /// Скрэб по линейке времени: короткие фрагменты из начала плейхеда,
    /// пока пользователь тянет позицию (как в REAPER).
    /// </summary>
    internal sealed class ScrubPlayer : IDisposable
    {
        private readonly Func<short[]?> _pcmSource; // Если в SpectrogramPlayer это копирует PCM в буфер на старте, тут оно читает на лету во время движения скраба. Потокобезопасность

        private WaveOutEvent? _waveOut;
        private ScrubSampleProvider? _provider;
        private double _lastFraction = -1; // чтоб не проигрывать миллиард раз в секунду

        // Конструктор только сохраняет источник pcm.
        public ScrubPlayer(Func<short[]?> pcmSource)
        {
            _pcmSource = pcmSource;
        }

        public void Scrub(double fraction)
        {
            if (Math.Abs(fraction - _lastFraction) < 0.002) return;
            _lastFraction = fraction;

            short[]? pcm;
            try { pcm = _pcmSource(); }
            catch { return; }

            if (pcm is null || pcm.Length == 0) return;
            if (!EnsureDevice()) return;

            _provider!.StartSample = Math.Clamp(
                (int)Math.Round(fraction * pcm.Length), 0, Math.Max(0, pcm.Length - 1));
            _provider.Generation++;
            _provider.Enabled = true;
        }

        /// <summary>Заглушить скрэб, не закрывая устройство.</summary>
        public void Silence()
        {
            if (_provider is not null) _provider.Enabled = false;
            _lastFraction = -1;
        }

        public void Dispose()
        {
            var waveOut = _waveOut;
            _waveOut = null;
            _provider = null;

            if (waveOut is null) return;

            try { waveOut.Stop(); } catch { /* устройство уже закрыто */ }
            waveOut.Dispose();
        }

        private bool EnsureDevice()
        {
            if (_waveOut is not null) return true;

            WaveOutEvent? waveOut = null;
            try
            {
                var provider = new ScrubSampleProvider(
                    () => _pcmSource(), SpectrogramSynth.SampleRate);

                waveOut = new WaveOutEvent { DesiredLatency = 40, NumberOfBuffers = 2 };
                waveOut.Init(provider);
                waveOut.Play();

                _provider = provider;
                _waveOut = waveOut;
                return true;
            }
            catch
            {
                // Init/Play могли успеть занять устройство — освобождаем его,
                // иначе при повторной попытке утечёт ещё один WaveOutEvent.
                try { waveOut?.Dispose(); } catch { /* устройство уже закрыто */ }
                Dispose();
                return false;
            }
        }
    }
}
