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

let compactWanted = null;

function applySidebarWidth() {
  // ≤960px 走移动端抽屉：始终回到 248px，绝不让桌面折叠态干扰移动端布局。
  if (window.innerWidth <= 960) {
    document.documentElement.style.setProperty("--sidebar-w", "248px");
    return;
  }
  if (compactWanted !== null) {
    document.documentElement.style.setProperty("--sidebar-w", compactWanted ? "76px" : "248px");
  }
}

const onViewportResize = () => applySidebarWidth();

export function setCompactMode(compact) {
  compactWanted = compact;
  applySidebarWidth();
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
  window.addEventListener("resize", onViewportResize);
  applySidebarWidth();

  const ro = new ResizeObserver(() => {
    const target = state.hovered && isItemVisible(state.hovered) ? state.hovered : getActiveItem(root);
    placeHighlight(root, target, false);
  });
  ro.observe(host);

  placeHighlight(root, getActiveItem(root), true);

  // 移动端抽屉（MainLayout 静态渲染）：document 级事件委托，元素按 id 惰性重查，兼容 Blazor 增强导航的 DOM patch。
  const drawerEls = () => ({
    aside: document.getElementById("main-navigation"),
    toggle: document.getElementById("main-nav-toggle"),
    scrim: document.getElementById("main-nav-scrim")
  });

  const drawerIsOpen = () => document.getElementById("main-navigation")?.classList.contains("is-open") ?? false;

  const syncDrawerState = (open) => {
    const { aside, toggle, scrim } = drawerEls();
    if (!aside || !toggle || !scrim) return;
    aside.classList.toggle("is-open", open);
    scrim.classList.toggle("is-open", open);
    scrim.hidden = !open;
    toggle.setAttribute("aria-expanded", open ? "true" : "false");
    toggle.setAttribute("aria-label", open ? "关闭导航" : "打开导航");
  };

  const openDrawer = () => {
    if (drawerIsOpen()) return;
    syncDrawerState(true);
    drawerEls().aside?.focus({ preventScroll: true });
    // immediate=true 直接落到激活项，避免高亮从 0px 飞入；isConnected 防断连后访问。
    requestAnimationFrame(() => { if (root.isConnected) placeHighlight(root, getActiveItem(root), true); });
  };

  const closeDrawer = (refocus) => {
    if (!drawerIsOpen()) return;
    syncDrawerState(false);
    if (refocus) drawerEls().toggle?.focus();
  };

  const onDocClick = (e) => {
    if (window.innerWidth > 960) return;
    if (!(e.target instanceof Element)) return;
    if (e.target.closest("#main-nav-toggle")) {
      if (drawerIsOpen()) closeDrawer(false); else openDrawer();
      return;
    }
    if (e.target.closest("#main-nav-scrim")) { closeDrawer(true); return; }
    if (drawerIsOpen() && e.target.closest("#main-navigation .u040-it")) closeDrawer(false);
  };

  const onDocKeyDown = (e) => {
    if (e.key === "Escape" && drawerIsOpen()) closeDrawer(true);
  };

  const onDrawerResize = () => {
    if (window.innerWidth > 960 && drawerIsOpen()) closeDrawer(false);
  };

  document.addEventListener("click", onDocClick);
  document.addEventListener("keydown", onDocKeyDown);
  window.addEventListener("resize", onDrawerResize);

  state.cleanup = () => {
    clearTimeout(state.settleTimer);
    host.removeEventListener("pointerover", onEnter);
    host.removeEventListener("pointerleave", onLeave);
    host.removeEventListener("click", onClick);
    host.removeEventListener("transitionend", onTransitionEnd);
    host.removeEventListener("keydown", onKeyDown);
    window.removeEventListener("resize", onViewportResize);
    document.removeEventListener("click", onDocClick);
    document.removeEventListener("keydown", onDocKeyDown);
    window.removeEventListener("resize", onDrawerResize);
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
