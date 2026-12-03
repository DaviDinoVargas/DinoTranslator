using System.Text.RegularExpressions;

namespace DinoTranslator.Shared.Social;

/// <summary>
/// Preferências da pessoa na versão paga (aparência e, depois, as de cada conversa).
/// Ficam neste computador e, com a conta Plus, seguem para os outros aparelhos dela.
/// </summary>
/// <param name="Theme">Um de <see cref="PreferenceLimits.Themes"/>.</param>
/// <param name="Accent">A cor própria (#rrggbb) do tema "personalizado".</param>
public sealed record UserPreferences(string Theme = PreferenceLimits.DefaultTheme, string? Accent = null)
{
    public static readonly UserPreferences Default = new();
}

public static partial class PreferenceLimits
{
    public const string DefaultTheme = "dino";
    public const string CustomTheme = "personalizado";

    /// <summary>Os temas que o app conhece; "personalizado" usa a cor de <see cref="UserPreferences.Accent"/>.</summary>
    public static readonly IReadOnlyList<string> Themes = [DefaultTheme, "aurora", "ametista", "por-do-sol", "sakura", "grafite", CustomTheme];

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
        return null;
    }
}
