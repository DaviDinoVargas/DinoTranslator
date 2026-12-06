using System.Collections.Concurrent;
using System.Threading.Channels;
using DinoTranslator.Desktop.Services.Translation;
using DinoTranslator.Shared;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>
/// Traduz as mensagens do chat da versão paga para o idioma de quem lê, neste computador, com o
/// motor configurado. Uma por vez, numa fila, sem travar a tela; o resultado fica guardado
/// enquanto o app está aberto. No Pro, com a assistente pronta, as mensagens recentes vão para a assistente (com o
/// contexto da conversa); se ela falhar, a mesma mensagem sai do motor local.
/// </summary>
public sealed class MessageTranslator : IAsyncDisposable
{
    private readonly SpeechEngineFactory _engines;
    private readonly TranslationSettingsStore _settings;
    private readonly ConcurrentDictionary<string, string> _done = new();
    private readonly ConcurrentDictionary<string, byte> _queued = new();
    private readonly ConcurrentDictionary<string, byte> _byAssistant = new();
    private readonly Channel<Job> _queue =
        Channel.CreateBounded<Job>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly AssistantClient? _assistant;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;

    private sealed record Job(string Key, string Text, string Source, string Target, Glossary Glossary, Guid? AssistantChannel, long MessageId);

    public MessageTranslator(SpeechEngineFactory engines, TranslationSettingsStore settings, AssistantClient? assistant = null)
    {
        _engines = engines;
        _settings = settings;
        _assistant = assistant;
        _worker = Task.Run(WorkAsync);
    }

    /// <summary>Uma tradução ficou pronta (o app redesenha o chat).</summary>
    public event Action? Translated;

    /// <summary>Só motores com licença comercial (a versão Plus é paga): sem o MarianMT, nada de NLLB.</summary>
    public bool Available => _engines.CreateForPlus(_settings.Current) is not null;

    public string? Problem => _engines.PlusTranslationProblem(_settings.Current);

    /// <summary>
    /// A tradução, se já estiver pronta; senão, pede e devolve null. O glossário entra na chave:
    /// mudou o glossário, a mensagem é traduzida de novo.
    /// </summary>
    public string? Get(long messageId, DateTimeOffset? editedAt, string text, string source, string target, Glossary? glossary = null) =>
        Lookup(messageId, editedAt, text, source, target, glossary).Text;

    /// <summary>
    /// Como <see cref="Get"/>, dizendo se a tradução veio da assistente. Com <paramref name="assistantChannel"/>
    /// (Pro, conversa com a assistente ligada, mensagem recente) e a assistente pronta, pede à assistente; enquanto ela não
    /// responde, mostra a tradução local se já houver.
    /// </summary>
    public (string? Text, bool Assistant) Lookup(long messageId, DateTimeOffset? editedAt, string text, string source, string target, Glossary? glossary = null, Guid? assistantChannel = null)
    {
        if (source == target || string.IsNullOrWhiteSpace(text) || !Languages.IsSupported(source) || !Languages.IsSupported(target))
        {
            return (null, false);
        }
        glossary ??= Glossary.Empty;
        var local = $"{messageId}:{editedAt?.UtcTicks ?? 0}:{target}:{glossary.Key}";
        var useAssistant = assistantChannel is not null && messageId > 0 && _assistant is { Ready: true };
        var key = useAssistant ? local + ":assistente" : local;
        if (_done.TryGetValue(key, out var translated))
        {
            return (translated, _byAssistant.ContainsKey(key));
        }
        if ((useAssistant || Available) && _queued.TryAdd(key, 0))
        {
            _queue.Writer.TryWrite(new Job(key, text, source, target, glossary, useAssistant ? assistantChannel : null, messageId));
        }
        return useAssistant && _done.TryGetValue(local, out var meanwhile) ? (meanwhile, false) : (null, false);
    }

    /// <summary>Traduz um texto avulso (a própria mensagem antes de mandar, por exemplo).</summary>
    public async Task<string?> TranslateAsync(string text, string source, string target, CancellationToken cancellationToken, Glossary? glossary = null)
    {
        if (_engines.CreateForPlus(_settings.Current) is not { CanTranslateText: true } engine)
        {
            return null;
        }
        if (glossary is not { IsEmpty: false })
        {
            return await engine.TranslateTextAsync(text, source, target, cancellationToken);
        }
        return await glossary.TranslateAsync(text, target,
            async part => await engine.TranslateTextAsync(part, source, target, cancellationToken) ?? string.Empty);
    }

    private async Task WorkAsync()
    {
        await foreach (var (key, text, source, target, glossary, assistantChannel, messageId) in _queue.Reader.ReadAllAsync(_stop.Token))
        {
            try
            {
                // A assistente primeiro (com o contexto da conversa); se ela não der, o motor local.
                if (assistantChannel is { } channel && _assistant is not null && await _assistant.TranslateAsync(channel, messageId, target) is { Length: > 0 } byAssistant)
                {
                    _byAssistant[key] = 0;
                    _done[key] = byAssistant.Trim();
                    Translated?.Invoke();
                }
                else if (await TranslateAsync(text, source, target, _stop.Token, glossary) is { Length: > 0 } result)
                {
                    _done[key] = LiveTranslation.Clean(result);
                    Translated?.Invoke();
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Motor indisponível agora: a mensagem fica só no original e pode ser pedida de novo.
                _queued.TryRemove(key, out _);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try
        {
            await _worker;
        }
        catch (OperationCanceledException)
        {
        }
        _stop.Dispose();
    }
}
