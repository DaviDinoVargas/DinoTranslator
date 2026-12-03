// Fundos e efeitos da câmera (versão paga): desfoca ou troca o fundo atrás da pessoa e melhora a
// luz. O recorte da pessoa é o MediaPipe Selfie Segmenter rodando aqui no computador (WebAssembly,
// na placa de vídeo quando der): nenhum quadro da câmera sai do app para ser processado.
// A escolha vem do C# (VideoEffectsHost), só com a conta Plus aberta; sem ela, tudo passa direto.

const BASE = new URL("./vendor/mediapipe/", import.meta.url).href;
const MASK_WIDTH = 256;
const MASK_HEIGHT = 144;
const BLUR_WIDTH = 320;
const BLUR_HEIGHT = 180;
const LIGHT = "brightness(1.12) contrast(1.06) saturate(1.08)";

// Os fundos prontos são desenhados aqui (degradês e luzes), sem imagem de terceiros.
const BACKGROUNDS = {
  "fundo-aurora": { from: "#062a2a", to: "#0a4f5c", glows: ["64, 200, 224", "15, 157, 122", "120, 230, 190"] },
  "fundo-por-do-sol": { from: "#3a1408", to: "#8a3414", glows: ["255, 159, 10", "226, 85, 42", "255, 210, 140"] },
  "fundo-oceano": { from: "#04133a", to: "#0b3c8c", glows: ["40, 120, 255", "64, 200, 255", "150, 190, 255"] },
  "fundo-grafite": { from: "#121418", to: "#2a2f3a", glows: ["150, 160, 180", "90, 106, 136", "200, 205, 215"] },
};
const BLURS = { desfocar: 3, "desfocar-forte": 7 };
const EFFECTS = new Set([...Object.keys(BLURS), ...Object.keys(BACKGROUNDS)]);

let config = { effect: null, light: false };
const watchers = new Set();
const state = { segmenter: null, loading: null, device: null, problem: null, frames: 0, since: performance.now(), fps: 0, pipelines: 0 };
const painted = new Map();

/** O que o C# escolheu (null = sem fundo). Nome desconhecido vale como nenhum. */
export function configure(effect, light) {
  const next = { effect: EFFECTS.has(effect) ? effect : null, light: light === true };
  if (next.effect === config.effect && next.light === config.light) {
    return;
  }
  config = next;
  for (const watcher of watchers) {
    watcher();
  }
}

/** Se a câmera precisa passar pelo processamento agora. */
export const needed = () => config.effect !== null || config.light;

/** Para a tela de dispositivos e os testes: o que está rodando e como. */
export function status() {
  return { ...config, pipelines: state.pipelines, device: state.device, problem: state.problem, fps: state.fps };
}

/** Chama de novo quando a escolha muda; devolve como parar de ouvir. */
export function watch(callback) {
  watchers.add(callback);
  return () => watchers.delete(callback);
}

// Carrega o MediaPipe só na primeira vez que um fundo é pedido (11 MB de WebAssembly).
function loadSegmenter() {
  state.loading ??= (async () => {
    const { FilesetResolver, ImageSegmenter } = await import("./vendor/mediapipe/vision_bundle.js");
    const fileset = await FilesetResolver.forVisionTasks(BASE + "wasm");
    const options = (delegate) => ({
      baseOptions: { modelAssetPath: BASE + "selfie_segmenter_landscape.tflite", delegate },
      runningMode: "VIDEO",
      outputCategoryMask: false,
      outputConfidenceMasks: true,
    });
    try {
      state.segmenter = await ImageSegmenter.createFromOptions(fileset, options("GPU"));
      state.device = "gpu";
    } catch {
      state.segmenter = await ImageSegmenter.createFromOptions(fileset, options("CPU"));
      state.device = "cpu";
    }
  })().catch((error) => {
    state.problem = String(error?.message ?? error).slice(0, 200);
    console.warn("Fundos da câmera indisponíveis:", error);
  });
  return state.loading;
}

