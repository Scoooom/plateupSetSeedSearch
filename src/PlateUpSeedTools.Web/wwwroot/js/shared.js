// Shared across all four pages (index, preview, search, explorer) - no page-specific DOM
// references here.

// Seeds can be any alphanumeric string up to 8 characters - the game's "friendly" alphabet
// (bdghjmqrtvwxy346789) is only used when it auto-generates a seed for display, it doesn't
// restrict what a typed/shared seed can contain. Case matters (the hash is case-sensitive), so
// this must NOT lowercase the input.
const VALID_SEED = /^[a-zA-Z0-9]{1,8}$/;

// Custom room/feature colors (set on the Seed Previewer page, stored in localStorage) are also
// mirrored into a cookie so the server can apply them to every rendered layout image - the
// explorer and search previews are plain <img src="/preview/.../seed.png"> with no `?colors=`.
// localStorage stays the source of truth; this just copies it. Called on every page load (so
// colors saved before the cookie existed get picked up from any page) and again by app.js
// whenever the player changes a color.
const COLOR_OVERRIDES_STORAGE_KEY = "plateup:colorOverrides";
const COLOR_COOKIE_NAME = "plateup_colors";

function syncColorCookie() {
  try {
    const raw = localStorage.getItem(COLOR_OVERRIDES_STORAGE_KEY);
    const overrides = raw ? JSON.parse(raw) : {};
    const secure = location.protocol === "https:" ? "; Secure" : "";
    if (overrides && Object.keys(overrides).length > 0) {
      document.cookie = `${COLOR_COOKIE_NAME}=${encodeURIComponent(JSON.stringify(overrides))}; Path=/; Max-Age=31536000; SameSite=Lax${secure}`;
    } else {
      document.cookie = `${COLOR_COOKIE_NAME}=; Path=/; Max-Age=0; SameSite=Lax${secure}`;
    }
  } catch {
    // localStorage/cookies unavailable - colors just won't reach the server-rendered images.
  }
}
syncColorCookie();

function validateSeed(seed) {
  if (!VALID_SEED.test(seed)) {
    return "Seed must be 1-8 alphanumeric characters.";
  }
  return null;
}

async function fetchSettings() {
  const response = await fetch("/api/settings");
  return response.json();
}

// Fills selectEl with <option>s from settings, preferring preferredSlug if it's one of them
// (falls back to banquet-hall, then to whatever's first).
function populateSettingSelect(selectEl, settings, preferredSlug) {
  selectEl.innerHTML = "";
  for (const setting of settings) {
    const option = document.createElement("option");
    option.value = setting.slug;
    option.textContent = setting.displayName;
    selectEl.appendChild(option);
  }
  const match =
    settings.find((s) => s.slug === preferredSlug) ?? settings.find((s) => s.slug === "banquet-hall");
  if (match) {
    selectEl.value = match.slug;
  }
}

// Only "normal" represents more than one real restaurant setting merged together (session 6's
// layout consolidation - see CLAUDE.md) - the other settings (banquet-hall, witch-hut,
// santa-workshop) each have exactly one real card pack (their own setting.json's unlockPackId, or
// the Default pack if unset), so overriding the card schedule away from that models a
// setting+schedule combination that can never happen in the real game (e.g. Banquet Hall never
// actually uses the Autumn pack). Locks the override back to "use the setting's own schedule" and
// disables the control whenever a non-normal setting is selected.
function updateCardPackLock(settingSelectEl, cardPackSelectEl) {
  const locked = settingSelectEl.value !== "normal";
  cardPackSelectEl.disabled = locked;
  if (locked) {
    cardPackSelectEl.value = "";
  }
  // Title tooltip alone is invisible on mobile (no hover) - dim the whole field-group so
  // "disabled" reads as a deliberate lock, not a broken control. The field-note sibling spells
  // out why it's locked.
  cardPackSelectEl.closest(".field-group")?.classList.toggle("locked", locked);
}

let cardInputCounter = 0;

function setDatalistOptions(datalist, names) {
  datalist.innerHTML = "";
  for (const name of names) {
    const option = document.createElement("option");
    option.value = name;
    datalist.appendChild(option);
  }
}

// The datalist backing a card input built by createCardInput below, looked up by stored id - NOT
// via the `list` attribute (createCardInput deliberately never sets one, see its own comment).
function datalistFor(input) {
  return document.getElementById(input.dataset.datalistId);
}

