/* Lucian UX/UI Prompt #021 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#021 */
const cleanups = new WeakMap();

function getTheme() {
  if (window.examopsTheme && typeof window.examopsTheme.get === "function") {
    return window.examopsTheme.get();
  }
  try {
    const saved = localStorage.getItem("examops-theme");
    if (saved === "dark" || saved === "light") return saved;
  } catch {}
  return document.documentElement.getAttribute("data-theme") === "dark" ? "dark" : "light";
}

function toggleGlobalTheme() {
  if (window.examopsTheme && typeof window.examopsTheme.toggle === "function") {
    return window.examopsTheme.toggle();
  }
  const next = getTheme() === "dark" ? "light" : "dark";
  try { localStorage.setItem("examops-theme", next); } catch {}
  document.documentElement.setAttribute("data-theme", next);
  window.dispatchEvent(new CustomEvent("examops-theme-changed", { detail: { theme: next, dark: next === "dark" } }));
  return next;
}

export function init(root, dotNetRef) {
  if (!root) return false;
  dispose(root);
  const sw = root.querySelector(".u021-sw");
  if (!sw) return false;

  const sync = (notifyDotNet) => {
    const isNight = getTheme() === "dark";
    root.classList.toggle("is-night", isNight);
    sw.setAttribute("aria-checked", String(isNight));
    if (notifyDotNet && dotNetRef) {
      dotNetRef.invokeMethodAsync("OnThemeChanged", isNight).catch(() => {});
    }
    return isNight;
  };

  const onClick = () => {
    toggleGlobalTheme();
    sync(true);
  };

  const onExternal = () => sync(true);

  sw.addEventListener("click", onClick);
  window.addEventListener("examops-theme-changed", onExternal);

  cleanups.set(root, () => {
    sw.removeEventListener("click", onClick);
    window.removeEventListener("examops-theme-changed", onExternal);
  });

  return sync(false);
}

export function toggleTheme() {
  toggleGlobalTheme();
}

export function dispose(root) {
  const fn = cleanups.get(root);
  if (fn) {
    fn();
    cleanups.delete(root);
  }
}
