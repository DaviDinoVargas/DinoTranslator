using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DinoTranslator.Server.Assistant;
using DinoTranslator.Server.Auth;
using DinoTranslator.Server.Data;
using DinoTranslator.Shared;
using DinoTranslator.Shared.Assistant;
using DinoTranslator.Shared.Auth;
using DinoTranslator.Shared.Social;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DinoTranslator.Server.Tests;

/// <summary>A assistente no chat (Pro): tradução com contexto, correção, explicação e sugestões, só em conversas da pessoa.</summary>
public sealed class ChatAssistantTests : IDisposable
{
    private readonly ServerFactory _factory = new(new Dictionary<string, string?> { ["Assistant:Provider"] = AssistantOptions.Fake });

    public void Dispose() => _factory.Dispose();

    private async Task<(Guid Id, HttpClient Http)> PersonAsync(string userName, AccountPlan plan, string language)
    {
        var profile = await _factory.CreateUserAsync(userName, language: language);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<UserAdministration>().SetPlanAsync(userName, plan, null);
        }
        var http = _factory.CreateClient();
        var tokens = await _factory.LoginAsync(http, userName);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return (profile.Id, http);
    }

    private static async Task<T> OkAsync<T>(Task<HttpResponseMessage> request)
    {
        var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    /// <summary>Dino (Pro, português, com a assistente aceita) e Anna (Plus, russo) num grupo.</summary>
    private async Task<(Guid Text, (Guid Id, HttpClient Http) Dino, (Guid Id, HttpClient Http) Anna)> GroupAsync()
    {
        var dino = await PersonAsync("dino", AccountPlan.Pro, Languages.PortugueseBrazil);
        var anna = await PersonAsync("anna", AccountPlan.Plus, Languages.Russian);
        await OkAsync<AssistantStatus>(dino.Http.PutAsJsonAsync(AssistantRoutes.Consent, new AssistantConsentRequest(true, AssistantConsentText.Version)));
        var group = await OkAsync<GroupDetails>(dino.Http.PostAsJsonAsync(SocialRoutes.Groups, new NameRequest("Família")));
        var invite = await OkAsync<InviteInfo>(dino.Http.PostAsJsonAsync(SocialRoutes.GroupInvites(group.Group.Id), new CreateInviteRequest()));
        await OkAsync<GroupDetails>(anna.Http.PostAsync(SocialRoutes.InviteJoin(invite.Code), null));
        return (group.Channels.First(c => c.Kind == ChannelKind.Text).Id, dino, anna);
    }

    private static Task<MessageInfo> SayAsync(HttpClient http, Guid channel, string text) =>
        OkAsync<MessageInfo>(http.PostAsJsonAsync(SocialRoutes.ChannelMessages(channel), new SendMessageRequest(text)));

    [Fact]
    public async Task Traduz_a_mensagem_da_conversa_com_contexto()
    {
        var (text, dino, anna) = await GroupAsync();
        await SayAsync(dino.Http, text, "Você vem amanhã?");
        var message = await SayAsync(anna.Http, text, "Да, приду");

        var translation = await OkAsync<AssistantTranslation>(dino.Http.PostAsJsonAsync(AssistantRoutes.Translate, new AssistantTranslateRequest(text, message.Id, Languages.PortugueseBrazil)));

        Assert.Equal("[Assistente pt-BR] Да, приду", translation.Text);
        await using var scope = _factory.Services.CreateAsyncScope();
        var usage = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AssistantUsage.SingleAsync();
        Assert.Equal(AssistantFeatures.Translation, usage.Feature);
    }

    [Fact]
    public async Task Traducao_so_de_conversa_da_pessoa_e_mensagem_valida()
    {
        var (text, dino, anna) = await GroupAsync();
        var message = await SayAsync(anna.Http, text, "Привет");
        var outsider = await PersonAsync("zeca", AccountPlan.Pro, Languages.PortugueseBrazil);
        await OkAsync<AssistantStatus>(outsider.Http.PutAsJsonAsync(AssistantRoutes.Consent, new AssistantConsentRequest(true, AssistantConsentText.Version)));

        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Http.PostAsJsonAsync(AssistantRoutes.Translate, new AssistantTranslateRequest(text, message.Id, Languages.PortugueseBrazil))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await dino.Http.PostAsJsonAsync(AssistantRoutes.Translate, new AssistantTranslateRequest(Guid.NewGuid(), message.Id, Languages.PortugueseBrazil))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await dino.Http.PostAsJsonAsync(AssistantRoutes.Translate, new AssistantTranslateRequest(text, message.Id, Languages.Russian))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await dino.Http.PostAsJsonAsync(AssistantRoutes.Translate, new AssistantTranslateRequest(text, message.Id, "xx"))).StatusCode);
        // Plus não usa a assistente.
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.Http.PostAsJsonAsync(AssistantRoutes.Translate, new AssistantTranslateRequest(text, message.Id, Languages.PortugueseBrazil))).StatusCode);

        await anna.Http.DeleteAsync(SocialRoutes.Message(message.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await dino.Http.PostAsJsonAsync(AssistantRoutes.Translate, new AssistantTranslateRequest(text, message.Id, Languages.PortugueseBrazil))).StatusCode);
    }

    [Fact]
    public async Task Conversa_com_assistente_desligada_recusa_e_glossario_entra_no_pedido()
    {
        var (text, dino, anna) = await GroupAsync();
        var message = await SayAsync(anna.Http, text, "Привет, Dino");
        await OkAsync<List<GlossaryEntry>>(dino.Http.PutAsJsonAsync(SocialRoutes.Glossary, new GlossaryRequest([new GlossaryEntry("Dino"), new GlossaryEntry("Привет", "Oi", Languages.PortugueseBrazil)])));
        await OkAsync<PreferencesInfo>(dino.Http.PutAsJsonAsync(SocialRoutes.Preferences, UserPreferences.Default.With(new ConversationPreference(text, NoAssistant: true))));

        var off = await dino.Http.PostAsJsonAsync(AssistantRoutes.Translate, new AssistantTranslateRequest(text, message.Id, Languages.PortugueseBrazil));
        Assert.Equal(HttpStatusCode.Forbidden, off.StatusCode);

        var captured = new List<AssistantAsk>();
        await using var scope = _factory.Services.CreateAsyncScope();
        var service = Capturing(scope.ServiceProvider, captured);
        await OkAsync<PreferencesInfo>(dino.Http.PutAsJsonAsync(SocialRoutes.Preferences, UserPreferences.Default));
        var result = await service.TranslateAsync(dino.Id, new AssistantTranslateRequest(text, message.Id, Languages.PortugueseBrazil), CancellationToken.None);

        Assert.Null(result.Error);
        var ask = Assert.Single(captured);
        Assert.Contains("<glossario>\nDino → (fica como está)\nПривет → Oi\n</glossario>", ask.Prompt);
        Assert.Contains("<mensagem>\nПривет, Dino\n</mensagem>", ask.Prompt);
        Assert.Equal(ChatAssistantService.TranslateInstructions, ask.System);
    }

    [Fact]
    public async Task Correcao_revisa_o_rascunho_no_idioma_dele()
    {
        var (text, dino, _) = await GroupAsync();

        var correction = await OkAsync<AssistantCorrection>(dino.Http.PostAsJsonAsync(AssistantRoutes.Correct, new AssistantCorrectRequest(text, "eu vou amanhã", Languages.PortugueseBrazil)));

        Assert.Equal("Eu vou amanhã.", correction.Text);
        Assert.True(correction.Changed("eu vou amanhã"));
        Assert.Single(correction.Notes);
        Assert.Equal(HttpStatusCode.BadRequest, (await dino.Http.PostAsJsonAsync(AssistantRoutes.Correct, new AssistantCorrectRequest(text, new string('a', SocialLimits.MaxMessageLength + 1), Languages.PortugueseBrazil))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await dino.Http.PostAsJsonAsync(AssistantRoutes.Correct, new AssistantCorrectRequest(Guid.NewGuid(), "oi", Languages.PortugueseBrazil))).StatusCode);
    }

    [Fact]
    public async Task Explicacao_e_sugestoes_vem_da_conversa()
    {
        var (text, dino, anna) = await GroupAsync();
        var message = await SayAsync(anna.Http, text, "Не в своей тарелке");

        var explanation = await OkAsync<AssistantExplanation>(dino.Http.PostAsJsonAsync(AssistantRoutes.Explain, new AssistantExplainRequest(text, message.Id, Languages.PortugueseBrazil)));
        var suggestions = await OkAsync<AssistantSuggestions>(dino.Http.PostAsJsonAsync(AssistantRoutes.Suggest, new AssistantSuggestRequest(text, Languages.PortugueseBrazil)));

        Assert.Contains("Не в своей тарелке", explanation.Text);
        Assert.Equal(3, suggestions.Replies.Count);
        // A última mensagem é minha: não há o que responder.
        await SayAsync(dino.Http, text, "Entendi");
        Assert.Equal(HttpStatusCode.BadRequest, (await dino.Http.PostAsJsonAsync(AssistantRoutes.Suggest, new AssistantSuggestRequest(text, Languages.PortugueseBrazil))).StatusCode);
    }

    [Fact]
    public async Task Perfil_so_com_o_aceite_e_some_quando_desliga()
    {
        var (_, dino, anna) = await GroupAsync();
        var profile = new LinguisticProfile("informal", " Rio de Janeiro ", "direto, com humor", ["mermão", " valeu ", "valeu"]);

        var saved = await OkAsync<LinguisticProfile>(dino.Http.PutAsJsonAsync(AssistantRoutes.Profile, profile));

        Assert.Equal("Rio de Janeiro", saved.Region);
        Assert.Equal(["mermão", "valeu"], saved.Vocabulary);
        Assert.Equal(saved.Region, (await OkAsync<LinguisticProfile>(dino.Http.GetAsync(AssistantRoutes.Profile))).Region);
        Assert.Equal(HttpStatusCode.BadRequest, (await dino.Http.PutAsJsonAsync(AssistantRoutes.Profile, profile with { Formality = "rude" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await dino.Http.PutAsJsonAsync(AssistantRoutes.Profile, profile with { Style = new string('a', ProfileLimits.MaxStyleLength + 1) })).StatusCode);
        // Plus: vê e apaga (nada guardado), mas não guarda.
        Assert.True((await OkAsync<LinguisticProfile>(anna.Http.GetAsync(AssistantRoutes.Profile))).IsEmpty);
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.Http.PutAsJsonAsync(AssistantRoutes.Profile, profile)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.Http.DeleteAsync(AssistantRoutes.Profile)).StatusCode);

        // Desligar a assistente apaga o perfil; sem o aceite, não dá para guardar de novo.
        await OkAsync<AssistantStatus>(dino.Http.PutAsJsonAsync(AssistantRoutes.Consent, new AssistantConsentRequest(false, 0)));
        Assert.True((await OkAsync<LinguisticProfile>(dino.Http.GetAsync(AssistantRoutes.Profile))).IsEmpty);
        Assert.Equal(HttpStatusCode.Forbidden, (await dino.Http.PutAsJsonAsync(AssistantRoutes.Profile, profile)).StatusCode);

        // Com o aceite de novo, guardar vazio é o mesmo que apagar.
        await OkAsync<AssistantStatus>(dino.Http.PutAsJsonAsync(AssistantRoutes.Consent, new AssistantConsentRequest(true, AssistantConsentText.Version)));
        await OkAsync<LinguisticProfile>(dino.Http.PutAsJsonAsync(AssistantRoutes.Profile, profile));
        Assert.True((await OkAsync<LinguisticProfile>(dino.Http.PutAsJsonAsync(AssistantRoutes.Profile, LinguisticProfile.Empty))).IsEmpty);
        await using var scope = _factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().AssistantProfiles.AnyAsync());
    }

    [Fact]
    public async Task Traducao_bilateral_usa_o_perfil_de_quem_le_e_o_compartilhado_de_quem_escreve()
    {
        var (text, dino, anna) = await GroupAsync();
        var annaPro = await UpgradeAsync("anna", anna);
        await OkAsync<LinguisticProfile>(dino.Http.PutAsJsonAsync(AssistantRoutes.Profile, new LinguisticProfile("formal", "Lisboa", null, ["pequeno-almoço"])));
        // A Anna guarda o perfil sem compartilhar: ele não entra na tradução que o Dino pede.
        await OkAsync<LinguisticProfile>(annaPro.PutAsJsonAsync(AssistantRoutes.Profile, new LinguisticProfile("informal", "Odessa", "gírias de Odessa", ["бычки"])));
        var first = await SayAsync(anna.Http, text, "Привет!");
        var captured = new List<AssistantAsk>();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var service = Capturing(scope.ServiceProvider, captured);
            Assert.Null((await service.TranslateAsync(dino.Id, new AssistantTranslateRequest(text, first.Id, Languages.PortugueseBrazil), CancellationToken.None)).Error);

            // Agora ela compartilha: a região, o estilo e as palavras dela entram (a formalidade, não).
            await OkAsync<LinguisticProfile>(annaPro.PutAsJsonAsync(AssistantRoutes.Profile, new LinguisticProfile("informal", "Odessa", "gírias de Odessa", ["бычки"], Shared: true)));
            Assert.Null((await service.TranslateAsync(dino.Id, new AssistantTranslateRequest(text, first.Id, Languages.PortugueseBrazil), CancellationToken.None)).Error);
            Assert.Null((await service.CorrectAsync(dino.Id, new AssistantCorrectRequest(text, "bom dia", Languages.PortugueseBrazil), CancellationToken.None)).Error);
        }

        Assert.Equal(3, captured.Count);
        Assert.Contains("<perfil_leitor>\nformalidade: formal\nregião: Lisboa\nvocabulário: pequeno-almoço\n</perfil_leitor>", captured[0].Prompt);
        Assert.DoesNotContain("perfil_autor", captured[0].Prompt);
        Assert.Contains("<perfil_autor>\nregião: Odessa\nestilo: gírias de Odessa\nvocabulário: бычки\n</perfil_autor>", captured[1].Prompt);
        Assert.Contains("<perfil>\nformalidade: formal\nregião: Lisboa", captured[2].Prompt);
        Assert.DoesNotContain("Odessa", captured[2].Prompt);
    }

    /// <summary>Passa a conta para o Pro com a assistente aceita; devolve um cliente com o token novo.</summary>
    private async Task<HttpClient> UpgradeAsync(string userName, (Guid Id, HttpClient Http) person)
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<UserAdministration>().SetPlanAsync(userName, AccountPlan.Pro, null);
        }
        var http = _factory.CreateClient();
        var tokens = await _factory.LoginAsync(http, userName);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        await OkAsync<AssistantStatus>(http.PutAsJsonAsync(AssistantRoutes.Consent, new AssistantConsentRequest(true, AssistantConsentText.Version)));
        return http;
    }

    /// <summary>O serviço do chat com um provedor que guarda os pedidos (para conferir o que vai).</summary>
    private static ChatAssistantService Capturing(IServiceProvider services, List<AssistantAsk> captured)
    {
        var gateway = ActivatorUtilities.CreateInstance<AssistantGateway>(services, new CapturingProvider(captured));
        return new ChatAssistantService(
            services.GetRequiredService<AppDbContext>(),
            services.GetRequiredService<DinoTranslator.Server.Social.SocialAccess>(),
            gateway,
            new ProfileService(services.GetRequiredService<AppDbContext>(), gateway, TimeProvider.System));
    }

    private sealed class CapturingProvider(List<AssistantAsk> asks) : IAssistantProvider
    {
        private readonly FakeAssistantProvider _fake = new();

        public Task<AssistantAnswer> AskAsync(AssistantAsk ask, CancellationToken cancellationToken)
        {
            asks.Add(ask);
            return _fake.AskAsync(ask, cancellationToken);
        }
    }
}
