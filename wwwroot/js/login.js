// Lucian UX/UI Prompt #062 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#062
// Lucian UX/UI Prompt #403 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#403
// Lucian UX/UI Prompt #437 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#437
// 登录页静态 SSR 交互：显隐密码、Caps Lock、加载态、摇头（#062/#403）
// + 静态页 [data-infotip] 点击/Hover/Escape 与视口锚定定位（#437）。
const PAD = 8;
const GAP = 10;

const form = document.querySelector('.login-form');
const password = document.getElementById('password');
const eye = document.querySelector('.login-eye');
const caps = document.querySelector('.login-caps');
const submit = document.querySelector('.login-submit');
const card = document.getElementById('login-card');

if (eye && password) {
  eye.addEventListener('click', () => {
    const show = eye.getAttribute('aria-pressed') !== 'true';
    eye.setAttribute('aria-pressed', String(show));
    eye.setAttribute('aria-label', show ? '隐藏密码' : '显示密码');
    password.type = show ? 'text' : 'password';
    password.focus({ preventScroll: true });
  });
}

function syncCaps(event) {
  if (!caps || !event.getModifierState) return;
  caps.classList.toggle('is-on', event.getModifierState('CapsLock'));
}
if (password) {
  password.addEventListener('keydown', syncCaps);
  password.addEventListener('keyup', syncCaps);
  password.addEventListener('blur', () => caps && caps.classList.remove('is-on'));
}

if (form && submit) {
  form.addEventListener('submit', () => {
    if (submit.classList.contains('is-busy')) return;
    submit.classList.add('is-busy');
    submit.disabled = true;
    submit.setAttribute('aria-busy', 'true');
  });
}

if (card && card.classList.contains('is-error')) {
  card.addEventListener('animationend', (event) => {
    if (event.target === card) card.classList.remove('is-error');
  }, { once: true });
}

function placeTip(host) {
  const trigger = host.querySelector('.u437-trigger');
  const bubble = host.querySelector('.u437-bubble');
  if (!trigger || !bubble) return;
  const shown = bubble.style.display;
  bubble.style.display = 'block';
  host.setAttribute('data-positioned', 'true');
  // position:fixed 的包含块会被带 transform 的祖先改写，先归零量出包含块原点再换算视口坐标。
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

  host.style.setProperty('--tip-fixed-left', `${Math.round(left - origin.left)}px`);
  host.style.setProperty('--tip-fixed-top', `${Math.round(top - origin.top)}px`);
  host.style.setProperty('--tip-arrow-left', `${Math.round(Math.min(Math.max(anchorX - left, 12), width - 12))}px`);
  if (flip) host.setAttribute('data-flip', 'bottom');
  else host.removeAttribute('data-flip');
}

function closeTip(host) {
  host.classList.remove('is-open');
  const trigger = host.querySelector('.u437-trigger');
  if (trigger) trigger.setAttribute('aria-expanded', 'false');
}

const tipHosts = Array.from(document.querySelectorAll('[data-infotip]'));

tipHosts.forEach((host) => {
  const trigger = host.querySelector('.u437-trigger');
  if (!trigger) return;
  trigger.addEventListener('click', (event) => {
    event.preventDefault();
    event.stopPropagation();
    tipHosts.forEach((other) => { if (other !== host) closeTip(other); });
    const open = !host.classList.contains('is-open');
    host.classList.toggle('is-open', open);
    trigger.setAttribute('aria-expanded', String(open));
    if (open) placeTip(host);
  });
  host.addEventListener('pointerenter', () => placeTip(host));
  host.addEventListener('focusin', () => placeTip(host));
});

document.addEventListener('pointerdown', (event) => {
  tipHosts.forEach((host) => { if (!host.contains(event.target)) closeTip(host); });
}, true);

document.addEventListener('keydown', (event) => {
  if (event.key !== 'Escape') return;
  tipHosts.forEach(closeTip);
});

const placeOpenTips = () => {
  tipHosts.forEach((host) => {
    if (host.classList.contains('is-open') || host.matches(':hover') || host.matches(':focus-within')) placeTip(host);
  });
};
window.addEventListener('resize', placeOpenTips, { passive: true });
window.addEventListener('scroll', placeOpenTips, { capture: true, passive: true });
