using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FigVam.Server.Authentication;

public static class IdentitySeed
{
    public static async Task InitializeIdentityAsync(this WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FigVamIdentityDbContext>();
        await db.Database.EnsureCreatedAsync();
        await RegistrationInvitations.EnsureTableAsync(db);
        await UserProfile.EnsureColumnAsync(db);
        if (!app.Environment.IsDevelopment()) return;
        var config = app.Configuration.GetSection("Authentication:DevelopmentUser");
        if (!config.GetValue("Enabled", false)) return;
        var username = config["UserName"] ?? "test user";
        var password = config["Password"];
        if (string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("DevelopmentUser:Password is required when the seed is enabled.");
        var users = scope.ServiceProvider.GetRequiredService<UserManager<FigVamIdentityUser>>();
        var existing = await users.FindByNameAsync(username);
        if (existing is not null) return;
        var user = new FigVamIdentityUser { Id = Guid.NewGuid().ToString("N"), UserName = username,
            Email = config["Email"] ?? "test@example.invalid", EmailConfirmed = true, Enabled = true,
            IsAdmin = !await users.Users.AnyAsync(u => u.IsAdmin && u.Enabled) };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
            throw new InvalidOperationException("Development user seed is invalid: " +
                string.Join(", ", result.Errors.Select(error => error.Code)));
    }
}
