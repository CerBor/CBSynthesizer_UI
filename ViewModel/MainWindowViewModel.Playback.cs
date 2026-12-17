using CBSynthesizer_UI.ViewModel.Behaviors;
using CBSynthesizer_UI.ViewModel.Services;
using NAudio.Wave;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace CBSynthesizer_UI.ViewModel
{
    /// <summary>Деление линейки времени: X в пикселях, высота штриха и подпись.</summary>
    public sealed class RulerTick
    {
        public RulerTick(double x, double top, string? label)
        {
            X = x;
            Top = top;
            Label = label;
        }

        public double X { get; }
        public double Top { get; }
        public string? Label { get; }
    }

    /// <summary>
    /// Линейка времени, плейхед, скрэб и проигрывание (референс поведения: REAPER).
    /// </summary>
    public sealed partial class MainWindowViewModel
    {
        private const double PlayheadWidth = 7.0;

        private readonly ObservableCollection<RulerTick> _rulerTicks = new();

        private double _playheadFraction;
        private bool _draggingPlayhead;

        public ObservableCollection<RulerTick> RulerTicks => _rulerTicks;

        /// <summary>Позиция плейхеда по оси времени, 0..1.</summary>
        public double PlayheadFraction
        {
            get => _playheadFraction;
            private set
            {
                if (!Set(ref _playheadFraction, value, nameof(PlayheadFraction))) return;
                UpdatePlayhead();
            }
        }

        /// <summary>Left прямоугольника плейхеда на линейке (в пикселях Canvas).</summary>
        public double PlayheadLeft { get; private set; }

        /// <summary>Left линии плейхеда на оверлее холста.</summary>
        public double PlayheadLineLeft { get; private set; }

        public double PlayheadLineHeight { get; private set; }

        public string PlayheadTimeText { get; private set; } = string.Empty;

        /// <summary>Фактическая ширина линейки (приходит из поведения SizeWatcher).</summary>
        public double RulerWidth
        {
            get => _rulerWidth;
            private set => Set(ref _rulerWidth, value, nameof(RulerWidth));
        }

        // ===== Ввод по линейке =====
        private void OnRulerPointerDown(CanvasPointerArgs? args)
        {
            if (args is null) return;

            if (_player.IsPlaying) StopPlayback();

            _scrub.Silence();
            _draggingPlayhead = true;
            SetPlayheadFromX(args.ElementX);
        }

        private void OnRulerPointerMove(CanvasPointerArgs? args)
        {
            if (!_draggingPlayhead || args is null) return;
            SetPlayheadFromX(args.ElementX);
        }

        private void OnRulerPointerUp(CanvasPointerArgs? args)
        {
            if (!_draggingPlayhead) return;

            _draggingPlayhead = false;
            if (args is not null) SetPlayheadFromX(args.ElementX, scrub: false);

            // Отпустили мышь — скраб замолкает: озвучивать сам факт отпускания
            // не нужно, иначе слышен лишний 60-мс обрывок.
            _scrub.Silence();
        }

        private void OnRulerSizeChanged(ElementSizeArgs? args)
        {
            if (args is null) return;

            RulerWidth = args.Width;
            BuildRulerTicks();
            UpdatePlayhead();
        }

        private void OnOverlaySizeChanged(ElementSizeArgs? args)
        {
            if (args is null) return;

            _overlayWidth = args.Width;
            _overlayHeight = args.Height;
            UpdatePlayhead();
        }

        private void SetPlayheadFromX(double x, bool scrub = true)
        {
            double width = RulerWidth;
            if (width <= 0) return;

            PlayheadFraction = Math.Clamp(x / width, 0.0, 1.0);

            // PCM греем в UI-потоке: аудио-поток не должен синтезировать.
            try
            {
                GetPcm();
            }
            catch (Exception ex)
            {
                StatusText = "Синтез не удался: " + ex.Message;
                return;
            }

            if (scrub) _scrub.Scrub(PlayheadFraction);
        }

        private void UpdatePlayhead()
        {
            double rulerWidth = RulerWidth;
            PlayheadLeft = Math.Clamp(
                _playheadFraction * rulerWidth - PlayheadWidth / 2.0,
                0.0,
                Math.Max(0.0, rulerWidth - PlayheadWidth));

            double canvasWidth = _overlayWidth > 0 ? _overlayWidth : CanvasDisplayWidth;
            double canvasHeight = _overlayHeight > 0 ? _overlayHeight : CanvasDisplayHeight;
            PlayheadLineHeight = canvasHeight;
            PlayheadLineLeft = Math.Clamp(
                _playheadFraction * canvasWidth - PlayheadWidth / 2.0,
                0.0,
                Math.Max(0.0, canvasWidth - PlayheadWidth));

            OnPropertyChanged(nameof(PlayheadLeft));
            OnPropertyChanged(nameof(PlayheadLineLeft));
            OnPropertyChanged(nameof(PlayheadLineHeight));

            double duration = SpectrogramSynth.DurationSeconds(_editor.Width);
            PlayheadTimeText = $"Позиция: {_playheadFraction * duration:F2} с / {duration:F2} с";
            OnPropertyChanged(nameof(PlayheadTimeText));
        }

        // Деления каждые 0,5 с; целые секунды подписаны.
        private void BuildRulerTicks()
        {
            _rulerTicks.Clear();

            double width = RulerWidth;
            double duration = SpectrogramSynth.DurationSeconds(_editor.Width);
            if (width <= 0 || duration <= 0) return;

            double step = duration > 20 ? 2.0 : duration > 8 ? 1.0 : 0.5;

            for (double t = 0; t <= duration + 1e-9; t += step)
            {
                double x = t / duration * width;
                bool major = Math.Abs(t - Math.Round(t)) < 1e-6;

                _rulerTicks.Add(new RulerTick(
                    x,
                    major ? 9 : 15,
                    major ? t.ToString("F0") : null));
            }
        }

        // ============================================================
        //  Проигрывание
        // ============================================================
        private void TogglePlayback()
        {
            if (_player.IsPlaying)
            {
                StopPlayback();
                StatusText = "Проигрывание остановлено.";
                return;
            }

            try
            {
                DialogService.SetWaitCursor(true);

                var watch = Stopwatch.StartNew();
                short[]? pcm = GetPcm();
                watch.Stop();

                if (pcm is null || pcm.Length < 2) return;

                // Плейхед в конце (после проигрывания или перетаскивания):
                // начинаем прослушивание с начала холста.
                int startSample = (int)Math.Round(_playheadFraction * pcm.Length);
                int endThreshold = Math.Min(SpectrogramSynth.SampleRate / 4, pcm.Length / 4);
                if (pcm.Length - startSample <= endThreshold)
                    PlayheadFraction = 0;

                _scrub.Silence();
                _player.Play(pcm, _playheadFraction);
                _positionTimer.Start();

                PlayButtonText = "Остановить";
                StatusText =
                    $"Проигрывание с {_player.StartSeconds:F2} с · " +
                    $"{_player.SegmentSeconds:F2} с · " +
                    $"44100 Гц · моно 16 бит\nСинтез: {watch.ElapsedMilliseconds} мс";
            }
            catch (Exception ex)
            {
                StopPlayback();
                DialogService.ShowError("Не удалось воспроизвести спектрограмму:\n" + ex.Message, "Спектрограмма");
            }
            finally
            {
                DialogService.SetWaitCursor(false);
            }
        }

        /// <summary>Событие приходит из аудиопотока — возвращаемся в UI-поток.</summary>
        private void OnPlayerStopped(object? sender, StoppedEventArgs e)
        {
            UiDispatcher.Post(() =>
            {
                // Окно могли закрыть, пока событие летело в UI-поток.
                if (_disposed) return;

                StopPlayback();

                if (e.Exception is not null)
                {
                    DialogService.ShowError("Ошибка воспроизведения:\n" + e.Exception.Message, "Спектрограмма");
                }
                else
                {
                    StatusText = "Проигрывание завершено.";
                }
            });
        }

        private void StopPlayback()
        {
            _positionTimer.Stop();
            _player.Stop();
            PlayButtonText = "Прослушать";
        }
    }
}
