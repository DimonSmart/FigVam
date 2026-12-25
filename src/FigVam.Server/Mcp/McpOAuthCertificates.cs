using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FigVam.Server.Mcp;

internal static class McpOAuthCertificates
{
    internal static X509Certificate2 Load(IConfiguration config, string storageDirectory, string kind)
    {
        if (!config.GetValue<bool>("UseStorageCertificates"))
        {
            var path = config[kind + "CertificatePath"];
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("MCP OAuth requires a persistent " + kind + " certificate.");
            return X509CertificateLoader.LoadPkcs12FromFile(path, config[kind + "CertificatePassword"],
                X509KeyStorageFlags.EphemeralKeySet);
        }
        if (!string.IsNullOrEmpty(config[kind + "CertificatePath"]))
            throw new InvalidOperationException("Choose storage-managed or explicitly configured MCP OAuth certificates, not both.");

        var directory = Path.Combine(storageDirectory, ".mcp-oauth-keys");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var certificatePath = Path.Combine(directory, kind.ToLowerInvariant() + ".pfx");
        if (!File.Exists(certificatePath))
        {
            using var rsa = RSA.Create(3072);
            var request = new CertificateRequest("CN=FigVam MCP OAuth " + kind, rsa,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(
                kind == "Signing" ? X509KeyUsageFlags.DigitalSignature : X509KeyUsageFlags.KeyEncipherment, true));
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            var temporary = certificatePath + "." + Guid.NewGuid().ToString("N");
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var stream = new FileStream(temporary, options))
                    stream.Write(certificate.Export(X509ContentType.Pfx, ""));
                try { File.Move(temporary, certificatePath); }
                catch (IOException) when (File.Exists(certificatePath)) { /* Another startup created the key. */ }
            }
            finally { File.Delete(temporary); }
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(certificatePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        // Never replace an unreadable or expired existing key silently: that would break active authorizations.
        return X509CertificateLoader.LoadPkcs12FromFile(certificatePath, "", X509KeyStorageFlags.EphemeralKeySet);
    }
}
