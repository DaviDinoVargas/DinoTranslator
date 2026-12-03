using System.Text;
using System.Text.RegularExpressions;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>Uma mensagem marcada: o original e, se a pessoa leu traduzida, a tradução.</summary>
/// <param name="At">A hora local em que foi escrita.</param>
/// <param name="Translation">null quando a mensagem já estava no idioma de quem lê (ou é dela).</param>
public sealed record ExcerptLine(string Author, DateTimeOffset At, string Original, string Language, string? Translation, string? ReaderLanguage);

/// <summary>
/// Trechos de uma conversa: o texto para copiar (com o original e a tradução, para levar a qualquer lugar)
/// e o texto para encaminhar a outra conversa do Plus (no idioma de quem encaminha, que é o que ela leu).
/// </summary>
public static partial class ChatExcerpt
{
    /// <summary>Mensagens de uma vez; o encaminhamento ainda tem o limite de tamanho da mensagem.</summary>
    public const int MaxMessages = 50;

    // Mesma regra do servidor para menções: o encaminhado não chama ninguém na conversa de destino.
    [GeneratedRegex(@"(?<![\w.@])@(?=[a-zA-Z0-9._-])")]
    private static partial Regex MentionStart();

    /// <summary>Para a área de transferência: autor, hora, o original e a tradução (quando houve).</summary>
    public static string ForCopy(string source, IReadOnlyList<ExcerptLine> lines)
    {
        var text = new StringBuilder();
        text.Append("Trecho de ").Append(source).Append(" · DinoTranslator").Append('\n');
        foreach (var line in lines)
        {
            text.Append('\n').Append(line.Author).Append(" (").Append(line.At.ToString("dd/MM/yyyy HH:mm")).Append(")\n");
            if (line.Translation is { } translation)
            {
                text.Append('[').Append(line.Language).Append("] ").Append(line.Original).Append('\n');
                text.Append('[').Append(line.ReaderLanguage).Append("] ").Append(translation).Append('\n');
            }
            else
            {
                text.Append(line.Original).Append('\n');
            }
        }
        return text.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// Para mandar em outra conversa: cada fala como quem encaminha leu (a tradução, quando houve),
    /// porque a mensagem nova sai no idioma dela e cada pessoa do destino a lê no seu. null se passar do limite.
    /// </summary>
    public static string? ForForward(string source, IReadOnlyList<ExcerptLine> lines, int maxLength)
    {
        var text = new StringBuilder();
        text.Append("Encaminhado de ").Append(source).Append(':');
        foreach (var line in lines)
        {
            var said = MentionStart().Replace((line.Translation ?? line.Original).Trim(), "@⁠");
            text.Append('\n').Append(line.Author).Append(": ").Append(said);
        }
        return text.Length <= maxLength ? text.ToString() : null;
    }
}
