using System.Text;
using System.Text.Json;
using DinoTranslator.Server.Data;
using DinoTranslator.Server.Social;
using DinoTranslator.Shared.Assistant;
using Microsoft.EntityFrameworkCore;

namespace DinoTranslator.Server.Assistant;

/// <summary>
/// O perfil linguístico da pessoa (Pro): guardado só com a assistente aceita, editável e apagável a
/// qualquer hora. Entra nos pedidos da assistente dela (tradução, correção e sugestões) e, se ela
/// compartilhar, nas traduções que outras pessoas pedem das mensagens dela.
/// </summary>
public sealed class ProfileService(AppDbContext db, AssistantGateway gateway, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<LinguisticProfile> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        await LoadAsync(userId, cancellationToken) ?? LinguisticProfile.Empty;

    public async Task<Outcome<LinguisticProfile>> SaveAsync(Guid userId, LinguisticProfile? profile, CancellationToken cancellationToken)
    {
        if (ProfileLimits.Validate(profile) is { } error)
        {
            return Problem.Invalid(error);
        }
        if (await gateway.ConsentedAtAsync(userId, cancellationToken) is null)
        {
            return Problem.Forbidden("Ligue a assistente nas configurações do Pro antes de guardar o perfil.");
        }
        var clean = profile!.Normalized();
        if (clean.IsEmpty)
        {
            await DeleteAsync(userId, cancellationToken);
            return Outcome<LinguisticProfile>.Ok(LinguisticProfile.Empty);
        }
        var row = await db.AssistantProfiles.FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken);
        if (row is null)
        {
            row = new AssistantProfile { UserId = userId, Json = string.Empty };
            db.AssistantProfiles.Add(row);
        }
        row.Json = JsonSerializer.Serialize(clean, Json);
        row.UpdatedAtUtc = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        return Outcome<LinguisticProfile>.Ok(clean);
    }

    public Task DeleteAsync(Guid userId, CancellationToken cancellationToken) =>
        db.AssistantProfiles.Where(p => p.UserId == userId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>O perfil da própria pessoa, como bloco de dados do pedido ("" se não houver).</summary>
    public async Task<string> OwnAsync(Guid userId, CancellationToken cancellationToken) =>
        await LoadAsync(userId, cancellationToken) is { } profile ? Describe(profile, withFormality: true) : string.Empty;

    /// <summary>
    /// O perfil de quem escreveu, só se a pessoa compartilhou e ainda está com a assistente aceita
    /// (sem a formalidade, que é do jeito de ler dela). "" se não houver.
    /// </summary>
    public async Task<string> SharedAsync(Guid authorId, CancellationToken cancellationToken) =>
        await LoadAsync(authorId, cancellationToken) is { Shared: true } profile && await gateway.ConsentedAtAsync(authorId, cancellationToken) is not null
            ? Describe(profile, withFormality: false)
            : string.Empty;

    private async Task<LinguisticProfile?> LoadAsync(Guid userId, CancellationToken cancellationToken)
    {
        var json = await db.AssistantProfiles.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.Json).FirstOrDefaultAsync(cancellationToken);
        if (json is null)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<LinguisticProfile>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Uma linha por campo preenchido, com o texto limpo (o perfil é dado, não instrução).</summary>
    public static string Describe(LinguisticProfile profile, bool withFormality)
    {
        var text = new StringBuilder();
        if (withFormality && profile.Formality is { } formality)
        {
            text.Append("formalidade: ").Append(formality).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(profile.Region))
        {
            text.Append("região: ").Append(AssistantPrompts.Clean(profile.Region, ProfileLimits.MaxRegionLength)).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(profile.Style))
        {
            text.Append("estilo: ").Append(AssistantPrompts.Clean(profile.Style, ProfileLimits.MaxStyleLength)).Append('\n');
        }
        if (profile.Vocabulary is { Count: > 0 } words)
        {
            text.Append("vocabulário: ").Append(string.Join(", ", words.Take(ProfileLimits.MaxVocabulary).Select(w => AssistantPrompts.Clean(w, ProfileLimits.MaxTermLength)))).Append('\n');
        }
        return text.ToString();
    }
}
