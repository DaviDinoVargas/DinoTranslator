using System.Text.RegularExpressions;

namespace DinoTranslator.Shared.Social;

/// <summary>
/// Preferências da pessoa na versão paga (aparência e, depois, as de cada conversa).
/// Ficam neste computador e, com a conta Plus, seguem para os outros aparelhos dela.
/// </summary>
/// <param name="Theme">Um de <see cref="PreferenceLimits.Themes"/>.</param>
/// <param name="Accent">A cor própria (#rrggbb) do tema "personalizado".</param>
/// <param name="Conversations">Os ajustes de cada conversa (só as que fogem do padrão).</param>
/// <param name="VideoEffect">O fundo da câmera nas chamadas: um de <see cref="PreferenceLimits.VideoEffects"/>; null é sem fundo.</param>
/// <param name="BetterLight">Clareia um pouco a imagem da câmera (para ambientes escuros).</param>
public sealed record UserPreferences(
    string Theme = PreferenceLimits.DefaultTheme,
    string? Accent = null,
    IReadOnlyList<ConversationPreference>? Conversations = null,
    string? VideoEffect = null,
    bool BetterLight = false)
{
    public static readonly UserPreferences Default = new();

    /// <summary>Os ajustes de uma conversa (o padrão, se ela não tiver nenhum).</summary>
    public ConversationPreference For(Guid channelId) =>
        Conversations?.FirstOrDefault(c => c.ChannelId == channelId) ?? new ConversationPreference(channelId);

    /// <summary>Troca os ajustes de uma conversa; voltar ao padrão tira ela da lista.</summary>
    public UserPreferences With(ConversationPreference conversation)
    {
        var others = (Conversations ?? []).Where(c => c.ChannelId != conversation.ChannelId);
        var list = conversation.IsDefault ? others.ToList() : [.. others, conversation];
        return this with { Conversations = list.Count == 0 ? null : list };
    }

    /// <summary>Iguais no conteúdo (a lista de conversas comparada item a item).</summary>
    public bool SameAs(UserPreferences? other) =>
        other is not null && Theme == other.Theme && Accent == other.Accent &&
        VideoEffect == other.VideoEffect && BetterLight == other.BetterLight &&
        (Conversations ?? []).OrderBy(c => c.ChannelId).SequenceEqual((other.Conversations ?? []).OrderBy(c => c.ChannelId));
}

/// <summary>Quando avisar de mensagem nova numa conversa.</summary>
public enum NotifyLevel
{
    All = 0,
    Mentions = 1,
    None = 2,
}

/// <summary>Ajustes de uma conversa (direta ou canal de grupo).</summary>
/// <param name="ReadIn">Em que idioma ler as mensagens dela: null é o do perfil; <see cref="PreferenceLimits.Original"/> não traduz.</param>
/// <param name="HideOriginal">Esconde o original embaixo da tradução.</param>
/// <param name="NoAssistant">Pro: nada desta conversa vai para a assistente (o servidor também confere).</param>
public sealed record ConversationPreference(Guid ChannelId, string? ReadIn = null, bool HideOriginal = false, NotifyLevel Notify = NotifyLevel.All, bool NoAssistant = false)
{
    public bool IsDefault => ReadIn is null && !HideOriginal && Notify == NotifyLevel.All && !NoAssistant;
}

public static partial class PreferenceLimits
{
    public const string DefaultTheme = "dino";
    public const string CustomTheme = "personalizado";

    /// <summary>Ler a conversa sem tradução.</summary>
    public const string Original = "original";

    public const int MaxConversations = 500;

    /// <summary>Tamanho máximo das preferências guardadas no servidor (JSON).</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>Os temas que o app conhece; "personalizado" usa a cor de <see cref="UserPreferences.Accent"/>.</summary>
    public static readonly IReadOnlyList<string> Themes = [DefaultTheme, "aurora", "ametista", "por-do-sol", "sakura", "grafite", CustomTheme];

    /// <summary>Os fundos da câmera que o app sabe fazer (desfoque ou um fundo pronto).</summary>
    public static readonly IReadOnlyList<string> VideoEffects =
        ["desfocar", "desfocar-forte", "fundo-aurora", "fundo-por-do-sol", "fundo-oceano", "fundo-grafite"];

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();

    public static bool ValidAccent(string? accent) => accent is not null && HexColor().IsMatch(accent);

    /// <summary>null se der para guardar; senão, o motivo.</summary>
    public static string? Validate(UserPreferences? preferences)
    {
        if (preferences is null)
        {
            return "Preferências vazias.";
        }
        if (!Themes.Contains(preferences.Theme))
        {
            return "Tema desconhecido.";
        }
        if (preferences.Accent is not null && !ValidAccent(preferences.Accent))
        {
            return "Cor inválida: use o formato #rrggbb.";
        }
        if (preferences.Theme == CustomTheme && preferences.Accent is null)
        {
            return "O tema personalizado precisa de uma cor.";
        }
        if (preferences.VideoEffect is not null && !VideoEffects.Contains(preferences.VideoEffect))
        {
            return "Fundo da câmera desconhecido.";
        }
        if (preferences.Conversations is { } conversations)
        {
            if (conversations.Count > MaxConversations)
            {
                return $"Ajustes para conversas demais (até {MaxConversations}).";
            }
            if (conversations.Any(c => c is null || c.ChannelId == Guid.Empty))
            {
                return "Ajuste de conversa sem conversa.";
            }
            if (conversations.Select(c => c.ChannelId).Distinct().Count() != conversations.Count)
            {
                return "A mesma conversa aparece duas vezes.";
            }
            if (conversations.Any(c => c.ReadIn is not null && c.ReadIn != Original && !Languages.IsSupported(c.ReadIn)))
            {
                return "Idioma de leitura desconhecido.";
            }
            if (conversations.Any(c => !Enum.IsDefined(c.Notify)))
            {
                return "Aviso desconhecido.";
            }
        }
        return null;
    }
}
