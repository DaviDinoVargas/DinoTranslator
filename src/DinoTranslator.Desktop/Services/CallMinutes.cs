using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DinoTranslator.Shared;
using DinoTranslator.Shared.Assistant;

namespace DinoTranslator.Desktop.Services;

/// <summary>Uma fala (ou mensagem escrita) da ata: quem, quando, o original e a tradução.</summary>
public sealed record MinutesLine(
    DateTimeOffset At,
    string Speaker,
    string SourceLanguage,
    string SourceText,
    string? TargetLanguage,
    string? TranslatedText,
    bool Written);

/// <summary>Ata de uma chamada: o que foi dito enquanto ela esteve ligada.</summary>
/// <param name="Summary">Resumo feito pela assistente (Pro), quando a pessoa pede; fica guardado junto.</param>
public sealed record CallMinutes(
    string Id,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    string Me,
    string Peer,
    IReadOnlyList<MinutesLine> Lines,
    CallSummary? Summary = null)
{
    /// <summary>O pedido de resumo: cada fala com a tradução, no idioma em que a pessoa quer ler.</summary>
    public SummaryRequest SummaryRequest(string language) => new(language,
        [.. Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.SourceText))
            .Select(l => new SummaryLine(l.Speaker, l.SourceText, string.IsNullOrWhiteSpace(l.TranslatedText) ? null : l.TranslatedText, l.Written))]);
}

public sealed record MinutesSummary(string Id, DateTimeOffset StartedAt, DateTimeOffset EndedAt, string Peer, int Lines);

/// <summary>
/// Atas guardadas neste computador, cada uma num arquivo cifrado com a chave do Windows da pessoa
/// (DPAPI): outro usuário do computador, ou o arquivo copiado para outra máquina, não lê. Nada vai
/// para servidor nenhum sozinho: exportar em texto ou pedir o resumo da assistente (Pro) é escolha da pessoa.
/// </summary>
public sealed partial class CallMinutesStore(string folder)
{
    /// <summary>Acima disso, as mais antigas saem para dar lugar às novas.</summary>
    public const int MaxKept = 500;

    private const string Extension = ".ata";
    private static readonly byte[] Entropy = "DinoTranslator.ata.v1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public event Action? Changed;

    public static string NewId(DateTimeOffset now) =>
        $"{now.UtcDateTime:yyyyMMdd-HHmmss}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3))}";

    public void Save(CallMinutes minutes)
    {
        if (!ValidId(minutes.Id))
        {
            throw new ArgumentException("Id de ata inválido.", nameof(minutes));
        }
        Directory.CreateDirectory(folder);
        var protectedBytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(minutes, Json), Entropy, DataProtectionScope.CurrentUser);
        var path = PathOf(minutes.Id);
        File.WriteAllBytes(path + ".tmp", protectedBytes);
        File.Move(path + ".tmp", path, overwrite: true);
        foreach (var old in Files().Skip(MaxKept))
        {
            File.Delete(old);
        }
        Changed?.Invoke();
    }

    /// <summary>As atas, da mais nova para a mais antiga (as que não abrem, de outra conta do Windows, ficam de fora).</summary>
    public IReadOnlyList<MinutesSummary> List() =>
        [.. Files()
            .Select(path => Read(Path.GetFileNameWithoutExtension(path)))
            .OfType<CallMinutes>()
            .Select(m => new MinutesSummary(m.Id, m.StartedAt, m.EndedAt, m.Peer, m.Lines.Count))];

    public CallMinutes? Load(string id) => ValidId(id) ? Read(id) : null;

    /// <summary>Quantas atas há (sem abrir nenhuma).</summary>
    public int Count => Files().Count();

    public bool Delete(string id)
    {
        if (!ValidId(id) || !File.Exists(PathOf(id)))
        {
            return false;
        }
        File.Delete(PathOf(id));
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// A ata em texto simples: cabeçalho e uma linha por fala, com a tradução embaixo. Com
    /// <paramref name="only"/>, só esses trechos (compartilhar parte da conversa).
    /// </summary>
    public static string ToText(CallMinutes minutes, IEnumerable<MinutesLine>? only = null, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var culture = CultureInfo.GetCultureInfo("pt-BR");
        DateTime Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone).DateTime;
        var text = new StringBuilder();
        var duration = minutes.EndedAt - minutes.StartedAt;
        text.AppendLine($"Ata da chamada: {minutes.Me} e {minutes.Peer}");
        text.AppendLine(string.Create(culture,
            $"{Local(minutes.StartedAt):d 'de' MMMM 'de' yyyy, HH:mm} – {Local(minutes.EndedAt):HH:mm} ({Math.Max(1, (int)Math.Round(duration.TotalMinutes))} min)"));
        text.AppendLine();
        if (only is null && minutes.Summary is { } summary)
        {
            text.AppendLine("Resumo (assistente)");
            text.AppendLine(summary.Summary);
            if (summary.Topics.Count > 0)
            {
                text.AppendLine("Assuntos: " + string.Join("; ", summary.Topics));
            }
            foreach (var task in summary.Tasks)
            {
                var who = task.Who.Length > 0 ? $"{task.Who}: " : string.Empty;
                var when = task.When.Length > 0 ? $" ({task.When})" : string.Empty;
                text.AppendLine($"Tarefa: {who}{task.What}{when}");
            }
            foreach (var decision in summary.Decisions)
            {
                text.AppendLine("Decidido: " + decision);
            }
            text.AppendLine();
        }
        foreach (var line in only ?? minutes.Lines)
        {
            var written = line.Written ? " (escrito)" : string.Empty;
            text.AppendLine(string.Create(culture, $"[{Local(line.At):HH:mm:ss}] {line.Speaker}{written}: {line.SourceText}"));
            if (line.TranslatedText is { Length: > 0 } translated && line.TargetLanguage is { } target)
            {
                text.AppendLine($"    → {Tag(target)} {translated}");
            }
        }
        return text.ToString();
    }

    public static bool ValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    private static string Tag(string language) => Languages.IsSupported(language) ? Languages.Get(language).Tag : language;

    private CallMinutes? Read(string id)
    {
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(PathOf(id)), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<CallMinutes>(bytes, Json) is { } minutes && minutes.Id == id ? minutes : null;
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Os arquivos de ata, do mais novo para o mais antigo (o nome começa pela data).</summary>
    private IEnumerable<string> Files() =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*" + Extension)
                .Where(path => ValidId(Path.GetFileNameWithoutExtension(path)))
                .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
            : [];

    private string PathOf(string id) => Path.Combine(folder, id + Extension);

    [GeneratedRegex("^[0-9]{8}-[0-9]{6}-[0-9a-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
