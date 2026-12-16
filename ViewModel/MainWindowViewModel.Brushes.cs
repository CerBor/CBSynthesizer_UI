using CBSynthesizer_UI.ViewModel.Services;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CBSynthesizer_UI.ViewModel
{
    /// <summary>
    /// Кисти: список пресетов из SQLite, выбранный пресет и его параметры.
    /// Вся работа с EF Core и MessageBox'ами из диалогового сервиса.
    /// </summary>
    public sealed partial class MainWindowViewModel
    {
        private bool _syncingBrushUi;
        private List<BrushPreset> _brushes = new List<BrushPreset>();
        private BrushPreset? _selectedBrush;
        private BrushKind _selectedBrushKind;
        private string _brushName = string.Empty;
        private double _brushSize = 2.5;
        private double _brushOpacity = 1.0;
        private double _brushFlow = 0.5;
        private double _brushSpacing = 0.15;
        private string _brushStatus = string.Empty;
        private string _brushDbPath = string.Empty;

        /// <summary>Подписи типов отпечатка для ComboBox (Key — значение для привязки).</summary>
        public KeyValuePair<BrushKind, string>[] BrushKinds { get; } = new[]
        {
            new KeyValuePair<BrushKind, string>(BrushKind.Round, "Круглая (карандаш)"),
            new KeyValuePair<BrushKind, string>(BrushKind.Soft, "Мягкая"),
            new KeyValuePair<BrushKind, string>(BrushKind.Square, "Квадратная"),
            new KeyValuePair<BrushKind, string>(BrushKind.Spray, "Аэрограф (точки)")
        };

        public List<BrushPreset> Brushes
        {
            get => _brushes;
            private set => Set(ref _brushes, value, nameof(Brushes));
        }

        public BrushPreset? SelectedBrush
        {
            get => _selectedBrush;
            set
            {
                if (ReferenceEquals(_selectedBrush, value)) return;

                _selectedBrush = value;
                OnPropertyChanged(nameof(SelectedBrush));

                if (value is not null) ApplyBrush(value);
                BrushStatus = string.Empty;
            }
        }

        public BrushKind SelectedBrushKind
        {
            get => _selectedBrushKind;
            set
            {
                if (!Set(ref _selectedBrushKind, value, nameof(SelectedBrushKind)) || _syncingBrushUi) return;
                _editor.ActiveBrush.Kind = value;
            }
        }

        public string BrushName
        {
            get => _brushName;
            set => Set(ref _brushName, value, nameof(BrushName));
        }

        public double BrushSize
        {
            get => _brushSize;
            set
            {
                if (!Set(ref _brushSize, value, nameof(BrushSize)) || _syncingBrushUi) return;
                _editor.ActiveBrush.Size = value;
            }
        }

        public double BrushOpacity
        {
            get => _brushOpacity;
            set
            {
                if (!Set(ref _brushOpacity, value, nameof(BrushOpacity)) || _syncingBrushUi) return;
                _editor.ActiveBrush.Opacity = value;
            }
        }

        public double BrushFlow
        {
            get => _brushFlow;
            set
            {
                if (!Set(ref _brushFlow, value, nameof(BrushFlow)) || _syncingBrushUi) return;
                _editor.ActiveBrush.Flow = value;
            }
        }

        public double BrushSpacing
        {
            get => _brushSpacing;
            set
            {
                if (!Set(ref _brushSpacing, value, nameof(BrushSpacing)) || _syncingBrushUi) return;
                _editor.ActiveBrush.Spacing = value;
            }
        }

        public double EraserSize
        {
            get => _editor.EraserSize;
            set
            {
                if (_editor.EraserSize == value) return;
                _editor.EraserSize = value;
                OnPropertyChanged(nameof(EraserSize));
            }
        }

        public double EraserHardness
        {
            get => _editor.EraserHardness;
            set
            {
                if (_editor.EraserHardness == value) return;
                _editor.EraserHardness = value;
                OnPropertyChanged(nameof(EraserHardness));
            }
        }

        public double EraserOpacity
        {
            get => _editor.EraserOpacity;
            set
            {
                if (_editor.EraserOpacity == value) return;
                _editor.EraserOpacity = value;
                OnPropertyChanged(nameof(EraserOpacity));
            }
        }

        public string BrushStatus
        {
            get => _brushStatus;
            private set => Set(ref _brushStatus, value, nameof(BrushStatus));
        }

        public string BrushDbPath
        {
            get => _brushDbPath;
            private set => Set(ref _brushDbPath, value, nameof(BrushDbPath));
        }

        private void InitializeBrushDatabase()
        {
            try
            {
                BrushDatabase.Initialize();
                ReloadBrushes();
                BrushDbPath = "БД кистей: " + BrushDatabase.DatabasePath;
            }
            catch (Exception ex)
            {
                ApplyBrush(_editor.ActiveBrush);
                BrushDbPath = "БД недоступна: " + ex.Message;
                _dialogs.ShowWarning(
                    "Не удалось открыть базу кистей. Используются встроенные настройки.\n\n" + ex.Message,
                    "База кистей");
            }
        }

        private void ReloadBrushes(int? selectId = null)
        {
            List<BrushPreset> items;
            using (var db = BrushDatabase.CreateContext())
            {
                items = db.Brushes.AsNoTracking()
                    .OrderByDescending(b => b.IsBuiltIn)
                    .ThenBy(b => b.Id)
                    .ToList();
            }

            Brushes = items;

            BrushPreset? selected = null;
            if (selectId.HasValue)
                selected = items.FirstOrDefault(b => b.Id == selectId.Value);
            selected ??= items.FirstOrDefault();

            SelectedBrush = selected;
        }

        /// <summary>Перенести параметры пресета в поля UI без обратной записи в пресет.</summary>
        private void ApplyBrush(BrushPreset preset)
        {
            _editor.ActiveBrush = preset;

            _syncingBrushUi = true;
            try
            {
                BrushName = preset.Name;
                BrushSize = Math.Clamp(preset.Size, 1, 50);
                BrushOpacity = Math.Clamp(preset.Opacity, 0.05, 1);
                BrushFlow = Math.Clamp(preset.Flow, 0.05, 1);
                BrushSpacing = Math.Clamp(preset.Spacing, 0.02, 1);
                SelectedBrushKind = preset.Kind;
            }
            finally
            {
                _syncingBrushUi = false;
            }
        }

        private void SaveBrush()
        {
            string name = BrushName.Trim();
            if (string.IsNullOrEmpty(name))
            {
                _dialogs.ShowInformation("Введите название кисти.", "Кисти");
                return;
            }

            try
            {
                using var db = BrushDatabase.CreateContext();
                var preset = db.Brushes.FirstOrDefault(b => b.Name == name);
                if (preset is null)
                {
                    preset = new BrushPreset { Name = name, IsBuiltIn = false };
                    db.Brushes.Add(preset);
                }

                preset.Kind = _editor.ActiveBrush.Kind;
                preset.Size = _editor.ActiveBrush.Size;
                preset.Opacity = _editor.ActiveBrush.Opacity;
                preset.Spacing = _editor.ActiveBrush.Spacing;
                preset.Flow = _editor.ActiveBrush.Flow;

                db.SaveChanges();

                ReloadBrushes(preset.Id);
                BrushStatus = $"Кисть «{name}» сохранена.";
            }
            catch (Exception ex)
            {
                _dialogs.ShowError("Не удалось сохранить кисть:\n" + ex.Message, "Кисти");
            }
        }

        private void DeleteBrush()
        {
            BrushPreset brush = _editor.ActiveBrush;

            if (brush.IsBuiltIn)
            {
                _dialogs.ShowInformation("Встроенную кисть удалить нельзя.", "Кисти");
                return;
            }

            if (!_dialogs.Confirm($"Удалить кисть «{brush.Name}»?", "Кисти")) return;

            try
            {
                using var db = BrushDatabase.CreateContext();
                var preset = db.Brushes.Find(brush.Id);
                if (preset is not null)
                {
                    db.Brushes.Remove(preset);
                    db.SaveChanges();
                }

                ReloadBrushes();
                BrushStatus = "Кисть удалена.";
            }
            catch (Exception ex)
            {
                _dialogs.ShowError("Не удалось удалить кисть:\n" + ex.Message, "Кисти");
            }
        }
    }
}
