using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using NAudio.Wave;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using Color = System.Windows.Media.Color;
using Path = System.IO.Path;
using Point = System.Windows.Point;

namespace CBSynthesizer_UI.Model
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        //private WriteableBitmap writeableBitmap;
        internal int waveformWidth = 512;
        internal int waveformHeight = 512;

        internal int WaveformWidth => waveformWidth;
        internal int WaveformHeight => waveformHeight;

        public MainWindow()
        {
            InitializeComponent();
            waveformDraw.Cursor = Cursors.Pen;
            InitializeBitmap(waveformWidth, waveformHeight);
            InitializeBrushDatabase();
            ShowSpectrogram();

            //writeableBitmap = new WriteableBitmap(waveformWidth, waveformHeight, 96, 96, PixelFormats.Bgra32, null);
            // заливаем белым
            /*var buf = new byte[waveformWidth * waveformHeight * 4];
            for (int i = 0; i < buf.Length; i += 4)
            { buf[i] = 255; buf[i + 1] = 255; buf[i + 2] = 255; buf[i + 3] = 255; }
            writeableBitmap.WritePixels(new Int32Rect(0, 0, waveformWidth, waveformHeight), buf, waveformWidth * 4, 0);*/

            CommandBinding undoBinding = new CommandBinding();
            undoBinding.Command = WindowCommands.Undo;
            undoBinding.Executed += Undo_Executed;
            undoBinding.CanExecute += Undo_CanExecute;
            CommandBindings.Add(undoBinding);
            CommandBinding redoBinding = new CommandBinding
            {
                Command = WindowCommands.Redo
            };
            redoBinding.Executed += Redo_Executed;
            redoBinding.CanExecute += Redo_CanExecute;
            CommandBindings.Add(redoBinding);


            //waveformDraw.Source = writeableBitmap;
        }

        private void InitializeBitmap(int w, int h)
        {
            _pixels = new byte[w * h * 4];
            // «Бумага»: 255 — нет чернил, 0 — максимум чернил.
            for (int i = 0; i < _pixels.Length; i += 4)
            {
                _pixels[i + 3] = 255;
                _pixels[i] = _pixels[i + 1] = _pixels[i + 2] = 255;
            }

            _rowPalette = BuildPalette(h);
            BuildInkCurve();

            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            _display = new byte[w * h * 4];
            _eraserMask = new byte[w * h];
            ColorizeRegion(0, 0, w, h);
            _bitmap.WritePixels(new Int32Rect(0, 0, w, h), _display, w * 4, 0);
            waveformDraw.Source = _bitmap;

            _undoStack.Clear();
            _redoStack.Clear();
            UpdateZoom();
            UpdateStatus();
        }

        /*private void DrawDot(int cx, int cy, int radius, byte r, byte g, byte b)
        {
            int x0 = Math.Max(0, cx - radius), x1 = Math.Min(waveformWidth - 1, cx + radius);
            int y0 = Math.Max(0, cy - radius), y1 = Math.Min(waveformHeight - 1, cy + radius);
            int w = x1 - x0 + 1, h = y1 - y0 + 1;
            if (w <= 0 || h <= 0) return;

            var pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int dx = x0 + x - cx, dy = y0 + y - cy;
                    if (dx * dx + dy * dy > radius * radius) continue;
                    int i = (y * w + x) * 4;
                    pixels[i] = b;   // B
                    pixels[i + 1] = g;   // G
                    pixels[i + 2] = r;   // R
                    pixels[i + 3] = 255; // A
                }

            writeableBitmap.WritePixels(new Int32Rect(x0, y0, w, h), pixels, w * 4, 0);
        }*/

        public BitmapImage ConvertToBitmapImage(System.Drawing.Image drawingImage)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                // Сохраняем в поток в формате Bmp или Png
                drawingImage.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Seek(0, SeekOrigin.Begin);

                BitmapImage bitmapImage = new BitmapImage();
                bitmapImage.BeginInit();
                bitmapImage.CacheOption = BitmapCacheOption.OnLoad; // Критически важно: загружаем сразу, чтобы можно было закрыть поток
                bitmapImage.StreamSource = ms;
                bitmapImage.EndInit();
                bitmapImage.Freeze(); // Рекомендуется: повышает производительность, позволяет использовать в других потоках

                return bitmapImage;
            }
        }

        private Point GetBitmapPoint(MouseEventArgs e)
        {
            // waveform имеет Stretch=Fill, Width = waveformWidth*_zoom.
            // GetPosition даёт координаты в локальной системе Image (0..Width),
            // поэтому делим на zoom, чтобы получить пиксель битмапа.
            var p = e.GetPosition(waveformDraw);
            return new Point(p.X / _zoom, p.Y / _zoom);
        }

        // ===== Данные =====
        // _pixels хранит ТОЛЬКО «количество чернил» (оттенки серого):
        // 255 — бумага, 0 — максимум. Цвет пикселям не назначается, он
        // появляется лишь при выводе на экран (см. ColorizeRegion).
        private byte[] _pixels;   // Bgra32: width*height*4, единственный источник правды
        private byte[] _display = null!;  // Bgra32: то, что реально показываем (цвет по градиенту)
        private byte[] _eraserMask = Array.Empty<byte>(); // максимум стирания за текущий штрих
        private WriteableBitmap _bitmap;
        private Color[] _rowPalette = Array.Empty<Color>(); // цвет для каждой строки холста
        private readonly double[] _inkFactor = new double[256]; // серый -> яркость

        // ===== Инструмент =====
        private enum ToolKind { Pencil, Eraser, Fill }
        private ToolKind _tool = ToolKind.Pencil;
        private Color _brushColor = Colors.Black;
        private BrushPreset _activeBrush = new()
        {
            Name = "Карандаш",
            Kind = BrushKind.Round,
            Size = 2.5,
            Opacity = 1.0,
            Spacing = 0.15,
            Flow = 0.5
        };
        private readonly Random _rng = new();
        private bool _updatingBrushUi;
        private double _eraserSize = 10.0;
        private double _eraserOpacity = 1.0;
        private double _eraserHardness = 1.0;
        private double _zoom = 1.0;

        // ===== Спектрограмма =====
        private const int PreviewWidth = 256;
        private const int PreviewHeight = 128;

        // ===== JIT-воспроизведение =====
        private WaveOutEvent? _waveOut;
        private RawSourceWaveStream? _playbackStream;
        private MemoryStream? _pcmStream;

        // ===== Состояние рисования =====
        private bool _isDrawing;
        private Point _lastBitmapPoint;

        // ===== Undo/Redo =====
        private class UndoEntry
        {
            public Int32Rect Rect;
            public byte[] Before;   // содержимое Rect ДО
            public byte[] After;    // содержимое Rect ПОСЛЕ
        }

        private readonly Stack<UndoEntry> _undoStack = new();
        private readonly Stack<UndoEntry> _redoStack = new();
        private byte[] _strokeSnapshot;   // снимок всего _pixels в начале штриха
        private Int32Rect _strokeDirty;      // bbox всего штриха (для Undo)
        private Int32Rect _frameDirty;       // bbox изменений в текущем кадре (для WritePixels)

        // ============================================================
        //  Работа с пикселями
        // ============================================================
        private void BlendPixel(int x, int y, byte b, byte g, byte r, byte a)
        {
            if ((uint)x >= (uint)waveformWidth || (uint)y >= (uint)waveformHeight) return;
            int i = (y * waveformWidth + x) * 4;

            if (a == 255) // быстрый путь: непрозрачная кисть
            {
                _pixels[i] = b;
                _pixels[i + 1] = g;
                _pixels[i + 2] = r;
                _pixels[i + 3] = 255;
                return;
            }

            // Bgra32 = straight alpha: new = old*(1-a) + color*a
            int inv = 255 - a;
            _pixels[i] = (byte)((b * a + _pixels[i] * inv) / 255);
            _pixels[i + 1] = (byte)((g * a + _pixels[i + 1] * inv) / 255);
            _pixels[i + 2] = (byte)((r * a + _pixels[i + 2] * inv) / 255);
            _pixels[i + 3] = 255; // фон непрозрачный
        }

        // Стирание работает от снимка начала штриха и берёт максимум
        // покрытия: прозрачность ластика не «накапливается» при ведении.
        private void ErasePixel(int x, int y, byte a)
        {
            if ((uint)x >= (uint)waveformWidth || (uint)y >= (uint)waveformHeight) return;
            if (a == 0) return;

            int p = y * waveformWidth + x;
            if (a <= _eraserMask[p]) return;
            _eraserMask[p] = a;

            int i = p * 4;
            int inv = 255 - a;
            byte[] src = _strokeSnapshot ?? _pixels;

            _pixels[i] = (byte)((255 * a + src[i] * inv) / 255);
            _pixels[i + 1] = (byte)((255 * a + src[i + 1] * inv) / 255);
            _pixels[i + 2] = (byte)((255 * a + src[i + 2] * inv) / 255);
            _pixels[i + 3] = 255;
        }

        // Ставит один отпечаток активной кисти (или ластика) в точке (cx, cy).
        private void StampBrush(int cx, int cy, bool erase)
        {
            BrushPreset brush = _activeBrush;
            double radius = Math.Max(0.5, erase ? _eraserSize : brush.Size);
            Color color = erase ? Colors.White : _brushColor;
            byte opacity = erase
                ? (byte)Math.Clamp((int)Math.Round(_eraserOpacity * 255.0), 1, 255)
                : (byte)Math.Clamp((int)Math.Round(brush.Opacity * 255.0), 1, 255);

            if (!erase && brush.Kind == BrushKind.Spray)
            {
                StampSpray(cx, cy, radius, opacity, color);
                return;
            }

            bool square = !erase && brush.Kind == BrushKind.Square;
            bool soft = !erase && brush.Kind == BrushKind.Soft;

            int r = (int)Math.Ceiling(radius) + 1;
            int x0 = Math.Max(0, cx - r), x1 = Math.Min(waveformWidth - 1, cx + r);
            int y0 = Math.Max(0, cy - r), y1 = Math.Min(waveformHeight - 1, cy + r);
            if (x1 < x0 || y1 < y0) return;

            double outer = radius + 0.5;

            for (int y = y0; y <= y1; y++)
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
                            coverage = EraserCoverage(dist, radius, _eraserHardness);
                        }
                        else if (soft)
                        {
                            // Плавное затухание от центра к краю.
                            double t = Math.Clamp(dist / radius, 0.0, 1.0);
                            coverage = Math.Pow(1.0 - t, 1.7);
                        }
                        else
                        {
                            // Жёсткий край с антиалиасингом в 1 пиксель.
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

            MarkDirty(ref _frameDirty, x0, y0, x1, y1);
            MarkDirty(ref _strokeDirty, x0, y0, x1, y1);
        }

        // Ластик: жёсткость управляет шириной мягкого края.
        // hardness = 1 — почти жёсткий край, 0 — плавное затухание от центра.
        private static double EraserCoverage(double distance, double radius, double hardness)
        {
            double outer = radius + 0.5;
            if (distance >= outer) return 0.0;

            double inner = radius * Math.Clamp(hardness, 0.0, 0.999);
            if (distance <= inner) return 1.0;

            double t = Math.Clamp((distance - inner) / (outer - inner), 0.0, 1.0);
            return 1.0 - t * t * (3.0 - 2.0 * t); // smoothstep
        }

        // Аэрограф: облако случайных точек внутри радиуса.
        private void StampSpray(int cx, int cy, double radius, byte opacity, Color color)
        {
            int r = (int)Math.Ceiling(radius) + 1;
            int x0 = Math.Max(0, cx - r), x1 = Math.Min(waveformWidth - 1, cx + r);
            int y0 = Math.Max(0, cy - r), y1 = Math.Min(waveformHeight - 1, cy + r);
            if (x1 < x0 || y1 < y0) return;

            int dots = Math.Max(1, (int)(_activeBrush.Flow * radius * radius * 1.2));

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

        // Линия с учётом шага кисти.
        private void StrokeLine(int x0, int y0, int x1, int y1, bool erase)
        {
            double dx = x1 - x0, dy = y1 - y0;
            double length = Math.Sqrt(dx * dx + dy * dy);

            if (length < 0.001)
            {
                StampBrush(x0, y0, erase);
                return;
            }

            double brushSize = erase ? _eraserSize : _activeBrush.Size;
            double spacing = erase ? 0.15 : Math.Max(0.02, _activeBrush.Spacing);
            double step = Math.Max(1.0, brushSize * spacing * 2.0);
            int steps = (int)Math.Ceiling(length / step);

            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                int x = (int)Math.Round(x0 + dx * t);
                int y = (int)Math.Round(y0 + dy * t);
                StampBrush(x, y, erase);
            }
        }

        // Заливка (стек-based flood fill)
        private bool FloodFill(int sx, int sy, Color fill)
        {
            int i0 = (sy * waveformWidth + sx) * 4;
            byte tb = _pixels[i0], tg = _pixels[i0 + 1], tr = _pixels[i0 + 2];
            if (tb == fill.B && tg == fill.G && tr == fill.R) return false;

            var stack = new Stack<(int x, int y)>();
            stack.Push((sx, sy));
            bool any = false;

            while (stack.Count > 0)
            {
                var (x, y) = stack.Pop();
                if ((uint)x >= (uint)waveformWidth || (uint)y >= (uint)waveformHeight) continue;
                int i = (y * waveformWidth + x) * 4;
                if (_pixels[i] != tb || _pixels[i + 1] != tg || _pixels[i + 2] != tr) continue;

                _pixels[i] = fill.B;
                _pixels[i + 1] = fill.G;
                _pixels[i + 2] = fill.R;
                _pixels[i + 3] = 255;
                any = true;

                stack.Push((x + 1, y));
                stack.Push((x - 1, y));
                stack.Push((x, y + 1));
                stack.Push((x, y - 1));
            }
            return any;
        }

        // ============================================================
        //  Dirty-регионы и WritePixels
        // ============================================================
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

        // Заливаем накопленный _frameDirty в WriteableBitmap.
        // Хитрость: stride = waveformWidth*4, offset указывает на верхнюю левую точку региона,
        // поэтому не нужен промежуточный буфер.
        private void FlushFrame()
        {
            if (_frameDirty.Width <= 0) return;

            int x0 = Math.Max(0, _frameDirty.X);
            int y0 = Math.Max(0, _frameDirty.Y);
            int x1 = Math.Min(waveformWidth, _frameDirty.X + _frameDirty.Width);
            int y1 = Math.Min(waveformHeight, _frameDirty.Y + _frameDirty.Height);

            _frameDirty = default;
            if (x1 <= x0 || y1 <= y0) return;

            ColorizeRegion(x0, y0, x1, y1);

            _bitmap.WritePixels(
                new Int32Rect(x0, y0, x1 - x0, y1 - y0),
                _display,
                waveformWidth * 4,                                 // stride буфера отображения
                (y0 * waveformWidth + x0) * 4);                    // offset до нужной точки
        }

        // ============================================================
        //  Градиент отображения
        // ============================================================
        // Цвета подобраны по референсу: сверху сине-фиолетовый, ближе к
        // середине — циан/белый, ниже — зелёный и жёлто-оливковый.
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

        // Кривая «количество чернил -> яркость». Небольшая подложка (0.03)
        // оставляет у фона едва заметный оттенок строки, как на референсе.
        private void BuildInkCurve()
        {
            for (int gray = 0; gray < 256; gray++)
            {
                double ink = (255 - gray) / 255.0;
                double k = Math.Pow(ink, 0.7);
                _inkFactor[gray] = 0.03 + 0.97 * k;
            }
        }

        // Пересчитывает цвет для прямоугольной области из _pixels в _display.
        // Сами пиксели (_pixels) при этом не меняются — меняется только
        // отображение: оттенок берётся из вертикального градиента, а
        // яркость — из «количества чернил» в пикселе.
        private void ColorizeRegion(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            x1 = Math.Min(waveformWidth, x1);
            y1 = Math.Min(waveformHeight, y1);
            if (x1 <= x0 || y1 <= y0) return;

            for (int y = y0; y < y1; y++)
            {
                Color hue = _rowPalette[y];
                double hb = hue.B, hg = hue.G, hr = hue.R;

                for (int x = x0; x < x1; x++)
                {
                    int i = (y * waveformWidth + x) * 4;
                    int gray = (_pixels[i] + _pixels[i + 1] + _pixels[i + 2]) / 3;
                    double f = _inkFactor[gray];

                    _display[i] = (byte)(hb * f);       // B
                    _display[i + 1] = (byte)(hg * f);   // G
                    _display[i + 2] = (byte)(hr * f);   // R
                    _display[i + 3] = 255;              // A
                }
            }
        }

        private void waveformDraw_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            var pt = GetBitmapPoint(e);
            if (pt.X < 0 || pt.Y < 0 || pt.X >= waveformWidth || pt.Y >= waveformHeight) return;

            // ---- Заливка ----
            /*if (_tool == ToolKind.Fill)
            {
                var before = (byte[])_pixels.Clone();
                if (FloodFill((int)pt.X, (int)pt.Y, _brushColor))
                {
                    var after = (byte[])_pixels.Clone();
                    PushUndo(new UndoEntry
                    {
                        Rect = new Int32Rect(0, 0, waveformWidth, waveformHeight),
                        Before = before,
                        After = after
                    });
                    _bitmap.WritePixels(
                        new Int32Rect(0, 0, waveformWidth, waveformHeight), _pixels, waveformWidth * 4, 0);
                }
                return;
            }*/

            // ---- Кисть / ластик ----
            _isDrawing = true;
            waveformDraw.CaptureMouse();

            _strokeSnapshot = (byte[])_pixels.Clone();
            Array.Clear(_eraserMask, 0, _eraserMask.Length);
            _strokeDirty = default;
            _frameDirty = default;
            _lastBitmapPoint = pt;

            bool erase = _tool == ToolKind.Eraser;
            StampBrush((int)pt.X, (int)pt.Y, erase);
            FlushFrame();
        }
        private void waveformDraw_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDrawing) return;
            var pt = GetBitmapPoint(e);

            bool erase = _tool == ToolKind.Eraser;
            StrokeLine(
                (int)Math.Round(_lastBitmapPoint.X),
                (int)Math.Round(_lastBitmapPoint.Y),
                (int)Math.Round(pt.X),
                (int)Math.Round(pt.Y),
                erase);

            _lastBitmapPoint = pt;
            FlushFrame();
        }

        private void waveformDraw_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDrawing) return;
            _isDrawing = false;
            waveformDraw.ReleaseMouseCapture();

            if (_strokeDirty.Width > 0 && _strokeDirty.Height > 0)
            {
                var before = ExtractRegion(_strokeSnapshot, _strokeDirty);
                var after = ExtractRegion(_pixels, _strokeDirty);
                PushUndo(new UndoEntry
                {
                    Rect = _strokeDirty,
                    Before = before,
                    After = after
                });
            }

            _strokeSnapshot = null;
            _strokeDirty = default;

            ShowSpectrogram();
        }

        // ============================================================
        //  Undo/Redo
        // ============================================================
        private void PushUndo(UndoEntry entry)
        {
            _undoStack.Push(entry);
            _redoStack.Clear();
            UpdateStatus();
        }

        private void Undo()
        {
            if (_undoStack.Count == 0) return;
            var e = _undoStack.Pop();
            PasteRegion(e.Rect, e.Before);
            _redoStack.Push(e);
            UpdateStatus();
            ShowSpectrogram();
        }

        private void Redo()
        {
            if (_redoStack.Count == 0) return;
            var e = _redoStack.Pop();
            PasteRegion(e.Rect, e.After);
            _undoStack.Push(e);
            UpdateStatus();
            ShowSpectrogram();
        }

        private void Undo_Executed(object sender, ExecutedRoutedEventArgs e) => Undo();
        private void Redo_Executed(object sender, ExecutedRoutedEventArgs e) => Redo();
        private void Undo_CanExecute(object sender, CanExecuteRoutedEventArgs e)
            => e.CanExecute = _undoStack.Count > 0;
        private void Redo_CanExecute(object sender, CanExecuteRoutedEventArgs e)
            => e.CanExecute = _redoStack.Count > 0;

        private byte[] ExtractRegion(byte[] src, Int32Rect r)
        {
            var dst = new byte[r.Width * r.Height * 4];
            for (int y = 0; y < r.Height; y++)
                Buffer.BlockCopy(src, ((r.Y + y) * waveformWidth + r.X) * 4,
                                 dst, y * r.Width * 4, r.Width * 4);
            return dst;
        }

        private void PasteRegion(Int32Rect r, byte[] region)
        {
            for (int y = 0; y < r.Height; y++)
                Buffer.BlockCopy(region, y * r.Width * 4,
                                 _pixels, ((r.Y + y) * waveformWidth + r.X) * 4,
                                 r.Width * 4);

            ColorizeRegion(r.X, r.Y, r.X + r.Width, r.Y + r.Height);
            _bitmap.WritePixels(r, _display, waveformWidth * 4,
                                (r.Y * waveformWidth + r.X) * 4);
        }

        // ============================================================
        //  Кисти и база данных (EF Core / SQLite)
        // ============================================================
        private void InitializeBrushDatabase()
        {
            brushKindComboBox.ItemsSource = new[]
            {
                new KeyValuePair<BrushKind, string>(BrushKind.Round, "Круглая (карандаш)"),
                new KeyValuePair<BrushKind, string>(BrushKind.Soft, "Мягкая"),
                new KeyValuePair<BrushKind, string>(BrushKind.Square, "Квадратная"),
                new KeyValuePair<BrushKind, string>(BrushKind.Spray, "Аэрограф (точки)"),
                new KeyValuePair<BrushKind, string>(BrushKind.Marker, "Маркер")
            };
            brushKindComboBox.DisplayMemberPath = "Value";
            brushKindComboBox.SelectedValuePath = "Key";

            try
            {
                BrushDatabase.Initialize();
                ReloadBrushes();
                brushDbPathText.Text = "БД кистей: " + BrushDatabase.DatabasePath;
            }
            catch (Exception ex)
            {
                ApplyBrushToControls(_activeBrush);
                brushDbPathText.Text = "БД недоступна: " + ex.Message;
                MessageBox.Show(
                    "Не удалось открыть базу кистей. Используются встроенные настройки.\n\n" + ex.Message,
                    "База кистей",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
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

            _updatingBrushUi = true;
            brushComboBox.ItemsSource = items;
            brushComboBox.DisplayMemberPath = nameof(BrushPreset.Name);

            BrushPreset? selected = null;
            if (selectId.HasValue)
                selected = items.FirstOrDefault(b => b.Id == selectId.Value);
            selected ??= items.FirstOrDefault();

            brushComboBox.SelectedItem = selected;
            _updatingBrushUi = false;

            if (selected != null)
                ApplyBrushToControls(selected);
        }

        private void ApplyBrushToControls(BrushPreset preset)
        {
            _activeBrush = preset;

            _updatingBrushUi = true;
            brushNameTextBox.Text = preset.Name;
            brushSizeSlider.Value = Math.Clamp(preset.Size, brushSizeSlider.Minimum, brushSizeSlider.Maximum);
            brushOpacitySlider.Value = Math.Clamp(preset.Opacity, brushOpacitySlider.Minimum, brushOpacitySlider.Maximum);
            brushFlowSlider.Value = Math.Clamp(preset.Flow, brushFlowSlider.Minimum, brushFlowSlider.Maximum);
            brushSpacingSlider.Value = Math.Clamp(preset.Spacing, brushSpacingSlider.Minimum, brushSpacingSlider.Maximum);
            brushKindComboBox.SelectedValue = preset.Kind;
            _updatingBrushUi = false;
        }

        private void brushComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingBrushUi) return;
            if (brushComboBox.SelectedItem is BrushPreset preset)
            {
                ApplyBrushToControls(preset);
                brushStatusText.Text = string.Empty;
            }
        }

        private void brushKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingBrushUi) return;
            if (brushKindComboBox.SelectedValue is BrushKind kind)
                _activeBrush.Kind = kind;
        }

        private void Tool_Checked(object sender, RoutedEventArgs e)
        {
            _tool = eraserToolButton?.IsChecked == true ? ToolKind.Eraser : ToolKind.Pencil;

            if (waveformDraw != null)
                waveformDraw.Cursor = _tool == ToolKind.Eraser ? Cursors.Cross : Cursors.Pen;

            bool eraser = _tool == ToolKind.Eraser;
            if (brushSettingsPanel != null)
                brushSettingsPanel.Visibility = eraser ? Visibility.Collapsed : Visibility.Visible;
            if (eraserSettingsPanel != null)
                eraserSettingsPanel.Visibility = eraser ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (Keyboard.FocusedElement is TextBox) return;

            if (e.Key == Key.B)
            {
                pencilToolButton.IsChecked = true;
                e.Handled = true;
            }
            else if (e.Key == Key.E)
            {
                eraserToolButton.IsChecked = true;
                e.Handled = true;
            }
        }

        private void brushSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingBrushUi) return;
            _activeBrush.Size = e.NewValue;
        }

        private void brushOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingBrushUi) return;
            _activeBrush.Opacity = e.NewValue;
        }

        private void brushFlowSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingBrushUi) return;
            _activeBrush.Flow = e.NewValue;
        }

        private void brushSpacingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingBrushUi) return;
            _activeBrush.Spacing = e.NewValue;
        }

        private void eraserSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _eraserSize = e.NewValue;
        }

        private void eraserOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _eraserOpacity = e.NewValue;
        }

        private void eraserHardnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _eraserHardness = e.NewValue;
        }

        private void SaveBrush_Click(object sender, RoutedEventArgs e)
        {
            string name = brushNameTextBox.Text.Trim();
            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show("Введите название кисти.", "Кисти", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                using var db = BrushDatabase.CreateContext();
                var preset = db.Brushes.FirstOrDefault(b => b.Name == name);
                if (preset == null)
                {
                    preset = new BrushPreset { Name = name, IsBuiltIn = false };
                    db.Brushes.Add(preset);
                }

                preset.Kind = _activeBrush.Kind;
                preset.Size = _activeBrush.Size;
                preset.Opacity = _activeBrush.Opacity;
                preset.Spacing = _activeBrush.Spacing;
                preset.Flow = _activeBrush.Flow;

                db.SaveChanges();

                ReloadBrushes(preset.Id);
                brushStatusText.Text = $"Кисть «{name}» сохранена.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось сохранить кисть:\n" + ex.Message,
                    "Кисти", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DeleteBrush_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBrush.IsBuiltIn)
            {
                MessageBox.Show("Встроенную кисть удалить нельзя.", "Кисти",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var answer = MessageBox.Show($"Удалить кисть «{_activeBrush.Name}»?", "Кисти",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            try
            {
                using var db = BrushDatabase.CreateContext();
                var preset = db.Brushes.Find(_activeBrush.Id);
                if (preset != null)
                {
                    db.Brushes.Remove(preset);
                    db.SaveChanges();
                }

                ReloadBrushes();
                brushStatusText.Text = "Кисть удалена.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось удалить кисть:\n" + ex.Message,
                    "Кисти", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ============================================================
        //  Сохранение и загрузка спектрограммы (бинарный формат)
        // ============================================================
        private void SaveSpectrogram_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Сохранить спектрограмму",
                Filter = SpectrogramFile.Filter,
                DefaultExt = SpectrogramFile.Extension,
                AddExtension = true,
                FileName = "spectrogram" + SpectrogramFile.Extension,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;

                SpectrogramFile.Save(_pixels, waveformWidth, waveformHeight, dialog.FileName);

                audioStatusText.Text =
                    "Сохранено: " + Path.GetFileName(dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось сохранить спектрограмму:\n" + ex.Message,
                    "Спектрограмма", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void LoadSpectrogram_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Загрузить спектрограмму",
                Filter = SpectrogramFile.Filter,
                CheckFileExists = true,
                CheckPathExists = true
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                StopPlayback();
                Mouse.OverrideCursor = Cursors.Wait;

                byte[] canvas = SpectrogramFile.Load(
                    dialog.FileName, waveformWidth, waveformHeight);

                Buffer.BlockCopy(canvas, 0, _pixels, 0, _pixels.Length);

                _undoStack.Clear();
                _redoStack.Clear();
                _strokeSnapshot = null;
                _frameDirty = default;
                _strokeDirty = default;

                ColorizeRegion(0, 0, waveformWidth, waveformHeight);
                _bitmap.WritePixels(
                    new Int32Rect(0, 0, waveformWidth, waveformHeight),
                    _display, waveformWidth * 4, 0);

                ShowSpectrogram();

                audioStatusText.Text =
                    "Загружено: " + Path.GetFileName(dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось загрузить спектрограмму:\n" + ex.Message,
                    "Спектрограмма", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        // Превью спектрограммы строится прямо из чернил холста.
        private void ShowSpectrogram()
        {
            byte[] pixels = SpectrogramFile.RenderPreview(
                _pixels, waveformWidth, waveformHeight, PreviewWidth, PreviewHeight);

            var bitmap = BitmapSource.Create(
                PreviewWidth, PreviewHeight, 96, 96,
                PixelFormats.Bgra32, null, pixels, PreviewWidth * 4);
            bitmap.Freeze();

            waveform.Source = bitmap;
        }

        // ============================================================
        //  JIT-воспроизведение (синтез в память, без файлов)
        // ============================================================
        private void PlayAudio_Click(object sender, RoutedEventArgs e)
        {
            if (_waveOut != null)
            {
                StopPlayback();
                audioStatusText.Text = "Проигрывание остановлено.";
                return;
            }

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;

                var watch = Stopwatch.StartNew();
                short[] pcm = SpectrogramSynth.Synthesize(_pixels, waveformWidth, waveformHeight);
                watch.Stop();

                var bytes = new byte[pcm.Length * 2];
                Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);

                _pcmStream = new MemoryStream(bytes, writable: false);
                _playbackStream = new RawSourceWaveStream(
                    _pcmStream, new WaveFormat(SpectrogramSynth.SampleRate, 16, 1));

                _waveOut = new WaveOutEvent();
                _waveOut.PlaybackStopped += PlaybackStopped;
                _waveOut.Init(_playbackStream);
                _waveOut.Play();

                playAudioButton.Content = "Остановить";
                audioStatusText.Text =
                    $"Проигрывание · {pcm.Length / (double)SpectrogramSynth.SampleRate:F2} с · " +
                    $"44100 Гц · моно 16 бит\nСинтез: {watch.ElapsedMilliseconds} мс";
            }
            catch (Exception ex)
            {
                StopPlayback();
                MessageBox.Show("Не удалось воспроизвести спектрограмму:\n" + ex.Message,
                    "Спектрограмма", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void PlaybackStopped(object? sender, StoppedEventArgs e)
        {
            // Событие приходит из аудиопотока — возвращаемся в UI-поток.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                StopPlayback();

                if (e.Exception != null)
                {
                    MessageBox.Show("Ошибка воспроизведения:\n" + e.Exception.Message,
                        "Спектрограмма", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                else
                {
                    audioStatusText.Text = "Проигрывание завершено.";
                }
            }));
        }

        private void StopPlayback()
        {
            var waveOut = _waveOut;
            _waveOut = null;
            if (waveOut != null)
            {
                waveOut.PlaybackStopped -= PlaybackStopped;
                try { waveOut.Stop(); } catch { /* устройство уже закрыто */ }
                waveOut.Dispose();
            }

            _playbackStream?.Dispose();
            _playbackStream = null;
            _pcmStream?.Dispose();
            _pcmStream = null;

            if (playAudioButton != null)
                playAudioButton.Content = "Прослушать";
        }

        protected override void OnClosed(EventArgs e)
        {
            StopPlayback();
            base.OnClosed(e);
        }

        private void UpdateZoom()
        {
            waveformDraw.Width = waveformWidth * _zoom;
            waveformDraw.Height = waveformHeight * _zoom;
            //zoomText.Text = $"Масштаб: {_zoom * 100:F0}%";
        }

        private void UpdateStatus()
        {
            //
        }
    }
}