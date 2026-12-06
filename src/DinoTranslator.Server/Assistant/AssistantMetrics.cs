using System.Diagnostics;
using System.Diagnostics.Metrics;
using DinoTranslator.Server.Data;

namespace DinoTranslator.Server.Assistant;

/// <summary>
/// Métricas da assistente no medidor "DinoTranslator.Assistant" (OpenTelemetry, dotnet-counters): tempo de cada
/// pedido ao provedor, tokens, custo e acertos do cache, por recurso, modelo e resultado.
/// </summary>
public sealed class AssistantMetrics : IDisposable
{
    public const string MeterName = "DinoTranslator.Assistant";

    private readonly Meter _meter;
    private readonly Histogram<double> _latency;
    private readonly Counter<long> _tokens;
    private readonly Counter<long> _cost;
    private readonly Counter<long> _cacheHits;

    public AssistantMetrics(IMeterFactory meters)
    {
        _meter = meters.Create(MeterName);
        _latency = _meter.CreateHistogram<double>("dino.assistente.latencia", "ms", "Tempo de resposta do provedor da assistente");
        _tokens = _meter.CreateCounter<long>("dino.assistente.tokens", "{token}", "Tokens usados no provedor da assistente");
        _cost = _meter.CreateCounter<long>("dino.assistente.custo", "µUS$", "Custo no provedor da assistente (milionésimos de dólar)");
        _cacheHits = _meter.CreateCounter<long>("dino.assistente.cache", "{pedido}", "Pedidos respondidos pelo cache, sem custo");
    }

    public void Request(string feature, string model, AssistantUsageOutcome outcome, long elapsedMs, AssistantAnswer? answer, long costMicros)
    {
        var tags = new TagList { { "recurso", feature }, { "modelo", model }, { "resultado", outcome.ToString().ToLowerInvariant() } };
        _latency.Record(elapsedMs, tags);
        if (answer is not null)
        {
            _tokens.Add(answer.InputTokens + answer.CacheReadTokens + answer.CacheWriteTokens, new TagList { { "recurso", feature }, { "modelo", model }, { "tipo", "entrada" } });
            _tokens.Add(answer.OutputTokens, new TagList { { "recurso", feature }, { "modelo", model }, { "tipo", "saida" } });
            _cost.Add(costMicros, new TagList { { "recurso", feature }, { "modelo", model } });
        }
    }

    public void CacheHit(string feature) => _cacheHits.Add(1, new KeyValuePair<string, object?>("recurso", feature));

    public void Dispose() => _meter.Dispose();
}
