using System.Windows;
using System.Windows.Input;

namespace CBSynthesizer_UI.ViewModel.Behaviors
{
    /// <summary>
    /// Аргументы мышиного события в координатах элемента.
    /// View отдаёт «где нажали», ViewModel решает «что рисовать».
    /// </summary>
    public sealed class CanvasPointerArgs
    {
        public CanvasPointerArgs(double elementX, double elementY)
        {
            ElementX = elementX;
            ElementY = elementY;
        }

        public double ElementX { get; }
        public double ElementY { get; }
    }

    /// <summary>
    /// Присоединяемое поведение: превращает MouseLeftButtonDown/Move/Up элемента
    /// в команды ViewModel. Благодаря нему в code-behind не остаётся ни одного
    /// обработчика рисования, но логика захвата мыши остаётся во View-слое.
    /// </summary>
    public static class MouseInput
    {
        public static readonly DependencyProperty DownCommandProperty = DependencyProperty.RegisterAttached(
            "DownCommand", typeof(ICommand), typeof(MouseInput),
            new PropertyMetadata(null, OnDownCommandChanged));

        public static readonly DependencyProperty MoveCommandProperty = DependencyProperty.RegisterAttached(
            "MoveCommand", typeof(ICommand), typeof(MouseInput),
            new PropertyMetadata(null, OnMoveCommandChanged));

        public static readonly DependencyProperty UpCommandProperty = DependencyProperty.RegisterAttached(
            "UpCommand", typeof(ICommand), typeof(MouseInput),
            new PropertyMetadata(null, OnUpCommandChanged));

        public static readonly DependencyProperty CaptureMouseProperty = DependencyProperty.RegisterAttached(
            "CaptureMouse", typeof(bool), typeof(MouseInput), new PropertyMetadata(true));

        public static readonly DependencyProperty LeaveCommandProperty = DependencyProperty.RegisterAttached(
            "LeaveCommand", typeof(ICommand), typeof(MouseInput),
            new PropertyMetadata(null, OnLeaveCommandChanged));

        public static void SetDownCommand(DependencyObject element, ICommand? value)
            => element.SetValue(DownCommandProperty, value);

        public static ICommand? GetDownCommand(DependencyObject element)
            => (ICommand?)element.GetValue(DownCommandProperty);

        public static void SetMoveCommand(DependencyObject element, ICommand? value)
            => element.SetValue(MoveCommandProperty, value);

        public static ICommand? GetMoveCommand(DependencyObject element)
            => (ICommand?)element.GetValue(MoveCommandProperty);

        public static void SetUpCommand(DependencyObject element, ICommand? value)
            => element.SetValue(UpCommandProperty, value);

        public static ICommand? GetUpCommand(DependencyObject element)
            => (ICommand?)element.GetValue(UpCommandProperty);

        public static void SetCaptureMouse(DependencyObject element, bool value)
            => element.SetValue(CaptureMouseProperty, value);

        public static bool GetCaptureMouse(DependencyObject element)
            => (bool)element.GetValue(CaptureMouseProperty);

        public static void SetLeaveCommand(DependencyObject element, ICommand? value)
            => element.SetValue(LeaveCommandProperty, value);

        public static ICommand? GetLeaveCommand(DependencyObject element)
            => (ICommand?)element.GetValue(LeaveCommandProperty);

        private static void OnDownCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement element) return;

            element.MouseLeftButtonDown -= OnMouseDown;
            if (e.NewValue is not null) element.MouseLeftButtonDown += OnMouseDown;
        }

        private static void OnMoveCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement element) return;

            element.MouseMove -= OnMouseMove;
            if (e.NewValue is not null) element.MouseMove += OnMouseMove;
        }

        private static void OnUpCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement element) return;

            element.MouseLeftButtonUp -= OnMouseUp;
            element.LostMouseCapture -= OnLostMouseCapture;

            if (e.NewValue is null) return;

            element.MouseLeftButtonUp += OnMouseUp;
            element.LostMouseCapture += OnLostMouseCapture;
        }

        private static void OnLeaveCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement element) return;

            element.MouseLeave -= OnMouseLeave;
            if (e.NewValue is not null) element.MouseLeave += OnMouseLeave;
        }

        private static void OnMouseLeave(object sender, MouseEventArgs e)
        {
            if (sender is not UIElement element) return;

            ICommand? command = GetLeaveCommand(element);
            command?.Execute(null);
        }

        private static void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not UIElement element) return;
            if (e.ChangedButton != MouseButton.Left) return;

            if (GetCaptureMouse(element))
            {
                element.CaptureMouse();
                e.Handled = true;
            }

            Execute(GetDownCommand(element), element, e);
        }

        private static void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (sender is not UIElement element) return;

            // Вызываем всегда: ViewModel отличает штрих от простого наведения
            // по своему флагу, а наведению нужна подсказка «нота — частота».
            Execute(GetMoveCommand(element), element, e);
        }

        private static void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not UIElement element) return;
            if (e.ChangedButton != MouseButton.Left) return;

            bool releaseCapture = GetCaptureMouse(element) && element.IsMouseCaptured;

            // Сначала закрываем штрих, потом отпускаем захват: ReleaseMouseCapture
            // синхронно вызывает LostMouseCapture, который повторно дергает
            // UpCommand — повторный вызов гасится флагом «штрих активен».
            Execute(GetUpCommand(element), element, e);

            if (!releaseCapture) return;

            element.ReleaseMouseCapture();
            e.Handled = true;
        }

        /// <summary>
        /// Захват потерян не по нашей воле (Alt-Tab, модальное окно, UAC):
        /// завершаем штрих как обычное отпускание, иначе он «залипнет»
        /// и не попадёт в undo.
        /// </summary>
        private static void OnLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (sender is not UIElement element) return;

            Execute(GetUpCommand(element), element, e);
        }

        private static void Execute(ICommand? command, UIElement element, MouseEventArgs e)
        {
            if (command is null) return;

            Point position = e.GetPosition(element);
            var args = new CanvasPointerArgs(position.X, position.Y);

            if (command.CanExecute(args)) command.Execute(args);
        }
    }
}
