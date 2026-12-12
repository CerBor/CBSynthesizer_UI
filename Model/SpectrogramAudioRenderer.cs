using NAudio.Wave;

namespace CBSynthesizer_UI.Model
{
    /// <summary>
    /// Превращает нарисованное изображение в звук, трактуя его как
    /// спектрограмму: ось X — время, ось Y — частота, яркость — амплитуда.
    ///
    /// Используется обратное STFT: для каждого столбца строится спектр,
    /// затем кадры перекрываются окном Ханна и суммируются.
    /// </summary>
    public static class SpectrogramAudioRenderer
    {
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

        /// <param name="pixels">Bgra32-буфер, где 255 — «бумага», 0 — максимум чернил.</param>
        /// <param name="width">Ширина изображения (число кадров).</param>
        /// <param name="height">Высота изображения (число частотных полос).</param>
        /// <returns>Длительность получившегося файла в секундах.</returns>
        public static double RenderWav(
            byte[] pixels,
            int width,
            int height,
            string outputPath,
            int sampleRate = 44100,
            int fftSize = 1024,
            int hopSize = 256)
        {
            if (pixels is null) throw new ArgumentNullException(nameof(pixels));
            if (width <= 0 || height <= 0) throw new ArgumentException("Пустое изображение.");
            if ((fftSize & (fftSize - 1)) != 0) throw new ArgumentException("fftSize должен быть степенью двойки.", nameof(fftSize));
            if (hopSize <= 0 || hopSize > fftSize) throw new ArgumentException("Некорректный hopSize.", nameof(hopSize));

            int half = fftSize / 2;
            int totalSamples = (width - 1) * hopSize + fftSize;

            var output = new double[totalSamples];
            var windowSum = new double[totalSamples];

            var window = new double[fftSize];
            for (int n = 0; n < fftSize; n++)
                window[n] = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * n / (fftSize - 1));

            var re = new double[fftSize];
            var im = new double[fftSize];
            var phase = new double[half];
            double phaseStep = 2.0 * Math.PI * hopSize / fftSize;

