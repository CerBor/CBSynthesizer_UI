using Microsoft.EntityFrameworkCore;
using System.IO;

namespace CBSynthesizer_UI.ViewModel.Services
{
    /// <summary>
    /// Контекст базы данных приложения. Сейчас в базе живут пресеты кистей.
    /// </summary>
    public class AppDbContext : DbContext
    {
        public AppDbContext()
        {
            // EnsureCreated создаёт БД и применяет сиды из OnModelCreating
            // только при первом запуске. При последующих запусках возвращает false.
            Database.EnsureCreated();
            Brushes.Load();
        }

        public DbSet<BrushPreset> Brushes => Set<BrushPreset>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            Directory.CreateDirectory(BrushDatabase.DirectoryPath);
            optionsBuilder.UseSqlite($"Data Source={BrushDatabase.DatabasePath}");
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var brush = modelBuilder.Entity<BrushPreset>();
            brush.ToTable("Brushes");
            brush.HasKey(b => b.Id);
            brush.Property(b => b.Name).IsRequired().HasMaxLength(120);
            brush.Property(b => b.Kind).HasConversion<string>().HasMaxLength(32);

            // Сид-данные: EF Core сам вставит их при первом EnsureCreated.
            brush.HasData(BrushDatabase.CreateDefaultBrushes());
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
            // Конфигурация провайдера и EnsureCreated уже в AppDbContext.
            return new AppDbContext();
        }

        public static void Initialize()
        {
            // Создание и немедленное освобождение контекста —
            // этого достаточно, чтобы сработал конструктор AppDbContext
            // (EnsureCreated + загрузка кистей).
            using var db = CreateContext();
        }

        public static IEnumerable<BrushPreset> CreateDefaultBrushes()
        {
            // ВАЖНО: для HasData нужны явные Id — иначе EF Core не знает,
            // какие именно строки вставлять при сидировании.
            return new[]
            {
                new BrushPreset
                {
                    Id = 1,
                    Name = "Карандаш",
                    Kind = BrushKind.Round,
                    Size = 2.5,
                    Opacity = 1.0,
                    Flow = 0.5,
                    IsBuiltIn = true
                },
                new BrushPreset
                {
                    Id = 2,
                    Name = "Мягкая кисть",
                    Kind = BrushKind.Soft,
                    Size = 10.0,
                    Opacity = 0.75,
                    Flow = 0.5,
                    IsBuiltIn = true
                },
                new BrushPreset
                {
                    Id = 3,
                    Name = "Аэрограф",
                    Kind = BrushKind.Spray,
                    Size = 16.0,
                    Opacity = 0.45,
                    Flow = 0.40,
                    IsBuiltIn = true
                },
                new BrushPreset
                {
                    Id = 4,
                    Name = "Спрей-шум",
                    Kind = BrushKind.Spray,
                    Size = 28.0,
                    Opacity = 0.25,
                    Flow = 0.90,
                    IsBuiltIn = true
                },
                new BrushPreset
                {
                    Id = 5,
                    Name = "Квадратная",
                    Kind = BrushKind.Square,
                    Size = 6.0,
                    Opacity = 0.90,
                    Flow = 0.5,
                    IsBuiltIn = true
                }
            };
        }
    }
}