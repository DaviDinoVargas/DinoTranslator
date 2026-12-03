using System.IO;
using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Services.Plus;

public enum UploadState
{
    Sending,
    Ready,
    Failed,
}

/// <summary>Um anexo escolhido para a próxima mensagem.</summary>
public sealed class PendingUpload(string name, long size, AttachmentKind kind)
{
    public Guid Key { get; } = Guid.NewGuid();

    public string Name { get; } = name;

    public long Size { get; internal set; } = size;

    public AttachmentKind Kind { get; } = kind;

    public UploadState State { get; internal set; } = UploadState.Sending;

    public AttachmentInfo? Uploaded { get; internal set; }

    public string? Error { get; internal set; }

    internal CancellationTokenSource Cancel { get; } = new();
}

/// <summary>
/// Os anexos da mensagem que está sendo escrita: cada um sobe assim que é escolhido (fotos já sem
/// metadados), e a mensagem sai quando todos terminaram. Tirar um da lista cancela o envio ou
/// apaga do servidor; sair da conversa apaga os que não foram usados.
/// </summary>
public sealed class ChatUploads(
    Func<string, byte[], CancellationToken, Task<ApiResult<AttachmentInfo>>> upload,
    Func<Guid, Task> discard) : IAsyncDisposable
{
    private readonly List<PendingUpload> _items = [];

    public event Action? Changed;

    public IReadOnlyList<PendingUpload> Items => _items;

    /// <summary>O maior arquivo aceito pelo plano (o servidor diz; até lá, o do Plus).</summary>
    public long MaxFileSize { get; set; } = 25L * 1024 * 1024;

    public bool Busy => _items.Any(i => i.State == UploadState.Sending);

    public IReadOnlyList<Guid> ReadyIds => [.. _items.Where(i => i.State == UploadState.Ready).Select(i => i.Uploaded!.Id)];

    public bool HasFailures => _items.Any(i => i.State == UploadState.Failed);

    public static AttachmentKind Guess(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" => AttachmentKind.Image,
        ".webm" or ".ogg" or ".opus" or ".mp3" or ".m4a" or ".wav" => AttachmentKind.Audio,
        _ => AttachmentKind.File,
    };

    /// <summary>Arquivos do computador. Devolve o aviso quando algum não pôde entrar.</summary>
    public string? AddFiles(IEnumerable<string> paths)
    {
        string? warning = null;
        foreach (var path in paths)
        {
            if (_items.Count >= AttachmentLimits.MaxPerMessage)
            {
                return $"No máximo {AttachmentLimits.MaxPerMessage} anexos por mensagem.";
            }
            var name = AttachmentLimits.CleanFileName(Path.GetFileName(path));
            long size;
            try
            {
                size = new FileInfo(path).Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                warning = $"Não foi possível ler {name}.";
                continue;
            }
            if (size > MaxFileSize)
            {
                warning = $"{name} passa de {Size(MaxFileSize)}, o máximo do seu plano.";
                continue;
            }
            if (size == 0)
            {
                warning = $"{name} está vazio.";
                continue;
            }
            Start(new PendingUpload(name, size, Guess(name)), async () => await File.ReadAllBytesAsync(path));
        }
        return warning;
    }

    /// <summary>Conteúdo já na memória (mensagem de voz).</summary>
    public string? AddBytes(string name, byte[] content, AttachmentKind kind)
    {
        if (_items.Count >= AttachmentLimits.MaxPerMessage)
        {
            return $"No máximo {AttachmentLimits.MaxPerMessage} anexos por mensagem.";
        }
        if (content.LongLength > MaxFileSize)
        {
            return $"A gravação passa de {Size(MaxFileSize)}.";
        }
        Start(new PendingUpload(name, content.LongLength, kind), () => Task.FromResult(content));
        return null;
    }

    private void Start(PendingUpload item, Func<Task<byte[]>> read)
    {
        _items.Add(item);
        Changed?.Invoke();
        _ = Task.Run(async () =>
        {
            try
            {
                var content = await read();
                if (item.Kind == AttachmentKind.Image && ImagePrivacy.Clean(content) is { } clean)
                {
                    content = clean;
                    item.Size = clean.LongLength;
                }
                var result = await upload(item.Name, content, item.Cancel.Token);
                if (item.Cancel.IsCancellationRequested)
                {
                    if (result.Value is { } orphan)
                    {
                        await discard(orphan.Id);
                    }
                    return;
                }
                item.Uploaded = result.Value;
                item.Error = result.Error;
                item.State = result.Value is null ? UploadState.Failed : UploadState.Ready;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                item.Error = "Não foi possível ler o arquivo.";
                item.State = UploadState.Failed;
            }
            Changed?.Invoke();
        });
    }

    public async Task RemoveAsync(PendingUpload item)
    {
        if (!_items.Remove(item))
        {
            return;
        }
        Changed?.Invoke();
        await item.Cancel.CancelAsync();
        if (item.Uploaded is { } uploaded)
        {
            await discard(uploaded.Id);
        }
    }

    /// <summary>Depois de enviar a mensagem: os anexos agora são dela.</summary>
    public void Sent()
    {
        _items.RemoveAll(i => i.State == UploadState.Ready);
        Changed?.Invoke();
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} bytes",
    };

    public async ValueTask DisposeAsync()
    {
        foreach (var item in _items.ToList())
        {
            await RemoveAsync(item);
        }
    }
}
