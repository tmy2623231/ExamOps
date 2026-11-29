/* Lucian UX/UI Prompt #096 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#096 */
const instances = new WeakMap();

export function init(root, seriesList) {
  if (!root || !seriesList || seriesList.length === 0) return;
  dispose(root);

  const uid = "u096" + Math.random().toString(36).slice(2, 7);
  const q = (s) => root.querySelector(s);
  const price = q(".u096-p"), dB = q(".u096-d b"), dS = q(".u096-d span"), ch = q(".u096-ch"), tag = q(".u096-tag");
  const base = q(".u096-base"), line = q(".u096-line"), area = q(".u096-area"), ref = q(".u096-ref");
  const cur = q(".u096-cur"), dot = q(".u096-dot"), ring = q(".u096-ring");
  const grid = q(".u096-grid"), xaxis = q(".u096-xaxis");
  const rect = q(".u096-cp rect"), rg = q(".u096-rg"), btns = Array.from(rg.querySelectorAll("button"));
  const rm = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  q(".u096-gd").id = uid + "g";
  q(".u096-cp").id = uid + "c";
  area.setAttribute("fill", `url(#${uid}g)`);
  q(".u096-clip").setAttribute("clip-path", `url(#${uid}c)`);
  rg.style.setProperty("--cnt", String(seriesList.length));

  grid.innerHTML = "";
  const G = [0, 1, 2, 3].map((idx) => {
    const g = document.createElement("div");
    g.className = "u096-gl";
    g.style.bottom = ((idx / 3) * 100).toFixed(3) + "%";
    g.innerHTML = "<span></span>";
    grid.appendChild(g);
    return g;
  });

  const W = 420, H = 166, PT = 14, PB = 2;
  let data = seriesList;
  let k = 0, ys = null, at = 0, scrub = false, tw = 0, back = 0, touching = false;

  const pointsOf = () => (data[k]?.points?.length ? data[k].points : [{ shortLabel: "-", fullLabel: "-", value: 0 }]);
  const X = (i, n) => (n <= 1 ? W / 2 : 8 + (i / (n - 1)) * (W - 16));

  function niceMax(m) {
    if (m <= 3) return 3;
    const p = Math.pow(10, Math.floor(Math.log10(m / 3)));
    const s = [1, 2, 2.5, 5, 10].map((v) => v * p).find((v) => v * 3 >= m) || 10 * p;
    return s * 3;
  }

  function syncAxes(pts) {
    const vals = pts.map((p) => p.value);
    const max = niceMax(Math.max(...vals, 0));
    G.forEach((g, idx) => {
      g.firstChild.textContent = String(Math.round((max * idx) / 3));
    });
    xaxis.innerHTML = "";
    const n = pts.length;
    const step = n > 7 ? Math.ceil((n - 1) / 6) : 1;
    for (let i = 0; i < n; i += step) {
      const em = document.createElement("em");
      em.textContent = pts[i].shortLabel;
      xaxis.appendChild(em);
    }
    if (n > 1 && (n - 1) % step !== 0) {
      const em = document.createElement("em");
      em.textContent = pts[n - 1].shortLabel;
      xaxis.appendChild(em);
    }
    return max;
  }

  function proj(pts) {
    const max = syncAxes(pts);
    const vals = pts.map((p) => p.value);
    return vals.map((x) => PT + (1 - x / max) * (H - PT - PB));
  }

  function resample(arr, targetLen) {
    if (!arr || arr.length === 0) return Array(targetLen).fill(H - PB);
    if (arr.length === targetLen) return arr.slice();
    const out = [];
    for (let i = 0; i < targetLen; i++) {
      const pos = targetLen === 1 ? 0 : (i / (targetLen - 1)) * (arr.length - 1);
      const a = Math.floor(pos), b = Math.min(arr.length - 1, a + 1);
      out.push(arr[a] + (arr[b] - arr[a]) * (pos - a));
    }
    return out;
  }

  function buildPath(yArr) {
    const n = yArr.length;
    return yArr.map((v, i) => `${i ? "L" : "M"}${X(i, n).toFixed(1)} ${v.toFixed(1)}`).join("");
  }

  function yAt(i) {
    const a = Math.floor(i), b = Math.min(ys.length - 1, a + 1);
    return ys[a] + (ys[b] - ys[a]) * (i - a);
  }

  function paint() {
    const n = ys.length;
    const p = buildPath(ys);
    base.setAttribute("d", p);
    line.setAttribute("d", p);
    area.setAttribute("d", `${p}L${X(n - 1, n).toFixed(1)} ${H}L${X(0, n).toFixed(1)} ${H}Z`);
    ref.setAttribute("y1", ys[0]);
    ref.setAttribute("y2", ys[0]);
    place();
  }

  function place() {
    const pts = pointsOf();
    const n = pts.length;
    const clamped = Math.max(0, Math.min(n - 1, at));
    const idxInt = Math.round(clamped);
    const x = X(clamped, n);
    const y = yAt(clamped);
    const unit = data[k].unit || "人次";
    const total = pts.reduce((s, p) => s + p.value, 0);
    const val = scrub ? pts[idxInt].value : total;
    const d0 = pts[idxInt].value - pts[0].value;

    rect.setAttribute("width", x.toFixed(1));
    cur.setAttribute("x1", x); cur.setAttribute("x2", x);
    dot.setAttribute("cx", x); dot.setAttribute("cy", y);
    ring.setAttribute("cx", x); ring.setAttribute("cy", y);
    root.classList.toggle("dn", scrub && d0 < 0);

    price.textContent = `${val.toLocaleString("zh-CN")} ${unit}`;
    if (scrub) {
      dB.textContent = `${pts[idxInt].fullLabel}`;
      dS.textContent = `${d0 >= 0 ? "+" : ""}${d0} 较期初`;
    } else {
      const peak = Math.max(...pts.map((p) => p.value));
      dB.textContent = `峰值 ${peak} ${unit}`;
      dS.textContent = data[k].title;
    }

    tag.textContent = `${pts[idxInt].shortLabel} · ${pts[idxInt].value}${unit}`;
    const cw = ch.clientWidth || W;
    const tw2 = tag.offsetWidth || 64;
    const px = (x / W) * cw;
    tag.style.setProperty("--tx", Math.max(6, Math.min(cw - tw2 - 6, px - tw2 / 2)).toFixed(1) + "px");
    ch.setAttribute("aria-valuemax", String(Math.max(0, n - 1)));
    ch.setAttribute("aria-valuenow", String(idxInt));
    ch.setAttribute("aria-valuetext", `${pts[idxInt].fullLabel} ${pts[idxInt].value} ${unit}`);
  }

  function morph(to) {
    cancelAnimationFrame(tw);
    const from = resample(ys, to.length);
    const t0 = performance.now();
    const dur = rm ? 1 : 600;
    const frame = (now) => {
      if (!root.isConnected) return;
      const t = Math.min(1, (now - t0) / dur);
      const e = t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
      ys = from.map((y, i) => y + (to[i] - y) * e);
      paint();
      if (t < 1) tw = requestAnimationFrame(frame);
    };
    tw = requestAnimationFrame(frame);
  }

  function goBack() {
    cancelAnimationFrame(back);
    const target = pointsOf().length - 1;
    const from = at, t0 = performance.now(), dur = rm ? 1 : 400;
    const frame = (now) => {
      if (!root.isConnected) return;
      const t = Math.min(1, (now - t0) / dur);
      const e = 1 - Math.pow(1 - t, 3);
      at = from + (target - from) * e;
      place();
      if (t < 1) back = requestAnimationFrame(frame);
    };
    back = requestAnimationFrame(frame);
  }

  function idxFromEvent(e) {
    const n = pointsOf().length;
    const r = ch.getBoundingClientRect();
    const ratio = (e.clientX - r.left) / Math.max(1, r.width);
    return Math.max(0, Math.min(n - 1, ratio * (n - 1)));
  }

  function startScrub(e) { cancelAnimationFrame(back); scrub = true; root.classList.add("scrub"); at = idxFromEvent(e); place(); }
  function endScrub() { if (!scrub) return; scrub = false; root.classList.remove("scrub"); goBack(); }

  const onDown = (e) => { if (e.pointerType !== "mouse") { touching = true; ch.setPointerCapture(e.pointerId); startScrub(e); } };
  const onMove = (e) => { if (e.pointerType === "mouse" || touching) startScrub(e); };
  const onUp = () => { if (touching) { touching = false; endScrub(); } };
  const onLeave = (e) => { if (e.pointerType === "mouse") endScrub(); };
  const onKey = (e) => {
    const n = pointsOf().length;
    let s = e.key === "ArrowLeft" ? -1 : e.key === "ArrowRight" ? 1 : e.key === "Home" ? -n : e.key === "End" ? n : null;
    if (e.key === "Escape") { endScrub(); return; }
    if (s === null) return;
    e.preventDefault();
    cancelAnimationFrame(back);
    scrub = true; root.classList.add("scrub");
    at = Math.max(0, Math.min(n - 1, Math.round(at) + s));
    place();
  };

  ch.addEventListener("pointerdown", onDown);
  ch.addEventListener("pointermove", onMove);
  ch.addEventListener("pointerup", onUp);
  ch.addEventListener("pointercancel", onUp);
  ch.addEventListener("pointerleave", onLeave);
  ch.addEventListener("keydown", onKey);
  ch.addEventListener("blur", endScrub);

  const btnHandlers = btns.map((b, j) => {
    const fn = () => {
      if (j === k || j >= data.length) return;
      k = j;
      rg.style.setProperty("--k", String(j));
      btns.forEach((x, i) => x.setAttribute("aria-pressed", String(i === j)));
      at = pointsOf().length - 1;
      morph(proj(pointsOf()));
    };
    b.addEventListener("click", fn);
    return [b, fn];
  });

  at = pointsOf().length - 1;
  rg.style.setProperty("--k", "0");
  morph(proj(pointsOf()));

  instances.set(root, {
    update(nextSeries) {
      data = nextSeries;
      k = Math.min(k, data.length - 1);
      at = pointsOf().length - 1;
      morph(proj(pointsOf()));
    },
    destroy() {
      cancelAnimationFrame(tw);
      cancelAnimationFrame(back);
      ch.removeEventListener("pointerdown", onDown);
      ch.removeEventListener("pointermove", onMove);
      ch.removeEventListener("pointerup", onUp);
      ch.removeEventListener("pointercancel", onUp);
      ch.removeEventListener("pointerleave", onLeave);
      ch.removeEventListener("keydown", onKey);
      ch.removeEventListener("blur", endScrub);
      btnHandlers.forEach(([b, fn]) => b.removeEventListener("click", fn));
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
