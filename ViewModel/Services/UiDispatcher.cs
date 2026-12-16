using System;
using System.Windows;
using System.Windows.Threading;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// Маршалинг вызовов в UI-поток. Нужен там, где событие приходит
    /// из чужого потока (аудиоустройство).
    /// </summary>
    public interface IUiDispatcher
    {
        void Post(Action action);
    }

    /// <inheritdoc />
    public sealed class UiDispatcher : IUiDispatcher
    {
        public void Post(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);

            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                action();
                return;
            }

            dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        }
    }
}
