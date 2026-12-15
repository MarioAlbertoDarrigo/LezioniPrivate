import { $, LOCALE, cfg, h, haptic, ringSvg, safeFetch, sizeCanvas, store, t, tp } from '../main.js';

// ---------------------------------------------------------------- more widgets: helpers
export const inflight = {};
// The old copies cached() handed back because the refresh failed. A widget that shows one returns fresh(d) from its
// every() load, so a panel that started before its network was up retries within a minute instead of showing stale
// prices or rates for the whole interval.
const staleAnswers = new WeakSet();
export const fresh = (data) => !staleAnswers.has(data);
const staleDaily = new Set();
export const dailyFresh = (key) => !staleDaily.has(key);
/** fetch() + JSON with a localStorage cache; returns stale data when offline (fresh() tells it apart). */
export function cached(key, url, maxAgeMs) {
  const c = store.get('nc:' + key, null);
  if (c && Date.now() - c.at < maxAgeMs) return Promise.resolve(c.data);
  if (inflight[key]) return inflight[key];
  const ctl = new AbortController();
  let timer;
  const deadline = new Promise((_, reject) => {
    timer = setTimeout(() => { ctl.abort(); reject(new Error('timeout')); }, 10_000);
  });
  const request = safeFetch(url, { signal: ctl.signal })
    .then((r) => { if (!r.ok) throw new Error('HTTP ' + r.status); return r.json(); });
  inflight[key] = Promise.race([request, deadline])
    .then((data) => { store.set('nc:' + key, { at: Date.now(), data }); return data; })
    .catch((e) => {
      if (!c) throw e;
      if (c.data && typeof c.data === 'object') staleAnswers.add(c.data);
      return c.data;
    })
    .finally(() => { clearTimeout(timer); delete inflight[key]; });
  return inflight[key];
}


// The agent's feed proxy gives the central banks 18 s; the panel waits a little longer, never more than 20 s.
const PROVIDER_WAIT_MS = 20_000;

/** Fetches and caches validated text responses for a bounded interval; stale data is marked for retry. */
export function cachedText(key, url, maxAgeMs, validate = null) {
  const cacheKey = 'nc:' + key;
  const c = store.get(cacheKey, null);
  const cachedData = typeof c?.data?.text === 'string' ? c.data : null;
  if (cachedData && c.url === url && Date.now() - c.at < maxAgeMs) return Promise.resolve(cachedData);
  if (inflight[key]) return inflight[key];
  const ctl = new AbortController();
  let timer;
  const deadline = new Promise((_, reject) => {
    timer = setTimeout(() => { ctl.abort(); reject(new Error('timeout')); }, PROVIDER_WAIT_MS);
  });
  const request = safeFetch(url, { signal: ctl.signal })
    .then((r) => { if (!r.ok) throw new Error('HTTP ' + r.status); return r.text(); })
    .then((text) => {
      if (validate) validate(text);
      return { text };
    });
  inflight[key] = Promise.race([request, deadline])
    .then((data) => { store.set(cacheKey, { at: Date.now(), url, data }); return data; })
    .catch((e) => {
      if (cachedData) { staleAnswers.add(cachedData); return cachedData; }
      throw e;
    })
    .finally(() => { clearTimeout(timer); delete inflight[key]; });
  return inflight[key];
}

/** Fetches a provider history at most once per local calendar day after a successful response. */
export function cachedDaily(key, url, responseType = 'json', validate = null) {
  const now = new Date();
  const day = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
  const cacheKey = 'nc:' + key;
  const c = store.get(cacheKey, null);
  if (c?.day === day && c.data) { staleDaily.delete(key); return Promise.resolve(c.data); }
  if (inflight[key]) return inflight[key];
  // Do not cache an attempt before it succeeds: transient network/provider failures must be retryable.
  const ctl = new AbortController();
  let timer;
  const deadline = new Promise((_, reject) => {
    timer = setTimeout(() => { ctl.abort(); reject(new Error('timeout')); }, PROVIDER_WAIT_MS);
  });
  const request = safeFetch(url, { signal: ctl.signal })
    .then((r) => { if (!r.ok) throw new Error('HTTP ' + r.status); return responseType === 'text' ? r.text() : r.json(); });
  inflight[key] = Promise.race([request, deadline])
    .then((data) => {
      if (validate) validate(data);
      store.set(cacheKey, { day, data });
      staleDaily.delete(key);
      return data;
    })
    .catch((e) => {
      // Keep any older successful cache untouched, but expose its stale status so the widget retries soon.
      if (c?.data) { staleDaily.add(key); return c.data; }
      staleDaily.delete(key);
      throw e;
    })
    .finally(() => { clearTimeout(timer); delete inflight[key]; });
  return inflight[key];
}

