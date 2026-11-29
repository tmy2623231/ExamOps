/* Lucian UX/UI Prompt #040 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#040 */
const states = new WeakMap();

function isItemVisible(el) {
  if (!el || !el.isConnected) return false;
  if (el.closest(".u040-group:not(.is-open)")) return false;
  const r = el.getBoundingClientRect();
  return r.height >= 20 && r.width >= 20;
}

function placeHighlight(root, target, immediate) {
  if (!root) return;
  const host = root.querySelector(".u040-nav-host");
  const hl = root.querySelector(".u040-hl");
  if (!host || !hl) return;

  if (!target || target.classList.contains("u040-it--featured") || !isItemVisible(target)) {
    hl.style.setProperty("--hl-op", "0");
    return;
  }

  const hostRect = host.getBoundingClientRect();
  const itemRect = target.getBoundingClientRect();
  const top = itemRect.top - hostRect.top;

  if (immediate) {
    hl.style.transition = "none";
    hl.style.setProperty("--y", `${top.toFixed(1)}px`);
    hl.style.setProperty("--h", `${itemRect.height.toFixed(1)}px`);
    hl.style.setProperty("--hl-op", "1");
    void hl.offsetHeight;
    hl.style.transition = "";
  } else {
    hl.style.setProperty("--y", `${top.toFixed(1)}px`);
    hl.style.setProperty("--h", `${itemRect.height.toFixed(1)}px`);
    hl.style.setProperty("--hl-op", "1");
  }
}

function getActiveItem(root) {
  const items = root.querySelectorAll(".u040-it.is-active");
  for (const el of items) {
    if (isItemVisible(el)) return el;
  }
  return null;
}

export function syncHighlight(root) {
  if (!root) return;
  const st = states.get(root);
  if (st) st.hovered = null;
  requestAnimationFrame(() => {
    if (!root.isConnected) return;
    placeHighlight(root, getActiveItem(root), false);
  });
}

export function setCompactMode(compact) {
  document.documentElement.style.setProperty("--sidebar-w", compact ? "76px" : "248px");
}

export function init(root) {
  if (!root) return;
  dispose(root);
  const host = root.querySelector(".u040-nav-host");
  if (!host) return;

  const state = { hovered: null, settleTimer: 0 };
  states.set(root, state);

  const scheduleSettle = () => {
    clearTimeout(state.settleTimer);
    state.settleTimer = window.setTimeout(() => {
      if (!root.isConnected) return;
      const target = state.hovered && isItemVisible(state.hovered) ? state.hovered : getActiveItem(root);
      placeHighlight(root, target, false);
    }, 380);
  };

  const onEnter = (e) => {
    const it = e.target.closest(".u040-it");
    if (it && isItemVisible(it)) {
      state.hovered = it;
      placeHighlight(root, it, false);
    }
  };

  const onLeave = () => {
    state.hovered = null;
    placeHighlight(root, getActiveItem(root), false);
  };

  const onClick = (e) => {
    const it = e.target.closest(".u040-it");
    if (it && isItemVisible(it)) {
      state.hovered = null;
      placeHighlight(root, it, false);
      return;
    }
    if (e.target.closest(".u040-group-hd")) {
      state.hovered = null;
      scheduleSettle();
    }
  };

  const onTransitionEnd = (e) => {
    if (e.propertyName === "grid-template-rows" || e.propertyName === "width") {
      const target = state.hovered && isItemVisible(state.hovered) ? state.hovered : getActiveItem(root);
      placeHighlight(root, target, false);
    }
  };

  const onKeyDown = (e) => {
    if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
    const it = e.target.closest(".u040-it");
    if (!it) return;
    const visible = Array.from(root.querySelectorAll(".u040-it")).filter(isItemVisible);
    const idx = visible.indexOf(it);
    if (idx < 0) return;
    e.preventDefault();
    const next = visible[(idx + (e.key === "ArrowDown" ? 1 : -1) + visible.length) % visible.length];
    next.focus();
    state.hovered = next;
    placeHighlight(root, next, false);
  };

  host.addEventListener("pointerover", onEnter);
  host.addEventListener("pointerleave", onLeave);
  host.addEventListener("click", onClick);
  host.addEventListener("transitionend", onTransitionEnd);
  host.addEventListener("keydown", onKeyDown);

  const ro = new ResizeObserver(() => {
    const target = state.hovered && isItemVisible(state.hovered) ? state.hovered : getActiveItem(root);
    placeHighlight(root, target, false);
  });
  ro.observe(host);

  placeHighlight(root, getActiveItem(root), true);

  state.cleanup = () => {
    clearTimeout(state.settleTimer);
    host.removeEventListener("pointerover", onEnter);
    host.removeEventListener("pointerleave", onLeave);
    host.removeEventListener("click", onClick);
    host.removeEventListener("transitionend", onTransitionEnd);
    host.removeEventListener("keydown", onKeyDown);
    ro.disconnect();
  };
}

export function dispose(root) {
  const st = states.get(root);
  if (st) {
    if (st.cleanup) st.cleanup();
    states.delete(root);
  }
}
