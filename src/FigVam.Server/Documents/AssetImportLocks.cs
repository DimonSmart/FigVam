namespace FigVam.Server.Documents;

// All server instances use the same local storage directory. These bounded,
// import-only file leases do not participate in the document writer transaction.
// Never unlink a lease file: an open inode must remain the unique lock identity.
public sealed class AssetImportLocks(string storageDirectory)
{
    internal Task<FileStream> EnterCommandAsync(Guid documentId, Guid commandId, CancellationToken ct)
        => EnterAsync(documentId, ["command-" + (commandId.ToByteArray()[0] & 63)], ct);

    internal Task<FileStream> EnterDownloadAsync(Guid documentId, CancellationToken ct)
        => EnterAsync(documentId, ["download-0", "download-1"], ct);

    private async Task<FileStream> EnterAsync(Guid documentId, string[] slots, CancellationToken ct)
    {
        var path = Path.Combine(storageDirectory, "image-import-locks", documentId.ToString("N"));
        Directory.CreateDirectory(path);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var slot in slots)
            {
                try
                {
                    return new FileStream(Path.Combine(path, slot), FileMode.OpenOrCreate,
                        FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    // Another process may hold the lease. The caller's bounded
                    // cancellation/deadline also prevents indefinite IO retries.
                }
            }
            await Task.Delay(50, ct);
        }
    }
}
