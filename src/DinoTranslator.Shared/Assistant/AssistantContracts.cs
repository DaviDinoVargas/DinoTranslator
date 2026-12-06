namespace DinoTranslator.Shared.Assistant;

/// <summary>Endereços da camada da assistente (Pro).</summary>
public static class AssistantRoutes
{
    public const string Status = "/api/assistente/estado";
    public const string Consent = "/api/assistente/consentimento";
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
