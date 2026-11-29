/* Lucian UX/UI Prompt #021 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#021 */
const cleanups = new WeakMap();

function readTheme() {
  try {
    const saved = localStorage.getItem("examops-theme");
    if (saved === "dark" || saved === "light") return saved;
  } catch {}
  const attr = document.documentElement.getAttribute("data-theme");
  if (attr === "dark" || attr === "light") return attr;
  return window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

function applyTheme(dark, persist) {
  const theme = dark ? "dark" : "light";
  window.__examopsTheme = theme;
  if (persist) {
    try { localStorage.setItem("examops-theme", theme); } catch {}
  }
  document.documentElement.setAttribute("data-theme", theme);
  window.dispatchEvent(new CustomEvent("examops-theme-changed", { detail: { dark } }));
}

export function init(root) {
  if (!root) return;
  const sw = root.querySelector(".u021-sw");
  if (!sw) return;

  const sync = () => {
    const theme = readTheme();
    window.__examopsTheme = theme;
    if (document.documentElement.getAttribute("data-theme") !== theme) {
      document.documentElement.setAttribute("data-theme", theme);
    }
    const isNight = theme === "dark";
    root.classList.toggle("is-night", isNight);
    sw.setAttribute("aria-checked", String(isNight));
  };

  const onClick = () => {
    const nextNight = readTheme() !== "dark";
    applyTheme(nextNight, true);
    sync();
  };

  const onExternal = () => sync();

  sw.addEventListener("click", onClick);
  window.addEventListener("examops-theme-changed", onExternal);
  window.addEventListener("storage", onExternal);
  sync();

  cleanups.set(root, () => {
    sw.removeEventListener("click", onClick);
    window.removeEventListener("examops-theme-changed", onExternal);
    window.removeEventListener("storage", onExternal);
  });
}

export function toggleTheme() {
  applyTheme(readTheme() !== "dark", true);
}

export function dispose(root) {
  const fn = cleanups.get(root);
  if (fn) {
    fn();
    cleanups.delete(root);
  }
}
