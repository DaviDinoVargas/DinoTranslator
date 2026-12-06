using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DinoTranslator.Server.Assistant;

/// <summary>
/// Provedor externo por HTTP: o endereço, a chave e os cabeçalhos fixos vêm da configuração do
/// servidor. As instruções do recurso vão marcadas para o cache do provedor (o que repete sai mais
/// barato) e a profundidade é o esforço do recurso; a resposta vem em JSON com o esquema pedido.
/// </summary>
public sealed class HttpAssistantProvider(AssistantOptions options) : IAssistantProvider
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public async Task<AssistantAnswer> AskAsync(AssistantAsk ask, CancellationToken cancellationToken)
    {
        var output = new JsonObject { ["effort"] = ask.Effort };
        if (ask.Schema is not null)
        {
            output["format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["schema"] = JsonSerializer.SerializeToNode(ask.Schema),
            };
        }
        var body = new JsonObject
        {
            ["model"] = ask.Model,
            ["max_tokens"] = ask.MaxTokens,
            ["system"] = new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = ask.System,
                ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            }),
            ["output_config"] = output,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = ask.Prompt }),
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, options.Endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            request.Headers.TryAddWithoutValidation(options.KeyHeader, options.ApiKey);
        }
        foreach (var (name, value) in options.FixedHeaders())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await Http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // Sem o corpo no erro: ele pode repetir parte do pedido.
            throw new HttpRequestException($"O provedor respondeu {(int)response.StatusCode}.", null, response.StatusCode);
        }
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;

        var text = new StringBuilder();
        if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.TryGetProperty("type", out var type) && type.GetString() == "text" && block.TryGetProperty("text", out var part))
                {
                    text.Append(part.GetString());
                }
            }
        }
        root.TryGetProperty("usage", out var usage);
        return new AssistantAnswer(
            text.ToString(),
            ask.Model,
            Tokens(usage, "input_tokens"),
            Tokens(usage, "output_tokens"),
            Tokens(usage, "cache_read_input_tokens"),
            Tokens(usage, "cache_creation_input_tokens"),
            Refused: root.TryGetProperty("stop_reason", out var stop) && stop.ValueKind == JsonValueKind.String && stop.GetString() == "refusal");
    }

    private static long Tokens(JsonElement usage, string name) =>
        usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty(name, out var value) && value.TryGetInt64(out var tokens) ? tokens : 0;
}
