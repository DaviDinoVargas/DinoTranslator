using DinoTranslator.Desktop.Components.Pages;
using DinoTranslator.Shared.Assistant;
using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Tests;

/// <summary>A tela da assistente (Pro) e o ajuste "Assistente nesta conversa".</summary>
public sealed class AssistantSettingsTests
{
    [Theory]
    [InlineData(0, 5000, 0)]
    [InlineData(1, 5000, 5)]
    [InlineData(2500, 5000, 50)]
    [InlineData(5001, 5000, 100)]
    [InlineData(3, 0, 100)]
    public void Barra_dos_creditos_anda_de_5_em_5(int used, int total, int step) =>
        Assert.Equal(step, AssistantSettingsPage.Step(used, total));

    [Fact]
    public void Assistente_desligada_na_conversa_fica_guardada_e_ligada_volta_ao_padrao()
    {
        var channel = Guid.NewGuid();
        var off = UserPreferences.Default.With(new ConversationPreference(channel, NoAssistant: true));

        Assert.True(off.For(channel).NoAssistant);
        Assert.False(off.SameAs(UserPreferences.Default));
        Assert.Null(off.With(off.For(channel) with { NoAssistant = false }).Conversations);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.PaymentRequired, true)]
    [InlineData(System.Net.HttpStatusCode.TooManyRequests, true)]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(System.Net.HttpStatusCode.Forbidden, true)]
    [InlineData(System.Net.HttpStatusCode.RequestTimeout, true)]
    [InlineData(System.Net.HttpStatusCode.UnprocessableEntity, false)]
    [InlineData(System.Net.HttpStatusCode.NotFound, false)]
    [InlineData(System.Net.HttpStatusCode.BadRequest, false)]
    public void Credito_acabado_ou_assistente_fora_pausam_a_assistente(System.Net.HttpStatusCode status, bool pauses) =>
        Assert.Equal(pauses, DinoTranslator.Desktop.Services.Plus.AssistantClient.Pauses(status));

    [Fact]
    public void Correcao_igual_ao_rascunho_nao_conta_como_mudanca()
    {
        Assert.False(new AssistantCorrection("Oi, tudo bem?", []).Changed(" Oi, tudo bem? "));
        Assert.True(new AssistantCorrection("Oi, tudo bem?", []).Changed("oi tudo bem"));
    }

    [Fact]
    public void Status_conta_os_creditos_que_sobram()
    {
        var status = new AssistantStatus(true, true, DateTimeOffset.UtcNow, 100, 130, DateTimeOffset.UtcNow, []);

        Assert.True(status.Consented);
        Assert.Equal(0, status.CreditsLeft);
        Assert.Equal(5, AssistantFeatures.All.Count);
        Assert.All(AssistantFeatures.All, f => Assert.NotEqual(f, AssistantFeatures.Name(f)));
    }

    [Fact]
    public void Perfil_do_formulario_separa_as_palavras_e_respeita_os_limites()
    {
        var profile = AssistantSettingsPage.Read("informal", "Recife", "direto", "oxe, arretado; visse", shared: true);

        Assert.Equal(["oxe", "arretado", "visse"], profile.Vocabulary);
        Assert.Null(ProfileLimits.Validate(profile));
        Assert.Null(AssistantSettingsPage.Read("", null, null, null, false).Formality);
        Assert.True(AssistantSettingsPage.Read("", " ", null, " , ", false).Normalized().IsEmpty);
        Assert.NotNull(ProfileLimits.Validate(profile with { Formality = "rude" }));
        Assert.NotNull(ProfileLimits.Validate(profile with { Region = new string('a', ProfileLimits.MaxRegionLength + 1) }));
        Assert.NotNull(ProfileLimits.Validate(profile with { Vocabulary = [.. Enumerable.Range(0, ProfileLimits.MaxVocabulary + 1).Select(n => $"p{n}")] }));
    }
}
