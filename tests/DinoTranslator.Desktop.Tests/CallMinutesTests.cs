using System.IO;
using System.Net.Http;
using DinoTranslator.Desktop.Services;
using DinoTranslator.Desktop.Services.Translation;
using DinoTranslator.Desktop.Services.Translation.Local;
using DinoTranslator.Shared;
using DinoTranslator.Shared.Call;
using Microsoft.Extensions.Time.Testing;
using Microsoft.JSInterop;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Ata da chamada: guardada cifrada neste computador, só com o que foi dito com ela ligada.</summary>
public sealed class CallMinutesTests : IDisposable
{
    private static readonly Profile Dino = new("Dino", Languages.PortugueseBrazil, Gender.Male, Formality.Informal, "America/Sao_Paulo");
    private static readonly Profile Anna = new("Anna", Languages.Russian, Gender.Female, Formality.Informal, "Europe/Moscow");
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 13, 15, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"dinotranslator-atas-{Guid.NewGuid():N}");
    private readonly FakeTimeProvider _time = new(Start);

    public CallMinutesTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static CallMinutes Sample(string id) => new(id, Start, Start.AddMinutes(27), "Dino", "Anna",
    [
        new MinutesLine(Start.AddSeconds(3), "Dino", Languages.PortugueseBrazil, "Oi, tudo bem?", Languages.Russian, "Привет, как дела?", Written: false),
        new MinutesLine(Start.AddSeconds(7), "Anna", Languages.Russian, "Всё хорошо.", Languages.PortugueseBrazil, "Tudo bem.", Written: true),
    ]);

    [Fact]
    public void Guarda_cifrada_lista_abre_e_apaga()
    {
        var store = new CallMinutesStore(Path.Combine(_folder, "atas"));
        var older = Sample(CallMinutesStore.NewId(Start));
        var newer = Sample(CallMinutesStore.NewId(Start.AddHours(1))) with { Peer = "Bruna" };

        store.Save(older);
        store.Save(newer);
        var raw = File.ReadAllBytes(Path.Combine(_folder, "atas", older.Id + ".ata"));

        Assert.Equal(["Bruna", "Anna"], store.List().Select(m => m.Peer));
        Assert.Equal(2, store.Count);
        Assert.Equal(older.Lines, store.Load(older.Id)!.Lines);
        // No disco não há texto da conversa: só o que a chave do Windows da pessoa abre.
        Assert.DoesNotContain("tudo bem", System.Text.Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain("Anna", System.Text.Encoding.UTF8.GetString(raw));
        Assert.True(store.Delete(older.Id));
        Assert.Null(store.Load(older.Id));
        Assert.Equal(["Bruna"], store.List().Select(m => m.Peer));
    }

    [Fact]
    public void Id_fora_do_formato_nao_chega_ao_disco()
    {
        var store = new CallMinutesStore(Path.Combine(_folder, "atas"));

        Assert.Null(store.Load(@"..\..\perfil"));
        Assert.False(store.Delete("../session"));
        Assert.Throws<ArgumentException>(() => store.Save(Sample("../fora")));
        Assert.Matches("^[0-9]{8}-[0-9]{6}-[0-9a-f]{6}$", CallMinutesStore.NewId(Start));
    }

    [Fact]
    public void Texto_exportado_tem_quem_quando_original_e_traducao()
    {
        var text = CallMinutesStore.ToText(Sample(CallMinutesStore.NewId(Start)), zone: TimeZoneInfo.Utc);

        Assert.Equal(
            """
            Ata da chamada: Dino e Anna
            3 de dezembro de 2026, 13:15 – 13:42 (27 min)

            [13:15:03] Dino: Oi, tudo bem?
                → RU Привет, как дела?
            [13:15:07] Anna (escrito): Всё хорошо.
                → PT Tudo bem.

            """.ReplaceLineEndings(), text.ReplaceLineEndings());
    }

    [Fact]
    public async Task Na_chamada_so_entra_o_que_foi_dito_com_a_ata_ligada_e_o_outro_lado_e_avisado()
    {
        var store = new CallMinutesStore(Path.Combine(_folder, "atas"));
        var (host, hostModule) = Session(Dino, store);
        var (guest, _) = Session(Anna, store: null);
        await host.AcceptAnswerAsync(await guest.AcceptInviteAsync(await host.CreateInviteAsync()));
        await host.OnChannelOpen();

        Final(host, "s1", "Antes da ata");
        _time.Advance(TimeSpan.FromSeconds(5));
        await host.SetMinutesAsync(true);
        _time.Advance(TimeSpan.FromSeconds(5));
        Final(host, "s2", "Com a ata ligada");
        var sent = hostModule.Sent.Select(AppMessages.TryParse).OfType<MinutesMessage>().ToList();
        await guest.OnAppMessage(AppMessages.Serialize(new MinutesMessage(true)));
        await host.HangUpAsync();

        Assert.Equal([new MinutesMessage(true)], sent);
        Assert.True(guest.PeerMinutesOn);
        var saved = Assert.IsType<MinutesSummary>(host.SavedMinutes);
        var minutes = store.Load(saved.Id)!;
        Assert.Equal(["Com a ata ligada"], minutes.Lines.Select(l => l.SourceText));
        Assert.Equal("Dino", minutes.Lines[0].Speaker);
        Assert.Equal("Anna", minutes.Peer);
        Assert.False(host.MinutesOn);
    }

    [Fact]
    public async Task Sem_ligar_a_ata_nada_e_guardado()
    {
        var store = new CallMinutesStore(Path.Combine(_folder, "atas"));
        var (host, _) = Session(Dino, store);
        var (guest, _) = Session(Anna, store: null);
        await host.AcceptAnswerAsync(await guest.AcceptInviteAsync(await host.CreateInviteAsync()));
        await host.OnChannelOpen();

        Final(host, "s1", "Conversa sem ata");
        await host.HangUpAsync();

        Assert.Null(host.SavedMinutes);
        Assert.Equal(0, store.Count);
    }

#if DEBUG
    // O motor simulado só existe no build de depuração.
    [Fact]
    public async Task Mensagem_escrita_logo_no_comeco_ja_sai_traduzida_e_entra_assim_na_ata()
    {
        var store = new CallMinutesStore(Path.Combine(_folder, "atas"));
        var (host, _) = Session(Dino, store, TranslationProvider.Simulated);
        var (guest, _) = Session(Anna, store: null, TranslationProvider.Simulated);
        await host.AcceptAnswerAsync(await guest.AcceptInviteAsync(await host.CreateInviteAsync()));
        await host.OnChannelOpen();
        await host.OnAppMessage(AppMessages.Serialize(new HelloMessage(CanTranslate: true)));
        await host.SetMinutesAsync(true);

        // A mídia ainda não começou (a tradução da fala espera por ela); o texto não precisa esperar.
        await host.SendTextAsync("Anotem: reunião na sexta.");
        await host.HangUpAsync();

        var line = Assert.Single(store.Load(host.SavedMinutes!.Id)!.Lines);
        Assert.Equal("[ru-RU] Anotem: reunião na sexta.", line.TranslatedText);
        Assert.Equal(Languages.Russian, line.TargetLanguage);
        Assert.True(line.Written);
    }
#endif

    private static void Final(CallSession session, string segment, string text) =>
        session.Captions.Apply(new Caption(CaptionOwner.Me, segment, 0, Languages.PortugueseBrazil, text, Languages.Russian, $"[ru] {text}", Final: true, DateTimeOffset.MinValue));

    private (CallSession Session, FakeModule Module) Session(Profile profile, CallMinutesStore? store, TranslationProvider provider = TranslationProvider.None)
    {
        var folder = Path.Combine(_folder, profile.Name);
        Directory.CreateDirectory(folder);
        var profiles = new ProfileStore(Path.Combine(folder, "perfil.json"));
        profiles.Save(profile);
        var translation = new TranslationSettingsStore(Path.Combine(folder, "motores.dat"));
        if (provider != TranslationProvider.None)
        {
            translation.Save(new TranslationSettings(provider, null, null));
        }
        var module = new FakeModule();
        var session = new CallSession(
            new FakeJs(module),
            profiles,
            new TitleBarState(),
            translation,
            new ConnectionSettingsStore(Path.Combine(folder, "conexao.dat")),
            new SpeechEngineFactory(new ModelFolder(Path.Combine(folder, "modelos"))),
            new RendezvousRelay(new HttpClient(), null),
            new ImmediateDispatcher(),
            _time,
            minutes: store);
        return (session, module);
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

    /// <summary>call.js simulado: devolve SDPs válidas e guarda as mensagens do app enviadas.</summary>
    private sealed class FakeModule : IJSObjectReference
    {
        public List<string> Sent { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier is "sendApp" or "sendAppFlushed" && args?[0] is string message)
            {
                Sent.Add(message);
            }
            object? result = identifier switch
            {
                "createInvite" or "acceptInvite" or "localSdp" => CallCodesTests.Sdp,
                "sendApp" or "sendAppFlushed" => true,
                _ => null,
            };
            return ValueTask.FromResult((TValue)result!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
