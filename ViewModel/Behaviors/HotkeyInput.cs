using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace CBSynthesizer_UI.ViewModel.Behaviors
{
    /// <summary>
    /// Одна горячая клавиша: сочетание и команда. Наследуется от <see cref="Freezable"/>,
    /// чтобы <c>Command="{Binding ...}"</c> внутри коллекции разрешался через
    /// DataContext окна — так же, как это делает <c>Window.InputBindings</c>.
    /// </summary>
    public sealed class Hotkey : Freezable
    {
        public static readonly DependencyProperty KeyProperty = DependencyProperty.Register(
            nameof(Key), typeof(Key), typeof(Hotkey), new PropertyMetadata(System.Windows.Input.Key.None));

        public static readonly DependencyProperty ModifiersProperty = DependencyProperty.Register(
            nameof(Modifiers), typeof(ModifierKeys), typeof(Hotkey), new PropertyMetadata(ModifierKeys.None));

        public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
            nameof(Command), typeof(ICommand), typeof(Hotkey), new PropertyMetadata(null));

        public Key Key
        {
            get => (Key)GetValue(KeyProperty);
            set => SetValue(KeyProperty, value);
        }

        public ModifierKeys Modifiers
        {
            get => (ModifierKeys)GetValue(ModifiersProperty);
            set => SetValue(ModifiersProperty, value);
        }

        public ICommand? Command
        {
            get => (ICommand?)GetValue(CommandProperty);
            set => SetValue(CommandProperty, value);
        }

        protected override Freezable CreateInstanceCore() => new Hotkey();
    }

    public sealed class HotkeyCollection : FreezableCollection<Hotkey> { }

    /// <summary>
    /// Присоединяемое поведение для горячих клавиш без модификаторов (B, E, S).
    ///
    /// Отличие от <c>Window.InputBindings</c>: <c>KeyBinding</c> помечает нажатие
    /// обработанным даже когда команда неприменима, из-за чего буква не доходит
    /// до <c>TextBox</c>. Здесь сначала проверяется, не вводит ли пользователь
    /// текст, и только потом нажатие перехватывается — как это делал прежний
    /// <c>PreviewKeyDown</c> в code-behind.
    /// </summary>
    public static class HotkeyInput
    {
        // Коллекция хранится в приватном DependencyProperty: значение-DP даёт
        // Freezable inheritance context, без которого Command="{Binding ...}"
        // внутри Hotkey не находит DataContext окна. Само присоединяемое
        // свойство — обычное CLR: XAML-парсер для коллекций в DP-присоединяемых
        // свойствах читает значение напрямую через GetValue и падает на null.
        private static readonly DependencyProperty StorageProperty = DependencyProperty.RegisterAttached(
            "Storage", typeof(HotkeyCollection), typeof(HotkeyInput), new PropertyMetadata(null));

        /// <summary>
        /// Коллекция горячих клавиш. Getter создаёт её при необходимости:
        /// XAML-парсеру нужен готовый объект, к которому можно добавить элементы.
        /// </summary>
        public static HotkeyCollection GetHotkeys(DependencyObject element)
        {
            ArgumentNullException.ThrowIfNull(element);

            if (element.GetValue(StorageProperty) is HotkeyCollection existing) return existing;

            var collection = new HotkeyCollection();
            SetHotkeys(element, collection);
            return collection;
        }

        /// <summary>
        /// Так как xaml мутирует существующее, но не создаёт коллекцию, нужны все эти выкрутасы. И т.к. dependencyproperty получает указатель как default, использую это.
        /// </summary>
        public static void SetHotkeys(DependencyObject element, HotkeyCollection? value)
        {
            ArgumentNullException.ThrowIfNull(element);

            if (element is UIElement ui) ui.PreviewKeyDown -= OnPreviewKeyDown;

            element.SetValue(StorageProperty, value);

            if (value is not null && element is UIElement hooked) hooked.PreviewKeyDown += OnPreviewKeyDown;
        }

        private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Handled || sender is not DependencyObject source) return;
            if (source.GetValue(StorageProperty) is not HotkeyCollection hotkeys) return;

            // Текст всегда главнее: буква в поле ввода не должна менять инструмент.
            if (IsTextInputFocused()) return;

            Key pressed = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;

            foreach (Hotkey hotkey in hotkeys)
            {
                if (hotkey.Key != pressed || hotkey.Modifiers != modifiers) continue;

                ICommand? command = hotkey.Command;
                if (command is null || !command.CanExecute(null)) continue;

                command.Execute(null);
                e.Handled = true;
                return;
            }
        }

        private static bool IsTextInputFocused()
            => Keyboard.FocusedElement is TextBoxBase or PasswordBox
               || Keyboard.FocusedElement is ComboBox { IsEditable: true };
    }
}
