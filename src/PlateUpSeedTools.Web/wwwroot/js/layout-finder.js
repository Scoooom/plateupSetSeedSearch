// Layout Finder (DEV only - the page and its API are gated server-side by the scooomDev cookie,
// see DevMode.cs). Upload/paste an HQ blueprint screenshot -> the server reads a draft layout ->
// the user corrects it here -> the server brute-forces current seeds for the closest layouts.
//
// Layout model (same as Engine/LayoutMatching/LayoutShape.cs): cols x rows grid, row 0 at the top.
//   tiles[r*cols+c]        0 none, 1 other room, 2 kitchen, 3 dining, 255 unknown type
//   hEdges[r*cols+c]       boundary on the TOP of tile (c,r); r = 0..rows
//   vEdges[r*(cols+1)+c]   boundary on the LEFT of tile (c,r); c = 0..cols
//   edge values            0 open, 1 wall, 2 door, 3 hatch, 4 front door, 255 unknown
(function () {
  const EDGE = { open: 0, wall: 1, door: 2, hatch: 3, front: 4, unknown: 255 };
  const TILE = { none: 0, other: 1, kitchen: 2, dining: 3, unknown: 255 };
  const INNER_CYCLE = [EDGE.open, EDGE.wall, EDGE.door, EDGE.hatch, EDGE.unknown];
  const OUTER_CYCLE = [EDGE.wall, EDGE.front, EDGE.unknown];
  const TILE_CYCLE = [TILE.unknown, TILE.kitchen, TILE.dining, TILE.other, TILE.none];
  const EDGE_CLASS = { 0: "open", 1: "wall", 2: "door", 3: "hatch", 4: "front", 255: "unknown" };
  const TILE_CLASS = { 0: "none", 1: "other", 2: "kitchen", 3: "dining", 255: "unknown" };
  const SVG_NS = "http://www.w3.org/2000/svg";

  const el = (id) => document.getElementById(id);
  const settingSelect = el("lf-setting");
  const fileInput = el("lf-file");
  const blankSizeSelect = el("lf-blank-size");
  const statusEl = el("lf-status");
  const warningsEl = el("lf-warnings");
  const editorSection = el("lf-editor-section");
  const editorSvg = el("lf-editor");
  const sizeLabel = el("lf-size-label");
  const rereadField = el("lf-reread-field");
  const rereadSelect = el("lf-reread-size");
  const viewPhotoBtn = el("lf-view-photo");
  const viewFlatBtn = el("lf-view-flat");
  const searchBtn = el("lf-search");
  const stopBtn = el("lf-stop");
  const progressEl = el("lf-progress");
  const resultsSection = el("lf-results-section");
  const resultsEl = el("lf-results");

  const state = {
    shape: null,
    photo: null, // { url, width, height, corners, file }
    view: "flat",
    sizes: [],
    jobId: null,
    pollTimer: null,
  };

  // ---- setup ----------------------------------------------------------------------------------

  async function init() {
    const settings = await fetchSettings();
    populateSettingSelect(settingSelect, settings, "normal");
    await loadSizes();
    settingSelect.addEventListener("change", loadSizes);
    fileInput.addEventListener("change", () => {
      if (fileInput.files && fileInput.files[0]) {
        recognize(fileInput.files[0]);
      }
    });
    document.addEventListener("paste", (event) => {
      const item = [...(event.clipboardData?.items ?? [])].find((i) => i.type.startsWith("image/"));
      if (item) {
        recognize(item.getAsFile());
      }
    });
    el("lf-blank").addEventListener("click", startBlank);
    viewPhotoBtn.addEventListener("click", () => setView("photo"));
    viewFlatBtn.addEventListener("click", () => setView("flat"));
    rereadSelect.addEventListener("change", () => {
      if (rereadSelect.value && state.photo) {
        const [cols, rows] = rereadSelect.value.split("x").map(Number);
        recognize(state.photo.file, { cols, rows });
      }
    });
    searchBtn.addEventListener("click", startSearch);
    stopBtn.addEventListener("click", stopSearch);
  }

  async function loadSizes() {
    const response = await fetch(`/api/dev/layout-finder/sizes?setting=${encodeURIComponent(settingSelect.value)}`);
    state.sizes = response.ok ? await response.json() : [];
    blankSizeSelect.innerHTML = "";
    for (const size of state.sizes) {
      blankSizeSelect.appendChild(option(`${size.cols}x${size.rows}`, `${size.name} — ${size.cols}×${size.rows}`));
    }
  }

  function option(value, text) {
    const o = document.createElement("option");
    o.value = value;
    o.textContent = text;
    return o;
  }

  function setStatus(text, isError = false) {
    statusEl.textContent = text;
    statusEl.classList.toggle("error", isError);
  }

  function setWarnings(list) {
    warningsEl.innerHTML = "";
    for (const w of list ?? []) {
      const li = document.createElement("li");
      li.textContent = w;
      warningsEl.appendChild(li);
    }
    warningsEl.hidden = !list || list.length === 0;
  }

  // ---- getting a layout -----------------------------------------------------------------------

  async function recognize(file, forcedSize) {
    if (!file) {
      return;
    }
    setStatus("Reading the blueprint…");
    const form = new FormData();
    form.append("image", file);
    form.append("setting", settingSelect.value);
    if (forcedSize) {
      form.append("cols", forcedSize.cols);
      form.append("rows", forcedSize.rows);
    }
    let data;
    try {
      const response = await fetch("/api/dev/layout-finder/recognize", { method: "POST", body: form });
      data = await response.json();
      if (!response.ok) {
        setStatus(data.error ?? "Couldn't read that image.", true);
        return;
      }
    } catch {
      setStatus("Couldn't reach the server.", true);
      return;
    }

    if (state.photo?.url && state.photo.file !== file) {
      URL.revokeObjectURL(state.photo.url);
    }
    state.photo = {
      file,
      url: state.photo?.file === file ? state.photo.url : URL.createObjectURL(file),
      width: data.imageWidth,
      height: data.imageHeight,
      corners: data.floorCorners,
    };
    state.shape = data.shape;
    setWarnings(data.warnings);
    setStatus(`Read a ${data.shape.cols}×${data.shape.rows} layout. Check it against your screenshot and fix anything that's wrong.`);
    populateReread();
    setView("photo");
  }

  function startBlank() {
    const [cols, rows] = blankSizeSelect.value.split("x").map(Number);
    if (!cols || !rows) {
      return;
    }
    state.photo = null;
    state.shape = blankShape(cols, rows);
    setWarnings([]);
    setStatus(`Blank ${cols}×${rows} grid - click boundaries to draw your layout.`);
    setView("flat");
  }

  function blankShape(cols, rows) {
    const shape = {
      cols,
      rows,
      tiles: new Array(cols * rows).fill(TILE.unknown),
      hEdges: new Array((rows + 1) * cols).fill(EDGE.open),
      vEdges: new Array(rows * (cols + 1)).fill(EDGE.open),
    };
    for (let c = 0; c < cols; c++) {
      shape.hEdges[c] = EDGE.wall;
      shape.hEdges[rows * cols + c] = EDGE.wall;
    }
    for (let r = 0; r < rows; r++) {
      shape.vEdges[r * (cols + 1)] = EDGE.wall;
      shape.vEdges[r * (cols + 1) + cols] = EDGE.wall;
    }
    return shape;
  }

  function populateReread() {
    rereadSelect.innerHTML = "";
    rereadSelect.appendChild(option("", "—"));
    const seen = new Set();
    for (const size of state.sizes) {
      for (const [c, r] of [[size.cols, size.rows], [size.rows, size.cols]]) {
        const key = `${c}x${r}`;
        if (!seen.has(key)) {
          seen.add(key);
          rereadSelect.appendChild(option(key, `${c}×${r} (${size.name})`));
        }
      }
    }
  }

  // ---- editor ---------------------------------------------------------------------------------

  function setView(view) {
    state.view = view === "photo" && state.photo ? "photo" : "flat";
    viewPhotoBtn.hidden = !state.photo;
    viewFlatBtn.hidden = !state.photo;
    rereadField.hidden = !state.photo;
    viewPhotoBtn.classList.toggle("lf-active", state.view === "photo");
    viewFlatBtn.classList.toggle("lf-active", state.view === "flat");
    editorSection.hidden = !state.shape;
    renderEditor();
  }

  // Heckbert's square-to-quad projective map - same as BlueprintImageRecognizer's Homography.
  function quadMapper(q) {
    const [[x0, y0], [x1, y1], [x2, y2], [x3, y3]] = q;
    const dx1 = x1 - x2, dx2 = x3 - x2, dx3 = x0 - x1 + x2 - x3;
    const dy1 = y1 - y2, dy2 = y3 - y2, dy3 = y0 - y1 + y2 - y3;
    let a, b, c, d, e, f, g, h;
    if (Math.abs(dx3) < 1e-9 && Math.abs(dy3) < 1e-9) {
      [a, b, c, d, e, f, g, h] = [x1 - x0, x3 - x0, x0, y1 - y0, y3 - y0, y0, 0, 0];
    } else {
      const det = dx1 * dy2 - dx2 * dy1;
      g = (dx3 * dy2 - dx2 * dy3) / det;
      h = (dx1 * dy3 - dx3 * dy1) / det;
      [a, b, c, d, e, f] = [x1 - x0 + g * x1, x3 - x0 + h * x3, x0, y1 - y0 + g * y1, y3 - y0 + h * y3, y0];
    }
    return (u, v) => {
      const w = g * u + h * v + 1;
      return [(a * u + b * v + c) / w, (d * u + e * v + f) / w];
    };
  }

  function renderEditor() {
    if (!state.shape) {
      return;
    }
    const shape = state.shape;
    sizeLabel.textContent = `${shape.cols}×${shape.rows}`;
    if (state.view === "photo") {
      const map = quadMapper(state.photo.corners);
      editorSvg.setAttribute("viewBox", `0 0 ${state.photo.width} ${state.photo.height}`);
      editorSvg.classList.add("lf-editor-photo");
      drawShape(editorSvg, shape, (c, r) => map(c / shape.cols, r / shape.rows), {
        interactive: true,
        background: state.photo.url,
        width: state.photo.width,
        height: state.photo.height,
        stroke: Math.max(2, state.photo.width / 260),
      });
    } else {
      const cell = 32;
      const pad = 10;
      editorSvg.setAttribute("viewBox", `0 0 ${shape.cols * cell + pad * 2} ${shape.rows * cell + pad * 2}`);
      editorSvg.classList.remove("lf-editor-photo");
      drawShape(editorSvg, shape, (c, r) => [pad + c * cell, pad + r * cell], { interactive: true, stroke: 4 });
    }
  }

  // Draws a layout into an <svg>. `point(c, r)` gives a grid vertex's position. `diff` (results
  // only) is the target to compare against: boundaries that differ are highlighted.
  function drawShape(svg, shape, point, options) {
    svg.innerHTML = "";
    if (options.background) {
      const img = document.createElementNS(SVG_NS, "image");
      img.setAttribute("href", options.background);
      img.setAttribute("width", options.width);
      img.setAttribute("height", options.height);
      svg.appendChild(img);
    }

    const { cols, rows } = shape;
    const tilesGroup = document.createElementNS(SVG_NS, "g");
    const edgesGroup = document.createElementNS(SVG_NS, "g");
    svg.append(tilesGroup, edgesGroup);

    for (let r = 0; r < rows; r++) {
      for (let c = 0; c < cols; c++) {
        const poly = document.createElementNS(SVG_NS, "polygon");
        poly.setAttribute("points", [point(c, r), point(c + 1, r), point(c + 1, r + 1), point(c, r + 1)].map((p) => p.join(",")).join(" "));
        const type = shape.tiles[r * cols + c];
        poly.setAttribute("class", `lf-tile lf-tile-${TILE_CLASS[type]}${options.background ? " lf-tile-over-photo" : ""}`);
        if (options.diff) {
          const want = options.diff.tiles[r * cols + c];
          if (want === TILE.unknown ? type === TILE.none : want !== type) {
            poly.classList.add("lf-tile-diff");
          }
        }
        if (options.interactive) {
          poly.addEventListener("click", () => {
            const i = r * cols + c;
            shape.tiles[i] = next(TILE_CYCLE, shape.tiles[i]);
            renderEditor();
          });
        }
        tilesGroup.appendChild(poly);
      }
    }

    const drawEdge = (arr, index, a, b, outer) => {
      const value = arr[index];
      const [x1, y1] = a;
      const [x2, y2] = b;
      const line = document.createElementNS(SVG_NS, "line");
      Object.entries({ x1, y1, x2, y2 }).forEach(([k, v]) => line.setAttribute(k, v));
      line.setAttribute("class", `lf-edge lf-edge-${EDGE_CLASS[value]}`);
      line.style.strokeWidth = value === EDGE.open ? options.stroke / 3 : options.stroke;
      if (options.diff) {
        const want = options.diff[arr === shape.hEdges ? "hEdges" : "vEdges"][index];
        if (want !== EDGE.unknown && want !== value) {
          const glow = line.cloneNode();
          glow.setAttribute("class", "lf-edge-diff");
          glow.style.strokeWidth = options.stroke * 2.5;
          edgesGroup.appendChild(glow);
        }
      }
      edgesGroup.appendChild(line);
      if (options.interactive) {
        const hit = line.cloneNode();
        hit.setAttribute("class", "lf-edge-hit");
        hit.style.strokeWidth = options.stroke * 4;
        hit.addEventListener("click", () => {
          arr[index] = next(outer ? OUTER_CYCLE : INNER_CYCLE, arr[index]);
          renderEditor();
        });
        edgesGroup.appendChild(hit);
      }
    };

    for (let r = 0; r <= rows; r++) {
      for (let c = 0; c < cols; c++) {
        drawEdge(shape.hEdges, r * cols + c, point(c, r), point(c + 1, r), r === 0 || r === rows);
      }
    }
    for (let r = 0; r < rows; r++) {
      for (let c = 0; c <= cols; c++) {
        drawEdge(shape.vEdges, r * (cols + 1) + c, point(c, r), point(c, r + 1), c === 0 || c === cols);
      }
    }
  }

  function next(cycle, value) {
    const i = cycle.indexOf(value);
    return cycle[(i + 1) % cycle.length];
  }

  // ---- search ---------------------------------------------------------------------------------

  async function startSearch() {
    if (!state.shape) {
      return;
    }
    stopPolling();
    resultsEl.innerHTML = "";
    resultsSection.hidden = true;
    progressEl.textContent = "Starting…";
    progressEl.classList.remove("error");
    const body = {
      setting: settingSelect.value,
      shape: state.shape,
      stopOnExactMatch: el("lf-stop-exact").checked,
      maxMinutes: Number(el("lf-minutes").value) || 10,
    };
    try {
      const response = await fetch("/api/dev/layout-finder/search", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body),
      });
      const data = await response.json();
      if (!response.ok) {
        progressEl.textContent = data.error ?? "Couldn't start the search.";
        progressEl.classList.add("error");
        return;
      }
      state.jobId = data.id;
      state.searchedShape = structuredClone(state.shape);
      searchBtn.disabled = true;
      stopBtn.hidden = false;
      poll();
    } catch {
      progressEl.textContent = "Couldn't reach the server.";
      progressEl.classList.add("error");
    }
  }

  async function poll() {
    if (!state.jobId) {
      return;
    }
    let data;
    try {
      const response = await fetch(`/api/dev/layout-finder/search/${state.jobId}`);
      data = await response.json();
      if (!response.ok) {
        progressEl.textContent = data.error ?? "Search lost.";
        finishSearch();
        return;
      }
    } catch {
      state.pollTimer = setTimeout(poll, 2000);
      return;
    }

    renderProgress(data);
    renderResults(data.results);
    if (data.status === "running") {
      state.pollTimer = setTimeout(poll, 1000);
    } else {
      finishSearch();
    }
  }

  function renderProgress(data) {
    const pct = ((data.seedsScanned / data.seedSpace) * 100).toFixed(data.seedsScanned / data.seedSpace < 0.01 ? 3 : 1);
    const rate = data.elapsedSeconds > 0 ? Math.round(data.layoutsBuilt / data.elapsedSeconds) : 0;
    const best = data.results[0];
    const verdict = {
      running: "Searching…",
      finished: best?.distance === 0 ? "Found an exact match." : "Searched every seed.",
      "timed-out": "Stopped: time limit reached.",
      cancelled: "Stopped.",
      abandoned: "Stopped (page went away).",
      failed: data.error ?? "The search failed.",
    }[data.status] ?? data.status;
    progressEl.textContent = `${verdict} ${data.seedsScanned.toLocaleString()} seeds checked (${pct}% of all), ${data.layoutsBuilt.toLocaleString()} layouts built, ${rate.toLocaleString()}/s, ${Math.round(data.elapsedSeconds)}s.`;
    progressEl.classList.toggle("error", data.status === "failed");
  }

  function renderResults(results) {
    resultsSection.hidden = results.length === 0;
    resultsEl.innerHTML = "";
    const setting = settingSelect.value;
    for (const match of results) {
      const card = document.createElement("article");
      card.className = "lf-result";

      const head = document.createElement("div");
      head.className = "lf-result-head";
      const seed = match.seed ?? "(no typeable seed)";
      const title = document.createElement(match.seed ? "a" : "span");
      title.className = "lf-result-seed";
      title.textContent = seed;
      if (match.seed) {
        title.href = `/preview/${encodeURIComponent(setting)}/${encodeURIComponent(match.seed)}`;
        title.target = "_blank";
        title.rel = "noopener";
      }
      const score = document.createElement("span");
      score.className = `lf-result-score${match.distance === 0 ? " lf-exact" : ""}`;
      score.textContent = match.distance === 0 ? "Exact match" : `Score ${match.distance}`;
      head.append(title, score);

      const meta = document.createElement("p");
      meta.className = "field-note";
      const turn = match.rotationDegrees === 0 ? "same way round as your drawing" : `the previewer shows it turned — rotate ${match.rotationDegrees}° clockwise to match your drawing`;
      meta.textContent = `${match.sizeName}; ${turn}.${match.seedsWithThisLayout > 1 ? ` ${match.seedsWithThisLayout} seeds found with this exact layout.` : ""}`;

      const svg = document.createElementNS(SVG_NS, "svg");
      svg.setAttribute("class", "lf-result-svg");
      const cell = 16;
      const pad = 6;
      svg.setAttribute("viewBox", `0 0 ${match.shape.cols * cell + pad * 2} ${match.shape.rows * cell + pad * 2}`);
      drawShape(svg, match.shape, (c, r) => [pad + c * cell, pad + r * cell], {
        interactive: false,
        stroke: 2.5,
        diff: state.searchedShape,
      });

      card.append(head, svg, meta);
      if (match.seed) {
        const actions = document.createElement("div");
        actions.className = "lf-result-actions";
        const copy = document.createElement("button");
        copy.type = "button";
        copy.className = "link-button";
        copy.textContent = "Copy seed";
        copy.addEventListener("click", () => navigator.clipboard?.writeText(match.seed));
        const open = document.createElement("a");
        open.className = "link-button";
        open.textContent = "Open in previewer";
        open.href = title.href;
        open.target = "_blank";
        open.rel = "noopener";
        actions.append(copy, open);
        card.appendChild(actions);
      }
      resultsEl.appendChild(card);
    }
  }

  async function stopSearch() {
    if (state.jobId) {
      await fetch(`/api/dev/layout-finder/search/${state.jobId}/cancel`, { method: "POST" }).catch(() => {});
    }
  }

  function stopPolling() {
    clearTimeout(state.pollTimer);
    state.pollTimer = null;
  }

  function finishSearch() {
    stopPolling();
    state.jobId = null;
    searchBtn.disabled = false;
    stopBtn.hidden = true;
  }

  init();
})();