/** Calls load() now and then every intervalMs while the widget is on a visible page. */
export function every(intervalMs, load, retryMs = 60_000) {
  let next = 0;
  return () => {
    if (Date.now() < next) return;
    next = Date.now() + intervalMs;
    // a load that returns false failed (offline, service down): try again soon, not after the whole interval
    Promise.resolve(load()).then((ok) => { if (ok === false) next = Math.min(next, Date.now() + retryMs); }, () => {});
  };
}

export function sparkLine(canvas, data, col) {
  if (!canvas.clientWidth || !data || data.length < 2) return;
  const [g, w, hh, dpr] = sizeCanvas(canvas);
  g.clearRect(0, 0, w, hh);
  const min = Math.min(...data), max = Math.max(...data), span = max - min || 1;
  g.beginPath();
  data.forEach((v, i) => { const x = (i / (data.length - 1)) * w, y = hh - 2 * dpr - ((v - min) / span) * (hh - 4 * dpr); i ? g.lineTo(x, y) : g.moveTo(x, y); });
  g.strokeStyle = col; g.lineWidth = 1.5 * dpr; g.lineJoin = 'round'; g.stroke();
}

export const fmtNum = (v) => (v == null ? '—' : v >= 1000 ? v.toLocaleString(LOCALE, { maximumFractionDigits: 0 }) : v >= 10 ? v.toFixed(2) : v.toPrecision(4));
export const pctSpan = (p) => { const e = h('span', 'chg ' + (p >= 0 ? 'up' : 'down'), `${p >= 0 ? '▲' : '▼'} ${Math.abs(p).toFixed(2)}%`); return e; };
export const lines = (v, d) => (Array.isArray(v) ? v : typeof v === 'string' ? v.split('\n') : d).map((x) => String(x).trim()).filter(Boolean);

/** Gauge-style dial used by several widgets. */
export function dialEl() {
  const dial = h('div', 'g-dial'), val = h('div', 'g-val');
  dial.append(val);
  let svg = null;
  dial.set = (pct, text, unit, elapsed) => {
    if (svg) svg.remove();
    dial.insertAdjacentHTML('afterbegin', ringSvg(pct, elapsed)); // numbers only
    svg = dial.firstElementChild;
    val.replaceChildren(String(text), unit ? h('small', null, unit) : '');
  };
  return dial;
}

export function canKillAnywhere() {
  return (cfg.pages || []).some((p) => p.enabled !== false && (p.widgets || []).some((w) => w.type === 'processes' && w.options?.allowKill !== false));
}

/**
 * Cleanly extracts the localized widget title for the action menu and focusable value without concatenating
 * child buttons (such as 'Reset' in Counter or 'Today' in Computer Time).
 */
function getWidgetMenuTitle(box, includeRunningStopwatchValue = false) {
  let baseTitle = '';
  const titleEl = box.querySelector('.w-title-text') || box.querySelector('.w-title');
  if (titleEl) {
    const clone = titleEl.cloneNode(true);
    clone.querySelectorAll('button, .mini-btn, .cpt-period').forEach((b) => b.remove());
    const txt = clone.textContent.trim();
    if (txt) baseTitle = txt;
  }
  if (!baseTitle) {
    const I = window.PhoneBoxI18n;
    const pick = (key, catName, panName) => {
      const fromT = t(key);
      if (fromT && fromT !== key) return fromT;
      if (catName && I?.tc) {
        const fromCat = I.tc(catName);
        if (fromCat && fromCat !== catName) return fromCat;
      }
      return tp(panName || catName);
    };
    if (box.classList.contains('w-pomodoro')) baseTitle = pick('w.pomodoro', 'Pomodoro', 'Pomodoro');
    else if (box.classList.contains('w-counter')) baseTitle = pick('w.counter', 'Counter', 'Counter');
    else if (box.classList.contains('w-stopwatch')) baseTitle = pick('w.stopwatch', 'Stopwatch', 'Stopwatch');
    else if (box.classList.contains('w-volume')) baseTitle = pick('w.volume', 'Volume', 'Volume');
    else baseTitle = pick('w.timer', 'Quick timer', 'Timer');
  }
  if (includeRunningStopwatchValue && box.classList.contains('w-stopwatch')) {
    const swVal = (box.querySelector('.sw-t')?.textContent || '').trim();
    if (swVal) return `${baseTitle}, ${swVal}`;
  }
  return baseTitle;
}