function paintBackground(name, width, height) {
  const key = `${name}:${width}x${height}`;
  if (painted.has(key)) {
    return painted.get(key);
  }
  const { from, to, glows } = BACKGROUNDS[name];
  const canvas = new OffscreenCanvas(width, height);
  const ctx = canvas.getContext("2d");
  const base = ctx.createLinearGradient(0, 0, width, height);
  base.addColorStop(0, from);
  base.addColorStop(1, to);
  ctx.fillStyle = base;
  ctx.fillRect(0, 0, width, height);
  const spots = [[0.15, 0.2, 0.55], [0.85, 0.85, 0.65], [0.75, 0.15, 0.35]];
  spots.forEach(([x, y, r], i) => {
    const glow = ctx.createRadialGradient(x * width, y * height, 0, x * width, y * height, r * width);
    glow.addColorStop(0, `rgba(${glows[i]}, 0.38)`);
    glow.addColorStop(1, `rgba(${glows[i]}, 0)`);
    ctx.fillStyle = glow;
    ctx.fillRect(0, 0, width, height);
  });
  painted.clear();
  painted.set(key, canvas);
  return canvas;
}

/**
 * Liga o processamento numa faixa da câmera: devolve { track, stop() }. A faixa nova segue a
 * escolha do momento a cada quadro (trocar de fundo não reabre nada).
 */
export function createPipeline(raw) {
  const processor = new MediaStreamTrackProcessor({ track: raw });
  const generator = new MediaStreamTrackGenerator({ kind: "video" });
  generator.contentHint = raw.contentHint;
  const reader = processor.readable.getReader();
  const writer = generator.writable.getWriter();
  const canvas = new OffscreenCanvas(2, 2);
  const ctx = canvas.getContext("2d");
  const small = new OffscreenCanvas(MASK_WIDTH, MASK_HEIGHT);
  const smallCtx = small.getContext("2d", { willReadFrequently: true });
  const mask = new OffscreenCanvas(MASK_WIDTH, MASK_HEIGHT);
  const maskCtx = mask.getContext("2d");
  const maskImage = maskCtx.createImageData(MASK_WIDTH, MASK_HEIGHT);
  const previous = new Float32Array(MASK_WIDTH * MASK_HEIGHT);
  const blur = new OffscreenCanvas(BLUR_WIDTH, BLUR_HEIGHT);
  const blurCtx = blur.getContext("2d");
  let stopped = false;
  let last = 0;
  state.pipelines++;

  // Máscara da pessoa (0 = fundo, 255 = pessoa), suavizada com o quadro anterior contra o piscar.
  const segment = (frame) => {
    smallCtx.drawImage(frame, 0, 0, MASK_WIDTH, MASK_HEIGHT);
    last = Math.max(last + 1, performance.now());
    const result = state.segmenter.segmentForVideo(small, last);
    try {
      const confidence = result.confidenceMasks?.[0]?.getAsFloat32Array();
      if (!confidence) {
        return false;
      }
      const data = maskImage.data;
      for (let i = 0; i < confidence.length; i++) {
        const value = previous[i] * 0.35 + confidence[i] * 0.65;
        previous[i] = value;
        const alpha = Math.min(1, Math.max(0, (value - 0.3) / 0.4));
        data[i * 4] = 255;
        data[i * 4 + 1] = 255;
        data[i * 4 + 2] = 255;
        data[i * 4 + 3] = alpha * 255;
      }
      maskCtx.putImageData(maskImage, 0, 0);
      return true;
    } finally {
      result.close();
    }
  };

  const render = (frame) => {
    const width = frame.displayWidth;
    const height = frame.displayHeight;
    if (canvas.width !== width || canvas.height !== height) {
      canvas.width = width;
      canvas.height = height;
    }
    const { effect, light } = config;
    if (effect && !state.segmenter) {
      loadSegmenter();
    }
    ctx.save();
    if (effect && state.segmenter && segment(frame)) {
      ctx.globalCompositeOperation = "copy";
      ctx.filter = "blur(2px)";
      ctx.drawImage(mask, 0, 0, width, height);
      ctx.globalCompositeOperation = "source-in";
      ctx.filter = light ? LIGHT : "none";
      ctx.drawImage(frame, 0, 0, width, height);
      ctx.globalCompositeOperation = "destination-over";
      ctx.filter = "none";
      if (effect in BLURS) {
        const radius = BLURS[effect];
        blurCtx.filter = `blur(${radius}px)`;
        // Um pouco maior que a tela, para o desfoque não escurecer as bordas.
        blurCtx.drawImage(frame, -radius * 2, -radius * 2, BLUR_WIDTH + radius * 4, BLUR_HEIGHT + radius * 4);
        ctx.drawImage(blur, 0, 0, width, height);
      } else {
        ctx.drawImage(paintBackground(effect, width, height), 0, 0, width, height);
      }
    } else {
      ctx.globalCompositeOperation = "copy";
      ctx.filter = light ? LIGHT : "none";
      ctx.drawImage(frame, 0, 0, width, height);
    }
    ctx.restore();
    state.frames++;
    const now = performance.now();
    if (now - state.since >= 1000) {
      state.fps = Math.round((state.frames * 1000) / (now - state.since));
      state.frames = 0;
      state.since = now;
    }
    return new VideoFrame(canvas, { timestamp: frame.timestamp });
  };

  (async () => {
    try {
      while (!stopped) {
        const { value: frame, done } = await reader.read();
        if (done) {
          break;
        }
        let out = null;
        try {
          out = render(frame);
        } catch (error) {
          state.problem = String(error?.message ?? error).slice(0, 200);
          out = new VideoFrame(frame, { timestamp: frame.timestamp });
        } finally {
          frame.close();
        }
        await writer.write(out);
      }
    } catch {
      // A câmera ou a faixa nova fechou.
    } finally {
      stop();
    }
  })();

  function stop() {
    if (stopped) {
      return;
    }
    stopped = true;
    state.pipelines--;
    reader.cancel().catch(() => {});
    writer.close().catch(() => {});
    generator.stop();
  }

  return { track: generator, stop };
}

