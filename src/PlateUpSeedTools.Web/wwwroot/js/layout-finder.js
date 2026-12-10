// Layout Finder (DEV only - the page and its API are gated server-side by the scooomDev cookie,
// see DevMode.cs). The user draws a layout on a grid; the server brute-forces current seeds for
// the layouts closest to it.
//
// Layout model (same as Engine/LayoutMatching/LayoutShape.cs): cols x rows grid, row 0 at the top.
//   tiles[r*cols+c]        0 none, 1 other room, 2 kitchen, 3 dining, 255 any type
//   hEdges[r*cols+c]       boundary on the TOP of tile (c,r); r = 0..rows
//   vEdges[r*(cols+1)+c]   boundary on the LEFT of tile (c,r); c = 0..cols
//   edge values            0 open, 1 wall, 2 door, 3 hatch, 4 front door
(function () {
  const EDGE = { open: 0, wall: 1, door: 2, hatch: 3, front: 4, unknown: 255 };
  const TILE = { none: 0, other: 1, kitchen: 2, dining: 3, any: 255 };
  const EDGE_CLASS = { 0: "open", 1: "wall", 2: "door", 3: "hatch", 4: "front", 255: "unknown" };
  const TILE_CLASS = { 0: "none", 1: "other", 2: "kitchen", 3: "dining", 255: "unknown" };
  const TOOL_KEYS = { w: "wall", d: "door", h: "hatch", f: "front", e: "erase", 1: "kitchen", 2: "dining", 3: "other", 0: "anytype" };
  const ROOM_TOOLS = { kitchen: TILE.kitchen, dining: TILE.dining, other: TILE.other, anytype: TILE.any };
  const SVG_NS = "http://www.w3.org/2000/svg";
  const CELL = 32;
  const PAD = 12;
  const DRAFT_KEY = "layoutFinderDraft";

  const el = (id) => document.getElementById(id);
  const settingSelect = el("lf-setting");
  const sizeSelect = el("lf-size");
  const statusEl = el("lf-status");
  const editorSection = el("lf-editor-section");
  const editorSvg = el("lf-editor");
  const problemsEl = el("lf-problems");
  const searchBtn = el("lf-search");
  const stopBtn = el("lf-stop");
  const progressEl = el("lf-progress");
  const resultsSection = el("lf-results-section");
  const resultsEl = el("lf-results");

  const state = {
    shape: null,
    tool: "wall",
    sizes: [],
    undo: [],
    redo: [],
    stroke: null, // { changed } while the pointer is down
    jobId: null,
    pollTimer: null,
    searchedShape: null,
  };

  // ---- custom colors --------------------------------------------------------------------------

  // Uses the player's custom colors from the Seed Previewer's "Customize colors" panel (same
  // localStorage key - COLOR_OVERRIDES_STORAGE_KEY from shared.js). Only colors they actually
  // changed apply; anything not overridden keeps this page's own defaults, which are picked to
  // keep walls/doors/hatches easy to tell apart while drawing. Per-instance keys ("dining:1")
  // don't apply here - the builder has one color per room type.
  const COLOR_VARS = {
    kitchen: "--room-kitchen",
    dining: "--room-dining",
    unassigned: "--room-unassigned", // the builder's "Other" rooms
    wall: "--lf-wall",
    door: "--lf-door",
    hatch: "--lf-hatch",
    frontdoor: "--lf-front",
  };

  function applyCustomColors() {
    let overrides = {};
    try {
      overrides = JSON.parse(localStorage.getItem(COLOR_OVERRIDES_STORAGE_KEY) ?? "{}") ?? {};
    } catch {
      // storage unavailable - defaults
    }
    const rootStyle = document.documentElement.style;
    for (const [key, cssVar] of Object.entries(COLOR_VARS)) {
      const value = overrides[key];
      if (typeof value === "string" && /^#[0-9a-fA-F]{6}$/.test(value)) {
        rootStyle.setProperty(cssVar, value);
      } else {
        rootStyle.removeProperty(cssVar);
      }
    }
  }

  applyCustomColors();
  // Colors changed in the previewer in another tab show up here without a reload.
  window.addEventListener("storage", (event) => {
    if (event.key === COLOR_OVERRIDES_STORAGE_KEY) {
      applyCustomColors();
    }
  });

  // ---- setup ----------------------------------------------------------------------------------

  async function init() {
    const settings = await fetchSettings();
    const draft = loadDraft();
    populateSettingSelect(settingSelect, settings, draft?.setting ?? "normal");
    await loadSizes();
    if (draft?.shape && state.sizes.some((s) => fits(s, draft.shape))) {
      state.shape = draft.shape;
      sizeSelect.value = sizeKeyFor(draft.shape);
    } else {
      newGrid();
    }

    settingSelect.addEventListener("change", async () => {
      await loadSizes();
      if (!state.sizes.some((s) => fits(s, state.shape))) {
        newGrid();
      }
      saveDraft();
    });
    sizeSelect.addEventListener("change", () => confirmReplace() && newGrid());
    el("lf-new").addEventListener("click", () => confirmReplace() && newGrid());
    document.querySelectorAll(".lf-tool").forEach((b) => b.addEventListener("click", () => setTool(b.dataset.tool)));
    el("lf-undo").addEventListener("click", undo);
    el("lf-redo").addEventListener("click", redo);
    document.addEventListener("keydown", onKey);

    editorSvg.addEventListener("pointerdown", onPointerDown);
    editorSvg.addEventListener("pointermove", onPointerMove);
    window.addEventListener("pointerup", endStroke);
    window.addEventListener("pointercancel", endStroke);

    searchBtn.addEventListener("click", startSearch);
    stopBtn.addEventListener("click", stopSearch);
    setTool("wall");
    render();
  }

  async function loadSizes() {
    const response = await fetch(`/api/dev/layout-finder/sizes?setting=${encodeURIComponent(settingSelect.value)}`);
    state.sizes = response.ok ? await response.json() : [];
    const previous = sizeSelect.value;
    sizeSelect.innerHTML = "";
    for (const size of state.sizes) {
      const o = document.createElement("option");
      o.value = `${size.cols}x${size.rows}`;
      o.textContent = `${size.name} — ${size.cols}×${size.rows}`;
      sizeSelect.appendChild(o);
    }
    if ([...sizeSelect.options].some((o) => o.value === previous)) {
      sizeSelect.value = previous;
    }
  }

  // Search tries every rotation, so a 9x13 drawing of a 13x9 layout is fine.
  function fits(size, shape) {
    return !!shape && ((size.cols === shape.cols && size.rows === shape.rows) || (size.cols === shape.rows && size.rows === shape.cols));
  }

  function sizeKeyFor(shape) {
    const size = state.sizes.find((s) => fits(s, shape));
    return size ? `${size.cols}x${size.rows}` : sizeSelect.value;
  }

  function isEmpty(shape) {
    if (!shape) {
      return true;
    }
    const blank = blankShape(shape.cols, shape.rows);
    return JSON.stringify(blank) === JSON.stringify(shape);
  }

  function confirmReplace() {
    return isEmpty(state.shape) || window.confirm("Start a new grid? Your current drawing will be lost (Undo can bring it back).");
  }

  function newGrid() {
    const [cols, rows] = sizeSelect.value.split("x").map(Number);
    if (!cols || !rows) {
      return;
    }
    if (state.shape) {
      pushUndo();
    }
    state.shape = blankShape(cols, rows);
    render();
  }

  function blankShape(cols, rows) {
    const shape = {
      cols,
      rows,
      tiles: new Array(cols * rows).fill(TILE.any),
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

  // Per-viewer convenience only: keeps the drawing across reloads. Storage can be unavailable.
  function loadDraft() {
    try {
      return JSON.parse(localStorage.getItem(DRAFT_KEY) ?? "null");
    } catch {
      return null;
    }
  }

  function saveDraft() {
    try {
      localStorage.setItem(DRAFT_KEY, JSON.stringify({ setting: settingSelect.value, shape: state.shape }));
    } catch {
      // ignore
    }
  }

  // ---- tools / history ------------------------------------------------------------------------

  function setTool(tool) {
    state.tool = tool;
    document.querySelectorAll(".lf-tool").forEach((b) => b.classList.toggle("lf-active", b.dataset.tool === tool));
  }

  function onKey(event) {
    if (event.target.closest("input, select, textarea")) {
      return;
    }
    const key = event.key.toLowerCase();
    if ((event.ctrlKey || event.metaKey) && key === "z") {
      event.preventDefault();
      event.shiftKey ? redo() : undo();
    } else if ((event.ctrlKey || event.metaKey) && key === "y") {
      event.preventDefault();
      redo();
    } else if (!event.ctrlKey && !event.metaKey && !event.altKey && TOOL_KEYS[key]) {
      setTool(TOOL_KEYS[key]);
    }
  }

  function pushUndo() {
    state.undo.push(JSON.stringify(state.shape));
    if (state.undo.length > 200) {
      state.undo.shift();
    }
    state.redo = [];
  }

  function undo() {
    if (state.undo.length) {
      state.redo.push(JSON.stringify(state.shape));
      state.shape = JSON.parse(state.undo.pop());
      sizeSelect.value = sizeKeyFor(state.shape);
      render();
    }
  }

  function redo() {
    if (state.redo.length) {
      state.undo.push(JSON.stringify(state.shape));
      state.shape = JSON.parse(state.redo.pop());
      sizeSelect.value = sizeKeyFor(state.shape);
      render();
    }
  }

  // ---- drawing --------------------------------------------------------------------------------

  // Pointer -> what's under it: the nearest grid-line segment (edge) when close to a line, else
  // the tile. Right at a grid corner it's ambiguous which line is meant, so nothing is hit there.
  function hitTest(event) {
    const point = editorSvg.createSVGPoint();
    point.x = event.clientX;
    point.y = event.clientY;
    const p = point.matrixTransform(editorSvg.getScreenCTM().inverse());
    const gx = (p.x - PAD) / CELL;
    const gy = (p.y - PAD) / CELL;
    const { cols, rows } = state.shape;
    if (gx < -0.4 || gy < -0.4 || gx > cols + 0.4 || gy > rows + 0.4) {
      return null;
    }
    const dx = Math.abs(gx - Math.round(gx));
    const dy = Math.abs(gy - Math.round(gy));
    const nearLine = 0.3;
    if (dx < 0.18 && dy < 0.18) {
      return { kind: "corner" };
    }
    if (dx <= dy && dx < nearLine) {
      const c = Math.round(gx);
      const r = Math.floor(gy);
      if (r >= 0 && r < rows && c >= 0 && c <= cols) {
        return { kind: "edge", arr: "vEdges", index: r * (cols + 1) + c, outer: c === 0 || c === cols };
      }
    } else if (dy < nearLine) {
      const r = Math.round(gy);
      const c = Math.floor(gx);
      if (c >= 0 && c < cols && r >= 0 && r <= rows) {
        return { kind: "edge", arr: "hEdges", index: r * cols + c, outer: r === 0 || r === rows };
      }
    }
    const c = Math.floor(gx);
    const r = Math.floor(gy);
    if (c >= 0 && c < cols && r >= 0 && r < rows) {
      return { kind: "tile", index: r * cols + c };
    }
    return null;
  }

  function onPointerDown(event) {
    if (!state.shape || event.button > 0) {
      return;
    }
    event.preventDefault();
    editorSvg.setPointerCapture?.(event.pointerId);
    state.stroke = { before: JSON.stringify(state.shape), changed: false };
    apply(hitTest(event));
  }

  function onPointerMove(event) {
    if (state.stroke) {
      apply(hitTest(event));
    }
  }

  function endStroke() {
    if (!state.stroke) {
      return;
    }
    if (state.stroke.changed) {
      state.undo.push(state.stroke.before);
      if (state.undo.length > 200) {
        state.undo.shift();
      }
      state.redo = [];
      saveDraft();
    }
    state.stroke = null;
  }

  function apply(hit) {
    if (!hit || hit.kind === "corner") {
      return;
    }
    const shape = state.shape;
    const tool = state.tool;
    let changed = false;

    if (tool in ROOM_TOOLS) {
      if (hit.kind === "tile") {
        changed = fillRoom(hit.index, ROOM_TOOLS[tool]);
      }
    } else if (hit.kind === "edge") {
      const arr = shape[hit.arr];
      let value = null;
      if (hit.outer) {
        if (tool === "front") {
          value = EDGE.front;
        } else if (tool === "wall" || tool === "erase") {
          value = EDGE.wall;
        }
      } else {
        value = { wall: EDGE.wall, door: EDGE.door, hatch: EDGE.hatch, erase: EDGE.open }[tool] ?? null;
      }
      if (value !== null && arr[hit.index] !== value) {
        if (value === EDGE.front) {
          // Only one front door.
          shape.hEdges = shape.hEdges.map((e) => (e === EDGE.front ? EDGE.wall : e));
          shape.vEdges = shape.vEdges.map((e) => (e === EDGE.front ? EDGE.wall : e));
        }
        shape[hit.arr][hit.index] = value;
        changed = true;
      }
    }

    if (changed) {
      state.stroke && (state.stroke.changed = true);
      render();
    }
  }

  // Rooms = tiles joined through open boundaries (walls, doors and hatches all separate rooms -
  // same rule as the server's LayoutShape).
  function computeRooms(shape) {
    const { cols, rows } = shape;
    const roomOf = new Array(cols * rows).fill(-1);
    let count = 0;
    for (let start = 0; start < roomOf.length; start++) {
      if (shape.tiles[start] === TILE.none || roomOf[start] >= 0) {
        continue;
      }
      const stack = [start];
      roomOf[start] = count;
      while (stack.length) {
        const i = stack.pop();
        const c = i % cols;
        const r = Math.floor(i / cols);
        const visit = (j, edge) => {
          if ((edge === EDGE.open || edge === EDGE.unknown) && shape.tiles[j] !== TILE.none && roomOf[j] < 0) {
            roomOf[j] = count;
            stack.push(j);
          }
        };
        if (c > 0) visit(i - 1, shape.vEdges[r * (cols + 1) + c]);
        if (c < cols - 1) visit(i + 1, shape.vEdges[r * (cols + 1) + c + 1]);
        if (r > 0) visit(i - cols, shape.hEdges[r * cols + c]);
        if (r < rows - 1) visit(i + cols, shape.hEdges[(r + 1) * cols + c]);
      }
      count++;
    }
    return { roomOf, count };
  }

  function fillRoom(index, type) {
    const { roomOf } = computeRooms(state.shape);
    let changed = false;
    roomOf.forEach((room, i) => {
      if (room === roomOf[index] && state.shape.tiles[i] !== type) {
        state.shape.tiles[i] = type;
        changed = true;
      }
    });
    return changed;
  }

  // Things the game can't produce / the search can't use - shown, not blocking.
  function problems(shape) {
    const list = [];
    const fronts = shape.hEdges.concat(shape.vEdges).filter((e) => e === EDGE.front).length;
    if (fronts === 0) {
      list.push("No front door yet - pick the Front door tool and click the outline where it goes.");
    }
    const { roomOf } = computeRooms(shape);
    const { cols, rows } = shape;
    let dangling = 0;
    for (let r = 1; r < rows; r++) {
      for (let c = 0; c < cols; c++) {
        if (shape.hEdges[r * cols + c] !== EDGE.open && roomOf[(r - 1) * cols + c] === roomOf[r * cols + c]) dangling++;
      }
    }
    for (let r = 0; r < rows; r++) {
      for (let c = 1; c < cols; c++) {
        if (shape.vEdges[r * (cols + 1) + c] !== EDGE.open && roomOf[r * cols + c - 1] === roomOf[r * cols + c]) dangling++;
      }
    }
    if (dangling > 0) {
      list.push(`${dangling} wall/door/hatch piece${dangling === 1 ? " doesn't" : "s don't"} separate two rooms (a wall with a gap, or a stub) - the search treats ${dangling === 1 ? "it" : "them"} as part of one room.`);
    }
    return list;
  }

  // ---- rendering ------------------------------------------------------------------------------

  function render() {
    editorSection.hidden = !state.shape;
    if (!state.shape) {
      return;
    }
    const shape = state.shape;
    editorSvg.setAttribute("viewBox", `0 0 ${shape.cols * CELL + PAD * 2} ${shape.rows * CELL + PAD * 2}`);
    drawShape(editorSvg, shape, (c, r) => [PAD + c * CELL, PAD + r * CELL], { stroke: 4, shadeRooms: true });
    statusEl.textContent = `${shape.cols}×${shape.rows} grid.`;
    const list = problems(shape);
    problemsEl.innerHTML = "";
    for (const p of list) {
      const li = document.createElement("li");
      li.textContent = p;
      problemsEl.appendChild(li);
    }
    problemsEl.hidden = list.length === 0;
    el("lf-undo").disabled = state.undo.length === 0;
    el("lf-redo").disabled = state.redo.length === 0;
    saveDraft();
  }

  // Draws a layout into an <svg>. `point(c, r)` gives a grid vertex's position. `diff` (results
  // only) is the drawing to compare against: boundaries that differ are highlighted.
  function drawShape(svg, shape, point, options) {
    svg.innerHTML = "";
    const { cols, rows } = shape;
    const tilesGroup = document.createElementNS(SVG_NS, "g");
    const edgesGroup = document.createElementNS(SVG_NS, "g");
    svg.append(tilesGroup, edgesGroup);
    const rooms = options.shadeRooms ? computeRooms(shape).roomOf : null;

    for (let r = 0; r < rows; r++) {
      for (let c = 0; c < cols; c++) {
        const i = r * cols + c;
        const poly = document.createElementNS(SVG_NS, "polygon");
        poly.setAttribute("points", [point(c, r), point(c + 1, r), point(c + 1, r + 1), point(c, r + 1)].map((p) => p.join(",")).join(" "));
        const type = shape.tiles[i];
        let cls = `lf-tile lf-tile-${TILE_CLASS[type]}`;
        if (rooms && type === TILE.any) {
          cls += ` lf-room-shade-${rooms[i] % 6}`;
        }
        poly.setAttribute("class", cls);
        tilesGroup.appendChild(poly);
      }
    }

    const drawEdge = (arr, index, a, b) => {
      const value = shape[arr][index];
      const [x1, y1] = a;
      const [x2, y2] = b;
      const line = document.createElementNS(SVG_NS, "line");
      Object.entries({ x1, y1, x2, y2 }).forEach(([k, v]) => line.setAttribute(k, v));
      line.setAttribute("class", `lf-edge lf-edge-${EDGE_CLASS[value]}`);
      line.style.strokeWidth = value === EDGE.open ? options.stroke / 3 : options.stroke;
      if (options.diff) {
        const want = options.diff[arr][index];
        if (want !== EDGE.unknown && want !== value) {
          const glow = line.cloneNode();
          glow.setAttribute("class", "lf-edge-diff");
          glow.style.strokeWidth = options.stroke * 2.5;
          edgesGroup.appendChild(glow);
        }
      }
      edgesGroup.appendChild(line);
    };

    for (let r = 0; r <= rows; r++) {
      for (let c = 0; c < cols; c++) {
        drawEdge("hEdges", r * cols + c, point(c, r), point(c + 1, r));
      }
    }
    for (let r = 0; r < rows; r++) {
      for (let c = 0; c <= cols; c++) {
        drawEdge("vEdges", r * (cols + 1) + c, point(c, r), point(c, r + 1));
      }
    }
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
    const fraction = data.seedsScanned / data.seedSpace;
    const pct = (fraction * 100).toFixed(fraction < 0.01 ? 3 : 1);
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
      const title = document.createElement(match.seed ? "a" : "span");
      title.className = "lf-result-seed";
      title.textContent = match.seed ?? "(no typeable seed)";
      if (match.seed) {
        title.href = `/preview/${encodeURIComponent(setting)}/${encodeURIComponent(match.seed)}`;
        title.target = "_blank";
        title.rel = "noopener";
      }
      const score = document.createElement("span");
      score.className = `lf-result-score${match.distance === 0 ? " lf-exact" : ""}`;
      score.textContent = match.distance === 0 ? "Exact match" : `Score ${match.distance}`;
      head.append(title, score);

      const svg = document.createElementNS(SVG_NS, "svg");
      svg.setAttribute("class", "lf-result-svg");
      const cell = 16;
      const pad = 6;
      svg.setAttribute("viewBox", `0 0 ${match.shape.cols * cell + pad * 2} ${match.shape.rows * cell + pad * 2}`);
      drawShape(svg, match.shape, (c, r) => [pad + c * cell, pad + r * cell], { stroke: 2.5, diff: state.searchedShape });

      const meta = document.createElement("p");
      meta.className = "field-note";
      const turn = match.rotationDegrees === 0
        ? "same way round as your drawing"
        : `drawn here to line up with yours - the previewer shows it turned ${360 - match.rotationDegrees}° clockwise`;
      meta.textContent = `${match.sizeName}; ${turn}.${match.seedsWithThisLayout > 1 ? ` ${match.seedsWithThisLayout} seeds found with this exact layout.` : ""}`;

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
