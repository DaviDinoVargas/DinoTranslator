using DinoTranslator.Shared.Social;

namespace DinoTranslator.Server.Files;

/// <summary>
/// Descobre o tipo do arquivo pelos primeiros bytes. Só o que é reconhecido aqui vira foto ou áudio
/// no chat; o resto (inclusive SVG e HTML) é arquivo comum, servido para baixar.
/// </summary>
public static class FileSniffer
{
    public const int HeadLength = 16;

    public static (AttachmentKind Kind, string ContentType) Detect(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return (AttachmentKind.Image, "image/jpeg");
        }
        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return (AttachmentKind.Image, "image/png");
        }
        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
        {
            return (AttachmentKind.Image, "image/gif");
        }
        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8))
        {
            return (AttachmentKind.Image, "image/webp");
        }
        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WAVE"u8))
        {
            return (AttachmentKind.Audio, "audio/wav");
        }
        if (head.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]))
        {
            return (AttachmentKind.Audio, "audio/webm");
        }
        if (head.StartsWith("OggS"u8))
        {
            return (AttachmentKind.Audio, "audio/ogg");
        }
        if (head.StartsWith("ID3"u8) || head.Length >= 2 && head[0] == 0xFF && (head[1] & 0xE6) == 0xE2)
        {
            return (AttachmentKind.Audio, "audio/mpeg");
        }
        if (head.Length >= 12 && head[4..8].SequenceEqual("ftyp"u8) && head[8..12].SequenceEqual("M4A "u8))
        {
            return (AttachmentKind.Audio, "audio/mp4");
        }
        return (AttachmentKind.File, "application/octet-stream");
    }
}
