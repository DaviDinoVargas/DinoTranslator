using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DinoTranslator.Server.Auth;
using DinoTranslator.Server.Data;
using DinoTranslator.Server.Files;
using DinoTranslator.Shared.Auth;
using DinoTranslator.Shared.Social;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DinoTranslator.Server.Tests;

/// <summary>Fotos, áudios e arquivos no chat: tipo pelo conteúdo, cota, quem baixa e a limpeza.</summary>
public sealed class AttachmentTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 1, 2, 3];

    private readonly ServerFactory _factory = new(new Dictionary<string, string?>
    {
        ["Storage:PlusMaxFileBytes"] = "1000",
        ["Storage:PlusQuotaBytes"] = "2500",
        ["Storage:ProMaxFileBytes"] = "5000",
        ["Storage:ProQuotaBytes"] = "100000",
    });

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

    private static Task<HttpResponseMessage> UploadAsync(HttpClient http, Guid channel, string name, byte[] bytes)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, SocialRoutes.ChannelAttachments(channel)) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        request.Headers.Add(AttachmentLimits.FileNameHeader, Uri.EscapeDataString(name));
        return http.SendAsync(request);
    }

    private async Task<(Guid Text, Guid Other, (Guid Id, HttpClient Http) Owner, (Guid Id, HttpClient Http) Member)> GroupAsync(AccountPlan ownerPlan = AccountPlan.Plus)
    {
        var owner = await PersonAsync("dino", ownerPlan);
        var member = await PersonAsync("anna");
        var group = await OkAsync<GroupDetails>(owner.Http.PostAsJsonAsync(SocialRoutes.Groups, new NameRequest("Família")));
        var other = await OkAsync<ChannelInfo>(owner.Http.PostAsJsonAsync(SocialRoutes.GroupChannels(group.Group.Id), new CreateChannelRequest("fotos", ChannelKind.Text)));
        var invite = await OkAsync<InviteInfo>(owner.Http.PostAsJsonAsync(SocialRoutes.GroupInvites(group.Group.Id), new CreateInviteRequest()));
        await OkAsync<GroupDetails>(member.Http.PostAsync(SocialRoutes.InviteJoin(invite.Code), null));
        return (group.Channels.First(c => c.Kind == ChannelKind.Text).Id, other.Id, owner, member);
    }

    [Fact]
    public async Task Foto_sem_texto_chega_para_quem_le_o_canal_e_so_para_ele()
    {
        var (text, _, owner, member) = await GroupAsync();
        var outsider = await PersonAsync("zeca");

        var photo = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, text, "praia.png", Png));
        var beforeSending = await member.Http.GetAsync(SocialRoutes.Attachment(photo.Id));
        var message = await OkAsync<MessageInfo>(owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("", Attachments: [photo.Id])));
        var page = await OkAsync<MessagePage>(member.Http.GetAsync(SocialRoutes.ChannelMessages(text)));
        var download = await member.Http.GetAsync(SocialRoutes.Attachment(photo.Id));
        var byOutsider = await outsider.Http.GetAsync(SocialRoutes.Attachment(photo.Id));

        Assert.Equal(AttachmentKind.Image, photo.Kind);
        Assert.Equal("image/png", photo.ContentType);
        Assert.Equal(Png.Length, photo.Size);
        Assert.Equal(HttpStatusCode.NotFound, beforeSending.StatusCode);
        Assert.Equal(string.Empty, message.Content);
        Assert.Equal(photo, Assert.Single(Assert.Single(page.Messages).Attachments!));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Png, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains("sandbox", download.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.NotFound, byOutsider.StatusCode);
    }

    [Fact]
    public async Task Tipo_vem_do_conteudo_e_o_nome_e_limpo()
    {
        var (text, _, owner, _) = await GroupAsync();

        var fake = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, text, "foto.png", "<html><script>alert(1)</script></html>"u8.ToArray()));
        var spoofed = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, text, "..\\..\\pasta/fatura\u202Efdp.exe", [1, 2, 3]));
        var voice = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, text, "voz.webm", [0x1A, 0x45, 0xDF, 0xA3, 1, 2, 3]));
        var download = await owner.Http.GetAsync(SocialRoutes.Attachment(fake.Id));

        Assert.Equal(AttachmentKind.File, fake.Kind);
        Assert.Equal("application/octet-stream", fake.ContentType);
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("faturafdp.exe", spoofed.FileName);
        Assert.Equal(AttachmentKind.Audio, voice.Kind);
        Assert.Equal("audio/webm", voice.ContentType);
    }

    [Fact]
    public async Task Tamanho_e_cota_dependem_do_plano()
    {
        var (text, _, owner, member) = await GroupAsync(AccountPlan.Pro);

        var big = await UploadAsync(member.Http, text, "grande.bin", new byte[1001]);
        var first = await OkAsync<AttachmentInfo>(UploadAsync(member.Http, text, "a.bin", new byte[1000]));
        await OkAsync<AttachmentInfo>(UploadAsync(member.Http, text, "b.bin", new byte[1000]));
        var full = await UploadAsync(member.Http, text, "c.bin", new byte[1000]);
        var storage = await OkAsync<StorageInfo>(member.Http.GetAsync(SocialRoutes.Storage));
        var discarded = await member.Http.DeleteAsync(SocialRoutes.Attachment(first.Id));
        var afterDiscard = await OkAsync<StorageInfo>(member.Http.GetAsync(SocialRoutes.Storage));
        var byPro = await UploadAsync(owner.Http, text, "pro.bin", new byte[4000]);
        var empty = await UploadAsync(owner.Http, text, "vazio.bin", []);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, full.StatusCode);
        Assert.Equal(new StorageInfo(2000, 2500, 1000), storage);
        Assert.Equal(HttpStatusCode.OK, discarded.StatusCode);
        Assert.Equal(1000, afterDiscard.Used);
        Assert.Equal(HttpStatusCode.OK, byPro.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Empty(Directory.EnumerateFiles(_factory.StoragePath, "*.parcial"));
    }

    [Fact]
    public async Task Anexo_so_do_proprio_dono_do_mesmo_canal_e_uma_vez()
    {
        var (text, other, owner, member) = await GroupAsync();
        var annas = await OkAsync<AttachmentInfo>(UploadAsync(member.Http, text, "dela.png", Png));
        var elsewhere = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, other, "outro.png", Png));
        var mine = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, text, "meu.png", Png));

        var stolen = await owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("olha", Attachments: [annas.Id]));
        var wrongChannel = await owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("olha", Attachments: [elsewhere.Id]));
        var tooMany = await owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("olha", Attachments: [.. Enumerable.Range(0, 11).Select(_ => Guid.NewGuid())]));
        var noText = await owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("   "));
        await OkAsync<MessageInfo>(owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("primeira", Attachments: [mine.Id])));
        var twice = await owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("de novo", Attachments: [mine.Id]));
        var discardSent = await owner.Http.DeleteAsync(SocialRoutes.Attachment(mine.Id));

        Assert.Equal(HttpStatusCode.BadRequest, stolen.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrongChannel.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noText.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, twice.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, discardSent.StatusCode);
    }

    [Fact]
    public async Task Apagar_a_mensagem_apaga_o_arquivo_e_a_limpeza_tira_o_abandonado()
    {
        var (text, _, owner, member) = await GroupAsync();
        var sent = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, text, "foto.png", Png));
        var forgotten = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, text, "esquecida.png", Png));
        var kept = await OkAsync<AttachmentInfo>(UploadAsync(owner.Http, text, "guardada.png", Png));
        var message = await OkAsync<MessageInfo>(owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("foto", Attachments: [sent.Id])));
        await OkAsync<MessageInfo>(owner.Http.PostAsJsonAsync(SocialRoutes.ChannelMessages(text), new SendMessageRequest("fica", Attachments: [kept.Id])));
        var orphan = Path.Combine(_factory.StoragePath, "ab", "ab" + Guid.NewGuid().ToString("N")[2..]);
        Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
        await File.WriteAllBytesAsync(orphan, [1]);

        Assert.Equal(HttpStatusCode.OK, (await owner.Http.DeleteAsync(SocialRoutes.Message(message.Id))).StatusCode);
        var afterDelete = await member.Http.GetAsync(SocialRoutes.Attachment(sent.Id));

        _factory.Time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        int removed;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            removed = await scope.ServiceProvider.GetRequiredService<AttachmentService>().CleanAsync(CancellationToken.None);
        }
        await using var check = _factory.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        var store = check.ServiceProvider.GetRequiredService<AttachmentStore>();

        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
        Assert.False(File.Exists(store.PathOf(sent.Id)));
        Assert.Equal(2, removed);
        Assert.False(File.Exists(store.PathOf(forgotten.Id)));
        Assert.False(File.Exists(orphan));
        Assert.True(File.Exists(store.PathOf(kept.Id)));
        Assert.Equal([kept.Id], await db.Attachments.Select(a => a.Id).ToListAsync());
    }
}