            for (int frame = 0; frame < width; frame++)
            {
                Array.Clear(re, 0, fftSize);
                Array.Clear(im, 0, fftSize);

                for (int row = 0; row < height; row++)
                {
                    int i = (row * width + frame) * 4;
                    int gray = (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;
                    double ink = (255 - gray) / 255.0;
                    if (ink <= 0.01) continue;

                    // Верх изображения — высокие частоты, низ — низкие.
                    double t = height <= 1 ? 1.0 : 1.0 - (double)row / (height - 1);
                    int bin = 1 + (int)Math.Round(t * (half - 2));
                    if (bin < 1 || bin >= half) continue;

                    double magnitude = Math.Pow(ink, 1.4);
                    // Немного поднимаем высокие частоты, чтобы они не терялись.
                    magnitude *= 1.0 + 1.4 * t;

                    double ph = phase[bin];
                    re[bin] += magnitude * Math.Cos(ph);
                    im[bin] += magnitude * Math.Sin(ph);
                }

                // Симметрия для вещественного сигнала.
                for (int k = 1; k < half; k++)
                {
                    re[fftSize - k] = re[k];
                    im[fftSize - k] = -im[k];
                }

                Fft.Transform(re, im, inverse: true);

                int offset = frame * hopSize;
                for (int n = 0; n < fftSize; n++)
                {
                    double w = window[n];
                    output[offset + n] += re[n] * w;
                    windowSum[offset + n] += w;
                }

                for (int k = 1; k < half; k++)
                    phase[k] += phaseStep * k;
            }

            // Нормируем перекрытие окон и находим пик.
            double peak = 0.0;
            for (int i = 0; i < totalSamples; i++)
            {
                if (windowSum[i] > 1e-9)
                    output[i] /= windowSum[i];
                peak = Math.Max(peak, Math.Abs(output[i]));
            }

            if (peak < 1e-9)
                peak = 1.0;

            double gain = 0.85 / peak;
            int fadeSamples = Math.Min(sampleRate / 50, totalSamples / 2); // ~20 мс

            var pcm = new byte[totalSamples * 2];
            for (int i = 0; i < totalSamples; i++)
            {
                double value = output[i] * gain;

                if (fadeSamples > 0)
                {
                    if (i < fadeSamples)
                        value *= (double)i / fadeSamples;
                    else if (i >= totalSamples - fadeSamples)
                        value *= (double)(totalSamples - 1 - i) / fadeSamples;
                }

                value = Math.Clamp(value, -1.0, 1.0);
                short sample = (short)Math.Round(value * short.MaxValue);
                pcm[i * 2] = (byte)(sample & 0xFF);
                pcm[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
            }

            using var writer = new WaveFileWriter(outputPath, new WaveFormat(sampleRate, 16, 1));
            writer.Write(pcm, 0, pcm.Length);
            writer.Flush();

            return (double)totalSamples / sampleRate;
        }

        /// <summary>
        /// Строит спектрограмму готового WAV-файла для отображения.
        /// Ось X — время, ось Y — частота (сверху высокие), цвет — громкость.
        /// </summary>
        /// <returns>Bgra32-буфер размером width * height * 4.</returns>
        public static byte[] ComputeSpectrogram(string wavPath, int width, int height)
        {
            if (width <= 0 || height <= 0)
                throw new ArgumentException("Некорректный размер спектрограммы.");

            float[] samples;
            using (var reader = new AudioFileReader(wavPath))
            {
                int total = (int)Math.Min(int.MaxValue, reader.Length / 4);
                if (total <= 0) return new byte[width * height * 4];

                samples = new float[total];
                int read = 0;
                while (read < total)
                {
                    int n = reader.Read(samples, read, total - read);
                    if (n <= 0) break;
                    read += n;
                }

                if (read < total) Array.Resize(ref samples, read);
            }

            if (samples.Length == 0) return new byte[width * height * 4];

            int fftSize = 1024;
            while (fftSize > samples.Length && fftSize > 64) fftSize >>= 1;

            int half = fftSize / 2;
            var window = new double[fftSize];
            for (int n = 0; n < fftSize; n++)
                window[n] = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * n / (fftSize - 1));

            var re = new double[fftSize];
            var im = new double[fftSize];
            var db = new double[width * height];
            double maxDb = double.NegativeInfinity;

            for (int x = 0; x < width; x++)
            {
                Array.Clear(re, 0, fftSize);
                Array.Clear(im, 0, fftSize);

                int center = (int)((long)x * (samples.Length - 1) / Math.Max(1, width - 1));
                int start = center - fftSize / 2;

                for (int n = 0; n < fftSize; n++)
                {
                    int index = start + n;
                    if (index < 0 || index >= samples.Length) continue;
                    re[n] = samples[index] * window[n];
                }

                Fft.Transform(re, im, inverse: false);

                for (int row = 0; row < height; row++)
                {
                    double fraction = height <= 1 ? 0.0 : 1.0 - (double)row / (height - 1);
                    int bin = (int)Math.Round(fraction * half);
                    if (bin < 1) bin = 1;
                    if (bin >= half) bin = half - 1;

                    double magnitude = Math.Sqrt(re[bin] * re[bin] + im[bin] * im[bin]);
                    double value = 20.0 * Math.Log10(magnitude + 1e-9);
                    db[row * width + x] = value;
                    if (value > maxDb) maxDb = value;
                }
            }

            double floorDb = maxDb - 80.0;
            var pixels = new byte[width * height * 4];

            for (int row = 0; row < height; row++)
                for (int x = 0; x < width; x++)
                {
                    double t = maxDb <= floorDb
                        ? 0.0
                        : (db[row * width + x] - floorDb) / (maxDb - floorDb);
                    t = Math.Pow(Math.Clamp(t, 0.0, 1.0), 0.8);

                    HeatColor(t, out byte b, out byte g, out byte r);
                    int i = (row * width + x) * 4;
                    pixels[i] = b;
                    pixels[i + 1] = g;
                    pixels[i + 2] = r;
                    pixels[i + 3] = 255;
                }

            return pixels;
        }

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

    /// <summary>
    /// Простое итеративное БПФ (Кули-Тьюки) для степеней двойки.
    /// </summary>
    internal static class Fft
    {
        public static void Transform(double[] re, double[] im, bool inverse)
        {
            int n = re.Length;
            if (n <= 1) return;
            if ((n & (n - 1)) != 0)
                throw new ArgumentException("Размер БПФ должен быть степенью двойки.", nameof(re));

            // Перестановка битов.
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1)
                    j ^= bit;
                j ^= bit;

                if (i < j)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }

            for (int len = 2; len <= n; len <<= 1)
            {
                double angle = 2.0 * Math.PI / len * (inverse ? 1.0 : -1.0);
                double wRe = Math.Cos(angle);
                double wIm = Math.Sin(angle);
                int halfLen = len >> 1;

                for (int start = 0; start < n; start += len)
                {
                    double curRe = 1.0;
                    double curIm = 0.0;

                    for (int j = 0; j < halfLen; j++)
                    {
                        int a = start + j;
                        int b = a + halfLen;

                        double vRe = re[b] * curRe - im[b] * curIm;
                        double vIm = re[b] * curIm + im[b] * curRe;

                        re[b] = re[a] - vRe;
                        im[b] = im[a] - vIm;
                        re[a] += vRe;
                        im[a] += vIm;

                        double nextRe = curRe * wRe - curIm * wIm;
                        curIm = curRe * wIm + curIm * wRe;
                        curRe = nextRe;
                    }
                }
            }

            if (inverse)
            {
                double inv = 1.0 / n;
                for (int i = 0; i < n; i++)
                {
                    re[i] *= inv;
                    im[i] *= inv;
                }
            }
        }
    }
}
