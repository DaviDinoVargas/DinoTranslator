using DinoTranslator.Desktop.Services;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Atalhos de teclado: só as combinações da tabela viram comando.</summary>
public sealed class ShortcutsTests
{
    [Theory]
    [InlineData("Ctrl+D", ShortcutCommand.Microphone)]
    [InlineData("ctrl+shift+e", ShortcutCommand.Screen)]
    [InlineData("Escape", ShortcutCommand.Close)]
    [InlineData("F1", ShortcutCommand.Help)]
    [InlineData("Ctrl+/", ShortcutCommand.Help)]
    public void Combinacao_da_tabela_vira_comando(string combo, ShortcutCommand expected) =>
        Assert.Equal(expected, Shortcuts.Find(combo));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("D")]
    [InlineData("Ctrl+Alt+Delete")]
    public void Outras_teclas_nao_fazem_nada(string? combo) => Assert.Null(Shortcuts.Find(combo));

    [Fact]
    public void Cada_combinacao_aparece_uma_vez_e_todo_comando_tem_tecla()
    {
        Assert.Equal(Shortcuts.All.Count, Shortcuts.All.Select(s => s.Combo.ToLowerInvariant()).Distinct().Count());
        Assert.All(Enum.GetValues<ShortcutCommand>(), command => Assert.Contains(Shortcuts.All, s => s.Command == command));
    }

    [Fact]
    public void Aviso_do_javascript_dispara_so_o_que_conhece()
    {
        var keys = new Shortcuts();
        var seen = new List<ShortcutCommand>();
        keys.Pressed += seen.Add;

        keys.OnShortcut("Ctrl+E");
        keys.OnShortcut("Ctrl+Q");
        keys.OnShortcut("<script>");

        Assert.Equal([ShortcutCommand.Camera], seen);
    }
}
