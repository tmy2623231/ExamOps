// Lucian UX/UI Prompt #444 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#444
// 方向键在步骤间移动焦点（roving tabindex）；reduced-motion 下仅改变焦点，不做动画。
const cleanups = new WeakMap();

export function init(root) {
  if (!root || cleanups.has(root)) return;
  const rail = root.querySelector('.u444-rail');
  if (!rail) return;
  const dots = Array.from(rail.querySelectorAll('.u444-dot'));
  if (dots.length === 0) return;

  let cur = Math.max(0, dots.findIndex(d => d.closest('.u444-s')?.getAttribute('aria-current') === 'step'));
  function sync() {
    dots.forEach((d, i) => { d.tabIndex = i === cur ? 0 : -1; });
  }
  sync();

  const onKey = (e) => {
    const d = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0;
    if (!d) return;
    e.preventDefault();
    e.stopPropagation();
    cur = Math.max(0, Math.min(dots.length - 1, cur + d));
    sync();
    dots[cur].focus({ preventScroll: true });
  };
  const onFocusIn = (e) => {
    const i = dots.indexOf(e.target);
    if (i >= 0) { cur = i; sync(); }
  };

  rail.addEventListener('keydown', onKey);
  rail.addEventListener('focusin', onFocusIn);
  cleanups.set(root, () => {
    rail.removeEventListener('keydown', onKey);
    rail.removeEventListener('focusin', onFocusIn);
  });
}

export function dispose(root) {
  const fn = cleanups.get(root);
  if (fn) { fn(); cleanups.delete(root); }
}