function getWidgetValueButtonLabel(box, focusEl, includeLiveStopwatchValue = false) {
  const title = getWidgetMenuTitle(box);
  if (!focusEl) return title;
  const valTxt = (focusEl.textContent || '').trim();
  if (box.classList.contains('w-pomodoro')) {
    const phaseTxt = (box.querySelector('.g-label')?.textContent || '').trim();
    const combined = [phaseTxt, valTxt].filter(Boolean).join(' ');
    return combined ? `${title}, ${combined}` : title;
  }
  if (box.classList.contains('w-stopwatch') && box.classList.contains('run') && !includeLiveStopwatchValue) {
    const runningTxt = t('w.a.running');
    const stateLabel = runningTxt && runningTxt !== 'w.a.running' ? runningTxt : 'running';
    return `${title}, ${stateLabel}`;
  }
  return valTxt ? `${title}, ${valTxt}` : title;
}

/**
 * Attaches a long-press (~500ms) / contextmenu / keyboard action menu to a widget when one or more of its secondary
 * controls are hidden by CSS in a compact card size. Long press only opens the menu (never executes an action directly).
 */
export function bindHiddenActionsMenu(box, focusEl, getActions) {
  const visibleActions = () => {
    const list = (typeof getActions === 'function' ? getActions() : getActions) || [];
    return list.filter((a) => {
      if (!a) return false;
      if (typeof a.whenHidden === 'function') return a.whenHidden();
      if (a.control) {
        const cs = getComputedStyle(a.control);
        return cs.display === 'none' || cs.visibility === 'hidden' || a.control.closest('[hidden]');
      }
      return false;
    });
  };

  let activeOverlay = null;
  let openedStopwatchSnapshot = '';
  let releaseArmed = true;
  let holdPointerId = null;
  let lastHoldReleaseAt = 0;
  let lastTouchEventAt = 0;
  let syncingAria = false;

  const syncAria = () => {
    if (!focusEl || syncingAria) return;
    syncingAria = true;
    try {
      if (visibleActions().length > 0) {
        let nextLabel;
        if (activeOverlay && box.classList.contains('w-stopwatch') && openedStopwatchSnapshot) {
          nextLabel = `${getWidgetMenuTitle(box)}, ${openedStopwatchSnapshot}`;
        } else {
          nextLabel = getWidgetValueButtonLabel(box, focusEl, false);
        }
        if (focusEl.getAttribute('role') !== 'button') focusEl.setAttribute('role', 'button');
        if (focusEl.getAttribute('tabindex') !== '0') focusEl.setAttribute('tabindex', '0');
        if (focusEl.getAttribute('aria-haspopup') !== 'menu') focusEl.setAttribute('aria-haspopup', 'menu');
        const exp = activeOverlay ? 'true' : 'false';
        if (focusEl.getAttribute('aria-expanded') !== exp) focusEl.setAttribute('aria-expanded', exp);
        if (focusEl.getAttribute('aria-label') !== nextLabel) focusEl.setAttribute('aria-label', nextLabel);
      } else {
        focusEl.removeAttribute('role');
        focusEl.removeAttribute('tabindex');
        focusEl.removeAttribute('aria-haspopup');
        focusEl.removeAttribute('aria-expanded');
        focusEl.removeAttribute('aria-label');
      }
    } finally {
      syncingAria = false;
    }
  };

  if (focusEl && typeof ResizeObserver !== 'undefined') {
    const ro = new ResizeObserver(() => syncAria());
    ro.observe(box);
  }
  if (focusEl && typeof MutationObserver !== 'undefined') {
    const mo = new MutationObserver(() => syncAria());
    mo.observe(focusEl, { childList: true, characterData: true, subtree: true });
    mo.observe(box, { attributes: true, attributeFilter: ['class'] });
    const phaseEl = box.querySelector('.g-label');
    if (phaseEl) mo.observe(phaseEl, { childList: true, characterData: true, subtree: true });
  }
  setTimeout(syncAria, 0);

  const closeMenu = () => {
    if (!activeOverlay) return;
    const ov = activeOverlay;
    activeOverlay = null;
    openedStopwatchSnapshot = '';
    syncAria();
    ov.cleanup?.();
    ov.remove();
  };

  const openMenu = (fromKeyboard = false, openedFromHold = false) => {
    const actions = visibleActions();
    if (!actions.length) {
      syncAria();
      return false;
    }
    document.querySelectorAll('.w-action-overlay').forEach((el) => (el.close || el.remove).call(el));
    haptic();

    releaseArmed = !openedFromHold;
    openedStopwatchSnapshot = box.classList.contains('w-stopwatch') ? (focusEl?.textContent || '').trim() : '';
    const menuLabel = getWidgetMenuTitle(box, true);
    const overlay = h('div', 'note-edit w-action-overlay');
    const menu = h('div', 'w-action-menu');
    menu.setAttribute('role', 'menu');
    menu.setAttribute('aria-label', menuLabel);

    const items = actions.map((act) => {
      const label = typeof act.label === 'function' ? act.label() : act.label;
      const isDisabled = typeof act.disabled === 'function' ? !!act.disabled() : !!act.disabled;
      const btn = h('button', 'w-action-item', act.iconEl ? act.iconEl() : null, h('span', 'w-action-label', label));
      btn.type = 'button';
      btn.setAttribute('role', 'menuitem');
      btn.setAttribute('aria-label', label);
      if (isDisabled) {
        btn.disabled = true;
        btn.setAttribute('aria-disabled', 'true');
      }
      let itemPressedAfterRelease = false;
      // Arm item ONLY on a genuine pointerdown after the opening hold has been released (never on compatibility mousedown!)
      btn.addEventListener('pointerdown', (ev) => {
        if (!releaseArmed) return;
        if (openedFromHold && holdPointerId !== null && ev.pointerId === holdPointerId) return;
        if (ev.pointerType === 'mouse' && (ev.sourceCapabilities?.firesTouchEvents || Date.now() - lastTouchEventAt < 800)) return;
        itemPressedAfterRelease = true;
      });
      btn.addEventListener('keydown', (ev) => {
        if ((ev.key === 'Enter' || ev.key === ' ') && !isDisabled) {
          ev.preventDefault();
          ev.stopPropagation();
          closeMenu();
          act.run();
        }
      });
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        if (isDisabled) {
          e.preventDefault();
          return;
        }
        // Discard any click from the release of the long-press touch/pointer or synthetic compatibility mouse events!
        if (!releaseArmed || (openedFromHold && !itemPressedAfterRelease)) {
          e.preventDefault();
          return;
        }
        closeMenu();
        act.run();
      });
      return btn;
    });

    menu.append(...items);
    overlay.append(menu);
    activeOverlay = overlay;
    syncAria();
    document.body.append(overlay);

    // Position centered over card, then strictly clamp inside card and viewport so it never overflows by even 1px!
    const r = box.getBoundingClientRect();
    const mRect = menu.getBoundingClientRect();
    const mw = mRect.width || 130;
    const mh = mRect.height || 60;
    const targetLeft = r.left + (r.width - mw) / 2;
    const targetTop = r.top + (r.height - mh) / 2;
    const minLeft = Math.max(2, r.left + 1);
    const maxLeft = Math.max(minLeft, Math.min(window.innerWidth - mw - 2, r.right - mw - 1));
    const minTop = Math.max(2, r.top + 1);
    const maxTop = Math.max(minTop, Math.min(window.innerHeight - mh - 2, r.bottom - mh - 1));
    menu.style.left = `${Math.min(maxLeft, Math.max(minLeft, targetLeft))}px`;
    menu.style.top = `${Math.min(maxTop, Math.max(minTop, targetTop))}px`;
    menu.style.transform = 'none';

    const onReleaseInitialHold = (ev) => {
      if (ev.type.startsWith('touch')) {
        lastTouchEventAt = Date.now();
        // Suppress Chromium's synthetic compatibility mousedown/mouseup/click after touchend of the opening long-press!
        if (!releaseArmed && ev.cancelable) ev.preventDefault();
      }
      if (!releaseArmed) {
        lastHoldReleaseAt = Date.now();
        setTimeout(() => {
          releaseArmed = true;
          holdPointerId = null;
        }, 0);
      }
    };
    const onDownAway = (ev) => {
      if (ev.type.startsWith('touch')) lastTouchEventAt = Date.now();
      if (!releaseArmed) return;
      if (Date.now() - lastHoldReleaseAt < 40) return;
      if (!menu.contains(ev.target)) {
        ev.stopPropagation();
        closeMenu();
      }
    };
    const onKey = (ev) => {
      if (ev.key === 'Escape') {
        ev.preventDefault();
        ev.stopPropagation();
        closeMenu();
        focusEl?.focus?.();
        return;
      }
      const enabledItems = items.filter((it) => !it.disabled);
      if (!enabledItems.length) return;
      if (ev.key === 'ArrowDown' || ev.key === 'ArrowRight') {
        ev.preventDefault();
        const idx = enabledItems.indexOf(document.activeElement);
        enabledItems[(idx + 1) % enabledItems.length]?.focus();
      } else if (ev.key === 'ArrowUp' || ev.key === 'ArrowLeft') {
        ev.preventDefault();
        const idx = enabledItems.indexOf(document.activeElement);
        enabledItems[(idx - 1 + enabledItems.length) % enabledItems.length]?.focus();
      }
    };

    document.addEventListener('pointerup', onReleaseInitialHold, true);
    document.addEventListener('pointercancel', onReleaseInitialHold, true);
    document.addEventListener('touchend', onReleaseInitialHold, { capture: true, passive: false });
    document.addEventListener('touchcancel', onReleaseInitialHold, { capture: true, passive: false });
    document.addEventListener('mouseup', onReleaseInitialHold, true);

    overlay.cleanup = () => {
      document.removeEventListener('pointerup', onReleaseInitialHold, true);
      document.removeEventListener('pointercancel', onReleaseInitialHold, true);
      document.removeEventListener('touchend', onReleaseInitialHold, true);
      document.removeEventListener('touchcancel', onReleaseInitialHold, true);
      document.removeEventListener('mouseup', onReleaseInitialHold, true);
      document.removeEventListener('pointerdown', onDownAway, true);
      document.removeEventListener('touchstart', onDownAway, true);
      document.removeEventListener('keydown', onKey, true);
    };
    overlay.close = closeMenu;
    setTimeout(() => {
      if (activeOverlay !== overlay) return;
      document.addEventListener('pointerdown', onDownAway, true);
      document.addEventListener('touchstart', onDownAway, true);
      document.addEventListener('keydown', onKey, true);
      if (fromKeyboard) {
        const firstEnabled = items.find((it) => !it.disabled) || items[0];
        firstEnabled?.focus();
      }
    }, 0);
    return true;
  };

  let lpTimer = 0;
  let lpStart = null;
  const clearLp = () => {
    if (lpTimer) { clearTimeout(lpTimer); lpTimer = 0; }
    lpStart = null;
  };

  const isMenuExcludedTarget = (target) => {
    const hit = target?.closest?.('button, [role="button"], .vb, input, select, textarea, a[href]');
    if (!hit) return false;
    if (hit === focusEl || (focusEl && focusEl.contains(hit)) || hit.getAttribute('aria-haspopup') === 'menu') return false;
    return true;
  };

  const startHold = (x, y, target, pId = null) => {
    if (isMenuExcludedTarget(target)) return;
    syncAria();
    if (!visibleActions().length) return;
    clearLp();
    if (pId !== null) holdPointerId = pId;
    lpStart = [x, y];
    lpTimer = setTimeout(() => {
      lpTimer = 0;
      lpStart = null;
      openMenu(false, true);
    }, 500);
  };

  box.addEventListener('pointerdown', (e) => {
    if (e.button && e.button !== 0) return;
    if (e.pointerType === 'touch') lastTouchEventAt = Date.now();
    startHold(e.clientX, e.clientY, e.target, e.pointerId);
  });
  box.addEventListener('touchstart', (e) => {
    lastTouchEventAt = Date.now();
    const t0 = e.touches?.[0];
    if (!t0) return;
    startHold(t0.clientX, t0.clientY, e.target, null);
  }, { passive: true });
  box.addEventListener('pointermove', (e) => {
    if (lpStart && Math.hypot(e.clientX - lpStart[0], e.clientY - lpStart[1]) > 10) clearLp();
  });
  box.addEventListener('touchmove', (e) => {
    const t0 = e.touches?.[0];
    if (lpStart && t0 && Math.hypot(t0.clientX - lpStart[0], t0.clientY - lpStart[1]) > 10) clearLp();
  }, { passive: true });
  ['pointerup', 'pointercancel', 'pointerleave', 'touchend', 'touchcancel'].forEach((ev) => box.addEventListener(ev, clearLp));

  box.addEventListener('contextmenu', (e) => {
    if (isMenuExcludedTarget(e.target)) return;
    if (activeOverlay) {
      e.preventDefault();
      e.stopPropagation();
      return;
    }
    if (openMenu(false, false)) {
      e.preventDefault();
      e.stopPropagation();
    }
  });

  if (focusEl) {
    focusEl.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' || e.key === ' ' || e.key === 'ContextMenu' || (e.shiftKey && e.key === 'F10')) {
        if (openMenu(true, false)) {
          e.preventDefault();
          e.stopPropagation();
        }
      }
    });
  }

  return { openMenu, closeMenu, syncAria };
}
