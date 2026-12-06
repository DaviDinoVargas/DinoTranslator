using System.Net;
using DinoTranslator.Shared.Assistant;
using DinoTranslator.Shared.Auth;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>
/// A assistente do Pro no app: sabe se ela está pronta (Pro, servidor com a assistente, aceite, créditos) e faz os
/// pedidos. Quando o servidor diz que acabou o crédito ou o limite, ou que a assistente não respondeu, ela
/// fica em pausa por um tempo e o chat segue com a tradução local, sem insistir.
/// </summary>
public sealed class AssistantClient(PlusApi api, AuthClient auth, TimeProvider time)
{
    /// <summary>Quanto tempo o estado vale antes de buscar de novo.</summary>
    public static readonly TimeSpan StatusLifetime = TimeSpan.FromMinutes(10);

    /// <summary>Pausa depois de crédito/limite acabado ou de a assistente não responder.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);

    /// <summary>Só as mensagens recentes são traduzidas pela assistente; o histórico antigo usa a local.</summary>
    public static readonly TimeSpan RecentMessages = TimeSpan.FromHours(24);

    private readonly object _gate = new();
    private AssistantStatus? _status;
    private Guid? _statusOwner;
    private DateTimeOffset _fetchedAt;
    private DateTimeOffset _pausedUntil;
    private Task? _refreshing;

    public event Action? Changed;

    /// <summary>O estado da assistente para a conta aberta (null = ainda não buscado).</summary>
    public AssistantStatus? Status => auth.CurrentUser?.Id == _statusOwner ? _status : null;

    /// <summary>A conta aberta é Pro (o servidor confere de novo a cada pedido).</summary>
    public bool Pro => auth.CurrentUser is { Plan: AccountPlan.Pro } me && (me.PlanExpiresAt is not { } until || until > time.GetUtcNow());

    /// <summary>Pode pedir à assistente agora (sem buscar nada): Pro, aceite, crédito e sem pausa.</summary>
    public bool Ready
    {
        get
        {
            EnsureFresh();
            return Pro && Status is { Available: true, Pro: true, Consented: true, CreditsLeft: > 0 } && time.GetUtcNow() >= _pausedUntil;
        }
    }

    /// <summary>Por que a assistente está em pausa agora (para o aviso no chat), ou null.</summary>
    public string? PauseReason { get; private set; }

    /// <summary>A tela da assistente mudou o aceite: guarda o estado novo.</summary>
    public void Update(AssistantStatus status)
    {
        lock (_gate)
        {
            _status = status;
            _statusOwner = auth.CurrentUser?.Id;
            _fetchedAt = time.GetUtcNow();
            _pausedUntil = default;
            PauseReason = null;
        }
        Changed?.Invoke();
    }

    /// <summary>Busca o estado de novo, se for Pro e o guardado estiver velho (sem esperar).</summary>
    public void EnsureFresh()
    {
        if (!Pro)
        {
            return;
        }
        lock (_gate)
        {
            if (_refreshing is not null || (Status is not null && time.GetUtcNow() - _fetchedAt < StatusLifetime))
            {
                return;
            }
            _refreshing = RefreshAsync();
        }
    }

    public async Task RefreshAsync()
    {
        try
        {
            var owner = auth.CurrentUser?.Id;
            var result = await api.AssistantStatusAsync();
            lock (_gate)
            {
                if (result.Value is { } status && owner == auth.CurrentUser?.Id)
                {
                    _status = status;
                    _statusOwner = owner;
                }
                // Mesmo com erro, espera o tempo do estado antes de tentar de novo.
                _fetchedAt = time.GetUtcNow();
            }
        }
        finally
        {
            lock (_gate)
            {
                _refreshing = null;
            }
            Changed?.Invoke();
        }
    }

    /// <summary>Se a mensagem é recente o bastante para ir à assistente.</summary>
    public bool IsRecent(DateTimeOffset createdAt) => time.GetUtcNow() - createdAt <= RecentMessages;

    public async Task<string?> TranslateAsync(Guid channelId, long messageId, string target)
    {
        var result = await api.AssistantTranslateAsync(new AssistantTranslateRequest(channelId, messageId, target));
        Note(result.Status, result.Error);
        return result.Value?.Text;
    }

    public async Task<ApiResult<AssistantCorrection>> CorrectAsync(Guid channelId, string text, string language) =>
        Noted(await api.AssistantCorrectAsync(new AssistantCorrectRequest(channelId, text, language)));

    public async Task<ApiResult<AssistantExplanation>> ExplainAsync(Guid channelId, long messageId, string language) =>
        Noted(await api.AssistantExplainAsync(new AssistantExplainRequest(channelId, messageId, language)));

    public async Task<ApiResult<AssistantSuggestions>> SuggestAsync(Guid channelId, string language) =>
        Noted(await api.AssistantSuggestAsync(new AssistantSuggestRequest(channelId, language)));

    private ApiResult<T> Noted<T>(ApiResult<T> result)
    {
        Note(result.Status, result.Error);
        return result;
    }

    /// <summary>Respostas que põem a assistente em pausa (as outras valem só para aquele pedido).</summary>
    public static bool Pauses(HttpStatusCode status) =>
        status is HttpStatusCode.PaymentRequired or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.Forbidden or HttpStatusCode.GatewayTimeout or HttpStatusCode.BadGateway or HttpStatusCode.RequestTimeout;

    /// <summary>
    /// Crédito ou limite acabado (402/429), assistente fora (503) ou aceite/plano que mudou (403): pausa e
    /// busca o estado de novo depois. Recusa de um pedido só (422) ou conversa inválida não pausam.
    /// </summary>
    private void Note(HttpStatusCode status, string? error)
    {
        if (error is not null && Pauses(status))
        {
            lock (_gate)
            {
                _pausedUntil = time.GetUtcNow() + Pause;
                _fetchedAt = default;
                PauseReason = error;
            }
            Changed?.Invoke();
        }
    }
}
