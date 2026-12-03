using DinoTranslator.Server.Data;
using DinoTranslator.Server.Social;
using DinoTranslator.Shared.Auth;
using DinoTranslator.Shared.Social;
using Microsoft.EntityFrameworkCore;

namespace DinoTranslator.Server.Files;

/// <summary>Um anexo aberto para baixar.</summary>
public sealed record AttachmentDownload(Stream Content, string FileName, string ContentType, AttachmentKind Kind, DateTimeOffset CreatedAt);

/// <summary>
/// Fotos, áudios e arquivos do chat. Cada conta tem uma cota (Plus 2 GB, Pro 20 GB) e um tamanho
/// máximo por arquivo; o envio para no meio se passar. O tipo vem do conteúdo, nunca do nome.
/// Só baixa quem pode ler o canal (e, antes de virar mensagem, só quem enviou).
/// </summary>
public sealed class AttachmentService(AppDbContext db, SocialAccess access, AttachmentStore store, StorageOptions options, TimeProvider time, ILogger<AttachmentService> logger)
{
    /// <summary>Envio que não virou mensagem em um dia é apagado.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromDays(1);

    public async Task<StorageInfo> StorageAsync(Guid userId, CancellationToken cancellationToken)
    {
        var (quota, maxFile) = await LimitsAsync(userId, cancellationToken);
        return new StorageInfo(await UsedAsync(userId, cancellationToken), quota, maxFile);
    }