// Builds a free-text input for picking a card by name, backed by a <datalist> that holds the
// current candidate list (read elsewhere via datalistFor(input)), plus a hand-rolled suggestion
// dropdown rendered in plain DOM. The dropdown exists because the native <datalist> popup turned
// out to depend on the OS keyboard, not just the browser: confirmed on a real iPhone that
// suggestions show fine with Apple's stock keyboard but never appear at all with a third-party
// keyboard app (SwiftKey, Gboard, etc.), since those don't participate in Safari's own
// suggestion-strip UI - no code-level fix makes a native datalist popup appear there. This input
// deliberately never sets the `list` attribute at all, so no browser's own datalist popup can
// render and visually stack with this one on platforms where it otherwise would.
function createCardInput(className, idPrefix = "card") {
  const input = document.createElement("input");
  input.type = "text";
  input.className = `card-name-input ${className}`;
  input.autocomplete = "off";
  input.placeholder = "Card name";

  const datalistId = `${idPrefix}-datalist-${cardInputCounter++}`;
  input.dataset.datalistId = datalistId;
  const datalist = document.createElement("datalist");
  datalist.id = datalistId;

  const wrapper = document.createElement("div");
  wrapper.className = "card-input-wrapper";
  const suggestionsBox = document.createElement("div");
  suggestionsBox.className = "card-suggestions";
  suggestionsBox.hidden = true;
  wrapper.appendChild(input);
  wrapper.appendChild(suggestionsBox);

  function closeSuggestions() {
    suggestionsBox.hidden = true;
    suggestionsBox.innerHTML = "";
  }

  function openSuggestions() {
    if (input.disabled) {
      return;
    }
    const query = input.value.trim().toLowerCase();
    const options = [...datalist.options].map((option) => option.value);
    const matches = (query ? options.filter((name) => name.toLowerCase().includes(query)) : options);
    suggestionsBox.innerHTML = "";
    if (matches.length === 0) {
      suggestionsBox.hidden = true;
      return;
    }
    for (const name of matches) {
      const item = document.createElement("button");
      item.type = "button";
      item.className = "card-suggestion-item";
      item.textContent = name;
      // mousedown (not click) fires before the input would blur, and preventDefault stops that
      // blur from happening at all - so picking a suggestion can't race the blur-close below.
      item.addEventListener("mousedown", (event) => {
        event.preventDefault();
        input.value = name;
        closeSuggestions();
        input.dispatchEvent(new Event("change", { bubbles: true }));
      });
      suggestionsBox.appendChild(item);
    }
    suggestionsBox.hidden = false;
  }

  input.addEventListener("focus", openSuggestions);
  input.addEventListener("input", openSuggestions);
  input.addEventListener("blur", closeSuggestions);

  return { input, datalist, wrapper };
}

// Wires the Export/Import Settings dialog shared by search.html and explorer.html - a client-only
// base64(JSON) blob of the page's own settings object, no server round-trip. Both pages have identical dialog
// markup (#settings-io-dialog and friends) - this is the one place that behavior is written.
function setupSettingsIoDialog({
  exportButton, importButton, dialog, title, status, textarea,
  copyButton, applyButton, closeButton, buildExport, applyImport,
}) {
  function close() {
    dialog.close();
  }

  function setStatus(message, isError) {
    status.textContent = message;
    status.classList.toggle("error", Boolean(isError));
  }

  exportButton.addEventListener("click", () => {
    setStatus("", false);
    title.textContent = "Export Settings";
    textarea.value = btoa(JSON.stringify(buildExport()));
    textarea.readOnly = true;
    copyButton.hidden = false;
    applyButton.hidden = true;
    dialog.showModal();
    textarea.select();
  });

  importButton.addEventListener("click", () => {
    setStatus("", false);
    title.textContent = "Import Settings";
    textarea.value = "";
    textarea.readOnly = false;
    copyButton.hidden = true;
    applyButton.hidden = false;
    dialog.showModal();
    textarea.focus();
  });

  copyButton.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(textarea.value);
      setStatus("Copied to clipboard.", false);
    } catch {
      setStatus("Failed to copy - select the text and copy manually.", true);
    }
  });

  applyButton.addEventListener("click", async () => {
    let parsed;
    try {
      parsed = JSON.parse(atob(textarea.value.trim()));
    } catch {
      setStatus("That doesn't look like a valid exported settings string.", true);
      return;
    }
    try {
      await applyImport(parsed);
      close();
    } catch (err) {
      setStatus(err?.message ?? "Failed to apply these settings.", true);
    }
  });

  closeButton.addEventListener("click", close);
  dialog.addEventListener("click", (event) => {
    if (event.target === dialog) close();
  });
}

// ---- Shop season (event windows) ------------------------------------------------------------------
// The game's shop pool depends on the PLAYER's system date (Halloween Oct 12 - Nov 17, Christmas Dec 10 - Jan 5): it adds that event's
// appliances, which changes which seeds are OT Friendly / reach an achievement appliance. So "what season is it" is decided from THIS
// browser's date (not the server's) using the game's own window table (GET /api/search/seasons, with the same table baked in as a
// fallback), and the player can override it. The choice ("auto" or a season name) is a per-viewer convenience in localStorage.
const SEASON_STORAGE_KEY = "plateup:shopSeason";
const SEASON_FALLBACK = [
  { name: "normal", displayName: "Normal", windows: [] },
  { name: "halloween", displayName: "Halloween", windows: [{ startMonth: 10, startDay: 12, endMonth: 11, endDay: 17 }] },
  {
    name: "christmas",
    displayName: "Christmas",
    windows: [
      { startMonth: 12, startDay: 10, endMonth: 12, endDay: 31 },
      { startMonth: 1, startDay: 1, endMonth: 1, endDay: 5 },
    ],
  },
];
const MONTH_NAMES = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

