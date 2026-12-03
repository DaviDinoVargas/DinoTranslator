using DinoTranslator.Desktop.Services;
using DinoTranslator.Desktop.Services.Plus;
using DinoTranslator.Desktop.Services.Translation;
using DinoTranslator.Shared;
using Microsoft.JSInterop;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Ditado no chat: a fala vira texto na caixa de mensagem, sem tradutor carregado.</summary>
public sealed class ChatDictationTests
{
    [Fact]
    public async Task Fala_vira_texto_e_a_ultima_frase_entra_ao_parar()
    {
        var engine = new FakeEngine();
        var module = new FakeModule();
        await using var dictation = new ChatDictation(() => engine, new FakeJs(module), new ImmediateDispatcher(), TimeProvider.System);

        await dictation.StartAsync(Languages.PortugueseBrazil, ["Rosa"]);
        dictation.OnDictationAudio(new byte[3200]);
        engine.Stream.Emit(new SpeechUpdate(0, 0, "Oi", null, Final: false));
        var partial = dictation.Text;
        engine.Stream.Emit(new SpeechUpdate(0, 1, "Oi, Rosa, tudo bem?", null, Final: true));
        engine.Stream.Emit(new SpeechUpdate(1, 0, "Vamos", null, Final: false));
        // Ao receber o silêncio que fecha a frase, o "motor" devolve a versão final dela.
        engine.Stream.OnSilence = () => engine.Stream.Emit(new SpeechUpdate(1, 1, "Vamos sair hoje?", null, Final: true));
        await dictation.StopAsync();

        // Origem igual ao destino: o motor só reconhece, nenhum tradutor é carregado.
        Assert.Equal(Languages.PortugueseBrazil, engine.Options!.SourceLanguage);
        Assert.Equal(Languages.PortugueseBrazil, engine.Options.TargetLanguage);
        Assert.Equal(["Rosa"], engine.Options.Phrases);
        Assert.Equal("Oi", partial);
        Assert.Equal("Oi, Rosa, tudo bem? Vamos sair hoje?", dictation.Text);
        Assert.Equal(DictationState.Off, dictation.State);
        Assert.Equal(["start", "stop"], module.Calls);
        Assert.True(engine.Stream.Disposed);
        Assert.Equal(3200, engine.Stream.Written[0]);
    }

    [Fact]
    public async Task Sem_reconhecimento_no_computador_explica_e_nao_liga_o_microfone()
    {
        var module = new FakeModule();
        await using var dictation = new ChatDictation(() => null, new FakeJs(module), new ImmediateDispatcher(), TimeProvider.System);

        await dictation.StartAsync(Languages.PortugueseBrazil, []);

        Assert.Equal(DictationState.Off, dictation.State);
        Assert.Contains("Ajustes › Tradução", dictation.Problem);
        Assert.Empty(module.Calls);
    }

    [Fact]
    public async Task Microfone_recusado_avisa_e_fecha_o_reconhecimento()
    {
        var engine = new FakeEngine();
        var module = new FakeModule { FailStart = true };
        await using var dictation = new ChatDictation(() => engine, new FakeJs(module), new ImmediateDispatcher(), TimeProvider.System);

        await dictation.StartAsync(Languages.PortugueseBrazil, []);

        Assert.Equal(DictationState.Off, dictation.State);
        Assert.Contains("microfone", dictation.Problem);
        Assert.True(engine.Stream.Disposed);
    }

    [Fact]
    public async Task Audio_so_chega_ao_motor_enquanto_ouve()
    {
        var engine = new FakeEngine();
        await using var dictation = new ChatDictation(() => engine, new FakeJs(new FakeModule()), new ImmediateDispatcher(), TimeProvider.System);

        await dictation.StartAsync(Languages.PortugueseBrazil, []);
        await dictation.StopAsync();
        dictation.OnDictationAudio(new byte[3200]);

        // Só o silêncio de fechar a frase (1,5 s em 16 kHz, 16 bits).
        Assert.Equal([48000], engine.Stream.Written);
    }

    private sealed class FakeEngine : ISpeechTranslationEngine
    {
        public FakeStream Stream { get; } = new();

        public SpeechStreamOptions? Options { get; private set; }

        public Task<ISpeechTranslationStream> StartAsync(SpeechStreamOptions options, CancellationToken cancellationToken)
        {
            Options = options;
            return Task.FromResult<ISpeechTranslationStream>(Stream);
        }
    }

    private sealed class FakeStream : ISpeechTranslationStream
    {
        public event Action<SpeechUpdate>? Updated;

        public event Action<string>? Failed
        {
            add { }
            remove { }
        }

        public List<int> Written { get; } = [];

        public Action? OnSilence { get; set; }

        public bool Disposed { get; private set; }

        public void Emit(SpeechUpdate update) => Updated?.Invoke(update);

        public void Write(byte[] pcm)
        {
            Written.Add(pcm.Length);
            if (pcm.All(b => b == 0) && pcm.Length > 3200)
            {
                OnSilence?.Invoke();
            }
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeJs(FakeModule module) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult((TValue)(object)module);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);
    }

    private sealed class FakeModule : IJSObjectReference
    {
        public List<string> Calls { get; } = [];

        public bool FailStart { get; init; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (FailStart && identifier == "start")
            {
                throw new JSException("NotAllowedError: Permission denied");
            }
            Calls.Add(identifier);
            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
