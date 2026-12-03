using DinoTranslator.Server.Data;
using DinoTranslator.Server.Realtime;
using DinoTranslator.Server.Social;
using DinoTranslator.Shared.Social;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace DinoTranslator.Server.Files;

/// <summary>
/// A foto da conta (versão paga). O app manda a imagem já recortada em 256×256; aqui só se
/// confere o tamanho e o tipo pelos primeiros bytes (JPEG, PNG ou WebP; o servidor nunca
/// decodifica a imagem). Cada troca ganha um id novo e aleatório, que é o endereço da foto: a
/// antiga some e quem guardou o endereço antigo não vê a nova.
/// </summary>
public sealed class AvatarService(AppDbContext db, AttachmentStore store, Notifier notifier, HybridCache cache)
{
    public sealed record Photo(Stream Content, string ContentType);

    public async Task<Outcome<UserSummary>> SetAsync(Guid userId, Stream body, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > AvatarLimits.MaxBytes)
            {
                return new Problem(StatusCodes.Status413PayloadTooLarge, $"A foto passa de {AvatarLimits.MaxBytes / 1024} KB.");
            }
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        var (kind, contentType) = FileSniffer.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, FileSniffer.HeadLength)));
        if (kind != AttachmentKind.Image || contentType == "image/gif")
        {
            return Problem.Invalid("Use uma foto JPEG, PNG ou WebP.");
        }

        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        var old = user.AvatarId;
        var id = Guid.NewGuid();
        var path = store.AvatarPath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        user.AvatarId = id;
        await db.SaveChangesAsync(cancellationToken);
        if (old is { } previous)
        {
            AttachmentStore.DeleteFile(store.AvatarPath(previous));
        }
        await ChangedAsync(userId, id);
        return Outcome<UserSummary>.Ok(Text.Summary(user));
    }

    public async Task<Outcome<UserSummary>> RemoveAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        if (user.AvatarId is { } old)
        {
            user.AvatarId = null;
            await db.SaveChangesAsync(cancellationToken);
            AttachmentStore.DeleteFile(store.AvatarPath(old));
            await ChangedAsync(userId, null);
        }
        return Outcome<UserSummary>.Ok(Text.Summary(user));
    }

    public Photo? Open(Guid avatarId)
    {
        try
        {
            var stream = new FileStream(store.AvatarPath(avatarId), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            var head = new byte[FileSniffer.HeadLength];
            var length = stream.Read(head);
            stream.Position = 0;
            return new Photo(stream, FileSniffer.Detect(head.AsSpan(0, length)).ContentType);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private async Task ChangedAsync(Guid userId, Guid? avatar)
    {
        await cache.RemoveAsync(ChatService.AuthorKey(userId));
        await notifier.AvatarChangedAsync(userId, avatar);
    }
}
