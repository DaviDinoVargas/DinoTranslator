using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DinoTranslator.Server.Auth;
using DinoTranslator.Server.Files;
using DinoTranslator.Shared.Auth;
using DinoTranslator.Shared.Social;
using Microsoft.Extensions.DependencyInjection;

namespace DinoTranslator.Server.Tests;

/// <summary>Foto da conta: tipo, tamanho, troca, quem vê e a limpeza.</summary>
public sealed class AvatarTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 0x4A, 0x46, 0x49, 0x46, 0, 1, 2, 3, 4, 5, 6, 7];

    private readonly ServerFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<(Guid Id, HttpClient Http)> PersonAsync(string userName, AccountPlan plan = AccountPlan.Plus)
    {
        var profile = await _factory.CreateUserAsync(userName);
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

    private static Task<HttpResponseMessage> PutAsync(HttpClient http, byte[] bytes) =>
        http.PutAsync(SocialRoutes.MyAvatar, new ByteArrayContent(bytes));

    [Fact]
    public async Task Foto_aparece_para_o_grupo_e_troca_de_endereco()
    {
        var dino = await PersonAsync("dino");
        var anna = await PersonAsync("anna");
        var group = await OkAsync<GroupDetails>(dino.Http.PostAsJsonAsync(SocialRoutes.Groups, new NameRequest("Família")));
        var invite = await OkAsync<InviteInfo>(dino.Http.PostAsJsonAsync(SocialRoutes.GroupInvites(group.Group.Id), new CreateInviteRequest()));
        await OkAsync<GroupDetails>(anna.Http.PostAsync(SocialRoutes.InviteJoin(invite.Code), null));
        var channel = group.Channels.First(c => c.Kind == ChannelKind.Text).Id;
        var before = await OkAsync<MessageInfo>(dino.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(channel), new SendMessageRequest("antes")));

        var first = await OkAsync<UserSummary>(PutAsync(dino.Http, Jpeg));
        var after = await OkAsync<MessageInfo>(dino.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(channel), new SendMessageRequest("depois")));
        var details = await OkAsync<GroupDetails>(anna.Http.GetAsync(SocialRoutes.Group(group.Group.Id)));
        var photo = await anna.Http.GetAsync(SocialRoutes.Avatar(first.Avatar!.Value));
        var second = await OkAsync<UserSummary>(PutAsync(dino.Http, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2]));
        var oldPhoto = await anna.Http.GetAsync(SocialRoutes.Avatar(first.Avatar.Value));
        var newPhoto = await anna.Http.GetAsync(SocialRoutes.Avatar(second.Avatar!.Value));
        var removed = await OkAsync<UserSummary>(dino.Http.DeleteAsync(SocialRoutes.MyAvatar));
        var gone = await anna.Http.GetAsync(SocialRoutes.Avatar(second.Avatar.Value));

        Assert.Null(before.Author.Avatar);
        Assert.Equal(first.Avatar, after.Author.Avatar);
        Assert.Equal(first.Avatar, details.Members.Single(m => m.User.Id == dino.Id).User.Avatar);
        Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
        Assert.Equal(Jpeg, await photo.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/jpeg", photo.Content.Headers.ContentType!.MediaType);
        Assert.NotEqual(first.Avatar, second.Avatar);
        Assert.Equal(HttpStatusCode.NotFound, oldPhoto.StatusCode);
        Assert.Equal("image/png", newPhoto.Content.Headers.ContentType!.MediaType);
        Assert.Null(removed.Avatar);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task So_foto_pequena_e_da_versao_paga()
    {
        var dino = await PersonAsync("dino");
        var free = await PersonAsync("gratis", AccountPlan.Free);

        var gif = await PutAsync(dino.Http, "GIF89a......"u8.ToArray());
        var html = await PutAsync(dino.Http, "<svg onload=alert(1)>"u8.ToArray());
        var huge = await PutAsync(dino.Http, [.. Jpeg, .. new byte[AvatarLimits.MaxBytes]]);
        var byFree = await PutAsync(free.Http, Jpeg);
        var me = await dino.Http.GetFromJsonAsync<UserProfile>(AuthRoutes.Me);

        Assert.Equal(HttpStatusCode.BadRequest, gif.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, html.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byFree.StatusCode);
        Assert.Null(me!.Avatar);
    }

    [Fact]
    public async Task Limpeza_tira_foto_sem_conta()
    {
        var dino = await PersonAsync("dino");
        var mine = await OkAsync<UserSummary>(PutAsync(dino.Http, Jpeg));
        await using var scope = _factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<AttachmentStore>();
        var orphan = store.AvatarPath(Guid.NewGuid());
        await File.WriteAllBytesAsync(orphan, Jpeg);

        _factory.Time.Advance(TimeSpan.FromHours(2));
        await scope.ServiceProvider.GetRequiredService<AttachmentService>().CleanAsync(CancellationToken.None);

        Assert.False(File.Exists(orphan));
        Assert.True(File.Exists(store.AvatarPath(mine.Avatar!.Value)));
    }
}
