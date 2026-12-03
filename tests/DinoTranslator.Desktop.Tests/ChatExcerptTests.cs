using DinoTranslator.Desktop.Services.Plus;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Trechos do chat: copiar com original e tradução; encaminhar no idioma de quem leu.</summary>
public sealed class ChatExcerptTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 3, 14, 5, 0, TimeSpan.Zero);

    private static readonly ExcerptLine[] Lines =
    [
        new("Ana", At, "Hello, how are you?", "en", "Olá, como vai?", "pt-BR"),
        new("Davi", At.AddMinutes(1), "Tudo bem, e você?", "pt-BR", null, "pt-BR"),
    ];

    [Fact]
    public void Copia_traz_o_original_e_a_traducao_de_cada_fala()
    {
        var text = ChatExcerpt.ForCopy("conversa com Ana", Lines);

        Assert.Equal(
            "Trecho de conversa com Ana · DinoTranslator\n" +
            "\nAna (03/12/2026 14:05)\n[en] Hello, how are you?\n[pt-BR] Olá, como vai?\n" +
            "\nDavi (03/12/2026 14:06)\nTudo bem, e você?",
            text);
    }

    [Fact]
    public void Encaminhado_sai_como_a_pessoa_leu()
    {
        var text = ChatExcerpt.ForForward("Equipe · #geral", Lines, 4000);

        Assert.Equal("Encaminhado de Equipe · #geral:\nAna: Olá, como vai?\nDavi: Tudo bem, e você?", text);
    }

    [Fact]
    public void Encaminhado_nao_chama_quem_foi_mencionado()
    {
        ExcerptLine[] lines = [new("Ana", At, "fala com @davi.v e@mail.com", "pt-BR", null, "pt-BR")];

        var text = ChatExcerpt.ForForward("conversa com Ana", lines, 4000)!;

        Assert.Contains("@⁠davi.v", text);
        Assert.Contains("e@mail.com", text);
        Assert.DoesNotMatch(@"(?<![\w.@])@[a-zA-Z0-9._-]{3,32}", text);
    }

    [Fact]
    public void Encaminhado_longo_demais_volta_nulo()
    {
        ExcerptLine[] lines = [new("Ana", At, new string('a', 3990), "pt-BR", null, "pt-BR")];

        Assert.Null(ChatExcerpt.ForForward("conversa com Ana", lines, 4000));
    }
}
