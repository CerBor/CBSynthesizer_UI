using System.Windows;
using System.Windows.Input;

namespace CBSynthesizer_UI.ViewModel.Behaviors
{
    /// <summary>Размер элемента в момент изменения (ActualWidth/ActualHeight).</summary>
    public sealed class ElementSizeArgs
    {
        public ElementSizeArgs(double width, double height)
        {
            Width = width;
            Height = height;
        }

        public double Width { get; }
        public double Height { get; }
    }

    /// <summary>
    /// Присоединяемое поведение: сообщает ViewModel фактический размер элемента.
    /// Нужно линейке времени и оверлею плейхеда — раньше они читали ActualWidth
    /// прямо из code-behind.
    /// </summary>
    public static class SizeWatcher
    {
        public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
            "Command", typeof(ICommand), typeof(SizeWatcher),
            new PropertyMetadata(null, OnCommandChanged));

        public static void SetCommand(DependencyObject element, ICommand? value)
            => element.SetValue(CommandProperty, value);

        public static ICommand? GetCommand(DependencyObject element)
            => (ICommand?)element.GetValue(CommandProperty);

        private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element) return;

            element.SizeChanged -= OnSizeChanged;
            element.Loaded -= OnLoaded;

            if (e.NewValue is null) return;

            element.SizeChanged += OnSizeChanged;
            element.Loaded += OnLoaded;
        }

        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element) Report(element);
        }

        private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element) Report(element);
        }

        private static void Report(FrameworkElement element)
        {
            ICommand? command = GetCommand(element);
            if (command is null) return;

            var args = new ElementSizeArgs(element.ActualWidth, element.ActualHeight);
            if (command.CanExecute(args)) command.Execute(args);
        }
    }
}
