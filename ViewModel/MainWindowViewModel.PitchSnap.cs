using CBSynthesizer_UI.ViewModel.Services;
using System;

namespace CBSynthesizer_UI.ViewModel
{
    /// <summary>
    /// Привязка рисования к нотам: переключатель, подсказка «A4 — 440.00 Гц»,
    /// линия подсветки привязанной строки и сохранение состояния в настройках.
    ///
    /// Snap трогает только координату Y (частота). Существующие пиксели при
    /// включении/выключении не пересчитываются — меняются лишь будущие мазки.
    /// </summary>
    public sealed partial class MainWindowViewModel
    {
        private readonly PitchSnap _pitchSnap = new();
        private readonly IUserSettingsStore _settingsStore = new JsonUserSettingsStore();

        private bool _pitchSnapEnabled;
        private string _snapHint = string.Empty;
        private bool _snapHintVisible;
        private double _snapLineTop;

        public bool IsPitchSnapEnabled
        {
            get => _pitchSnapEnabled;
            set
            {
                if (!Set(ref _pitchSnapEnabled, value, nameof(IsPitchSnapEnabled))) return;
                ApplyPitchSnap();
            }
        }

        /// <summary>Текст подсказки вроде «A4 — 440.00 Гц».</summary>
        public string SnapHint
        {
            get => _snapHint;
            private set => Set(ref _snapHint, value, nameof(SnapHint));
        }

        public bool SnapHintVisible
        {
            get => _snapHintVisible;
            private set => Set(ref _snapHintVisible, value, nameof(SnapHintVisible));
        }

        /// <summary>
        /// Подсветка строки ноты в пикселях элемента (с учётом масштаба холста).
        /// </summary>
        public double SnapLineTop
        {
            get => _snapLineTop;
            private set => Set(ref _snapLineTop, value, nameof(SnapLineTop));
        }

        /// <summary>Текущий строй — человекочитаемо, для панели инструментов.</summary>
        public string TuningDescription
        {
            get
            {
                double reference = _pitchSnap.ReferencePitchHz;
                string text = reference.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                return $"Строй: A4 = {text} Гц";
            }
        }

        private void InitializePitchSnap()
        {
            UserSettings settings = _settingsStore.Load();
            if (double.IsFinite(settings.ReferencePitchHz) && settings.ReferencePitchHz > 0)
                _pitchSnap.ReferencePitchHz = settings.ReferencePitchHz;

            // Загружаем без пересохранения: файл мог отсутствовать.
            _pitchSnapEnabled = settings.PitchSnapEnabled;
            OnPropertyChanged(nameof(IsPitchSnapEnabled));
            OnPropertyChanged(nameof(TuningDescription));
            ApplyPitchSnap(persist: false);
        }

        private void TogglePitchSnap()
        {
            IsPitchSnapEnabled = !IsPitchSnapEnabled;
        }

        private void TogglePitchSnapByHotkey()
        {
            // Как B/E: клавиша не должна мешать набору текста.
            if (DialogService.IsTextInputFocused()) return;
            TogglePitchSnap();
        }

        private void ApplyPitchSnap(bool persist = true)
        {
            _editor.RowSnap = _pitchSnapEnabled ? SnapRow : null;

            if (!_pitchSnapEnabled) ClearSnapHint();

            if (!persist) return;

            _settingsStore.Save(new UserSettings
            {
                PitchSnapEnabled = _pitchSnapEnabled,
                ReferencePitchHz = _pitchSnap.ReferencePitchHz
            });
        }

        /// <summary>Функция привязки для редактора: Y пикселя -> Y ближайшей ноты.</summary>
        private double SnapRow(double y)
            => _pitchSnap.SnapRow((int)Math.Round(y), _editor.Height);

        /// <summary>Показать ноту под курсором (во время рисования и наведения).</summary>
        private void UpdateSnapHint(double pointerY)
        {
            if (!_pitchSnapEnabled || pointerY < 0 || pointerY >= _editor.Height)
            {
                // Курсор вне холста (в том числе при перетаскивании с захватом) —
                // подсказка не должна «залипать» на краю.
                ClearSnapHint();
                return;
            }

            int row = Math.Clamp((int)Math.Round(pointerY), 0, _editor.Height - 1);
            NoteHit note = _pitchSnap.NearestNote(_pitchSnap.FrequencyOfRow(row, _editor.Height));

            SnapHint = _pitchSnap.Describe(note);
            // Строка ноты в пикселях битмапа, а линия живёт в пикселях элемента.
            SnapLineTop = _pitchSnap.RowOfFrequency(note.Frequency, _editor.Height) * _zoom;
            SnapHintVisible = true;
        }

        private void ClearSnapHint()
        {
            SnapHintVisible = false;
            SnapHint = string.Empty;
        }
    }
}
