using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Input;

namespace CBSynthesizer_UI.Model
{
    internal class WindowCommands
    {
        static WindowCommands()
        {
            LoadAudio = new RoutedCommand("LoadAudio", typeof(MainWindow));
            Undo = new RoutedCommand("Undo", typeof(MainWindow));
            Redo = new RoutedCommand("Redo", typeof(MainWindow));
        }
        public static RoutedCommand LoadAudio { get; set; }
        public static RoutedCommand Undo { get; set; }
        public static RoutedCommand Redo { get; set; }
    }
}
