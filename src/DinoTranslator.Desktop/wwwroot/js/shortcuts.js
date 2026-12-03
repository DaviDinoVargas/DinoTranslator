// Atalhos de teclado: um ouvinte só, na janela toda. Manda ao C# apenas as combinações da tabela
// (que ele mesmo informa); qualquer outra tecla segue normal e nunca sai da página.
let listener = null;

function comboOf(event) {
  const parts = [];
  if (event.ctrlKey || event.metaKey) parts.push("Ctrl");
  if (event.shiftKey) parts.push("Shift");
  if (event.altKey) parts.push("Alt");
  let key = event.key;
  if (!key || key === "Control" || key === "Shift" || key === "Alt" || key === "Meta") return null;
  if (key === "Esc") key = "Escape";
  // Letras pelo código físico: com Shift (ou num teclado de outro idioma) a letra muda.
  if (/^Key[A-Z]$/.test(event.code)) key = event.code.slice(3);
  else if (event.code === "Slash" || key === "/") key = "/";
  else if (key.length === 1) key = key.toUpperCase();
  parts.push(key);
  return parts.join("+");
}

export function start(dotnet, combos) {
  stop();
  const wanted = new Set(combos.map((c) => c.toLowerCase()));
  listener = (event) => {
    if (event.repeat || event.isComposing) return;
    const combo = comboOf(event);
    if (!combo || !wanted.has(combo.toLowerCase())) return;
    // Esc numa lista aberta (um <select>) é da lista.
    if (combo === "Escape" && event.target instanceof HTMLSelectElement) return;
    event.preventDefault();
    dotnet.invokeMethodAsync("OnShortcut", combo).catch(() => {});
  };
  window.addEventListener("keydown", listener, true);
}

export function stop() {
  if (listener) {
    window.removeEventListener("keydown", listener, true);
    listener = null;
  }
}
