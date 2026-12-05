using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>Um aviso de mensagem nova, mostrado no canto da janela (traduzido lá, como no chat).</summary>
public sealed record MessageAlert(long MessageId, Guid ChannelId, Guid? GroupId, string Author, string Where, string Text, bool Mention, string Language = "", Guid? Photo = null);

/// <summary>Os avisos na tela: no máximo três, cada um some sozinho depois de alguns segundos.</summary>
public sealed class AlertQueue(TimeProvider time) : IDisposable
{
    public const int MaxShown = 3;

    public static readonly TimeSpan ShownFor = TimeSpan.FromSeconds(8);

    private readonly Lock _lock = new();
    private readonly List<(MessageAlert Alert, ITimer Timer)> _shown = [];

    public event Action? Changed;

    public IReadOnlyList<MessageAlert> Shown
    {
        get
        {
            lock (_lock)
            {
                return [.. _shown.Select(s => s.Alert)];
            }
        }
    }

    public void Add(MessageAlert alert)
    {
        lock (_lock)
        {
            var timer = time.CreateTimer(_ => Dismiss(alert.MessageId), null, ShownFor, Timeout.InfiniteTimeSpan);
            _shown.Add((alert, timer));
            while (_shown.Count > MaxShown)
            {
                _shown[0].Timer.Dispose();
                _shown.RemoveAt(0);
            }
        }
        Changed?.Invoke();
    }

    public void Dismiss(long messageId)
    {
        lock (_lock)
        {
            if (_shown.RemoveAll(s =>
                {
                    if (s.Alert.MessageId != messageId)
                    {
                        return false;
                    }
                    s.Timer.Dispose();
                    return true;
                }) == 0)
            {
                return;
            }
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var shown in _shown)
            {
                shown.Timer.Dispose();
            }
            _shown.Clear();
        }
    }
}

/// <summary>
/// Avisos de mensagem nova da versão paga, conforme o ajuste de cada conversa: todas, só menções ou
/// nenhuma. Não avisa da conversa que está aberta na frente da pessoa; com a janela em segundo
/// plano, também pisca na barra de tarefas.
/// </summary>
public sealed class MessageAlerts : IDisposable
{
    private readonly PlusState _state;
    private readonly PreferencesStore _preferences;
    private readonly IWindowAttention _window;
    private readonly AlertQueue _queue;

    public MessageAlerts(PlusState state, PreferencesStore preferences, IWindowAttention window, TimeProvider time)
    {
        _state = state;
        _preferences = preferences;
        _window = window;
        _queue = new AlertQueue(time);
        _state.MessageArrived += OnMessage;
    }

    public event Action? Changed
    {
        add => _queue.Changed += value;
        remove => _queue.Changed -= value;
    }

    /// <summary>A conversa aberta na tela agora (o chat avisa ao abrir e ao fechar).</summary>
    public Guid? Viewing { get; set; }

    public IReadOnlyList<MessageAlert> Shown => _queue.Shown;

    /// <summary>Se a mensagem merece aviso.</summary>
    public static bool ShouldAlert(NotifyLevel level, bool mention, bool viewing, bool windowActive) => level switch
    {
        NotifyLevel.None => false,
        NotifyLevel.Mentions when !mention => false,
        _ => !(viewing && windowActive),
    };

    public void Dismiss(long messageId) => _queue.Dismiss(messageId);

    private void OnMessage(MessageInfo message)
    {
        if (!_state.Plus || message.Author.Id == _state.Me?.Id || message.Deleted)
        {
            return;
        }
        var mention = _state.MentionsMe(message);
        var level = _preferences.Current.For(message.ChannelId).Notify;
        var viewing = Viewing == message.ChannelId;
        if (!ShouldAlert(level, mention, viewing, viewing && _window.Active))
        {
            return;
        }
        var (groupId, where) = Place(message.ChannelId);
        // Só anexos: mostra os nomes (sem idioma, para não tentar traduzir).
        var (text, language) = message.Content.Length > 0 || message.Attachments is not { Count: > 0 } files
            ? (message.Content, message.Language)
            : ("📎 " + string.Join(", ", files.Select(f => f.FileName)), string.Empty);
        _queue.Add(new MessageAlert(message.Id, message.ChannelId, groupId, message.Author.DisplayName, where, text, mention, language, _state.Photo(message.Author)));
        _window.Flash();
    }

    /// <summary>Onde a mensagem foi escrita: "conversa direta" ou "Grupo · #canal".</summary>
    private (Guid? GroupId, string Where) Place(Guid channelId)
    {
        if (_state.DirectFor(channelId) is not null)
        {
            return (null, "conversa direta");
        }
        foreach (var group in _state.Groups)
        {
            if (_state.Details(group.Id)?.Channels.FirstOrDefault(c => c.Id == channelId) is { } channel)
            {
                // Canal de voz (a conversa escrita da chamada) aparece sem o "#".
                return (group.Id, channel.Kind == ChannelKind.Voice ? $"{group.Name} · {channel.Name}" : $"{group.Name} · #{channel.Name}");
            }
        }
        return (null, "conversa");
    }

    public void Dispose()
    {
        _state.MessageArrived -= OnMessage;
        _queue.Dispose();
    }
}
