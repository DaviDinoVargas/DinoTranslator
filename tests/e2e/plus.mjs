// Versão Plus de ponta a ponta (chamado por plus.ps1): node plus.mjs <portaDino> <portaAnna> [<portaDinoOutroComputador>]
const [portA, portB, portC] = process.argv.slice(2).map(Number);
const password = process.env.E2E_SENHA;
const server = process.env.E2E_SERVIDOR;

// PNG de verdade (faixas coloridas), gerado aqui para mandar como foto pela API.
async function png(width, height) {
  const { deflateSync } = await import("node:zlib");
  const table = Array.from({ length: 256 }, (_, n) => {
    let c = n;
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    return c >>> 0;
  });
  const crc = (buf) => { let c = 0xffffffff; for (const b of buf) c = table[(c ^ b) & 0xff] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
  const chunk = (type, data) => {
    const body = Buffer.concat([Buffer.from(type, "ascii"), data]);
    const out = Buffer.alloc(body.length + 8);
    out.writeUInt32BE(data.length, 0);
    body.copy(out, 4);
    out.writeUInt32BE(crc(body), body.length + 4);
    return out;
  };
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header[8] = 8; header[9] = 2;
  const rows = Buffer.alloc((width * 3 + 1) * height);
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const o = y * (width * 3 + 1) + 1 + x * 3;
      rows[o] = y < height / 3 ? 0 : 255; rows[o + 1] = y < height / 3 ? 156 : y < 2 * height / 3 ? 223 : 255; rows[o + 2] = y < height / 3 ? 59 : 0;
    }
  }
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]), chunk("IHDR", header), chunk("IDAT", deflateSync(rows)), chunk("IEND", Buffer.alloc(0))]);
}

// Conta pela API (como outro aparelho), para mandar arquivos sem o diálogo do Windows.
async function api(user) {
  const tokens = await (await fetch(`${server}/api/auth/login`, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify({ userName: user, password }) })).json();
  const auth = { authorization: `Bearer ${tokens.accessToken}` };
  return {
    async upload(channel, name, bytes) {
      const r = await fetch(`${server}/api/canais/${channel}/anexos`, { method: "POST", headers: { ...auth, "content-type": "application/octet-stream", "X-Nome-Arquivo": encodeURIComponent(name) }, body: bytes });
      if (!r.ok) throw new Error(`envio de ${name}: ${r.status} ${await r.text()}`);
      return r.json();
    },
    async send(channel, content, attachments) {
      const r = await fetch(`${server}/api/canais/${channel}/mensagens`, { method: "POST", headers: { ...auth, "content-type": "application/json" }, body: JSON.stringify({ content, attachments }) });
      if (!r.ok) throw new Error(`mensagem: ${r.status} ${await r.text()}`);
      return r.json();
    },
  };
}

