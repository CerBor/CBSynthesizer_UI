using CBSynthesizer_UI.ViewModel.Services;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CBSynthesizer_UI.ViewModel
{
    /// <summary>
    /// «Холст» спектрограммы: пиксельный буфер чернил, палитра, отпечатки кисти,
    /// undo/redo и запись в <see cref="WriteableBitmap"/>.
    ///
    /// Класс ничего не знает про XAML, мышь и кнопки — его дёргает ViewModel,
    /// а картинку забирает View через привязку. Раньше всё это лежало
    /// в MainWindow.xaml.cs вместе с обработчиками событий.
    /// </summary>
    internal sealed class SpectrogramEditor
    {
        public const int DefaultWidth = 512;
        public const int DefaultHeight = 512;

        // История ограничена и по числу шагов, и по памяти: снимок штриха —
        // это мегабайт, и без лимита долгое рисование съедает сотни мегабайт.
        private const int MaxUndoEntries = 40;
        private const long MaxUndoBytes = 48L * 1024 * 1024;

        // Кисть по умолчанию: пока БД не загрузилась, рисуем «карандашом».
        // Экземпляр на редактор, а не static: слайдеры правят его на месте.
        private readonly BrushPreset _defaultBrush = new()
        {
            Name = "Карандаш",
            Kind = BrushKind.Round,
            Size = 2.5,
            Opacity = 1.0,
            Spacing = 0.15,
            Flow = 0.5
        };

        private sealed class UndoEntry
        {
            public Int32Rect Rect;
            public byte[] Before = Array.Empty<byte>();
            public byte[] After = Array.Empty<byte>();

            public long Bytes => Before.Length + After.Length;
        }

        private readonly Random _rng = new();
        private readonly double[] _inkFactor = new double[256];
        private readonly List<UndoEntry> _undoStack = new();
        private readonly List<UndoEntry> _redoStack = new();
        private readonly byte[] _display;
        private readonly byte[] _eraserMask;
        private readonly Color[] _rowPalette;

        // Снимок холста на время штриха: один буфер на редактор, чтобы
        // каждый штрих не аллоцировал мегабайт в Large Object Heap.
        private readonly byte[] _strokeSnapshot;

        private long _historyBytes;
        private bool _strokeActive;
        private Int32Rect _strokeDirty;
        private Int32Rect _frameDirty;

        public SpectrogramEditor(int width = DefaultWidth, int height = DefaultHeight)
        {
            // Размер проверяем до арифметики: int-переполнение превратило бы
            // «холст на 100 000 px» в отрицательную длину массива.
            if (width <= 0 || height <= 0)
                throw new ArgumentOutOfRangeException(nameof(width), "Размер холста должен быть положительным.");
            if ((long)width * height * 4 > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(width), "Холст слишком большой.");

            Width = width;
            Height = height;

            Pixels = new byte[width * height * 4];
            for (int i = 0; i < Pixels.Length; i += 4)
            {
                Pixels[i + 3] = 255;
                Pixels[i] = Pixels[i + 1] = Pixels[i + 2] = 255;
            }

            _strokeSnapshot = new byte[Pixels.Length];

            _rowPalette = BuildPalette(height);
            BuildInkCurve();

            Bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            _display = new byte[width * height * 4];
            _eraserMask = new byte[width * height];

            ActiveBrush = _defaultBrush;

            ColorizeRegion(0, 0, width, height);
            Bitmap.WritePixels(new Int32Rect(0, 0, width, height), _display, width * 4, 0);
        }

        public int Width { get; }
        public int Height { get; }

        /// <summary>Чернила холста: Bgra32, 255 — белый лист, 0 — плотная заливка.</summary>
        public byte[] Pixels { get; }

        public WriteableBitmap Bitmap { get; }

        public BrushPreset ActiveBrush { get; set; }

        public double EraserSize { get; set; } = 10.0;
        public double EraserOpacity { get; set; } = 1.0;
        public double EraserHardness { get; set; } = 1.0;

        /// <summary>
        /// Привязка строки отпечатка (ось частот). ViewModel подставляет функцию
        /// «строка -> строка ближайшей ноты», когда включён pitch snap.
        /// Применяется к каждому отпечатку, включая промежуточные вдоль штриха.
        /// </summary>
        public Func<double, double>? RowSnap { get; set; }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        // ============================================================
        //  Штрих: начало, отпечатки, конец
        // ============================================================
        public void BeginStroke()
        {
            Buffer.BlockCopy(Pixels, 0, _strokeSnapshot, 0, Pixels.Length);
            _strokeActive = true;
            Array.Clear(_eraserMask, 0, _eraserMask.Length);
            _strokeDirty = default;
            _frameDirty = default;
        }

        /// <summary>Один отпечаток кисти или ластика в точке (cx, cy).</summary>
        public void Stamp(int cx, int cy, bool erase)
        {
            // Привязка по оси частот: двигаем только Y, X и шаг не трогаем.
            if (RowSnap is not null)
                cy = (int)Math.Round(RowSnap(cy));

            BrushPreset brush = ActiveBrush;
            double radius = Math.Max(0.5, erase ? EraserSize : brush.Size);
            Color color = erase ? Colors.White : Colors.Black;
            byte opacity = erase
                ? (byte)Math.Clamp((int)Math.Round(EraserOpacity * 255.0), 1, 255)
                : (byte)Math.Clamp((int)Math.Round(brush.Opacity * 255.0), 1, 255);

            if (!erase && brush.Kind == BrushKind.Spray)
            {
                StampSpray(cx, cy, radius, opacity, color);
                return;
            }

            bool square = !erase && brush.Kind == BrushKind.Square;
            bool soft = !erase && brush.Kind == BrushKind.Soft;

            int r = (int)Math.Ceiling(radius) + 1;
            int x0 = Math.Max(0, cx - r), x1 = Math.Min(Width - 1, cx + r);
            int y0 = Math.Max(0, cy - r), y1 = Math.Min(Height - 1, cy + r);
            if (x1 < x0 || y1 < y0) return;

            double outer = radius + 0.5;

            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    double dx = x - cx, dy = y - cy;
                    double coverage;

                    if (square)
                    {
                        double edge = Math.Max(Math.Abs(dx), Math.Abs(dy));
                        coverage = Math.Clamp(outer - edge, 0.0, 1.0);
                    }
                    else
                    {
                        double dist = Math.Sqrt(dx * dx + dy * dy);
                        if (dist > outer) continue;

                        if (erase)
                        {
                            coverage = EraserCoverage(dist, radius, EraserHardness);
                        }
                        else if (soft)
                        {
                            // Мягкая кисть: затухание от центра к краю.
                            double t = Math.Clamp(dist / radius, 0.0, 1.0);
                            coverage = Math.Pow(1.0 - t, 1.7);
                        }
                        else
                        {
                            // Резкий край с антиалиасингом в 1 пиксель.
                            coverage = Math.Clamp(outer - dist, 0.0, 1.0);
                        }
                    }

                    if (coverage <= 0) continue;

                    byte a = (byte)(coverage * opacity);
                    if (erase)
                        ErasePixel(x, y, a);
                    else
                        BlendPixel(x, y, color.B, color.G, color.R, a);
                }
            }

            MarkDirty(ref _frameDirty, x0, y0, x1, y1);
            MarkDirty(ref _strokeDirty, x0, y0, x1, y1);
        }

        /// <summary>Отпечатки вдоль отрезка с шагом из настроек кисти.</summary>
        public void StrokeLine(int x0, int y0, int x1, int y1, bool erase)
        {
            double dx = x1 - x0, dy = y1 - y0;
            double length = Math.Sqrt(dx * dx + dy * dy);

            if (length < 0.001)
            {
                Stamp(x0, y0, erase);
                return;
            }

            double brushSize = erase ? EraserSize : ActiveBrush.Size;
            double spacing = erase ? 0.15 : Math.Max(0.02, ActiveBrush.Spacing);
            double step = Math.Max(1.0, brushSize * spacing * 2.0);
            int steps = (int)Math.Ceiling(length / step);

            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                int x = (int)Math.Round(x0 + dx * t);
                int y = (int)Math.Round(y0 + dy * t);
                Stamp(x, y, erase);
            }
        }

        /// <summary>Сбросить накопленную «грязную» область в битмап.</summary>
        public void Flush()
        {
            if (_frameDirty.Width <= 0) return;

            int x0 = Math.Max(0, _frameDirty.X);
            int y0 = Math.Max(0, _frameDirty.Y);
            int x1 = Math.Min(Width, _frameDirty.X + _frameDirty.Width);
            int y1 = Math.Min(Height, _frameDirty.Y + _frameDirty.Height);

            _frameDirty = default;
            if (x1 <= x0 || y1 <= y0) return;

            ColorizeRegion(x0, y0, x1, y1);

            Bitmap.WritePixels(
                new Int32Rect(x0, y0, x1 - x0, y1 - y0),
                _display,
                Width * 4,                              // stride всего буфера
                (y0 * Width + x0) * 4);                 // offset от начала буфера
        }

        /// <summary>Завершить штрих и положить его в undo-стек.</summary>
        public void EndStroke()
        {
            if (_strokeActive && _strokeDirty.Width > 0 && _strokeDirty.Height > 0)
            {
                var entry = new UndoEntry
                {
                    Rect = _strokeDirty,
                    Before = ExtractRegion(_strokeSnapshot, _strokeDirty),
                    After = ExtractRegion(Pixels, _strokeDirty)
                };

                ClearRedo();
                _undoStack.Add(entry);
                _historyBytes += entry.Bytes;
                TrimHistory();
            }

            _strokeActive = false;
            _strokeDirty = default;
        }

        // ============================================================
        //  Undo/Redo и сброс холста
        // ============================================================
        public bool Undo()
        {
            // Во время штриха откат сломал бы историю: «до» берётся из снимка
            // начала штриха, а «после» оказалось бы уже откаченным.
            if (_strokeActive) return false;
            if (_undoStack.Count == 0) return false;

            UndoEntry entry = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            PasteRegion(entry.Rect, entry.Before);
            _redoStack.Add(entry);
            return true;
        }

        public bool Redo()
        {
            if (_strokeActive) return false;
            if (_redoStack.Count == 0) return false;

            UndoEntry entry = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            PasteRegion(entry.Rect, entry.After);
            _undoStack.Add(entry);
            return true;
        }

        /// <summary>Очистить холст (белый лист); действие обратимо через Undo.</summary>
        public void Clear()
        {
            if (_strokeActive) return;

            var rect = new Int32Rect(0, 0, Width, Height);
            var after = new byte[Pixels.Length];
            Array.Fill(after, (byte)255);

            var entry = new UndoEntry
            {
                Rect = rect,
                Before = ExtractRegion(Pixels, rect),
                After = after
            };

            ClearRedo();
            _undoStack.Add(entry);
            _historyBytes += entry.Bytes;
            TrimHistory();

            Buffer.BlockCopy(after, 0, Pixels, 0, Pixels.Length);
            _strokeDirty = default;
            _frameDirty = default;
            RedrawAll();
        }

        /// <summary>Заменить чернила холста загруженной спектрограммой.</summary>
        public void LoadPixels(byte[] canvas)
        {
            ArgumentNullException.ThrowIfNull(canvas);
            if (canvas.Length < Pixels.Length)
                throw new ArgumentException("Буфер меньше размера холста.", nameof(canvas));

            Buffer.BlockCopy(canvas, 0, Pixels, 0, Pixels.Length);
            ResetHistory();
            RedrawAll();
        }

        /// <summary>Полная перерисовка битмапа из чернил (после загрузки/очистки).</summary>
        public void RedrawAll()
        {
            ColorizeRegion(0, 0, Width, Height);
            Bitmap.WritePixels(
                new Int32Rect(0, 0, Width, Height), _display, Width * 4, 0);
        }

        /// <summary>Превью для правой панели: уменьшенная копия спектрограммы.</summary>
        public BitmapSource CreatePreview(int previewWidth, int previewHeight)
        {
            byte[] pixels = SpectrogramFile.RenderPreview(
                Pixels, Width, Height, previewWidth, previewHeight);

            var bitmap = BitmapSource.Create(
                previewWidth, previewHeight, 96, 96,
                PixelFormats.Bgra32, null, pixels, previewWidth * 4);
            bitmap.Freeze();
            return bitmap;
        }

        private void ResetHistory()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            _historyBytes = 0;
            _strokeActive = false;
            _strokeDirty = default;
            _frameDirty = default;
        }

        private void ClearRedo()
        {
            foreach (UndoEntry entry in _redoStack)
                _historyBytes -= entry.Bytes;

            _redoStack.Clear();
        }

        /// <summary>Выбросить самые старые шаги, если история переросла лимиты.</summary>
        private void TrimHistory()
        {
            while (_undoStack.Count > MaxUndoEntries || (_historyBytes > MaxUndoBytes && _undoStack.Count > 0))
            {
                UndoEntry oldest = _undoStack[0];
                _undoStack.RemoveAt(0);
                _historyBytes -= oldest.Bytes;
            }
        }

        // ============================================================
        //  Пиксельная математика
        // ============================================================
        private void BlendPixel(int x, int y, byte b, byte g, byte r, byte a)
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
            int i = (y * Width + x) * 4;

            if (a == 255) // сплошной мазок: перекрываем сразу
            {
                Pixels[i] = b;
                Pixels[i + 1] = g;
                Pixels[i + 2] = r;
                Pixels[i + 3] = 255;
                return;
            }

            // Bgra32 = straight alpha: new = old*(1-a) + color*a
            int inv = 255 - a;
            Pixels[i] = (byte)((b * a + Pixels[i] * inv) / 255);
            Pixels[i + 1] = (byte)((g * a + Pixels[i + 1] * inv) / 255);
            Pixels[i + 2] = (byte)((r * a + Pixels[i + 2] * inv) / 255);
            Pixels[i + 3] = 255;
        }

        // Сила ластика на пикселе берётся максимумом по штриху:
        // иначе многократные проходы накапливаются как кисть.
        private void ErasePixel(int x, int y, byte a)
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
            if (a == 0) return;

            int p = y * Width + x;
            if (a <= _eraserMask[p]) return;
            _eraserMask[p] = a;

            int i = p * 4;
            int inv = 255 - a;
            byte[] src = _strokeActive ? _strokeSnapshot : Pixels;

            Pixels[i] = (byte)((255 * a + src[i] * inv) / 255);
            Pixels[i + 1] = (byte)((255 * a + src[i + 1] * inv) / 255);
            Pixels[i + 2] = (byte)((255 * a + src[i + 2] * inv) / 255);
            Pixels[i + 3] = 255;
        }

        // Ластик: внутри радиуса убираем полностью, дальше мягкий спад.
        // hardness = 1 — почти твёрдый край, 0 — плавный градиент.
        private static double EraserCoverage(double distance, double radius, double hardness)
        {
            double outer = radius + 0.5;
            if (distance >= outer) return 0.0;

            double inner = radius * Math.Clamp(hardness, 0.0, 0.999);
            if (distance <= inner) return 1.0;

            double t = Math.Clamp((distance - inner) / (outer - inner), 0.0, 1.0);
            return 1.0 - t * t * (3.0 - 2.0 * t); // smoothstep
        }

        // Аэрограф: сыпет точками внутри радиуса.
        private void StampSpray(int cx, int cy, double radius, byte opacity, Color color)
        {
            int r = (int)Math.Ceiling(radius) + 1;
            int x0 = Math.Max(0, cx - r), x1 = Math.Min(Width - 1, cx + r);
            int y0 = Math.Max(0, cy - r), y1 = Math.Min(Height - 1, cy + r);
            if (x1 < x0 || y1 < y0) return;

            int dots = Math.Max(1, (int)(ActiveBrush.Flow * radius * radius * 1.2));

            for (int i = 0; i < dots; i++)
            {
                double angle = _rng.NextDouble() * Math.PI * 2.0;
                double distance = Math.Sqrt(_rng.NextDouble()) * radius;
                int x = (int)Math.Round(cx + Math.Cos(angle) * distance);
                int y = (int)Math.Round(cy + Math.Sin(angle) * distance);

                double strength = 0.35 + 0.65 * _rng.NextDouble();
                byte a = (byte)Math.Clamp((int)(opacity * strength), 1, 255);
                BlendPixel(x, y, color.B, color.G, color.R, a);
            }

            MarkDirty(ref _frameDirty, x0, y0, x1, y1);
            MarkDirty(ref _strokeDirty, x0, y0, x1, y1);
        }

        private static void MarkDirty(ref Int32Rect dirty, int x0, int y0, int x1, int y1)
        {
            if (dirty.Width == 0)
            {
                dirty = new Int32Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
                return;
            }

            int nx0 = Math.Min(dirty.X, x0);
            int ny0 = Math.Min(dirty.Y, y0);
            int nx1 = Math.Max(dirty.X + dirty.Width - 1, x1);
            int ny1 = Math.Max(dirty.Y + dirty.Height - 1, y1);
            dirty = new Int32Rect(nx0, ny0, nx1 - nx0 + 1, ny1 - ny0 + 1);
        }

        private byte[] ExtractRegion(byte[] src, Int32Rect r)
        {
            var dst = new byte[r.Width * r.Height * 4];
            for (int y = 0; y < r.Height; y++)
            {
                Buffer.BlockCopy(src, ((r.Y + y) * Width + r.X) * 4,
                                 dst, y * r.Width * 4, r.Width * 4);
            }

            return dst;
        }

        private void PasteRegion(Int32Rect r, byte[] region)
        {
            for (int y = 0; y < r.Height; y++)
            {
                Buffer.BlockCopy(region, y * r.Width * 4,
                                 Pixels, ((r.Y + y) * Width + r.X) * 4,
                                 r.Width * 4);
            }

            ColorizeRegion(r.X, r.Y, r.X + r.Width, r.Y + r.Height);
            Bitmap.WritePixels(r, _display, Width * 4, (r.Y * Width + r.X) * 4);
        }

        // ============================================================
        //  Палитра
        // ============================================================
        // Цвет по вертикали: низ — инфраниз, верх — ярко-жёлтый.
        private static readonly (double Pos, byte R, byte G, byte B)[] PaletteStops =
        {
            (0.00, 0x06, 0x05, 0x14),
            (0.07, 0x1e, 0x0a, 0x5a),
            (0.16, 0x24, 0x22, 0xc8),
            (0.27, 0x00, 0x66, 0xff),
            (0.37, 0x00, 0xc8, 0xff),
            (0.45, 0x7a, 0xf0, 0xff),
            (0.50, 0xdc, 0xff, 0xf0),
            (0.56, 0x9a, 0xff, 0x80),
            (0.64, 0x30, 0xe0, 0x20),
            (0.74, 0x90, 0xd8, 0x00),
            (0.85, 0xc0, 0xb0, 0x00),
            (0.93, 0x8a, 0x70, 0x00),
            (1.00, 0x3a, 0x2e, 0x00),
        };

        private static Color[] BuildPalette(int height)
        {
            var palette = new Color[height];
            for (int y = 0; y < height; y++)
            {
                double t = height <= 1 ? 0.0 : (double)y / (height - 1);
                palette[y] = SamplePalette(t);
            }

            return palette;
        }

        private static Color SamplePalette(double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            for (int i = 0; i < PaletteStops.Length - 1; i++)
            {
                var a = PaletteStops[i];
                var b = PaletteStops[i + 1];
                if (t > b.Pos) continue;

                double span = b.Pos - a.Pos;
                double u = span <= 0 ? 0 : (t - a.Pos) / span;
                return Color.FromRgb(Lerp(a.R, b.R, u), Lerp(a.G, b.G, u), Lerp(a.B, b.B, u));
            }

            var last = PaletteStops[^1];
            return Color.FromRgb(last.R, last.G, last.B);
        }

        private static byte Lerp(byte a, byte b, double t)
            => (byte)Math.Round(a + (b - a) * t);

        // Чернила -> свечение палитры. Минимальная яркость (0.03)
        // привязана к чёрному, чтобы «пустой» холст не светился.
        private void BuildInkCurve()
        {
            for (int gray = 0; gray < 256; gray++)
            {
                double ink = (255 - gray) / 255.0;
                double k = Math.Pow(ink, 0.7);
                _inkFactor[gray] = 0.03 + 0.97 * k;
            }
        }

        private void ColorizeRegion(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            x1 = Math.Min(Width, x1);
            y1 = Math.Min(Height, y1);
            if (x1 <= x0 || y1 <= y0) return;

            for (int y = y0; y < y1; y++)
            {
                Color hue = _rowPalette[y];
                double hb = hue.B, hg = hue.G, hr = hue.R;

                for (int x = x0; x < x1; x++)
                {
                    int i = (y * Width + x) * 4;
                    int gray = (Pixels[i] + Pixels[i + 1] + Pixels[i + 2]) / 3;
                    double f = _inkFactor[gray];

                    _display[i] = (byte)(hb * f);       // B
                    _display[i + 1] = (byte)(hg * f);   // G
                    _display[i + 2] = (byte)(hr * f);   // R
                    _display[i + 3] = 255;              // A
                }
            }
        }
    }
}
