using System.Globalization;
using System.Text;
using SkiaSharp;
using WorkFlow.Mvc.Exceptions;

namespace WorkFlow.Mvc.Services;

internal sealed record TaskAttachmentContent(string Name, string ContentType, byte[] Bytes)
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxRequestBytes = MaxBytes + 64 * 1024;

    public static async Task<TaskAttachmentContent> ReadAsync(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length is < 1 or > MaxBytes)
            throw new GecersizGorevException("1 bayt ile 5 MB arasında bir dosya seçin.");
        var name = Path.GetFileName(file.FileName.Replace('\\', '/')).Trim();
        if (name.Length is < 1 or > 160 ||
            name.Any(character => char.GetUnicodeCategory(character) is UnicodeCategory.Control or UnicodeCategory.Format))
            throw new GecersizGorevException("Geçerli bir dosya adı kullanın.");

        var extension = Path.GetExtension(name).ToLowerInvariant();
        var mediaType = extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".txt" => "text/plain",
            _ => throw new GecersizGorevException("Yalnızca PNG, JPEG ve UTF-8 TXT dosyaları yüklenebilir.")
        };
        await using var stream = file.OpenReadStream();
        var bytes = new byte[(int)file.Length];
        await stream.ReadExactlyAsync(bytes, cancellationToken);

        if (mediaType == "text/plain") ValidateText(bytes);
        else bytes = NormalizeImage(bytes, mediaType);
        if (bytes.Length > MaxBytes)
            throw new GecersizGorevException("İşlenen görsel 5 MB sınırını aşıyor.");
        return new TaskAttachmentContent(name, mediaType, bytes);
    }

    private static void ValidateText(byte[] bytes)
    {
        try
        {
            var decoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
            if (decoded.Any(character => char.IsControl(character) && character is not ('\t' or '\r' or '\n')))
                throw InvalidContent();
        }
        catch (DecoderFallbackException) { throw InvalidContent(); }
    }

    private static byte[] NormalizeImage(byte[] bytes, string mediaType)
    {
        var format = mediaType == "image/png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg;
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat != format || codec.Info.Width is < 1 or > 4096 ||
            codec.Info.Height is < 1 or > 4096 || (long)codec.Info.Width * codec.Info.Height > 8_000_000)
            throw InvalidContent();
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw InvalidContent();
        using var image = SKImage.FromBitmap(bitmap);
        using var normalized = image.Encode(format, 90);
        return normalized?.ToArray() ?? throw InvalidContent();
    }

    private static GecersizGorevException InvalidContent() =>
        new("Dosyanın içeriği belirtilen türle eşleşmiyor veya güvenli boyut sınırını aşıyor.");
}
