/* Lucian UX/UI Prompt #472 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#472 */
const states = new WeakMap();

export function init(root, totalPublished) {
  if (!root) return;
  dispose(root);

  const bar = root.querySelector(".u472-bar");
  const segs = Array.from(root.querySelectorAll(".u472-s"));
  const keys = Array.from(root.querySelectorAll(".u472-lg button"));
  const si = root.querySelector(".u472-si");
  const dot = si?.querySelector("i");
  const tl = root.querySelector(".u472-tl");
  const tv = root.querySelector(".u472-tv");
  const tp = root.querySelector(".u472-tp");
  const num = root.querySelector(".u472-n");
  const rm = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  let cur = -1;
  let rafId = 0;
  let io = null;
  const cleanups = [];

  function show(i) {
    if (i === cur) return;
    const was = cur;
    cur = i;
    segs.forEach((s, k) => s.classList.toggle("is-on", k === i));
    keys.forEach((b, k) => b.classList.toggle("is-on", k === i));
    root.classList.toggle("is-hl", i >= 0);
    if (i < 0 || !keys[i] || !si || !dot || !tl || !tv || !tp) return;
    const k = keys[i];
    dot.style.background = getComputedStyle(segs[i], "::before").backgroundColor;
    dot.style.boxShadow = k.dataset.k === "f" ? "inset 0 0 0 1.5px currentColor" : "";
    tl.textContent = k.querySelector(".u472-nm")?.textContent || "";
    tv.textContent = k.dataset.v || "";
    tp.textContent = `· ${k.dataset.p || ""}`;
    if (was >= 0) {
      si.classList.remove("is-tick");
      void si.offsetWidth;
      si.classList.add("is-tick");
    }
  }

  segs.forEach((s, k) => {
    const fn = () => show(k);
    s.addEventListener("pointerenter", fn);
    cleanups.push(() => s.removeEventListener("pointerenter", fn));
  });

  if (bar) {
    const onBarLeave = () => {
      const lg = root.querySelector(".u472-lg");
      if (!lg || !lg.contains(document.activeElement)) show(-1);
    };
    bar.addEventListener("pointerleave", onBarLeave);
    cleanups.push(() => bar.removeEventListener("pointerleave", onBarLeave));
  }

  keys.forEach((b, k) => {
    const onEnter = () => show(k);
    const onLeave = () => { if (document.activeElement !== b) show(-1); };
    const onFocus = () => show(k);
    const onBlur = () => show(-1);
    const onClick = () => show(k);
    b.addEventListener("pointerenter", onEnter);
    b.addEventListener("pointerleave", onLeave);
    b.addEventListener("focus", onFocus);
    b.addEventListener("blur", onBlur);
    b.addEventListener("click", onClick);
    cleanups.push(() => {
      b.removeEventListener("pointerenter", onEnter);
      b.removeEventListener("pointerleave", onLeave);
      b.removeEventListener("focus", onFocus);
      b.removeEventListener("blur", onBlur);
      b.removeEventListener("click", onClick);
    });
  });

  function play() {
    root.classList.add("is-in");
    if (!num) return;
    const target = Number(totalPublished) || 0;
    if (rm || target === 0) {
      num.textContent = String(target);
      return;
    }
    const t0 = performance.now();
    const D = 950;
    num.textContent = "0";
    const step = (now) => {
      if (!root.isConnected) return;
      const k = Math.min(1, Math.max(0, (now - t0 - 80) / D));
      const e = 1 - Math.pow(1 - k, 3);
      num.textContent = String(Math.round(target * e));
      if (k < 1) rafId = requestAnimationFrame(step);
    };
    rafId = requestAnimationFrame(step);
  }

  if ("IntersectionObserver" in window) {
    io = new IntersectionObserver((es) => {
      if (es.some((e) => e.isIntersecting)) {
        io.disconnect();
        play();
      }
    }, { threshold: 0.2 });
    io.observe(root);
  } else {
    play();
  }

  states.set(root, () => {
    cancelAnimationFrame(rafId);
    if (io) io.disconnect();
    cleanups.forEach((fn) => fn());
  });
}

export function dispose(root) {
  const cleanup = states.get(root);
  if (cleanup) {
    cleanup();
    states.delete(root);
  }
}
