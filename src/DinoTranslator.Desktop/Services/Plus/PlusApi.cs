using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DinoTranslator.Shared.Assistant;
using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>Resposta da API: o valor, ou a mensagem para mostrar à pessoa.</summary>
public readonly record struct ApiResult<T>(T? Value, string? Error, HttpStatusCode Status)
{
    public bool Ok => Error is null;
}

/// <summary>Um anexo baixado: o conteúdo e o tipo informado pelo servidor.</summary>
public sealed record AttachmentData(byte[] Content, string ContentType);

/// <summary>Chamadas REST da versão paga, sempre com o token de acesso da sessão (renovado sozinho).</summary>
public sealed class PlusApi(PlusHttp plus, AuthClient auth)
{
    public Task<ApiResult<List<GroupSummary>>> MyGroupsAsync() => SendAsync<List<GroupSummary>>(HttpMethod.Get, SocialRoutes.MyGroups);

    public Task<ApiResult<GroupDetails>> CreateGroupAsync(string name) => SendAsync<GroupDetails>(HttpMethod.Post, SocialRoutes.Groups, new NameRequest(name));

    public Task<ApiResult<GroupDetails>> GroupAsync(Guid id) => SendAsync<GroupDetails>(HttpMethod.Get, SocialRoutes.Group(id));

    public Task<ApiResult<object>> RenameGroupAsync(Guid id, string name) => SendAsync<object>(HttpMethod.Patch, SocialRoutes.Group(id), new NameRequest(name));

    public Task<ApiResult<object>> DeleteGroupAsync(Guid id) => SendAsync<object>(HttpMethod.Delete, SocialRoutes.Group(id));

    public Task<ApiResult<ChannelInfo>> CreateChannelAsync(Guid groupId, string name, ChannelKind kind) =>
        SendAsync<ChannelInfo>(HttpMethod.Post, SocialRoutes.GroupChannels(groupId), new CreateChannelRequest(name, kind));

    public Task<ApiResult<object>> DeleteChannelAsync(Guid channelId) => SendAsync<object>(HttpMethod.Delete, SocialRoutes.Channel(channelId));

    public Task<ApiResult<InviteInfo>> CreateInviteAsync(Guid groupId, int? maxUses = null, int? hours = null) =>
        SendAsync<InviteInfo>(HttpMethod.Post, SocialRoutes.GroupInvites(groupId), new CreateInviteRequest(maxUses, hours));

    public Task<ApiResult<InviteInfo>> InviteAsync(string code) => SendAsync<InviteInfo>(HttpMethod.Get, SocialRoutes.Invite(code));

    public Task<ApiResult<GroupDetails>> JoinAsync(string code) => SendAsync<GroupDetails>(HttpMethod.Post, SocialRoutes.InviteJoin(code));

    public Task<ApiResult<object>> RemoveMemberAsync(Guid groupId, Guid userId) => SendAsync<object>(HttpMethod.Delete, SocialRoutes.GroupMember(groupId, userId));

    public Task<ApiResult<object>> SetRoleAsync(Guid groupId, Guid userId, GroupRole role) =>
        SendAsync<object>(HttpMethod.Put, SocialRoutes.GroupMemberRole(groupId, userId), new RoleRequest(role));

    public Task<ApiResult<MessagePage>> MessagesAsync(Guid channelId, long? before = null, int limit = SocialLimits.DefaultPageSize) =>
        SendAsync<MessagePage>(HttpMethod.Get, SocialRoutes.ChannelMessages(channelId) + $"?limite={limit}" + (before is { } b ? $"&antes={b}" : string.Empty));

    public Task<ApiResult<MessageInfo>> SendMessageAsync(Guid channelId, string content, long? replyTo = null, IReadOnlyList<Guid>? attachments = null) =>
        SendAsync<MessageInfo>(HttpMethod.Post, SocialRoutes.ChannelMessages(channelId), new SendMessageRequest(content, replyTo, attachments is { Count: > 0 } ? attachments : null));

