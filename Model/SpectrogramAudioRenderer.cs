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
