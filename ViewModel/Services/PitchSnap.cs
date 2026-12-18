using System;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>Ближайшая нота к частоте: имя, MIDI-номер и точная частота.</summary>
    public readonly record struct NoteHit(string Name, int MidiNote, double Frequency);

    /// <summary>
    /// Привязка оси частот холста к нотам. Никакого UI: только математика
    /// «строка холста &lt;-&gt; частота &lt;-&gt; нота». Сетка частот повторяет
    /// <see cref="SpectrogramSynth"/>: строка 0 — верх (высокие частоты),
    /// `bin = 1 + t * (half - 2)` (магнитуда строки делится между двумя
    /// соседними бинами), шаг бина ≈ 43.07 Гц.
    ///
    /// Строй — равномерная темперация (12-TET) с настраиваемой опорной
    /// частотой A4 (по умолчанию 440 Гц): «текущий строй» проекта.
    /// </summary>
    public sealed class PitchSnap
    {
        /// <summary>Размер БПФ синтезатора: от него зависит сетка частот.</summary>
        public const int FftSize = 1024;

        private const int SpectrumBins = FftSize / 2;
        private const double BinWidth = SpectrogramSynth.SampleRate / (double)FftSize;

        private static readonly string[] NoteNames =
        {
            "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"
        };

        /// <summary>Опорная частота A4 в герцах (строй).</summary>
        public double ReferencePitchHz { get; set; } = 440.0;

        /// <summary>Безопасная опорная частота: не NaN, не бесконечность, больше нуля.</summary>
        private double SafeReference
            => double.IsFinite(ReferencePitchHz) && ReferencePitchHz > 0 ? ReferencePitchHz : 440.0;

        /// <summary>Частота, соответствующая строке холста.</summary>
        /// <summary>Даёт частоту (в герцах), соответствующую строке row на холсте высотой height.</summary>
        public double FrequencyOfRow(int row, int height)
        {
            // Как в SpectrogramSynth: при height <= 1 весь кадр — верхний бин.
            if (height <= 1) return (SpectrumBins - 1) * BinWidth;

            int clamped = Math.Clamp(row, 0, height - 1);
            double t = 1.0 - (double)clamped / (height - 1);
            double bin = 1.0 + t * (SpectrumBins - 2); // -2 т.к. надо чтоб было от 0 до 511.
            return bin * BinWidth;
        }

        /// <summary>Строка холста, ближайшая к частоте.</summary>
        /// <summary>Обратная операция: даёт строку холста, ближайшую к заданной частоте.</summary>
        public int RowOfFrequency(double hz, int height)
        {
            if (height <= 1) return 0;

            double bin = hz / BinWidth;
            double t = (bin - 1.0) / (SpectrumBins - 2);
            t = Math.Clamp(t, 0.0, 1.0);

            return (int)Math.Round((1.0 - t) * (height - 1));
        }

        /// <summary>Ближайшая нота текущего строя к частоте.</summary>
        public NoteHit NearestNote(double hz)
        {
            double safe = Math.Max(hz, 1e-6);

            double midi = 69.0 + 12.0 * Math.Log2(safe / SafeReference);
            int note = (int)Math.Round(midi);

            // Октава — округление вниз, иначе для отрицательных MIDI
            // (частоты ниже ~8 Гц) получается сдвиг на октаву.
            int octave = (int)Math.Floor(note / 12.0) - 1;
            string name = NoteNames[((note % 12) + 12) % 12] + octave;
            return new NoteHit(name, note, FrequencyOfMidi(note));
        }

        /// <summary>Частота MIDI-ноты в текущем строе.</summary>
        public double FrequencyOfMidi(int midiNote)
            => SafeReference * Math.Pow(2.0, (midiNote - 69) / 12.0); // 69 это A4 - строй.

        /// <summary>Строка ближайшей к строке ноты.</summary>
        public int SnapRow(int row, int height)
        {
            NoteHit note = NearestNote(FrequencyOfRow(row, height));
            return RowOfFrequency(note.Frequency, height);
        }

        /// <summary>Подпись для подсказки: «A4 — 440.00 Гц».</summary>
        public string Describe(NoteHit note)
            => $"{note.Name} — {note.Frequency.ToString("F2")} Гц";
    }
}
