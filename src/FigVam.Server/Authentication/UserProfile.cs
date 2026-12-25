using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace FigVam.Server.Authentication;

internal static class UserProfile
{
    internal const int NameLimit = 100;
    internal const int AboutLimit = 300;

    internal static string? GoogleName(ClaimsPrincipal principal)
    {
        var name = principal.FindFirstValue(ClaimTypes.Name)?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = string.Join(' ', new[] { principal.FindFirstValue(ClaimTypes.GivenName), principal.FindFirstValue(ClaimTypes.Surname) }
                .Where(value => !string.IsNullOrWhiteSpace(value))).Trim();
        return ValidName(name) ? name : null;
    }

    internal static bool ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= NameLimit && !name.Any(char.IsControl);

    // EnsureCreated does not add columns to an existing SQLite Identity database.
    // Preserve every existing account and its OAuth/Identity credentials.
    internal static async Task EnsureColumnAsync(FigVamIdentityDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA table_info('AspNetUsers')";
            await using (var reader = await command.ExecuteReaderAsync())
                while (await reader.ReadAsync())
                    if (reader.GetString(1) == nameof(FigVamIdentityUser.About)) return;
            command.CommandText = "ALTER TABLE AspNetUsers ADD COLUMN About TEXT NULL";
            await command.ExecuteNonQueryAsync();
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
