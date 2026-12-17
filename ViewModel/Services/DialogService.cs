using Microsoft.Win32;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// Всё, что ViewModel берёт у окна: файловые диалоги, сообщения,
    /// курсор ожидания и текущий фокус клавиатуры. Единственное место,
    /// где ViewModel-слой прикасается к UI-примитивам.
    /// </summary>
    public static class DialogService
    {
        public static string? PickOpenFile(string title, string filter)
        {
            var dialog = new OpenFileDialog
            {
                Title = title,
                Filter = filter,
                CheckFileExists = true,
                CheckPathExists = true
            };

            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public static string? PickSaveFile(string title, string filter, string defaultExtension, string suggestedFileName)
        {
            var dialog = new SaveFileDialog
            {
                Title = title,
                Filter = filter,
                DefaultExt = defaultExtension,
                AddExtension = true,
                FileName = suggestedFileName,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public static void ShowInformation(string message, string caption)
            => MessageBox.Show(message, caption, MessageBoxButton.OK, MessageBoxImage.Information);

        public static void ShowWarning(string message, string caption)
            => MessageBox.Show(message, caption, MessageBoxButton.OK, MessageBoxImage.Warning);

        public static void ShowError(string message, string caption)
            => MessageBox.Show(message, caption, MessageBoxButton.OK, MessageBoxImage.Error);

        public static bool Confirm(string message, string caption)
            => MessageBox.Show(message, caption, MessageBoxButton.YesNo, MessageBoxImage.Question)
               == MessageBoxResult.Yes;

        public static void SetWaitCursor(bool waiting)
            => Mouse.OverrideCursor = waiting ? Cursors.Wait : null;

        public static bool IsTextInputFocused()
            => Keyboard.FocusedElement is TextBoxBase or PasswordBox
               || Keyboard.FocusedElement is ComboBox { IsEditable: true };
    }
}
