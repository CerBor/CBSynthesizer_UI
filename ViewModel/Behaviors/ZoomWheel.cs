using System.Windows;
using System.Windows.Input;

namespace CBSynthesizer_UI.ViewModel.Behaviors
{
    /// <summary>
    /// Присоединяемое поведение: Ctrl+колесо мыши меняет масштаб холста.
    /// Без Ctrl колесо не перехватывается и остаётся прокрутке.
    /// </summary>
    public static class ZoomWheel
    {
        public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
            "Command", typeof(ICommand), typeof(ZoomWheel),
            new PropertyMetadata(null, OnCommandChanged));

        public static void SetCommand(DependencyObject element, ICommand? value)
            => element.SetValue(CommandProperty, value);

        public static ICommand? GetCommand(DependencyObject element)
            => (ICommand?)element.GetValue(CommandProperty);

        private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement element) return;

            element.PreviewMouseWheel -= OnWheel;
            if (e.NewValue is not null) element.PreviewMouseWheel += OnWheel;
        }

        private static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            if (sender is not DependencyObject source) return;

            ICommand? command = GetCommand(source);
            if (command is null || !command.CanExecute(e.Delta)) return;

            command.Execute(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }
    }
}
