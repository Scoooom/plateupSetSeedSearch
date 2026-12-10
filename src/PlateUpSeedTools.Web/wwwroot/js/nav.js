// Mobile nav toggle, shared by index.html and preview.html. Which link is "active" is baked into
// each page's own markup (they're genuinely different pages, not one SPA shell) so this only
// handles opening/closing the collapsed menu.
(function () {
  // DEV-only link (Layout Finder). The real gate is server-side (DevMode.cs) - this only decides
  // whether to show the link, from the same hand-made cookie.
  const devNav = document.getElementById("main-nav");
  if (devNav && document.cookie.split(";").some((c) => c.trim() === "scooomDev=cuddle")) {
    const link = document.createElement("a");
    link.href = "/layout-finder";
    link.textContent = "Layout Finder";
    if (location.pathname.startsWith("/layout-finder")) {
      link.className = "active";
    }
    devNav.appendChild(link);
  }

  const toggle = document.getElementById("nav-toggle");
  const nav = document.getElementById("main-nav");
  if (!toggle || !nav) {
    return;
  }

  toggle.addEventListener("click", () => {
    const isOpen = nav.classList.toggle("open");
    toggle.setAttribute("aria-expanded", String(isOpen));
  });

  nav.addEventListener("click", (event) => {
    if (event.target.tagName === "A") {
      nav.classList.remove("open");
      toggle.setAttribute("aria-expanded", "false");
    }
  });
})();
