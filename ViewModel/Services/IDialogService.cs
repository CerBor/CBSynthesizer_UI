namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// Всё, что ViewModel обычно берёт у окна: файловые диалоги, сообщения,
    /// курсор ожидания и текущий фокус клавиатуры. Через интерфейс это можно
    /// подменить в тестах и не тянуть System.Windows в логику бизнес-правил.
    /// </summary>
    public interface IDialogService
    {
        string? PickOpenFile(string title, string filter);

        string? PickSaveFile(string title, string filter, string defaultExtension, string suggestedFileName);

        void ShowInformation(string message, string caption);

        void ShowWarning(string message, string caption);

        void ShowError(string message, string caption);

        bool Confirm(string message, string caption);

        void SetWaitCursor(bool waiting);

        bool IsTextInputFocused();
    }
}
