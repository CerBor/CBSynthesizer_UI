using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace CBSynthesizer_UI.ViewModel.Behaviors
{
    /// <summary>
    /// Присоединяемое поведение: горизонтальная прокрутка ScrollViewer
    /// колесом/тачпадом (WM_MOUSEHWHEEL). WPF сам это сообщение не обрабатывает,
    /// поэтому перехватываем его через оконный хук.
    /// </summary>
    public static class HorizontalWheelScroll
    {
        private const int WmMouseHWheel = 0x020E;

        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(HorizontalWheelScroll),
            new PropertyMetadata(false, OnIsEnabledChanged));

        private static readonly DependencyProperty HookProperty = DependencyProperty.RegisterAttached(
            "Hook", typeof(HwndSourceHook), typeof(HorizontalWheelScroll), new PropertyMetadata(null));

        private static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
            "Source", typeof(HwndSource), typeof(HorizontalWheelScroll), new PropertyMetadata(null));

        public static void SetIsEnabled(DependencyObject element, bool value)
            => element.SetValue(IsEnabledProperty, value);

        public static bool GetIsEnabled(DependencyObject element)
            => (bool)element.GetValue(IsEnabledProperty);

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element) return;

            element.Loaded -= OnLoaded;
            element.Unloaded -= OnUnloaded;

            if ((bool)e.NewValue)
            {
                element.Loaded += OnLoaded;
                element.Unloaded += OnUnloaded;
                if (element.IsLoaded) Attach(element);
            }
            else
            {
                Detach(element);
            }
        }

        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element) Attach(element);
        }

        private static void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element) Detach(element);
        }

        private static void Attach(FrameworkElement element)
        {
            if (element is not ScrollViewer viewer) return;
            if (element.GetValue(HookProperty) is not null) return;
            if (PresentationSource.FromVisual(viewer) is not HwndSource source) return;

            HwndSourceHook hook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg != WmMouseHWheel || !viewer.IsMouseOver) return IntPtr.Zero;

                int delta = (short)((long)wParam >> 16);
                if (delta == 0) return IntPtr.Zero;

                // 120 единиц — один щелчок колеса; масштабируем в DIP.
                viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset + delta * 0.5);
                handled = true;
                return IntPtr.Zero;
            };

            source.AddHook(hook);
            element.SetValue(HookProperty, hook);
            element.SetValue(SourceProperty, source);
        }

        private static void Detach(FrameworkElement element)
        {
            if (element.GetValue(SourceProperty) is HwndSource source &&
                element.GetValue(HookProperty) is HwndSourceHook hook)
            {
                source.RemoveHook(hook);
            }

            element.ClearValue(HookProperty);
            element.ClearValue(SourceProperty);
        }
    }
}
