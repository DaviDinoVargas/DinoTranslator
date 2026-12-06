using System.Security.Claims;
using System.Threading.RateLimiting;
using DinoTranslator.Server.Auth;
using DinoTranslator.Server.Social;
using DinoTranslator.Shared.Assistant;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DinoTranslator.Server.Assistant;

public static class AssistantSetup
{
    public const string AssistantRateLimit = "assistente";
    public const string TranslateRateLimit = "assistente-traducao";

    public static IServiceCollection AddAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("Assistant").Get<AssistantOptions>() ?? new AssistantOptions();
        services.AddSingleton(options);
        services.AddSingleton<AssistantMetrics>();
        services.AddScoped<AssistantGateway>();
        services.AddScoped<SummaryService>();
        services.AddScoped<ChatAssistantService>();
        services.AddScoped<ProfileService>();
        services.AddSingleton<IAssistantProvider>(provider => options.Provider switch
        {
            AssistantOptions.Remote => new HttpAssistantProvider(options),
            AssistantOptions.Fake => Warn(provider, new FakeAssistantProvider()),
            _ => new NoAssistantProvider(),
        });

        // Por conta: 30 pedidos da assistente por minuto, e 120 traduções (chegam várias mensagens de uma vez).
        // O limite do mês e os créditos vêm depois, no portão.
        services.Configure<RateLimiterOptions>(limiter =>
        {
            limiter.AddPolicy(AssistantRateLimit, context => RateLimitPartition.GetSlidingWindowLimiter(
                "assistente:" + UserKey(context),
                _ => new SlidingWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0 }));
            limiter.AddPolicy(TranslateRateLimit, context => RateLimitPartition.GetSlidingWindowLimiter(
                "it:" + UserKey(context),
                _ => new SlidingWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0 }));
        });
        return services;
    }

    private static string UserKey(HttpContext context) =>
        context.User.GetUserId()?.ToString() ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonimo";

    private static FakeAssistantProvider Warn(IServiceProvider provider, FakeAssistantProvider fake)
    {
        provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AssistantSetup))
            .LogWarning("Assistente com o provedor FALSO (Assistant:Provider=falso): respostas de teste, não use em produção.");
        return fake;
    }

    public static IEndpointRouteBuilder MapAssistant(this IEndpointRouteBuilder app)
    {
        static Guid Me(ClaimsPrincipal user) => user.GetUserId() ?? throw new InvalidOperationException("Sem usuário.");

        // O estado e o aceite ficam com o Plus, para a tela mostrar o que o Pro traz; os recursos são só do Pro.
        var plus = app.MapGroup(string.Empty).RequireAuthorization(AuthClaims.PlusPolicy);
        plus.MapGet(AssistantRoutes.Status, async (ClaimsPrincipal user, AssistantGateway assistant, CancellationToken ct) =>
            Results.Ok(await assistant.StatusAsync(Me(user), ct)));
        plus.MapPut(AssistantRoutes.Consent, async (AssistantConsentRequest request, ClaimsPrincipal user, AssistantGateway assistant, CancellationToken ct) =>
            (await assistant.ConsentAsync(Me(user), request, ct)).ToResult()).RequireRateLimiting(SocialSetup.ActionRateLimit);

        // O perfil linguístico: ver e apagar valem para qualquer conta (os dados são da pessoa, mesmo
        // depois de o Pro acabar); guardar é do Pro, com a assistente aceita.
        var signedIn = app.MapGroup(string.Empty).RequireAuthorization();
        signedIn.MapGet(AssistantRoutes.Profile, async (ClaimsPrincipal user, ProfileService profiles, CancellationToken ct) =>
            Results.Ok(await profiles.GetAsync(Me(user), ct)));
        signedIn.MapDelete(AssistantRoutes.Profile, async (ClaimsPrincipal user, ProfileService profiles, CancellationToken ct) =>
        {
            await profiles.DeleteAsync(Me(user), ct);
            return Results.NoContent();
        }).RequireRateLimiting(SocialSetup.ActionRateLimit);

        var pro = app.MapGroup(string.Empty).RequireAuthorization(AuthClaims.ProPolicy);
        // A ata inteira vai no corpo: o limite sobe só aqui (o resto da API aceita até 64 KB).
        pro.MapPost(AssistantRoutes.Summary, async (SummaryRequest request, ClaimsPrincipal user, SummaryService summaries, CancellationToken ct) =>
            (await summaries.SummarizeAsync(Me(user), request, ct)).ToResult())
            .RequireRateLimiting(AssistantRateLimit)
            .WithMetadata(new RequestSizeLimitAttribute(SummaryLimits.MaxRequestBytes));
        pro.MapPost(AssistantRoutes.Translate, async (AssistantTranslateRequest request, ClaimsPrincipal user, ChatAssistantService chat, CancellationToken ct) =>
            (await chat.TranslateAsync(Me(user), request, ct)).ToResult()).RequireRateLimiting(TranslateRateLimit);
        pro.MapPost(AssistantRoutes.Correct, async (AssistantCorrectRequest request, ClaimsPrincipal user, ChatAssistantService chat, CancellationToken ct) =>
            (await chat.CorrectAsync(Me(user), request, ct)).ToResult()).RequireRateLimiting(AssistantRateLimit);
        pro.MapPost(AssistantRoutes.Explain, async (AssistantExplainRequest request, ClaimsPrincipal user, ChatAssistantService chat, CancellationToken ct) =>
            (await chat.ExplainAsync(Me(user), request, ct)).ToResult()).RequireRateLimiting(AssistantRateLimit);
        pro.MapPost(AssistantRoutes.Suggest, async (AssistantSuggestRequest request, ClaimsPrincipal user, ChatAssistantService chat, CancellationToken ct) =>
            (await chat.SuggestAsync(Me(user), request, ct)).ToResult()).RequireRateLimiting(AssistantRateLimit);
        pro.MapPut(AssistantRoutes.Profile, async (LinguisticProfile request, ClaimsPrincipal user, ProfileService profiles, CancellationToken ct) =>
            (await profiles.SaveAsync(Me(user), request, ct)).ToResult()).RequireRateLimiting(SocialSetup.ActionRateLimit);
        return app;
    }
}
