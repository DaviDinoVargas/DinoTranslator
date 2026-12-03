using System.IO;
using System.Globalization;
using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Services;

/// <param name="Accent">A cor de destaque (botões, seleção, foco), em #rrggbb.</param>
/// <param name="Background">O papel de parede (gradientes fixos daqui); null mantém o padrão.</param>
public sealed record Theme(string Id, string Name, string Accent, string? Background);

/// <summary>
/// Temas da versão paga: trocam a cor de destaque e o papel de parede pelas variáveis do CSS.
/// Os valores saem só desta tabela ou de uma cor #rrggbb validada; nunca de texto livre.
/// </summary>
public static class Themes
{
    public static readonly IReadOnlyList<Theme> All =
    [
        new(PreferenceLimits.DefaultTheme, "Dino", "#0a84ff", null),
        new("aurora", "Aurora", "#0f9d7a", Wallpaper("15, 157, 122", "64, 200, 224", "#071a1c", "#030b0c")),
        new("ametista", "Ametista", "#7a5af8", Wallpaper("122, 90, 248", "191, 90, 242", "#120c26", "#07050f")),
        new("por-do-sol", "Pôr do sol", "#e2552a", Wallpaper("255, 159, 10", "226, 85, 42", "#1e100b", "#0b0605")),
        new("sakura", "Sakura", "#d63f78", Wallpaper("255, 140, 180", "214, 63, 120", "#1f0c16", "#0b0509")),
        new("grafite", "Grafite", "#5a6a88", Wallpaper("150, 160, 180", "90, 106, 136", "#14161b", "#08090b")),
    ];

    private static string Wallpaper(string glow, string accent, string top, string bottom) =>
        $"radial-gradient(900px 620px at 0% 0%, rgba({glow}, .13), transparent 62%), " +
        $"radial-gradient(1100px 760px at 100% 100%, rgba({accent}, .26), transparent 62%), " +
        $"radial-gradient(700px 520px at 85% 10%, rgba({accent}, .1), transparent 60%), " +
        $"linear-gradient(180deg, {top}, {bottom})";

    public static Theme? Find(string id) => All.FirstOrDefault(t => t.Id == id);

    /// <summary>
    /// As variáveis do CSS para estas preferências. Vazio é o visual padrão (sem conta Plus
    /// também volta a ele).
    /// </summary>
    public static IReadOnlyDictionary<string, string> Variables(UserPreferences preferences, bool plus)
    {
        if (!plus || PreferenceLimits.Validate(preferences) is not null || preferences.Theme == PreferenceLimits.DefaultTheme)
        {
            return new Dictionary<string, string>();
        }
        var (accent, background) = preferences.Theme == PreferenceLimits.CustomTheme
            ? (preferences.Accent!, (string?)null)
            : Find(preferences.Theme) is { } theme ? (theme.Accent, theme.Background) : (All[0].Accent, null);
        var main = Readable(Parse(accent));
        var variables = new Dictionary<string, string>
        {
            ["--azul"] = Hex(main),
            ["--azul-rgb"] = $"{main.R}, {main.G}, {main.B}",
            ["--azul-claro"] = Hex(Mix(main, (255, 255, 255), .28)),
            ["--azul-topo"] = Hex(Mix(main, (255, 255, 255), .12)),
            ["--azul-escuro"] = Hex(Mix(main, (0, 0, 0), .15)),
        };
        if (background is not null)
        {
            variables["--fundo"] = background;
        }
        return variables;
    }

    /// <summary>Contraste do texto branco sobre a cor (o dos botões principais).</summary>
    public static double ContrastWithWhite((int R, int G, int B) color) => 1.05 / (Luminance(color) + .05);

    /// <summary>Escurece a cor até o texto branco ficar legível em cima dela (contraste de 3:1).</summary>
    public static (int R, int G, int B) Readable((int R, int G, int B) color)
    {
        for (var i = 0; i < 20 && ContrastWithWhite(color) < 3; i++)
        {
            color = Mix(color, (0, 0, 0), .08);
        }
        return color;
    }

    public static (int R, int G, int B) Parse(string hex) => (
        int.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        int.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        int.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));

    public static string Hex((int R, int G, int B) color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    private static (int R, int G, int B) Mix((int R, int G, int B) a, (int R, int G, int B) b, double amount) => (
        (int)Math.Round(a.R + ((b.R - a.R) * amount)),
        (int)Math.Round(a.G + ((b.G - a.G) * amount)),
        (int)Math.Round(a.B + ((b.B - a.B) * amount)));

    private static double Luminance((int R, int G, int B) color)
    {
        static double Channel(int value)
        {
            var c = value / 255.0;
            return c <= .03928 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        return (.2126 * Channel(color.R)) + (.7152 * Channel(color.G)) + (.0722 * Channel(color.B));
    }
}

/// <summary>
/// As preferências guardadas neste computador (preferencias.json). <see cref="Pending"/> diz que a
/// última mudança ainda não chegou ao servidor; <see cref="Account"/>, de que conta elas são.
/// </summary>
public sealed class PreferencesStore
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    private readonly string _path;

    public PreferencesStore(string path)
    {
        _path = path;
        (Current, Pending, Account) = Load();
    }

    /// <summary>Mudou (aqui ou vindo de outro aparelho).</summary>
    public event Action? Changed;

    public UserPreferences Current { get; private set; }

    public bool Pending { get; private set; }

    public Guid? Account { get; private set; }

    /// <summary>A pessoa mudou algo neste computador.</summary>
    public void Save(UserPreferences preferences)
    {
        if (PreferenceLimits.Validate(preferences) is { } error)
        {
            throw new ArgumentException(error, nameof(preferences));
        }
        Current = preferences;
        Pending = true;
        Write();
        Changed?.Invoke();
    }

    /// <summary>Veio do servidor (outro aparelho da conta): passa a valer aqui.</summary>
    public void Adopt(UserPreferences preferences, Guid account)
    {
        if (PreferenceLimits.Validate(preferences) is not null)
        {
            return;
        }
        var changed = !preferences.SameAs(Current);
        Current = preferences;
        Pending = false;
        Account = account;
        Write();
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>O servidor guardou o que está aqui.</summary>
    public void Synced(Guid account)
    {
        Pending = false;
        Account = account;
        Write();
    }

    private sealed record Stored(UserPreferences? Preferences, bool Pending, Guid? Account);

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, System.Text.Json.JsonSerializer.Serialize(new Stored(Current, Pending, Account), Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Vale até fechar o app.
        }
    }

    private (UserPreferences, bool, Guid?) Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return (UserPreferences.Default, false, null);
            }
            var text = File.ReadAllText(_path);
            using var document = System.Text.Json.JsonDocument.Parse(text);
            // A primeira versão guardava só as preferências (sem o envelope).
            var stored = document.RootElement.TryGetProperty("preferences", out _)
                ? System.Text.Json.JsonSerializer.Deserialize<Stored>(text, Json)
                : new Stored(System.Text.Json.JsonSerializer.Deserialize<UserPreferences>(text, Json), true, null);
            return stored?.Preferences is { } preferences && PreferenceLimits.Validate(preferences) is null
                ? (preferences, stored.Pending, stored.Account)
                : (UserPreferences.Default, false, null);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (UserPreferences.Default, false, null);
        }
    }
}
