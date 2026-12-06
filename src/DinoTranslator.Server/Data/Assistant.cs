namespace DinoTranslator.Server.Data;

/// <summary>
/// Livro de consumo da assistente, só de inclusão: cada pedido ao provedor grava uma linha (conta, recurso,
/// modelo, tokens, custo e tempo). Nada aqui guarda o texto da conversa.
/// </summary>
public sealed class AssistantUsage
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    public required string Feature { get; set; }

    public required string Model { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long CacheReadTokens { get; set; }

    public long CacheWriteTokens { get; set; }

    /// <summary>Custo no provedor, em milionésimos de dólar.</summary>
    public long CostMicros { get; set; }

    public int LatencyMs { get; set; }

    public AssistantUsageOutcome Outcome { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

public enum AssistantUsageOutcome
{
    Ok = 0,

    /// <summary>O modelo recusou o pedido (os tokens são cobrados mesmo assim).</summary>
    Refused = 1,

    /// <summary>O provedor falhou ou demorou demais; o app usa a tradução local.</summary>
    Failed = 2,
}

/// <summary>Pacote extra de créditos para um mês (dado pelo dono do servidor, pelo comando users).</summary>
public sealed class AssistantCreditGrant
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    public int Credits { get; set; }

    /// <summary>Primeiro dia (UTC) do mês em que o pacote vale.</summary>
    public DateTime PeriodStartUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Registro de cada aceite ou recusa da assistente (o último vale).</summary>
public sealed class AssistantConsentRecord
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    public bool Accepted { get; set; }

    /// <summary>A versão do texto que a pessoa leu.</summary>
    public int Version { get; set; }

    public DateTime AtUtc { get; set; }
}

/// <summary>
/// Perfil linguístico da pessoa (Pro), em JSON. Só existe com a assistente aceita: é apagado quando ela
/// apaga o perfil, desliga a assistente ou apaga a conta.
/// </summary>
public sealed class AssistantProfile
{
    public Guid UserId { get; set; }

    public required string Json { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}
