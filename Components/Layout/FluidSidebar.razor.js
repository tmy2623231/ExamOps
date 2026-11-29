/* Lucian UX/UI Prompt #040 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#040 */
const cleanups = new WeakMap();

function placeHighlight(root, target) {
  if (!root) return;
  const host = root.querySelector(".u040-nav-host");
  const hl = root.querySelector(".u040-hl");
  if (!host || !hl) return;

  if (!target || target.classList.contains("u040-it--featured")) {
    hl.style.setProperty("--hl-op", "0");
    return;
  }

  const hostRect = host.getBoundingClientRect();
  const itemRect = target.getBoundingClientRect();
  if (itemRect.height < 4) {
    hl.style.setProperty("--hl-op", "0");
    return;
  }

  const top = itemRect.top - hostRect.top;
  hl.style.setProperty("--y", `${top.toFixed(1)}px`);
  hl.style.setProperty("--h", `${itemRect.height.toFixed(1)}px`);
  hl.style.setProperty("--hl-op", "1");
}

export function syncHighlight(root) {
  if (!root) return;
  requestAnimationFrame(() => {
    const active = root.querySelector(".u040-it.is-active");
    placeHighlight(root, active);
  });
}

export function setCompactMode(compact) {
  document.documentElement.style.setProperty("--sidebar-w", compact ? "76px" : "248px");
}

export function init(root) {
  if (!root) return;
  const host = root.querySelector(".u040-nav-host");
  if (!host) return;

  const onEnter = (e) => {
    const it = e.target.closest(".u040-it");
    if (it) placeHighlight(root, it);
  };

  const onLeave = () => {
    const active = root.querySelector(".u040-it.is-active");
    placeHighlight(root, active);
  };

  const onKeyDown = (e) => {
    if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
    const it = e.target.closest(".u040-it");
    if (!it) return;
    const visible = Array.from(root.querySelectorAll(".u040-it")).filter((el) => el.getBoundingClientRect().height > 4);
    const idx = visible.indexOf(it);
    if (idx < 0) return;
    e.preventDefault();
    const next = visible[(idx + (e.key === "ArrowDown" ? 1 : -1) + visible.length) % visible.length];
    next.focus();
    placeHighlight(root, next);
  };

  host.addEventListener("pointerover", onEnter);
  host.addEventListener("pointerleave", onLeave);
  host.addEventListener("keydown", onKeyDown);

  const ro = new ResizeObserver(() => syncHighlight(root));
  ro.observe(host);

  syncHighlight(root);

  cleanups.set(root, () => {
    host.removeEventListener("pointerover", onEnter);
    host.removeEventListener("pointerleave", onLeave);
    host.removeEventListener("keydown", onKeyDown);
    ro.disconnect();
  });
}

export function dispose(root) {
  const fn = cleanups.get(root);
  if (fn) {
    fn();
    cleanups.delete(root);
  }
}
