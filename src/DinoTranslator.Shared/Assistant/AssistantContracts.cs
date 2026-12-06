namespace DinoTranslator.Shared.Assistant;

/// <summary>Endereços da camada da assistente (Pro).</summary>
public static class AssistantRoutes
{
    public const string Status = "/api/assistente/estado";
    public const string Consent = "/api/assistente/consentimento";
    public const string Summary = "/api/assistente/resumo";
    public const string Translate = "/api/assistente/traducao";
    public const string Correct = "/api/assistente/correcao";
    public const string Explain = "/api/assistente/explicacao";
    public const string Suggest = "/api/assistente/sugestoes";
    public const string Profile = "/api/assistente/perfil";
}

/// <summary>Os recursos da assistente do Pro; cada um tem o seu limite mensal.</summary>
public static class AssistantFeatures
{
    public const string Summary = "resumo";
    public const string Translation = "traducao";
    public const string Correction = "correcao";
    public const string Explanation = "explicacao";
    public const string Suggestions = "sugestoes";

    public static readonly IReadOnlyList<string> All = [Summary, Translation, Correction, Explanation, Suggestions];

    /// <summary>O nome para a pessoa.</summary>
    public static string Name(string feature) => feature switch
    {
        Summary => "Resumos de chamada",
        Translation => "Traduções com contexto",
        Correction => "Correções",
        Explanation => "Explicações",
        Suggestions => "Sugestões de resposta",
        _ => feature,
    };
}

/// <summary>
/// O aceite da assistente: o texto que a pessoa leu tem versão; se o texto mudar, a versão sobe e o aceite
/// antigo deixa de valer até ela aceitar de novo.
/// </summary>
public static class AssistantConsentText
{
    public const int Version = 1;

    public const string Text =
        "Com a assistente ligada, o texto das conversas em que você usar um recurso da assistente (a mensagem, as " +
        "anteriores que dão o contexto e a ata da chamada que você pedir para resumir) vai do servidor " +
        "do DinoTranslator para o provedor externo indicado nesta tela, que devolve a resposta. Pelos " +
        "termos contratados, o que chega ao provedor não é usado para treinar os sistemas dele. O servidor guarda o consumo (recurso, tokens e custo) e, por " +
        "até um dia, a resposta, para não cobrar duas vezes o mesmo pedido; o texto da conversa não fica " +
        "guardado para a assistente. Você pode desligar a assistente em cada conversa ou em tudo, quando quiser.";
}

/// <summary>Como está a assistente da conta: aceite, créditos do mês e o uso de cada recurso.</summary>
/// <param name="Available">O servidor tem um provedor da assistente configurado.</param>
/// <param name="Pro">A conta tem o Pro valendo.</param>
/// <param name="Provider">Quem recebe o texto (o provedor externo configurado no servidor).</param>
/// <param name="ConsentedAt">Quando a pessoa aceitou a versão atual do texto (null = não aceitou ou desligou).</param>
/// <param name="CreditsTotal">Créditos do mês: os do plano mais os pacotes extras.</param>
/// <param name="RenewsAt">Quando os créditos e os limites voltam (início do próximo mês, UTC).</param>
public sealed record AssistantStatus(
    bool Available,
    bool Pro,
    DateTimeOffset? ConsentedAt,
    int CreditsTotal,
    int CreditsUsed,
    DateTimeOffset RenewsAt,
    IReadOnlyList<AssistantFeatureUsage> Features,
    string? Provider = null)
{
    public bool Consented => ConsentedAt is not null;

    public int CreditsLeft => Math.Max(0, CreditsTotal - CreditsUsed);
}

public sealed record AssistantFeatureUsage(string Feature, int Used, int Limit);

/// <param name="Version">A versão do texto que a pessoa leu (<see cref="AssistantConsentText.Version"/>).</param>
public sealed record AssistantConsentRequest(bool Accepted, int Version);

/// <summary>Limites do pedido de resumo (uma ata de até umas 3 horas de conversa).</summary>
public static class SummaryLimits
{
    public const int MaxLines = 3000;
    public const int MaxLineLength = 2000;
    public const int MaxTotalChars = 200_000;
    public const int MaxSpeakerLength = 64;

    /// <summary>Corpo do pedido no servidor (o resto da API aceita até 64 KB).</summary>
    public const int MaxRequestBytes = 1024 * 1024;

    public const int MaxTopics = 12;
    public const int MaxTasks = 20;
    public const int MaxDecisions = 12;
    public const int MaxItemLength = 300;
    public const int MaxSummaryLength = 2000;

    /// <summary>O que há de errado no pedido, ou null.</summary>
    public static string? Validate(SummaryRequest? request)
    {
        if (request is null || !Languages.IsSupported(request.Language))
        {
            return "Idioma do resumo inválido.";
        }
        if (request.Lines is not { Count: > 0 and <= MaxLines } lines)
        {
            return $"A ata precisa ter de 1 a {MaxLines} falas.";
        }
        var total = 0;
        foreach (var line in lines)
        {
            if (line is null || string.IsNullOrWhiteSpace(line.Text) || line.Text.Length > MaxLineLength
                || (line.Translation?.Length ?? 0) > MaxLineLength
                || string.IsNullOrWhiteSpace(line.Speaker) || line.Speaker.Length > MaxSpeakerLength)
            {
                return "Fala inválida na ata.";
            }
            total += line.Text.Length + (line.Translation?.Length ?? 0);
        }
        return total > MaxTotalChars ? "A ata é grande demais para resumir de uma vez." : null;
    }
}

/// <summary>Uma fala da ata enviada para o resumo.</summary>
public sealed record SummaryLine(string Speaker, string Text, string? Translation = null, bool Written = false);

