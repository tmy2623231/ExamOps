// Lucian UX/UI Prompt #437 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#437
// Toggletip 交互：点击开关（同步 aria-expanded）、点击外部/Esc 关闭、
// 视口锚定（position: fixed）防溢出与上下翻转。显示本身由 .razor.css 的 hover/focus-within 负责，
// 保证静态 SSR 无 SignalR 时立即可用。
const cleanups = new WeakMap();
const PAD = 8;
const GAP = 10;

function place(root, trigger, bubble) {
  const shown = bubble.style.display;
  bubble.style.display = 'block';
  root.setAttribute('data-positioned', 'true');
  // position:fixed 的包含块会被带 transform 的祖先改写（stagger-in 动画结束后残留的恒等变换同样算），
  // 所以先把 left/top 归零量出包含块原点，再把视口坐标换算成相对它的偏移。
  bubble.style.left = '0px';
  bubble.style.top = '0px';
  const origin = bubble.getBoundingClientRect();
  const width = origin.width;
  const height = origin.height;
  bubble.style.left = '';
  bubble.style.top = '';
  bubble.style.display = shown;
  if (!width || !height) return;

  const rect = trigger.getBoundingClientRect();
  const anchorX = rect.left + rect.width / 2;
  const left = Math.min(Math.max(anchorX - width / 2, PAD), Math.max(PAD, window.innerWidth - width - PAD));
  let top = rect.top - height - GAP;
  let flip = false;
  if (top < PAD) { top = rect.bottom + GAP; flip = true; }

  root.style.setProperty('--tip-fixed-left', `${Math.round(left - origin.left)}px`);
  root.style.setProperty('--tip-fixed-top', `${Math.round(top - origin.top)}px`);
  root.style.setProperty('--tip-arrow-left', `${Math.round(Math.min(Math.max(anchorX - left, 12), width - 12))}px`);
  if (flip) root.setAttribute('data-flip', 'bottom');
  else root.removeAttribute('data-flip');
}

export function init(root) {
  if (!root || cleanups.has(root)) return;
  const trigger = root.querySelector('.u437-trigger');
  const bubble = root.querySelector('.u437-bubble');
  if (!trigger || !bubble) return;

  const placeNow = () => place(root, trigger, bubble);

  function close() {
    root.classList.remove('is-open');
    trigger.setAttribute('aria-expanded', 'false');
  }

  const onTriggerClick = (e) => {
    e.preventDefault();
    e.stopPropagation();
    const open = !root.classList.contains('is-open');
    root.classList.toggle('is-open', open);
    trigger.setAttribute('aria-expanded', String(open));
    if (open) placeNow();
  };
  const onShow = () => placeNow();
  const onDocPointer = (e) => { if (!root.contains(e.target)) close(); };
  const onKey = (e) => {
    if (e.key === 'Escape' && root.classList.contains('is-open')) {
      close();
      trigger.focus({ preventScroll: true });
    }
  };

  trigger.addEventListener('click', onTriggerClick);
  root.addEventListener('pointerenter', onShow);
  root.addEventListener('focusin', onShow);
  document.addEventListener('pointerdown', onDocPointer, true);
  document.addEventListener('keydown', onKey, true);
  window.addEventListener('scroll', onShow, { capture: true, passive: true });
  window.addEventListener('resize', onShow, { passive: true });

  cleanups.set(root, () => {
    trigger.removeEventListener('click', onTriggerClick);
    root.removeEventListener('pointerenter', onShow);
    root.removeEventListener('focusin', onShow);
    document.removeEventListener('pointerdown', onDocPointer, true);
    document.removeEventListener('keydown', onKey, true);
    window.removeEventListener('scroll', onShow, { capture: true });
    window.removeEventListener('resize', onShow);
    close();
  });
}

export function dispose(root) {
  const fn = cleanups.get(root);
  if (fn) { fn(); cleanups.delete(root); }
}
