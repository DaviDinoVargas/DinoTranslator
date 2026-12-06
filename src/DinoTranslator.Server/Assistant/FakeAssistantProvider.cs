using System.Text.Json;
using DinoTranslator.Shared.Assistant;

namespace DinoTranslator.Server.Assistant;

/// <summary>
/// Provedor de mentira, sem rede e sem custo real: respostas previsíveis para os testes e o teste de
/// ponta a ponta exercitarem o caminho inteiro (portão, créditos, cache, app). Só com
/// <c>Assistant:Provider=falso</c>.
/// </summary>
public sealed class FakeAssistantProvider : IAssistantProvider
{
    /// <summary>Tokens contados por caractere, para o custo andar de forma previsível.</summary>
    public Task<AssistantAnswer> AskAsync(AssistantAsk ask, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = Answer(ask);
        return Task.FromResult(new AssistantAnswer(text, ask.Model, ask.System.Length + ask.Prompt.Length, text.Length, 0, 0, Refused: false));
    }

    private static string Answer(AssistantAsk ask) => ask.Feature switch
    {
        AssistantFeatures.Summary => Summary(ask.Prompt),
        _ => "[Assistente] " + ask.Prompt,
    };

    /// <summary>Um resumo no formato pedido: conta as falas e põe quem falou primeiro na tarefa.</summary>
    private static string Summary(string prompt)
    {
        const string Open = "<transcricao>\n";
        var start = prompt.IndexOf(Open, StringComparison.Ordinal) + Open.Length;
        var lines = prompt[start..prompt.IndexOf("</transcricao>", StringComparison.Ordinal)]
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var first = lines.Length > 0 ? lines[0].Split(':')[0].Replace(" (escrito)", string.Empty, StringComparison.Ordinal) : string.Empty;
        return JsonSerializer.Serialize(new
        {
            summary = $"Conversa de teste com {lines.Length} falas.",
            topics = new[] { "Assunto de teste" },
            tasks = new[] { new { what = "Revisar a ata", who = first, when = "amanhã" } },
            decisions = new[] { "Seguir com o teste" },
        });
    }
}
