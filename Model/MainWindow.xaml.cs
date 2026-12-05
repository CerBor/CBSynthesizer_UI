using Microsoft.Win32;
using NAudio;
using NAudio.Wave;
using NAudio.WaveFormRenderer;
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
using Point = System.Windows.Point;

namespace CBSynthesizer_UI.Model
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly WaveFormRenderer waveFormRenderer;
        private PeakProvider peakProvider;
        private readonly WaveFormRendererSettings standardSettings;

        //private WriteableBitmap writeableBitmap;
        internal int waveformWidth = 512;
        internal int waveformHeight = 512;

        internal int WaveformWidth => waveformWidth;
        internal int WaveformHeight => waveformHeight;

        public MainWindow()
        {
            InitializeComponent();
            waveFormRenderer = new WaveFormRenderer();
            peakProvider = new MaxPeakProvider();
            standardSettings = new StandardWaveFormRendererSettings() { Name = "Standard", Width=256, BottomHeight=64, BackgroundColor = System.Drawing.Color.Transparent };
            InitializeBitmap(waveformWidth, waveformHeight);

            //writeableBitmap = new WriteableBitmap(waveformWidth, waveformHeight, 96, 96, PixelFormats.Bgra32, null);
            // заливаем белым
            /*var buf = new byte[waveformWidth * waveformHeight * 4];
            for (int i = 0; i < buf.Length; i += 4)
            { buf[i] = 255; buf[i + 1] = 255; buf[i + 2] = 255; buf[i + 3] = 255; }
            writeableBitmap.WritePixels(new Int32Rect(0, 0, waveformWidth, waveformHeight), buf, waveformWidth * 4, 0);*/

            CommandBinding binding = new CommandBinding
            {
                Command = WindowCommands.LoadAudio
            };
            binding.Executed += LoadAudio_Executed;
            loadAudioButton.CommandBindings.Add(binding);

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
        private WriteableBitmap _bitmap;
        private Color[] _rowPalette = Array.Empty<Color>(); // цвет для каждой строки холста
        private readonly double[] _inkFactor = new double[256]; // серый -> яркость

        // ===== Инструмент =====
        private enum ToolKind { Pencil, Eraser, Fill }
        private ToolKind _tool = ToolKind.Pencil;
        private Color _brushColor = Colors.Black;
        private double _brushRadius = 2;   // в пикселях
        private double _zoom = 1.0;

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

        // Круглая кисть с антиалиасингом (falloff в последнем 1px)
        private void StampCircle(int cx, int cy, double radius, Color color)
        {
            int r = (int)Math.Ceiling(radius) + 1;
            int x0 = Math.Max(0, cx - r), x1 = Math.Min(waveformWidth - 1, cx + r);
            int y0 = Math.Max(0, cy - r), y1 = Math.Min(waveformHeight - 1, cy + r);
            if (x1 < x0 || y1 < y0) return;

            double outer = (radius + 0.5) * (radius + 0.5);

            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    double dx = x - cx, dy = y - cy;
                    double d2 = dx * dx + dy * dy;
                    if (d2 > outer) continue;

                    double dist = Math.Sqrt(d2);
                    double coverage = Math.Clamp(radius + 0.5 - dist, 0.0, 1.0);
                    if (coverage <= 0) continue;

                    byte a = (byte)(coverage * 255);
                    BlendPixel(x, y, color.B, color.G, color.R, a);
                }

            MarkDirty(ref _frameDirty, x0, y0, x1, y1);
            MarkDirty(ref _strokeDirty, x0, y0, x1, y1);
        }

        // Линия Брезенхема: ставим круглые штампы в каждой точке
        private void StrokeLine(int x0, int y0, int x1, int y1, Color color)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;

            while (true)
            {
                StampCircle(x0, y0, _brushRadius, color);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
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
            _strokeDirty = default;
            _frameDirty = default;
            _lastBitmapPoint = pt;

            var color = _tool == ToolKind.Eraser ? Colors.White : _brushColor;
            StampCircle((int)pt.X, (int)pt.Y, _brushRadius, color);
            FlushFrame();
        }
        private void waveformDraw_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDrawing) return;
            var pt = GetBitmapPoint(e);

            var color = _tool == ToolKind.Eraser ? Colors.White : _brushColor;
            StrokeLine(
                (int)Math.Round(_lastBitmapPoint.X),
                (int)Math.Round(_lastBitmapPoint.Y),
                (int)Math.Round(pt.X),
                (int)Math.Round(pt.Y),
                color);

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
        }

        private void Redo()
        {
            if (_redoStack.Count == 0) return;
            var e = _redoStack.Pop();
            PasteRegion(e.Rect, e.After);
            _undoStack.Push(e);
            UpdateStatus();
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

        private void LoadAudio_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            //Image image = null;
            OpenFileDialog openFileDialog = new OpenFileDialog
            {
                Title = "Выберите изображение",
                Filter = 
                 "Все файлы|*.mp3",
                Multiselect = false,          // только один файл
                CheckFileExists = true,
                CheckPathExists = true,
                InitialDirectory = @"G:\"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                MessageBox.Show(openFileDialog.FileName);
                try
                {
                    using (var waveStream = new AudioFileReader(openFileDialog.FileName))
                    {
                        waveform.Source = ConvertToBitmapImage(waveFormRenderer.Render(waveStream, peakProvider, standardSettings));
                    }
                }
                catch (Exception exception)
                {
                    MessageBox.Show(exception.Message);
                }
            }
            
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