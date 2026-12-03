using DinoTranslator.Desktop.Services.Translation;
using DinoTranslator.Desktop.Services.Translation.Local;
using Microsoft.JSInterop;

namespace DinoTranslator.Desktop.Services.Plus;

public enum DictationState
{
    Off,

    /// <summary>Carregando o reconhecimento de fala (a primeira vez demora mais).</summary>
    Preparing,

    Listening,

    /// <summary>Parou de ouvir; a última frase ainda está sendo reconhecida.</summary>
    Finishing,
}

/// <summary>
/// Ditado no chat: a fala vira texto neste computador (Whisper, só o reconhecimento) e entra na
/// caixa de mensagem. A mensagem segue no idioma de quem escreve e cada leitor recebe traduzida,
/// como qualquer outra. O áudio não sai do computador.
/// </summary>
public sealed class ChatDictation(Func<ISpeechTranslationEngine?> engine, IJSRuntime js, IUiDispatcher ui, TimeProvider time) : IAsyncDisposable
{
    /// <summary>Quanto esperar pela última frase depois de parar.</summary>
    public static readonly TimeSpan FinishTimeout = TimeSpan.FromSeconds(4);

    /// <summary>Silêncio que fecha a frase em andamento (mais que a maior pausa configurável).</summary>
    private static readonly byte[] ClosingSilence = new byte[SpeechSegmenter.SampleRate * 2 * 3 / 2];

    /// <summary>Tempo para o segmentador mandar adiante a frase que estava aberta.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    private readonly SortedDictionary<int, string> _finals = [];
    private (int Segment, string Text)? _partial;
    private ISpeechTranslationStream? _stream;
    private IJSObjectReference? _module;
    private DotNetObjectReference<ChatDictation>? _self;
    private int _session;

    public event Action? Changed;

    public DictationState State { get; private set; }

    public string? Problem { get; private set; }

    /// <summary>O que foi ditado desta vez: as frases fechadas e a que ainda está saindo.</summary>
    public string Text => string.Join(' ', _finals.Values.Append(_partial?.Text).Where(t => !string.IsNullOrWhiteSpace(t)));

    /// <summary>Começa a ouvir no idioma de quem escreve, com o glossário como dica.</summary>
    public async Task StartAsync(string language, IReadOnlyList<string> phrases)
    {
        if (State != DictationState.Off)
        {
            return;
        }
        Problem = null;
        if (engine() is not { } speech)
        {
            Problem = "O ditado usa o reconhecimento de fala deste computador: configure a tradução local em Ajustes › Tradução.";
            Notify();
            return;
        }
        _finals.Clear();
        _partial = null;
        var session = ++_session;
        State = DictationState.Preparing;
        Notify();
        try
        {
            // Origem igual ao destino: só o reconhecimento é carregado, nenhum tradutor.
            var stream = await speech.StartAsync(new SpeechStreamOptions(language, language, phrases), CancellationToken.None);
            if (session != _session || State != DictationState.Preparing)
            {
                await stream.DisposeAsync();
                return;
            }
            _stream = stream;
            stream.Updated += update => _ = ui.InvokeAsync(() => OnUpdate(session, update));
            stream.Failed += message => _ = ui.InvokeAsync(() =>
            {
                if (session == _session && State != DictationState.Off)
                {
                    Problem = message;
                    _ = StopAsync();
                }
            });
            _module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/dictation.js");
            _self ??= DotNetObjectReference.Create(this);
            await _module.InvokeVoidAsync("start", _self);
            State = DictationState.Listening;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problem = ex is JSException
                ? "Não foi possível ligar o microfone para o ditado. Confira em Câmera, áudio e ruído."
                : "O reconhecimento de fala não abriu neste computador agora.";
            await CloseAsync();
        }
        Notify();
    }

    [JSInvokable]
    public void OnDictationAudio(byte[] pcm)
    {
        if (State == DictationState.Listening)
        {
            _stream?.Write(pcm);
        }
    }

    /// <summary>Para de ouvir; a frase em andamento ainda é reconhecida (até 4 s) e entra no texto.</summary>
    public async Task StopAsync()
    {
        if (State is DictationState.Off or DictationState.Finishing)
        {
            return;
        }
        var listening = State == DictationState.Listening;
        State = DictationState.Finishing;
        Notify();
        await StopMicrophoneAsync();
        if (listening && _stream is { } stream)
        {
            stream.Write(ClosingSilence);
            var deadline = time.GetUtcNow() + FinishTimeout;
            await Task.Delay(Settle, time);
            while (_partial is not null && time.GetUtcNow() < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), time);
            }
        }
        await CloseAsync();
        Notify();
    }

    private void OnUpdate(int session, SpeechUpdate update)
    {
        if (session != _session || State == DictationState.Off)
        {
            return;
        }
        var text = LiveTranslation.Clean(update.SourceText);
        if (update.Final)
        {
            if (text.Length > 0)
            {
                _finals[update.Segment] = text;
            }
            if (_partial?.Segment == update.Segment)
            {
                _partial = null;
            }
        }
        else
        {
            _partial = (update.Segment, text);
        }
        Notify();
    }

    private async Task StopMicrophoneAsync()
    {
        if (_module is null)
        {
            return;
        }
        try
        {
            await _module.InvokeVoidAsync("stop");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // A janela fechou ou o microfone já tinha parado.
        }
    }

    private async Task CloseAsync()
    {
        _session++;
        _partial = null;
        State = DictationState.Off;
        if (_stream is { } stream)
        {
            _stream = null;
            await stream.DisposeAsync();
        }
    }

    private void Notify() => Changed?.Invoke();

    public async ValueTask DisposeAsync()
    {
        await StopMicrophoneAsync();
        await CloseAsync();
        if (_module is not null)
        {
            try
            {
                await _module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // A janela já fechou.
            }
        }
        _self?.Dispose();
    }
}
