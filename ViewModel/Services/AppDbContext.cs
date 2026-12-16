using Microsoft.EntityFrameworkCore;
using System.IO;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// Контекст базы данных приложения. Сейчас в базе живут пресеты кистей.
    /// </summary>
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        public DbSet<BrushPreset> Brushes => Set<BrushPreset>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var brush = modelBuilder.Entity<BrushPreset>();
            brush.ToTable("Brushes");
            brush.HasKey(b => b.Id);
            brush.Property(b => b.Name).IsRequired().HasMaxLength(120);
            brush.Property(b => b.Kind).HasConversion<string>().HasMaxLength(32);
        }
    }

    /// <summary>
    /// Создание базы и начальный набор кистей.
    /// </summary>
    public static class BrushDatabase
    {
        public static string DirectoryPath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CBSynthesizer_UI");

        public static string DatabasePath { get; } = Path.Combine(DirectoryPath, "brushes.db");

        public static AppDbContext CreateContext()
        {
            Directory.CreateDirectory(DirectoryPath);

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={DatabasePath}")
                .Options;

            return new AppDbContext(options);
        }

        public static void Initialize()
        {
            using var db = CreateContext();
            db.Database.EnsureCreated();

            // В enum раньше был тип кисти Marker без собственной реализации
            // отпечатка (рисовал как круглая). Тип удалён; записи со старым
            // значением переводим в Round, иначе EF не сможет их прочитать.
            // UPDATE гоняем только когда такие записи действительно есть:
            // лишняя запись на старте мешает БД, открытой только на чтение.
            int legacyMarkers = db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM Brushes WHERE Kind = 'Marker'")
                .Single();
            if (legacyMarkers > 0)
                db.Database.ExecuteSqlRaw("UPDATE Brushes SET Kind = 'Round' WHERE Kind = 'Marker'");

            if (db.Brushes.Any())
                return;

            db.Brushes.AddRange(CreateDefaultBrushes());
            db.SaveChanges();
        }

        public static IEnumerable<BrushPreset> CreateDefaultBrushes()
        {
            return new[]
            {
                new BrushPreset
                {
                    Name = "Карандаш",
                    Kind = BrushKind.Round,
                    Size = 2.5,
                    Opacity = 1.0,
                    Spacing = 0.15,
                    Flow = 0.5,
                    IsBuiltIn = true
                },
                new BrushPreset
                {
                    Name = "Мягкая кисть",
                    Kind = BrushKind.Soft,
                    Size = 10.0,
                    Opacity = 0.75,
                    Spacing = 0.10,
                    Flow = 0.5,
                    IsBuiltIn = true
                },
                new BrushPreset
                {
                    Name = "Аэрограф",
                    Kind = BrushKind.Spray,
                    Size = 16.0,
                    Opacity = 0.45,
                    Spacing = 0.08,
                    Flow = 0.40,
                    IsBuiltIn = true
                },
                new BrushPreset
                {
                    Name = "Спрей-шум",
                    Kind = BrushKind.Spray,
                    Size = 28.0,
                    Opacity = 0.25,
                    Spacing = 0.06,
                    Flow = 0.90,
                    IsBuiltIn = true
                },
                new BrushPreset
                {
                    Name = "Квадратная",
                    Kind = BrushKind.Square,
                    Size = 6.0,
                    Opacity = 0.90,
                    Spacing = 0.15,
                    Flow = 0.5,
                    IsBuiltIn = true
                }
            };
        }
    }
}
