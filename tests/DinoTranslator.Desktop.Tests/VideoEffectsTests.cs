using System.IO;
using DinoTranslator.Desktop.Services;
using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Fundos da câmera: só da lista, só com a conta Plus, e a mesma lista no C# e no JS.</summary>
public sealed class VideoEffectsTests
{
    [Fact]
    public void Sem_plus_a_camera_vai_como_esta()
    {
        var chosen = new UserPreferences(VideoEffect: "desfocar", BetterLight: true);

        Assert.Equal((null, false), VideoEffects.Effective(chosen, plus: false));
        Assert.Equal(("desfocar", true), VideoEffects.Effective(chosen, plus: true));
        Assert.Equal((null, false), VideoEffects.Effective(UserPreferences.Default, plus: true));
    }

    [Fact]
    public void Fundo_fora_da_lista_e_recusado()
    {
        Assert.Equal("Fundo da câmera desconhecido.", PreferenceLimits.Validate(new UserPreferences(VideoEffect: "https://exemplo.com/fundo.png")));
        Assert.Null(PreferenceLimits.Validate(new UserPreferences(VideoEffect: "fundo-oceano")));
        Assert.Equal((null, false), VideoEffects.Effective(new UserPreferences(VideoEffect: "inventado", BetterLight: true), plus: true));
    }

    [Fact]
    public void Mudar_o_fundo_conta_como_mudanca_para_sincronizar()
    {
        var before = new UserPreferences(VideoEffect: "desfocar");

        Assert.False(before.SameAs(before with { VideoEffect = "fundo-aurora" }));
        Assert.False(before.SameAs(before with { BetterLight = true }));
        Assert.True(before.SameAs(new UserPreferences(VideoEffect: "desfocar")));
    }

    [Fact]
    public void Cada_fundo_da_lista_tem_nome_e_desenho_no_app()
    {
        var script = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "DinoTranslator.Desktop", "wwwroot", "js", "video-effects.js"));

        Assert.Equal(PreferenceLimits.VideoEffects, VideoEffects.All.Select(e => e.Id));
        Assert.All(PreferenceLimits.VideoEffects, id => Assert.True(script.Contains($"\"{id}\"", StringComparison.Ordinal) || script.Contains($" {id}:", StringComparison.Ordinal), $"{id} sem desenho no video-effects.js"));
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