/// <param name="Language">Idioma em que o resumo deve vir (o da pessoa).</param>
public sealed record SummaryRequest(string Language, IReadOnlyList<SummaryLine> Lines);

/// <summary>Resumo da chamada: o que se falou, os assuntos, as tarefas e as decisões.</summary>
public sealed record CallSummary(
    string Summary,
    IReadOnlyList<string> Topics,
    IReadOnlyList<SummaryTask> Tasks,
    IReadOnlyList<string> Decisions);

/// <param name="Who">Quem ficou de fazer (vazio se a conversa não disse).</param>
/// <param name="When">Prazo dito na conversa (vazio se não houve).</param>
public sealed record SummaryTask(string What, string Who, string When);

/// <summary>Limites da assistente no chat.</summary>
public static class ChatAssistantLimits
{
    /// <summary>Quantas mensagens anteriores vão como contexto.</summary>
    public const int ContextMessages = 8;

    /// <summary>Cada mensagem do contexto é cortada neste tamanho.</summary>
    public const int ContextMessageLength = 500;

    public const int MaxNotes = 5;
    public const int MaxNoteLength = 200;
    public const int MaxExplanationLength = 1500;
    public const int Suggestions = 3;
    public const int MaxSuggestionLength = 200;

    /// <summary>Quantos termos do glossário vão no pedido.</summary>
    public const int MaxGlossaryTerms = 60;
}

/// <summary>Traduzir com a assistente uma mensagem que já está na conversa (o servidor busca o texto e o contexto).</summary>
public sealed record AssistantTranslateRequest(Guid ChannelId, long MessageId, string Target);

public sealed record AssistantTranslation(string Text);

/// <summary>Revisar o rascunho antes de mandar, no idioma em que foi escrito.</summary>
public sealed record AssistantCorrectRequest(Guid ChannelId, string Text, string Language);

/// <param name="Text">O texto revisado (igual ao original se não havia o que mudar).</param>
/// <param name="Notes">O que mudou, em poucas palavras, no idioma do texto.</param>
public sealed record AssistantCorrection(string Text, IReadOnlyList<string> Notes)
{
    public bool Changed(string original) => !string.Equals(Text.Trim(), original.Trim(), StringComparison.Ordinal);
}

/// <summary>Explicar expressões e referências culturais de uma mensagem, no idioma de quem lê.</summary>
public sealed record AssistantExplainRequest(Guid ChannelId, long MessageId, string Language);

public sealed record AssistantExplanation(string Text);

/// <summary>Sugerir respostas curtas para a conversa, no idioma de quem vai responder.</summary>
public sealed record AssistantSuggestRequest(Guid ChannelId, string Language);

public sealed record AssistantSuggestions(IReadOnlyList<string> Replies);

/// <summary>
/// Perfil linguístico da pessoa (Pro): como ela gosta de ler e escrever. Fica no servidor só com a
/// Assistente aceita, entra nos pedidos de tradução, correção e sugestões dela, e é apagado quando ela
/// apaga ou desliga a assistente.
/// </summary>
/// <param name="Formality">"formal", "informal" ou null (seguir o tom de quem escreveu).</param>
/// <param name="Region">De onde é o jeito de falar dela (ex.: "Rio de Janeiro", "Kyiv").</param>
/// <param name="Style">Como ela escreve, em poucas palavras (ex.: "direto, com humor, sem emojis").</param>
/// <param name="Vocabulary">Palavras e expressões que ela usa e quer ver nas traduções.</param>
/// <param name="Shared">
/// Tradução bilateral: o perfil (região, estilo e vocabulário, sem a formalidade) também ajuda a assistente
/// de quem lê as mensagens dela a entender o jeito dela escrever. Desligado por padrão.
/// </param>
public sealed record LinguisticProfile(
    string? Formality = null,
    string? Region = null,
    string? Style = null,
    IReadOnlyList<string>? Vocabulary = null,
    bool Shared = false)
{
    public static readonly LinguisticProfile Empty = new();

    public bool IsEmpty => Formality is null && string.IsNullOrWhiteSpace(Region) && string.IsNullOrWhiteSpace(Style) && Vocabulary is not { Count: > 0 };

    /// <summary>O mesmo perfil com espaços tirados e termos repetidos ou vazios fora.</summary>
    public LinguisticProfile Normalized() => new(
        Formality,
        string.IsNullOrWhiteSpace(Region) ? null : Region.Trim(),
        string.IsNullOrWhiteSpace(Style) ? null : Style.Trim(),
        Vocabulary is null ? null : [.. Vocabulary.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)],
        Shared);
}

public static class ProfileLimits
{
    public const int MaxRegionLength = 60;
    public const int MaxStyleLength = 300;
    public const int MaxVocabulary = 30;
    public const int MaxTermLength = 60;

    public static readonly IReadOnlyList<string> Formalities = ["formal", "informal"];

    /// <summary>O que há de errado no perfil, ou null.</summary>
    public static string? Validate(LinguisticProfile? profile)
    {
        if (profile is null)
        {
            return "Perfil inválido.";
        }
        if (profile.Formality is not null && !Formalities.Contains(profile.Formality))
        {
            return "Formalidade inválida.";
        }
        if ((profile.Region?.Length ?? 0) > MaxRegionLength || (profile.Style?.Length ?? 0) > MaxStyleLength)
        {
            return $"Região até {MaxRegionLength} caracteres e estilo até {MaxStyleLength}.";
        }
        if (profile.Vocabulary is { } words && (words.Count > MaxVocabulary || words.Any(w => w is null || w.Length > MaxTermLength)))
        {
            return $"Até {MaxVocabulary} palavras, cada uma com até {MaxTermLength} caracteres.";
        }
        return null;
    }
}
