using System.IO;
using DinoTranslator.Desktop.Services;
using DinoTranslator.Shared;
using DinoTranslator.Shared.Assistant;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Resumo da ata pela assistente (Pro): o pedido sai da ata e o resumo entra no texto exportado.</summary>
public sealed class MinutesSummaryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 13, 0, 0, TimeSpan.Zero);

    private static CallMinutes Minutes(CallSummary? summary = null) => new("20261206-130000-abcdef", Start, Start.AddMinutes(10), "Dino", "Anna",
    [
        new MinutesLine(Start, "Dino", Languages.PortugueseBrazil, "Vamos fechar na sexta?", Languages.Russian, "Закроем в пятницу?", false),
        new MinutesLine(Start.AddSeconds(5), "Anna", Languages.Russian, "  ", null, null, false),
        new MinutesLine(Start.AddSeconds(9), "Anna", Languages.Russian, "Да, договорились", Languages.PortugueseBrazil, "", true),
    ], summary);

    [Fact]
    public void Pedido_leva_as_falas_com_traducao_e_pula_as_vazias()
    {
        var request = Minutes().SummaryRequest(Languages.PortugueseBrazil);

        Assert.Equal(Languages.PortugueseBrazil, request.Language);
        Assert.Equal(
        [
            new SummaryLine("Dino", "Vamos fechar na sexta?", "Закроем в пятницу?", false),
            new SummaryLine("Anna", "Да, договорились", null, true),
        ], request.Lines);
        Assert.Null(SummaryLimits.Validate(request));
    }

    [Fact]
    public void Texto_da_ata_comeca_pelo_resumo()
    {
        var summary = new CallSummary("Combinaram fechar na sexta.", ["Prazo"], [new SummaryTask("Mandar o contrato", "Dino", "sexta"), new SummaryTask("Revisar", "", "")], ["Fechar na sexta"]);

        var text = CallMinutesStore.ToText(Minutes(summary), zone: TimeZoneInfo.Utc);

        Assert.Contains("Resumo (assistente)", text);
        Assert.Contains("Assuntos: Prazo", text);
        Assert.Contains("Tarefa: Dino: Mandar o contrato (sexta)", text);
        Assert.Contains("Tarefa: Revisar", text);
        Assert.Contains("Decidido: Fechar na sexta", text);
        Assert.True(text.IndexOf("Resumo (assistente)", StringComparison.Ordinal) < text.IndexOf("[13:00:00]", StringComparison.Ordinal));
        // Trechos escolhidos para compartilhar não levam o resumo.
        Assert.DoesNotContain("Resumo (assistente)", CallMinutesStore.ToText(Minutes(summary), Minutes().Lines.Take(1), TimeZoneInfo.Utc));
    }

    [Fact]
    public void Resumo_fica_guardado_na_ata_cifrada()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dino-atas-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CallMinutesStore(folder);
            var summary = new CallSummary("Ok.", [], [], []);
            store.Save(Minutes(summary));

            Assert.Equal("Ok.", store.Load(Minutes().Id)!.Summary!.Summary);
            Assert.DoesNotContain("Ok.", File.ReadAllText(Directory.GetFiles(folder).Single()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
