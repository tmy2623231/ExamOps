/* Lucian UX/UI Prompt #021 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#021 */
/* 主题运行时统一走 /js/theme.js 模块（不依赖任何 window 全局）；外部主题变化经订阅回调同步组件状态，退订在 dispose。 */
import { getTheme, toggleTheme, subscribe } from "/js/theme.js?v=1";

const cleanups = new WeakMap();

export function init(root, dotnetRef) {
  if (!root) return;
  dispose(root);
  const sw = root.querySelector(".u021-sw");
  if (!sw) return;

  const onExternal = (theme) => {
    dotnetRef?.invokeMethodAsync("OnThemeChanged", theme === "neon-yellow-dark");
  };

  const unsubscribe = subscribe(onExternal);

  cleanups.set(root, () => {
    unsubscribe();
  });
}

export function isNight() {
  return getTheme() === "neon-yellow-dark";
}

export function toggle() {
  return toggleTheme();
}

export function dispose(root) {
  const fn = cleanups.get(root);
  if (fn) {
    fn();
    cleanups.delete(root);
  }
}
