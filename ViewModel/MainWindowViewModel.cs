using CBSynthesizer_UI.ViewModel.Behaviors;
using CBSynthesizer_UI.ViewModel.Services;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CBSynthesizer_UI.ViewModel
{
    /// <summary>
    /// Состояние и логика главного окна. View (View/MainWindow.xaml) только
    /// привязывается к свойствам и командам этого класса, а code-behind окна
    /// ограничивается конструктором и освобождением ресурсов.
    ///
    /// Класс разбит на partial-файлы по смыслу:
    ///   * .Brushes.cs      — пресеты кистей и база (EF Core);
    ///   * .Spectrogram.cs  — сохранение/загрузка/очистка холста, превью;
    ///   * .Drawing.cs      — ввод мыши по холсту;
    ///   * .Playback.cs     — плейхед, линейка, скрэб и проигрывание.
    /// </summary>
    public sealed partial class MainWindowViewModel : INotifyPropertyChanged, IDisposable
    {
        private const int PreviewWidth = 256;
        private const int PreviewHeight = 128;

        private readonly IDialogService _dialogs;
        private readonly IUiDispatcher _ui;
        private readonly SpectrogramEditor _editor;
        private readonly SpectrogramPlayer _player;
        private readonly ScrubPlayer _scrub;
        private readonly DispatcherTimer _positionTimer;

        // Масштаб холста на экране: 1.0 — пиксель в пиксель, 8.0 — крупные пиксели.
        private const double MinZoom = 1.0;
        private const double MaxZoom = 8.0;
        private static readonly double[] ZoomStops = { 1.0, 1.25, 1.5, 2.0, 2.5, 3.0, 4.0, 6.0, 8.0 };

        private double _zoom = 1.0;

        private short[]? _pcmCache;
        private ImageSource? _previewImage;
        private Cursor _canvasCursor = Cursors.Pen;

        private double _rulerWidth;
        private double _overlayWidth;
        private double _overlayHeight;

        private string _statusText = string.Empty;
        private string _playButtonText = "Прослушать";
        private bool _disposed;

        public MainWindowViewModel(
            IDialogService dialogs,
            IUiDispatcher ui)
        {
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));

            _editor = new SpectrogramEditor();
            _player = new SpectrogramPlayer();
            _player.Stopped += OnPlayerStopped;
            // Скрэб читает только готовый кеш: синтез PCM в аудио-callback недопустим.
            _scrub = new ScrubPlayer(() => Volatile.Read(ref _pcmCache));

            _positionTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _positionTimer.Tick += OnPositionTimerTick;

            SaveBrushCommand = new RelayCommand(SaveBrush);
            DeleteBrushCommand = new RelayCommand(DeleteBrush);
            SaveSpectrogramCommand = new RelayCommand(SaveSpectrogram);
            LoadSpectrogramCommand = new RelayCommand(LoadSpectrogram);
            ClearSpectrogramCommand = new RelayCommand(ClearSpectrogram);
            PlayAudioCommand = new RelayCommand(TogglePlayback);
            _undoCommand = new RelayCommand(Undo, () => _editor.CanUndo);
            _redoCommand = new RelayCommand(Redo, () => _editor.CanRedo);
            SelectPencilToolCommand = new RelayCommand(() => SelectToolByHotkey(eraser: false));
            SelectEraserToolCommand = new RelayCommand(() => SelectToolByHotkey(eraser: true));
            TogglePitchSnapCommand = new RelayCommand(TogglePitchSnapByHotkey);
            CanvasLeaveCommand = new RelayCommand(ClearSnapHint);
            ZoomInCommand = new RelayCommand(() => ZoomBy(+1));
            ZoomOutCommand = new RelayCommand(() => ZoomBy(-1));
            ZoomResetCommand = new RelayCommand(() => SetZoom(MinZoom));
            ZoomCommand = new RelayCommand(p => { if (p is int direction) ZoomBy(direction); });

            CanvasDownCommand = new RelayCommand(p => OnCanvasPointerDown(p as CanvasPointerArgs));
            CanvasMoveCommand = new RelayCommand(p => OnCanvasPointerMove(p as CanvasPointerArgs));
            CanvasUpCommand = new RelayCommand(p => OnCanvasPointerUp(p as CanvasPointerArgs));

            RulerDownCommand = new RelayCommand(p => OnRulerPointerDown(p as CanvasPointerArgs));
            RulerMoveCommand = new RelayCommand(p => OnRulerPointerMove(p as CanvasPointerArgs));
            RulerUpCommand = new RelayCommand(p => OnRulerPointerUp(p as CanvasPointerArgs));
            RulerSizeCommand = new RelayCommand(p => OnRulerSizeChanged(p as ElementSizeArgs));
            OverlaySizeCommand = new RelayCommand(p => OnOverlaySizeChanged(p as ElementSizeArgs));

            InitializeBrushDatabase();
            UpdatePreview();
            InitializePitchSnap();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        // ===== Холст =====
        public ImageSource CanvasImage => _editor.Bitmap;

        /// <summary>Ширина холста на экране: 512 * zoom.</summary>
        public double CanvasDisplayWidth => _editor.Width * _zoom;

        public double CanvasDisplayHeight => _editor.Height * _zoom;

        /// <summary>Текущий масштаб холста (1..8).</summary>
        public double Zoom
        {
            get => _zoom;
            private set
            {
                if (!Set(ref _zoom, value)) return;
                OnZoomChanged();
            }
        }

        /// <summary>Подпись масштаба для панели: «100 %».</summary>
        public string ZoomText => $"{Math.Round(_zoom * 100)} %";

        /// <summary>
        /// При увеличении показываем пиксели без размытия: холст — это данные,
        /// а не фотография, и сглаживание скрывает границы строк.
        /// </summary>
        public BitmapScalingMode CanvasScalingMode
            => _zoom > 1.0 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear;

        public Cursor CanvasCursor
        {
            get => _canvasCursor;
            private set => Set(ref _canvasCursor, value);
        }

        // ===== Превью спектрограммы =====
        public ImageSource? PreviewImage
        {
            get => _previewImage;
            private set => Set(ref _previewImage, value);
        }

        // ===== Статусы =====
        public string StatusText
        {
            get => _statusText;
            set => Set(ref _statusText, value);
        }

        public string PlayButtonText
        {
            get => _playButtonText;
            set => Set(ref _playButtonText, value);
        }

        // ===== Команды =====
        public ICommand SaveBrushCommand { get; }
        public ICommand DeleteBrushCommand { get; }
        public ICommand SaveSpectrogramCommand { get; }
        public ICommand LoadSpectrogramCommand { get; }
        public ICommand ClearSpectrogramCommand { get; }
        public ICommand PlayAudioCommand { get; }

        private readonly RelayCommand _undoCommand;
        private readonly RelayCommand _redoCommand;

        public ICommand UndoCommand => _undoCommand;
        public ICommand RedoCommand => _redoCommand;
        public ICommand SelectPencilToolCommand { get; }
        public ICommand SelectEraserToolCommand { get; }
        public ICommand TogglePitchSnapCommand { get; }
        public ICommand CanvasDownCommand { get; }
        public ICommand CanvasMoveCommand { get; }
        public ICommand CanvasUpCommand { get; }
        public ICommand CanvasLeaveCommand { get; }
        public ICommand RulerDownCommand { get; }
        public ICommand RulerMoveCommand { get; }
        public ICommand RulerUpCommand { get; }
        public ICommand RulerSizeCommand { get; }
        public ICommand OverlaySizeCommand { get; }
        public ICommand ZoomInCommand { get; }
        public ICommand ZoomOutCommand { get; }
        public ICommand ZoomResetCommand { get; }

        /// <summary>Масштаб из колеса мыши: параметр +1 / -1.</summary>
        public ICommand ZoomCommand { get; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _positionTimer.Stop();
            _positionTimer.Tick -= OnPositionTimerTick;
            _player.Stopped -= OnPlayerStopped;
            _player.Dispose();
            _scrub.Dispose();
        }

        private void OnPositionTimerTick(object? sender, EventArgs e)
        {
            if (!_player.IsPlaying)
            {
                _positionTimer.Stop();
                return;
            }

            PlayheadFraction = _player.Fraction;
        }

        // ============================================================
        //  Инструмент
        // ============================================================
        private bool _eraserTool;

        public bool IsPencilTool
        {
            get => !_eraserTool;
            set
            {
                if (value) SelectTool(eraser: false);
                else OnPropertyChanged(nameof(IsPencilTool));   // UI снял флаг — вернуть актуальное состояние
            }
        }

        public bool IsEraserTool
        {
            get => _eraserTool;
            set
            {
                if (value) SelectTool(eraser: true);
                else OnPropertyChanged(nameof(IsEraserTool));
            }
        }

        private void SelectTool(bool eraser)
        {
            _eraserTool = eraser;
            CanvasCursor = eraser ? Cursors.Cross : Cursors.Pen;
            OnPropertyChanged(nameof(IsPencilTool));
            OnPropertyChanged(nameof(IsEraserTool));
        }

        /// <summary>
        /// Горячая клавиша B/E не должна срабатывать, пока курсор в текстовом поле
        /// (иначе нельзя набрать имя кисти).
        /// </summary>
        private void SelectToolByHotkey(bool eraser)
        {
            if (_dialogs.IsTextInputFocused()) return;
            SelectTool(eraser);
        }

        /// <summary>Обновить доступность undo/redo после правки истории холста.</summary>
        private void UpdateUndoRedoState()
        {
            _undoCommand.RaiseCanExecuteChanged();
            _redoCommand.RaiseCanExecuteChanged();
        }

        // ============================================================
        //  Масштаб холста
        // ============================================================
        /// <summary>Шаг по сетке масштабов: +1 — крупнее, -1 — мельче.</summary>
        private void ZoomBy(int direction)
        {
            if (direction > 0)
            {
                foreach (double stop in ZoomStops)
                {
                    if (stop > _zoom + 1e-9)
                    {
                        SetZoom(stop);
                        return;
                    }
                }

                return;
            }

            if (direction >= 0) return;

            for (int i = ZoomStops.Length - 1; i >= 0; i--)
            {
                if (ZoomStops[i] < _zoom - 1e-9)
                {
                    SetZoom(ZoomStops[i]);
                    return;
                }
            }
        }

        private void SetZoom(double value)
            => Zoom = Math.Clamp(value, MinZoom, MaxZoom);

        private void OnZoomChanged()
        {
            OnPropertyChanged(nameof(CanvasDisplayWidth));
            OnPropertyChanged(nameof(CanvasDisplayHeight));
            OnPropertyChanged(nameof(ZoomText));
            OnPropertyChanged(nameof(CanvasScalingMode));

            // Подсказка ноты живёт в пикселях элемента и после смены масштаба
            // устарела — прячем до следующего движения мыши.
            ClearSnapHint();

            // Ширину линейки и оверлея SizeWatcher пришлёт сам после
            // перерасчёта раскладки; здесь обновляем то, что зависит от масштаба.
            UpdatePlayhead();
        }


        // ============================================================
        //  INotifyPropertyChanged
        // ============================================================
        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }
    }
}
