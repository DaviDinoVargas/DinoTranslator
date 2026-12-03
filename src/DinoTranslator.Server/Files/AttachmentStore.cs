namespace DinoTranslator.Server.Files;

public sealed class StorageOptions
{
    /// <summary>Pasta dos arquivos (no Docker, um volume compartilhado pelas réplicas da API).</summary>
    public string Path { get; set; } = "dados/anexos";

    public long PlusQuotaBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    public long ProQuotaBytes { get; set; } = 20L * 1024 * 1024 * 1024;

    public long PlusMaxFileBytes { get; set; } = 25L * 1024 * 1024;

    public long ProMaxFileBytes { get; set; } = 100L * 1024 * 1024;
}

/// <summary>
/// Os arquivos no disco, um por anexo, com o id como nome (nunca o nome que a pessoa deu). O envio
/// vai primeiro para um arquivo temporário e só ganha o nome final quando termina.
/// </summary>
public sealed class AttachmentStore
{
    private const string TempSuffix = ".parcial";

    public AttachmentStore(StorageOptions options, IHostEnvironment environment)
    {
        Root = System.IO.Path.GetFullPath(options.Path, environment.ContentRootPath);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathOf(Guid id)
    {
        var name = id.ToString("N");
        return System.IO.Path.Combine(Root, name[..2], name);
    }

    /// <summary>Fotos de conta, numa pasta à parte (a limpeza dos anexos não passa por ela).</summary>
    public string AvatarPath(Guid avatarId) => System.IO.Path.Combine(Root, "avatares", avatarId.ToString("N"));

    public (string Path, FileStream Stream) CreateTemp()
    {
        var path = System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N") + TempSuffix);
        return (path, new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous));
    }

    public void Commit(string tempPath, Guid id)
    {
        var path = PathOf(id);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.Move(tempPath, path);
    }

    public FileStream? OpenRead(Guid id)
    {
        try
        {
            return new FileStream(PathOf(id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public void Delete(Guid id) => DeleteFile(PathOf(id));

    public static void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Em uso agora (alguém baixando): a limpeza tenta de novo depois.
        }
    }

    /// <summary>Fotos de conta mais antigas que o limite (id e caminho).</summary>
    public List<(Guid Id, string Path)> AvatarsOlderThan(DateTime limitUtc)
    {
        var folder = new DirectoryInfo(System.IO.Path.Combine(Root, "avatares"));
        return !folder.Exists ? [] : [.. folder.EnumerateFiles()
            .Where(f => f.LastWriteTimeUtc < limitUtc && Guid.TryParseExact(f.Name, "N", out _))
            .Select(f => (Guid.ParseExact(f.Name, "N"), f.FullName))];
    }

    /// <summary>Arquivos guardados (id e data) e temporários largados, mais antigos que o limite.</summary>
    public (List<(Guid Id, string Path)> Stored, List<string> Abandoned) OlderThan(DateTime limitUtc)
    {
        var stored = new List<(Guid, string)>();
        var abandoned = new List<string>();
        foreach (var file in new DirectoryInfo(Root).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (file.Directory?.Name == "avatares")
            {
                continue;
            }
            if (file.LastWriteTimeUtc >= limitUtc)
            {
                continue;
            }
            if (file.Name.EndsWith(TempSuffix, StringComparison.Ordinal))
            {
                abandoned.Add(file.FullName);
            }
            else if (Guid.TryParseExact(file.Name, "N", out var id))
            {
                stored.Add((id, file.FullName));
            }
        }
        return (stored, abandoned);
    }
}
