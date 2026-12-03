// Editor da foto da conta: recorta a foto escolhida (arrastar e aproximar) ou gera um desenho, e
// devolve um JPEG de 256×256. O canvas grava só os pixels: nada dos metadados da foto original
// (GPS, celular, data) vai junto. A foto não sai deste computador até a pessoa salvar.
window.dinoAvatar = (() => {
  const size = 256;
  let frame = null;
  let image = null;
  let url = null;
  let canvas = null;
  let zoom = 1;
  let x = 0;
  let y = 0;
  let drag = null;

  const base = () => size / Math.min(image.naturalWidth, image.naturalHeight);
  const scaled = () => ({ width: image.naturalWidth * base() * zoom, height: image.naturalHeight * base() * zoom });

  // A foto cobre o círculo inteiro: não deixa arrastar para fora.
  const place = () => {
    const { width, height } = scaled();
    x = Math.min(0, Math.max(size - width, x));
    y = Math.min(0, Math.max(size - height, y));
    image.style.setProperty("width", `${width}px`);
    image.style.setProperty("height", `${height}px`);
    image.style.setProperty("transform", `translate(${x}px, ${y}px)`);
  };

  const release = () => {
    if (url) {
      URL.revokeObjectURL(url);
      url = null;
    }
    image?.remove();
    canvas?.remove();
    image = null;
    canvas = null;
  };

  const onDown = (event) => {
    if (!image) {
      return;
    }
    drag = { pointer: event.pointerId, startX: event.clientX - x, startY: event.clientY - y };
    frame.setPointerCapture(event.pointerId);
  };
  const onMove = (event) => {
    if (drag?.pointer === event.pointerId) {
      x = event.clientX - drag.startX;
      y = event.clientY - drag.startY;
      place();
    }
  };
  const onUp = () => { drag = null; };

  // Desenho aleatório (mas repetível pela semente): fundo em degradê, círculos e as iniciais.
  const generate = (seed, initials) => {
    let state = seed >>> 0;
    const random = () => {
      state = (state + 0x6d2b79f5) >>> 0;
      let t = state;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
    const hue = Math.floor(random() * 360);
    const ctx = canvas.getContext("2d");
    const gradient = ctx.createLinearGradient(0, 0, size, size);
    gradient.addColorStop(0, `hsl(${hue} 70% 58%)`);
    gradient.addColorStop(1, `hsl(${(hue + 60 + random() * 90) % 360} 65% 38%)`);
    ctx.fillStyle = gradient;
    ctx.fillRect(0, 0, size, size);
    const shapes = 3 + Math.floor(random() * 4);
    for (let i = 0; i < shapes; i++) {
      ctx.beginPath();
      ctx.fillStyle = `hsl(${(hue + random() * 180) % 360} 80% ${55 + random() * 25}% / ${0.18 + random() * 0.3})`;
      ctx.arc(random() * size, random() * size, 30 + random() * 110, 0, Math.PI * 2);
      ctx.fill();
    }
    if (initials) {
      ctx.fillStyle = "rgba(255, 255, 255, 0.94)";
      ctx.font = `600 ${initials.length > 1 ? 96 : 116}px "Segoe UI", sans-serif`;
      ctx.textAlign = "center";
      ctx.textBaseline = "middle";
      ctx.shadowColor = "rgba(0, 0, 0, 0.25)";
      ctx.shadowBlur = 12;
      ctx.fillText(initials, size / 2, size / 2 + 6);
    }
  };

  return {
    attach(element) {
      frame = element;
      frame.addEventListener("pointerdown", onDown);
      frame.addEventListener("pointermove", onMove);
      frame.addEventListener("pointerup", onUp);
      frame.addEventListener("pointercancel", onUp);
    },

    detach() {
      release();
      frame?.removeEventListener("pointerdown", onDown);
      frame?.removeEventListener("pointermove", onMove);
      frame?.removeEventListener("pointerup", onUp);
      frame?.removeEventListener("pointercancel", onUp);
      frame = null;
    },

    // A foto escolhida no campo de arquivo; responde se deu para abrir como imagem.
    async open(input) {
      const file = input.files?.[0];
      input.value = "";
      if (!file || !frame) {
        return false;
      }
      release();
      url = URL.createObjectURL(file);
      const img = new Image();
      img.className = "avatar-editor__image";
      img.alt = "";
      img.draggable = false;
      try {
        img.src = url;
        await img.decode();
      } catch {
        release();
        return false;
      }
      image = img;
      zoom = 1;
      const { width, height } = scaled();
      x = (size - width) / 2;
      y = (size - height) / 2;
      frame.appendChild(image);
      place();
      return true;
    },

    zoom(value) {
      if (!image) {
        return;
      }
      // Aproxima mantendo o centro do círculo no mesmo ponto da foto.
      const before = scaled();
      const cx = (size / 2 - x) / before.width;
      const cy = (size / 2 - y) / before.height;
      zoom = Math.min(4, Math.max(1, Number(value) || 1));
      const after = scaled();
      x = size / 2 - cx * after.width;
      y = size / 2 - cy * after.height;
      place();
    },

    generate(seed, initials) {
      if (!frame) {
        return;
      }
      release();
      canvas = document.createElement("canvas");
      canvas.className = "avatar-editor__image";
      canvas.width = size;
      canvas.height = size;
      frame.appendChild(canvas);
      generate(seed, initials);
    },

    // JPEG 256×256 do que está no círculo (o recorte da foto ou o desenho).
    async export() {
      if (!image && !canvas) {
        return null;
      }
      const out = document.createElement("canvas");
      out.width = size;
      out.height = size;
      const ctx = out.getContext("2d");
      ctx.fillStyle = "#1b2030";
      ctx.fillRect(0, 0, size, size);
      if (image) {
        const { width, height } = scaled();
        ctx.imageSmoothingQuality = "high";
        ctx.drawImage(image, x, y, width, height);
      } else {
        ctx.drawImage(canvas, 0, 0);
      }
      const blob = await new Promise((resolve) => out.toBlob(resolve, "image/jpeg", 0.9));
      return blob ? new Uint8Array(await blob.arrayBuffer()) : null;
    },
  };
})();
