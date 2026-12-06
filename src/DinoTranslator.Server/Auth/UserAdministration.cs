using DinoTranslator.Server.Data;
using DinoTranslator.Shared;
using DinoTranslator.Shared.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DinoTranslator.Server.Auth;

public sealed record NewUser(string UserName, string DisplayName, string Language, Gender Gender, string Password);

public sealed class UserAdministrationException(string message) : Exception(message);

/// <summary>
/// Criação e manutenção das contas: pelo cadastro (se aberto) e pelo comando <c>users</c> no
/// próprio servidor, que também ativa o plano e suspende contas.
/// </summary>
public sealed class UserAdministration(
    AppDbContext db,
    IPasswordHasher<User> hasher,
    IOptions<AuthOptions> options,
    SessionValidator sessions,
    TimeProvider time)
{
    public async Task<User> CreateAsync(NewUser request, CancellationToken cancellationToken = default)
    {
        var userName = Credentials.NormalizeUserName(request.UserName);
        if (!Credentials.IsValidUserName(userName))
        {
            throw new UserAdministrationException("Usuário inválido: use de 3 a 32 caracteres entre a-z, 0-9, ponto, hífen e sublinhado.");
        }

        var displayName = (request.DisplayName ?? string.Empty).Trim();
        if (displayName.Length is 0 or > Credentials.MaxDisplayNameLength)
        {
            throw new UserAdministrationException($"O nome de exibição precisa ter de 1 a {Credentials.MaxDisplayNameLength} caracteres.");
        }

        if (!Languages.IsSupported(request.Language))
        {
            throw new UserAdministrationException($"Idioma inválido: use {string.Join(", ", Languages.All.Select(l => l.Code))}.");
        }

        if (!Enum.IsDefined(request.Gender))
        {
            throw new UserAdministrationException("Gênero inválido.");
        }

        if (Credentials.ValidatePassword(request.Password, userName) is { } passwordError)
        {
            throw new UserAdministrationException(passwordError);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var maxUsers = options.Value.MaxUsers;
        if (maxUsers > 0 && await db.Users.CountAsync(cancellationToken) >= maxUsers)
        {
            throw new UserAdministrationException($"Limite de {maxUsers} contas atingido.");
        }

        if (await db.Users.AnyAsync(u => u.UserName == userName, cancellationToken))
        {
            throw new UserAdministrationException($"O usuário \"{userName}\" já existe.");
        }

        var user = new User
        {
            Id = Guid.NewGuid(),
            UserName = userName,
            DisplayName = displayName,
            Language = request.Language,
            Gender = request.Gender,
            PasswordHash = string.Empty,
            SecurityStamp = Guid.NewGuid(),
            CreatedAtUtc = time.GetUtcNow().UtcDateTime,
        };
        user.PasswordHash = hasher.HashPassword(user, request.Password);

        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Dois cadastros com o mesmo nome ao mesmo tempo: o índice único decide.
            throw new UserAdministrationException($"O usuário \"{userName}\" já existe.");
        }
        await transaction.CommitAsync(cancellationToken);
        return user;
    }

    /// <summary>Ativa o Plus (por <paramref name="days"/> dias, ou sem prazo) ou volta ao grátis.</summary>
    public async Task<User> SetPlanAsync(string userName, AccountPlan plan, int? days, CancellationToken cancellationToken = default)
    {
        if (days is <= 0 or > 3660)
        {
            throw new UserAdministrationException("Prazo inválido: use de 1 a 3660 dias.");
        }
        var user = await FindAsync(userName, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        user.Plan = plan;
        // Renovação soma ao prazo que ainda resta.
        var paid = plan != AccountPlan.Free;
        var start = paid && user.PlanExpiresAtUtc > now ? user.PlanExpiresAtUtc.Value : now;
        user.PlanExpiresAtUtc = paid && days is { } d ? start.AddDays(d) : null;
        await db.SaveChangesAsync(cancellationToken);
        return user;
    }

    /// <summary>Plano de todas as contas que começam com o prefixo (sem prazo). Prefixo de 3+ caracteres.</summary>
    public async Task<int> SetPlanByPrefixAsync(string prefix, AccountPlan plan, CancellationToken cancellationToken = default)
    {
        var normalized = Credentials.NormalizeUserName(prefix);
        if (normalized.Length < 3)
        {
            throw new UserAdministrationException("Use um prefixo de pelo menos 3 caracteres.");
        }
        return await db.Users.Where(u => u.UserName.StartsWith(normalized))
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Plan, plan).SetProperty(u => u.PlanExpiresAtUtc, (DateTime?)null), cancellationToken);
    }

    /// <summary>Suspende a conta: encerra todas as sessões e recusa novas entradas.</summary>
    public async Task DisableAsync(string userName, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        user.DisabledAtUtc = now;
        user.SecurityStamp = Guid.NewGuid();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAtUtc, now), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await sessions.InvalidateAsync(user.Id, cancellationToken);
    }

    public async Task EnableAsync(string userName, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);
        user.DisabledAtUtc = null;
        await db.SaveChangesAsync(cancellationToken);
        await sessions.InvalidateAsync(user.Id, cancellationToken);
    }

    public Task<List<User>> ListAsync(CancellationToken cancellationToken = default) =>
        db.Users.AsNoTracking().OrderBy(u => u.CreatedAtUtc).ToListAsync(cancellationToken);

    /// <summary>Troca a senha, desbloqueia a conta e encerra todas as sessões abertas.</summary>
    public async Task ResetPasswordAsync(string userName, string newPassword, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);
        if (Credentials.ValidatePassword(newPassword, user.UserName) is { } passwordError)
        {
            throw new UserAdministrationException(passwordError);
        }

        user.PasswordHash = hasher.HashPassword(user, newPassword);
        user.SecurityStamp = Guid.NewGuid();
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAtUtc, now), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await sessions.InvalidateAsync(user.Id, cancellationToken);
    }

    public async Task UnlockAsync(string userName, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RemoveAsync(string userName, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);
        db.Users.Remove(user);
        await db.SaveChangesAsync(cancellationToken);
        await sessions.InvalidateAsync(user.Id, cancellationToken);
    }

    /// <summary>Pacote extra de créditos da assistente para o mês corrente; devolve o total extra do mês.</summary>
    public async Task<int> GrantAssistantCreditsAsync(string userName, int credits, CancellationToken cancellationToken = default)
    {
        if (credits is <= 0 or > 1_000_000)
        {
            throw new UserAdministrationException("Créditos inválidos: use de 1 a 1000000.");
        }
        var user = await FindAsync(userName, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        var (start, _) = Assistant.AssistantGateway.Period(now);
        db.AssistantCreditGrants.Add(new AssistantCreditGrant { UserId = user.Id, Credits = credits, PeriodStartUtc = start, CreatedAtUtc = now });
        await db.SaveChangesAsync(cancellationToken);
        return await db.AssistantCreditGrants.Where(g => g.UserId == user.Id && g.PeriodStartUtc == start).SumAsync(g => g.Credits, cancellationToken);
    }

    /// <summary>Consumo da assistente do mês corrente: por recurso, usos, falhas e custo (milionésimos de dólar).</summary>
    public async Task<IReadOnlyList<(string Feature, int Uses, int Failures, long CostMicros, int AverageMs)>> AssistantUsageAsync(string userName, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);
        var (start, end) = Assistant.AssistantGateway.Period(time.GetUtcNow().UtcDateTime);
        var rows = await db.AssistantUsage.AsNoTracking()
            .Where(u => u.UserId == user.Id && u.CreatedAtUtc >= start && u.CreatedAtUtc < end)
            .GroupBy(u => u.Feature)
            .Select(g => new
            {
                Feature = g.Key,
                Uses = g.Count(u => u.Outcome != AssistantUsageOutcome.Failed),
                Failures = g.Count(u => u.Outcome == AssistantUsageOutcome.Failed),
                Cost = g.Sum(u => u.CostMicros),
                Average = g.Average(u => (double)u.LatencyMs),
            })
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Feature, StringComparer.Ordinal).Select(r => (r.Feature, r.Uses, r.Failures, r.Cost, (int)Math.Round(r.Average)))];
    }

    private async Task<User> FindAsync(string userName, CancellationToken cancellationToken)
    {
        var normalized = Credentials.NormalizeUserName(userName);
        return await db.Users.SingleOrDefaultAsync(u => u.UserName == normalized, cancellationToken)
            ?? throw new UserAdministrationException($"O usuário \"{normalized}\" não existe.");
    }
}
