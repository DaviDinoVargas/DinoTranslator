using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DinoTranslator.Server.Data;
using DinoTranslator.Server.Social;
using DinoTranslator.Shared.Assistant;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace DinoTranslator.Server.Assistant;

/// <summary>Um trabalho da assistente de um recurso, já montado (instruções, pedido e esquema).</summary>
/// <param name="CacheParts">O que define a resposta (texto, idiomas, modo...): respostas iguais saem do cache, sem custo. Null = não guarda.</param>
public sealed record AssistantJob(
    string Feature,
    string System,
    string Prompt,
    IReadOnlyDictionary<string, System.Text.Json.JsonElement>? Schema = null,
    int MaxTokens = 2048,
    IReadOnlyList<string>? CacheParts = null);

/// <summary>
/// Por onde passa todo pedido da assistente: confere o Pro, o aceite, a conversa, o limite do recurso e os
/// créditos do mês; chama o provedor com prazo; grava o consumo no livro e as métricas. Qualquer
/// recusa volta com uma mensagem clara, e o app segue com a tradução local.
/// </summary>
public sealed class AssistantGateway(
    AppDbContext db,
    IAssistantProvider provider,
    AssistantOptions options,
    PreferenceService preferences,
    HybridCache cache,
    TimeProvider time,
    AssistantMetrics metrics,
    ILogger<AssistantGateway> logger)
{
    private static readonly HybridCacheEntryFlags PeekOnly =
        HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite;

    public async Task<AssistantStatus> StatusAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, cancellationToken);
        var (start, end) = Period(now);
        var month = await db.AssistantUsage.AsNoTracking()
            .Where(u => u.UserId == userId && u.CreatedAtUtc >= start && u.CreatedAtUtc < end)
            .GroupBy(u => u.Feature)
            .Select(g => new { Feature = g.Key, Uses = g.Count(u => u.Outcome != AssistantUsageOutcome.Failed), Cost = g.Sum(u => u.CostMicros) })
            .ToListAsync(cancellationToken);
        var total = await CreditsTotalAsync(userId, start, cancellationToken);
        var used = Credits(month.Sum(m => m.Cost));
        return new AssistantStatus(
            options.Enabled,
            user.HasPro(now),
            await ConsentedAtAsync(userId, cancellationToken),
            total,
            used,
            Text.Utc(end),
            [.. AssistantFeatures.All.Select(f => new AssistantFeatureUsage(f, month.FirstOrDefault(m => m.Feature == f)?.Uses ?? 0, options.LimitFor(f)))],
            options.Enabled ? options.ProviderName ?? "provedor de teste" : null);
    }

    public async Task<Outcome<AssistantStatus>> ConsentAsync(Guid userId, AssistantConsentRequest? request, CancellationToken cancellationToken)
    {
        if (request is null || (request.Accepted && request.Version != AssistantConsentText.Version))
        {
            return Problem.Invalid("O texto do aceite mudou. Leia de novo antes de aceitar.");
        }
        db.AssistantConsents.Add(new AssistantConsentRecord
        {
            UserId = userId,
            Accepted = request.Accepted,
            Version = request.Accepted ? request.Version : 0,
            AtUtc = time.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(cancellationToken);
        if (!request.Accepted)
        {
            // Desligou a assistente: o perfil linguístico, que só existe com o aceite, vai junto.
            await db.AssistantProfiles.Where(p => p.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        }
        return Outcome<AssistantStatus>.Ok(await StatusAsync(userId, cancellationToken));
    }

    /// <summary>Roda um trabalho da assistente para a pessoa (e para a conversa, se houver uma).</summary>
    public async Task<Outcome<string>> RunAsync(Guid userId, Guid? channelId, AssistantJob job, CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return new Problem(StatusCodes.Status503ServiceUnavailable, "A assistente não está ligada neste servidor.");
        }
        var now = time.GetUtcNow().UtcDateTime;
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, cancellationToken);
        if (!user.HasPro(now))
        {
            return Problem.Forbidden("Os recursos da assistente são do plano Pro.");
        }
        if (await ConsentedAtAsync(userId, cancellationToken) is null)
        {
            return Problem.Forbidden("Ligue a assistente nas configurações do Pro antes de usar.");
        }
        if (channelId is { } channel && (await preferences.GetAsync(userId, cancellationToken)).Preferences?.For(channel).NoAssistant == true)
        {
            return Problem.Forbidden("A assistente está desligada nesta conversa.");
        }

        var model = options.ModelFor(job.Feature);
        // O cache vale dentro da conversa (quem está nela já vê as mensagens) ou só para a pessoa:
        // ninguém descobre, pelo custo ou pela demora, o que outra pessoa mandou traduzir.
        var key = job.CacheParts is null ? null : CacheKey(job.Feature, model, channelId?.ToString("N") ?? "u" + userId.ToString("N"), job.CacheParts);
        if (key is not null && await cache.GetOrCreateAsync(key, _ => ValueTask.FromResult<string?>(null), new HybridCacheEntryOptions { Flags = PeekOnly }, cancellationToken: cancellationToken) is { } cached)
        {
            metrics.CacheHit(job.Feature);
            return Outcome<string>.Ok(cached);
        }

        var (start, end) = Period(now);
        var month = db.AssistantUsage.Where(u => u.UserId == userId && u.CreatedAtUtc >= start && u.CreatedAtUtc < end);
        var uses = await month.CountAsync(u => u.Feature == job.Feature && u.Outcome != AssistantUsageOutcome.Failed, cancellationToken);
        if (uses >= options.LimitFor(job.Feature))
        {
            return new Problem(StatusCodes.Status429TooManyRequests, $"Você chegou ao limite deste mês em \"{AssistantFeatures.Name(job.Feature)}\".");
        }
        var spent = Credits(await month.SumAsync(u => u.CostMicros, cancellationToken));
        if (spent >= await CreditsTotalAsync(userId, start, cancellationToken))
        {
            return new Problem(StatusCodes.Status402PaymentRequired, "Os créditos da assistente deste mês acabaram.");
        }

        var ask = new AssistantAsk(job.Feature, model, options.EffortFor(job.Feature), job.System, job.Prompt, job.Schema, job.MaxTokens);
        var clock = Stopwatch.StartNew();
        AssistantAnswer answer;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds)));
            try
            {
                answer = await provider.AskAsync(ask, deadline.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Falha do provedor ou prazo estourado: registra (sem custo) e devolve para o app traduzir no computador.
                logger.LogWarning(ex, "Provedor externo falhou em {Feature} ({Model}).", job.Feature, model);
                await RecordAsync(userId, ask, null, clock.ElapsedMilliseconds, AssistantUsageOutcome.Failed, CancellationToken.None);
                return new Problem(StatusCodes.Status503ServiceUnavailable, "A assistente não respondeu agora. Seguimos com a tradução no computador.");
            }
        }

        var outcome = answer.Refused ? AssistantUsageOutcome.Refused : AssistantUsageOutcome.Ok;
        await RecordAsync(userId, ask, answer, clock.ElapsedMilliseconds, outcome, CancellationToken.None);
        if (answer.Refused || string.IsNullOrWhiteSpace(answer.Text))
        {
            return new Problem(StatusCodes.Status422UnprocessableEntity, "A assistente não respondeu a esse pedido.");
        }
        if (key is not null)
        {
            await cache.SetAsync(key, answer.Text, new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromHours(Math.Clamp(options.CacheHours, 1, 24)),
                LocalCacheExpiration = TimeSpan.FromMinutes(10),
            }, cancellationToken: CancellationToken.None);
        }
        return Outcome<string>.Ok(answer.Text);
    }

    private async Task RecordAsync(Guid userId, AssistantAsk ask, AssistantAnswer? answer, long elapsedMs, AssistantUsageOutcome outcome, CancellationToken cancellationToken)
    {
        var cost = answer is null ? 0 : options.PriceFor(answer.Model).CostMicros(answer.InputTokens, answer.OutputTokens, answer.CacheReadTokens, answer.CacheWriteTokens);
        db.AssistantUsage.Add(new AssistantUsage
        {
            UserId = userId,
            Feature = ask.Feature,
            Model = ask.Model,
            InputTokens = answer?.InputTokens ?? 0,
            OutputTokens = answer?.OutputTokens ?? 0,
            CacheReadTokens = answer?.CacheReadTokens ?? 0,
            CacheWriteTokens = answer?.CacheWriteTokens ?? 0,
            CostMicros = cost,
            LatencyMs = (int)Math.Min(int.MaxValue, elapsedMs),
            Outcome = outcome,
            CreatedAtUtc = time.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(cancellationToken);
        metrics.Request(ask.Feature, ask.Model, outcome, elapsedMs, answer, cost);
    }

    /// <summary>Quando a pessoa aceitou a versão atual do texto (null = não aceitou ou desligou).</summary>
    public async Task<DateTimeOffset?> ConsentedAtAsync(Guid userId, CancellationToken cancellationToken)
    {
        var last = await db.AssistantConsents.AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return last is { Accepted: true, Version: AssistantConsentText.Version } ? Text.Utc(last.AtUtc) : null;
    }

    private async Task<int> CreditsTotalAsync(Guid userId, DateTime periodStart, CancellationToken cancellationToken) =>
        options.MonthlyCredits + await db.AssistantCreditGrants
            .Where(g => g.UserId == userId && g.PeriodStartUtc == periodStart)
            .SumAsync(g => g.Credits, cancellationToken);

    private int Credits(long micros) => (int)Math.Min(int.MaxValue, (micros + options.MicrosPerCredit - 1) / Math.Max(1, options.MicrosPerCredit));

    /// <summary>O mês corrente (UTC): os créditos e os limites voltam no dia 1.</summary>
    public static (DateTime Start, DateTime End) Period(DateTime nowUtc)
    {
        var start = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return (start, start.AddMonths(1));
    }

    /// <summary>Chave do cache: hash do que define a resposta (o texto não fica legível na chave).</summary>
    private static string CacheKey(string feature, string model, string scope, IReadOnlyList<string> parts)
    {
        var joined = string.Join('\u001f', parts.Prepend(model).Prepend(scope));
        return $"assistente:{feature}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined)))}";
    }
}
