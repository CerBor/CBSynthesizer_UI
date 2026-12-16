using CBSynthesizer_UI.ViewModel.Behaviors;
using System;

namespace CBSynthesizer_UI.ViewModel
{
    /// <summary>
    /// Ввод по холсту: нажали, потянули, отпустили. Координаты приходят из
    /// поведения <see cref="MouseInput"/> в пикселях элемента — здесь они
    /// переводятся в пиксели холста.
    /// </summary>
    public sealed partial class MainWindowViewModel
    {
        private bool _isDrawing;
        private double _lastPointX;
        private double _lastPointY;

        private void OnCanvasPointerDown(CanvasPointerArgs? args)
        {
            if (args is null) return;

            double x = args.ElementX / _zoom;
            double y = args.ElementY / _zoom;
            if (x < 0 || y < 0 || x >= _editor.Width || y >= _editor.Height) return;

            UpdateSnapHint(y);

            _isDrawing = true;
            _lastPointX = x;
            _lastPointY = y;

            _editor.BeginStroke();
            // То же округление, что и в StrokeLine, иначе первый отпечаток
            // может съехать на пиксель от начала штриха.
            _editor.Stamp((int)Math.Round(x), (int)Math.Round(y), _eraserTool);
            _editor.Flush();
        }

        private void OnCanvasPointerMove(CanvasPointerArgs? args)
        {
            if (args is null) return;

            double x = args.ElementX / _zoom;
            double y = args.ElementY / _zoom;

            // Подсказка «нота — частота» нужна и при наведении, не только при штрихе.
            UpdateSnapHint(y);

            if (!_isDrawing) return;

            _editor.StrokeLine(
                (int)Math.Round(_lastPointX),
                (int)Math.Round(_lastPointY),
                (int)Math.Round(x),
                (int)Math.Round(y),
                _eraserTool);

            _lastPointX = x;
            _lastPointY = y;
            _editor.Flush();
        }

        private void OnCanvasPointerUp(CanvasPointerArgs? args)
        {
            if (!_isDrawing) return;

            _isDrawing = false;
            _editor.EndStroke();

            UpdatePreview();
            UpdateUndoRedoState();
        }
    }
}
