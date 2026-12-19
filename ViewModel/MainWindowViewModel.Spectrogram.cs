using CBSynthesizer_UI.ViewModel.Services;
using System;
using System.IO;
using System.Threading;

namespace CBSynthesizer_UI.ViewModel
{
    /// <summary>
    /// Методы работы со спектрограммой: сохранение/загрузка .cbsp, очистка холста,
    /// превью и кеш PCM. Раньше это были обработчики кнопок в code-behind.
    /// </summary>
    public sealed partial class MainWindowViewModel
    {
        private void SaveSpectrogram()
        {
            string? path = DialogService.PickSaveFile(
                "Сохранить спектрограмму",
                SpectrogramFile.Filter,
                SpectrogramFile.Extension,
                "spectrogram" + SpectrogramFile.Extension);

            if (path is null) return;

            try
            {
                DialogService.SetWaitCursor(true);
                SpectrogramFile.Save(_editor.Pixels, _editor.Width, _editor.Height, path);
                StatusText = "Сохранено: " + Path.GetFileName(path);
            }
            catch (Exception ex)
            {
                DialogService.ShowError("Не удалось сохранить спектрограмму:\n" + ex.Message, "Спектрограмма");
            }
            finally
            {
                DialogService.SetWaitCursor(false);
            }
        }

        private void LoadSpectrogram()
        {
            string? path = DialogService.PickOpenFile("Загрузить спектрограмму", SpectrogramFile.Filter);
            if (path is null) return;

            try
            {
                StopPlayback();
                DialogService.SetWaitCursor(true);

                byte[] canvas = SpectrogramFile.Load(path, _editor.Width, _editor.Height);
                _editor.LoadPixels(canvas);

                UpdatePreview();
                UpdateUndoRedoState();

                StatusText = "Загружено: " + Path.GetFileName(path);
            }
            catch (Exception ex)
            {
                DialogService.ShowError("Не удалось загрузить спектрограмму:\n" + ex.Message, "Спектрограмма");
            }
            finally
            {
                DialogService.SetWaitCursor(false);
            }
        }

        private void ClearSpectrogram()
        {
            if (!DialogService.Confirm("Очистить текущую спектрограмму?", "Спектрограмма")) return;

            StopPlayback();

            // Пустая спектрограмма: 255 во всех каналах (белый = нет данных).
            _editor.Clear();

            UpdatePreview();
            UpdateUndoRedoState();

            StatusText = "Спектрограмма очищена.";
        }

        /// <summary>Превью строится прямо из чернил холста; кеш PCM при этом сбрасывается.</summary>
        private void UpdatePreview()
        {
            Volatile.Write(ref _pcmCache, null);
            PreviewImage = _editor.CreatePreview(PreviewWidth, PreviewHeight);
        }

        /// <summary>
        /// Синтез PCM по требованию (первое обращение — самое дорогое).
        /// Читается и из аудиопотока (скраб), поэтому публикуем через Volatile.
        /// </summary>
        private short[]? GetPcm()
        {
            short[]? cached = Volatile.Read(ref _pcmCache);
            if (cached is not null) return cached;

            short[] pcm = SpectrogramSynth.Synthesize(_editor.Pixels, _editor.Width, _editor.Height);
            Volatile.Write(ref _pcmCache, pcm);
            return pcm;
        }

        private void Undo()
        {
            if (!_editor.Undo()) return;

            UpdatePreview();
            UpdateUndoRedoState();
        }

        private void Redo()
        {
            if (!_editor.Redo()) return;

            UpdatePreview();
            UpdateUndoRedoState();
        }
    }
}
