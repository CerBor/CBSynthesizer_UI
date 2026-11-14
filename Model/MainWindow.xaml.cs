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

        private WriteableBitmap writeableBitmap;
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

            writeableBitmap = new WriteableBitmap(waveformWidth, waveformHeight, 96, 96, PixelFormats.Bgra32, null);
            // заливаем белым
            var buf = new byte[waveformWidth * waveformHeight * 4];
            for (int i = 0; i < buf.Length; i += 4)
            { buf[i] = 255; buf[i + 1] = 255; buf[i + 2] = 255; buf[i + 3] = 255; }
            writeableBitmap.WritePixels(new Int32Rect(0, 0, waveformWidth, waveformHeight), buf, waveformWidth * 4, 0);

            CommandBinding binding = new CommandBinding();
            binding.Command = WindowCommands.LoadAudio;
            binding.Executed += LoadAudio_Executed;
            loadAudioButton.CommandBindings.Add(binding);

            waveformDraw.Source = writeableBitmap;
        }
        private void DrawDot(int cx, int cy, int radius, byte r, byte g, byte b)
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
        }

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
            // imageControl имеет Stretch=Fill, Width = _width*_zoom.
            // GetPosition даёт координаты в локальной системе Image (0..Width),
            // поэтому делим на zoom, чтобы получить пиксель битмапа.
            var p = e.GetPosition(imageControl);
            return new Point(p.X / _zoom, p.Y / _zoom);
        }

        private readonly Stack<UndoEntry> _undoStack = new();
        private readonly Stack<UndoEntry> _redoStack = new();
        private byte[] _strokeSnapshot;   // снимок всего _pixels в начале штриха
        private Int32Rect _strokeDirty;      // bbox всего штриха (для Undo)
        private Int32Rect _frameDirty;       // bbox изменений в текущем кадре (для WritePixels)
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
            //_isDrawing = true;
            waveformDraw.CaptureMouse();

            _strokeSnapshot = (byte[])_pixels.Clone();
            _strokeDirty = default;
            _frameDirty = default;
            _lastBitmapPoint = pt;

            var color = _tool == ToolKind.Eraser ? Colors.White : _brushColor;
            StampCircle((int)pt.X, (int)pt.Y, _brushRadius, color);
            FlushFrame();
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
    }
}