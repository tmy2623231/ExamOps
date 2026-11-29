/* Lucian UX/UI Prompt #095 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#095 */
const instances = new WeakMap();

export function init(root, seriesList) {
  if (!root || !seriesList || seriesList.length === 0) return;
  dispose(root);

  const lab = root.querySelector(".u095-lab");
  const big = root.querySelector(".u095-v b");
  const dl = root.querySelector(".u095-dl");
  const seg = root.querySelector(".u095-seg");
  const segs = Array.from(seg.querySelectorAll("button"));
  const grid = root.querySelector(".u095-grid");
  const bars = root.querySelector(".u095-bars");
  const avg = root.querySelector(".u095-avg");
  const tip = root.querySelector(".u095-tip");
  const ch = root.querySelector(".u095-ch");
  const rm = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  seg.style.setProperty("--cnt", String(seriesList.length));
  bars.innerHTML = "";
  grid.innerHTML = "";

  const B = [];
  for (let i = 0; i < 12; i++) {
    const b = document.createElement("button");
    b.type = "button";
    b.className = "u095-b off";
    b.tabIndex = -1;
    b.innerHTML = "<i></i><em></em>";
    bars.appendChild(b);
    B.push(b);
  }
  const G = [0, 1, 2, 3].map((k) => {
    const g = document.createElement("div");
    g.className = "u095-gl";
    g.style.bottom = ((k / 3) * 100).toFixed(3) + "%";
    g.innerHTML = "<span></span>";
    grid.appendChild(g);
    return g;
  });

  let data = seriesList;
  let set = 0, act = -1, pin = -1, shown = 0, tw = 0;

  function nice(m) {
    if (m <= 3) return 3;
    const p = Math.pow(10, Math.floor(Math.log10(m / 3)));
    const s = [1, 2, 2.5, 5, 10].map((k) => k * p).find((k) => k * 3 >= m) || 10 * p;
    return s * 3;
  }

  function roll(to, unit) {
    cancelAnimationFrame(tw);
    const from = shown, t0 = performance.now(), dur = rm ? 1 : 400;
    const f = (n) => {
      if (!root.isConnected) return;
      const k = Math.min(1, (n - t0) / dur);
      const e = 1 - Math.pow(1 - k, 3);
      shown = from + (to - from) * e;
      big.textContent = `${Math.round(shown).toLocaleString("zh-CN")} ${unit}`;
      if (k < 1) tw = requestAnimationFrame(f);
    };
    tw = requestAnimationFrame(f);
  }

  function header() {
    const d = data[set];
    const pts = d.points || [];
    const unit = d.unit || "";
    const idx = act >= 0 ? act : pin;
    if (idx >= 0 && idx < pts.length) {
      lab.textContent = pts[idx].fullLabel;
      roll(pts[idx].value, unit);
      if (idx > 0 && pts[idx - 1].value > 0) {
        const diff = Math.round(((pts[idx].value - pts[idx - 1].value) / pts[idx - 1].value) * 100);
        dl.textContent = `${diff >= 0 ? "+" : ""}${diff}% 环比`;
        dl.classList.toggle("dn", diff < 0);
      } else {
        dl.textContent = "";
      }
    } else {
      const sum = pts.reduce((a, b) => a + b.value, 0);
      lab.textContent = d.title;
      roll(sum, unit);
      const mean = pts.length ? (sum / pts.length).toFixed(1) : "0";
      dl.textContent = `均值 ${mean}`;
      dl.classList.remove("dn");
    }
  }

  function draw(k, first) {
    set = k; act = -1; pin = -1;
    const d = data[k];
    const pts = (d.points || []).slice(0, 12);
    const n = pts.length;
    const vals = pts.map((p) => p.value);
    const max = nice(Math.max(...vals, 0));
    const mean = n ? vals.reduce((a, b) => a + b, 0) / n : 0;

    segs.forEach((s, j) => s.setAttribute("aria-pressed", String(j === k)));
    seg.style.setProperty("--k", String(k));

    B.forEach((b, j) => {
      const on = j < n;
      b.classList.toggle("off", !on);
      b.classList.remove("on", "pin");
      b.classList.toggle("last", j === n - 1);
      b.style.setProperty("--d", String(j));
      b.style.setProperty("--pad", n > 8 ? "2.5px" : "6px");
      if (on) {
        b.querySelector("em").textContent = pts[j].shortLabel;
        b.setAttribute("aria-label", `${pts[j].fullLabel} ${pts[j].value}${d.unit || ""}`);
        b.style.setProperty("--h", first ? "0" : (pts[j].value / max).toFixed(3));
      } else {
        b.style.setProperty("--h", "0");
      }
      b.tabIndex = on && j === n - 1 ? 0 : -1;
    });

    if (first) {
      requestAnimationFrame(() => requestAnimationFrame(() => {
        B.forEach((b, j) => { if (j < n) b.style.setProperty("--h", (pts[j].value / max).toFixed(3)); });
      }));
    }

    G.forEach((g, j) => {
      g.firstChild.textContent = String(Math.round((max * j) / 3));
      g.firstChild.style.opacity = Math.abs(j / 3 - mean / max) < 0.08 ? "0" : "1";
    });
    avg.style.setProperty("--a", (mean / max).toFixed(3));
    root.classList.remove("has");
    header();
  }

  function show(j) {
    act = j;
    B.forEach((b, k) => b.classList.toggle("on", k === j || (j < 0 && k === pin)));
    const idx = j >= 0 ? j : pin;
    const pts = data[set].points || [];
    root.classList.toggle("has", idx >= 0 && idx < pts.length);
    if (idx >= 0 && idx < pts.length) {
      const b = B[idx];
      tip.firstChild.textContent = `${pts[idx].shortLabel} · ${pts[idx].value}${data[set].unit || ""}`;
      tip.querySelector("small").textContent = "";
      const cw = ch.clientWidth || 300;
      const tw2 = tip.offsetWidth || 80;
      const cx = b.offsetLeft + b.offsetWidth / 2;
      const hh = parseFloat(b.style.getPropertyValue("--h") || "0") * (ch.clientHeight - 26);
      tip.style.setProperty("--tx", Math.max(0, Math.min(cw - tw2, cx - tw2 / 2)).toFixed(1) + "px");
      tip.style.setProperty("--ty", Math.max(-4, ch.clientHeight - 26 - hh - 34).toFixed(1) + "px");
    }
    header();
  }

  function idxAt(x) {
    const n = (data[set].points || []).length;
    let best = 0;
    for (let j = 0; j < n; j++) {
      const r = B[j].getBoundingClientRect();
      if (x >= r.left) best = j;
    }
    return best;
  }

  const onMove = (e) => show(idxAt(e.clientX));
  const onDown = (e) => { if (e.pointerType !== "mouse") { bars.setPointerCapture(e.pointerId); show(idxAt(e.clientX)); } };
  const onLeave = () => show(-1);
  const onClick = (e) => {
    const b = e.target.closest(".u095-b");
    if (!b) return;
    const j = B.indexOf(b);
    pin = pin === j ? -1 : j;
    B.forEach((x, k) => x.classList.toggle("pin", k === pin));
    show(j);
  };
  const onKey = (e) => {
    const n = (data[set].points || []).length;
    const j = B.indexOf(document.activeElement);
    let to = e.key === "ArrowRight" ? j + 1 : e.key === "ArrowLeft" ? j - 1 : e.key === "Home" ? 0 : e.key === "End" ? n - 1 : null;
    if (to === null) return;
    e.preventDefault();
    to = Math.max(0, Math.min(n - 1, to));
    B.forEach((b, k) => { b.tabIndex = k === to ? 0 : -1; });
    B[to].focus();
    show(to);
  };
  const onFocusIn = (e) => { const j = B.indexOf(e.target); if (j >= 0) show(j); };
  const onFocusOut = (e) => { if (!bars.contains(e.relatedTarget)) show(-1); };

  bars.addEventListener("pointermove", onMove);
  bars.addEventListener("pointerdown", onDown);
  bars.addEventListener("pointerleave", onLeave);
  bars.addEventListener("click", onClick);
  bars.addEventListener("keydown", onKey);
  bars.addEventListener("focusin", onFocusIn);
  bars.addEventListener("focusout", onFocusOut);

  const segHandlers = segs.map((s, k) => {
    const fn = () => { if (k !== set && k < data.length) draw(k, false); };
    s.addEventListener("click", fn);
    return [s, fn];
  });

  draw(0, !rm);

  instances.set(root, {
    update(nextSeries) {
      data = nextSeries;
      set = Math.min(set, data.length - 1);
      draw(set, false);
    },
    destroy() {
      cancelAnimationFrame(tw);
      bars.removeEventListener("pointermove", onMove);
      bars.removeEventListener("pointerdown", onDown);
      bars.removeEventListener("pointerleave", onLeave);
      bars.removeEventListener("click", onClick);
      bars.removeEventListener("keydown", onKey);
      bars.removeEventListener("focusin", onFocusIn);
      bars.removeEventListener("focusout", onFocusOut);
      segHandlers.forEach(([s, fn]) => s.removeEventListener("click", fn));
    }
  });
}

export function update(root, seriesList) {
  const inst = instances.get(root);
  if (inst) inst.update(seriesList);
  else init(root, seriesList);
}

export function dispose(root) {
  const inst = instances.get(root);
  if (inst) {
    inst.destroy();
    instances.delete(root);
  }
}
