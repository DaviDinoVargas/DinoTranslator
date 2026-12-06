using System.Text.Json;

namespace DinoTranslator.Server.Assistant;

/// <summary>Um pedido ao modelo de linguagem.</summary>
/// <param name="System">Instruções fixas do recurso (vão para o cache de prompt do provedor).</param>
/// <param name="Prompt">O pedido da vez (o texto da conversa).</param>
/// <param name="Schema">Esquema JSON da resposta, quando o recurso devolve dados estruturados.</param>
public sealed record AssistantAsk(
    string Feature,
    string Model,
    string Effort,
    string System,
    string Prompt,
    IReadOnlyDictionary<string, JsonElement>? Schema,
    int MaxTokens);

/// <summary>A resposta e o que ela custou em tokens.</summary>
public sealed record AssistantAnswer(
    string Text,
    string Model,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    bool Refused);

public interface IAssistantProvider
{
    Task<AssistantAnswer> AskAsync(AssistantAsk ask, CancellationToken cancellationToken);
}

/// <summary>Sem provedor configurado: nunca é chamado (o portão recusa antes).</summary>
public sealed class NoAssistantProvider : IAssistantProvider
{
    public Task<AssistantAnswer> AskAsync(AssistantAsk ask, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Assistente desligada neste servidor.");
}
