using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Services;

public sealed record VideoEffect(string Id, string Name);

/// <summary>
/// Fundos da câmera da versão paga. O recorte da pessoa roda no próprio computador
/// (video-effects.js, MediaPipe); aqui ficam os nomes e a regra de quando vale.
/// </summary>
public static class VideoEffects
{
    public static readonly IReadOnlyList<VideoEffect> All =
    [
        new("desfocar", "Desfocar o fundo"),
        new("desfocar-forte", "Desfocar bem o fundo"),
        new("fundo-aurora", "Fundo Aurora"),
        new("fundo-por-do-sol", "Fundo Pôr do sol"),
        new("fundo-oceano", "Fundo Oceano"),
        new("fundo-grafite", "Fundo Grafite"),
    ];

    /// <summary>
    /// O que a câmera usa agora: só com a conta Plus aberta e com preferências válidas;
    /// senão a câmera vai como está.
    /// </summary>
    public static (string? Effect, bool Light) Effective(UserPreferences preferences, bool plus) =>
        plus && PreferenceLimits.Validate(preferences) is null
            ? (preferences.VideoEffect, preferences.BetterLight)
            : (null, false);
}
