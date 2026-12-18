using System.IO;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// Бинарный контейнер спектрограммы (.cbsp).
    ///
    /// Хранит только «количество чернил» каждого пикселя холста:
    /// 0 — бумага, 255 — максимум чернил. Превращение спектрограммы
    /// в звук выполняет отдельный проект (бэкенд), поэтому здесь нет
    /// ни WAV, ни сэмплов, ни воспроизведения.
    /// </summary>
    public static class SpectrogramFile
    {
        public const string Extension = ".cbsp";
        public const string Filter = "Спектрограмма (*.cbsp)|*.cbsp|Все файлы|*.*";

        // magic "CBSP" + version + space + width + height
        private const int HeaderSize = 16;
        private const ushort Version = 1;

        private static readonly byte[] Magic =
            { (byte)'C', (byte)'B', (byte)'S', (byte)'P' };

        /// <summary>
        /// Сохраняет холст (Bgra32, 255 — бумага) в бинарный файл.
        /// </summary>
        public static void Save(byte[] pixels, int width, int height, string path)
        {
            if (pixels is null) throw new ArgumentNullException(nameof(pixels));
            if (width <= 0 || height <= 0)
                throw new ArgumentException("Пустое изображение.");
            if (pixels.Length < (long)width * height * 4)
                throw new ArgumentException("Буфер не соответствует размеру холста.");

            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var writer = new BinaryWriter(stream);

            writer.Write(Magic);
            writer.Write(Version);
            writer.Write((ushort)0);
            writer.Write(width);
            writer.Write(height);

            for (int p = 0; p < width * height; p++)
            {
                int i = p * 4;
                int gray = (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;
                writer.Write((byte)(255 - gray)); // 0 — бумага, 255 — чернила
            }
        }

        /// <summary>
        /// Читает файл и возвращает Bgra32-буфер холста (255 — бумага).
        /// Если размер в файле отличается, изображение масштабируется
        /// ближайшим соседом до width x height.
        /// </summary>
        public static byte[] Load(string path, int width, int height)
        {
            if (width <= 0 || height <= 0)
                throw new ArgumentException("Некорректный размер холста.");

            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < HeaderSize)
                throw new InvalidDataException("Файл слишком короткий для спектрограммы.");

            for (int i = 0; i < Magic.Length; i++)
                if (raw[i] != Magic[i])
                    throw new InvalidDataException("Это не файл спектрограммы (.cbsp).");

            ushort version = BitConverter.ToUInt16(raw, 4);
            if (version != Version)
                throw new InvalidDataException($"Неподдерживаемая версия формата: {version}.");

            int srcWidth = BitConverter.ToInt32(raw, 8);
            int srcHeight = BitConverter.ToInt32(raw, 12);
            if (srcWidth <= 0 || srcHeight <= 0)
                throw new InvalidDataException("Повреждён заголовок спектрограммы.");

            long expected = (long)srcWidth * srcHeight;
            if (raw.Length - HeaderSize < expected)
                throw new InvalidDataException("Файл обрезан: не хватает данных спектрограммы.");

            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                int sy = srcHeight == height ? y : y * srcHeight / height;
                for (int x = 0; x < width; x++)
                {
                    int sx = srcWidth == width ? x : x * srcWidth / width;
                    int ink = raw[HeaderSize + sy * srcWidth + sx];
                    byte gray = (byte)(255 - ink);

                    int i = (y * width + x) * 4;
                    pixels[i] = gray;
                    pixels[i + 1] = gray;
                    pixels[i + 2] = gray;
                    pixels[i + 3] = 255;
                }
            }

            return pixels;
        }

        /// <summary>
        /// Строит изображение-превью спектрограммы (тепловая шкала)
        /// прямо из чернил холста, без анализа звука.
        /// </summary>
        /// <returns>Bgra32-буфер размером outWidth * outHeight * 4.</returns>
        public static byte[] RenderPreview(
            byte[] pixels, int width, int height, int outWidth, int outHeight)
        {
            if (pixels is null) throw new ArgumentNullException(nameof(pixels));
            if (width <= 0 || height <= 0 || outWidth <= 0 || outHeight <= 0)
                throw new ArgumentException("Некорректный размер спектрограммы.");

            var preview = new byte[outWidth * outHeight * 4];

            for (int y = 0; y < outHeight; y++)
            {
                int y0 = y * height / outHeight;
                int y1 = Math.Max(y0 + 1, (y + 1) * height / outHeight);
                if (y1 > height) y1 = height;

                for (int x = 0; x < outWidth; x++)
                {
                    int x0 = x * width / outWidth;
                    int x1 = Math.Max(x0 + 1, (x + 1) * width / outWidth);
                    if (x1 > width) x1 = width;

                    int sum = 0, count = 0;
                    for (int sy = y0; sy < y1; sy++)
                        for (int sx = x0; sx < x1; sx++)
                        {
                            int i = (sy * width + sx) * 4;
                            sum += (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;
                            count++;
                        }

                    int gray = count > 0 ? sum / count : 255;
                    double ink = (255 - gray) / 255.0;
                    HeatColor(Math.Pow(Math.Clamp(ink, 0.0, 1.0), 0.8), out byte b, out byte g, out byte r);

                    int o = (y * outWidth + x) * 4;
                    preview[o] = b;
                    preview[o + 1] = g;
                    preview[o + 2] = r;
                    preview[o + 3] = 255;
                }
            }

            return preview;
        }

        // Цветовая шкала спектрограммы: чёрный -> фиолетовый -> оранжевый -> жёлтый.
        private static readonly (double R, double G, double B)[] HeatStops =
        {
            (0, 0, 0),
            (48, 0, 84),
            (140, 12, 120),
            (220, 80, 30),
            (255, 200, 60),
            (255, 255, 230)
        };

        private static void HeatColor(double t, out byte b, out byte g, out byte r)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            double pos = t * (HeatStops.Length - 1);
            int index = Math.Min((int)pos, HeatStops.Length - 2);
            double u = pos - index;

            var a = HeatStops[index];
            var c = HeatStops[index + 1];

            r = (byte)Math.Round(a.R + (c.R - a.R) * u);
            g = (byte)Math.Round(a.G + (c.G - a.G) * u);
            b = (byte)Math.Round(a.B + (c.B - a.B) * u);
        }
    }
}
