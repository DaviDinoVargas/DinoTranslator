// Tema da versão paga: põe as variáveis de cor no <html>. Os nomes e valores vêm do C# (tabela fixa
// ou cor #rrggbb validada); aqui só aceita nomes de variável e texto.
let applied = [];

export function apply(variables) {
  const style = document.documentElement.style;
  for (const name of applied) style.removeProperty(name);
  applied = [];
  for (const [name, value] of Object.entries(variables || {})) {
    if (!/^--[a-z-]+$/.test(name) || typeof value !== "string") continue;
    style.setProperty(name, value);
    applied.push(name);
  }
}
