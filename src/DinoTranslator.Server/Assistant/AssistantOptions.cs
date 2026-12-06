using System.Globalization;
using DinoTranslator.Shared.Assistant;

namespace DinoTranslator.Server.Assistant;

/// <summary>
/// Seção "Assistant" da configuração. Sem <see cref="Provider"/>, a assistente fica desligada e o app usa só a
/// tradução local. O endereço, a chave, os cabeçalhos e os modelos do provedor externo vêm da
/// configuração do servidor (variáveis de ambiente ou segredos), nunca do repositório.
/// </summary>
public sealed class AssistantOptions
{
    /// <summary>Provedor externo por HTTP (<see cref="Endpoint"/>).</summary>
    public const string Remote = "externo";

    /// <summary>Respostas prontas, sem rede: só para os testes e o teste de ponta a ponta.</summary>
    public const string Fake = "falso";

    /// <summary>Nome do modelo quando a configuração não diz nenhum (só o provedor falso chega aqui).</summary>
    public const string FallbackModel = "padrao";

    /// <summary>"externo", "falso" ou vazio (desligada).</summary>
    public string? Provider { get; set; }

    /// <summary>Endereço do provedor externo (o pedido vai por POST, em JSON).</summary>
    public string? Endpoint { get; set; }

    public string? ApiKey { get; set; }

    /// <summary>Cabeçalho onde vai a chave.</summary>
    public string KeyHeader { get; set; } = "x-api-key";

    /// <summary>Cabeçalhos fixos que o provedor pede, "nome=valor;nome=valor".</summary>
    public string? Headers { get; set; }

    /// <summary>Nome do provedor, mostrado no aceite (quem recebe o texto).</summary>
    public string? ProviderName { get; set; }

    /// <summary>Modelo padrão dos recursos (obrigatório com o provedor externo).</summary>
    public string? Model { get; set; }

    /// <summary>Modelo de cada recurso; o que faltar usa <see cref="Model"/>.</summary>
    public Dictionary<string, string> Models { get; set; } = [];

    /// <summary>Esforço de cada recurso (low, medium, high); o que faltar usa o padrão do recurso.</summary>
    public Dictionary<string, string> Effort { get; set; } = [];

    /// <summary>Limite de usos por mês de cada recurso; o que faltar usa o padrão do recurso.</summary>
    public Dictionary<string, int> MonthlyLimits { get; set; } = [];

    /// <summary>Créditos do Pro por mês. 1 crédito = <see cref="MicrosPerCredit"/> milionésimos de dólar de custo no provedor.</summary>
    public int MonthlyCredits { get; set; } = 5000;

    /// <summary>Padrão: 1 crédito = US$ 0,001.</summary>
    public long MicrosPerCredit { get; set; } = 1000;

    /// <summary>Quanto esperar o provedor antes de desistir (e o app traduzir no computador).</summary>
    public int TimeoutSeconds { get; set; } = 25;

    /// <summary>Por quanto tempo uma resposta igual sai do cache, sem custo (no máximo 24 h, como diz o aceite).</summary>
    public int CacheHours { get; set; } = 24;

    /// <summary>
    /// Preço por milhão de tokens de cada modelo: "entrada;saída;leitura do cache;escrita no cache"
    /// em dólares. Modelo sem preço conta como o mais caro da tabela.
    /// </summary>
    public Dictionary<string, string> Prices { get; set; } = [];

    public bool Enabled => Provider == Fake || (Provider == Remote && !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(Model) && !string.IsNullOrWhiteSpace(ProviderName));

    public string ModelFor(string feature) =>
        Models.TryGetValue(feature, out var model) && !string.IsNullOrWhiteSpace(model) ? model : string.IsNullOrWhiteSpace(Model) ? FallbackModel : Model;

    public string EffortFor(string feature) =>
        Effort.TryGetValue(feature, out var effort) && effort is "low" or "medium" or "high" ? effort
        : feature == AssistantFeatures.Summary ? "medium" : "low";

    public int LimitFor(string feature) =>
        MonthlyLimits.TryGetValue(feature, out var limit) && limit >= 0 ? limit : feature switch
        {
            AssistantFeatures.Summary => 60,
            AssistantFeatures.Translation => 3000,
            _ => 600,
        };

    /// <summary>Preço de modelo que não está em <see cref="Prices"/>, no mesmo formato.</summary>
    public string DefaultPrice { get; set; } = "4;20;0.20;5";

    public ModelPrice PriceFor(string model)
    {
        if (Prices.TryGetValue(model, out var configured) && ModelPrice.TryParse(configured, out var price))
        {
            return price;
        }
        // Sem preço próprio: conta como o mais caro que se conhece, para nunca cobrar menos do que custa.
        var fallback = ModelPrice.TryParse(DefaultPrice, out var parsedDefault) ? parsedDefault : new ModelPrice(4m, 20m, 0.20m, 5m);
        var all = Prices.Values.Select(p => ModelPrice.TryParse(p, out var parsed) ? parsed : null).OfType<ModelPrice>().Append(fallback);
        return all.MaxBy(p => p.Output)!;
    }

    /// <summary>Os cabeçalhos fixos de <see cref="Headers"/>.</summary>
    public IEnumerable<(string Name, string Value)> FixedHeaders() =>
        (Headers ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(pair => pair.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(parts => parts.Length == 2 && parts[0].Length > 0)
            .Select(parts => (parts[0], parts[1]));
}

/// <summary>Dólares por milhão de tokens.</summary>
public sealed record ModelPrice(decimal Input, decimal Output, decimal CacheRead, decimal CacheWrite)
{
    /// <summary>Custo em milionésimos de dólar (arredondado para cima).</summary>
    public long CostMicros(long input, long output, long cacheRead, long cacheWrite) =>
        (long)Math.Ceiling(input * Input + output * Output + cacheRead * CacheRead + cacheWrite * CacheWrite);

    public static bool TryParse(string? value, out ModelPrice price)
    {
        price = null!;
        var parts = (value ?? string.Empty).Split(';', StringSplitOptions.TrimEntries);
        var numbers = new decimal[4];
        if (parts.Length != 4)
        {
            return false;
        }
        for (var i = 0; i < 4; i++)
        {
            if (!decimal.TryParse(parts[i], NumberStyles.Number, CultureInfo.InvariantCulture, out numbers[i]) || numbers[i] < 0)
            {
                return false;
            }
        }
        price = new ModelPrice(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }
}
