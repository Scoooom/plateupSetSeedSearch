// Site settings (gear in the header) and the seasonal decorations they control. Everything here is a per-viewer convenience kept in
// localStorage - the page works identically without it (every access is try/caught, defaults apply).
//
//   decor:  "auto"      follow the visitor's own date (PUSeason.realName(): Halloween / Christmas event windows, else nothing)
//           "off"       never show the seasonal theme
//           "christmas" / "halloween"   force one (handy for looking at it out of season)
// A theme = a tinted page palette (html[data-season]), an illustrated scene under the header, hanging lights / candles, and page-wide
// falling snow / rising embers + bats (js/season-effects.js).
//   motion: "auto"      follow the OS "reduce motion" setting
//           "on" / "off"   force animation on or off (decorations stay visible, just still, when off)
(function () {
  const STORAGE_KEY = "plateup:sitePrefs";
  // [value, label, icon]
  const DECOR_CHOICES = [
    ["auto", "Live", "\u{1F4C5}"],
    ["off", "Off", "\u{1F6AB}"],
    ["christmas", "Winter", "\u{2744}\u{FE0F}"],
    ["halloween", "Halloween", "\u{1F383}"],
  ];
  const MOTION_CHOICES = [
    ["auto", "Auto"],
    ["on", "On"],
    ["off", "Off"],
  ];

  function load() {
    try {
      const parsed = JSON.parse(localStorage.getItem(STORAGE_KEY) || "{}");
      return {
        decor: DECOR_CHOICES.some(([v]) => v === parsed.decor) ? parsed.decor : "auto",
        motion: MOTION_CHOICES.some(([v]) => v === parsed.motion) ? parsed.motion : "auto",
      };
    } catch {
      return { decor: "auto", motion: "auto" };
    }
  }

  function save() {
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(prefs));
    } catch {
      // private window / blocked storage: the choice just lasts until the page is closed
    }
  }

  const prefs = load();
  const reducedMotionQuery = window.matchMedia ? window.matchMedia("(prefers-reduced-motion: reduce)") : null;
  let deco = null;
  let scene = null;
  let fx = null;
  let fxSeason = "";
  let resizeTimer = 0;

  function motionOn() {
    if (prefs.motion === "on") return true;
    if (prefs.motion === "off") return false;
    return !(reducedMotionQuery && reducedMotionQuery.matches);
  }

  function currentDecor() {
    if (prefs.decor === "off") return "normal";
    if (prefs.decor === "christmas" || prefs.decor === "halloween") return prefs.decor;
    return typeof PUSeason !== "undefined" ? PUSeason.realName() : "normal";
  }

  function bulbCount() {
    return Math.max(8, Math.ceil(window.innerWidth / 44));
  }

  function clearTheme() {
    for (const el of [deco, scene]) {
      if (el) el.remove();
    }
    deco = null;
    scene = null;
    if (fx) {
      fx.destroy();
      fx = null;
      fxSeason = "";
    }
    delete document.documentElement.dataset.season;
    document.documentElement.classList.remove("has-deco");
  }

  function renderDecor() {
    document.documentElement.dataset.motion = motionOn() ? "on" : "off";
    const season = currentDecor();
    const header = document.querySelector(".site-header");
    if (!header || (season !== "christmas" && season !== "halloween")) {
      clearTheme();
      return;
    }

    document.documentElement.dataset.season = season;
    document.documentElement.classList.add("has-deco");

    // Illustrated scene directly under the header (above the event banner).
    const narrow = window.innerWidth <= 640;
    if (!scene || scene.dataset.season !== season || scene.dataset.narrow !== String(narrow)) {
      if (scene) scene.remove();
      scene = document.createElement("div");
      scene.className = `season-scene season-scene-${season}`;
      scene.dataset.season = season;
      scene.dataset.narrow = String(narrow);
      scene.setAttribute("aria-hidden", "true");
      scene.innerHTML = typeof SeasonFx !== "undefined" ? SeasonFx.scene(season, narrow) : "";
    }
    header.after(scene);

    // Hanging lights / candles over the scene.
    if (!deco || deco.dataset.season !== season) {
      if (deco) deco.remove();
      deco = document.createElement("div");
      deco.setAttribute("aria-hidden", "true");
      deco.dataset.season = season;
      header.appendChild(deco);
    }

    deco.className = `season-deco season-deco-${season}`;
    const count = bulbCount();
    if (deco.childElementCount !== count) {
      deco.replaceChildren(
        ...Array.from({ length: count }, (_, i) => {
          const span = document.createElement("span");
          span.style.left = `calc(${((i + 0.5) / count) * 100}% - 4px)`;
          return span;
        })
      );
    }

    // Page-wide particles (snow / embers + bats).
    if (typeof SeasonFx !== "undefined" && (!fx || fxSeason !== season)) {
      if (fx) fx.destroy();
      fx = SeasonFx.createCanvasFx(season);
      fxSeason = season;
      document.body.prepend(fx.canvas);
    }

    if (fx) {
      fx.setAnimating(motionOn());
    }
  }

  function buildPanel() {
    const header = document.querySelector(".site-header-inner");
    if (!header || document.getElementById("site-settings-button")) {
      return;
    }

    const button = document.createElement("button");
    button.type = "button";
    button.id = "site-settings-button";
    button.className = "site-settings-button";
    button.setAttribute("aria-haspopup", "dialog");
    button.setAttribute("aria-expanded", "false");
    button.setAttribute("aria-controls", "site-settings-panel");
    button.innerHTML =
      '<span class="sr-only">Site settings</span>' +
      '<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">' +
      '<circle cx="12" cy="12" r="3.2"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.9l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.9-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.9.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.9 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.9l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.9.3h0a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.9-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.9v0a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z"/></svg>';

    const panel = document.createElement("div");
    panel.id = "site-settings-panel";
    panel.className = "site-settings-panel";
    panel.setAttribute("role", "dialog");
    panel.setAttribute("aria-label", "Site settings");
    panel.hidden = true;

    const title = document.createElement("div");
    title.className = "ss-title";
    title.textContent = "Site settings";
    panel.appendChild(title);

    // One group of radio inputs, drawn as option tiles (icon + label) or as a segmented control. The real <input type="radio"> stays in the
    // DOM (visually hidden) so arrow keys / focus / screen readers behave like a normal radio group.
    const addGroup = (legend, name, choices, hint, variant) => {
      const fieldset = document.createElement("fieldset");
      const lg = document.createElement("legend");
      lg.textContent = legend;
      fieldset.appendChild(lg);

      const options = document.createElement("div");
      options.className = variant === "tiles" ? "ss-grid" : "ss-seg";
      for (const [value, label, icon] of choices) {
        const row = document.createElement("label");
        row.className = "ss-option";
        const input = document.createElement("input");
        input.type = "radio";
        input.name = `site-${name}`;
        input.value = value;
        input.checked = prefs[name] === value;
        input.addEventListener("change", () => {
          prefs[name] = value;
          save();
          renderDecor();
        });
        const face = document.createElement("span");
        face.className = "ss-face";
        if (icon) {
          const ic = document.createElement("span");
          ic.className = "ss-icon";
          ic.setAttribute("aria-hidden", "true");
          ic.textContent = icon;
          face.appendChild(ic);
        }
        const text = document.createElement("span");
        text.textContent = label;
        face.appendChild(text);
        row.append(input, face);
        options.appendChild(row);
      }
      fieldset.appendChild(options);
      if (hint) {
        const p = document.createElement("p");
        p.className = "site-settings-hint";
        p.textContent = hint;
        fieldset.appendChild(p);
      }
      panel.appendChild(fieldset);
    };

    addGroup("Seasonal theme", "decor", DECOR_CHOICES, "Live follows today\u2019s date: winter around Christmas, Halloween around Halloween. A theme adds colours, scenery, and falling snow or embers and bats.", "tiles");
    addGroup("Animation", "motion", MOTION_CHOICES, "Auto follows your device\u2019s reduce-motion setting. Off keeps everything still.", "seg");

    const toggle = (open) => {
      panel.hidden = !open;
      button.setAttribute("aria-expanded", String(open));
    };

    button.addEventListener("click", (e) => {
      e.stopPropagation();
      toggle(panel.hidden);
    });
    document.addEventListener("click", (e) => {
      if (!panel.hidden && !panel.contains(e.target) && e.target !== button) {
        toggle(false);
      }
    });
    document.addEventListener("keydown", (e) => {
      if (e.key === "Escape" && !panel.hidden) {
        toggle(false);
        button.focus();
      }
    });

    // Last item of the header row (after the nav / hamburger); the popover hangs off the row.
    header.appendChild(button);
    header.appendChild(panel);
  }

  function init() {
    buildPanel();
    renderDecor();
    if (typeof PUSeason !== "undefined") {
      PUSeason.ready.then(renderDecor);
    }

    if (reducedMotionQuery) {
      const onChange = () => renderDecor();
      if (reducedMotionQuery.addEventListener) reducedMotionQuery.addEventListener("change", onChange);
      else if (reducedMotionQuery.addListener) reducedMotionQuery.addListener(onChange);
    }

    window.addEventListener("resize", () => {
      clearTimeout(resizeTimer);
      resizeTimer = window.setTimeout(() => {
        renderDecor();
        if (fx) fx.resize();
      }, 150);
    });
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init);
  } else {
    init();
  }
})();
