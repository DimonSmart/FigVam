using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace FigVam.Server.Authentication;

public sealed class RegistrationInvitation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public required string CodeHash { get; set; }
    public required string CreatedBy { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public string? Email { get; set; }
    public string? UsedBy { get; set; }
    public DateTime? UsedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
}

public sealed record InvitationSummary(string Id, DateTime CreatedUtc, DateTime ExpiresUtc, string? Email, string Status, string? UsedBy);
public sealed record CreatedInvitation(InvitationSummary Invitation, string Code);

public sealed class RegistrationInvitations(FigVamIdentityDbContext db, UserManager<FigVamIdentityUser> users)
{
    internal const string OAuthProperty = "figvam.registration.invitation";
    internal static readonly TimeSpan PreparationLifetime = TimeSpan.FromMinutes(10);

    internal static string? HashCode(string? code) =>
        code is { Length: 43 } && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code))) : null;

    internal static string? NormalizeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        email = email.Trim();
        if (email.Length > 254) throw new FormatException("Invalid email.");
        if (!new System.Net.Mail.MailAddress(email).Address.Equals(email, StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Invalid email.");
        return email;
    }

    internal static bool ValidLifetime(int hours) => hours is 1 or 24 or 168 or 720;

    public async Task<CreatedInvitation> CreateAsync(string adminId, string? email, int lifetimeHours, CancellationToken ct)
    {
        if (!ValidLifetime(lifetimeHours)) throw new ArgumentOutOfRangeException(nameof(lifetimeHours));
        var code = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = DateTime.UtcNow;
        var invitation = new RegistrationInvitation
        {
            CodeHash = HashCode(code)!, CreatedBy = adminId, CreatedUtc = now,
            ExpiresUtc = now.AddHours(lifetimeHours), Email = NormalizeEmail(email)
        };
        db.RegistrationInvitations.Add(invitation);
        await db.SaveChangesAsync(ct);
        return new(Summary(invitation, now), code);
    }

    public async Task<InvitationSummary[]> ListAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var items = await db.RegistrationInvitations.AsNoTracking()
            .OrderByDescending(i => i.CreatedUtc).ThenBy(i => i.Id).Take(100).ToArrayAsync(ct);
        return items.Select(i => Summary(i, now)).ToArray();
    }

    private static InvitationSummary Summary(RegistrationInvitation i, DateTime now) =>
        new(i.Id, DateTime.SpecifyKind(i.CreatedUtc, DateTimeKind.Utc), DateTime.SpecifyKind(i.ExpiresUtc, DateTimeKind.Utc), i.Email, i.UsedUtc is not null ? "used" :
            i.RevokedUtc is not null ? "revoked" : i.ExpiresUtc <= now ? "expired" : "active", i.UsedBy);

    public async Task<bool> RevokeAsync(string id, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return await db.RegistrationInvitations.Where(i => i.Id == id && i.UsedUtc == null && i.RevokedUtc == null && i.ExpiresUtc > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(i => i.RevokedUtc, now), ct) == 1;
    }

    private IQueryable<RegistrationInvitation> Active(string hash, DateTime now) =>
        db.RegistrationInvitations.Where(i => i.CodeHash == hash && i.UsedUtc == null && i.RevokedUtc == null && i.ExpiresUtc > now);

    public Task<bool> IsActiveAsync(string hash, CancellationToken ct) => Active(hash, DateTime.UtcNow).AnyAsync(ct);

    // All Identity operations use the same scoped DbContext and SQLite transaction.
    // A code is consumed together with the verified Google user and provider binding, never before.
    public async Task<FigVamIdentityUser?> RegisterGoogleAsync(ExternalLoginInfo info, string email, string? hash,
        string? bootstrapEmail, CancellationToken ct)
    {
        if (info.LoginProvider != GoogleDefaults.AuthenticationScheme || string.IsNullOrWhiteSpace(info.ProviderKey))
            return null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await users.FindByEmailAsync(email) is not null || await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey) is not null)
            return null;
        var bootstrap = hash is null && !string.IsNullOrWhiteSpace(bootstrapEmail) &&
            string.Equals(email, bootstrapEmail, StringComparison.OrdinalIgnoreCase) && !await users.Users.AnyAsync(ct);
        var now = DateTime.UtcNow;
        var user = new FigVamIdentityUser
        {
            Id = Guid.NewGuid().ToString("N"), UserName = email, Email = email,
            EmailConfirmed = true, IsAdmin = bootstrap, LastLoginUtc = now,
            DisplayName = UserProfile.GoogleName(info.Principal)
        };
        if (!bootstrap)
        {
            if (!await RedeemAsync(hash, email, user.Id, now, ct)) return null;
        }
        if (!(await users.CreateAsync(user)).Succeeded || !(await users.AddLoginAsync(user, info)).Succeeded) return null;
        await transaction.CommitAsync(ct);
        return user;
    }

    public async Task<(FigVamIdentityUser? User, IdentityResult? Result)> RegisterPasswordAsync(string hash,
        string email, string name, string password, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await users.FindByEmailAsync(email) is not null || await users.FindByNameAsync(email) is not null)
            return (null, null);
        var now = DateTime.UtcNow;
        var user = new FigVamIdentityUser
        {
            Id = Guid.NewGuid().ToString("N"), UserName = email, Email = email,
            DisplayName = name, RequiresEmailConfirmation = true
        };
        if (!await RedeemAsync(hash, email, user.Id, now, ct)) return (null, null);
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded) return (null, result);
        await transaction.CommitAsync(ct);
        return (user, result);
    }

    private async Task<bool> RedeemAsync(string? hash, string email, string userId, DateTime now, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(hash)) return false;
        var invitation = await Active(hash, now).AsNoTracking().SingleOrDefaultAsync(ct);
        if (invitation is null || invitation.Email is not null &&
            !string.Equals(users.NormalizeEmail(invitation.Email), users.NormalizeEmail(email), StringComparison.Ordinal)) return false;
        // The user and invitation are committed together.
        return await Active(hash, DateTime.UtcNow).ExecuteUpdateAsync(setters => setters
            .SetProperty(i => i.UsedBy, userId).SetProperty(i => i.UsedUtc, now), ct) == 1;
    }

    // EnsureCreated cannot extend an existing Identity database. This additive,
    // idempotent schema step preserves existing users, logins, and cookies.
    internal static Task EnsureTableAsync(FigVamIdentityDbContext db) => db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "RegistrationInvitations" (
            "Id" TEXT NOT NULL PRIMARY KEY, "CodeHash" TEXT NOT NULL, "CreatedBy" TEXT NOT NULL,
            "CreatedUtc" TEXT NOT NULL, "ExpiresUtc" TEXT NOT NULL, "Email" TEXT NULL,
            "UsedBy" TEXT NULL, "UsedUtc" TEXT NULL, "RevokedUtc" TEXT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_RegistrationInvitations_CodeHash" ON "RegistrationInvitations" ("CodeHash");
        """);
}
