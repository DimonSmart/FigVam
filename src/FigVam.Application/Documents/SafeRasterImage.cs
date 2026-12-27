using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using FigVam.Domain.Documents;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace FigVam.Application.Documents;

public static class SafeRasterImage
{
    public const int MaxFrames = 256;
    public const long MaxAnimationPixels = 64L * 1024 * 1024;

    public static DocumentAsset? Inspect(Guid id, string? contentType, byte[]? content)
    {
        if (id == Guid.Empty || content is null || content.Length is 0 or > DocumentAssetValidator.MaxAssetBytes)
            return null;
        var format = contentType switch
        {
            "image/png" or "image/apng" => ImageFormat.Png,
            "image/jpeg" => ImageFormat.Jpeg,
            "image/gif" => ImageFormat.Gif,
            "image/webp" => ImageFormat.Webp,
            _ => ImageFormat.Unknown
        };
        if (format == ImageFormat.Unknown) return null;
        try
        {
            if (ImageCodecs.DetectFormat(content) != format) return null;
            // Keep the existing strict PNG subset validation for legacy uploads and validate
            // the PNG chunk envelope for all PNG variants before handing them to the codec.
            int? declaredFrames = null;
            if (format == ImageFormat.Png)
            {
                if (!ValidatePngEnvelope(content, out var simple, out declaredFrames)) return null;
                if (simple && contentType == "image/png") return InspectPng(id, content);
                if (contentType == "image/apng" && declaredFrames is null) return null;
            }
            if (!ImageCodecs.TryReadInfo(content, out var info) || !ValidSize(info) ||
                !ValidFrameCount(info.FrameCount, info.Width, info.Height)) return null;
            if (!ImageCodecs.TryOpenFrames(content, out var reader)) return null;
            using (reader)
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                if (!ValidFrameCount(reader.FrameCount, info.Width, info.Height) ||
                    (declaredFrames is int expected && reader.FrameCount != expected)) return null;
                var pixels = new byte[checked(info.Width * info.Height * 4)];
                // Decode the default image too: an APNG may have a separate static fallback.
                if (!ImageCodecs.TryDecodeInto(content, pixels, 0, PixelFormat.Rgba32, cancellationToken: timeout.Token)) return null;
                for (var i = 0; i < reader.FrameCount; i++)
                {
                    if (!reader.TryGetFrameInfo(i, out var frame) || !ValidSize(frame.Info) ||
                        frame.Info.Width != info.Width || frame.Info.Height != info.Height ||
                        !reader.TryDecodeFrameInto(i, pixels, 0, PixelFormat.Rgba32, cancellationToken: timeout.Token)) return null;
                }
            }
            return new(id, contentType!, Convert.ToHexStringLower(SHA256.HashData(content)), content.Length, info.Width, info.Height) { IsAnimated = info.FrameCount > 1 ? true : null };
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or
            OverflowException or NotSupportedException or OperationCanceledException or IndexOutOfRangeException)
        { return null; }
    }

    // Derivative of already validated, authorized image content. Only the default
    // frame is decoded; output is bounded and never enters document history.
    public static byte[]? Thumbnail(DocumentAsset asset, byte[] content, CancellationToken ct)
    {
        if (asset.Width is <= 0 or > DocumentAssetValidator.MaxDimension ||
            asset.Height is <= 0 or > DocumentAssetValidator.MaxDimension ||
            (long)asset.Width * asset.Height > DocumentAssetValidator.MaxPixels) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var rgba = new byte[checked(asset.Width * asset.Height * 4)];
            if (!ImageCodecs.TryDecodeInto(content, rgba, 0, PixelFormat.Rgba32, cancellationToken: timeout.Token)) return null;
            var scale = Math.Min(1d, 256d / Math.Max(asset.Width, asset.Height));
            var width = Math.Max(1, (int)Math.Round(asset.Width * scale));
            var height = Math.Max(1, (int)Math.Round(asset.Height * scale));
            var pixels = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    var source = ((y * asset.Height / height) * asset.Width + x * asset.Width / width) * 4;
                    rgba.AsSpan(source, 4).CopyTo(pixels.AsSpan((y * width + x) * 4, 4));
                }
            }
            return EncodeRgbaPng(width, height, pixels, timeout.Token);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or
            OverflowException or NotSupportedException or OperationCanceledException or IndexOutOfRangeException)
        { return null; }
    }

    public static byte[] EncodeRgbaPng(int width, int height, byte[] rgba, CancellationToken ct)
    {
        if (width is <= 0 or > DocumentAssetValidator.MaxDimension || height is <= 0 or > DocumentAssetValidator.MaxDimension ||
            (long)width * height > DocumentAssetValidator.MaxPixels || rgba.Length != (long)width * height * 4)
            throw new ArgumentException("Invalid RGBA dimensions.");
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, true))
        {
            var row = new byte[1 + width * 4];
            for (var y = 0; y < height; y++)
            {
                ct.ThrowIfCancellationRequested();
                rgba.AsSpan(y * width * 4, width * 4).CopyTo(row.AsSpan(1));
                zlib.Write(row);
            }
        }
        using var png = new MemoryStream();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; header[9] = 6;
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressed.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    // Decode an already verified static raster at its natural size. The caller
    // must pass metadata from Inspect or the authorized resource manifest.
    public static byte[]? DecodeRgba(DocumentAsset asset, byte[] content, CancellationToken ct)
    {
        if (asset.Width is <= 0 or > DocumentAssetValidator.MaxDimension || asset.Height is <= 0 or > DocumentAssetValidator.MaxDimension ||
            (long)asset.Width * asset.Height > DocumentAssetValidator.MaxPixels || content.Length > DocumentAssetValidator.MaxAssetBytes)
            return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var rgba = new byte[checked(asset.Width * asset.Height * 4)];
            return ImageCodecs.TryDecodeInto(content, rgba, 0, PixelFormat.Rgba32, cancellationToken: timeout.Token) ? rgba : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or
            NotSupportedException or IndexOutOfRangeException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        { return null; }
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
        output.Write(size);
        var body = new byte[4 + data.Length];
        type.CopyTo(body); data.CopyTo(body.AsSpan(4));
        output.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(size, Crc(body));
        output.Write(size);
    }

    private static bool ValidSize(ImageInfo info) =>
        info.Width is > 0 and <= DocumentAssetValidator.MaxDimension &&
        info.Height is > 0 and <= DocumentAssetValidator.MaxDimension &&
        (long)info.Width * info.Height <= DocumentAssetValidator.MaxPixels;

    private static bool ValidFrameCount(int count, int width, int height) =>
        count is > 0 and <= MaxFrames && (long)count * width * height <= MaxAnimationPixels;

    private static bool ValidatePngEnvelope(ReadOnlySpan<byte> bytes, out bool simple, out int? declaredFrames)
    {
        simple = true;
        declaredFrames = null;
        if (bytes.Length < 57 || !bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return false;
        var offset = 8;
        var chunks = 0;
        var hasData = false;
        while (offset < bytes.Length)
        {
            if (++chunks > 1024 || bytes.Length - offset < 12) return false;
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            if (length > (uint)(bytes.Length - offset - 12)) return false;
            var size = (int)length;
            var type = bytes.Slice(offset + 4, 4);
            var data = bytes.Slice(offset + 8, size);
            if (Crc(bytes.Slice(offset + 4, size + 4)) != BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + 8 + size)..])) return false;
            if (offset == 8 && !type.SequenceEqual("IHDR"u8)) return false;
            if (type.SequenceEqual("IHDR"u8))
            {
                if (offset != 8 || size != 13) return false;
                var w = BinaryPrimitives.ReadUInt32BigEndian(data);
                var h = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                if (w is 0 or > DocumentAssetValidator.MaxDimension || h is 0 or > DocumentAssetValidator.MaxDimension ||
                    (long)w * h > DocumentAssetValidator.MaxPixels) return false;
                simple = data[8] == 8 && data[9] is 0 or 2 or 4 or 6 && data[10] == 0 && data[11] == 0 && data[12] == 0;
            }
            else if (type.SequenceEqual("IDAT"u8)) hasData = true;
            else if (type.SequenceEqual("IEND"u8)) return hasData && size == 0 && offset + 12 == bytes.Length;
            else
            {
                simple = false;
                if (type.SequenceEqual("acTL"u8))
                {
                    if (hasData || declaredFrames is not null || size != 8) return false;
                    var frames = BinaryPrimitives.ReadUInt32BigEndian(data);
                    if (frames is 0 or > MaxFrames) return false;
                    declaredFrames = (int)frames;
                }
            }
            offset += size + 12;
        }
        return false;
    }

    // Canvas PNG encoders may include standard color-space and pixel-density chunks.
    // Capture PNGs retain the existing strict bounded decoder.
    public static DocumentAsset? InspectCapture(byte[] content)
    {
        if (content.Length is < 57 or > DocumentAssetValidator.MaxAssetBytes) return null;
        try { return InspectPng(Guid.NewGuid(), content, true); }
        catch (InvalidDataException) { return null; }
        catch (EndOfStreamException) { return null; }
    }

    private static DocumentAsset? InspectPng(Guid id, byte[] content, bool capture = false)
    {
        ReadOnlySpan<byte> bytes = content;
        if (!bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return null;
        var offset = 8; int width = 0, height = 0, channels = 0, chunks = 0;
        var ended = false; var hasData = false;
        using var compressed = new MemoryStream();
        while (offset < bytes.Length)
        {
            if (++chunks > 1024 || bytes.Length - offset < 12) return null;
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            if (length > (uint)(bytes.Length - offset - 12)) return null;
            var size = (int)length;
            var type = bytes.Slice(offset + 4, 4);
            var data = bytes.Slice(offset + 8, size);
            if (Crc(bytes.Slice(offset + 4, size + 4)) != BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + 8 + size)..])) return null;
            if (type.SequenceEqual("IHDR"u8))
            {
                if (offset != 8 || size != 13 || data[8] != 8 || data[10] != 0 || data[11] != 0 || data[12] != 0) return null;
                var w = BinaryPrimitives.ReadUInt32BigEndian(data); var h = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                if (w is 0 or > DocumentAssetValidator.MaxDimension || h is 0 or > DocumentAssetValidator.MaxDimension || (long)w * h > DocumentAssetValidator.MaxPixels) return null;
                width = (int)w; height = (int)h;
                channels = data[9] switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
                if (channels == 0) return null;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (width == 0 || ended) return null;
                hasData = true; compressed.Write(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (!hasData || size != 0 || offset + 12 != bytes.Length) return null;
                ended = true;
            }
            else if (!capture || width == 0 || hasData || !(type.SequenceEqual("sRGB"u8) && size == 1 ||
                type.SequenceEqual("gAMA"u8) && size == 4 || type.SequenceEqual("cHRM"u8) && size == 32 ||
                type.SequenceEqual("pHYs"u8) && size == 9)) return null;
            offset += size + 12;
        }
        if (!ended || compressed.Length < 6) return null;
        var zlibBytes = compressed.ToArray();
        // Reject preset dictionaries and unsupported compression before decompression.
        if (zlibBytes[0] != 0x78 || (zlibBytes[1] & 0x20) != 0 || ((zlibBytes[0] << 8) + zlibBytes[1]) % 31 != 0) return null;
        using var zlibInput = new ExactZlibInput(zlibBytes);
        using var zlib = new ZLibStream(zlibInput, CompressionMode.Decompress, leaveOpen: true);
        var row = new byte[checked(width * channels + 1)];
        uint adlerA = 1, adlerB = 0;
        for (var y = 0; y < height; y++)
        {
            zlib.ReadExactly(row);
            if (row[0] > 4) return null;
            foreach (var b in row) { adlerA = (adlerA + b) % 65521; adlerB = (adlerB + adlerA) % 65521; }
        }
        if (zlib.ReadByte() != -1 || zlibInput.Position != zlibInput.Length || ((adlerB << 16) | adlerA) != BinaryPrimitives.ReadUInt32BigEndian(zlibBytes.AsSpan(zlibBytes.Length - 4))) return null;
        return new(id, "image/png", Convert.ToHexStringLower(SHA256.HashData(content)), content.Length, width, height);
    }

    // Prevent inflater read-ahead from hiding bytes after the zlib trailer.
    private sealed class ExactZlibInput(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 1));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 1)]);
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xffffffff;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        }
        return ~crc;
    }
}
