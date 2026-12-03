// Ajudas pequenas da versão Plus, chamadas pelo C#.
window.dinoScrollToEnd = (element) => {
  if (element) {
    element.scrollTop = element.scrollHeight;
  }
};

// Copia um texto (trechos do chat). Sem foco na janela a API da área de transferência recusa;
// aí tenta o jeito antigo, por uma caixa de texto escondida.
window.dinoCopyText = async (text) => {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    const box = document.createElement("textarea");
    box.value = text;
    box.setAttribute("readonly", "");
    box.style.position = "fixed";
    box.style.opacity = "0";
    document.body.appendChild(box);
    box.select();
    try {
      return document.execCommand("copy");
    } finally {
      box.remove();
    }
  }
};
