using System.Text;
using System.Text.Json;
using DinoTranslator.Server.Data;
using DinoTranslator.Server.Realtime;
using DinoTranslator.Shared.Social;
using Microsoft.EntityFrameworkCore;

namespace DinoTranslator.Server.Social;

/// <summary>
/// Sincronização entre os aparelhos da conta: as preferências (validadas, até 64 KB) e até onde
/// cada conversa foi lida. Cada conta só vê e muda as suas; a marca de lida exige poder ler a conversa.
/// </summary>
public sealed class PreferenceService(AppDbContext db, SocialAccess access, Notifier notifier, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<PreferencesInfo> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        var stored = await db.UserPreferences.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken);
        if (stored is null)
        {
            return new PreferencesInfo(null, null);
        }
        try
        {
            var preferences = JsonSerializer.Deserialize<UserPreferences>(stored.Json, Json);
            return PreferenceLimits.Validate(preferences) is null
                ? new PreferencesInfo(preferences, new DateTimeOffset(stored.UpdatedAtUtc, TimeSpan.Zero))
                : new PreferencesInfo(null, null);
        }
        catch (JsonException)
        {
            return new PreferencesInfo(null, null);
        }
    }

    public async Task<Outcome<PreferencesInfo>> SetAsync(Guid userId, UserPreferences? preferences, CancellationToken cancellationToken)
    {
        if (PreferenceLimits.Validate(preferences) is { } error)
        {
            return Problem.Invalid(error);
        }
        var json = JsonSerializer.Serialize(preferences, Json);
        if (Encoding.UTF8.GetByteCount(json) > PreferenceLimits.MaxBytes)
        {
            return Problem.Invalid("Preferências grandes demais.");
        }
        var now = time.GetUtcNow().UtcDateTime;
        var stored = await db.UserPreferences.SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken);
        if (stored is null)
        {
            db.UserPreferences.Add(new UserPreferenceRecord { UserId = userId, Json = json, UpdatedAtUtc = now });
        }
        else
        {
            stored.Json = json;
            stored.UpdatedAtUtc = now;
        }
        await db.SaveChangesAsync(cancellationToken);
        await notifier.PreferencesChangedAsync(userId);
        return Outcome<PreferencesInfo>.Ok(new PreferencesInfo(preferences, new DateTimeOffset(now, TimeSpan.Zero)));
    }

    /// <summary>Todas as conversas que a conta lê hoje, com a marca de lida dela (as de grupos que deixou não vêm).</summary>
    public Task<List<ChannelRead>> ReadsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var groups = db.GroupMembers.Where(m => m.UserId == userId).Select(m => m.GroupId);
        var channels = db.Channels.AsNoTracking().Where(c =>
            (c.Kind != ChannelKind.Direct && c.GroupId != null && groups.Contains(c.GroupId.Value)) ||
            (c.Kind == ChannelKind.Direct && (c.DirectLowId == userId || c.DirectHighId == userId)));
        return (from channel in channels
                join read in db.ChannelReads.Where(r => r.UserId == userId) on channel.Id equals read.ChannelId into reads
                from read in reads.DefaultIfEmpty()
                select new ChannelRead(channel.Id, read == null ? 0 : read.LastReadId, channel.GroupId, channel.LastMessageId))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Só avança: uma marca mais antiga (de um aparelho atrasado) não desfaz a leitura.</summary>
    public async Task<Outcome<ChannelRead>> MarkReadAsync(Guid userId, Guid channelId, ReadRequest? request, CancellationToken cancellationToken)
    {
        if (request is null || request.LastMessageId <= 0)
        {
            return Problem.Invalid("Mensagem inválida.");
        }
        if (await access.ReadableAsync(channelId, userId, cancellationToken) is null)
        {
            return Problem.NotFound;
        }
        // Não passa da última mensagem que existe na conversa.
        var newest = await db.Channels.AsNoTracking().Where(c => c.Id == channelId).Select(c => c.LastMessageId).SingleOrDefaultAsync(cancellationToken);
        var last = Math.Min(request.LastMessageId, newest);
        if (last <= 0)
        {
            return Outcome<ChannelRead>.Ok(new ChannelRead(channelId, 0));
        }
        var stored = await db.ChannelReads.SingleOrDefaultAsync(r => r.UserId == userId && r.ChannelId == channelId, cancellationToken);
        if (stored is null)
        {
            db.ChannelReads.Add(stored = new ChannelReadMark { UserId = userId, ChannelId = channelId, LastReadId = last });
        }
        else if (stored.LastReadId < last)
        {
            stored.LastReadId = last;
        }
        else
        {
            return Outcome<ChannelRead>.Ok(new ChannelRead(channelId, stored.LastReadId));
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Dois aparelhos marcaram ao mesmo tempo: a outra gravação já valeu.
            return Outcome<ChannelRead>.Ok(new ChannelRead(channelId, last));
        }
        await notifier.ReadChangedAsync(userId, channelId, stored.LastReadId);
        return Outcome<ChannelRead>.Ok(new ChannelRead(channelId, stored.LastReadId));
    }
}
