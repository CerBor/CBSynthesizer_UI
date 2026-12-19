using CBSynthesizer_UI.ViewModel;
using System;
using System.Windows;

namespace CBSynthesizer_UI.Model
{
    /// <summary>
    /// Code-behind окна. По MVVM здесь не должно быть логики: только создание
    /// ViewModel и освобождение ресурсов при закрытии. Всё остальное живёт
    /// в <see cref="MainWindowViewModel"/> (папка ViewModel).
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly MainWindowViewModel _viewModel;

        public MainWindow()
        {
            InitializeComponent();

            _viewModel = new MainWindowViewModel();
            DataContext = _viewModel;
        }

        /*protected override void OnClosed(EventArgs e)
        {
            // отписываю события от ресурсоёмких элементов.
            _viewModel.Dispose();
            DataContext = null;
            base.OnClosed(e);
        }*/
    }
}