async function connect(port) {
  for (let attempt = 0; attempt < 60; attempt++) {
    try {
      const targets = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
      const page = targets.find((t) => t.type === "page" && t.url.includes("0.0.0."));
      if (page) {
        const socket = new WebSocket(page.webSocketDebuggerUrl);
        await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
        let id = 0;
        const pending = new Map();
        // Erros da página (inclusive o "erro inesperado" do Blazor), para mostrar quando falhar.
        const errors = [];
        socket.onmessage = ({ data }) => {
          const message = JSON.parse(data);
          if (message.id && pending.has(message.id)) {
            pending.get(message.id)(message);
            pending.delete(message.id);
          } else if (message.method === "Runtime.consoleAPICalled" && message.params.type === "error") {
            errors.push(message.params.args.map((a) => a.value ?? a.description ?? "").join(" ").slice(0, 4000));
          } else if (message.method === "Runtime.exceptionThrown") {
            errors.push((message.params.exceptionDetails.exception?.description ?? message.params.exceptionDetails.text).slice(0, 4000));
          }
        };
        socket.onclose = () => {
          errors.push("conexão com o app fechou (o app caiu?)");
          for (const resolve of pending.values()) {
            resolve({ result: { exceptionDetails: { text: "app fechado" } } });
          }
          pending.clear();
        };
        const send = (method, params) => new Promise((resolve) => {
          const messageId = ++id;
          pending.set(messageId, resolve);
          socket.send(JSON.stringify({ id: messageId, method, params }));
        });
        const evaluate = async (expression) => {
          // userGesture: conta como clique da pessoa (a janela flutuante exige).
          const m = await send("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true, userGesture: true });
          if (m.result?.exceptionDetails) {
            throw new Error(JSON.stringify(m.result.exceptionDetails));
          }
          return m.result?.result?.value;
        };
        // Imagem só do conteúdo do app (a interface), nunca da tela do computador.
        const screenshot = async (path) => {
          const m = await send("Page.captureScreenshot", { format: "png" });
          const { writeFileSync } = await import("node:fs");
          writeFileSync(path, Buffer.from(m.result.data, "base64"));
        };
        // Janela menor que a tela: confere se o palco acompanha o tamanho.
        const resize = (width, height) => width
          ? send("Emulation.setDeviceMetricsOverride", { width, height, deviceScaleFactor: 1, mobile: false })
          : send("Emulation.clearDeviceMetricsOverride", {});
        // Tecla de verdade (como a pessoa apertando): modifiers 2 = Ctrl, 8 = Shift.
        const press = async (key, code, keyCode, modifiers = 0) => {
          await send("Input.dispatchKeyEvent", { type: "rawKeyDown", key, code, windowsVirtualKeyCode: keyCode, modifiers });
          await send("Input.dispatchKeyEvent", { type: "keyUp", key, code, windowsVirtualKeyCode: keyCode, modifiers });
        };
        await send("Runtime.enable", {});
        return { evaluate, screenshot, resize, press, errors, close: () => socket.close() };
      }
    } catch {
      // App ainda subindo.
    }
    await new Promise((r) => setTimeout(r, 500));
  }
  throw new Error(`sem página na porta ${port}`);
}

const waitFor = async (app, expression, what, ms = 30000) => {
  const start = Date.now();
  while (Date.now() - start < ms) {
    const value = await app.evaluate(expression).catch(() => null);
    if (value) {
      return value;
    }
    await new Promise((r) => setTimeout(r, 250));
  }
  throw new Error("tempo esgotado: " + what);
};

const click = (label, scope = "") => `(() => { const b = [...document.querySelectorAll('${scope} button')].find(b => (b.getAttribute('aria-label') || b.textContent).trim().startsWith(${JSON.stringify(label)})); if (!b || b.disabled) return false; b.click(); return true; })()`;
const type = (aria, value) => `(() => { const i = document.querySelector('[aria-label="${aria}"]'); if (!i || i.disabled) return false; i.value = ${JSON.stringify(value)}; i.dispatchEvent(new Event('input', { bubbles: true })); i.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`;
const submit = (aria) => `(() => { const i = document.querySelector('[aria-label="${aria}"]'); const f = i?.closest('form'); if (!f) return false; f.requestSubmit(); return true; })()`;
const text = (selector) => `document.querySelector(${JSON.stringify(selector)})?.textContent.replace(/\\s+/g, ' ').trim() || null`;
const messages = `[...document.querySelectorAll('.chat-message')].map(m => ({ autor: m.querySelector('.chat-message__author')?.textContent.trim(), texto: m.querySelector('.chat-message__text')?.textContent.trim(), original: m.querySelector('.chat-message__original')?.textContent.trim() || null }))`;

async function login(app, user) {
  await waitFor(app, `!!window.Blazor`, "Blazor", 60000);
  // Repete até chegar: logo na abertura o roteador ainda pode não estar pronto e a navegação se perde.
  // (e a URL pode mudar sem a tela mudar: alterna entre o início e a conta até o formulário aparecer).
  await waitFor(app, `(() => { if (document.querySelector('[aria-label="Usuário"]')) return true; Blazor.navigateTo(location.pathname === '/conta' ? '/' : '/conta'); return false; })()`, `tela da conta (${user})`, 60000);
  await waitFor(app, type("Usuário", user), `usuário (${user})`, 60000);
  await waitFor(app, type("Senha", password), `senha (${user})`);
  await waitFor(app, submit("Senha"), `entrar (${user})`);
  await waitFor(app, `!!document.querySelector('.plus')`, `tela Plus (${user})`, 30000);
  await waitFor(app, `document.querySelector('.plus')?.dataset.conectado === 'sim'`, `tempo real (${user})`, 30000);
}

const result = {};
const a = await connect(portA);
const b = await connect(portB);
try {
  await login(a, "dino");
  await login(b, "anna");

  // Dino cria o grupo e copia o convite.
  await waitFor(a, click("Criar ou entrar num grupo"), "abrir criar grupo");
  await waitFor(a, type("Nome do grupo", "Família"), "nome do grupo");
  await waitFor(a, submit("Nome do grupo"), "criar grupo");
  result.grupo_a = await waitFor(a, `document.querySelector('.plus__side-title')?.textContent.trim() === 'Família' && 'Família'`, "grupo aberto (A)", 20000);
  await waitFor(a, click("Convidar"), "convidar");
  const notice = await waitFor(a, text(".plus__notice span"), "convite", 15000);
  const code = /Convite(?: copiado)?: ([a-z0-9]{10})/.exec(notice)?.[1];
  result.convite = code;

  // Anna entra pelo convite.
  await waitFor(b, click("Criar ou entrar num grupo"), "abrir entrar no grupo (B)");
  await waitFor(b, type("Código do convite", `Entra aí: ${code}`), "código (B)");
  await waitFor(b, submit("Código do convite"), "entrar no grupo (B)");
  result.grupo_b = await waitFor(b, `document.querySelector('.plus__side-title')?.textContent.trim() === 'Família' && 'Família'`, "grupo aberto (B)", 20000);
  result.membros_a = await waitFor(a, `(() => { const n = document.querySelectorAll('.plus__members .person').length; return n >= 2 ? n : 0; })()`, "Anna nos membros (A)", 20000);

  // Conversa no #geral: cada um lê no próprio idioma.
  await waitFor(a, `document.querySelector('.chat__title')?.textContent.includes('#geral')`, "#geral aberto (A)", 15000);
  await waitFor(b, `document.querySelector('.chat__title')?.textContent.includes('#geral')`, "#geral aberto (B)", 15000);
  await waitFor(a, type("Escrever mensagem", "Oi, Anna! Tudo bem?"), "escrever (A)");
  await waitFor(a, submit("Escrever mensagem"), "enviar (A)");
  result.chat_em_b = await waitFor(b, `(() => { const m = ${messages}.find(m => m.original?.includes('Oi, Anna')); return m?.texto?.startsWith('[ru-RU]') ? m : null; })()`, "mensagem traduzida (B)", 20000);
  await waitFor(b, type("Escrever mensagem", "Привет, Дино!"), "escrever (B)");
  await waitFor(b, submit("Escrever mensagem"), "enviar (B)");
  result.chat_em_a = await waitFor(a, `(() => { const m = ${messages}.find(m => m.original?.includes('Привет')); return m?.texto?.startsWith('[pt-BR]') ? m : null; })()`, "resposta traduzida (A)", 20000);
  // Glossário do grupo: o Dino (dono) dá uma tradução fixa para o russo; a Anna lê com ela.
  await waitFor(a, click("Glossário do grupo"), "abrir glossário do grupo (A)");
  await waitFor(a, type("Termo do glossário", "Pão de Açúcar"), "termo (A)");
  await waitFor(a, type("Tradução do termo", "Сахарная Голова"), "tradução (A)");
  await waitFor(a, type("Idioma da tradução", "ru-RU"), "idioma (A)");
  await waitFor(a, submit("Termo do glossário"), "adicionar termo (A)");
  await waitFor(a, click("Salvar", ".plus-dialog"), "salvar glossário (A)");
  result.glossario_salvo = await waitFor(a, text(".glossary__saved"), "glossário salvo (A)", 10000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-glossario-dino.png`);
  }
  await waitFor(a, click("Fechar", ".plus-dialog"), "fechar glossário (A)");
  await waitFor(a, type("Escrever mensagem", "Vamos ao Pão de Açúcar amanhã?"), "escrever com termo (A)");
  await waitFor(a, submit("Escrever mensagem"), "enviar com termo (A)");
  result.glossario_em_b = await waitFor(b, `(() => { const m = ${messages}.find(m => m.original?.includes('Pão de Açúcar')); return m?.texto?.includes('Сахарная Голова') ? m.texto : null; })()`, "termo do glossário traduzido (B)", 20000);
  // Reação (Anna → mensagem do Dino), resposta com citação e menção (Dino → Anna), fixar e busca.
  const onMessage = (contains, selector) => `(() => { const m = [...document.querySelectorAll('.chat-message')].find(m => m.textContent.includes(${JSON.stringify(contains)})); const b = m?.querySelector(${JSON.stringify(selector)}); if (!b) return false; b.click(); return true; })()`;
  await waitFor(b, onMessage("Oi, Anna", 'button[aria-label="Reagir à mensagem"]'), "abrir reações (B)");
  await waitFor(b, onMessage("Oi, Anna", 'button[aria-label="Reagir com 👍"]'), "reagir 👍 (B)");
  result.reacao_em_a = await waitFor(a, `(() => { const m = [...document.querySelectorAll('.chat-message')].find(m => m.textContent.includes('Oi, Anna')); const r = m?.querySelector('.reaction'); return r ? r.textContent.replace(/\\s+/g, ' ').trim() : null; })()`, "reação vista (A)", 15000);
  await waitFor(a, onMessage("Привет", 'button[aria-label="Responder à mensagem"]'), "responder (A)");
  await waitFor(a, type("Escrever mensagem", "Que bom, @anna! Vamos marcar."), "escrever resposta (A)");
  await waitFor(a, submit("Escrever mensagem"), "enviar resposta (A)");
  result.resposta_em_b = await waitFor(b, `(() => { const m = [...document.querySelectorAll('.chat-message--mention')].find(m => m.textContent.includes('Vamos marcar')); const q = m?.querySelector('.chat-message__quote'); return q ? q.textContent.trim() : null; })()`, "resposta com citação e menção (B)", 15000);
  await waitFor(a, onMessage("Vamos marcar", 'button[aria-label="Fixar a mensagem"]'), "fixar (A)");
  result.fixada_em_b = await waitFor(b, `(() => { const m = [...document.querySelectorAll('.chat-message--pinned')].find(m => m.textContent.includes('Vamos marcar')); return m ? 'fixada' : null; })()`, "fixada vista (B)", 15000);
  await waitFor(b, type("Buscar mensagens", "marcar"), "buscar (B)");
  await waitFor(b, submit("Buscar mensagens"), "enviar busca (B)");
  result.busca_b = await waitFor(b, `(() => { const p = document.querySelector('.chat__panel[aria-label="Resultado da busca"]'); return p && p.querySelectorAll('.chat-message').length === 1 ? p.querySelector('.chat__panel-title').textContent.trim() : null; })()`, "resultado da busca (B)", 15000);

  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-grupo-dino.png`);
    await b.screenshot(`${process.env.E2E_SHOTS}-plus-grupo-anna.png`);
  }

  // Amizade e conversa direta.
  await waitFor(a, click("Amigos e conversas"), "início (A)");
  await waitFor(a, type("Adicionar amigo pelo usuário", "anna"), "adicionar amigo (A)");
  await waitFor(a, submit("Adicionar amigo pelo usuário"), "pedir amizade (A)");
  await waitFor(b, click("Amigos e conversas"), "início (B)");
  await waitFor(b, click("Aceitar Dino"), "aceitar (B)", 20000);
  await waitFor(b, click("Conversar com Dino"), "abrir conversa (B)", 20000);
  await waitFor(b, `!!document.querySelector('.chat')`, "conversa aberta (B)", 15000);
  await waitFor(b, type("Escrever mensagem", "Como está o tempo aí?"), "escrever direta (B)");
  await waitFor(b, submit("Escrever mensagem"), "enviar direta (B)");
  await waitFor(a, `!!document.querySelector('.person--unread') || !!document.querySelector('.person--on')`, "conversa nova (A)", 20000);
  await waitFor(a, `(() => { const p = [...document.querySelectorAll('.person--button')].find(p => p.textContent.includes('Anna')); if (!p) return false; p.click(); return true; })()`, "abrir conversa (A)");
  result.direta_em_a = await waitFor(a, `(() => { const m = ${messages}.find(m => m.original?.includes('Como está')); return m?.texto?.startsWith('[pt-BR]') ? m : null; })()`, "mensagem direta (A)", 20000);
  result.amigo_online_a = await a.evaluate(`!!document.querySelector('.presence--on')`);
  // Trecho: o Dino marca a mensagem da Anna, copia (original e tradução) e encaminha ao #geral do grupo.
  // A cópia é observada sem tocar na área de transferência de verdade deste computador.
  await a.evaluate(`window.dinoCopyText = async (t) => { window.__copiado = t; return true; }; true`);
  await waitFor(a, click("Selecionar mensagens"), "selecionar (A)");
  await waitFor(a, `(() => { const m = [...document.querySelectorAll('.chat-message')].find(m => m.textContent.includes('Como está')); const c = m?.querySelector('.chat-message__check'); if (!c) return false; c.click(); return true; })()`, "marcar (A)");
  await waitFor(a, click("Copiar", ".chat__selection"), "copiar trecho (A)");
  result.trecho_copiado_a = await waitFor(a, `window.__copiado || null`, "trecho copiado (A)", 5000);
  if (!result.trecho_copiado_a.includes("Como está o tempo aí?") || !result.trecho_copiado_a.includes("[pt-BR] [pt-BR] Como está")) {
    throw new Error("trecho copiado sem o original e a tradução");
  }
  await waitFor(a, click("Encaminhar", ".chat__selection"), "encaminhar (A)");
  await waitFor(a, click("Família · #geral", ".chat__panel"), "destino (A)", 15000);
  result.encaminhado_a = await waitFor(a, text(".chat__notice"), "aviso de encaminhado (A)", 10000);
  await waitFor(b, click("Grupo Família"), "abrir grupo (B)");
  result.encaminhado_em_b = await waitFor(b, `(() => { const m = ${messages}.find(m => m.original?.includes('Encaminhado de conversa com Anna')); return m?.texto?.startsWith('[ru-RU]') ? m.texto : null; })()`, "encaminhado traduzido (B)", 20000);
  // Aviso de mensagem nova: a Anna escreve no #geral; o Dino, na conversa direta, recebe o aviso e abre por ele.
  await waitFor(b, type("Escrever mensagem", "Alguém aí?"), "escrever no grupo (B)");
  await waitFor(b, submit("Escrever mensagem"), "enviar no grupo (B)");
  result.aviso_a = await waitFor(a, `(() => { const n = [...document.querySelectorAll('.alert')].find(n => n.textContent.includes('Alguém aí?')); return n ? n.querySelector('.alert__title').textContent.replace(/\s+/g, ' ').trim() : null; })()`, "aviso de mensagem (A)", 15000);
  result.aviso_traduzido_a = await waitFor(a, `(() => { const n = [...document.querySelectorAll('.alert')].find(n => n.textContent.includes('Alguém aí?')); const t = n?.querySelector('.alert__text')?.textContent.trim(); return t?.startsWith('[pt-BR]') ? t : null; })()`, "aviso traduzido (A)", 8000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-aviso-dino.png`);
  }
  await waitFor(a, `(() => { const n = [...document.querySelectorAll('.alert')].find(n => n.textContent.includes('Alguém aí?')); const b = n?.querySelector('.alert__open'); if (!b) return false; b.click(); return true; })()`, "abrir pelo aviso (A)");
  await waitFor(a, `document.querySelector('.chat__title')?.textContent.includes('#geral')`, "#geral pelo aviso (A)", 10000);
  // Ajustes da conversa: ler sem tradução e silenciar os avisos do #geral.
  await waitFor(a, click("Ajustes desta conversa"), "abrir ajustes (A)");
  await waitFor(a, type("Idioma de leitura desta conversa", "original"), "ler no original (A)");
  result.original_a = await waitFor(a, `(() => { const m = ${messages}.find(m => m.texto === 'Alguém aí?'); return m && !m.original ? 'sem tradução' : null; })()`, "mensagem no original (A)", 5000);
  await waitFor(a, type("Avisos desta conversa", "None"), "silenciar (A)");
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-ajustes-dino.png`);
  }
  await waitFor(a, click("Amigos e conversas"), "início (A)");
  await waitFor(a, `(() => { const p = [...document.querySelectorAll('.person--button')].find(p => p.textContent.includes('Anna')); if (!p) return false; p.click(); return true; })()`, "voltar à conversa (A)");
  await waitFor(a, `document.querySelector('.chat__title')?.textContent.trim() === 'Anna'`, "conversa direta de novo (A)", 10000);
  await waitFor(b, type("Escrever mensagem", "Ninguém responde"), "escrever de novo no grupo (B)");
  await waitFor(b, submit("Escrever mensagem"), "enviar de novo no grupo (B)");
  await new Promise((r) => setTimeout(r, 3000));
  result.silenciado_a = await a.evaluate(`![...document.querySelectorAll('.alert')].some(n => n.textContent.includes('Ninguém responde')) && 'sem aviso'`);
  if (!result.silenciado_a) {
    throw new Error("aviso apareceu numa conversa silenciada");
  }
  result.avisos_somem_a = await waitFor(a, `!document.querySelector('.alert') && 'sumiram'`, "avisos somem sozinhos (A)", 15000);
  await waitFor(b, click("Amigos e conversas"), "início de novo (B)");
  // Atalhos: F1 mostra a lista e Esc fecha; Ctrl+F vai para a busca.
  await a.press("F1", "F1", 112);
  result.atalhos_lista_a = await waitFor(a, `document.querySelectorAll('.shortcuts kbd').length`, "lista de atalhos (A)", 5000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-atalhos-dino.png`);
  }
  await a.press("Escape", "Escape", 27);
  await waitFor(a, `!document.querySelector('.shortcuts')`, "lista fechada (A)", 5000);
  await a.press("f", "KeyF", 70, 2);
  result.atalho_busca_a = await waitFor(a, `document.activeElement?.getAttribute('aria-label') === 'Buscar mensagens' && 'foco na busca'`, "Ctrl+F (A)", 5000);
  await waitFor(b, click("Conversar com Dino"), "voltar à conversa (B)", 20000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-direta-dino.png`);
  }

  // Ditado: o Dino dita (o microfone falso do WebView2 dá bipes, que o motor simulado "reconhece"),
  // para, revisa e manda; a Anna recebe traduzida como qualquer mensagem.
  const draft = `document.querySelector('[aria-label="Escrever mensagem"]')?.value || ''`;
  await waitFor(a, click("Ditar mensagem"), "ditar (A)");
  result.ditado_ouvindo_a = await waitFor(a, text(".chat__dictation"), "ditado ligado (A)", 30000);
  result.ditado_texto_a = await waitFor(a, `(() => { const v = ${draft}; return v.includes('trecho') ? v : null; })()`, "texto ditado (A)", 30000);
  await waitFor(a, click("Parar o ditado"), "parar ditado (A)");
  await waitFor(a, `!document.querySelector('.chat__dictation') && !document.querySelector('[aria-label="Escrever mensagem"]').readOnly`, "ditado parado (A)", 15000);
  const dictated = await a.evaluate(draft);
  await waitFor(a, submit("Escrever mensagem"), "enviar ditado (A)");
  result.ditado_em_b = await waitFor(b, `(() => { const m = ${messages}.find(m => m.original?.includes(${JSON.stringify("trecho")})); return m?.texto?.startsWith('[ru-RU]') ? m.texto : null; })()`, "mensagem ditada (B)", 20000);
  if (!result.ditado_em_b.includes(dictated.split(':')[0].replace('[pt-BR] ', ''))) {
    throw new Error(`ditado diferente: ${dictated} / ${result.ditado_em_b}`);
  }

  // Mensagem de voz: o Dino grava (microfone falso), confere e manda; a Anna recebe o áudio.
  await waitFor(a, click("Gravar mensagem de voz"), "gravar voz (A)");
  result.gravando_a = await waitFor(a, text(".chat__dictation"), "gravando (A)", 10000);
  await new Promise((r) => setTimeout(r, 2500));
  await waitFor(a, click("Pronto", ".chat__dictation"), "terminar a gravação (A)");
  result.voz_pronta_a = await waitFor(a, `(() => { const s = document.querySelector('.chat-upload .chat-upload__state')?.textContent.trim(); return s && s !== 'enviando…' ? s : null; })()`, "voz enviada (A)", 20000);
  await waitFor(a, submit("Escrever mensagem"), "mandar a voz (A)");
  await waitFor(a, `!document.querySelector('.chat-upload')`, "lista de anexos vazia (A)", 10000);
  const voice = `[...document.querySelectorAll('.chat-attachment--audio audio')].pop()`;
  result.voz_em_b = await waitFor(b, `(() => { const a = ${voice}; return a && a.readyState >= 1 && !a.error && isFinite(a.duration) ? a.duration.toFixed(1) + ' s' : null; })()`, "voz chegou com duração (B)", 20000);
  result.voz_toca_b = await waitFor(b, `(async () => { const a = ${voice}; await a.play(); await new Promise(r => setTimeout(r, 1200)); a.pause(); return a.currentTime > 0.5 ? 'tocou' : null; })()`, "voz toca (B)", 15000);
  // Foto e arquivo (mandados pela API, como de outro aparelho do Dino): a Anna vê a foto no chat,
  // abre em tela cheia e o arquivo aparece só para salvar.
  const direct = await a.evaluate(`document.querySelector('.chat')?.dataset.canal`);
  const dinoApi = await api("dino");
  const photo = await dinoApi.upload(direct, "praia.png", await png(320, 200));
  const notes = await dinoApi.upload(direct, "roteiro.txt", Buffer.from("Dia 1: praia\nDia 2: trilha\n"));
  await dinoApi.send(direct, "Fotos da viagem", [photo.id, notes.id]);
  result.foto_em_b = await waitFor(b, `(() => { const i = [...document.querySelectorAll('.chat-attachment--image img')].find(i => i.alt === 'praia.png'); return i?.complete && i.naturalWidth > 0 ? i.naturalWidth + 'x' + i.naturalHeight : null; })()`, "foto aparece (B)", 20000);
  result.arquivo_em_b = await waitFor(b, `(() => { const f = [...document.querySelectorAll('.chat-attachment--file')].find(f => f.textContent.includes('roteiro.txt')); return f?.querySelector('button')?.textContent.trim().startsWith('Salvar') ? f.textContent.replace(/\\s+/g, ' ').trim() : null; })()`, "arquivo aparece (B)", 10000);
  result.foto_em_a = await waitFor(a, `(() => { const i = [...document.querySelectorAll('.chat-attachment--image img')].find(i => i.alt === 'praia.png'); return i?.complete && i.naturalWidth > 0 ? 'vista' : null; })()`, "foto aparece (A)", 20000);
  await waitFor(b, click("Ver a foto praia.png"), "abrir a foto (B)");
  result.foto_tela_cheia_b = await waitFor(b, `document.querySelector('.chat-viewer img')?.naturalWidth > 0 && 'aberta'`, "foto em tela cheia (B)", 10000);
  if (process.env.E2E_SHOTS) {
    await b.screenshot(`${process.env.E2E_SHOTS}-plus-foto-anna.png`);
  }
  await b.press("Escape", "Escape", 27);
  await waitFor(b, `!document.querySelector('.chat-viewer')`, "foto fechada (B)", 5000);
  if (process.env.E2E_SHOTS) {
    await b.screenshot(`${process.env.E2E_SHOTS}-plus-anexos-anna.png`);
  }

  // Foto da conta: o Dino gera um desenho e salva; a Anna, na conversa com ele, vê a foto ao vivo.
  await a.evaluate(`Blazor.navigateTo('/configuracoes/foto'); true`);
  await waitFor(a, click("Gerar desenho"), "gerar desenho (A)", 15000);
  await waitFor(a, `!!document.querySelector('.avatar-editor__frame canvas')`, "desenho na tela (A)", 5000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-foto-editor-dino.png`);
  }
  await waitFor(a, click("Salvar", ".avatar-editor__actions"), "salvar a foto (A)");
  result.foto_conta_a = await waitFor(a, `document.querySelector('.chat__notice')?.textContent.includes('Foto salva') && (() => { const i = document.querySelector('.avatar-editor__current'); return i?.complete && i.naturalWidth === 256 ? 'salva 256x256' : null; })()`, "foto salva (A)", 15000);
  result.foto_conta_em_b = await waitFor(b, `(() => { const i = [...document.querySelectorAll('img.avatar--photo')].find(i => i.complete && i.naturalWidth === 256); return i ? document.querySelectorAll('img.avatar--photo').length + ' lugares' : null; })()`, "foto do Dino ao vivo (B)", 15000);
  if (process.env.E2E_SHOTS) {
    await b.screenshot(`${process.env.E2E_SHOTS}-plus-foto-conta-anna.png`);
  }
  await a.evaluate(`Blazor.navigateTo('/plus'); true`);
  await waitFor(a, click("Amigos e conversas"), "início de novo (A)", 15000);
  await waitFor(a, `(() => { const p = [...document.querySelectorAll('.person--button')].find(p => p.textContent.includes('Anna')); if (!p) return false; p.click(); return true; })()`, "voltar à conversa (A)", 15000);
  await waitFor(a, `!!document.querySelector('.chat') && !!document.querySelector('.plus__me-photo img.avatar--photo')`, "conversa e foto no rodapé (A)", 15000);

  // Fundo da câmera: o Dino escolhe o fundo Oceano na tela de dispositivos e a prévia já mostra.
  // A câmera falsa não tem pessoa, então o recorte deixa a imagem inteira com o fundo (azul).
  const blue = (selector) => `(() => { const v = document.querySelector(${JSON.stringify(selector)}); if (!v || v.readyState < 2 || !v.videoWidth) return null; const c = document.createElement('canvas'); c.width = 64; c.height = 36; const x = c.getContext('2d'); x.drawImage(v, 0, 0, 64, 36); let n = 0; const seen = []; for (const [px, py] of [[8, 6], [56, 6], [32, 18], [8, 30], [56, 30]]) { const [r, g, b] = x.getImageData(px, py, 1, 1).data; seen.push(r + ',' + g + ',' + b); if (b > 60 && b > r * 1.6 && b > g) n++; } return n >= 4 ? 'azul ' + seen.join(' ') : null; })()`;
  await a.evaluate(`Blazor.navigateTo('/configuracoes/dispositivos'); true`);
  await waitFor(a, `(() => { const s = [...document.querySelectorAll('select')].find(s => [...s.options].some(o => o.value === 'fundo-oceano')); if (!s || s.disabled) return false; s.value = 'fundo-oceano'; s.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`, "escolher o fundo (A)", 15000);
  result.fundo_ligado_a = await waitFor(a, `import('./js/devices.js').then(m => { const s = m.videoEffects(); return s.effect === 'fundo-oceano' && s.pipelines > 0 && s.device && s.fps > 5 ? s.device + ' ' + s.fps + ' fps' : (s.problem ? 'problema: ' + s.problem : null); })`, "recorte rodando (A)", 60000);
  if (result.fundo_ligado_a.startsWith("problema")) {
    throw new Error(`fundo da câmera: ${result.fundo_ligado_a}`);
  }
  result.fundo_previa_a = await waitFor(a, blue(".devices__preview video"), "prévia com o fundo (A)", 20000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-fundo-dino.png`);
  }
  await a.evaluate(`Blazor.navigateTo('/plus'); true`);
  await waitFor(a, click("Amigos e conversas"), "início de novo (A)", 15000);
  await waitFor(a, `(() => { const p = [...document.querySelectorAll('.person--button')].find(p => p.textContent.includes('Anna')); if (!p) return false; p.click(); return true; })()`, "voltar à conversa (A)", 15000);
  await waitFor(a, `!!document.querySelector('.chat')`, "conversa de novo (A)", 15000);

  // Chamada pela conta: o Dino liga da conversa direta e a Anna atende pelo aviso.
  await waitFor(a, click("Ligar para"), "ligar (A)");
  result.chamando_a = await waitFor(a, text(".direct-call__title"), "chamando (A)", 10000);
  result.tocando_b = await waitFor(b, text(".direct-call--incoming .direct-call__title"), "aviso de chamada (B)", 15000);
  if (process.env.E2E_SHOTS) {
    await b.screenshot(`${process.env.E2E_SHOTS}-plus-tocando-anna.png`);
  }
  await waitFor(b, click("Atender"), "atender (B)");
  // Conectou: os dois na tela da chamada, com o mesmo código de segurança.
  const digits = `location.pathname === '/chamada' && document.querySelector('.call__digits')?.textContent.trim()`;
  const digitsA = await waitFor(a, digits, "chamada aberta (A)", 30000);
  const digitsB = await waitFor(b, digits, "chamada aberta (B)", 30000);
  result.mesmo_codigo = digitsA === digitsB ? digitsA : `${digitsA} ≠ ${digitsB}`;
  result.aviso_sumiu_a = await a.evaluate(`!document.querySelector('.direct-call')`);
  // O fundo vai na chamada: a Anna recebe a câmera do Dino já com o fundo, e a prévia dele também mostra.
  result.fundo_em_b = await waitFor(b, blue(".tile--other video"), "câmera do Dino com o fundo (B)", 30000);
  result.fundo_proprio_a = await waitFor(a, blue(".tile--me video"), "prévia da chamada com o fundo (A)", 15000);
  if (process.env.E2E_SHOTS) {
    await b.screenshot(`${process.env.E2E_SHOTS}-plus-fundo-anna.png`);
  }
  // Ctrl+D desliga e liga o microfone, como o botão.
  const mic = `document.querySelector('.call__dock .dock-button')`;
  await waitFor(a, `${mic} && !${mic}.disabled`, "microfone liberado (A)", 30000);
  const micBefore = await a.evaluate(`${mic}.getAttribute('aria-pressed')`);
  await a.press("d", "KeyD", 68, 2);
  result.atalho_microfone_a = await waitFor(a, `(() => { const v = ${mic}.getAttribute('aria-pressed'); return v !== ${JSON.stringify(micBefore)} && (v === 'true' ? 'ligado' : 'mudo'); })()`, "Ctrl+D (A)", 5000);
  await a.press("d", "KeyD", 68, 2);
  await waitFor(a, `${mic}.getAttribute('aria-pressed') === ${JSON.stringify(micBefore)}`, "Ctrl+D de novo (A)", 5000);
  // Ata: o Dino liga; os dois veem o aviso. Na chamada o supressor de ruído corta os bipes do
  // microfone falso, então a fala da ata vem pela conversa escrita (que também entra nela).
  await waitFor(a, click("Ata"), "ligar a ata (A)");
  result.ata_a = await waitFor(a, text(".call__minutes"), "aviso da ata (A)", 10000);
  result.ata_b = await waitFor(b, text(".call__minutes"), "aviso da ata (B)", 10000);
  await waitFor(a, `(() => { const i = document.querySelector('input[aria-label="Escrever para Anna"]'); if (!i || i.disabled) return false; i.value = 'Anotem: reunião na sexta.'; i.dispatchEvent(new Event('input', { bubbles: true })); return true; })()`, "escrever na chamada (A)", 20000);
  await waitFor(a, submit("Escrever para Anna"), "mandar na chamada (A)");
  // Logo no começo da chamada a mensagem escrita já sai traduzida (o texto não espera a mídia).
  result.fala_escrita_b = await waitFor(b, `(() => { const t = document.querySelector('.conversation')?.textContent || ''; return t.includes('[ru-RU] Anotem: reunião na sexta.') ? 'traduzida' : null; })()`, "fala escrita traduzida (B)", 20000);
  // Encerrar volta às conversas; do outro lado aparece que acabou.
  await waitFor(a, click("Encerrar"), "encerrar (A)");
  result.voltou_a = await waitFor(a, `location.pathname === '/plus' && 'plus'`, "volta às conversas (A)", 15000);
  result.ata_guardada_a = await waitFor(a, text(".minutes-toast span"), "ata guardada (A)", 10000);
  await waitFor(a, click("Ver a ata"), "ver a ata (A)");
  result.ata_falas_a = await waitFor(a, `(() => { const n = document.querySelectorAll('.minutes__line').length; return n > 0 ? n : 0; })()`, "falas da ata (A)", 10000);
  result.ata_traducao_a = await waitFor(a, `document.querySelector('.minutes__translation')?.textContent.trim().startsWith('[ru-RU]') && document.querySelector('.minutes__translation').textContent.trim()`, "tradução na ata (A)", 5000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-ata-dino.png`);
  }
  result.fim_b = await waitFor(b, `document.querySelector('.call__problem')?.textContent.includes('encerrou') && document.querySelector('.call__problem').textContent.replace(/\\s+/g, ' ').trim()`, "aviso de fim (B)", 15000);
  // Tema (Plus): o Dino escolhe Ametista e a cor de destaque da janela muda.
  await a.evaluate(`Blazor.navigateTo('/configuracoes/aparencia'); true`);
  await waitFor(a, click("Tema Ametista"), "escolher tema (A)", 15000);
  result.tema_a = await waitFor(a, `getComputedStyle(document.documentElement).getPropertyValue('--azul').trim() === '#7a5af8' && 'ametista'`, "tema aplicado (A)", 5000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-tema-dino.png`);
  }
  // Outro computador do Dino (mesma conta, outra instância do servidor): o tema e os ajustes
  // chegam, o que ele leu num computador conta como lido no outro, e as mudanças vão ao vivo.
  if (portC) {
    const c = await connect(portC);
    try {
      const accent = `getComputedStyle(document.documentElement).getPropertyValue('--azul').trim()`;
      const dot = `document.querySelector('.rail-item[aria-label="Grupo Família"] .rail-item__dot')`;
      await login(c, "dino");
      result.tema_c = await waitFor(c, `${accent} === '#7a5af8' && 'ametista'`, "tema no outro computador (C)", 15000);
      // O "Ninguém responde" do #geral o Dino ainda não leu: aparece como não lido aqui também.
      result.nao_lida_c = await waitFor(c, `!!${dot} && 'não lida'`, "não lida no outro computador (C)", 15000);
      await a.evaluate(`Blazor.navigateTo('/plus'); true`);
      await waitFor(a, click("Grupo Família"), "abrir o grupo (A)", 15000);
      result.lida_c = await waitFor(c, `!${dot} && 'lida'`, "lida em tempo real (C)", 15000);
      await a.evaluate(`Blazor.navigateTo('/configuracoes/aparencia'); true`);
      await waitFor(a, click("Tema Aurora"), "trocar o tema (A)", 15000);
      result.tema_ao_vivo_c = await waitFor(c, `${accent} === '#0f9d7a' && 'aurora'`, "tema ao vivo (C)", 15000);
      await waitFor(c, click("Grupo Família"), "abrir o grupo (C)");
      result.ajuste_c = await waitFor(c, `(() => { const m = ${messages}.find(m => m.texto === 'Alguém aí?'); return m && !m.original ? 'sem tradução' : null; })()`, "ajuste da conversa (C)", 15000);
      if (process.env.E2E_SHOTS) {
        await c.screenshot(`${process.env.E2E_SHOTS}-plus-outro-computador.png`);
      }
    } finally {
      c.close();
    }
  }
  // Conversa escrita da chamada em grupo: os dois no canal de voz "Conversa" do grupo; o Dino
  // escreve no painel ao lado e a Anna, com o painel fechado, vê o contador e lê traduzido.
  // Abrir o grupo seleciona o #geral quando termina de carregar: clica no canal de voz até ele ficar.
  const voiceChannel = `(() => { if (document.querySelector('.voice')) return true; [...document.querySelectorAll('button.channel')].find(c => c.textContent.trim().startsWith('Conversa'))?.click(); return false; })()`;
  for (const [app, who] of [[a, "A"], [b, "B"]]) {
    await app.evaluate(`Blazor.navigateTo('/plus'); true`);
    await waitFor(app, click("Grupo Família"), `abrir o grupo (${who})`, 15000);
    await waitFor(app, `document.querySelector('.chat__title')?.textContent.includes('#geral')`, `grupo aberto de novo (${who})`, 15000);
    await waitFor(app, voiceChannel, `canal de voz (${who})`, 15000);
  }
  await waitFor(a, click("Abrir a conversa escrita"), "abrir a conversa da chamada (A)");
  await waitFor(a, `!!document.querySelector('.voice__chat [aria-label="Escrever mensagem"]')`, "conversa da chamada aberta (A)", 10000);
  await waitFor(a, type("Escrever mensagem", "Entro na chamada em um minuto"), "escrever na chamada (A)");
  await waitFor(a, submit("Escrever mensagem"), "enviar na chamada (A)");
  result.conversa_chamada_contador_b = await waitFor(b, text(".voice__chat-badge"), "contador de mensagens (B)", 20000);
  result.aviso_chamada_b = await waitFor(b, `(() => { const n = [...document.querySelectorAll('.alert')].find(n => n.textContent.includes('Entro na chamada')); const t = n?.querySelector('.alert__title')?.textContent.replace(/\\s+/g, ' ').trim(); return t && !t.includes('#') ? t : null; })()`, "aviso sem # do canal de voz (B)", 10000);
  await waitFor(b, click("Abrir a conversa escrita"), "abrir a conversa da chamada (B)");
  result.conversa_chamada_b = await waitFor(b, `(() => { const m = ${messages}.find(m => m.original?.includes('Entro na chamada')); return m?.texto?.startsWith('[ru-RU]') ? m.texto : null; })()`, "mensagem da chamada traduzida (B)", 20000);
  result.contador_zerado_b = await b.evaluate(`!document.querySelector('.voice__chat-badge')`);
  if (process.env.E2E_SHOTS) {
    await b.screenshot(`${process.env.E2E_SHOTS}-plus-conversa-chamada-anna.png`);
  }
  // Assistente do Pro (o servidor usa o provedor falso): o Dino liga a assistente, resume a ata da chamada e usa a
  // Assistente na conversa direta com a Anna; desligada na conversa, a tradução volta a ser a local.
  await a.evaluate(`Blazor.navigateTo('/configuracoes/assistente'); true`);
  await waitFor(a, click("Li e quero ligar a assistente"), "ligar a assistente (A)", 15000);
  result.assistente_ligada_a = await waitFor(a, text(".assistant-settings .chat__notice"), "Assistente ligada (A)", 10000);
  result.assistente_creditos_a = await waitFor(a, text(".assistant-settings__left"), "créditos da assistente (A)", 5000);
  result.assistente_provedor_a = await waitFor(a, text(".assistant-settings__meta strong"), "provedor no aceite (A)", 5000);
  // Perfil linguístico: guarda, confere depois de reabrir a tela e apaga.
  const profileField = (label) => `[...document.querySelectorAll('.assistant-settings__profile .field')].find(f => f.querySelector('.field__label')?.textContent.startsWith(${JSON.stringify(label)}))?.querySelector('input, select')`;
  const fill = (label, value) => `(() => { const i = ${profileField(label)}; if (!i) return false; i.value = ${JSON.stringify(value)}; i.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`;
  await waitFor(a, fill("Formalidade", "informal"), "formalidade do perfil (A)", 10000);
  await waitFor(a, fill("Região", "Rio de Janeiro"), "região do perfil (A)", 5000);
  await waitFor(a, fill("Palavras", "valeu, bora"), "palavras do perfil (A)", 5000);
  await waitFor(a, click("Guardar o perfil"), "guardar o perfil (A)", 5000);
  result.assistente_perfil_a = await waitFor(a, `(() => { const n = document.querySelector('.assistant-settings__profile .chat__notice'); return n?.textContent.includes('Perfil guardado') ? n.textContent.trim() : null; })()`, "perfil guardado (A)", 10000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-assistente-dino.png`);
  }
  await a.evaluate(`Blazor.navigateTo('/'); true`);
  await waitFor(a, `location.pathname === '/'`, "voltar ao início (A)", 5000);
  await a.evaluate(`Blazor.navigateTo('/configuracoes/assistente'); true`);
  result.assistente_perfil_relido_a = await waitFor(a, `(() => { const r = ${profileField("Região")}; const w = ${profileField("Palavras")}; return r?.value ? r.value + ' | ' + w?.value : null; })()`, "perfil relido (A)", 10000);
  await waitFor(a, click("Apagar o perfil"), "apagar o perfil (A)", 5000);
  result.assistente_perfil_apagado_a = await waitFor(a, `(() => { const n = document.querySelector('.assistant-settings__profile .chat__notice'); return n?.textContent.includes('apagado') && !${profileField("Região")}?.value ? n.textContent.trim() : null; })()`, "perfil apagado (A)", 10000);
  await a.evaluate(`Blazor.navigateTo('/atas'); true`);
  await waitFor(a, `(() => { const r = document.querySelector('.minutes .setting-row'); if (!r) return false; r.click(); return true; })()`, "abrir a ata (A)", 10000);
  await waitFor(a, click("Resumir com a assistente"), "resumir a ata (A)", 10000);
  result.resumo_a = await waitFor(a, text(".minutes__summary-text"), "resumo da ata (A)", 30000);
  result.resumo_tarefa_a = await waitFor(a, text(".minutes__tasks li"), "tarefa do resumo (A)", 5000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-resumo-dino.png`);
  }
  const openDirect = (app, name, who) => waitFor(app, `(() => { if (document.querySelector('.chat__title')?.textContent.trim() === ${JSON.stringify(name)}) return true; const p = [...document.querySelectorAll('.person--button')].find(p => p.textContent.includes(${JSON.stringify(name)})); if (!p) { [...document.querySelectorAll('button')].find(b => (b.getAttribute('aria-label') || '').startsWith('Amigos e conversas'))?.click(); return false; } p.click(); return false; })()`, `conversa direta (${who})`, 20000);
  for (const [app, name, who] of [[a, "Anna", "A"], [b, "Dino", "B"]]) {
    await app.evaluate(`Blazor.navigateTo('/plus'); true`);
    await openDirect(app, name, who);
  }
  await waitFor(b, type("Escrever mensagem", "Пойдём в кино завтра?"), "escrever para a assistente (B)");
  await waitFor(b, submit("Escrever mensagem"), "enviar para a assistente (B)");
  result.assistente_traducao_a = await waitFor(a, `(() => { const m = [...document.querySelectorAll('.chat-message')].find(m => m.textContent.includes('Пойдём')); const t = m?.querySelector('.chat-message__text')?.textContent.trim(); return t?.startsWith('[Assistente pt-BR]') && m.querySelector('.chat-message__assistant') ? t : null; })()`, "tradução pela assistente (A)", 20000);
  await waitFor(a, onMessage("Пойдём", 'button[aria-label="Explicar a mensagem com a assistente"]'), "explicar (A)");
  result.assistente_explicacao_a = await waitFor(a, text(".chat-message__explanation"), "explicação (A)", 20000);
  await waitFor(a, click("Sugerir respostas com a assistente"), "sugerir respostas (A)", 10000);
  result.assistente_sugestoes_a = await waitFor(a, `(() => { const c = [...document.querySelectorAll('.chat__assistant-chip')].map(c => c.textContent.trim()); return c.length === 3 ? c : null; })()`, "sugestões (A)", 20000);
  await waitFor(a, click("Combinado!", ".chat__assistant-panel"), "usar sugestão (A)");
  result.assistente_sugestao_no_rascunho_a = await waitFor(a, `document.querySelector('[aria-label="Escrever mensagem"]')?.value === 'Combinado!' && 'Combinado!'`, "sugestão no rascunho (A)", 5000);
  await waitFor(a, type("Escrever mensagem", "eu chego às oito"), "rascunho para revisar (A)");
  await waitFor(a, click("Revisar a mensagem com a assistente"), "revisar (A)", 10000);
  result.assistente_revisao_a = await waitFor(a, text(".chat__assistant-text"), "revisão (A)", 20000);
  if (process.env.E2E_SHOTS) {
    await a.screenshot(`${process.env.E2E_SHOTS}-plus-assistente-chat-dino.png`);
  }
  await waitFor(a, click("Usar", ".chat__assistant-panel"), "usar a revisão (A)");
  await waitFor(a, `document.querySelector('[aria-label="Escrever mensagem"]')?.value === 'Eu chego às oito.'`, "revisão no rascunho (A)", 5000);
  await waitFor(a, submit("Escrever mensagem"), "enviar revisada (A)");
  result.assistente_revisada_em_b = await waitFor(b, `(() => { const m = ${messages}.find(m => m.original?.includes('Eu chego às oito.')); return m?.texto?.startsWith('[ru-RU]') ? m.texto : null; })()`, "mensagem revisada (B)", 20000);
  await waitFor(a, click("Ajustes desta conversa"), "ajustes da conversa direta (A)");
  await waitFor(a, type("Assistente nesta conversa", "desligada"), "desligar a assistente na conversa (A)");
  await waitFor(a, `!document.querySelector('button[aria-label="Sugerir respostas com a assistente"]')`, "Assistente desligada na conversa (A)", 10000);
  await waitFor(b, type("Escrever mensagem", "А потом поужинаем?"), "escrever sem assistente (B)");
  await waitFor(b, submit("Escrever mensagem"), "enviar sem assistente (B)");
  result.assistente_desligada_a = await waitFor(a, `(() => { const m = [...document.querySelectorAll('.chat-message')].find(m => m.textContent.includes('поужинаем')); const t = m?.querySelector('.chat-message__text')?.textContent.trim(); return t?.startsWith('[pt-BR]') && !m.querySelector('.chat-message__assistant') ? t : null; })()`, "tradução local com a assistente desligada (A)", 20000);
  if (result.mesmo_codigo !== digitsA) {
    throw new Error("códigos de segurança diferentes");
  }
  result.ok = true;
} catch (error) {
  result.ok = false;
  result.falha = String(error);
  if (process.env.E2E_SHOTS) {
    const limit = (p) => Promise.race([p, new Promise((r) => setTimeout(r, 5000))]);
    await limit(a.screenshot(`${process.env.E2E_SHOTS}-plus-falha-a.png`).catch(() => {}));
    await limit(b.screenshot(`${process.env.E2E_SHOTS}-plus-falha-b.png`).catch(() => {}));
  }
  result.erros_a = a.errors;
  result.erros_b = b.errors;
}
a.close();
b.close();
console.log(JSON.stringify(result, null, 2));
process.exitCode = result.ok ? 0 : 1;
