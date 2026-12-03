using System.IO;
using Microsoft.Web.WebView2.Core;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>
/// Entrega fotos e áudios do chat para a interface num endereço só do app
/// (https://anexos.invalid/&lt;id&gt;): o app baixa com o token da sessão e responde direto, sem o
/// token aparecer em URL e sem o WebView falar com o servidor. ".invalid" nunca existe na
/// internet, então nada sai daqui se a resposta faltar.
/// </summary>
public sealed class AttachmentResources
{
    public const string Origin = "https://anexos.invalid/";

    /// <summary>Guarda as recentes para rolar o chat sem baixar de novo.</summary>
    private const long CacheBytes = 64L * 1024 * 1024;
    private const long CacheItemBytes = 8L * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly LinkedList<(Guid Id, AttachmentData Data)> _recent = [];
    private readonly PlusApi _api;
    private long _cached;

    public AttachmentResources(PlusApi api, PlusState state)
    {
        _api = api;
        state.SessionEnded += Clear;
    }

    private const string AvatarPrefix = Origin + "avatar/";

    public static string Url(Guid id) => Origin + id.ToString("N");

    /// <summary>Foto de conta (o id muda a cada troca, então pode ficar guardada).</summary>
    public static string AvatarUrl(Guid avatarId) => AvatarPrefix + avatarId.ToString("N");

    /// <summary>O id do anexo, só para endereços exatamente no formato que o app gera.</summary>
    public static bool TryParse(string uri, out Guid id) => TryParse(uri, out id, out var avatar) && !avatar;

    /// <summary>O id e se é foto de conta, só para endereços exatamente no formato que o app gera.</summary>
    public static bool TryParse(string uri, out Guid id, out bool avatar)
    {
        id = Guid.Empty;
        avatar = uri.StartsWith(AvatarPrefix, StringComparison.Ordinal);
        var prefix = avatar ? AvatarPrefix : Origin;
        return uri.StartsWith(prefix, StringComparison.Ordinal)
            && uri.Length == prefix.Length + 32
            && Guid.TryParseExact(uri.AsSpan(prefix.Length), "N", out id);
    }

    public void Attach(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += async (_, e) =>
        {
            if (!e.Request.Uri.StartsWith(Origin, StringComparison.Ordinal))
            {
                return;
            }
            if (e.Request.Method != "GET" || !TryParse(e.Request.Uri, out var id, out var avatar))
            {
                e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
                return;
            }
            // Complete() uma vez só: o Dispose do adiamento chamaria de novo e derrubaria o app.
            var deferral = e.GetDeferral();
            try
            {
                var data = await GetAsync(id, avatar);
                e.Response = data is null
                    ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty)
                    : core.Environment.CreateWebResourceResponse(new MemoryStream(data.Content, writable: false), 200, "OK",
                        $"Content-Type: {data.ContentType}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Evento assíncrono: uma exceção aqui derrubaria o app. Sem o anexo, fica o espaço vazio.
                System.Diagnostics.Debug.WriteLine($"Anexo {id}: {ex}");
            }
            finally
            {
                deferral.Complete();
            }
        };
    }

    public async Task<AttachmentData?> GetAsync(Guid id, bool avatar = false)
    {
        lock (_lock)
        {
            for (var node = _recent.First; node is not null; node = node.Next)
            {
                if (node.Value.Id == id)
                {
                    _recent.Remove(node);
                    _recent.AddFirst(node);
                    return node.Value.Data;
                }
            }
        }
        var result = avatar ? await _api.AvatarAsync(id) : await _api.DownloadAsync(id);
        if (result.Value is not { } data)
        {
            return null;
        }
        if (data.Content.LongLength <= CacheItemBytes)
        {
            lock (_lock)
            {
                _recent.AddFirst((id, data));
                _cached += data.Content.LongLength;
                while (_cached > CacheBytes && _recent.Last is { } last)
                {
                    _cached -= last.Value.Data.Content.LongLength;
                    _recent.RemoveLast();
                }
            }
        }
        return data;
    }

    /// <summary>Ao sair da conta: nada de fotos da conta anterior na memória.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _recent.Clear();
            _cached = 0;
        }
    }
}