function ordinal(n) {
  const teen = n % 100 >= 11 && n % 100 <= 13;
  const suffix = teen ? "th" : { 1: "st", 2: "nd", 3: "rd" }[n % 10] ?? "th";
  return `${n}${suffix}`;
}

const PUSeason = (() => {
  let seasons = SEASON_FALLBACK;
  const ready = fetch("/api/search/seasons")
    .then((r) => (r.ok ? r.json() : null))
    .then((json) => {
      if (Array.isArray(json) && json.length > 0) {
        seasons = json;
      }
    })
    .catch(() => {});

  const dayOfYear = (month, day, year) => Math.round((Date.UTC(year, month - 1, day) - Date.UTC(year, 0, 0)) / 86400000);

  function nameForDate(date) {
    const year = date.getFullYear();
    const today = dayOfYear(date.getMonth() + 1, date.getDate(), year);
    for (const season of seasons) {
      for (const w of season.windows) {
        if (dayOfYear(w.startMonth, w.startDay, year) <= today && today <= dayOfYear(w.endMonth, w.endDay, year)) {
          return season.name;
        }
      }
    }
    return "normal";
  }

  const find = (name) => seasons.find((s) => s.name === name);
  const displayName = (name) => find(name)?.displayName ?? name;
  // "December 10th to January 5th": a window that ends on Dec 31 and one that starts on Jan 1 are one stretch across New Year, so merge them.
  function windowsText(name) {
    const windows = [...(find(name)?.windows ?? [])];
    const ranges = [];
    for (const w of windows) {
      if (w.startMonth === 1 && w.startDay === 1 && windows.some((o) => o.endMonth === 12 && o.endDay === 31)) {
        continue; // folded into the window that ends on Dec 31
      }
      const wrapsInto = w.endMonth === 12 && w.endDay === 31 ? windows.find((o) => o.startMonth === 1 && o.startDay === 1) : null;
      const end = wrapsInto ?? w;
      ranges.push(
        `${MONTH_NAMES[w.startMonth - 1]} ${ordinal(w.startDay)} to ${MONTH_NAMES[end.endMonth - 1]} ${ordinal(end.endDay)}`);
    }
    return ranges.join(", ");
  }

  function getPreference() {
    try {
      const v = localStorage.getItem(SEASON_STORAGE_KEY);
      if (v === "auto" || (v && find(v))) {
        return v;
      }
    } catch {
      // storage unavailable - fall through to auto.
    }
    return "auto";
  }

  function setPreference(value) {
    try {
      localStorage.setItem(SEASON_STORAGE_KEY, value);
    } catch {
      // storage unavailable - the choice just won't persist.
    }
  }

  const realName = () => nameForDate(new Date());
  const effectiveName = () => {
    const pref = getPreference();
    return pref === "auto" ? realName() : pref;
  };

  return { ready, nameForDate, realName, effectiveName, getPreference, setPreference, displayName, windowsText };
})();

// Minimal event banner under the header on every page, only while a real event window is active for this browser's date.
PUSeason.ready.then(() => {
  const real = PUSeason.realName();
  const header = document.querySelector(".site-header");
  if (real === "normal" || !header || document.getElementById("season-banner")) {
    return;
  }

  const icon = real === "halloween" ? "\u{1F383}" : "\u{1F384}";
  const banner = document.createElement("div");
  banner.id = "season-banner";
  banner.className = `season-banner season-banner-${real}`;
  banner.setAttribute("role", "status");
  banner.textContent =
    `${icon} ${PUSeason.displayName(real)} event (${PUSeason.windowsText(real)}) - the shop has extra seasonal items, ` +
    `so Copy Desk Meta and achievement results are for this season.`;
  header.after(banner);
});

// ---- Copying links --------------------------------------------------------------------------------
// The whole page state travels in the URL; Copy link hands out a short is.gd version of it. The server makes and caches those
// (POST /api/shorten), and only ever on a click.

async function shortenPath(path) {
  try {
    const response = await fetch("/api/shorten", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ path }),
    });
    return response.ok ? (await response.json()).shortUrl : null;
  } catch {
    return null;
  }
}

// getTarget resolves to a path on this site, or to an already-short absolute URL.
async function copyShortLink(getTarget) {
  const link = (async () => {
    const target = await getTarget();
    if (!target.startsWith("/")) return target;
    return (await shortenPath(target)) ?? location.origin + target;
  })();
  let copied = true;
  try {
    // Safari only allows a clipboard write that starts during the click, so it gets the promise rather than the text.
    await navigator.clipboard.write([
      new ClipboardItem({ "text/plain": link.then((text) => new Blob([text], { type: "text/plain" })) }),
    ]);
  } catch {
    try {
      await navigator.clipboard.writeText(await link);
    } catch {
      copied = false;
    }
  }
  const url = await link;
  if (!copied) return `Couldn't copy automatically - here is the link: ${url}`;
  return url.startsWith(location.origin) ? "Copied the full link (shortening it failed)." : `Short link copied: ${url}`;
}
