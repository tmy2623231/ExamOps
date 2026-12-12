/* ExamOps 主题运行时模块（ES module，不挂 window 全局）。
   职责：apply / persist / notify（自 App.razor head 脚本迁出）；跨标签页经 storage 事件同步。
   主题键契约（C1/D3）：data-theme 取值仅 neon-yellow / neon-yellow-dark，localStorage 键 examops-theme，
   旧值 light/dark 在读取时一次性迁移写回。 */
const KEY = "examops-theme";
const LIGHT = "neon-yellow";
const DARK = "neon-yellow-dark";

// 与 themes/neon-yellow.css 的 --color-bg 保持硬镜像（浏览器 chrome 呈现提示，无 CSS 令牌可读）。
const THEME_COLOR = { [LIGHT]: "#F4F2EB", [DARK]: "#0B0C0E" };

const subscribers = new Set();

function migrateLegacy(saved) {
  if (saved === LIGHT || saved === DARK) return saved;
  const migrated = saved === "dark" ? DARK : saved === "light" ? LIGHT : null;
  if (migrated) {
    try { localStorage.setItem(KEY, migrated); } catch {}
  }
  return migrated;
}

function current() {
  const fromAttr = document.documentElement.getAttribute("data-theme");
  if (fromAttr === LIGHT || fromAttr === DARK) return fromAttr;
  try {
    const migrated = migrateLegacy(localStorage.getItem(KEY));
    if (migrated) return migrated;
  } catch {}
  return document.documentElement.getAttribute("data-theme") === DARK ? DARK : LIGHT;
}

function applyDom(theme) {
  document.documentElement.setAttribute("data-theme", theme);
  const schemeMeta = document.querySelector('meta[name="color-scheme"]');
  if (schemeMeta) schemeMeta.setAttribute("content", theme === DARK ? "dark" : "light");
  const colorMeta = document.querySelector('meta[name="theme-color"]');
  if (colorMeta) colorMeta.setAttribute("content", THEME_COLOR[theme]);
}

function notify(theme) {
  for (const fn of subscribers) {
    try { fn(theme); } catch {}
  }
}

export function getTheme() {
  return current();
}

export function setTheme(theme) {
  const next = theme === DARK ? DARK : LIGHT;
  try { localStorage.setItem(KEY, next); } catch {}
  applyDom(next);
  notify(next);
  return next;
}

export function toggleTheme() {
  return setTheme(current() === DARK ? LIGHT : DARK);
}

export function subscribe(fn) {
  subscribers.add(fn);
  return () => subscribers.delete(fn);
}

// 跨标签页同步：其它标签改了 localStorage，本页跟随刷新（App 级监听，属模块自身职责而非组件级补丁）。
window.addEventListener("storage", (e) => {
  if (e.key !== KEY) return;
  const theme = current();
  applyDom(theme);
  notify(theme);
});
