using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>
/// Leva as preferências (tema e ajustes por conversa) aos outros aparelhos da conta Plus.
/// Quem tem mudança ainda não enviada manda a sua; senão, vale a do servidor. Preferências de
/// outra conta que usou este computador nunca sobem para a conta atual.
/// </summary>
public sealed class PreferencesSync : IDisposable
{
    private static readonly TimeSpan PushDelay = TimeSpan.FromSeconds(0.8);

    private readonly PlusState _state;
    private readonly PlusApi _api;
    private readonly PreferencesStore _store;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private ITimer? _pushTimer;

    public PreferencesSync(PlusState state, PlusApi api, PreferencesStore store, TimeProvider time)
    {
        _state = state;
        _api = api;
        _store = store;
        _time = time;
        _state.SessionStarted += OnSessionStarted;
        _state.PreferencesChanged += OnRemoteChanged;
        _store.Changed += OnLocalChanged;
    }

    private Guid? Me => _state.Plus ? _state.Me?.Id : null;

    private void OnSessionStarted() => _ = PullAsync(startup: true);

    private void OnRemoteChanged() => _ = PullAsync(startup: false);

    /// <summary>Mudança feita aqui: manda logo depois (junta várias escolhas seguidas).</summary>
    private void OnLocalChanged()
    {
        if (!_store.Pending || Me is null)
        {
            return;
        }
        lock (_lock)
        {
            _pushTimer?.Dispose();
            _pushTimer = _time.CreateTimer(_ => _ = PushAsync(), null, PushDelay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Ao entrar e quando outro aparelho avisa: decide quem vale.</summary>
    public async Task PullAsync(bool startup)
    {
        if (Me is not { } me)
        {
            return;
        }
        await _gate.WaitAsync();
        try
        {
            var remote = await _api.PreferencesAsync();
            if (remote.Value is not { } info)
            {
                return;
            }
            var mine = _store.Account is null || _store.Account == me;
            if (startup && mine && _store.Pending)
            {
                await PushLockedAsync(me);
            }
            else if (info.Preferences is { } preferences)
            {
                _store.Adopt(preferences, me);
            }
            else if (mine && !_store.Current.SameAs(UserPreferences.Default))
            {
                // A conta ainda não tem nada no servidor: as deste computador viram as dela.
                await PushLockedAsync(me);
            }
            else
            {
                _store.Adopt(UserPreferences.Default, me);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PushAsync()
    {
        if (Me is not { } me)
        {
            return;
        }
        await _gate.WaitAsync();
        try
        {
            if (_store.Pending)
            {
                await PushLockedAsync(me);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PushLockedAsync(Guid me)
    {
        var sending = _store.Current;
        if ((await _api.SetPreferencesAsync(sending)).Value is not null && ReferenceEquals(sending, _store.Current))
        {
            _store.Synced(me);
        }
    }

    public void Dispose()
    {
        _state.SessionStarted -= OnSessionStarted;
        _state.PreferencesChanged -= OnRemoteChanged;
        _store.Changed -= OnLocalChanged;
        lock (_lock)
        {
            _pushTimer?.Dispose();
        }
        _gate.Dispose();
    }
}
