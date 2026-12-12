namespace CBSynthesizer_UI.Model
{
    /// <summary>
    /// Тип отпечатка кисти.
    /// </summary>
    public enum BrushKind
    {
        Round,
        Soft,
        Square,
        Spray,
        Marker
    }

    /// <summary>
    /// Пресет кисти. Хранится в базе данных (SQLite через EF Core).
    /// </summary>
    public class BrushPreset
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public BrushKind Kind { get; set; } = BrushKind.Round;

        /// <summary>Радиус кисти в пикселях холста.</summary>
        public double Size { get; set; } = 3.0;

        /// <summary>Непрозрачность одного отпечатка (0..1).</summary>
        public double Opacity { get; set; } = 1.0;

        /// <summary>Шаг между отпечатками вдоль линии (доля диаметра).</summary>
        public double Spacing { get; set; } = 0.15;

        /// <summary>Плотность для аэрографа (0..1).</summary>
        public double Flow { get; set; } = 0.5;

        public bool IsBuiltIn { get; set; }
    }
}
