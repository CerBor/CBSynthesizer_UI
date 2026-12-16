using NAudio.Wave;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// Непрерывный провайдер для скраб-воспроизведения: аудиоустройство
    /// открывается один раз, а позиция чтения берётся из кэша синтеза.
    /// Благодаря этому звук следует за плейхедом при любых движениях мыши
    /// (включая возврат назад), без пересоздания устройств и буферов.
    /// </summary>
    internal sealed class ScrubSampleProvider : ISampleProvider
    {
        private readonly Func<short[]?> _source;
        private readonly int _fragmentSamples;
        private readonly int _fadeSamples;

        private int _offset;
        private int _lastStart = int.MinValue;
        private int _lastGeneration;

        public WaveFormat WaveFormat { get; }

        /// <summary>
        /// Когда false — провайдер выдаёт тишину. Поле пишется из UI-потока,
        /// читается аудиопотоком, поэтому volatile: без него аудио-callback
        /// может не увидеть новое значение.
        /// </summary>
        public volatile bool Enabled;

        /// <summary>Начальный сэмпл фрагмента (задаётся из UI-потока, см. выше).</summary>
        public volatile int StartSample;

        /// <summary>
        /// Номер запроса скраба. Увеличивается на каждый <c>Scrub</c>, чтобы
        /// повторный запрос в ту же позицию снова проигрывал фрагмент: одного
        /// сравнения <see cref="StartSample"/> мало (после <c>Silence</c>
        /// позиция та же, а курсор фрагмента уже в конце).
        /// </summary>
        public volatile int Generation;

        public ScrubSampleProvider(Func<short[]?> source, int sampleRate, int fragmentMs = 60)
        {
            _source = source;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
            _fragmentSamples = Math.Max(1, sampleRate * fragmentMs / 1000);
            _fadeSamples = Math.Min(_fragmentSamples / 4, sampleRate / 500);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            short[]? samples = Enabled ? _source() : null;
            if (samples == null)
            {
                Array.Clear(buffer, offset, count);
                return count;
            }

            int start = StartSample;
            int generation = Generation;
            if (start != _lastStart || generation != _lastGeneration)
            {
                _lastStart = start;
                _lastGeneration = generation;
                _offset = 0;
            }

            for (int i = 0; i < count; i++)
            {
                float value = 0f;

                if (_offset < _fragmentSamples)
                {
                    int index = start + _offset;
                    if ((uint)index < (uint)samples.Length)
                    {
                        double gain = 1.0;
                        if (_offset < _fadeSamples)
                            gain = (double)_offset / _fadeSamples;
                        else if (_offset >= _fragmentSamples - _fadeSamples)
                            gain = (double)(_fragmentSamples - 1 - _offset) / _fadeSamples;

                        value = (float)(samples[index] / 32768.0 * Math.Clamp(gain, 0.0, 1.0));
                    }

                    _offset++;
                }

                buffer[offset + i] = value;
            }

            return count;
        }
    }
}
