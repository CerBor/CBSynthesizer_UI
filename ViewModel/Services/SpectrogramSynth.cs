using System;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// JIT-синтез звука из холста: обратное STFT прямо в память, без файлов.
    /// Ось X — время, ось Y — частота (сверху высокие), чернила — амплитуда.
    /// Результат — PCM16 моно 44100 Гц, готовый к воспроизведению.
    /// </summary>
    /// 
    /// Холст (W × H пикселей)
    /// ↓ читаем «чернила» (насколько тёмный пиксель)
    /// ↓ сглаживаем по времени (чтобы не было щелчков)
    /// Для каждого столбца (кадра) холста:
    ///   ↓ чернила → магнитуды бинов
    ///   ↓ фаза бинов
    ///   ↓ обратное БПФ → кусок звука (1024 сэмпла)
    ///   ↓ складываем (overlap-add) с перекрытием 75%
    ///   ↓
    /// Готовый PCM16
    public static class SpectrogramSynth
    {
        public const int SampleRate = 44100;

        /// <summary>Размер БПФ. На него опирается сетка частот в <see cref="PitchSnap"/>.</summary>
        public const int FftSize = 1024;

        /// <summary>Шаг между кадрами: 75 % перекрытия.</summary>
        // Кадр (frame) — это отрезок сигнала фиксированной длины, с которым выполняется одна операция БПФ.
        // Сами перекрытия делаются, чтоб не было скачков на кадре при наматывании сэмплов на окружность. И поскольку hopsize < fftsize, частоты все равно будут учитываться.
        public const int HopSize = 256;

        // Сглаживание по оси времени: пиксель не включается мгновенно, иначе
        // на краях штриха слышны щелчки (фейд у клипа есть только в начале/конце).
        // Радиус 1 при шаге 256 даёт окно ~12 мс: щелчок снимает, ритм не мажет.
        private const int TimeKernelRadius = 1;

        // Сглаживание нарисованных частот по времени, чтоб не было щелчка (гаусово приближение)
        // level_smoothed[frame] = (1·level[frame-1] + 2·level[frame] + 1·level[frame+1]) / 4
        private static readonly int[] TimeKernel = { 1, 2, 1 };
        private const int TimeKernelSum = 4;
        private const int TimeKernelRounding = 2;

        // Громкость: чем больше чернил на холсте, тем громче клип.
        // target peak = PeakLevel * clamp(sqrt(meanInk * LoudnessReference), floor, 1).
        // Теперь громкость зависит от плотности, а не константная.
        private const double LoudnessReference = 10.0;
        // Мин. громкость
        private const double LoudnessFloor = 0.03;
        // до какого значения нормализуется сигнал перед конвертацией в PCM16
        // формула: double gain = PeakLevel * loudness / peak, где peak - реальный пик сигнала, PeakLevel * loudness - задаём целевую громкость, gain - множитель для всех сэмплов
        private const double PeakLevel = 0.85;

        /// <summary>Чернила ниже этого уровня (в 8-битной шкале) считаем бумагой.</summary>
        private const int MinInkLevel = 3;

        /// <summary>Магнитуда по уровню чернил 0..255 (вместо Math.Pow в цикле).</summary>
        private static readonly double[] MagnitudeByInk = BuildMagnitudeTable();

        /// <summary>Длительность синтеза по оси времени (левая граница кадра — 0).</summary>
        public static double DurationSeconds(int width)
            => width <= 0 ? 0.0 : ((width - 1) * HopSize + FftSize) / (double)SampleRate;

        /// <param name="pixels">Bgra32-буфер, где 255 — «бумага», 0 — максимум чернил.</param>
        /// <returns>PCM16 моно, 44100 Гц.</returns>
        public static short[] Synthesize(
            byte[] pixels,
            int width,
            int height,
            int fftSize = FftSize,
            int hopSize = HopSize)
        {
            if (pixels is null) throw new ArgumentNullException(nameof(pixels));
            if (width <= 0 || height <= 0) throw new ArgumentException("Пустое изображение.");
            if (fftSize < 2 || (fftSize & (fftSize - 1)) != 0)
                throw new ArgumentException("fftSize должен быть степенью двойки не меньше 2.", nameof(fftSize));
            if (hopSize <= 0 || hopSize > fftSize)
                throw new ArgumentException("Некорректный hopSize.", nameof(hopSize));
            if (pixels.Length < (long)width * height * 4)
                throw new ArgumentException("Буфер меньше размера холста.", nameof(pixels));

            int half = fftSize / 2;
            long sampleCount = (long)(width - 1) * hopSize + fftSize;
            if (sampleCount > int.MaxValue)
                throw new ArgumentException("Холст слишком широкий для синтеза.", nameof(width));
            int totalSamples = (int)sampleCount;

            // Количество чернил по пикселям: серый = среднее каналов, чернила = 255 - серый.
            var inkMap = new byte[width * height];
            long inkSum = 0;
            for (int p = 0; p < inkMap.Length; p++)
            {
                int i = p * 4;
                int gray = (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;
                int ink = 255 - gray;
                inkMap[p] = (byte)ink;
                inkSum += ink;
            }

            double meanInk = inkSum / (255.0 * width * height);

            // Уровни чернил после сглаживания по времени, [frame * height + row].
            // Окно 1-2-1 считаем целыми числами заранее, поэтому в цикле
            // синтеза остаются одно чтение и одно сравнение на пиксель.
            var levels = new byte[width * height];
            for (int row = 0; row < height; row++)
            {
                int baseIndex = row * width;
                for (int frame = 0; frame < width; frame++)
                {
                    int sum = 0;
                    for (int k = -TimeKernelRadius; k <= TimeKernelRadius; k++)
                    {
                        int f = frame + k;
                        if ((uint)f >= (uint)width) f = frame;
                        sum += inkMap[baseIndex + f] * TimeKernel[k + TimeKernelRadius];
                    }

                    levels[frame * height + row] = (byte)((sum + TimeKernelRounding) / TimeKernelSum);
                }
            }

            var output = new double[totalSamples];
            var windowSum = new double[totalSamples];

            var window = new double[fftSize];
            for (int n = 0; n < fftSize; n++)
                window[n] = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * n / (fftSize - 1));

            // Верх изображения — высокие частоты. Высокие слегка поднимаем,
            // чтобы они не терялись на фоне низа.
            var rowBoost = new double[height];
            for (int row = 0; row < height; row++)
            {
                double t = height <= 1 ? 1.0 : 1.0 - (double)row / (height - 1);
                rowBoost[row] = 1.0 + 1.4 * t;
            }

            var re = new double[fftSize];
            var im = new double[fftSize];
            var phase = new double[half];
            double phaseStep = 2.0 * Math.PI * hopSize / fftSize;

            // phase[bin+1] - phase[bin] одинакова для всех бинов кадра, поэтому
            // поворот на соседний бин — умножение, а не ещё два вызова Cos/Sin.
            double deltaPhase = 0.0;

            for (int frame = 0; frame < width; frame++)
            {
                double deltaCos = Math.Cos(deltaPhase);
                double deltaSin = Math.Sin(deltaPhase);

                Array.Clear(re, 0, fftSize);
                Array.Clear(im, 0, fftSize);

                for (int row = 0; row < height; row++)
                {
                    // Чернила, сглаженные по соседним кадрам (окно ~12 мс):
                    // без этого штрих включается мгновенно и на его краях слышен щелчок.
                    int level = levels[frame * height + row];
                    if (level < MinInkLevel) continue;

                    // Строки не совпадают с бинами 1:1, поэтому раскладываем
                    // магнитуду на два соседних бина — без этого пара строк
                    // попадает в один бин и звучит вдвое громче соседних.
                    double t = height <= 1 ? 1.0 : 1.0 - (double)row / (height - 1);
                    double pos = t * (half - 2);
                    int low = (int)pos;
                    double frac = pos - low;
                    int bin = 1 + low;

                    double magnitude = MagnitudeByInk[level] * rowBoost[row];
                    double lowGain = magnitude * (1.0 - frac);

                    double ph = phase[bin];
                    double cosPh = Math.Cos(ph);
                    double sinPh = Math.Sin(ph);

                    re[bin] += lowGain * cosPh;
                    im[bin] += lowGain * sinPh;

                    int upper = bin + 1;
                    if (frac > 0.0 && upper < half)
                    {
                        double cosUp = cosPh * deltaCos - sinPh * deltaSin;
                        double sinUp = cosPh * deltaSin + sinPh * deltaCos;
                        double upGain = magnitude * frac;

                        re[upper] += upGain * cosUp;
                        im[upper] += upGain * sinUp;
                    }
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

                deltaPhase += phaseStep;
                if (deltaPhase > Math.PI) deltaPhase -= 2.0 * Math.PI;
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
                return new short[totalSamples];

            // Громкость зависит от плотности чернил, а пиком только ограничиваем:
            // иначе одна тихая точка звучала бы так же громко, как сплошная заливка.
            double loudness = Math.Clamp(Math.Sqrt(meanInk * LoudnessReference), LoudnessFloor, 1.0);
            double gain = PeakLevel * loudness / peak;

            int fadeSamples = Math.Min(SampleRate / 50, totalSamples / 2); // ~20 мс

            var pcm = new short[totalSamples];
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
                pcm[i] = (short)Math.Round(value * short.MaxValue);
            }

            return pcm;
        }

        private static double[] BuildMagnitudeTable()
        {
            var table = new double[256];
            for (int i = 0; i < table.Length; i++)
                table[i] = Math.Pow(i / 255.0, 1.4);
            return table;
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
