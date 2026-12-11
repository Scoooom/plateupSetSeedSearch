// Seasonal scenery + ambient effects, used by site-settings.js (window.SeasonFx). Purely decorative: everything is aria-hidden and
// pointer-events none. Scenes are inline SVG (so they scale to any width with preserveAspectRatio "slice"); the page-wide particles are
// one fixed canvas that is paused when the tab is hidden and drawn once, still, when animation is off.
(function () {
  // ---- Scenes ---------------------------------------------------------------------------------------------------------------------

  function stars(count, seedStart, maxY) {
    let out = "";
    let s = seedStart;
    const rnd = () => {
      s = (s * 16807) % 2147483647;
      return s / 2147483647;
    };
    for (let i = 0; i < count; i++) {
      out += `<circle class="fx-star" cx="${(rnd() * 1200).toFixed(0)}" cy="${(rnd() * maxY).toFixed(0)}" r="${(0.6 + rnd() * 1.1).toFixed(1)}" style="animation-delay:${(-rnd() * 5).toFixed(1)}s"/>`;
    }
    return out;
  }

  function pine(x, base, h, withLights) {
    const w = h * 0.55;
    const tier = (i, scale) => {
      const top = base - h + i * h * 0.26;
      const half = (w / 2) * scale;
      return `<polygon points="${x},${top} ${x - half},${top + h * 0.38} ${x + half},${top + h * 0.38}" fill="#0f3a2a"/>` +
        `<polygon points="${x},${top} ${x - half * 0.55},${top + h * 0.2} ${x + half * 0.55},${top + h * 0.2}" fill="#f4f9fb" opacity="0.9"/>`;
    };
    let g = `<rect x="${x - 3}" y="${base - h * 0.12}" width="6" height="${h * 0.14}" fill="#3b2a22"/>`;
    g += tier(0, 0.55) + tier(1, 0.8) + tier(2, 1);
    if (withLights) {
      const colors = ["#ff5a4d", "#ffd35e", "#6ee07f", "#69b7ff"];
      for (let i = 0; i < 7; i++) {
        const ty = base - h * 0.72 + i * h * 0.1;
        const tx = x + (i % 2 ? 1 : -1) * (i * 2.2 + 2);
        g += `<circle class="fx-bulb" cx="${tx.toFixed(1)}" cy="${ty.toFixed(1)}" r="2.2" fill="${colors[i % 4]}" style="animation-delay:${(-i * 0.6).toFixed(1)}s"/>`;
      }
    }
    return g;
  }

  function christmasScene(narrow) {
    // On narrow screens the scene is cropped to its middle by default; anchor to the right so the moon stays in view.
    return `<svg viewBox="0 0 1200 190" preserveAspectRatio="${narrow ? "xMaxYMax" : "xMidYMax"} slice" role="presentation" focusable="false">
<defs>
  <linearGradient id="fxXSky" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#08162b"/><stop offset="0.65" stop-color="#16405a"/><stop offset="1" stop-color="#2b6376"/></linearGradient>
  <radialGradient id="fxXMoon"><stop offset="0" stop-color="#fffbe6" stop-opacity="0.9"/><stop offset="1" stop-color="#fffbe6" stop-opacity="0"/></radialGradient>
</defs>
<rect width="1200" height="190" fill="url(#fxXSky)"/>
${stars(46, 7, 110)}
<circle cx="1010" cy="58" r="70" fill="url(#fxXMoon)"/><circle cx="1010" cy="58" r="26" fill="#f6f1dc"/><circle cx="1001" cy="52" r="5" fill="#e3dcc0" opacity="0.7"/><circle cx="1018" cy="66" r="3.5" fill="#e3dcc0" opacity="0.6"/>
<path d="M0 135 Q150 100 330 128 T700 118 T1000 126 T1200 112 V190 H0Z" fill="#a9c7d8" opacity="0.65"/>
${pine(90, 150, 70, false)}${pine(150, 152, 52, false)}${pine(820, 148, 66, false)}${pine(880, 150, 48, false)}${pine(1120, 150, 74, true)}
<path d="M0 150 Q200 128 420 148 T820 146 T1200 140 V190 H0Z" fill="#e6f0f6"/>
<g transform="translate(300 100)">
  <polygon points="-6,26 46,-4 98,26" fill="#2c2420"/><polygon points="-6,26 46,-4 98,26 90,28 46,2 2,28" fill="#f4f9fb"/>
  <rect x="4" y="26" width="84" height="44" fill="#4a3226"/>
  <rect class="fx-window" x="16" y="36" width="16" height="16" fill="#ffd27a"/><rect class="fx-window" x="58" y="36" width="16" height="16" fill="#ffd27a" style="animation-delay:-1.3s"/>
  <rect x="38" y="42" width="14" height="28" fill="#2a1b14"/>
  <rect x="70" y="-6" width="9" height="20" fill="#3a2a22"/><rect x="68" y="-9" width="13" height="4" fill="#f4f9fb"/>
</g>
${pine(560, 168, 80, true)}${pine(640, 170, 58, true)}${pine(480, 170, 44, false)}
<path d="M0 168 Q260 150 520 166 T1000 162 T1200 158 V190 H0Z" fill="#f7fbfd"/>
<path d="M0 182 Q300 170 600 181 T1200 176 V190 H0Z" fill="#ffffff"/>
</svg>`;
  }

  function pumpkin(x, y, r, delay) {
    return `<g transform="translate(${x} ${y})">
  <ellipse cx="0" cy="0" rx="${r}" ry="${r * 0.85}" fill="#e8741c"/><ellipse cx="${-r * 0.45}" cy="0" rx="${r * 0.5}" ry="${r * 0.85}" fill="#f08a2e" opacity="0.7"/>
  <rect x="-2" y="${-r * 1.02}" width="4" height="${r * 0.28}" fill="#3a5a1c"/>
  <g class="fx-flame" style="animation-delay:${delay}s" fill="#ffe27a">
    <polygon points="${-r * 0.5},${-r * 0.15} ${-r * 0.22},${-r * 0.4} ${-r * 0.1},${-r * 0.05}"/>
    <polygon points="${r * 0.5},${-r * 0.15} ${r * 0.22},${-r * 0.4} ${r * 0.1},${-r * 0.05}"/>
    <polygon points="${-r * 0.55},${r * 0.2} ${-r * 0.2},${r * 0.1} 0,${r * 0.3} ${r * 0.2},${r * 0.1} ${r * 0.55},${r * 0.2} ${r * 0.3},${r * 0.5} 0,${r * 0.4} ${-r * 0.3},${r * 0.5}"/>
  </g>
</g>`;
  }

  function tomb(x, y, w, h) {
    return `<path d="M${x} ${y} v${-h} a${w / 2} ${w / 2} 0 0 1 ${w} 0 v${h}Z" fill="#241a33"/>`;
  }

  function halloweenScene(narrow) {
    return `<svg viewBox="0 0 1200 190" preserveAspectRatio="${narrow ? "xMinYMax" : "xMidYMax"} slice" role="presentation" focusable="false">
<defs>
  <linearGradient id="fxHSky" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#140a24"/><stop offset="0.6" stop-color="#4a2260"/><stop offset="1" stop-color="#b8502a"/></linearGradient>
  <radialGradient id="fxHMoon"><stop offset="0" stop-color="#ffb347" stop-opacity="0.85"/><stop offset="1" stop-color="#ffb347" stop-opacity="0"/></radialGradient>
</defs>
<rect width="1200" height="190" fill="url(#fxHSky)"/>
${stars(30, 11, 90)}
<circle cx="190" cy="62" r="92" fill="url(#fxHMoon)"/><circle cx="190" cy="62" r="40" fill="#ffc15e"/><circle cx="176" cy="52" r="8" fill="#f2a63c" opacity="0.7"/><circle cx="204" cy="74" r="6" fill="#f2a63c" opacity="0.6"/><circle cx="198" cy="46" r="4" fill="#f2a63c" opacity="0.5"/>
<path d="M0 150 Q200 120 420 142 T820 138 T1200 130 V190 H0Z" fill="#2a1638"/>
<g fill="#160c22">
  <path d="M1010 160 V96 q-2 -20 -18 -34 M1010 118 q18 -10 32 -30 M1010 104 q-12 -6 -26 -24 M1042 88 q8 -2 14 -12 M992 62 q-4 -8 2 -18 M1042 88 q-4 8 -2 16"/>
  <path d="M1010 160 V96 Q1008 70 986 52 M1010 118 Q1030 108 1048 84 M1010 104 Q996 98 982 78" fill="none" stroke="#160c22" stroke-width="7" stroke-linecap="round"/>
  <path d="M986 52 Q980 40 988 30 M1048 84 Q1060 78 1062 64 M982 78 Q972 74 968 62" fill="none" stroke="#160c22" stroke-width="4" stroke-linecap="round"/>
</g>
<path d="M0 164 Q260 146 540 162 T1000 158 T1200 152 V190 H0Z" fill="#160c22"/>
${tomb(330, 166, 22, 26)}${tomb(372, 168, 18, 20)}${tomb(470, 166, 24, 30)}${tomb(700, 166, 20, 24)}${tomb(760, 168, 24, 28)}
<path d="M600 168 v-14 M610 168 v-14 M620 168 v-14 M630 168 v-14 M640 168 v-14 M650 168 v-14 M600 160 h50" stroke="#2c1a3b" stroke-width="2.5" fill="none"/>
${pumpkin(120, 160, 22, 0)}${pumpkin(168, 166, 15, -0.8)}${pumpkin(560, 164, 18, -1.6)}${pumpkin(880, 161, 24, -0.4)}${pumpkin(930, 167, 14, -1.1)}${pumpkin(1130, 163, 20, -0.6)}
<path d="M0 186 Q300 178 600 185 T1200 182 V190 H0Z" fill="#0c0616"/>
</svg>`;
  }

  // ---- Page-wide particles ---------------------------------------------------------------------------------------------------------

  function createCanvasFx(kind) {
    const canvas = document.createElement("canvas");
    canvas.className = `season-fx-canvas season-fx-${kind}`;
    canvas.setAttribute("aria-hidden", "true");
    const ctx = canvas.getContext("2d");
    let width = 0;
    let height = 0;
    let dpr = 1;
    let particles = [];
    let bats = [];
    let raf = 0;
    let last = 0;
    let running = false;

    const rand = (a, b) => a + Math.random() * (b - a);

    function resize() {
      dpr = Math.min(window.devicePixelRatio || 1, 2);
      width = window.innerWidth;
      height = window.innerHeight;
      canvas.width = Math.round(width * dpr);
      canvas.height = Math.round(height * dpr);
      canvas.style.width = `${width}px`;
      canvas.style.height = `${height}px`;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      const count = Math.round(Math.min(Math.max((width * height) / (kind === "christmas" ? 14000 : 22000), 30), 130));
      particles = Array.from({ length: count }, () => spawn(true));
      bats = kind === "halloween" ? Array.from({ length: width < 700 ? 2 : 4 }, () => spawnBat(true)) : [];
    }

    function spawn(anywhere) {
      if (kind === "christmas") {
        const r = rand(1, 3.2);
        return { x: rand(0, width), y: anywhere ? rand(-20, height) : rand(-30, -4), r, vy: rand(14, 34) * (0.5 + r / 3.2), drift: rand(8, 22), phase: rand(0, 6.28), a: rand(0.35, 0.9) };
      }
      // Halloween: embers drifting up, flickering.
      return { x: rand(0, width), y: anywhere ? rand(0, height) : height + rand(4, 30), r: rand(0.8, 2.4), vy: -rand(10, 32), drift: rand(6, 16), phase: rand(0, 6.28), a: rand(0.3, 0.85), flick: rand(2, 5) };
    }

    function spawnBat(anywhere) {
      const dir = Math.random() < 0.5 ? 1 : -1;
      return { x: anywhere ? rand(0, width) : dir > 0 ? -40 : width + 40, y: rand(70, Math.max(140, height * 0.35)), dir, speed: rand(60, 120), size: rand(7, 12), phase: rand(0, 6.28), bob: rand(0, 6.28) };
    }

    function drawBat(b, t) {
      const flap = Math.sin(t * 9 + b.phase);
      const w = b.size * (1.2 + flap * 0.5);
      const y = b.y + Math.sin(t * 1.6 + b.bob) * 14;
      ctx.save();
      ctx.translate(b.x, y);
      ctx.scale(b.dir, 1);
      ctx.fillStyle = "rgba(14, 8, 22, 0.92)";
      ctx.beginPath();
      ctx.moveTo(0, 0);
      ctx.quadraticCurveTo(w * 0.5, -b.size * (0.9 + flap * 0.5), w * 1.4, -b.size * 0.1 + flap * b.size * 0.3);
      ctx.quadraticCurveTo(w * 0.9, b.size * 0.15, w * 0.55, b.size * 0.15);
      ctx.quadraticCurveTo(w * 0.25, b.size * 0.55, 0, b.size * 0.3);
      ctx.quadraticCurveTo(-w * 0.25, b.size * 0.55, -w * 0.55, b.size * 0.15);
      ctx.quadraticCurveTo(-w * 0.9, b.size * 0.15, -w * 1.4, -b.size * 0.1 + flap * b.size * 0.3);
      ctx.quadraticCurveTo(-w * 0.5, -b.size * (0.9 + flap * 0.5), 0, 0);
      ctx.fill();
      ctx.beginPath();
      ctx.arc(0, b.size * 0.05, b.size * 0.28, 0, Math.PI * 2);
      ctx.fill();
      ctx.restore();
    }

    function draw(t) {
      ctx.clearRect(0, 0, width, height);
      for (const p of particles) {
        if (kind === "christmas") {
          ctx.fillStyle = `rgba(255, 255, 255, ${p.a})`;
          ctx.beginPath();
          ctx.arc(p.x + Math.sin(t * 0.8 + p.phase) * p.drift, p.y, p.r, 0, Math.PI * 2);
          ctx.fill();
        } else {
          const a = p.a * (0.55 + 0.45 * Math.sin(t * p.flick + p.phase));
          ctx.fillStyle = `rgba(255, ${150 + Math.round(p.r * 30)}, 60, ${a})`;
          ctx.shadowColor = "rgba(255, 140, 40, 0.8)";
          ctx.shadowBlur = 6;
          ctx.beginPath();
          ctx.arc(p.x + Math.sin(t * 0.7 + p.phase) * p.drift, p.y, p.r, 0, Math.PI * 2);
          ctx.fill();
          ctx.shadowBlur = 0;
        }
      }
      for (const b of bats) {
        drawBat(b, t);
      }
    }

    function step(now) {
      if (!running) return;
      const dt = Math.min((now - last) / 1000, 0.05);
      last = now;
      for (const p of particles) {
        p.y += p.vy * dt;
        if (kind === "christmas" ? p.y > height + 6 : p.y < -6) Object.assign(p, spawn(false));
      }
      bats.forEach((b, i) => {
        b.x += b.dir * b.speed * dt;
        if (b.x < -60 || b.x > width + 60) bats[i] = spawnBat(false);
      });
      draw(now / 1000);
      raf = requestAnimationFrame(step);
    }

    function start() {
      if (running) return;
      running = true;
      last = performance.now();
      raf = requestAnimationFrame(step);
    }

    function stop() {
      running = false;
      cancelAnimationFrame(raf);
    }

    function onVisibility() {
      if (document.hidden) stop();
      else if (animating) start();
    }

    let animating = false;
    resize();
    draw(0);
    document.addEventListener("visibilitychange", onVisibility);

    return {
      canvas,
      resize: () => {
        resize();
        draw(performance.now() / 1000);
      },
      setAnimating(on) {
        animating = on;
        if (on && !document.hidden) start();
        else {
          stop();
          draw(0); // a single still frame
        }
      },
      destroy() {
        stop();
        document.removeEventListener("visibilitychange", onVisibility);
        canvas.remove();
      },
    };
  }

  window.SeasonFx = { scene: (season, narrow) => (season === "christmas" ? christmasScene(!!narrow) : halloweenScene(!!narrow)), createCanvasFx };
})();
