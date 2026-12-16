using System;
using System.IO;
using System.Text.Json;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// Пользовательские настройки UI, которые переживают перезапуск.
    /// Пока это только привязка к нотам и опорная частота строя.
    /// </summary>
    public sealed class UserSettings
    {
        public bool PitchSnapEnabled { get; set; }

        /// <summary>Опорная частота A4 в герцах.</summary>
        public double ReferencePitchHz { get; set; } = 440.0;
    }

    public interface IUserSettingsStore
    {
        UserSettings Load();

        void Save(UserSettings settings);
    }

    /// <summary>
    /// Настройки в JSON рядом с базой кистей:
    /// `%LOCALAPPDATA%\CBSynthesizer_UI\settings.json`.
    ///
    /// Отдельный файл, а не таблица в SQLite: база кистей создаётся через
    /// `EnsureCreated`, который не добавляет новые таблицы в существующий файл.
    /// </summary>
    public sealed class JsonUserSettingsStore : IUserSettingsStore
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true
        };

        private readonly string _directoryPath;

        public JsonUserSettingsStore(string? directoryPath = null)
            => _directoryPath = string.IsNullOrWhiteSpace(directoryPath) ? DirectoryPath : directoryPath;

        public static string DirectoryPath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CBSynthesizer_UI");

        /// <summary>Полный путь к файлу настроек этого экземпляра.</summary>
        public string SettingsFilePath => Path.Combine(_directoryPath, "settings.json");

        public UserSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsFilePath)) return new UserSettings();

                string json = File.ReadAllText(SettingsFilePath);
                UserSettings? settings = JsonSerializer.Deserialize<UserSettings>(json);
                return settings ?? new UserSettings();
            }
            catch
            {
                // Битый/недоступный файл не должен мешать запуску.
                return new UserSettings();
            }
        }

        public void Save(UserSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);

            try
            {
                Directory.CreateDirectory(_directoryPath);
                File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(settings, SerializerOptions));
            }
            catch
            {
                // Настройки не критичны: молча работаем с текущими значениями.
            }
        }
    }
}
