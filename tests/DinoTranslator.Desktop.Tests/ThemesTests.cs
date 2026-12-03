using System.IO;
using DinoTranslator.Desktop.Services;
using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Temas da versão paga: cores só da tabela ou de #rrggbb validado, e sempre legíveis.</summary>
public sealed class ThemesTests
{
    [Fact]
    public void Sem_plus_ou_no_padrao_fica_o_visual_de_sempre()
    {
        Assert.Empty(Themes.Variables(new UserPreferences("aurora"), plus: false));
        Assert.Empty(Themes.Variables(UserPreferences.Default, plus: true));
        Assert.Empty(Themes.Variables(new UserPreferences("inventado"), plus: true));
    }

    [Fact]
    public void Tema_troca_o_destaque_e_o_fundo()
    {
        var variables = Themes.Variables(new UserPreferences("aurora"), plus: true);

        Assert.Equal("#0f9d7a", variables["--azul"]);
        Assert.Equal("15, 157, 122", variables["--azul-rgb"]);
        Assert.Contains("linear-gradient", variables["--fundo"]);
        Assert.All(variables.Keys, name => Assert.Matches("^--[a-z-]+$", name));
    }

    [Fact]
    public void Cor_propria_clara_demais_escurece_ate_o_texto_branco_ser_legivel()
    {
        var variables = Themes.Variables(new UserPreferences(PreferenceLimits.CustomTheme, "#ffff66"), plus: true);

        Assert.NotEqual("#ffff66", variables["--azul"]);
        Assert.True(Themes.ContrastWithWhite(Themes.Parse(variables["--azul"])) >= 3);
        Assert.False(variables.ContainsKey("--fundo"));
    }

    [Fact]
    public void Cada_tema_ja_e_legivel_e_tem_amostra_no_css()
    {
        var css = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "DinoTranslator.Desktop", "wwwroot", "css", "app.css"));
        foreach (var id in PreferenceLimits.Themes.Where(t => t is not PreferenceLimits.CustomTheme))
        {
            var theme = Themes.Find(id);
            Assert.NotNull(theme);
            Assert.True(Themes.ContrastWithWhite(Themes.Parse(theme.Accent)) >= 3, id);
            if (id != PreferenceLimits.DefaultTheme)
            {
                Assert.Contains($".theme__wallpaper--{id} {{ --tema-cor: {theme.Accent};", css);
            }
        }
    }

    [Theory]
    [InlineData("tema", null, "Tema desconhecido.")]
    [InlineData("aurora", "red; } body { x", "Cor inválida: use o formato #rrggbb.")]
    [InlineData("aurora", "#12345", "Cor inválida: use o formato #rrggbb.")]
    [InlineData(PreferenceLimits.CustomTheme, null, "O tema personalizado precisa de uma cor.")]
    public void Preferencia_invalida_e_recusada(string theme, string? accent, string error) =>
        Assert.Equal(error, PreferenceLimits.Validate(new UserPreferences(theme, accent)));

    [Fact]
    public void Preferencias_ficam_guardadas_e_arquivo_estragado_volta_ao_padrao()
    {
        var folder = Directory.CreateTempSubdirectory("dino-pref-");
        try
        {
            var path = Path.Combine(folder.FullName, "preferencias.json");
            new PreferencesStore(path).Save(new UserPreferences(PreferenceLimits.CustomTheme, "#123abc"));
            Assert.Equal(new UserPreferences(PreferenceLimits.CustomTheme, "#123abc"), new PreferencesStore(path).Current);

            File.WriteAllText(path, """{"theme":"personalizado","accent":"url(x)"}""");
            Assert.Equal(UserPreferences.Default, new PreferencesStore(path).Current);
            File.WriteAllText(path, "{");
            Assert.Equal(UserPreferences.Default, new PreferencesStore(path).Current);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "DinoTranslator.sln")))
            {
                return folder.FullName;
            }
        }
        throw new InvalidOperationException("Pasta do repositório não encontrada.");
    }
}

/// <summary>O que fica guardado para a sincronização: mudança pendente e de que conta são as preferências.</summary>
public sealed class PreferencesStoreTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("dino-pref-");

    private string Path => System.IO.Path.Combine(_folder.FullName, "preferencias.json");

    public void Dispose() => _folder.Delete(true);

    [Fact]
    public void Mudanca_aqui_fica_pendente_ate_o_servidor_guardar()
    {
        var store = new PreferencesStore(Path);
        var account = Guid.NewGuid();
        store.Save(new UserPreferences("aurora"));
        Assert.True(new PreferencesStore(Path).Pending);

        store.Synced(account);
        var reopened = new PreferencesStore(Path);
        Assert.False(reopened.Pending);
        Assert.Equal(account, reopened.Account);
        Assert.Equal("aurora", reopened.Current.Theme);
    }

    [Fact]
    public void Vindo_do_servidor_vale_aqui_e_so_avisa_se_mudou()
    {
        var store = new PreferencesStore(Path);
        var account = Guid.NewGuid();
        var changes = 0;
        store.Changed += () => changes++;

        store.Adopt(new UserPreferences("sakura"), account);
        store.Adopt(new UserPreferences("sakura"), account);
        store.Adopt(new UserPreferences("inventado"), account);

        Assert.Equal(1, changes);
        Assert.Equal("sakura", new PreferencesStore(Path).Current.Theme);
        Assert.False(store.Pending);
    }

    [Fact]
    public void Arquivo_da_primeira_versao_e_lido_e_sobe_na_proxima_sincronizacao()
    {
        File.WriteAllText(Path, """{"theme":"grafite","accent":null}""");

        var store = new PreferencesStore(Path);

        Assert.Equal("grafite", store.Current.Theme);
        Assert.True(store.Pending);
        Assert.Null(store.Account);
    }
}
