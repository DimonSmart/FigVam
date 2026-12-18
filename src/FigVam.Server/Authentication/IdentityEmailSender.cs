using System.Net;
using System.Net.Mail;

namespace FigVam.Server.Authentication;

public interface IIdentityEmailSender
{
    bool IsConfigured { get; }
    Task SendAsync(string recipient, string subject, string verificationUrl);
}

public sealed class SmtpIdentityEmailSender(IConfiguration configuration) : IIdentityEmailSender
{
    private readonly IConfigurationSection settings = configuration.GetSection("Authentication:Email:Smtp");

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(settings["Host"]) &&
        !string.IsNullOrWhiteSpace(settings["From"]) &&
        !string.IsNullOrWhiteSpace(configuration["Authentication:PublicOrigin"]);

    public async Task SendAsync(string recipient, string subject, string verificationUrl)
    {
        if (!IsConfigured) throw new InvalidOperationException("SMTP delivery is not configured.");

        using var message = new MailMessage(settings["From"]!, recipient, subject,
            "Open the following link to verify your email address:\n" + verificationUrl);
        using var smtp = new SmtpClient(settings["Host"]!,
            settings.GetValue("Port", 587))
        {
            EnableSsl = true
        };
        var user = settings["UserName"];
        if (!string.IsNullOrWhiteSpace(user))
            smtp.Credentials = new NetworkCredential(user, settings["Password"]);
        await smtp.SendMailAsync(message);
    }
}