    public Task<ApiResult<StorageInfo>> StorageAsync() => SendAsync<StorageInfo>(HttpMethod.Get, SocialRoutes.Storage);

    /// <summary>Manda um arquivo para o canal; ele só aparece para os outros quando for usado numa mensagem.</summary>
    public Task<ApiResult<AttachmentInfo>> UploadAsync(Guid channelId, string fileName, byte[] content, CancellationToken cancellationToken = default)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return ExchangeAsync(HttpMethod.Post, SocialRoutes.ChannelAttachments(channelId), body, FileTimeout,
            request => request.Headers.Add(AttachmentLimits.FileNameHeader, Uri.EscapeDataString(fileName)),
            ReadJsonAsync<AttachmentInfo>, cancellationToken);
    }

    /// <summary>Foto da conta já recortada (JPEG 256×256).</summary>
    public Task<ApiResult<UserSummary>> SetAvatarAsync(byte[] jpeg)
    {
        var body = new ByteArrayContent(jpeg);
        body.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return ExchangeAsync(HttpMethod.Put, SocialRoutes.MyAvatar, body, ApiTimeout, null, ReadJsonAsync<UserSummary>, CancellationToken.None);
    }

    public Task<ApiResult<UserSummary>> RemoveAvatarAsync() => SendAsync<UserSummary>(HttpMethod.Delete, SocialRoutes.MyAvatar);

    public Task<ApiResult<AttachmentData>> AvatarAsync(Guid avatarId) =>
        ExchangeAsync(HttpMethod.Get, SocialRoutes.Avatar(avatarId), null, ApiTimeout, null, async (response, token) =>
            new AttachmentData(await response.Content.ReadAsByteArrayAsync(token), response.Content.Headers.ContentType?.MediaType ?? "image/jpeg"),
            CancellationToken.None);

    public Task<ApiResult<object>> DiscardAttachmentAsync(Guid id) => SendAsync<object>(HttpMethod.Delete, SocialRoutes.Attachment(id));

    public Task<ApiResult<AttachmentData>> DownloadAsync(Guid id, CancellationToken cancellationToken = default) =>
        ExchangeAsync(HttpMethod.Get, SocialRoutes.Attachment(id), null, FileTimeout, null, async (response, token) =>
            new AttachmentData(await response.Content.ReadAsByteArrayAsync(token), response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream"),
            cancellationToken);

    /// <summary>Baixa direto para o arquivo escolhido pela pessoa (sem passar tudo pela memória).</summary>
    public Task<ApiResult<object>> SaveAttachmentAsync(Guid id, string path, CancellationToken cancellationToken = default) =>
        ExchangeAsync<object>(HttpMethod.Get, SocialRoutes.Attachment(id), null, FileTimeout, null, async (response, token) =>
        {
            await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await response.Content.CopyToAsync(file, token);
            return null;
        }, cancellationToken);

    public Task<ApiResult<MessageInfo>> EditMessageAsync(long messageId, string content) =>
        SendAsync<MessageInfo>(HttpMethod.Patch, SocialRoutes.Message(messageId), new EditMessageRequest(content));

    public Task<ApiResult<object>> DeleteMessageAsync(long messageId) => SendAsync<object>(HttpMethod.Delete, SocialRoutes.Message(messageId));

    public Task<ApiResult<List<ReactionInfo>>> ReactAsync(long messageId, string emoji, bool add) =>
        SendAsync<List<ReactionInfo>>(add ? HttpMethod.Put : HttpMethod.Delete, SocialRoutes.MessageReaction(messageId, emoji));

    public Task<ApiResult<MessageInfo>> PinAsync(long messageId, bool pin) =>
        SendAsync<MessageInfo>(pin ? HttpMethod.Put : HttpMethod.Delete, SocialRoutes.MessagePin(messageId));

    public Task<ApiResult<List<MessageInfo>>> PinsAsync(Guid channelId) => SendAsync<List<MessageInfo>>(HttpMethod.Get, SocialRoutes.ChannelPins(channelId));

    public Task<ApiResult<List<SearchResult>>> SearchAsync(string query, Guid? channelId = null, Guid? groupId = null) =>
        SendAsync<List<SearchResult>>(HttpMethod.Get, SocialRoutes.Search + "?q=" + Uri.EscapeDataString(query)
            + (channelId is { } c ? $"&canal={c}" : string.Empty) + (groupId is { } g ? $"&grupo={g}" : string.Empty));

    public Task<ApiResult<List<GlossaryEntry>>> GlossaryAsync() => SendAsync<List<GlossaryEntry>>(HttpMethod.Get, SocialRoutes.Glossary);

    public Task<ApiResult<List<GlossaryEntry>>> SetGlossaryAsync(IReadOnlyList<GlossaryEntry> entries) =>
        SendAsync<List<GlossaryEntry>>(HttpMethod.Put, SocialRoutes.Glossary, new GlossaryRequest(entries));

    public Task<ApiResult<List<GlossaryEntry>>> GroupGlossaryAsync(Guid groupId) =>
        SendAsync<List<GlossaryEntry>>(HttpMethod.Get, SocialRoutes.GroupGlossary(groupId));

    public Task<ApiResult<List<GlossaryEntry>>> SetGroupGlossaryAsync(Guid groupId, IReadOnlyList<GlossaryEntry> entries) =>
        SendAsync<List<GlossaryEntry>>(HttpMethod.Put, SocialRoutes.GroupGlossary(groupId), new GlossaryRequest(entries));

    public Task<ApiResult<PreferencesInfo>> PreferencesAsync() => SendAsync<PreferencesInfo>(HttpMethod.Get, SocialRoutes.Preferences);

    public Task<ApiResult<PreferencesInfo>> SetPreferencesAsync(UserPreferences preferences) =>
        SendAsync<PreferencesInfo>(HttpMethod.Put, SocialRoutes.Preferences, preferences);

    public Task<ApiResult<List<ChannelRead>>> ReadsAsync() => SendAsync<List<ChannelRead>>(HttpMethod.Get, SocialRoutes.Reads);

    public Task<ApiResult<ChannelRead>> MarkReadAsync(Guid channelId, long lastMessageId) =>
        SendAsync<ChannelRead>(HttpMethod.Put, SocialRoutes.ChannelRead(channelId), new ReadRequest(lastMessageId));

    public Task<ApiResult<List<FriendInfo>>> FriendsAsync() => SendAsync<List<FriendInfo>>(HttpMethod.Get, SocialRoutes.Friends);

    public Task<ApiResult<FriendInfo>> AddFriendAsync(string userName) => SendAsync<FriendInfo>(HttpMethod.Post, SocialRoutes.Friends, new FriendRequest(userName));

    public Task<ApiResult<object>> RemoveFriendAsync(Guid userId) => SendAsync<object>(HttpMethod.Delete, SocialRoutes.Friend(userId));

    public Task<ApiResult<object>> BlockAsync(Guid userId) => SendAsync<object>(HttpMethod.Post, SocialRoutes.Block(userId));

    public Task<ApiResult<List<DirectInfo>>> DirectsAsync() => SendAsync<List<DirectInfo>>(HttpMethod.Get, SocialRoutes.Directs);

    public Task<ApiResult<DirectInfo>> OpenDirectAsync(Guid userId) => SendAsync<DirectInfo>(HttpMethod.Post, SocialRoutes.Direct(userId));

    public Task<ApiResult<VoiceJoin>> JoinVoiceAsync(Guid channelId) => SendAsync<VoiceJoin>(HttpMethod.Post, SocialRoutes.ChannelVoice(channelId));

    public Task<ApiResult<AssistantStatus>> AssistantStatusAsync() => SendAsync<AssistantStatus>(HttpMethod.Get, AssistantRoutes.Status);

    public Task<ApiResult<AssistantStatus>> AssistantConsentAsync(bool accepted) =>
        SendAsync<AssistantStatus>(HttpMethod.Put, AssistantRoutes.Consent, new AssistantConsentRequest(accepted, accepted ? AssistantConsentText.Version : 0));

    public Task<ApiResult<LinguisticProfile>> ProfileAsync() => SendAsync<LinguisticProfile>(HttpMethod.Get, AssistantRoutes.Profile);

    public Task<ApiResult<LinguisticProfile>> SaveProfileAsync(LinguisticProfile profile) =>
        SendAsync<LinguisticProfile>(HttpMethod.Put, AssistantRoutes.Profile, profile);

    public Task<ApiResult<object>> DeleteProfileAsync() => SendAsync<object>(HttpMethod.Delete, AssistantRoutes.Profile);

    public Task<ApiResult<CallSummary>> SummarizeAsync(SummaryRequest request) =>AssistantAsync<CallSummary>(AssistantRoutes.Summary, request);

    public Task<ApiResult<AssistantTranslation>> AssistantTranslateAsync(AssistantTranslateRequest request) => AssistantAsync<AssistantTranslation>(AssistantRoutes.Translate, request);

    public Task<ApiResult<AssistantCorrection>> AssistantCorrectAsync(AssistantCorrectRequest request) => AssistantAsync<AssistantCorrection>(AssistantRoutes.Correct, request);

    public Task<ApiResult<AssistantExplanation>> AssistantExplainAsync(AssistantExplainRequest request) => AssistantAsync<AssistantExplanation>(AssistantRoutes.Explain, request);

    public Task<ApiResult<AssistantSuggestions>> AssistantSuggestAsync(AssistantSuggestRequest request) => AssistantAsync<AssistantSuggestions>(AssistantRoutes.Suggest, request);

    public Task<ApiResult<List<Guid>>> VoiceMembersAsync(Guid channelId) => SendAsync<List<Guid>>(HttpMethod.Get, SocialRoutes.ChannelVoice(channelId));

    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(10);

    /// <summary>A assistente pensa antes de responder: espera mais que o prazo do servidor com o provedor (25 s).</summary>
    private static readonly TimeSpan AssistantTimeout = TimeSpan.FromSeconds(40);

    private Task<ApiResult<T>> AssistantAsync<T>(string route, object body) =>
        ExchangeAsync(HttpMethod.Post, route, JsonContent.Create(body, body.GetType()), AssistantTimeout, null, ReadJsonAsync<T>, CancellationToken.None);

    private Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string route, object? body = null) =>
        ExchangeAsync(method, route, body is null ? null : JsonContent.Create(body, body.GetType()), ApiTimeout, null, ReadJsonAsync<T>, CancellationToken.None);

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) =>
        response.StatusCode == HttpStatusCode.NoContent || typeof(T) == typeof(object)
            ? default
            : await response.Content.ReadFromJsonAsync<T>(cancellationToken);

    private async Task<ApiResult<T>> ExchangeAsync<T>(
        HttpMethod method,
        string route,
        HttpContent? content,
        TimeSpan timeout,
        Action<HttpRequestMessage>? configure,
        Func<HttpResponseMessage, CancellationToken, Task<T?>> read,
        CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            if (await auth.GetAccessTokenAsync() is not { } token)
            {
                content?.Dispose();
                return new(default, "Sua sessão terminou. Entre de novo.", HttpStatusCode.Unauthorized);
            }
            using var request = new HttpRequestMessage(method, route) { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            configure?.Invoke(request);
            using var response = await plus.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.IsSuccessStatusCode)
            {
                return new(await read(response, limit.Token), null, response.StatusCode);
            }
            var message = await AuthClient.ProblemTitleAsync(response, CancellationToken.None);
            return new(default, response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "Devagar: espere alguns segundos e tente de novo.",
                HttpStatusCode.Forbidden when message is null => "Esta parte é da versão Plus.",
                HttpStatusCode.Unauthorized => "Sua sessão terminou. Entre de novo.",
                _ => message ?? "O servidor recusou o pedido.",
            }, response.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(default, "Cancelado.", HttpStatusCode.RequestTimeout);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException or IOException)
        {
            return new(default, "Sem conexão com o servidor.", HttpStatusCode.ServiceUnavailable);
        }
    }
}