    /// <summary>A cota e o maior arquivo do plano da conta agora.</summary>
    public async Task<(long Quota, long MaxFile)> LimitsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Plan, u.PlanExpiresAtUtc }).SingleAsync(cancellationToken);
        var pro = user.Plan == AccountPlan.Pro && (user.PlanExpiresAtUtc is not { } until || until > time.GetUtcNow().UtcDateTime);
        return pro ? (options.ProQuotaBytes, options.ProMaxFileBytes) : (options.PlusQuotaBytes, options.PlusMaxFileBytes);
    }

    private async Task<long> UsedAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Attachments.Where(a => a.OwnerId == userId).SumAsync(a => (long?)a.Size, cancellationToken) ?? 0;

    public async Task<Outcome<AttachmentInfo>> UploadAsync(Guid userId, Guid channelId, string? fileName, Stream body, long? declaredLength, CancellationToken cancellationToken)
    {
        if (await access.ReadableAsync(channelId, userId, cancellationToken) is not { } readable)
        {
            return Problem.NotFound;
        }
        var channel = readable.Channel;
        if (channel.Kind == ChannelKind.Voice)
        {
            return Problem.Invalid("Canal de voz não tem mensagens.");
        }
        if (channel.IsDirect && await access.BlockedAsync(userId, channel.OtherDirectUser(userId)!.Value, cancellationToken))
        {
            return Problem.Forbidden("Não é possível mandar arquivos para esta pessoa.");
        }
        var (quota, maxFile) = await LimitsAsync(userId, cancellationToken);
        var used = await UsedAsync(userId, cancellationToken);
        if (declaredLength > maxFile)
        {
            return TooLarge(maxFile);
        }
        if (used + (declaredLength ?? 0) > quota)
        {
            return QuotaFull(quota);
        }

        var (tempPath, file) = store.CreateTemp();
        var committed = false;
        try
        {
            long size = 0;
            var head = new byte[FileSniffer.HeadLength];
            var headLength = 0;
            await using (file)
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await body.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    size += read;
                    if (size > maxFile)
                    {
                        return TooLarge(maxFile);
                    }
                    if (headLength < head.Length)
                    {
                        var take = Math.Min(read, head.Length - headLength);
                        buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLength));
                        headLength += take;
                    }
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }
            if (size == 0)
            {
                return Problem.Invalid("O arquivo está vazio.");
            }
            // De novo, já com o tamanho real (outro envio pode ter terminado no meio tempo).
            if (await UsedAsync(userId, cancellationToken) + size > quota)
            {
                return QuotaFull(quota);
            }

            var (kind, contentType) = FileSniffer.Detect(head.AsSpan(0, headLength));
            var attachment = new Attachment
            {
                Id = Guid.CreateVersion7(),
                OwnerId = userId,
                ChannelId = channelId,
                FileName = AttachmentLimits.CleanFileName(Uri.UnescapeDataString(fileName ?? string.Empty)),
                ContentType = contentType,
                Kind = kind,
                Size = size,
                CreatedAtUtc = time.GetUtcNow().UtcDateTime,
            };
            store.Commit(tempPath, attachment.Id);
            committed = true;
            db.Attachments.Add(attachment);
            await db.SaveChangesAsync(cancellationToken);
            return Outcome<AttachmentInfo>.Ok(Info(attachment));
        }
        finally
        {
            if (!committed)
            {
                AttachmentStore.DeleteFile(tempPath);
            }
        }
    }

    /// <summary>Desiste de um envio que ainda não virou mensagem (libera a cota na hora).</summary>
    public async Task<Outcome<Done>> DiscardAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var removed = await db.Attachments.Where(a => a.Id == id && a.OwnerId == userId && a.MessageId == null).ExecuteDeleteAsync(cancellationToken);
        if (removed == 0)
        {
            return Problem.NotFound;
        }
        store.Delete(id);
        return Outcome<Done>.Ok(Done.Value);
    }

    public async Task<AttachmentDownload?> OpenAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (attachment is null)
        {
            return null;
        }
        var allowed = attachment.MessageId is null
            ? attachment.OwnerId == userId
            : await access.ReadableAsync(attachment.ChannelId, userId, cancellationToken) is not null;
        if (!allowed || store.OpenRead(id) is not { } stream)
        {
            return null;
        }
        return new AttachmentDownload(stream, attachment.FileName, attachment.ContentType, attachment.Kind, Text.Utc(attachment.CreatedAtUtc));
    }

    /// <summary>Os anexos de cada mensagem, na ordem em que foram enviados.</summary>
    public static async Task<Dictionary<long, IReadOnlyList<AttachmentInfo>>> ForMessagesAsync(AppDbContext db, IReadOnlyCollection<long> messageIds, CancellationToken cancellationToken)
    {
        var rows = await db.Attachments.AsNoTracking().Where(a => a.MessageId != null && messageIds.Contains(a.MessageId.Value))
            .OrderBy(a => a.CreatedAtUtc).ThenBy(a => a.Id).ToListAsync(cancellationToken);
        return rows.GroupBy(a => a.MessageId!.Value).ToDictionary(g => g.Key, g => (IReadOnlyList<AttachmentInfo>)[.. g.Select(Info)]);
    }

    /// <summary>
    /// Limpeza periódica: envios não usados depois de um dia, arquivos que ficaram sem registro
    /// (canal, grupo ou conta apagados) e temporários de envios interrompidos.
    /// </summary>
    public async Task<int> CleanAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var limit = now - PendingLifetime;
        var expired = await db.Attachments.Where(a => a.MessageId == null && a.CreatedAtUtc < limit).Select(a => a.Id).ToListAsync(cancellationToken);
        if (expired.Count > 0)
        {
            await db.Attachments.Where(a => expired.Contains(a.Id)).ExecuteDeleteAsync(cancellationToken);
        }
        var removed = 0;
        foreach (var id in expired)
        {
            store.Delete(id);
            removed++;
        }

        // Só arquivos com mais de uma hora: um envio que acabou de gravar o arquivo ainda está salvando o registro.
        var (stored, abandoned) = store.OlderThan(now - TimeSpan.FromHours(1));
        foreach (var path in abandoned)
        {
            AttachmentStore.DeleteFile(path);
            removed++;
        }
        foreach (var batch in stored.Chunk(500))
        {
            var ids = batch.Select(b => b.Id).ToList();
            var known = (await db.Attachments.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken)).ToHashSet();
            foreach (var (id, path) in batch.Where(b => !known.Contains(b.Id)))
            {
                AttachmentStore.DeleteFile(path);
                removed++;
            }
        }
        // Fotos de conta que ninguém usa mais (conta apagada pelo dono do servidor).
        foreach (var batch in store.AvatarsOlderThan(now - TimeSpan.FromHours(1)).Chunk(500))
        {
            var ids = batch.Select(b => (Guid?)b.Id).ToList();
            var used = (await db.Users.AsNoTracking().Where(u => ids.Contains(u.AvatarId)).Select(u => u.AvatarId!.Value).ToListAsync(cancellationToken)).ToHashSet();
            foreach (var (id, path) in batch.Where(b => !used.Contains(b.Id)))
            {
                AttachmentStore.DeleteFile(path);
                removed++;
            }
        }
        if (removed > 0)
        {
            logger.LogInformation("Limpeza de anexos: {Removidos} arquivos apagados.", removed);
        }
        return removed;
    }

    public static AttachmentInfo Info(Attachment a) => new(a.Id, a.FileName, a.ContentType, a.Kind, a.Size);

    private static Problem TooLarge(long maxFile) => new(StatusCodes.Status413PayloadTooLarge, $"O arquivo passa de {Megabytes(maxFile)}, o máximo do seu plano.");

    private static Problem QuotaFull(long quota) => new(StatusCodes.Status413PayloadTooLarge, $"Seu espaço de arquivos ({Megabytes(quota)}) está cheio. Apague mensagens com anexos para liberar.");

    private static string Megabytes(long bytes) => bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024 * 1024):0.#} GB" : $"{bytes / (1024 * 1024)} MB";
}

/// <summary>Roda a limpeza dos anexos de hora em hora (cada réplica; apagar duas vezes não faz mal).</summary>
public sealed class AttachmentJanitor(IServiceScopeFactory scopes, ILogger<AttachmentJanitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<AttachmentService>().CleanAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "Falha na limpeza de anexos.");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
