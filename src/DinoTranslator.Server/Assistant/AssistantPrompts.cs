using System.Text;
using System.Text.Json;
using DinoTranslator.Shared;

namespace DinoTranslator.Server.Assistant;

/// <summary>Pedaços comuns dos pedidos à assistente.</summary>
public static class AssistantPrompts
{
    /// <summary>O nome do idioma como o modelo entende melhor (com a variante).</summary>
    public static string LanguageName(string code) => code switch
    {
        Languages.PortugueseBrazil => "português do Brasil",
        Languages.English => "inglês",
        Languages.Ukrainian => "ucraniano",
        Languages.Russian => "russo",
        Languages.Spanish => "espanhol",
        _ => code,
    };

    /// <summary>Texto de fora numa linha só (sem quebras nem caracteres de controle), para não bagunçar o formato do pedido.</summary>
    public static string OneLine(string? text)
    {
        var builder = new StringBuilder((text ?? string.Empty).Length);
        foreach (var c in text ?? string.Empty)
        {
            builder.Append(char.IsControl(c) ? ' ' : c);
        }
        return builder.ToString().Trim();
    }

    /// <summary>Texto que volta da assistente: uma linha, sem controle, cortado no tamanho que o app mostra.</summary>
    public static string Clean(string? value, int max)
    {
        var line = OneLine(value);
        return line.Length <= max ? line : line[..max].TrimEnd() + "…";
    }
}

/// <summary>Esquemas JSON da saída estruturada (todo objeto fecha os campos e exige todos).</summary>
public static class AssistantSchema
{
    public static readonly JsonElement String = JsonSerializer.SerializeToElement(new { type = "string" });

    public static JsonElement ArrayOf(JsonElement items) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["type"] = "array", ["items"] = items });

    public static JsonElement ObjectElement(Dictionary<string, JsonElement> properties) =>
        JsonSerializer.SerializeToElement(Object(properties));

    public static IReadOnlyDictionary<string, JsonElement> Object(Dictionary<string, JsonElement> properties) =>
        new Dictionary<string, JsonElement>
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["properties"] = JsonSerializer.SerializeToElement(properties),
            ["required"] = JsonSerializer.SerializeToElement(properties.Keys.ToArray()),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
        };
}
