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

// Mensagem de voz: grava o microfone em Opus (WebM) e devolve os bytes ao parar. O app limita o
// tempo; aqui só grava e solta o microfone no fim.
window.dinoVoice = (() => {
  let recorder = null;
  let stream = null;
  let chunks = [];
  const release = () => {
    stream?.getTracks().forEach((track) => track.stop());
    recorder = null;
    stream = null;
    chunks = [];
  };
  return {
    async start() {
      if (recorder) {
        return true;
      }
      stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
      const type = MediaRecorder.isTypeSupported("audio/webm;codecs=opus") ? "audio/webm;codecs=opus" : "audio/webm";
      recorder = new MediaRecorder(stream, { mimeType: type, audioBitsPerSecond: 32000 });
      chunks = [];
      recorder.ondataavailable = (event) => {
        if (event.data.size > 0) {
          chunks.push(event.data);
        }
      };
      recorder.start(1000);
      return true;
    },
    async stop(keep) {
      if (!recorder) {
        return null;
      }
      const stopped = new Promise((resolve) => { recorder.onstop = resolve; });
      recorder.stop();
      await stopped;
      const blob = new Blob(chunks, { type: "audio/webm" });
      release();
      return keep && blob.size > 0 ? new Uint8Array(await blob.arrayBuffer()) : null;
    },
  };
})();

// Áudio gravado pelo navegador (WebM) não traz a duração no cabeçalho e o player mostra 0:00.
// Pular para o fim uma vez faz o navegador descobrir a duração; depois volta ao começo.
document.addEventListener("loadedmetadata", (event) => {
  const media = event.target;
  if (!(media instanceof HTMLAudioElement) || media.duration !== Infinity) {
    return;
  }
  const back = () => {
    media.removeEventListener("durationchange", back);
    media.currentTime = 0;
  };
  media.addEventListener("durationchange", back);
  media.currentTime = 1e101;
}, true);
