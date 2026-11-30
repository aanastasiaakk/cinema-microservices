using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Bookings.Dal.Infrastructure;

/// <summary>
/// Застосовує SQL-міграції з папки Bookings.Dal/Migrations (вбудовані ресурси, порядок — за номером у назві).
/// Кожен скрипт ідемпотентний (IF OBJECT_ID / COL_LENGTH ... IS NULL), тому запуск при кожному старті безпечний.
/// </summary>
public static partial class MigrationRunner
{
    [GeneratedRegex(@"^\s*GO\s*(?:--.*)?$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();

    public static async Task ApplyAsync(string connectionString, ILogger logger, CancellationToken ct = default)
    {
        var assembly = typeof(MigrationRunner).Assembly;
        var scripts = assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Migrations.") && n.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToList();

        await using var connection = new SqlConnection(connectionString);
        for (var attempt = 1; ; attempt++)
        {
            try { await connection.OpenAsync(ct); break; }
            catch (SqlException ex) when (attempt < 10)
            {
                logger.LogWarning("Database is not ready for migrations (attempt {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }

        foreach (var name in scripts)
        {
            await using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var batches = GoSeparator().Split(await reader.ReadToEndAsync(ct)).Where(b => !string.IsNullOrWhiteSpace(b));
            foreach (var batch in batches)
            {
                // текст — вбудований ресурс збірки (довірене джерело)
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 60 };
                await command.ExecuteNonQueryAsync(ct);
            }
            logger.LogInformation("Migration {Migration} applied", name[(name.IndexOf(".Migrations.", StringComparison.Ordinal) + 12)..]);
        }
    }
}
