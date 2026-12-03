using System.Text;
using System.Text.Json.Serialization;

namespace DinoTranslator.Shared.Social;

[JsonConverter(typeof(JsonStringEnumConverter<AttachmentKind>))]
public enum AttachmentKind
{
    /// <summary>Qualquer arquivo: só baixa, nunca abre sozinho.</summary>
    File = 0,

    /// <summary>Foto (JPEG, PNG, GIF ou WebP), mostrada no chat.</summary>
    Image = 1,

    /// <summary>Áudio (mensagem de voz ou arquivo de som), tocado no chat.</summary>
    Audio = 2,
}

/// <summary>Um anexo de mensagem. O tipo vem do conteúdo do arquivo, não do nome nem do que o app disse.</summary>
public sealed record AttachmentInfo(Guid Id, string FileName, string ContentType, AttachmentKind Kind, long Size);

/// <summary>Quanto da cota de arquivos a conta usa, a cota e o maior arquivo aceito, em bytes.</summary>
public sealed record StorageInfo(long Used, long Quota, long MaxFileSize);

public static class AvatarLimits
{
    /// <summary>O app manda 256×256 em JPEG (dá uns 20 KB); o servidor aceita até 256 KB.</summary>
    public const int MaxBytes = 256 * 1024;
    public const int Size = 256;
}

public static class AttachmentLimits
{
    public const int MaxPerMessage = 10;
    public const int MaxFileNameLength = 120;

    /// <summary>Cabeçalho com o nome do arquivo no envio (codificado como em URL).</summary>
    public const string FileNameHeader = "X-Nome-Arquivo";

    /// <summary>
    /// Nome de arquivo seguro para mostrar e salvar: sem pastas, sem caracteres de controle nem de
    /// direção do texto (que disfarçam "foto‮gpj.exe" como "fotoexe.jpg"), sem os proibidos no
    /// Windows, sem ponto ou espaço no fim; até 120 caracteres, mantendo a extensão.
    /// </summary>
    public static string CleanFileName(string? name)
    {
        var builder = new StringBuilder();
        var last = (name ?? string.Empty).Replace('\\', '/');
        last = last[(last.LastIndexOf('/') + 1)..];
        foreach (var c in last.Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(c) || IsBidiControl(c) || c is '<' or '>' or ':' or '"' or '|' or '?' or '*')
            {
                continue;
            }
            builder.Append(c);
        }
        var clean = builder.ToString().Trim().TrimEnd('.', ' ');
        if (clean.Length > MaxFileNameLength)
        {
            var dot = clean.LastIndexOf('.');
            var extension = dot > 0 && clean.Length - dot <= 12 ? clean[dot..] : string.Empty;
            clean = clean[..(MaxFileNameLength - extension.Length)].TrimEnd('.', ' ') + extension;
        }
        return clean.Trim('.').Length == 0 ? "arquivo" : clean;
    }

    private static bool IsBidiControl(char c) => c is '؜' or '‎' or '‏' or (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩');
}