/**
 * A câmera de uma chamada direta ou da prévia: a faixa que vai para a outra pessoa é a original
 * ou a processada, e muda sozinha quando a escolha liga ou desliga o processamento.
 * onTrack(track) avisa a troca (para o envio e a prévia).
 */
export class EffectCamera {
  constructor(raw, onTrack) {
    this.raw = raw;
    this.onTrack = onTrack;
    this.pipeline = null;
    this.track = raw;
    this.unwatch = watch(() => this.apply());
  }

  apply() {
    if (needed() && !this.pipeline && this.raw.readyState === "live") {
      try {
        this.pipeline = createPipeline(this.raw);
        this.pipeline.track.enabled = this.raw.enabled;
        this.switchTo(this.pipeline.track);
      } catch (error) {
        state.problem = String(error?.message ?? error).slice(0, 200);
      }
    } else if (!needed() && this.pipeline) {
      const old = this.pipeline;
      this.pipeline = null;
      this.switchTo(this.raw);
      old.stop();
    }
    return this.track;
  }

  switchTo(track) {
    this.track = track;
    this.onTrack?.(track);
  }

  set enabled(value) {
    this.raw.enabled = value;
    if (this.pipeline) {
      this.pipeline.track.enabled = value;
    }
  }

  stop() {
    this.unwatch();
    this.pipeline?.stop();
    this.pipeline = null;
  }
}

/** O mesmo processamento no formato de processador do LiveKit (chamada em grupo). */
export class LiveKitEffects {
  name = "dino-fundos";

  async init({ track }) {
    this.pipeline = createPipeline(track);
    this.processedTrack = this.pipeline.track;
  }

  async restart(options) {
    this.pipeline?.stop();
    await this.init(options);
  }

  async destroy() {
    this.pipeline?.stop();
    this.pipeline = null;
    this.processedTrack = undefined;
  }
}
