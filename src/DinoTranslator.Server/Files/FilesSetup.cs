using System.Security.Claims;
using DinoTranslator.Server.Auth;
using DinoTranslator.Server.Social;
using DinoTranslator.Shared.Social;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace DinoTranslator.Server.Files;

public static class FilesSetup
{
    public static IServiceCollection AddFiles(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
        services.AddSingleton(options);
        services.AddSingleton<AttachmentStore>();
        services.AddScoped<AttachmentService>();
        services.AddScoped<AvatarService>();
        services.AddHostedService<AttachmentJanitor>();
        return services;
    }

    public static IEndpointRouteBuilder MapFiles(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup(string.Empty).RequireAuthorization(AuthClaims.PlusPolicy);
        static Guid Me(ClaimsPrincipal user) => user.GetUserId() ?? throw new InvalidOperationException("Sem usuário.");

        api.MapGet(SocialRoutes.Storage, async (ClaimsPrincipal user, AttachmentService attachments, CancellationToken ct) =>
            Results.Ok(await attachments.StorageAsync(Me(user), ct)));

        // O corpo é o arquivo; o nome vai num cabeçalho. O limite do corpo sobe só aqui, até o
        // máximo do plano da conta (o resto da API aceita no máximo 64 KB).
        api.MapPost("/api/canais/{channelId:guid}/anexos", async (Guid channelId, HttpContext http, ClaimsPrincipal user, AttachmentService attachments, CancellationToken ct) =>
        {
            var me = Me(user);
            var (_, maxFile) = await attachments.LimitsAsync(me, ct);
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = maxFile + 1;
            }
            return (await attachments.UploadAsync(me, channelId, http.Request.Headers[AttachmentLimits.FileNameHeader], http.Request.Body, http.Request.ContentLength, ct)).ToResult();
        }).RequireRateLimiting(SocialSetup.ActionRateLimit);

        api.MapDelete("/api/anexos/{id:guid}", async (Guid id, ClaimsPrincipal user, AttachmentService attachments, CancellationToken ct) =>
            (await attachments.DiscardAsync(Me(user), id, ct)).ToResult()).RequireRateLimiting(SocialSetup.ActionRateLimit);

        // Sempre como download (nunca abre no navegador), e numa caixa de areia caso abra mesmo assim.
        api.MapGet("/api/anexos/{id:guid}", async (Guid id, HttpContext http, ClaimsPrincipal user, AttachmentService attachments, CancellationToken ct) =>
        {
            if (await attachments.OpenAsync(Me(user), id, ct) is not { } file)
            {
                return Results.NotFound();
            }
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, max-age=604800, immutable";
            return Results.Stream(file.Content, file.ContentType, file.FileName, file.CreatedAt, new EntityTagHeaderValue($"\"{id:N}\""), enableRangeProcessing: true);
        });
        // Foto da conta: o app manda já recortada e pequena; quem conhece o id (vem nos resumos de
        // quem divide grupo, amizade ou conversa) vê.
        api.MapPut(SocialRoutes.MyAvatar, async (HttpContext http, ClaimsPrincipal user, AvatarService avatars, CancellationToken ct) =>
        {
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = AvatarLimits.MaxBytes + 1;
            }
            return (await avatars.SetAsync(Me(user), http.Request.Body, ct)).ToResult();
        }).RequireRateLimiting(SocialSetup.ActionRateLimit);
        api.MapDelete(SocialRoutes.MyAvatar, async (ClaimsPrincipal user, AvatarService avatars, CancellationToken ct) =>
            (await avatars.RemoveAsync(Me(user), ct)).ToResult()).RequireRateLimiting(SocialSetup.ActionRateLimit);
        api.MapGet("/api/avatares/{avatarId:guid}", (Guid avatarId, HttpContext http, AvatarService avatars) =>
        {
            if (avatars.Open(avatarId) is not { } photo)
            {
                return Results.NotFound();
            }
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return Results.Stream(photo.Content, photo.ContentType);
        });
        return app;
    }
}
