using DinoTranslator.Desktop.Services.Plus;
using DinoTranslator.Shared.Social;
using Microsoft.Extensions.Time.Testing;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Ajustes por conversa e a regra dos avisos de mensagem nova.</summary>
public sealed class ConversationPreferencesTests
{
    private static readonly Guid Channel = Guid.NewGuid();

    [Fact]
    public void Ajuste_de_conversa_entra_troca_e_sai_ao_voltar_ao_padrao()
    {
        var preferences = UserPreferences.Default.With(new ConversationPreference(Channel, "en-US"));
        Assert.Equal("en-US", preferences.For(Channel).ReadIn);

        preferences = preferences.With(preferences.For(Channel) with { Notify = NotifyLevel.Mentions });
        Assert.Single(preferences.Conversations!);
        Assert.Equal(new ConversationPreference(Channel, "en-US", false, NotifyLevel.Mentions), preferences.For(Channel));

        preferences = preferences.With(new ConversationPreference(Channel));
        Assert.Null(preferences.Conversations);
        Assert.True(preferences.SameAs(UserPreferences.Default));
    }

    [Fact]
    public void Ajustes_invalidos_sao_recusados()
    {
        Assert.Equal("Idioma de leitura desconhecido.", PreferenceLimits.Validate(new UserPreferences(Conversations: [new(Channel, "xx")])));
        Assert.Equal("A mesma conversa aparece duas vezes.", PreferenceLimits.Validate(new UserPreferences(Conversations: [new(Channel, "en-US"), new(Channel, null, true)])));
        Assert.Equal("Aviso desconhecido.", PreferenceLimits.Validate(new UserPreferences(Conversations: [new(Channel, Notify: (NotifyLevel)9)])));
        Assert.Equal("Ajuste de conversa sem conversa.", PreferenceLimits.Validate(new UserPreferences(Conversations: [new(Guid.Empty, "en-US")])));
        var many = Enumerable.Range(0, PreferenceLimits.MaxConversations + 1).Select(_ => new ConversationPreference(Guid.NewGuid(), HideOriginal: true)).ToList();
        Assert.NotNull(PreferenceLimits.Validate(new UserPreferences(Conversations: many)));
        Assert.Null(PreferenceLimits.Validate(new UserPreferences(Conversations: [new(Channel, PreferenceLimits.Original, true, NotifyLevel.None)])));
    }

    [Theory]
    [InlineData(NotifyLevel.All, false, false, false, true)]
    [InlineData(NotifyLevel.All, false, true, false, true)]
    [InlineData(NotifyLevel.All, false, true, true, false)]
    [InlineData(NotifyLevel.Mentions, false, false, false, false)]
    [InlineData(NotifyLevel.Mentions, true, false, false, true)]
    [InlineData(NotifyLevel.Mentions, true, true, true, false)]
    [InlineData(NotifyLevel.None, true, false, false, false)]
    public void Aviso_segue_o_ajuste_e_nao_aparece_na_conversa_aberta(NotifyLevel level, bool mention, bool viewing, bool active, bool expected) =>
        Assert.Equal(expected, MessageAlerts.ShouldAlert(level, mention, viewing, active));

    [Fact]
    public void Avisos_somem_sozinhos_e_ficam_no_maximo_tres()
    {
        var time = new FakeTimeProvider();
        using var queue = new AlertQueue(time);
        var changes = 0;
        queue.Changed += () => changes++;

        for (var id = 1; id <= 4; id++)
        {
            queue.Add(new MessageAlert(id, Channel, null, "Anna", "conversa direta", $"oi {id}", false));
            time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal([2L, 3L, 4L], queue.Shown.Select(a => a.MessageId));

        // Cada um vence 8 s depois de chegar (o 2 chegou no segundo 1).
        time.Advance(AlertQueue.ShownFor - TimeSpan.FromSeconds(3));
        Assert.Equal([3L, 4L], queue.Shown.Select(a => a.MessageId));
        queue.Dismiss(4);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(queue.Shown);
        Assert.Equal(7, changes);
    }
}
