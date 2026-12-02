// Theme toggle: follows the system until the visitor picks one.
(() => {
  const root = document.documentElement;
  const button = document.getElementById("theme");
  const systemLight = matchMedia("(prefers-color-scheme: light)");
  const current = () => root.dataset.theme || (systemLight.matches ? "light" : "dark");

  function sync() {
    const light = current() === "light";
    button.classList.toggle("is-light", light);
    button.setAttribute("aria-label", light ? "Switch to dark theme" : "Switch to light theme");
  }

  button.addEventListener("click", () => {
    const next = current() === "light" ? "dark" : "light";
    root.dataset.theme = next;
    try { localStorage.setItem("starlight-theme", next); } catch { /* private mode */ }
    sync();
  });
  systemLight.addEventListener?.("change", sync);
  sync();
})();

// The hero LCD works like the emulator's PPU: every frame is a 160x144 buffer of
// shade indices (0 = lightest, 3 = darkest) mapped through the selected DMG palette.
(() => {
  const PALETTES = {
    green:  ["#e0f8d0", "#88c070", "#346856", "#081820"],
    gray:   ["#ffffff", "#aaaaaa", "#555555", "#000000"],
    pocket: ["#c4cfa1", "#8b956d", "#4d533c", "#1f1f1f"],
    light:  ["#d8f8f0", "#6cc8b8", "#2c8078", "#0c3030"],
  };
  const W = 160, H = 144;
  const canvas = document.getElementById("lcd");
  const ctx = canvas.getContext("2d");
  const image = ctx.createImageData(W, H);
  const shades = new Uint8Array(W * H);
  const reduceMotion = matchMedia("(prefers-reduced-motion: reduce)");

  let rgb = toRgb(PALETTES.green);
  let title = null, subtitle = null;
  let start = performance.now();
  let frame = 0;

  // ----- Palette picker -----
  const radios = document.querySelectorAll('input[name="palette"]');
  const saved = readSaved();
  if (saved) {
    for (const r of radios) r.checked = r.value === saved;
  }
  setPalette(saved || "green");
  for (const r of radios) r.addEventListener("change", () => r.checked && setPalette(r.value, true));

  function setPalette(name, remember) {
    if (!PALETTES[name]) name = "green";
    rgb = toRgb(PALETTES[name]);
    if (remember) {
      try { localStorage.setItem("acidboy-palette", name); } catch { /* private mode */ }
    }
    if (title) draw(performance.now());
  }

  function readSaved() {
    try { return localStorage.getItem("acidboy-palette"); } catch { return null; }
  }

  function toRgb(hexes) {
    return hexes.map(h => [1, 3, 5].map(i => parseInt(h.slice(i, i + 2), 16)));
  }

  // ----- Text as 1-bit masks, so the LCD never shows in-between shades -----
  function mask(text, font) {
    const c = document.createElement("canvas");
    c.width = W; c.height = 40;
    const g = c.getContext("2d");
    g.font = font;
    g.textBaseline = "top";
    const width = Math.ceil(g.measureText(text).width);
    g.fillText(text, 0, 4);
    const data = g.getImageData(0, 0, W, 40).data;
    const bits = [];
    let top = 40, bottom = 0;
    for (let y = 0; y < 40; y++)
      for (let x = 0; x < width; x++)
        if (data[(y * W + x) * 4 + 3] >= 128) {
          bits.push([x, y]);
          if (y < top) top = y;
          if (y > bottom) bottom = y;
        }
    return { bits: bits.map(([x, y]) => [x, y - top]), width, height: bottom - top + 1 };
  }

  function stamp(m, ox, oy, shade) {
    for (const [x, y] of m.bits) {
      const px = ox + x, py = oy + y;
      if (px >= 0 && px < W && py >= 0 && py < H) shades[py * W + px] = shade;
    }
  }

  function rect(x0, y0, w, h, shade) {
    for (let y = Math.max(0, y0); y < Math.min(H, y0 + h); y++)
      for (let x = Math.max(0, x0); x < Math.min(W, x0 + w); x++)
        shades[y * W + x] = shade;
  }

  // ----- The scene -----
  const TITLE_Y = 30;

  function hill(x, t, base, amp, freq, phase) {
    return Math.round(base + amp * Math.sin(x * freq + phase + t * 0.0004));
  }

  function draw(now) {
    const t = reduceMotion.matches ? 1e9 : now - start;
    shades.fill(0);

    // Rolling hills along the bottom, back to front.
    for (let x = 0; x < W; x++) {
      const back = hill(x, t, 112, 5, 0.045, 1.3);
      const front = hill(x, t * 1.6, 124, 4, 0.07, 0);
      for (let y = back; y < H; y++) shades[y * W + x] = 1;
      for (let y = front; y < H; y++) shades[y * W + x] = 2;
    }

    // The title drops in from above and settles with a small bounce.
    const tx = Math.round((W - title.width) / 2);
    const fall = Math.min(1, t / 1100);
    const eased = fall < 1 ? 1 - Math.pow(1 - fall, 3) : 1;
    const bounce = fall < 1 ? 0 : Math.round(Math.max(0, 2 - (t - 1100) / 60) * Math.abs(Math.sin((t - 1100) / 40)));
    const ty = Math.round(-title.height + (TITLE_Y + title.height) * eased) - bounce;
    stamp(title, tx, ty, 3);

    if (t > 1300) {
      const sx = Math.round((W - subtitle.width) / 2);
      stamp(subtitle, sx, TITLE_Y + title.height + 8, 2);
    }

    // A drop of acid falls from the end of the title, over and over.
    if (t > 1600) {
      const dropX = tx + title.width - 3;
      const startY = TITLE_Y + title.height + 1;
      const groundY = hill(dropX, t, 112, 5, 0.045, 1.3);
      const cycle = 1800;
      const p = ((t - 1600) % cycle) / cycle;
      if (p < 0.25) {
        const grow = Math.ceil(p / 0.25 * 3);           // swelling under the letter
        rect(dropX, startY, 2, grow, 3);
      } else if (p < 0.7) {
        const q = (p - 0.25) / 0.45;
        const y = Math.round(startY + (groundY - startY - 4) * q * q);
        rect(dropX, y, 2, 4, 3);
        rect(dropX - 1, y + 2, 4, 2, 3);
      } else if (p < 0.85) {
        const s = Math.round((p - 0.7) / 0.15 * 4);       // splash
        rect(dropX - 2 - s, groundY - 2 - (s > 2 ? 0 : 1), 2, 2, 3);
        rect(dropX + 2 + s, groundY - 2 - (s > 2 ? 0 : 1), 2, 2, 3);
      }
    }

    const px = image.data;
    for (let i = 0; i < shades.length; i++) {
      const c = rgb[shades[i]];
      px[i * 4] = c[0]; px[i * 4 + 1] = c[1]; px[i * 4 + 2] = c[2]; px[i * 4 + 3] = 255;
    }
    ctx.putImageData(image, 0, 0);
  }

  function loop(now) {
    // The real screen refreshes at ~60 Hz; drawing every other frame keeps the motion chunky.
    if ((frame++ & 1) === 0) draw(now);
    if (!reduceMotion.matches) requestAnimationFrame(loop);
  }

  const ready = document.fonts && document.fonts.load
    ? Promise.all([document.fonts.load("24px Silkscreen"), document.fonts.load("8px Silkscreen")]).catch(() => {})
    : Promise.resolve();

  ready.then(() => {
    title = mask("AcidBoy", "24px Silkscreen, monospace");
    subtitle = mask("GAME BOY EMULATOR", "8px Silkscreen, monospace");
    start = performance.now();
    if (reduceMotion.matches) draw(start);
    else requestAnimationFrame(loop);
  });

  reduceMotion.addEventListener?.("change", () => {
    if (!title) return;
    if (reduceMotion.matches) draw(performance.now());
    else requestAnimationFrame(loop);
  });
})();
