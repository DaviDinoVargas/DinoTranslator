// Ditado no chat: o microfone escolhido em "Câmera, áudio e ruído", convertido para 16 kHz mono
// pelo mesmo processador da chamada (pcm-capture.js) e entregue ao app em blocos de 100 ms.
// O reconhecimento roda no próprio computador: o áudio não sai daqui.
import { mediaConstraints, speechContext } from "./call.js";

let session = null;

export async function start(dotnet) {
  stop();
  const stream = await navigator.mediaDevices.getUserMedia({ audio: mediaConstraints().audio });
  const context = speechContext();
  try {
    await context.audioWorklet.addModule(new URL("./pcm-capture.js", import.meta.url));
    const source = context.createMediaStreamSource(stream);
    const node = new AudioWorkletNode(context, "pcm-capture");
    // Mantém o grafo de áudio ativo sem tocar nada: saída com volume zero.
    const silent = context.createGain();
    silent.gain.value = 0;
    silent.connect(context.destination);
    node.port.onmessage = ({ data }) => {
      dotnet.invokeMethodAsync("OnDictationAudio", new Uint8Array(data)).catch(() => {});
    };
    source.connect(node);
    node.connect(silent);
    await context.resume();
    session = { stream, context, node };
  } catch (error) {
    stream.getTracks().forEach((track) => track.stop());
    context.close().catch(() => {});
    throw error;
  }
}

export function stop() {
  if (!session) {
    return;
  }
  session.node.port.onmessage = null;
  session.stream.getTracks().forEach((track) => track.stop());
  session.context.close().catch(() => {});
  session = null;
}
