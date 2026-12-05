using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DinoTranslator.Server.Auth;
using DinoTranslator.Shared.Auth;
using DinoTranslator.Shared.Social;
using Microsoft.Extensions.DependencyInjection;

namespace DinoTranslator.Server.Tests;

/// <summary>Sincronização entre aparelhos: preferências da conta e conversas lidas.</summary>
public sealed class SyncTests : IDisposable
{
    private readonly ServerFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<HttpClient> DeviceAsync(string userName, bool create = true, AccountPlan plan = AccountPlan.Plus)
    {
        if (create)
        {
            await _factory.CreateUserAsync(userName);
            await using var scope = _factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<UserAdministration>().SetPlanAsync(userName, plan, null);
        }
        var http = _factory.CreateClient();
        var tokens = await _factory.LoginAsync(http, userName);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return http;
    }

    private static async Task<T> OkAsync<T>(Task<HttpResponseMessage> request)
    {
        var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    [Fact]
    public async Task Preferencias_seguem_a_conta_em_outro_aparelho_e_so_dela()
    {
        var notebook = await DeviceAsync("dino");
        var desktop = await DeviceAsync("dino", create: false);
        var anna = await DeviceAsync("anna");
        var channel = Guid.NewGuid();

        var empty = await OkAsync<PreferencesInfo>(notebook.GetAsync(SocialRoutes.Preferences));
        var saved = await OkAsync<PreferencesInfo>(notebook.PutAsJsonAsync(SocialRoutes.Preferences,
            new UserPreferences("ametista", null, [new ConversationPreference(channel, "en-US", true, NotifyLevel.Mentions)], "desfocar", BetterLight: true)));
        var other = await OkAsync<PreferencesInfo>(desktop.GetAsync(SocialRoutes.Preferences));
        var annas = await OkAsync<PreferencesInfo>(anna.GetAsync(SocialRoutes.Preferences));

        Assert.Null(empty.Preferences);
        Assert.NotNull(saved.UpdatedAt);
        Assert.True(other.Preferences!.SameAs(saved.Preferences));
        Assert.Equal("ametista", other.Preferences.Theme);
        Assert.Equal("desfocar", other.Preferences.VideoEffect);
        Assert.True(other.Preferences.BetterLight);
        Assert.Equal(new ConversationPreference(channel, "en-US", true, NotifyLevel.Mentions), other.Preferences.For(channel));
        Assert.Null(annas.Preferences);
    }

    [Fact]
    public async Task Preferencias_invalidas_ou_grandes_demais_sao_recusadas()
    {
        var dino = await DeviceAsync("dino");
        var free = await DeviceAsync("gratis", plan: AccountPlan.Free);

        var theme = await dino.PutAsJsonAsync(SocialRoutes.Preferences, new UserPreferences("neon"));
        var color = await dino.PutAsJsonAsync(SocialRoutes.Preferences, new UserPreferences(PreferenceLimits.CustomTheme, "red;}"));
        var effect = await dino.PutAsJsonAsync(SocialRoutes.Preferences, new UserPreferences(VideoEffect: "../fundo.png"));
        var huge = await dino.PutAsync(SocialRoutes.Preferences, new StringContent($"{{\"theme\":\"dino\",\"accent\":\"{new string('a', 200_000)}\"}}", System.Text.Encoding.UTF8, "application/json"));
        var many = await dino.PutAsJsonAsync(SocialRoutes.Preferences, new UserPreferences(Conversations:
            [.. Enumerable.Range(0, PreferenceLimits.MaxConversations + 1).Select(_ => new ConversationPreference(Guid.NewGuid(), HideOriginal: true))]));
        var byFree = await free.PutAsJsonAsync(SocialRoutes.Preferences, new UserPreferences("aurora"));

        Assert.Equal(HttpStatusCode.BadRequest, theme.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, color.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, effect.StatusCode);
        Assert.True(huge.StatusCode is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.BadRequest, huge.StatusCode.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byFree.StatusCode);
        Assert.Null((await OkAsync<PreferencesInfo>(dino.GetAsync(SocialRoutes.Preferences))).Preferences);
    }

    [Fact]
    public async Task Conversa_lida_vale_nos_outros_aparelhos_e_so_avanca()
    {
        var dino = await DeviceAsync("dino");
        var dinoDesktop = await DeviceAsync("dino", create: false);
        var anna = await DeviceAsync("anna");
        var outsider = await DeviceAsync("estranho");
        var group = await OkAsync<GroupDetails>(dino.PostAsJsonAsync(SocialRoutes.Groups, new NameRequest("Time")));
        var text = group.Channels.First(c => c.Kind == ChannelKind.Text);
        var first = await OkAsync<MessageInfo>(dino.PostAsJsonAsync(SocialRoutes.ChannelMessages(text.Id), new SendMessageRequest("um")));
        var second = await OkAsync<MessageInfo>(dino.PostAsJsonAsync(SocialRoutes.ChannelMessages(text.Id), new SendMessageRequest("dois")));

        var marked = await OkAsync<ChannelRead>(dino.PutAsJsonAsync(SocialRoutes.ChannelRead(text.Id), new ReadRequest(second.Id)));
        var back = await OkAsync<ChannelRead>(dinoDesktop.PutAsJsonAsync(SocialRoutes.ChannelRead(text.Id), new ReadRequest(first.Id)));
        var future = await OkAsync<ChannelRead>(dino.PutAsJsonAsync(SocialRoutes.ChannelRead(text.Id), new ReadRequest(second.Id + 1000)));
        var reads = await OkAsync<List<ChannelRead>>(dinoDesktop.GetAsync(SocialRoutes.Reads));
        var byOutsider = await outsider.PutAsJsonAsync(SocialRoutes.ChannelRead(text.Id), new ReadRequest(second.Id));
        var invalid = await dino.PutAsJsonAsync(SocialRoutes.ChannelRead(text.Id), new ReadRequest(0));

        Assert.Equal(second.Id, marked.LastReadId);
        Assert.Equal(second.Id, back.LastReadId);
        Assert.Equal(second.Id, future.LastReadId);
        // O canal de voz (com o chat da chamada) também tem marca de lida.
        var voice = group.Channels.First(c => c.Kind == ChannelKind.Voice);
        Assert.Equal(
            [new ChannelRead(text.Id, second.Id, group.Group.Id, second.Id), new ChannelRead(voice.Id, 0, group.Group.Id, 0)],
            reads.OrderBy(r => r.ChannelId == text.Id ? 0 : 1));
        Assert.Empty(await OkAsync<List<ChannelRead>>(anna.GetAsync(SocialRoutes.Reads)));
        Assert.Empty(await OkAsync<List<ChannelRead>>(outsider.GetAsync(SocialRoutes.Reads)));
        Assert.Equal(HttpStatusCode.NotFound, byOutsider.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }
}
