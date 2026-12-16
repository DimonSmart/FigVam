using System.Security.Cryptography;

namespace FigVam.Server.Mcp;

// Access is serialized by the existing grant lease, including revocation.
// Staged bytes are transport state, never document data or an alternate package format.
internal sealed class McpPackageUpload
{
    private Guid documentId;
    private Guid uploadId;
    private string? hash;
    private byte[]? content;
    private int received;

    public string Put(Guid document, Guid upload, int offset, int total, string sha256, byte[] chunk, out int count)
    {
        count = received;
        if (content is null)
        {
            if (offset != 0) return "PACKAGE_UPLOAD_NOT_FOUND";
            documentId = document; uploadId = upload; hash = sha256;
            content = new byte[total];
        }
        if (documentId != document || uploadId != upload) return "PACKAGE_UPLOAD_ACTIVE";
        if (content.Length != total || !string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase))
            return "PACKAGE_UPLOAD_METADATA_MISMATCH";
        // Exact duplicate delivery is harmless; no overwrite of accepted bytes.
        if (offset < received)
            return offset + chunk.Length <= received && content.AsSpan(offset, chunk.Length).SequenceEqual(chunk)
                ? "OK" : "PACKAGE_UPLOAD_OFFSET_MISMATCH";
        if (offset != received) return "PACKAGE_UPLOAD_OFFSET_MISMATCH";
        chunk.CopyTo(content, offset);
        received += chunk.Length;
        count = received;
        if (received == total && !string.Equals(Convert.ToHexString(SHA256.HashData(content)), hash, StringComparison.OrdinalIgnoreCase))
        {
            Clear();
            return "PACKAGE_UPLOAD_HASH_MISMATCH";
        }
        return "OK";
    }

    public MemoryStream? Open(Guid document, Guid upload) =>
        documentId == document && uploadId == upload && content is not null && received == content.Length
            ? new MemoryStream(content, writable: false) : null;

    public bool Discard(Guid document, Guid upload)
    {
        if (documentId != document || uploadId != upload || content is null) return false;
        Clear();
        return true;
    }

    public void Clear()
    {
        content = null; hash = null; received = 0; documentId = Guid.Empty; uploadId = Guid.Empty;
    }
}
