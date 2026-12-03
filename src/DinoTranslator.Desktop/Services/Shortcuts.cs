using Microsoft.JSInterop;

namespace DinoTranslator.Desktop.Services;

/// <summary>O que um atalho faz. Cada tela escuta os que são dela.</summary>
public enum ShortcutCommand
{
    Help,
    Close,
    Microphone,
    Camera,
    Sound,
    Screen,
    Conversation,
    HangUp,
    Search,
    NewCall,
}

/// <param name="Combo">Teclas no formato da janela: "Ctrl+Shift+E", "Escape", "F1".</param>
/// <param name="Where">Onde vale, para a lista de atalhos.</param>
public sealed record Shortcut(string Combo, ShortcutCommand Command, string Where, string Description);

/// <summary>
/// Atalhos de teclado da janela. Um único ouvinte no JavaScript manda a combinação apertada; só as
/// desta tabela fixa chegam aqui (o resto da digitação nunca sai da página).
/// </summary>
public sealed class Shortcuts
{
    public static readonly IReadOnlyList<Shortcut> All =
    [
        new("Ctrl+D", ShortcutCommand.Microphone, "Chamada", "Liga ou desliga o seu microfone"),
        new("Ctrl+E", ShortcutCommand.Camera, "Chamada", "Liga ou desliga a sua câmera"),
        new("Ctrl+Shift+M", ShortcutCommand.Sound, "Chamada", "Liga ou desliga o som da outra pessoa"),
        new("Ctrl+Shift+E", ShortcutCommand.Screen, "Chamada", "Compartilha a tela ou para de compartilhar"),
        new("Ctrl+Shift+C", ShortcutCommand.Conversation, "Chamada", "Mostra ou esconde a conversa traduzida"),
        new("Ctrl+Shift+H", ShortcutCommand.HangUp, "Chamada", "Encerra a chamada"),
        new("Ctrl+F", ShortcutCommand.Search, "Conversas", "Busca nas mensagens"),
        new("Escape", ShortcutCommand.Close, "Conversas", "Fecha a busca, a seleção, a resposta ou a edição"),
        new("Ctrl+N", ShortcutCommand.NewCall, "Início", "Começa uma chamada nova"),
        new("F1", ShortcutCommand.Help, "Em qualquer tela", "Mostra esta lista"),
        new("Ctrl+/", ShortcutCommand.Help, "Em qualquer tela", "Mostra esta lista"),
    ];

    private static readonly Dictionary<string, ShortcutCommand> ByCombo =
        All.ToDictionary(s => s.Combo, s => s.Command, StringComparer.OrdinalIgnoreCase);

    /// <summary>As combinações que a página deve segurar (sem deixar o navegador fazer o padrão).</summary>
    public static IReadOnlyList<string> Combos => [.. ByCombo.Keys];

    public static ShortcutCommand? Find(string? combo) =>
        combo is not null && ByCombo.TryGetValue(combo, out var command) ? command : null;

    public event Action<ShortcutCommand>? Pressed;

    /// <summary>Chamado pelo shortcuts.js; combinações fora da tabela são ignoradas.</summary>
    [JSInvokable]
    public void OnShortcut(string combo)
    {
        if (Find(combo) is { } command)
        {
            Raise(command);
        }
    }

    /// <summary>Dispara um comando (também usado pelo botão que abre a lista).</summary>
    public void Raise(ShortcutCommand command) => Pressed?.Invoke(command);
}
