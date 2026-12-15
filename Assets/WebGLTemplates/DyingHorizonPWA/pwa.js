(() => {
  "use strict";
  const $ = (id) => document.getElementById(id), on = (el, ev, fn) => el.addEventListener(ev, fn);
  const hide = (el, y) => el.classList.toggle("dh-hidden", !!y);
  const isMobile = new URLSearchParams(location.search).get("mobile") === "1" || matchMedia("(pointer:coarse)").matches || "ontouchstart" in window || (navigator.maxTouchPoints || 0) > 0;
  const inp = (window.__dhMobileInput = { moveX: 0, moveY: 0, aimX: 0, aimY: 0, heldFlags: 0, latchedFlags: 0, requestedWeaponSlot: -2, quickUseSlot: 0, isMobile });

  const canvas = $("unity-canvas"), loader = $("dh-loader"), fill = $("dh-progress-fill");
  const statusEl = $("dh-load-status"), pctEl = $("dh-load-pct"), retryBtn = $("dh-retry-btn");
  on(canvas, "contextmenu", (e) => e.preventDefault());

  const bindStick = (zone, dz, onVec, onEnd) => {
    const base = zone.querySelector(".dh-stick-base"), knob = zone.querySelector(".dh-stick-knob");
    let pid = null, cx = 0, cy = 0, maxR = 42;
    const reset = () => { pid = null; knob.style.transform = "translate3d(0,0,0)"; onEnd(base); };
    const move = (x, y) => {
      const dx = x - cx, dy = y - cy, d = Math.hypot(dx, dy);
      const c = Math.min(d, maxR), nx = d > 1e-3 ? dx / d : 0, ny = d > 1e-3 ? dy / d : 0, m = c / maxR;
      knob.style.transform = `translate3d(${(nx * c).toFixed(1)}px,${(ny * c).toFixed(1)}px,0)`;
      if (m < dz) onVec(0, 0, 0, base);
      else { const s = (m - dz) / (1 - dz); onVec(nx * s, -ny * s, m, base); }
    };
    on(zone, "pointerdown", (e) => {
      if (pid !== null) return;
      e.preventDefault(); pid = e.pointerId;
      try { zone.setPointerCapture(pid); } catch {}
      const r = base.getBoundingClientRect();
      cx = r.left + r.width / 2; cy = r.top + r.height / 2; maxR = Math.max(24, r.width * 0.42);
      move(e.clientX, e.clientY);
    });
    on(zone, "pointermove", (e) => { if (e.pointerId === pid) { e.preventDefault(); move(e.clientX, e.clientY); } });
    on(zone, "pointerup", (e) => { if (e.pointerId === pid) { e.preventDefault(); reset(); } });
    on(zone, "pointercancel", (e) => { if (e.pointerId === pid) reset(); });
  };

  if (isMobile) {
    const root = $("dh-mobile-controls");
    hide(root, false); root.setAttribute("aria-hidden", "false");
    let sFire = false, bFire = false, sSprint = false, tSprint = false, tStealth = false;
    const syncFlags = () => {
      const sprintOn = !tStealth && (sSprint || tSprint);
      inp.heldFlags = (sFire || bFire ? 1 : 0) | (sprintOn ? 16 : 0) | (tStealth ? 32 : 0);
    };

    bindStick($("dh-stick-move"), 0.14,
      (x, y, m, base) => { inp.moveX = x; inp.moveY = y; sSprint = !tStealth && m >= 0.85; base.classList.toggle("is-sprinting", !tStealth && (sSprint || tSprint)); syncFlags(); },
      (base) => { inp.moveX = inp.moveY = 0; sSprint = false; base.classList.toggle("is-sprinting", !tStealth && tSprint); syncFlags(); });
    bindStick($("dh-stick-aim"), 0.12,
      (x, y, m, base) => { inp.aimX = x; inp.aimY = y; sFire = m >= 0.65; if (sFire) inp.latchedFlags |= 1; base.classList.toggle("is-firing", sFire); syncFlags(); },
      (base) => { inp.aimX = inp.aimY = 0; sFire = false; base.classList.remove("is-firing"); syncFlags(); });

    const fireBtn = $("dh-btn-fire"), offFire = () => { bFire = false; fireBtn.classList.remove("is-pressed"); syncFlags(); };
    on(fireBtn, "pointerdown", (e) => { e.preventDefault(); bFire = true; inp.latchedFlags |= 1; fireBtn.classList.add("is-pressed"); syncFlags(); });
    ["pointerup", "pointercancel", "pointerleave"].forEach((ev) => on(fireBtn, ev, offFire));

    const runBtn = $("dh-btn-sprint"), snkBtn = $("dh-btn-stealth");
    on(runBtn, "pointerdown", (e) => {
      e.preventDefault();
      tSprint = !tSprint;
      if (tSprint) { tStealth = false; if (snkBtn) snkBtn.classList.remove("is-pressed"); }
      runBtn.classList.toggle("is-pressed", tSprint);
      syncFlags();
    });
    if (snkBtn) {
      on(snkBtn, "pointerdown", (e) => {
        e.preventDefault();
        tStealth = !tStealth;
        if (tStealth) { tSprint = false; runBtn.classList.remove("is-pressed"); }
        snkBtn.classList.toggle("is-pressed", tStealth);
        syncFlags();
      });
    }

    const bndBtn = $("dh-btn-bnd"), offBnd = () => bndBtn.classList.remove("is-pressed");
    on(bndBtn, "pointerdown", (e) => { e.preventDefault(); inp.quickUseSlot = 1; bndBtn.classList.add("is-pressed"); });
    on(bndBtn, "pointerup", offBnd); on(bndBtn, "pointercancel", offBnd);

    [["dh-btn-rld", 2], ["dh-btn-use", 4], ["dh-btn-respawn", 8]].forEach(([id, f]) => {
      const b = $(id), off = () => b.classList.remove("is-pressed");
      on(b, "pointerdown", (e) => { e.preventDefault(); inp.latchedFlags |= f; b.classList.add("is-pressed"); });
      on(b, "pointerup", off); on(b, "pointercancel", off);
    });

    const pills = root.querySelectorAll(".dh-wpn-pill"), respBtn = $("dh-btn-respawn");
    pills.forEach((p) => on(p, "pointerdown", (e) => { e.preventDefault(); inp.requestedWeaponSlot = +p.dataset.slot; }));
    window.__dhOnHudContextUpdate = (c) => {
      if (!c) return;
      hide(respBtn, !c.isDead);
      pills.forEach((p) => p.classList.toggle("is-active", +p.dataset.slot === c.activeWeaponSlot));
      bndBtn.classList.toggle("is-bleeding", !!c.isBleeding);
      bndBtn.textContent = c.bandageCount > 0 ? "BND " + c.bandageCount : "BND";
    };

    const rot = $("dh-rotate-banner");
    let rotOff = false;
    $("dh-rotate-dismiss").onclick = () => { rotOff = true; hide(rot, true); };
    const checkRot = () => { if (!rotOff) hide(rot, !(innerHeight > innerWidth && innerWidth < 540)); };
    on(window, "resize", checkRot); checkRot();
  }

  (() => {
    const bar = $("dh-install-bar"), msg = $("dh-install-msg"), btn = $("dh-install-btn");
    if (matchMedia("(display-mode:standalone),(display-mode:fullscreen)").matches || navigator.standalone) return;
    try { if (localStorage.getItem("dh_install_dismissed") === "1") return; } catch {}
    let deferred = null;
    $("dh-install-close").onclick = () => { hide(bar, true); try { localStorage.setItem("dh_install_dismissed", "1"); } catch {} };
    on(window, "beforeinstallprompt", (e) => { e.preventDefault(); deferred = e; hide(btn, false); hide(bar, false); });
    btn.onclick = () => { if (deferred) { deferred.prompt(); deferred.userChoice.finally(() => { deferred = null; hide(bar, true); }); } };
    const ua = navigator.userAgent;
    if (/iPhone|iPad|iPod/i.test(ua) && /Safari/i.test(ua) && !/CriOS|FxiOS/i.test(ua)) {
      msg.textContent = "iOS: Share -> Add to Home Screen"; hide(btn, true); hide(bar, false);
    }
  })();

  if (navigator.serviceWorker) {
    const sw = navigator.serviceWorker, toast = $("dh-update-toast"), rBtn = $("dh-update-reload");
    let reloaded = false;
    on(sw, "controllerchange", () => { if (!reloaded) { reloaded = true; location.reload(); } });
    on(window, "load", () => {
      sw.register("./sw.js", { scope: "./" }).then((reg) => {
        const ask = (w) => { if (w) { hide(toast, false); rBtn.onclick = () => w.postMessage({ type: "SKIP_WAITING" }); } };
        if (reg.waiting && sw.controller) ask(reg.waiting);
        on(reg, "updatefound", () => {
          const n = reg.installing;
          if (n) on(n, "statechange", () => { if (n.state === "installed" && sw.controller) ask(n); });
        });
      }).catch(() => {});
    });
  }

  const m = window.DH_UNITY_CONFIG || {}, t0 = performance.now();
  const hasSw = !!(navigator.serviceWorker && navigator.serviceWorker.controller);
  const setProg = (p, txt) => {
    const v = Math.max(0, Math.min(100, Math.round(p)));
    fill.style.width = v + "%"; pctEl.textContent = v + "%";
    if (txt) statusEl.textContent = txt;
  };
  setProg(5, hasSw ? "Loading cached build..." : "Downloading engine...");
  const s = document.createElement("script");
  s.src = m.loaderUrl; s.async = true;
  s.onload = () => {
    if (typeof createUnityInstance !== "function") { setProg(0, "Loader unavailable"); hide(retryBtn, false); return; }
    createUnityInstance(canvas, {
      dataUrl: m.dataUrl, frameworkUrl: m.frameworkUrl, codeUrl: m.codeUrl,
      streamingAssetsUrl: m.streamingAssetsUrl || "StreamingAssets",
      companyName: m.companyName || "DyingHorizon", productName: m.productName || "Dying Horizon",
      productVersion: m.productVersion || "1.0", matchWebGLToCanvasSize: true, autoSyncPersistentDataPath: true,
      devicePixelRatio: Math.min(devicePixelRatio || 1, isMobile ? 1.5 : 2)
    }, (p) => {
      const cached = hasSw && performance.now() - t0 < 650 && p > 0.7;
      setProg(10 + p * 90, p >= 0.9 ? "Starting..." : cached ? "Cached load..." : "Loading...");
    }).then((inst) => {
      window.unityInstance = inst; setProg(100, "Ready!");
      loader.classList.add("is-done"); setTimeout(() => hide(loader, true), 280);
    }).catch((err) => { statusEl.textContent = "Error: " + (err?.message || err); hide(retryBtn, false); });
  };
  s.onerror = () => { statusEl.textContent = "Bundle load failed."; hide(retryBtn, false); };
  retryBtn.onclick = () => location.reload();
  document.body.appendChild(s);
})();
