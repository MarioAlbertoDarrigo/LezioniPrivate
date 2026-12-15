import { $, API, D, LEVEL_COLOR, alarmWake, approvals, askActionConfirmation, lightOf, phoneMediaArt, phoneMediaControl, phoneAudio, phoneMute, phoneVolume, resolveMedia, setMediaChoice, LOCALE, mediaHtml, METRICS, PANEL_HEADERS, PREVIEW, Q_STYLE, S_ORDER, agentClock, ago, api, bridge, averageColor, buildLayout, buzz, cfg, chime, cfgVersion, chart, whiteChartDash, color, cssVar, currentProcessesSort, emit, fillIcon, fmtClock, clockPeriod, fmtDur, fmtHM, fmtMem, fmtReset, fmtTime, fmtValue, gotoProcesses, gpuMem, gpusOf, h, en, haptic, hasProcessesPage, hist, hour12, icon, keyButton, setKeyFace, labelled, levelOf, mediaPosMs, metricText, online, openSheet, paceInfo, pad, prRow, pushView, quotaProviders, quotaWanted, r1, swapGb, registerProcessesSorter, renderStatus, ringSvg, setArtColor, configMark, configReadSince, localWriteStored, setMediaState, setVolDragging, shortDur, shortGpu, store, t, tick, toast, volDragging, wxBlock, wxDeg, wxIcon, emo, rich, tp, tpv, quotaText, providersFor, pages, curPage, gotoPageRef, tapPlayPause, endPlayHold, seekMedia } from '../main.js';
import { W } from '../registry.js';
import { weekStartDay } from './time.js';
import { invalidateDeckState, deckState, listenToggleButton } from './controls.js';
import { parseWidgets } from './stack.js';
import { bindHiddenActionsMenu, every } from './helpers.js';

function bindProcessLink(box, sortTarget) {
  if (!hasProcessesPage()) return;
  box.style.cursor = 'pointer';
  box.addEventListener('click', () => {
    if (!hasProcessesPage()) return;
    haptic();
    gotoProcesses(sortTarget);
  });
}

function bindCpuDetails(box) {
  box.style.cursor = 'zoom-in';
  box.title = tp('Double-click for CPU hardware details');
  box.addEventListener('dblclick', (event) => {
    event.preventDefault();
    event.stopPropagation();
    const pc = D.state?.pc;
    if (!pc) return;
    haptic();
    const backdrop = h('div', 'session-backdrop');
    const panel = h('div', 'session-panel');
    panel.setAttribute('role', 'dialog');
    panel.setAttribute('aria-modal', 'true');
    const close = h('button', 'session-close', icon('x'));
    close.setAttribute('aria-label', tp('Close CPU details'));
    const dismiss = () => {
      backdrop.remove();
      document.removeEventListener('keydown', onKey);
      window.removeEventListener('phonebox-state', onState);
    };
    const onKey = (e) => { if (e.key === 'Escape') dismiss(); };
    close.addEventListener('click', dismiss);
    backdrop.addEventListener('click', (e) => { if (e.target === backdrop) dismiss(); });
    const heading = h('h2', null);
    const readings = h('div', 'cpu-detail-content');
    const render = (current) => {
      if (!current) return;
      heading.textContent = current.cpuName || tp('CPU');
      const rows = [
        [tp('CPU load'), current.cpu != null ? `${Math.round(current.cpu)}%` : tp('Not reported')],
        [tp('CPU temperature'), current.cpuTemp != null ? `${Math.round(current.cpuTemp)}°C` : tp('Unavailable')],
        [tp('CPU package power'), current.cpuPower != null ? `${Math.round(current.cpuPower)} W` : tp('Unavailable')],
        [tp('CPU cores power'), current.cpuCoresPower != null ? `${current.cpuCoresPower.toFixed(1)} W` : tp('Unavailable')],
        [tp('CPU core voltage'), current.cpuCoreVoltage != null ? `${current.cpuCoreVoltage.toFixed(3)} V` : tp('Unavailable')],
        [tp('Highest core load'), current.cpuCoreMaxLoad != null ? `${Math.round(current.cpuCoreMaxLoad)}%` : tp('Unavailable')],
      ];
      const content = [h('div', 'session-grid cpu-detail-grid', ...rows.map(([label, value]) => h('div', 'session-cell', h('span', null, label), h('strong', null, value))))];
      if (Array.isArray(current.cpuCores) && current.cpuCores.length) {
        content.push(h('h3', 'cpu-cores-title', tp('Per-core readings')));
        const header = h('div', 'cpu-core-row cpu-core-header', h('span', null, tp('Core')), h('span', null, tp('Temperature')), h('span', null, tp('Clock')), h('span', null, tp('Load')));
        const cores = current.cpuCores.map((core) => h('div', 'cpu-core-row',
          h('span', null, `#${core.number}`),
          h('span', null, core.temperature != null ? `${Math.round(core.temperature)}°C` : '—'),
          h('span', null, core.clockMhz != null ? `${(core.clockMhz / 1000).toFixed(2)} GHz` : '—'),
          h('span', null, core.load != null ? `${Math.round(core.load)}%` : '—')));
        content.push(h('div', 'cpu-core-list', header, ...cores));
      }
      readings.replaceChildren(...content);
    };
    const onState = (e) => render(e.detail?.pc);
    panel.append(h('div', 'session-panel-head', h('span', null, tp('CPU hardware')), close), heading, readings);
    render(pc);
    window.addEventListener('phonebox-state', onState);
    backdrop.append(panel);
    document.body.append(backdrop);
    close.focus();
    document.addEventListener('keydown', onKey);
  });
}

// ================================================================= widgets
// Each widget: { needs: [data kinds], bare?: no card background, create(box, ctx) -> { update(kind) } }
// Data kinds: tick (every second), fast (4×/s), state, weather, quotas, work, procs, push, notes.

W.clock = {
  bare: true, needs: ['tick', 'state', 'weather'],
  create(box, { o }) {
    const status = o.status !== false ? h('div', 'status') : null;
    const hh = h('span', 'hh', '--'), colon = h('span', 'colon', ':'), mm = h('span', 'mm', '--'), ss = h('span', 'sec'), ap = h('span', 'ap');
    const date = o.date !== false ? h('div', 'date') : null;
    const wx = o.weather !== false ? wxBlock() : null;
    box.classList.toggle('clock-centered', o.align === 'center');
    box.append(status || '', h('div', 'clock', hh, colon, mm, ss, ap), date || '', wx || '');
    box.style.setProperty('--tf', (0.84 - (status ? 0.1 : 0) - (date ? 0.11 : 0) - (wx ? 0.2 : 0)).toFixed(2));
    return {
      // without the weather line the clock must not make the panel fetch the weather
      needs: wx ? W.clock.needs : W.clock.needs.filter((k) => k !== 'weather'),
      update(kind) {
        if (kind === 'tick') {
          const now = new Date();
          const H = now.getHours(), h12 = hour12();
          hh.textContent = h12 ? String(H % 12 || 12) : pad(H);
          ap.textContent = h12 ? clockPeriod(now) : '';
          mm.textContent = pad(now.getMinutes());
          ss.textContent = cfg.display?.showSeconds === false ? '' : pad(now.getSeconds());
          // the colon blinks once a second from here, not from a CSS animation: a running animation makes the browser draw a frame
          // on every display refresh (120 a second on some phones) for something that changes once a second
          colon.classList.toggle('dim', now.getSeconds() % 2 === 1);
          if (date) date.textContent = now.toLocaleDateString(LOCALE, { weekday: 'long', day: 'numeric', month: 'long' });
          if (status && now.getSeconds() % 30 === 0) renderStatus(status, o); // battery
        } else if (kind === 'weather') wx?.update();
        else if (status) renderStatus(status, o);
      },
    };
  },
};

W.weather = {
  needs: ['weather'],
  create(box, { o }) {
    const wx = wxBlock({ humidity: o.humidity === true });
    box.append(wx);
    return { update: () => wx.update() };
  },
};

W.forecast = {
  needs: ['weather'],
  create(box, { o }) {
    const daily = o.mode === 'daily';
    const row = h('div', 'fc');
    const title = h('div', 'w-title', en(daily ? '7-day forecast' : 'Next hours'), h('span', 'w-sub', ''));
    let shownTitle = daily ? '7-day forecast' : 'Next hours';
    box.append(title, row);
    return {
      update() {
        const w = D.weather;
        if (!w?.hourly || !w?.daily) { row.replaceChildren(h('div', 'empty', D.weather === null ? t('w.loading') : t('w.weatherUnavailable'))); return; }
        box.querySelector('.w-sub').textContent = cfg.weather?.city || '';
        const vertical = box.clientHeight > box.clientWidth * 0.9;
        const room = vertical ? box.clientHeight - 30 : box.clientWidth - 16;
        const n = Math.max(3, Math.min(daily ? 7 : 12, Math.floor(room / (vertical ? 30 : 50))));
        row.classList.toggle('vert', vertical);
        const cells = [];
        if (daily) {
          const d = w.daily;
          for (let i = 0; i < Math.min(n, d.time.length); i++) {
            // some models (Météo-France, CMA) forecast fewer than 7 days and send null for the rest: stop there, not at "0°"
            if (d.temperature_2m_max?.[i] == null) break;
            const day = i === 0 ? t('time.today') : new Date(d.time[i] + 'T12:00').toLocaleDateString(LOCALE, { weekday: 'short' });
            const rain = d.precipitation_probability_max?.[i];
            cells.push(h('div', 'fc-i', h('span', 'fc-t', day), h('span', 'fc-ic', emo(wxIcon(d.weather_code[i]))),
              h('span', 'fc-v', wxDeg(d.temperature_2m_max[i]) + '°', h('small', null, ' ' + wxDeg(d.temperature_2m_min[i]) + '°')),
              h('span', 'fc-r', rain >= 20 ? rich(`💧${rain}%`) : '')));
          }
        } else {
          const hr = w.hourly;
          let start = hr.time.indexOf((w.current?.time || '').slice(0, 13) + ':00');
          if (start < 0) start = 0;
          const step = n >= 10 ? 1 : 2;
          for (let k = 0; k < n; k++) {
            const i = start + k * step;
            if (i >= hr.time.length || hr.temperature_2m?.[i] == null) break;
            const rain = hr.precipitation_probability?.[i];
            cells.push(h('div', 'fc-i', h('span', 'fc-t', k === 0 ? tp('Now') : hr.time[i].slice(11, 13)), h('span', 'fc-ic', emo(wxIcon(hr.weather_code[i], hr.is_day?.[i]))),
              h('span', 'fc-v', wxDeg(hr.temperature_2m[i]) + '°'), h('span', 'fc-r', rain >= 20 ? rich(`💧${rain}%`) : '')));
          }
        }
        row.replaceChildren(...cells);
        // a narrow widget (or a model with a shorter forecast) shows fewer than 7 days: the title must not promise 7
        const want = !daily ? 'Next hours' : cells.length >= 7 ? '7-day forecast' : 'Forecast';
        if (want !== shownTitle) { shownTitle = want; title.firstChild.replaceWith(en(want)); }
      },
    };
  },
};

// A press on a slider that becomes a drag only once it has been held still for about 300 ms (#881): a quick sideways swipe
// that starts on the slider turns the page instead of seeking or changing the volume (the element lets the browser pan,
// so the pager scrolls and the press ends in a pointercancel). A mouse drags at once. A tap that does not move counts as
// a press at that point. Once armed, the drag keeps the finger: the page does not scroll under it.
const HOLD_MS = 300, HOLD_SLOP = 8;
function holdDrag(el, { start, move, end, cancel, instant = false }) {
  let p = null; // { id, x, y, armed, timer } while pressed
  const drop = () => { if (p) clearTimeout(p.timer); p = null; };
  const arm = () => {
    if (!p || p.armed) return;
    if (!el.isConnected) { drop(); return; } // the layout was rebuilt under the finger: this slider is gone
    if (start(p.x) === false) { drop(); return; }
    p.armed = true;
    haptic();
    try { el.setPointerCapture(p.id); } catch (_) {}
  };
  el.addEventListener('pointerdown', (e) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    if (p?.armed) return; // a second finger leaves the first one's drag alone
    drop();
    p = { id: e.pointerId, x: e.clientX, y: e.clientY, armed: false, timer: 0 };
    if (instant || e.pointerType === 'mouse') arm(); else p.timer = setTimeout(arm, HOLD_MS);
  });
  el.addEventListener('pointermove', (e) => {
    if (!p || e.pointerId !== p.id) return;
    if (p.armed) { move(e.clientX); return; }
    if (Math.abs(e.clientX - p.x) > HOLD_SLOP || Math.abs(e.clientY - p.y) > HOLD_SLOP) drop(); // a swipe: the page takes it
  });
  el.addEventListener('pointerup', (e) => {
    if (!p || e.pointerId !== p.id) return;
    const { armed, x } = p;
    drop();
    if (armed) end();
    else if (start(x) !== false) end(); // a tap
  });
  el.addEventListener('pointercancel', (e) => {
    if (!p || e.pointerId !== p.id) return;
    const { armed } = p;
    drop();
    if (armed) cancel();
  });
  el.addEventListener('lostpointercapture', (e) => { if (p?.armed && e.pointerId === p.id) { drop(); cancel(); } });
  el.addEventListener('touchmove', (e) => { if (p?.armed && e.cancelable) e.preventDefault(); }, { passive: false });
  return drop; // for destroy(): a press still waiting to arm must not arm on a slider that is gone
}

W.media = {
  needs: ['state', 'fast', 'media'], // 'media': the agent reads the players every second while this is on screen
  create(box, { o, page, w }) {
    box.innerHTML = mediaHtml();
    box.classList.toggle('media-centered', o.align === 'center');
    box.classList.toggle('media-artwork-fit', o.artworkFit === 'fit');
    const q = (s) => box.querySelector(s);
    const perApp = o.volume === true; // the app's own volume only when this widget opts in (off by default: master volume)
    const source = ['auto', 'auto-phone', 'phone', 'pc'].includes(o.source) ? o.source : 'auto';
    box.classList.toggle('phone-song', source === 'phone');
    const widgetKey = page?.id && w?.id ? `${page.id}/${w.id}` : '';
    const resolved = () => resolveMedia(source, widgetKey);
    const current = () => resolved().media;
    const img = q('.art'), vol = q('.volr');
    const sourceIcon = q('.m-source-icon');
    const sourceIcons = {
      YouTube: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="1" y="4" width="22" height="16" rx="5" fill="#ff0033"/><path d="m10 8 6 4-6 4z" fill="#fff"/></svg>',
      'YouTube Music': '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="11" fill="#ff0033"/><circle cx="12" cy="12" r="6.5" fill="none" stroke="#fff" stroke-width="1.4"/><path d="m10 8.5 5.5 3.5-5.5 3.5z" fill="#fff"/></svg>',
      'Internet Radio': '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6.2 6.8 18.5 2a1 1 0 0 1 .7 1.9L10.8 7H20a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2h2.2zm1.8 5.2a3 3 0 1 0 0 6 3 3 0 0 0 0-6zm6 1.5v1.8h4v-1.8h-4zm0 3.2v1.8h4v-1.8h-4z" fill="#38bdf8"/></svg>',
    };
    let artKey = '', volTimer = 0, volumeRelease = 0, stateGen = 0;
    // a cover that finishes loading after the media went idle (empty artKey) stays hidden, under the placeholder
    img.addEventListener('load', () => { if (!artKey) return; img.classList.add('on'); setArtColor(averageColor(img)); });
    img.addEventListener('error', () => img.classList.remove('on'));
    box.querySelectorAll('[data-media]').forEach((btn) => btn.addEventListener('click', async () => {
      haptic();
      const action = btn.dataset.media;
      const m = current();
      let hold = 0;
      if (action === 'playpause' && m) {
        // optimistic update: the player can report its old state for a moment after the toggle (Windows hears from
        // Spotify or a browser a little later), and the readings until then must not switch the button back
        hold = tapPlayPause(m);
        box.classList.toggle('playing', m.playing);
      }
      if (m?.phone || source === 'phone') { if (m?.phone) phoneMediaControl(action); return; } // the phone's own song: its buttons drive the phone, and it tells the panel back
      try {
        const res = await api('/media/' + action, 'POST');
        if (res && typeof res === 'object' && 'media' in res) setMediaState(res.media);
        invalidateDeckState();
        emit('tick');
      } catch (_) {
        // the computer did not get it: show the state it last reported instead of holding the tapped one (unless a
        // newer tap holds its own state by now)
        endPlayHold(hold);
      }
    }));
    // Several players on the computer (Chrome and Spotify, ...): swipe the cover and title sideways, or tap the "1 / 2"
    // next to the app name, to show the next one. The swipe stays on the widget: it does not turn the page.
    const top = q('.m-top'), appRow = q('.m-app');
    const counter = h('button', 'm-players');
    counter.type = 'button';
    counter.setAttribute('aria-label', t('w.upNext'));
    counter.style.cssText = 'margin-left:6px;opacity:.7;font-weight:600;cursor:pointer;padding:0 4px;background:none;border:0;color:inherit;font:inherit';
    appRow.append(counter);
    // the card follows the finger, slides out on release and the next player's card slides in from the other side
    const EASE = 'cubic-bezier(.22,.8,.3,1)';
    const setTop = (x, alpha, ms) => {
      top.style.transition = ms ? `transform ${ms}ms ${EASE}, opacity ${ms}ms ${EASE}` : 'none';
      top.style.transform = x ? `translateX(${x}px)` : '';
      top.style.opacity = alpha === 1 ? '' : String(alpha);
    };
    const wait = (ms) => new Promise((r) => setTimeout(r, ms));
    let switching = false;
    const selectPlayer = async (step) => {
      const m = current();
      if (switching || !perApp || !m || m.phone || !(m.players > 1)) { setTop(0, 1, 220); return; }
      switching = true;
      haptic();
      const w = Math.max(120, top.getBoundingClientRect().width);
      setTop(-step * w, 0, 180);
      const asked = api('/media/select?step=' + step, 'POST').catch(() => null);
      await wait(180);
      const res = await asked;
      if (res && typeof res === 'object' && 'media' in res) setMediaState(res.media);
      invalidateDeckState();
      emit('tick');
      setTop(step * w * 0.6, 0, 0);
      void top.offsetWidth; // start the slide-in from the other side
      setTop(0, 1, 260);
      await wait(260);
      switching = false;
    };
    counter.addEventListener('click', (e) => { e.stopPropagation(); selectPlayer(1); });
    // optional 🎧 at the end of the controls row: the same shared Listen player as the pc-listen widget (#1661),
    // started by this widget (the agent authorizes a media widget only with its "listen" option on) and kept
    // across pages only with its own keepPlaying option. Outside .vol so a narrow card (which hides the volume
    // row) still shows it
    let listenParts = null;
    if (o.listen === true && widgetKey) {
      listenParts = listenToggleButton(widgetKey, o, box, true);
      listenParts.toggle.classList.add('m-listen');
      q('.m-controls').appendChild(listenParts.toggle);
    }
    let swipe = null;
    top.addEventListener('pointerdown', (e) => { if (!switching) swipe = { x: e.clientX, y: e.clientY, id: e.pointerId, dragging: false }; });
    top.addEventListener('pointermove', (e) => {
      const m = current();
      if (!swipe || swipe.id !== e.pointerId || !perApp || !(m?.players > 1) || m?.phone) return;
      const dx = e.clientX - swipe.x, dy = e.clientY - swipe.y;
      if (!swipe.dragging && Math.abs(dx) > 8 && Math.abs(dx) > Math.abs(dy)) swipe.dragging = true;
      if (swipe.dragging) setTop(dx, Math.max(.35, 1 - Math.abs(dx) / 300), 0);
    });
    top.addEventListener('pointerup', (e) => {
      if (!swipe || swipe.id !== e.pointerId) return;
      const dx = e.clientX - swipe.x, dy = e.clientY - swipe.y;
      swipe = null;
      if (Math.abs(dx) > 40 && Math.abs(dx) > Math.abs(dy) * 1.5) selectPlayer(dx < 0 ? 1 : -1);
      else setTop(0, 1, 220); // not far enough: spring back
    });
    top.addEventListener('pointercancel', () => { swipe = null; setTop(0, 1, 220); });
    // both the computer and the phone play: a two-sided switch shows which one the widget follows
    q('.m-swap').addEventListener('click', () => { haptic(); setMediaChoice(resolved().swapPhone ? 'mac' : 'phone', widgetKey); });
    // The position bar is a slider. Holding it (touch, mouse) or moving it with the arrow keys shows a bubble with the time
    // the song will continue from; it seeks on release, not while moving. Meanwhile the once-a-second state and the 250 ms
    // refresh leave the bar alone (see update()).
    const bar = q('.bar'), tip = q('.scrub-tip');
    let scrub = null, seekTimer = 0, ariaSec = -1; // scrub: { id, ms, key } while held
    const canScrub = (m = current()) => !!(m && m.durMs > 0 && m.canSeek);
    // which song a held bar belongs to: a different one underneath (next track) cancels the scrub instead of seeking it
    const trackKey = (m = current()) => (m ? [m.phone ? 'phone' : 'computer', m.app, m.title, m.durMs].join('\n') : ''); // the source too: a pending seek must not follow a switch to the other one
    const paintAria = (ms) => {
      bar.setAttribute('aria-valuenow', Math.round(ms / 1000));
      bar.setAttribute('aria-valuetext', fmtTime(ms));
    };
    const nowMs = (m = current()) => mediaPosMs(m);
    const msFrom = (clientX, m = current()) => {
      const r = bar.getBoundingClientRect();
      return Math.round(Math.min(1, Math.max(0, (clientX - r.left) / r.width)) * m.durMs);
    };
    const paintScrub = (ms, m = current()) => {
      const pct = (ms / m.durMs) * 100;
      q('.fill').style.width = pct + '%';
      q('.m-pos').textContent = tip.textContent = fmtTime(ms);
      bar.style.setProperty('--tip', pct + '%');
      paintAria(ms);
    };
    const endScrub = (commit) => {
      clearTimeout(seekTimer);
      if (!scrub) return;
      const { key } = scrub;
      // whole milliseconds: the agent refuses a fraction, and a time counted on from the playing song has one
      const ms = Math.round(scrub.ms);
      scrub = null;
      bar.classList.remove('scrubbing');
      const m = current();
      if (!commit || !canScrub(m) || key !== trackKey(m)) return; // checked again: the song may have changed since it was held
      haptic();
      // the bar stays where it was put until the agent has caught up: its next samples still hold the old position (and
      // a play/pause hold that is still pending ends at this position, not at the one reported before the seek)
      seekMedia(ms, m);
      if (m.phone) phoneMediaControl('seek', ms);
      else api('/media/seek?ms=' + ms, 'POST').catch(() => {});
    };
    const startScrub = (id, ms, m = current()) => { scrub = { id, ms, key: trackKey(m) }; bar.classList.add('scrubbing'); paintScrub(ms, m); };
    const dropBar = holdDrag(bar, {
      start: (x) => {
        const m = current();
        if (!canScrub(m)) return false;
        clearTimeout(seekTimer);
        startScrub(0, msFrom(x, m), m);
      },
      move: (x) => { const m = current(); if (scrub && m) { scrub.ms = msFrom(x, m); paintScrub(scrub.ms, m); } },
      end: () => endScrub(true),
      cancel: () => endScrub(false),
    });
    bar.addEventListener('keydown', (e) => {
      const step = { ArrowRight: 5000, ArrowUp: 5000, ArrowLeft: -5000, ArrowDown: -5000, PageUp: 30000, PageDown: -30000 }[e.key];
      if (step === undefined && e.key !== 'Home' && e.key !== 'End') return;
      const m = current();
      if (!canScrub(m)) return;
      e.preventDefault();
      const base = scrub ? scrub.ms : nowMs(m);
      const ms = e.key === 'Home' ? 0 : e.key === 'End' ? Math.max(0, m.durMs - 1000) : Math.min(m.durMs, Math.max(0, base + step));
      startScrub(-1, ms, m);
      clearTimeout(seekTimer);
      seekTimer = setTimeout(() => endScrub(true), 350); // a run of key presses seeks once
    });
    const paintVol = (v) => { vol.style.setProperty('--p', v + '%'); q('.vol-val').textContent = v; };
    let volSend = null, prevVolSend = null;
    const cancelVolumeDrag = () => {
      clearTimeout(volTimer);
      volSend = null;
      if (prevVolSend) { const f = prevVolSend; prevVolSend = null; f(); }
      clearTimeout(volumeRelease);
      setVolDragging(vol, false);
    };
    vol.addEventListener('input', () => {
      clearTimeout(volumeRelease);
      setVolDragging(vol, true);
      paintVol(vol.value);
      clearTimeout(volTimer);
      const m = current();
      const toPhone = !!m?.phone || source === 'phone', level = vol.value, player = m?.app ?? ''; // bound to what the slider showed when it moved
      volSend = () => {
        volSend = null;
        const cur = current();
        const curPhone = !!cur?.phone || source === 'phone';
        if (curPhone !== toPhone) return; // the source changed meanwhile: this level was not meant for the other device
        // the computer player changed meanwhile (Chrome -> Spotify): this level was meant for the one shown, not the new one
        if (perApp && !toPhone && (cur?.app ?? '') !== player) return; // only an app-volume write is tied to the player; a master write is not
        prevVolSend = null;
        if (toPhone) phoneVolume(Number(level)); else api((perApp ? '/media/volume' : '/volume') + '?level=' + level, 'POST').catch(() => {});
      };
      volTimer = setTimeout(volSend, 120);
    });
    const releaseVolumeDrag = () => {
      clearTimeout(volumeRelease);
      volumeRelease = setTimeout(() => setVolDragging(vol, false), 600);
    };
    // 'change' only comes when the drag ends on another value than it began on: a drag that ends where it began must
    // release on the lift as well, or the slider stops following the computer's volume and no swipe wraps any more
    vol.addEventListener('change', releaseVolumeDrag);
    vol.addEventListener('pointerup', releaseVolumeDrag);
    vol.addEventListener('touchend', releaseVolumeDrag);
    // a new press within the release delay keeps the drag until that press lifts
    const holdVolumeDrag = () => clearTimeout(volumeRelease);
    vol.addEventListener('pointerdown', holdVolumeDrag);
    vol.addEventListener('touchstart', holdVolumeDrag, { passive: true });
    vol.addEventListener('pointercancel', cancelVolumeDrag);
    // Touch and mouse reach the slider through a cover over it, held like the position bar (#881); the slider itself
    // keeps the keyboard. The cover sets the slider and fires its own input / change events, so the code above runs.
    const volAt = (x) => {
      const r = vol.getBoundingClientRect(), thumb = 16;
      const f = Math.min(1, Math.max(0, (x - r.left - thumb / 2) / Math.max(1, r.width - thumb)));
      vol.value = String(Math.round(f * 100));
      vol.dispatchEvent(new Event('input', { bubbles: true }));
    };
    const dropVol = holdDrag(q('.vol-guard'), {
      instant: true,
      start: (x) => { if (vol.closest('.volume-unavailable')) return false; const pending = volSend; volAt(x); prevVolSend = pending; },
      move: volAt,
      end: () => vol.dispatchEvent(new Event('change', { bubbles: true })),
      cancel: cancelVolumeDrag,
    });
    q('.mute').addEventListener('click', async () => {
      haptic();
      const m = current();
      if (m?.phone || source === 'phone') { phoneMute(); setTimeout(() => emit('state'), 150); return; } // the phone's own media volume
      const cur = D.state?.mediaAudio || D.state?.audio;
      if (!cur || cur.canControl === false) return;
      try {
        const gen = stateGen;
        const a = await api(perApp ? '/media/volume?op=mute' : '/volume?op=mute', 'POST');
        if (stateGen !== gen) return; // a newer state replaced the player this mute was for: its reply is not this widget's
        if (!perApp) D.state.audio = a; // a master mute says nothing about the app's own volume
        else if (a.perApp) D.state.mediaAudio = a;
        else { D.state.mediaAudio = null; D.state.audio = a; } // the app had no session: the endpoint used master
        emit('state');
      } catch (_) {}
    });

    return {
      update(kind) {
        const sw = resolved();
        const m = sw.media;
        if (scrub && scrub.key !== trackKey(m)) endScrub(false); // the song changed under the finger
        if (kind === 'fast') {
          if (!m || scrub) return; // while the bar is held it shows the chosen time, not the song's
          if (m.durMs > 0) {
            const pos = mediaPosMs(m);
            q('.fill').style.width = (pos / m.durMs) * 100 + '%';
            q('.m-pos').textContent = fmtTime(pos);
            if (Math.floor(pos / 1000) !== ariaSec) { ariaSec = Math.floor(pos / 1000); paintAria(pos); } // once a second, not every 250 ms
          } else if (m.app === 'Internet Radio') {
            const pos = mediaPosMs(m);
            q('.fill').style.width = m.playing ? '100%' : '0';
            q('.m-pos').textContent = fmtTime(pos);
          }
          return;
        }
        if (kind === 'state') stateGen++;
        if (listenParts) deckState().then((data) => listenParts.render(data)).catch(() => {});
        const usePhoneAudio = !!m?.phone || source === 'phone';
        const a = usePhoneAudio ? phoneAudio() : (perApp ? (D.state?.mediaAudio || D.state?.audio) : D.state?.audio); // the row follows the song shown: the app's own volume only when opted in
        vol.disabled = (!a || a.canControl === false);
        box.classList.toggle('volume-unavailable', (!a || a.canControl === false));
        q('.mute').disabled = (!a || a.canControl === false);
        box.classList.toggle('muted-on', !!a?.muted);
        if (a) {
          if (!volDragging) { vol.value = a.volume; paintVol(a.volume); }
        } else q('.vol-val').textContent = 'n/a';
        box.classList.toggle('idle', !m);
        // a player that gives no length (Firefox's own MPRIS player on Linux, #932): an empty bar and no times, not a
        // "0:00 / 0:00" that reads as the start of the video; a radio stream keeps its LIVE
        box.classList.toggle('no-length', !!m && !(m.durMs > 0) && m.app !== 'Internet Radio');
        box.classList.toggle('phone-song', !!m?.phone || source === 'phone'); // phone-only / phone tracks need no computer: the offline message stays off
        q('.m-swap').hidden = !sw.swapOn; // while the phone has a song in an Auto mode, also when the computer shows nothing
        q('.m-swap').classList.toggle('phone', sw.swapPhone);
        if (!m) {
          endScrub(false);
          box.classList.remove('playing');
          q('.m-app-name').textContent = tp('Media');
          counter.textContent = '';
          counter.hidden = true;
          top.style.touchAction = '';
          sourceIcon.replaceChildren();
          q('.m-title').textContent = t('w.nothingPlaying');
          q('.m-artist').textContent = t('w.pressToResume');
          q('.fill').style.width = '0';
          q('.m-pos').textContent = q('.m-dur').textContent = '0:00';
          ariaSec = -1; paintAria(0); bar.setAttribute('aria-disabled', 'true');
          if (artKey !== '') { artKey = ''; img.classList.remove('on'); setArtColor(null); }
          return;
        }
        box.classList.toggle('playing', m.playing);
        q('.m-app-name').textContent = m.app || tp('Media');
        const canSwitch = perApp && !m.phone && m.players > 1;
        counter.textContent = canSwitch ? `‹ ${(m.playerIndex || 0) + 1} / ${m.players} ›` : '';
        counter.hidden = !canSwitch;
        top.style.touchAction = canSwitch ? 'pan-y' : '';
        sourceIcon.innerHTML = sourceIcons[m.app] || '';
        q('.m-title').textContent = m.title || tp('Unknown track');
        q('.m-artist').textContent = [m.artist, m.album].filter(Boolean).join(' · ') || '—';
        if (m.app === 'Internet Radio' && !(m.durMs > 0)) {
          q('.fill').style.width = m.playing ? '100%' : '0';
          q('.m-pos').textContent = fmtTime(m.posMs || 0);
          q('.m-dur').textContent = m.playing ? tp('LIVE') : '0:00';
        } else {
          q('.m-dur').textContent = fmtTime(m.durMs);
          if (!(m.durMs > 0)) { q('.fill').style.width = '0'; q('.m-pos').textContent = '0:00'; } // nothing left from the song before
        }
        // the slider's range and value for assistive technology (its maximum defaults to 100 without this)
        if (m.durMs > 0) {
          bar.setAttribute('aria-valuemax', Math.max(1, Math.round(m.durMs / 1000)));
          bar.setAttribute('aria-disabled', String(!m.canSeek));
          if (!scrub) {
            const pos = nowMs(m);
            q('.fill').style.width = (pos / m.durMs) * 100 + '%';
            q('.m-pos').textContent = fmtTime(pos);
            ariaSec = Math.floor(pos / 1000);
            paintAria(pos);
          }
        } else {
          // no known length (a live stream): no range to move on, and nothing left over from the song before
          bar.setAttribute('aria-valuemax', '0');
          bar.setAttribute('aria-disabled', 'true');
          ariaSec = -1; paintAria(0);
        }
        const nextArtKey = m.artId ? `${m.phone ? 'p' : 'c'}:${m.artId}` : '';
        if (nextArtKey !== artKey) {
          artKey = nextArtKey;
          const phoneArt = m.artId && m.phone ? phoneMediaArt(m.artId) : '';
          if (phoneArt || (m.artId && !m.phone)) img.src = phoneArt || `${API}/art?id=${m.artId}`;
          else { img.classList.remove('on'); setArtColor(null); }
        }
      },
      destroy() { dropBar(); dropVol(); endScrub(false); cancelVolumeDrag(); listenParts?.destroy(); },
    };
  },
};

function networkScaleFloor(kilobytesPerSec) {
  // The setting is stored in decimal KB/s regardless of the display units. Zero leaves the scale automatic.
  const bps = Number.isFinite(kilobytesPerSec) ? kilobytesPerSec * 1000 : 0;
  return Number.isFinite(bps) && bps > 0 ? bps : 0;
}

W.stat = {
  needs: ['state'],
  create(box, { o }) {
    const m = METRICS[o.metric] || METRICS.cpu;
    const floor = m.rate ? networkScaleFloor(o.netMinKBps) : 0;
    const ram = o.metric === 'ram';
    if (ram) box.classList.add('stat-ram');
    let c = color(m.color);
    box.style.setProperty('--c', c);
    const canvas = h('canvas');
    canvas.setAttribute('role', 'img');
    canvas.setAttribute('aria-label', tp(m.label));
    const lbl = h('div', 't-label', tp(m.label));
    const val = h('b', null, '—'), unit = h('small'), sub = h('div', 't-sub', ' ');
    box.append(canvas, lbl, h('div', 't-val', val, unit), sub);
    if (o.metric === 'cpu') bindCpuDetails(box);
    else if (ram) bindProcessLink(box, 'mem');
    return {
      theme() { c = color(m.color); box.style.setProperty('--c', c); },
      update() {
        const s = D.state;
        if (!s) return;
        const load = m.pct?.(s);
        const [v, u] = ram ? [load == null ? '—' : String(Math.round(load)), tp('%')] : metricText(m, s);
        val.textContent = v;
        unit.textContent = u;
        if (o.metric === 'swap') lbl.textContent = load == null ? tp(m.label) : `${tp(m.label)} (${Math.round(load)}%)`;
        sub.replaceChildren(h('bdi', null, m.sub?.(s) || ' '));
        canvas.setAttribute('aria-label', `${lbl.textContent}: ${v}${u ? ' ' + u : ''}`);
        chart(canvas, [{ data: hist[m.hist || o.metric] || hist.cpu, color: c, max: Math.max(floor, m.max(s)) }]);
      },
    };
  },
};

W.gauge = {
  needs: ['state'],
  create(box, { o }) {
    const m = METRICS[o.metric] || METRICS.cpu;
    box.style.setProperty('--q', color(m.color));
    const dial = h('div', 'g-dial'), pct = h('div', 'g-val'), sub = h('div', 'g-sub');
    box.append(dial, h('div', 'g-label', tp(m.label)), sub);
    dial.append(pct);
    if (o.metric === 'cpu') bindCpuDetails(box);
    else if (o.metric === 'ram') bindProcessLink(box, 'mem');
    let svg = null, ring = '';
    return {
      theme() { box.style.setProperty('--q', color(m.color)); },
      update() {
        const s = D.state;
        if (!s) return;
        const raw = m.pct ? m.pct(s) : m.val(s);
        const p = raw == null ? 0 : (raw / (m.pct ? 100 : m.max(s))) * 100;
        const warn = m.hot ? (raw > m.hot[1] ? 'var(--err)' : raw > m.hot[0] ? 'var(--warn)' : '') : (p >= 95 ? 'var(--err)' : p >= 85 ? 'var(--warn)' : '');
        dial.style.setProperty('--qc', warn || 'var(--q)');
        // the ring is rebuilt only when it changes: a state frame arrives every second, and most leave it as it was
        const next = ringSvg(p);
        if (next !== ring) {
          if (svg) svg.remove();
          dial.insertAdjacentHTML('afterbegin', next);
          svg = dial.firstElementChild;
          ring = next;
        }
        const [v, u] = metricText(m, s);
        pct.replaceChildren(v, h('small', null, u));
        sub.replaceChildren(h('bdi', null, m.sub?.(s) || ''));
      },
    };
  },
};

W.chart = {
  needs: ['state'],
  create(box, { o }) {
    const requested = Array.isArray(o.metrics) && o.metrics.length ? o.metrics : ['cpu'];
    const known = k => Object.prototype.hasOwnProperty.call(METRICS, k);
    const keys = requested.filter(known);
    const missing = [...new Set(requested.filter(k => typeof k === 'string' && !known(k)))].join(', ');
    if (!keys.length) keys.push('cpu');
    const single = keys.length === 1 ? METRICS[keys[0]] : null;
    const isNet = keys.every((k) => k === 'down' || k === 'up');
    const floor = networkScaleFloor(o.netMinKBps);
    const label = single ? tp(single.name) : isNet ? tp('Network') : keys.map((k) => tp(METRICS[k].name)).join(' · ');
    box.style.setProperty('--c', color((single || METRICS[keys[0]]).color));
    const head = h('div', 's-head', h('span', 's-label', label), h('span', 's-name', ''));
    const main = h('div', 's-main');
    const canvas = h('canvas');
    canvas.setAttribute('role', 'img');
    canvas.setAttribute('aria-label', label);
    box.append(head, main, canvas);
    if (missing) {
      const message = t('w.chartUnknownMetrics', { metrics: missing });
      const note = h('div', 'chart-missing', message);
      note.title = message;
      box.append(note);
    }
    if (keys.includes('cpu')) bindCpuDetails(box);
    else if (keys.includes('ram')) bindProcessLink(box, 'mem');
    return {
      theme() { box.style.setProperty('--c', color((single || METRICS[keys[0]]).color)); },
      update() {
        const s = D.state;
        if (!s) return;
        if (single) {
          const [v, u] = metricText(single, s);
          main.replaceChildren(h('b', null, v), h('small', null, u), h('span', 'chips', single.sub?.(s) ? h('span', 'chip', h('bdi', null, single.sub(s))) : ''));
          head.lastChild.textContent = single.title?.(s) || '';
          canvas.setAttribute('aria-label', `${label}: ${v}${u ? ' ' + u : ''}`);
        } else {
          const white = document.body.dataset.theme === 'white';
          const summaryParts = [];
          main.replaceChildren(...keys.map((k, i) => {
            const mm = METRICS[k];
            const [v, u] = metricText(mm, s);
            summaryParts.push(`${tp(mm.label)} ${v}${u ? ' ' + u : ''}`);
            const e = h('span', 'multi', (k === 'down' ? '↓ ' : k === 'up' ? '↑ ' : tp(mm.label) + ' '), h('b', null, v + ' ' + u));
            if (white) {
              const dash = whiteChartDash(i);
              const ns = 'http://www.w3.org/2000/svg';
              const swatch = document.createElementNS(ns, 'svg');
              swatch.setAttribute('class', 'chart-swatch');
              swatch.setAttribute('aria-hidden', 'true');
              swatch.setAttribute('viewBox', '0 0 28 8');
              const line = document.createElementNS(ns, 'path');
              line.setAttribute('d', 'M0 4H28');
              line.setAttribute('stroke', color(mm.color));
              line.setAttribute('stroke-width', '2');
              if (dash.length) line.setAttribute('stroke-dasharray', dash.join(' '));
              swatch.append(line);
              e.prepend(swatch);
            } else {
              e.style.color = color(mm.color);
            }
            return e;
          }));
          head.lastChild.textContent = isNet && s.ping ? tpv('Ping {ms} · loss {loss}%', { ms: s.ping.ms != null ? Math.round(s.ping.ms) + ' ' + tp('ms') : '—', loss: s.ping.lossPct }) : '';
          canvas.setAttribute('aria-label', `${label}: ${summaryParts.join(', ')}`);
        }
        chart(canvas, keys.map((k) => {
          const m = METRICS[k];
          return { data: hist[m.hist || k], color: color(m.color), max: Math.max(m.rate ? floor : 0, m.max(s)) };
        }), { grid: true });
      },
    };
  },
};

W.meters = {
  needs: ['state'],
  create(box) {
    box.style.setProperty('--c', cssVar('--ram'));
    const up = h('span', 's-name');
    const gpuPicker = h('select', 'meters-gpu-picker');
    let gpuPickerOptionsKey = null;
    gpuPicker.setAttribute('aria-label', tp('GPU memory card'));
    gpuPicker.addEventListener('click', (event) => event.stopPropagation());
    gpuPicker.addEventListener('change', (event) => {
      event.stopPropagation();
      const gpu = gpusOf(D.state)[Number(gpuPicker.value)];
      if (gpu) store.set('meters-gpu', gpu.name);
      render(D.state?.pc);
    });
    const list = h('div', 'meters');
    const head = h('div', 's-head', h('span', 's-label', t('w.memory')), up);
    head.append(gpuPicker);
    box.append(head, list);
    bindProcessLink(box, 'mem');
    const meter = (name, txt, pct, c) => {
      const e = h('div', 'meter', h('div', 'm-row', h('span', null, name), h('span', null, txt)), h('div', 'track', h('i')));
      e.querySelector('i').style.width = Math.min(100, pct) + '%';
      if (c) e.style.setProperty('--c', c);
      return e;
    };
    const render = (pc) => {
        if (!pc) return;
        const s = pc.uptimeSec, d = Math.floor(s / 86400), hr = Math.floor((s % 86400) / 3600), m = Math.floor((s % 3600) / 60);
        up.textContent = tp('Up ') + (d ? t('time.dH', { d, h: hr }) : hr ? t('time.hMin', { h: hr, m }) : t('time.min', { m }));
        const rows = [meter(tp('RAM'), `${r1(pc.ramUsedGb)} / ${Math.round(pc.ramTotalGb)} ${tp('GB')}`, (pc.ramUsedGb / pc.ramTotalGb) * 100)];
        if (pc.swapTotalGb) rows.push(meter(tp('SWAP'), `${swapGb(pc.swapUsedGb)} / ${swapGb(pc.swapTotalGb)} ${tp('GB')}`, (pc.swapUsedGb / pc.swapTotalGb) * 100, cssVar('--swap')));
        const gpus = gpusOf(D.state);
        const storedName = store.get('meters-gpu', null);
        let selectedIndex = gpus.findIndex((gpu) => gpu.name === storedName);
        if (selectedIndex < 0) selectedIndex = Math.max(0, gpus.findIndex((gpu) => /P2200/i.test(gpu.name)));
        if (selectedIndex === 0 && !/P2200/i.test(gpus[0]?.name || '')) {
          const discreteIndex = gpus.findIndex((gpu) => !gpu.integrated);
          if (discreteIndex >= 0) selectedIndex = discreteIndex;
        }
        const optionsKey = JSON.stringify(gpus.map((gpu) => gpu.name));
        if (optionsKey !== gpuPickerOptionsKey) {
          gpuPicker.replaceChildren(...gpus.map((gpu, index) => {
            const option = h('option', null, shortGpu(gpu.name));
            option.value = String(index);
            return option;
          }));
          gpuPickerOptionsKey = optionsKey;
        }
        const pickerHidden = gpus.length < 2;
        if (gpuPicker.hidden !== pickerHidden) gpuPicker.hidden = pickerHidden;
        if (gpus.length && gpuPicker.value !== String(selectedIndex)) gpuPicker.value = String(selectedIndex);
        const selected = gpus[selectedIndex], gpuMemory = gpuMem(selected);
        if (gpuMemory) rows.push(meter(`${gpuMemory.label === 'VRAM' ? 'VRAM' : 'GPU'} · ${shortGpu(selected.name)}`,
          `${r1(gpuMemory.used)} / ${Math.round(gpuMemory.total)} ${tp('GB')}`, (gpuMemory.used / gpuMemory.total) * 100, cssVar('--gpu')));
        const disks = h('div', 'disks', ...(pc.disks || []).map((dk) => meter(dk.name === '/' ? tp('DISK') : dk.name, Math.round((dk.usedGb / dk.totalGb) * 100) + '%', (dk.usedGb / dk.totalGb) * 100, '#94a3b8')));
        list.replaceChildren(...rows, disks);
    };
    return {
      theme() { box.style.setProperty('--c', cssVar('--ram')); },
      update() {
        render(D.state?.pc);
      },
    };
  },
};

// A poll gap this long can hide a request ending and its id being reused: the widget must not carry the old
// request's timer across it. The fast poll is 5 s while requests are in flight, so three missed polls is a gap.
const LLAMA_POLL_GAP_MS = 15_000;
// The agent measures each request's elapsed time live, so between two polls the local count and the server's value
// differ only by the request's latency. A larger difference means the id now belongs to another request.
const LLAMA_DRIFT_MS = 2_000;

W['llama-swap'] = {
  needs: ['llamaswap', 'tick'],
  create(box) {
    const tok = (n) => n == null ? '—' : n >= 1e6 ? (n / 1e6).toFixed(1) + 'M' : n >= 1e3 ? (n / 1e3).toFixed(1) + 'k' : String(n);
    box.style.setProperty('--c', '#7d9c85');
    // head: name + version, the status dot pulses while requests are in flight (beat-2 from main.js, not a CSS animation)
    const dot = h('span', 'ls-dot');
    const sum = h('span', 'w-sum', dot);
    const head = h('div', 'w-head', h('span', 's-label', 'llama-swap'), sum);
    const models = h('div', 'ls-models');
    const heroN = h('b', null, '0');
    const heroT = h('span', 'ls-hero-t');
    const hero = h('div', 'ls-hero', h('span', 't-label', tp('In flight')), h('span', 'ls-hero-n', heroN, heroT));
    const flight = h('div', 'ls-reqs');
    // when each in-flight request first appeared, so the seconds grow between polls; seeded by the server's elapsed
    const seen = new Map();
    // the server's elapsed for each id at the last poll: the same id reappearing with a lower value is a request
    // that the router renumbered after a restart, not the one the local seed belongs to
    const prevEl = new Map();
    let lastData = null; // last rendered data object: a tick with the same data only updates the seconds labels
    let lastDataAt = 0; // when that data arrived, to notice a poll gap the phone did not observe
    let flightRefs = []; // the seconds span of each request row, so a tick advances them without a re-render
    const row = (k, v) => h('div', 'ls-stat', h('span', 'ls-k', k), h('span', 'ls-v', v));
    const stats = h('div', 'ls-stats');
    const spd = h('span', null, '—'), last = h('span', null, '—');
    const foot = h('div', 'ls-foot',
      h('div', 'ls-mini ls-spd', h('span', 'ls-k', tp('Speed')), spd),
      h('div', 'ls-mini', h('span', 'ls-k', tp('Last request')), last));
    // The today numbers and the speed are pinned to the bottom of the card: when the queue grows, the scrolling
    // middle (the models, the in-flight rows) is what gives way, never what the glance is for
    stats.style.display = 'none';
    foot.style.display = 'none';
    const list = h('div', 'ls-list', models, hero, flight);
    box.append(head, list, stats, foot);
    return {
      needs: W['llama-swap'].needs,
      update() {
        const d = D.llamaswap;
        // A card that is not connected must not keep an in-flight display: a pulsing dot would keep the beat
        // timer drawing, and the version label would stay stale.
        const reset = () => { seen.clear(); prevEl.clear(); lastData = null; lastDataAt = 0; sum.replaceChildren(dot); dot.className = 'ls-dot'; flightRefs = []; flight.replaceChildren(); flight.style.display = 'none'; stats.style.display = 'none'; foot.style.display = 'none'; };
        if (!d) { list.replaceChildren(h('div', 'empty', t('w.loading'))); reset(); return; }
        if (d.configured === false) { list.replaceChildren(h('div', 'empty', tp('Set the server address in Settings › General › llama-swap.'))); reset(); return; }
        if (!d.connected) { // error: the address is set but the server is down. No error: the first refresh has not finished yet.
          list.replaceChildren(h('div', 'empty', d.error ? tp('llama-swap is offline.') : t('w.loading'))); reset(); return;
        }
        if (list.firstChild !== models) list.replaceChildren(models, hero, flight);
        if (d === lastData) { // the data did not change: only the seconds of the in-flight requests move
          const n = performance.now(); let o = 0;
          for (const t0 of seen.values()) o = Math.max(o, n - t0);
          heroT.textContent = seen.size ? Math.floor(o / 1000) + 's' : '';
          for (const q of flightRefs) q.t.textContent = Math.floor((n - seen.get(q.id)) / 1000) + 's';
          return;
        }
        // elapsed times run on the monotonic clock: a phone clock set back between polls must not show -5s
        const now = performance.now();
        // A gap since the last poll can contain a request ending and another reusing its id: the old local
        // start belongs to a request the widget no longer saw, so the new one is seeded from its own elapsed.
        if (lastDataAt && now - lastDataAt > LLAMA_POLL_GAP_MS) { seen.clear(); prevEl.clear(); }
        lastDataAt = now;
        lastData = d;
        const n = d.inflight || 0;
        sum.replaceChildren(dot, d.version || '');
        dot.className = 'ls-dot' + (n ? ' on' : '');
        heroN.textContent = String(n);
        // the seconds are how long the oldest request in flight has been going
        const reqs = d.inflightRequests || [];
        for (const r of reqs) {
          if (!r.id) continue;
          const el = typeof r.elapsedMs === 'number' ? r.elapsedMs : 0;
          // the router renumbers its ids from 1 on a restart: for one request the server's elapsed only grows,
          // so the same id with a lower value than the last poll is a renumbered id - re-seed it
          const prev = prevEl.get(r.id);
          // ... and an id whose local count has drifted from the server's elapsed by more than latency can explain
          // is another request too (a restart between two polls can bring the same id back with a larger value)
          const drift = prev === undefined ? 0 : Math.abs((now - seen.get(r.id)) - el);
          if (prev === undefined || el < prev || drift > LLAMA_DRIFT_MS) seen.set(r.id, now - el);
          prevEl.set(r.id, el);
        }
        for (const id of [...seen.keys()]) if (!reqs.some(r => r.id === id)) { seen.delete(id); prevEl.delete(id); }
        let oldest = 0;
        for (const t0 of seen.values()) oldest = Math.max(oldest, now - t0);
        heroT.textContent = seen.size ? Math.floor(oldest / 1000) + 's' : '';
        // one row per in-flight request, oldest first: its model and its own seconds. Three rows at most - the card
        // has a floor, and the hero number is the one that tells the truth
        const ordered = reqs.filter(r => r.id).sort((a, b) => (b.elapsedMs || 0) - (a.elapsedMs || 0));
        flightRefs = [];
        const rows = ordered.slice(0, 3).map((r) => {
          const s = h('span', 'ls-rs', Math.floor((now - seen.get(r.id)) / 1000) + 's');
          flightRefs.push({ id: r.id, t: s });
          return h('div', 'ls-req', h('span', 'ls-rm', r.model || r.id), s);
        });
        if (ordered.length > 3) rows.push(h('div', 'ls-more', '+' + (ordered.length - 3)));
        flight.replaceChildren(...rows);
        flight.style.display = rows.length ? '' : 'none';
        const ms = d.loadedModels || [];
        models.style.display = ms.length ? '' : 'none';
        models.replaceChildren(...ms.map((m) => h('div', 'ls-model', m)));
        // today's numbers come from the router's day range, so they are exact totals, not a lower bound
        const tv = (v) => v == null ? '—' : tok(v);
        stats.style.display = '';
        foot.style.display = '';
        stats.replaceChildren(
          row(tp('Today'), `${d.todayRequests == null ? '—' : d.todayRequests} · ${tpv('{a} in / {b} out', { a: tv(d.todayInputTokens), b: tv(d.todayOutputTokens) })}`));
        spd.textContent = d.genTps != null ? d.genTps.toFixed(1) + ' tok/s' : '—';
        const at = d.lastRequestAt ? Date.parse(d.lastRequestAt) : NaN;
        last.textContent = !d.lastRequestAt || Number.isNaN(at) ? '—' : ago(at); // the shared helper: every language orders the duration and the word as it wants
      },
    };
  },
};

W.github = {
  needs: ['work'],
  create(box, { o }) {
    box.style.setProperty('--c', '#c9d1d9');
    const user = h('span', 'w-sum'), bell = h('span', 'gh-bell');
    const rc = h('b'), mc = h('b'), rev = h('div', 'gh-list'), mine = h('div', 'gh-list'), err = h('div', 'gh-err', tp('Waiting for GitHub data…'));
    // the unread notifications themselves (the bell only counts them)
    const nc = h('b'), notes = h('div', 'gh-list'), noteSec = h('div', 'gh-sec', h('span', null, t('w.gh.notifications')), nc);
    noteSec.style.display = notes.style.display = 'none'; // until an update has notification rows to show
    const noteIcon = { PullRequest: '⤴', Issue: '◉', Release: '🏷', CheckSuite: '⚙', Discussion: '💬', Commit: '•' };
    // GitHub's reason codes, each with its own label; a reason GitHub adds later shows nothing rather than English
    const noteReason = { assign: 'assign', author: 'author', comment: 'comment', ci_activity: 'ci', invitation: 'invitation',
      manual: 'manual', mention: 'mention', team_mention: 'teamMention', review_requested: 'review', approval_requested: 'approval',
      security_alert: 'security', state_change: 'stateChange', subscribed: 'subscribed' };
    const noteRow = (n) => {
      const row = h('div', 'gh-pr', h('span', 'ci none', noteIcon[n.type] || '•'),
        h('span', 'rp', (n.repo.split('/')[1] || n.repo) + (n.number > 0 ? '#' + n.number : '')), h('span', 'tt', n.title));
      if (noteReason[n.reason]) row.appendChild(h('span', 'rv', t('w.gh.reason.' + noteReason[n.reason])));
      if (n.updated > 0) { // when it last changed; nothing without a valid time
        const at = new Date(n.updated);
        const time = h('time', 'gh-ago', shortDur(Math.max(0, Date.now() - n.updated)));
        time.dateTime = at.toISOString();
        row.appendChild(time);
      }
      if (n.type === 'PullRequest' && n.number > 0 && bridge?.openGitHubPullRequest && !PREVIEW) {
        row.classList.add('link');
        row.addEventListener('click', () => { haptic(); bridge.openGitHubPullRequest(n.repo, n.number); });
      }
      return row;
    };
    box.append(h('div', 'w-head', h('span', 's-label', 'GitHub'), user, bell),
      noteSec, notes,
      h('div', 'gh-sec', h('span', null, tp('Review requests')), rc), rev,
      h('div', 'gh-sec', h('span', null, tp('My pull requests')), mc), mine, err);
    return {
      update() {
        const g = D.work?.github;
        if (!g) return;
        // the list is the widget's own option (off by default); the agent sends no titles while no widget asks for them
        const items = o?.notifications === true ? g.notificationItems || [] : [];
        // notifications get up to half the rows, and only rows the two pull request lists (one row each at least) leave
        // over: a short widget shows no notification rows rather than clipping its pull requests
        const withNotes = Math.floor((box.clientHeight - 118) / 25);
        const nNotes = items.length ? Math.max(0, Math.min(items.length, Math.floor(withNotes / 2), withNotes - 2)) : 0;
        noteSec.style.display = notes.style.display = nNotes ? '' : 'none';
        const rows = nNotes ? withNotes - nNotes : Math.max(1, Math.floor((box.clientHeight - 90) / 25));
        nc.textContent = g.notifications >= 50 ? '50+' : g.notifications;
        notes.replaceChildren(...items.slice(0, nNotes).map(noteRow));
        user.textContent = g.user ? '@' + g.user : '';
        bell.replaceChildren(rich(`🔔 ${g.notifications >= 50 ? '50+' : g.notifications}`));
        rc.textContent = g.reviewRequests.length;
        mc.textContent = g.myPrs.length;
        const nRev = Math.min(g.reviewRequests.length || 1, Math.max(1, Math.floor(rows / 2)));
        rev.replaceChildren(...(g.reviewRequests.length ? g.reviewRequests.slice(0, nRev).map((p) => prRow(p, false)) : [h('div', 'gh-pr', t('w.noReviews'))]));
        mine.replaceChildren(...(g.myPrs.length ? g.myPrs.slice(0, Math.max(1, rows - nRev)).map((p) => prRow(p, true)) : [h('div', 'gh-pr', t('w.noPrs'))]));
        err.textContent = g.error ? 'GitHub: ' + g.error : '';
      },
    };
  },
};

W.processes = {
  needs: ['procs', 'state'],
  create(box, { o }) {
    const canKill = o.allowKill !== false;
    let sort = currentProcessesSort();
    const sum = h('span', 'p-sum');
    const seg = h('div', 'seg', h('button', sort === 'cpu' ? 'on' : null, 'CPU'), h('button', sort === 'mem' ? 'on' : null, 'RAM'));
    const grid = h('div', 'p-grid', h('div', 'empty', t('w.procsWait')));
    box.style.setProperty('--c', '#f472b6');
    box.append(h('div', 'p-head', h('span', 's-label', t('w.processes')), sum, seg), grid);
    const els = new Map();
    const rowEl = (g) => {
      let e = els.get(g.name);
      if (e) return e;
      e = h('div', 'proc');
      e.innerHTML = '<div class="p-ico"></div><div class="p-info"><div class="p-title"><span class="p-t"></span><span class="p-count"></span><span class="p-lock"></span></div>' +
        '<div class="p-bar"><i></i></div></div><div class="p-nums"><b></b><small></small></div>';
      fillIcon(e.querySelector('.p-ico'), g);
      e.addEventListener('click', () => { haptic(); openSheet(e._g, canKill); });
      els.set(g.name, e);
      return e;
    };
    const render = () => {
      const data = D.procs;
      if (!data) return;
      if (!data.groups.length) { sum.textContent = ''; grid.replaceChildren(h('div', 'empty', t('w.measuring'))); return; }
      const cols = box.clientWidth > 460 ? 2 : 1;
      const rows = Math.max(1, Math.floor((box.clientHeight - 46) / 40));
      grid.style.gridTemplateColumns = `repeat(${cols}, minmax(0, 1fr))`;
      grid.style.gridTemplateRows = `repeat(${rows}, 1fr)`;
      const list = [...data.groups].sort((a, b) => (sort === 'cpu' ? b.cpu - a.cpu || b.memMb - a.memMb : b.memMb - a.memMb)).slice(0, cols * rows);
      const max = Math.max(0.1, ...list.map((g) => (sort === 'cpu' ? g.cpu : g.memMb)));
      const pc = D.state?.pc;
      const cpuPct = pc && pc.cpu != null ? Math.round(pc.cpu) : null;
      const ramPct = pc && pc.ramTotalGb ? Math.round((pc.ramUsedGb / pc.ramTotalGb) * 100) : null;
      const ramStr = ramPct != null && pc.ramUsedGb != null && pc.ramTotalGb != null
        ? tpv('Total RAM {pct}% ({used}/{total} GB) · ', { pct: ramPct, used: Math.round(pc.ramUsedGb), total: Math.round(pc.ramTotalGb) })
        : (ramPct != null ? tpv('Total RAM {pct}% · ', { pct: ramPct }) : '');
      const loadPart = sort === 'cpu'
        ? (cpuPct != null ? tpv('Total CPU {pct}% · ', { pct: cpuPct }) : '')
        : ramStr;
      sum.textContent = box.clientWidth > 380 ? loadPart + t('w.procsSummary', { n: data.total, apps: data.groupCount ?? data.groups.length }) : loadPart + t('w.procsSummaryShort', { n: data.total });
      if (grid.querySelector('.empty')) grid.replaceChildren();
      const keep = new Set(list.map((g) => g.name));
      for (const [n, e] of els) if (!keep.has(n)) { e.remove(); els.delete(n); }
      for (const g of list) {
        const e = rowEl(g);
        e._g = g;
        e.querySelector('.p-t').textContent = g.title;
        e.querySelector('.p-count').textContent = g.count > 1 ? '×' + g.count : '';
        e.querySelector('.p-lock').replaceChildren(...(g.locked ? [emo('🔒')] : []));
        e.querySelector('.p-bar i').style.width = ((sort === 'cpu' ? g.cpu : g.memMb) / max) * 100 + '%';
        e.querySelector('.p-nums b').textContent = sort === 'cpu' ? g.cpu.toFixed(1) + '%' : fmtMem(g.memMb);
        e.querySelector('.p-nums small').textContent = sort === 'cpu' ? fmtMem(g.memMb) : g.cpu.toFixed(1) + '%';
        grid.appendChild(e); // keeps the order
      }
    };
    const setSort = (s) => {
      sort = s === 'mem' ? 'mem' : 'cpu';
      [...seg.children].forEach((x, i) => x.classList.toggle('on', (i === 0 ? 'cpu' : 'mem') === sort));
      render();
    };
    registerProcessesSorter(setSort);
    [...seg.children].forEach((b, i) => b.addEventListener('click', () => {
      haptic();
      setSort(i === 0 ? 'cpu' : 'mem');
    }));
    return { update: render };
  },
};

// On / off keys light up from the agent's state (D.state.toggles: { id: true | false }).
export function applyToggles(root) {
  const t = D.state?.toggles || {};
  root.querySelectorAll('.key.toggle').forEach((b) => b.classList.toggle('on', t[b.dataset.id] === true));
  applyCycles(root);
}

// A key that cycles through other keys shows the one that ran last (D.state.cycles: { id: the id of that key }); before the
// first tap, and after the agent restarted, it shows its own icon and name. The agent sends the id, not a position, so
// the face never depends on which version of the list the phone has loaded.
function applyCycles(root) {
  const at = D.state?.cycles || {}, all = cfg.shortcuts || [];
  root.querySelectorAll('.key.cycle').forEach((b) => {
    const id = b.dataset.id, own = all.find((x) => x.id === id);
    if (!own) return;
    const want = at[id] != null ? all.find((x) => x.id === at[id]) : (b.dataset.face ? own : null);
    // a key the phone has not loaded yet leaves the face as it is: not the key's own, which did not run
    if (!want || (b.dataset.face || '') === (want.id === id ? '' : want.id)) return;
    setKeyFace(b, want, b._cover === true);
  });
}

W.shortcuts = {
  needs: ['state'],
  create(box, { o }) {
    const all = cfg.shortcuts || [];
    const ids = Array.isArray(o.ids) && o.ids.length ? o.ids : null;
    const list = ids ? ids.map((id) => all.find((s) => s.id === id)).filter(Boolean) : all;
    if (!list.length) {
      box.append(h('div', 'empty', all.length ? t('w.shortcutsMissing') : t('w.shortcutsWait')));
      return {};
    }
    const cols = Math.min(8, Math.max(1, o.columns || 4));
    const grid = h('div', 'deck-grid', ...list.map(keyButton));
    grid.style.gridTemplateColumns = `repeat(${Math.min(cols, list.length)}, 1fr)`;
    grid.style.gridTemplateRows = `repeat(${Math.ceil(list.length / cols)}, 1fr)`;
    box.append(grid);
    return { update: () => applyToggles(box) };
  },
};

W.button = {
  bare: true, needs: ['state'],
  create(box, { o }) {
    const s = (cfg.shortcuts || []).find((x) => x.id === o.id) || (cfg.shortcuts || [])[0];
    box.append(s ? keyButton(s, { cover: o.cover === true, label: o.showLabel !== false }) : h('div', 'empty', t('w.pickShortcut')));
    return { update: () => applyToggles(box) };
  },
};

W.worldclock = {
  needs: ['tick'],
  create(box, { o }) {
    const zones = (Array.isArray(o.zones) && o.zones.length ? o.zones : ['Tallinn=Europe/Tallinn', 'Istanbul=Europe/Istanbul', 'London=Europe/London', 'New York=America/New_York', 'Tokyo=Asia/Tokyo'])
      .map((z) => { const i = z.indexOf('='); return i > 0 ? [z.slice(0, i).trim(), z.slice(i + 1).trim()] : [z.split('/').pop().replace(/_/g, ' '), z.trim()]; });
    const items = zones.map(([name, tz]) => {
      let fmt = null;
      try { fmt = new Intl.DateTimeFormat('en-GB', { timeZone: tz, year: 'numeric', month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }); } catch (_) {}
      const t = h('div', 'wc-t', fmt ? '--:--' : '??'), s = h('div', 'wc-s', fmt ? '' : 'unknown zone');
      return { fmt, t, s, el: h('div', 'wc', h('div', 'wc-n', name), t, s) };
    });
    const row = h('div', 'wc-row', items.map((i) => i.el));
    box.append(row);
    let shown = -1;
    return {
      update() {
        // once a minute, and at once after ticks were missed (the page was not visible, the night screen was on)
        const minute = Math.floor(Date.now() / 60000);
        if (minute === shown) return;
        shown = minute;
        const now = new Date();
        const localUtc = Date.UTC(now.getFullYear(), now.getMonth(), now.getDate(), now.getHours(), now.getMinutes());
        row.classList.toggle('vert', box.clientHeight > box.clientWidth * 1.1);
        row.classList.toggle('h12', hour12());
        for (const it of items) {
          if (!it.fmt) continue;
          const p = Object.fromEntries(it.fmt.formatToParts(now).map((x) => [x.type, x.value]));
          const [hm, ap] = fmtClock(+p.hour % 24, +p.minute).split(' ');
          it.t.replaceChildren(hm, ap ? h('span', 'wc-ap', ' ' + ap) : '');
          const zoneUtc = Date.UTC(+p.year, +p.month - 1, +p.day, +p.hour, +p.minute);
          const diffH = (zoneUtc - localUtc) / 3600000;
          const dayDiff = Math.round((Date.UTC(+p.year, +p.month - 1, +p.day) - Date.UTC(now.getFullYear(), now.getMonth(), now.getDate())) / 86400000);
          const day = dayDiff > 0 ? t('time.tomorrow') : dayDiff < 0 ? t('time.yesterday') : t('time.today');
          it.s.textContent = diffH === 0 ? day : `${day}, ${diffH > 0 ? '+' : '−'}${Math.abs(diffH)}h`;
        }
      },
    };
  },
};

// How long a month other than the current one stays on screen without a touch before the widget goes back to today
const CAL_BROWSE_MS = 60_000;

W.calendar = {
  needs: ['tick'],
  create(box) {
    let shown = '', offset = 0, back = 0;
    // ‹ and › show the previous and next months; tapping the month's name, or a minute without a touch, comes back
    const browse = (to) => {
      haptic();
      offset = to;
      clearTimeout(back);
      if (offset) back = setTimeout(() => { offset = 0; self.update(); }, CAL_BROWSE_MS);
      self.update();
    };
    const self = {
      update() {
        const now = new Date();
        const firstDay = weekStartDay();
        const key = now.toDateString() + '/' + firstDay + '/' + offset;
        if (key === shown) return;
        shown = key;
        const month = new Date(now.getFullYear(), now.getMonth() + offset, 1);
        const y = month.getFullYear(), m = month.getMonth();
        const first = new Date(y, m, 1), days = new Date(y, m + 1, 0).getDate();
        const lead = (first.getDay() - firstDay + 7) % 7;
        const weekday = new Intl.DateTimeFormat(LOCALE, { weekday: 'narrow' });
        const weekend = (day) => day === 0 || day === 6;
        const cells = Array.from({ length: 7 }, (_, i) => {
          const day = (firstDay + i) % 7;
          return h('span', 'cal-h' + (weekend(day) ? ' we' : ''), weekday.format(new Date(2024, 0, 7 + day)));
        });
        const prevDays = new Date(y, m, 0).getDate();
        for (let i = 0; i < lead; i++) cells.push(h('span', 'cal-d out', prevDays - lead + 1 + i));
        for (let d = 1; d <= days; d++) {
          const wd = (first.getDay() + d - 1) % 7;
          cells.push(h('span', 'cal-d' + (!offset && d === now.getDate() ? ' today' : '') + (weekend(wd) ? ' we' : ''), d));
        }
        const total = Math.ceil(cells.length / 7) * 7;
        for (let d = 1; cells.length < total; d++) cells.push(h('span', 'cal-d out', d));
        const grid = h('div', 'cal', cells);
        grid.style.gridTemplateRows = `auto repeat(${total / 7 - 1}, 1fr)`;
        const prev = h('button', 'cal-nav', '‹'), next = h('button', 'cal-nav', '›');
        // Each arrow is named by the month it shows, which Intl words in every language.
        // Locales whose default calendar uses non-Gregorian month boundaries (e.g. Persian Solar Hijri)
        // must use the Gregorian month name to match the Gregorian day grid above.
        const defaultCal = new Intl.DateTimeFormat(LOCALE).resolvedOptions().calendar;
        const calOpt = /^(?:persian|islamic|hebrew|chinese|dangi)/.test(defaultCal) ? { calendar: 'gregory' } : {};
        const monthName = (d) => new Date(y, m + d, 1).toLocaleDateString(LOCALE, { ...calOpt, month: 'long', year: 'numeric' });
        prev.setAttribute('aria-label', monthName(-1));
        next.setAttribute('aria-label', monthName(1));
        const name = h('span', 'cal-month' + (offset ? ' away' : ''), monthName(0));
        prev.addEventListener('click', (e) => { e.stopPropagation(); browse(offset - 1); });
        next.addEventListener('click', (e) => { e.stopPropagation(); browse(offset + 1); });
        name.addEventListener('click', (e) => { if (offset) { e.stopPropagation(); browse(0); } });
        box.replaceChildren(h('div', 'w-title', prev, name, next,
          h('span', 'w-sub', tp('Week ') + weekNumber(now, firstDay))), grid);
      },
      destroy() { clearTimeout(back); },
    };
    return self;
  },
};

function weekNumber(d, firstDay) {
  if (firstDay === 1) return isoWeek(d);
  const start = Date.UTC(d.getFullYear(), 0, 1);
  const leadingDays = (new Date(start).getUTCDay() - firstDay + 7) % 7;
  const elapsed = (Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()) - start) / 86400000;
  return 1 + Math.floor((elapsed + leadingDays) / 7);
}

export function isoWeek(d) {
  const t = new Date(Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()));
  t.setUTCDate(t.getUTCDate() + 4 - (t.getUTCDay() || 7));
  return Math.ceil(((t - Date.UTC(t.getUTCFullYear(), 0, 1)) / 86400000 + 1) / 7);
}

/**
 * A Pomodoro sequence from text such as "25 focus, 5 break, 25 focus, 15 long" ("focus 25", "25 min long break" and
 * "f / b / l" work too). Returns { steps, bad }: steps is null when the text is empty or not understood.
 */
export function parsePomodoro(text) {
  const kindOf = (k) => (/^l/i.test(k) ? 'long' : /^(b|s)/i.test(k) ? 'break' : 'focus');
  const KIND = '(focus|work|f|short\\s*break|break|b|long\\s*break|long|l)';
  const re = new RegExp(`^(?:${KIND}\\s*(\\d{1,3})\\s*(?:m|min|minutes?)?|(\\d{1,3})\\s*(?:m|min|minutes?)?\\s*${KIND})$`, 'i');
  const steps = [];
  for (const raw of String(text || '').split(/[,;\n]+/)) {
    const part = raw.trim();
    if (!part) continue;
    const m = part.match(re);
    const min = m ? +(m[2] || m[3]) : 0;
    if (!m || min < 1 || min > 600) return { steps: null, bad: part };
    steps.push({ kind: kindOf(m[1] || m[4]), ms: min * 60_000 });
    if (steps.length > 48) return { steps: null, bad: 'more than 48 steps' };
  }
  return { steps: steps.length ? steps : null, bad: null };
}

// ---------------------------------------------------------------- focus history (#350)
// Finished Pomodoro focus minutes per local day, shared by every timer on the panel and shown by the Focus history
// widget. Kept only while that widget is on the panel, and only for the last seven days.
const FOCUS_KEY = 'focus-history';
const dayKey = (d) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
/** The last seven days, oldest first, today last (at noon, so a daylight-saving change can't skip or repeat a day). */
function lastWeek() {
  const noon = new Date(); noon.setHours(12, 0, 0, 0);
  return Array.from({ length: 7 }, (_, i) => { const d = new Date(noon); d.setDate(noon.getDate() - 6 + i); return d; });
}
/** A Focus history widget the panel shows: on a page that is on, on its own or as a card of a Smart Stack that is on. */
function focusHistoryShown() {
  return (cfg.pages || []).some((p) => p.enabled !== false && (p.widgets || []).some((w) => w.type === 'focushistory'
    || (w.type === 'stack' && parseWidgets(w.options?.widgets).some((c) => c.type === 'focushistory'))));
}
/** The stored minutes of the last seven days only; days before them are dropped from storage too. */
function focusWeek() {
  const keep = new Set(lastWeek().map(dayKey)), old = store.get(FOCUS_KEY, null), hist = {};
  if (!old || typeof old !== 'object') return hist;
  for (const [k, v] of Object.entries(old)) if (keep.has(k)) hist[k] = +v || 0;
  if (Object.keys(hist).length !== Object.keys(old).length) store.set(FOCUS_KEY, hist);
  return hist;
}
/** Adds a finished focus step to the day it ended, by the phone's clock. */
function addFocusMinutes(endedAt, minutes) {
  const hist = focusWeek(), k = dayKey(new Date(endedAt));
  if (!new Set(lastWeek().map(dayKey)).has(k)) return;
  hist[k] = (hist[k] || 0) + minutes;
  store.set(FOCUS_KEY, hist);
}

/**
 * The timers of the Pomodoro widgets, one per sequence (#741): widgets with the same sequence share one timer, so
 * starting, pausing, restarting or skipping on one page does the same on the others. owners counts the widgets on it.
 */
const POMO = new Map();
/**
 * Focus minutes of the focus steps that are running or paused, not yet in the history: the Focus history shows them as
 * they go, and they drop out again when the step is restarted or skipped (#741).
 */
function liveFocusMinutes(now = Date.now()) {
  let ms = 0;
  for (const { st } of POMO.values()) {
    if (st.phase !== 'focus' || !(st.stepMs > 0)) continue;
    const left = st.endsAt ? Math.max(0, st.endsAt - now) : +st.left || 0;
    ms += Math.min(st.stepMs, Math.max(0, st.stepMs - left));
  }
  return ms / 60_000;
}

W.pomodoro = {
  needs: ['tick'],
  always: true, // the alarm goes off on whatever page is showing
  create(box, { o, page, w }) {
    const key = `pomo:${page.id}/${w.id}`;
    const minutes = (v, d, max) => Math.min(max, Math.max(1, +v || d)) * 60_000;
    const focus = { kind: 'focus', ms: minutes(o.focus, 25, 180) }, brk = { kind: 'break', ms: minutes(o.break, 5, 60) };
    const long = { kind: 'long', ms: minutes(o.longBreak, 15, 120) };
    const every = Math.min(12, Math.max(0, Math.floor(+o.longEvery || 0)));
    const rounds = Math.min(99, Math.max(0, Math.floor(+o.rounds || 0)));
    const custom = parsePomodoro(o.sequence);
    // the plan: the own sequence, or focus / break with a long break after every N focus sessions
    let plan = custom.steps;
    if (!plan) {
      plan = [];
      if (!every) plan.push(focus, brk);
      else for (let i = 0; i < every; i++) plan.push(focus, i === every - 1 ? long : brk);
    }
    // "Start each step with a tap" (#1072): a finished step waits on the next one until ▶ is tapped
    const tap = o.tapToStart === true;
    // a timer that waits for a tap is not shared with one that doesn't; without the option the key stays as before
    const sig = plan.map((s) => `${s.kind[0]}${s.ms / 60_000}`).join(' ') + `/${rounds}` + (tap ? '/tap' : '');
    const focusTotal = plan.filter((s) => s.kind === 'focus').length;
    const today = new Date().toDateString();
    let st = store.get(key, null);
    if (!st || typeof st !== 'object') st = { phase: 'focus', endsAt: null, left: plan[0].ms, count: 0, day: today };
    if (st.sig === undefined) {
      // state from before sequences (focus / break only): keep a running timer where it is
      st.step = st.phase === 'break' && plan.length > 1 ? 1 : 0;
      st.round = 0;
      st.sig = sig;
    } else if (st.sig !== sig) {
      // the sequence was changed in the settings: start it from the beginning
      // saved: 0, so a reset state never replaces a timer that already runs this sequence on another widget
      Object.assign(st, { step: 0, round: 0, endsAt: null, left: plan[0].ms, sig, saved: 0 });
    }
    if (!(st.step >= 0 && st.step < plan.length)) st.step = 0;
    if (st.day !== today) { st.count = 0; st.day = today; }
    // one timer per sequence: the first widget brings its state; after a reload the state saved last wins
    let shared = POMO.get(sig);
    if (!shared) POMO.set(sig, shared = { st, owners: 0 });
    else if ((st.saved || 0) > (shared.st.saved || 0)) Object.assign(shared.st, st);
    shared.owners++;
    st = shared.st;
    const save = (changed = true) => {
      st.phase = plan[st.step].kind;
      st.stepMs = plan[st.step].ms;
      if (changed) st.saved = Date.now();
      store.set(key, st);
    };
    save(false);
    const dial = h('div', 'g-dial'), time = h('div', 'g-val'), phase = h('div', 'g-label'), count = h('div', 'g-sub');
    const play = labelled(h('button', 'pb main', icon('play')), t('w.a.start')), reset = labelled(h('button', 'pb', icon('rotate-ccw')), t('w.a.restart')), skip = labelled(h('button', 'pb', icon('skip-forward')), t('w.a.skip'));
    dial.append(time);
    box.append(h('div', 'timer-layout', dial, phase, count, h('div', 'pomo-btns', reset, play, skip)));
    let svg = null;
    const total = () => plan[st.step].ms;
    const remaining = () => (st.endsAt ? Math.max(0, st.endsAt - Date.now()) : st.left);
    /** Moves to the next step; returns true when the last round of the sequence is over (the timer then stops). */
    const advance = (manual) => {
      if (plan[st.step].kind === 'focus' && !manual) {
        st.count++;
        // for the Focus history widget: the day the step ended, so one across midnight, or one that ended while the panel
        // was closed, counts on the day it finished
        if (focusHistoryShown()) addFocusMinutes(st.endsAt || Date.now(), plan[st.step].ms / 60_000);
      }
      st.step++;
      if (st.step >= plan.length) { st.step = 0; st.round = (st.round || 0) + 1; }
      st.left = total();
      const finished = rounds > 0 && st.round >= rounds;
      if (finished) st.round = 0;
      st.endsAt = manual || finished || tap ? null : Date.now() + st.left;
      save();
      return finished;
    };
    const label = () => {
      const s = plan[st.step];
      if (s.kind === 'long') return t('w.longBreak');
      if (s.kind === 'break') return t('w.break');
      const n = plan.slice(0, st.step + 1).filter((x) => x.kind === 'focus').length;
      return focusTotal > 1 ? `${t('w.focus')} ${n}/${focusTotal}` : t('w.focus');
    };
    const render = () => {
      // "today" starts over at midnight also while the panel stays open
      const day = new Date().toDateString();
      if (st.day !== day) { st.count = 0; st.day = day; save(); }
      if (st.endsAt && remaining() <= 0) {
        const was = plan[st.step].kind;
        const finished = advance(false);
        alarmWake();
        buzz(finished ? '0,200,120,200,120,200,120,600' : '0,200,120,200,120,400');
        if (o.sound === true) chime(o.soundVolume, finished);
        const next = plan[st.step].kind;
        toast(finished ? tp('Sequence finished, well done')
          : next === 'long' ? tp('Time for a long break') : next === 'break' ? tp('Time for a break')
            : was === 'focus' ? tp('Next focus session') : tp('Back to focus'), 'ok', '🍅 Pomodoro', 5);
      }
      const left = remaining();
      const kind = plan[st.step].kind;
      box.classList.toggle('brk', kind !== 'focus');
      box.classList.toggle('long', kind === 'long');
      box.classList.toggle('run', !!st.endsAt);
      if (svg) svg.remove();
      dial.insertAdjacentHTML('afterbegin', ringSvg(100 * (1 - left / total())));
      svg = dial.firstElementChild;
      time.textContent = fmtTime(left + 999);
      phase.textContent = label();
      const tomatoes = st.count ? '🍅'.repeat(Math.min(st.count, 6)) + (st.count > 6 ? ` ×${st.count}` : '') : t('w.noSessionsToday');
      count.replaceChildren(rich(custom.bad ? tpv('Sequence not understood: "{seq}"', { seq: custom.bad })
        : rounds > 1 ? tpv('Round {n}/{total}', { n: (st.round || 0) + 1, total: rounds }) + ` · ${tomatoes}` : tomatoes));
      // the tomato icons are decorative (aria-hidden), so say the count in words for screen readers
      if (st.count && !custom.bad) count.append(h('span', 'sr-only', ' ' + t('w.a.sessionsToday', { n: st.count })));
      play.replaceChildren(icon(st.endsAt ? 'pause' : 'play'));
      labelled(play, t(st.endsAt ? 'w.a.pause' : 'w.a.start'));
    };
    play.addEventListener('click', () => {
      haptic();
      if (st.endsAt && remaining() <= 0) {
        render();
        if (!st.endsAt) return;
      }
      if (st.endsAt) { st.left = remaining(); st.endsAt = null; } else st.endsAt = Date.now() + st.left;
      save(); render();
    });
    // ↺ restarts this step; pressed again on a step that has not started, it goes back to the start of the sequence
    reset.addEventListener('click', () => {
      haptic();
      if (!st.endsAt && st.left === total()) { st.step = 0; st.round = 0; }
      st.endsAt = null; st.left = total(); save(); render();
    });
    skip.addEventListener('click', () => { haptic(); advance(true); render(); });
    bindHiddenActionsMenu(box, time, () => [
      {
        control: skip,
        label: () => t('w.a.skip'),
        iconEl: () => icon('skip-forward'),
        run: () => { haptic(); advance(true); render(); },
      },
      {
        control: reset,
        label: () => t('w.a.restart'),
        iconEl: () => icon('rotate-ccw'),
        run: () => {
          haptic();
          if (!st.endsAt && st.left === total()) { st.step = 0; st.round = 0; }
          st.endsAt = null; st.left = total(); save(); render();
        },
      },
    ]);
    return {
      update: render,
      destroy() {
        // the widget's own key gets the shared state, so a widget that stays after a rebuild doesn't bring back an older one
        store.set(key, st);
        if (--shared.owners <= 0 && POMO.get(sig) === shared) POMO.delete(sig);
      },
    };
  },
};

W.focushistory = {
  needs: ['tick'],
  create(box) {
    const total = h('span', 'fh-total'), line = h('div', 'fh-line'), plot = h('div', 'fh-plot'), days = h('div', 'fh-days');
    const guide = h('div', 'fh-guide'), tip = h('div', 'fh-tip');
    guide.hidden = tip.hidden = true;
    line.setAttribute('role', 'img');
    line.append(plot, guide, tip);
    box.append(h('div', 'w-title', h('span', 'fh-name', t('w.focusHistTitle')), total), line, days);
    let shown = '', week = [], mins = [], sel = -1, timer = null;
    const weekday = (d) => new Intl.DateTimeFormat(LOCALE, { weekday: 'short' }).format(d);
    /** Marks one day with a line through its point and its minutes on top; -1 clears the mark. */
    const select = (i) => {
      sel = i;
      guide.hidden = tip.hidden = i < 0;
      [...days.children].forEach((s, j) => { s.classList.toggle('sel', j === i); s.setAttribute('aria-pressed', String(j === i)); });
      if (i < 0) return;
      const x = ((i + 0.5) / 7) * 100;
      guide.style.left = `${x}%`;
      tip.style.left = `clamp(48px, ${x}%, calc(100% - 48px))`; // the label stays inside the card at either end
      tip.textContent = `${weekday(week[i])} · ${t('w.focusMin', { n: mins[i] })}`;
    };
    // a tap or a hold on the line or a weekday shows that day; a hold keeps it while the finger stays, and it clears a
    // moment after the finger lifts. A second tap on the same day closes it. A finger that moves is a swipe: nothing is
    // marked and nothing is prevented, so the page still turns.
    let down = null, holdTimer = null;
    const release = () => { clearTimeout(timer); timer = setTimeout(() => select(-1), 4000); };
    const end = (e) => {
      if (!down) return;
      const p = down;
      down = null;
      clearTimeout(holdTimer);
      document.removeEventListener('pointermove', move);
      if (e.type === 'pointercancel') { if (p.held) select(-1); return; } // the browser took the touch for a swipe
      if (!p.held) { if (p.i === sel) { clearTimeout(timer); select(-1); return; } haptic(); select(p.i); }
      release();
    };
    const move = (e) => {
      if (down && Math.hypot(e.clientX - down.x, e.clientY - down.y) > 10) {
        if (down.held) select(-1);
        down = null;
        clearTimeout(holdTimer);
        document.removeEventListener('pointermove', move);
      }
    };
    const press = (e) => {
      const r = line.getBoundingClientRect();
      const i = Math.min(6, Math.max(0, Math.floor(((e.clientX - r.left) / r.width) * 7)));
      down = { x: e.clientX, y: e.clientY, i, held: false };
      clearTimeout(holdTimer);
      holdTimer = setTimeout(() => { if (down) { down.held = true; clearTimeout(timer); haptic(); select(i); } }, 250);
      document.addEventListener('pointermove', move);
      document.addEventListener('pointerup', end, { once: true });
      document.addEventListener('pointercancel', end, { once: true });
    };
    line.addEventListener('pointerdown', press);
    days.addEventListener('pointerdown', press);
    // a keyboard (Enter or Space on a weekday) does what a tap does; a finger's click is handled on pointerdown above
    days.addEventListener('click', (e) => {
      const b = e.target.closest('button');
      if (!b || e.detail !== 0) return;
      const i = [...days.children].indexOf(b);
      if (i === sel) { clearTimeout(timer); select(-1); } else { select(i); release(); }
    });
    return {
      update() {
        week = lastWeek();
        const keys = week.map(dayKey), hist = keys[6] === shown.slice(0, 10) ? store.get(FOCUS_KEY, {}) || {} : focusWeek();
        // today also shows the focus step that is still going
        const live = liveFocusMinutes();
        mins = keys.map((k, i) => Math.round((+hist[k] || 0) + (i === 6 ? live : 0)));
        const sig = keys[6] + '|' + mins.join(',') + '|' + LOCALE;
        if (sig === shown) return;
        shown = sig;
        // 0 at the bottom, so a quiet week stays low; each point sits above its weekday, today last with a dot
        const max = Math.max(...mins, 1);
        const pts = mins.map((m, i) => [r1(((i + 0.5) / 7) * 100), r1(37 - (m / max) * 34)]);
        // numbers only, as with ringSvg; vector-effect keeps the line and the dot round when the box is stretched
        plot.innerHTML = '<svg viewBox="0 0 100 40" preserveAspectRatio="none" aria-hidden="true">'
          + `<polyline points="${pts.map((p) => p.join(',')).join(' ')}" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round" vector-effect="non-scaling-stroke"/>`
          + `<path d="M${pts[6][0]} ${pts[6][1]}h0" stroke="currentColor" stroke-width="8" stroke-linecap="round" vector-effect="non-scaling-stroke"/></svg>`;
        line.dataset.minutes = mins.join(',');
        line.setAttribute('aria-label', t('w.a.focusWeek', { list: week.map((d, i) => `${weekday(d)} ${mins[i]}`).join(', ') }));
        days.replaceChildren(...week.map((d, i) => {
          const b = h('button', i === 6 ? 'today' : null, weekday(d));
          b.type = 'button';
          b.setAttribute('aria-label', `${weekday(d)} · ${t('w.focusMin', { n: mins[i] })}`);
          return b;
        }));
        total.textContent = t('w.focusMin', { n: mins.reduce((a, b) => a + b, 0) });
        select(sel); // a marked day keeps its mark, with the new minutes
      },
    };
  },
};

W.countdown = {
  needs: ['tick'],
  create(box, { o }) {
    const m = String(o.target || '').trim().match(/^(\d{4})-(\d{2})-(\d{2})(?:[ T](\d{1,2}):(\d{2})(?::(\d{2}))?)?$/);
    let target = NaN;
    if (m) {
      const [, year, month, day, hour = '0', minute = '0', second = '0'] = m;
      const date = new Date(0);
      date.setFullYear(+year, +month - 1, +day);
      date.setHours(+hour, +minute, +second, 0);
      if (date.getFullYear() === +year && date.getMonth() === +month - 1 &&
          date.getDate() === +day && +hour < 24 && +minute < 60 && +second < 60) {
        // the time is checked as numbers: one the clocks skip (spring forward) still counts, moved on like before
        target = date.getTime();
      }
    }
    const big = h('div', 'cd-v'), sub = h('div', 'cd-s');
    box.append(h('div', 'cd-l', o.label || tp('Countdown')), big, sub);
    if (Number.isNaN(target)) { big.textContent = '—'; sub.textContent = t('w.setDateFormat'); return {}; }
    sub.textContent = new Date(target).toLocaleDateString(LOCALE, { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' }) + ', ' + fmtHM(new Date(target));
    return {
      update() {
        let d = target - Date.now();
        const past = d < 0;
        d = Math.abs(d);
        const days = Math.floor(d / 86400000), hrs = Math.floor((d % 86400000) / 3600000), mins = Math.floor((d % 3600000) / 60000), secs = Math.floor((d % 60000) / 1000);
        big.textContent = (past ? '+' : '') + (days ? `${days}d ${hrs}h` : hrs ? `${hrs}h ${pad(mins)}m` : `${mins}:${pad(secs)}`);
        box.classList.toggle('past', past);
      },
    };
  },
};

const NOTE_MAX = 500;

W.note = {
  bare: true, needs: [],
  create(box, { o, page, w }) {
    const paint = () => {
      const text = String(o.text ?? '');
      box.style.setProperty('--n', o.color || '#fbbf24');
      box.style.setProperty('--nf', text.length < 25 ? 15 : text.length < 70 ? 10.5 : text.length < 160 ? 8 : 6.5);
      box.replaceChildren(h('div', 'note-t', text));
    };
    paint();
    if (PREVIEW || String(w.id).includes(':')) return {};
    box.addEventListener('click', () => {
      if (!$('overview').hidden) return;
      haptic();
      const wrap = h('div', 'note-edit');
      // where the browser makes the visible area shorter for the keyboard, the editor stays inside it
      const vv = window.visualViewport;
      const fit = () => {
        if (!wrap.isConnected) { vv.removeEventListener('resize', fit); return; } // removed some other way
        wrap.style.top = vv.offsetTop + 'px';
        wrap.style.height = vv.height + 'px';
        wrap.style.bottom = 'auto';
      };
      vv?.addEventListener('resize', fit);
      // every way out closes through here, so no resize listener outlives the editor
      const close = () => { vv?.removeEventListener('resize', fit); wrap.remove(); };
      wrap.close = close; // Escape and Back (main.js) close through it too
      wrap.onclick = (e) => { if (e.target === wrap) close(); };
      const card = h('div', 'note-card');
      const ta = document.createElement('textarea');
      ta.className = 'note-ta';
      ta.value = String(o.text ?? '');
      let opened = cfgVersion;
      let unsure = null; // the text of a save that timed out: the agent may have stored it anyway
      ta.maxLength = NOTE_MAX;
      ta.rows = 6;
      const row = h('div', 'note-actions');
      const cancel = h('button', 'btn sm', t('w.note.cancel'));
      cancel.onclick = () => close();
      const save = h('button', 'btn primary sm', t('w.note.save'));
      save.onclick = async () => {
        const submitted = ta.value;
        save.disabled = true;
        ta.disabled = true;
        try {
          const path = '/widget/' + encodeURIComponent(page.id) + '/' + encodeURIComponent(w.id)
            + '/note?text=' + encodeURIComponent(submitted) + '&version=' + encodeURIComponent(opened ?? '');
          const mark = configMark();
          const result = await api(path, 'POST', 8000);
          o.text = submitted;
          // a config read that started after this save already holds it (or something newer): leave it alone.
          // Otherwise the config the panel holds gets the text first, then the version, so an identical refresh keeps
          // it and a rebuild doesn't bring the old text back; reads that started before the save can't apply over it
          if (!configReadSince(mark)) {
            const saved = (cfg.pages || []).find((p) => p.id === page.id)?.widgets?.find((x) => x.id === w.id);
            if (saved) { saved.options = { ...(saved.options || {}), text: submitted }; store.set('cfg', cfg); }
            localWriteStored(result?.version);
          }
          paint();
          // a refresh while the editor was open rebuilt the page under it: draw the new widget from the updated config
          if (!box.isConnected) buildLayout();
          close();
        } catch (error) {
          if (error?.status === 409) {
            // a save that timed out may have been stored: then this conflict is our own, so save again on top of it
            if (unsure != null) {
              const earlier = unsure;
              unsure = null;
              // read the agent's config without applying it: a rebuild now would replace this widget under the editor
              const current = await api('/config').catch(() => null);
              if (!wrap.isConnected) return; // the editor was closed meanwhile: nothing to save
              const now = (current?.config?.pages || []).find((p) => p.id === page.id)?.widgets?.find((x) => x.id === w.id)?.options?.text;
              if (now === earlier && current?.version != null) {
                opened = current.version;
                return save.onclick();
              }
            }
            close();
            toast(t('w.note.changed'));
            return;
          }
          // no HTTP answer (a timeout or a dropped connection): the agent may still have stored it
          if (error?.status == null) unsure = submitted;
          save.disabled = false;
          ta.disabled = false;
          toast(t('w.note.failed'));
        }
      };
      row.append(cancel, save);
      card.append(ta, row);
      wrap.append(card);
      document.body.append(wrap);
      ta.focus();
    });
    return {};
  },
};

// Page buttons: one button per page (the ticked ones, or all), the page you are on highlighted. A tap goes there the
// same way a rule or a webhook does.
W.pagebuttons = {
  bare: true, needs: ['tick'],
  create(box, { o }) {
    const list = h('div', 'pgb');
    if (o.title) box.append(h('div', 'w-title', o.title));
    box.append(list);
    let shown = '';
    const render = () => {
      const ids = Array.isArray(o.ids) ? o.ids : [];
      let items = pages.map((p, i) => ({ p, i })).filter(({ p }) => !ids.length || ids.includes(p.id));
      if (!items.length) items = pages.map((p, i) => ({ p, i })); // the ticked pages are gone: show them all
      const key = items.map(({ p, i }) => `${i}:${p.id}:${p.icon || ''}:${p.title}`).join('|');
      if (key !== shown) {
        shown = key;
        list.replaceChildren(...items.map(({ p, i }) => {
          const b = h('button', 'pgb-b', p.icon ? h('span', 'pgb-i', rich(p.icon)) : null, h('span', 'pgb-t', p.title || `${i + 1}`));
          b.type = 'button';
          b.dataset.i = i;
          b.setAttribute('aria-label', `${i + 1} · ${p.title || ''}`);
          b.onclick = (e) => { e.stopPropagation(); haptic(); gotoPageRef(i + 1); };
          return b;
        }));
      }
      list.querySelectorAll('.pgb-b').forEach((b) => b.classList.toggle('on', +b.dataset.i === curPage));
      fit();
    };
    // columns for the widget's shape: buttons about twice as wide as tall, with few empty cells
    let fitted = '';
    const fit = () => {
      const n = list.children.length, W = list.clientWidth, H = list.clientHeight;
      if (!n || !W || !H) return;
      let best = 1, score = Infinity;
      for (let cols = 1; cols <= n; cols++) {
        const rows = Math.ceil(n / cols);
        const s = Math.abs(Math.log((W / cols) / (H / rows) / 2)) + 0.15 * (cols * rows - n);
        if (s < score) { score = s; best = cols; }
      }
      const value = `repeat(${best}, minmax(0, 1fr))`;
      if (value !== fitted) { fitted = value; list.style.gridTemplateColumns = value; }
    };
    const watch = typeof ResizeObserver === 'function' ? new ResizeObserver(fit) : null;
    watch?.observe(list);
    render();
    return { update: render, destroy() { watch?.disconnect(); } };
  },
};

W.label = {
  bare: true, needs: [],
  create(box, { o }) {
    box.append(h('div', 'lbl-t', o.text || ''));
    return {};
  },
};

W.command = {
  needs: ['tick'],
  create(box, { o, page, w }) {
    const out = h('div', 'cmd-o', '…'), foot = h('div', 'cmd-f', '');
    box.append(h('div', 'w-title', o.title || en('Command')), out, foot);
    let last = 0, busy = false, res = null;
    const applyResult = (r) => {
      res = r;
      const text = res.output ?? '';
      out.textContent = text || (res.running ? t('w.running') : t('w.noOutput'));
      const short = text.length <= 14 && !text.includes('\n');
      out.classList.toggle('big', short);
      box.classList.toggle('bad', res.ok === false && !res.confirmationRequired);
      if (res?.at) foot.textContent = (res.running ? 'refreshing · ' : '') + ago(res.at) + (res.durationMs ? ` · ${Math.round(res.durationMs)} ms` : '');
    };
    const load = async () => {
      if (busy) return;
      busy = true;
      try {
        const r = await api(`/widget/${encodeURIComponent(page.id)}/${encodeURIComponent(w.id)}`, 'GET', 4000);
        applyResult(r);
      } catch (_) { if (!res) out.textContent = online ? t('w.unavailable') : '—'; }
      busy = false;
    };
    const executeWithConfirmation = async () => {
      if (busy) return;
      haptic();
      last = Date.now();
      const basePath = `/widget/${encodeURIComponent(page.id)}/${encodeURIComponent(w.id)}`;
      let challenge = null;
      try {
        const r = await api(basePath, 'POST', 5000);
        applyResult(r);
        return;
      } catch (err) {
        if (err?.status !== 428) {
          toast(err?.body?.error || err?.message || t('w.unavailable'), 'err');
          return;
        }
        challenge = err.body?.lease || err.body?.challenge || null;
      }
      if (!challenge) {
        challenge = await api(`${basePath}?arm=true`, 'POST', 5000).then((r) => r?.lease || r?.challenge || null).catch(() => null);
      }
      const confirmed = await askActionConfirmation(o.title || en('Command'));
      if (!confirmed) return;
      if (!challenge) {
        toast(t('w.unavailable'), 'err');
        return;
      }
      try {
        const r = await api(`${basePath}?lease=${encodeURIComponent(challenge)}`, 'POST', 20000);
        applyResult(r);
        last = Date.now();
      } catch (err) {
        box.classList.add('bad');
        toast(err?.body?.error || err?.message || t('w.unavailable'), 'err');
      }
    };
    box.addEventListener('click', executeWithConfirmation);
    return {
      update() {
        if (res?.at) foot.textContent = (res.running ? 'refreshing · ' : '') + ago(res.at) + (res.durationMs ? ` · ${Math.round(res.durationMs)} ms` : '');
        if (!online || Date.now() - last < (res?.running || !res?.at ? 2000 : 5000)) return;
        last = Date.now();
        load();
      },
    };
  },
};

W.push = {
  needs: ['push', 'tick'],
  create(box, { o }) {
    const key = o.key || '';
    const initialValue = typeof o.initialValue === 'string' || typeof o.initialValue === 'number'
      ? String(o.initialValue).trim() : '';
    let shown; // the item drawn last, or null while missing; two values can share a millisecond, so not its time
    const render = () => {
      const item = Object.prototype.hasOwnProperty.call(D.push, key) ? (D.push[key] ?? null) : null; // not Object.prototype for "__proto__"
      if (item === shown) {
        const ageEl = box.querySelector('.push-age');
        if (item && ageEl) ageEl.textContent = ago(item.at);
        return;
      }
      shown = item;
      if (!item && initialValue === '') {
        box.style.removeProperty('--c');
        box.replaceChildren(h('div', 'w-title', o.title || key), h('div', 'push-empty', t('w.noDataYet'), h('code', null, `POST /api/push/${key}`)));
        return;
      }
      const v = item ? pushView(item) : { value: initialValue };
      const lvl = levelOf(v);
      const c = v.color || LEVEL_COLOR[lvl] || '';
      if (c) box.style.setProperty('--c', c); else box.style.removeProperty('--c');
      const unit = v.unit ?? o.unit ?? '';
      const style = o.style && o.style !== 'auto' ? o.style : v.items ? 'list' : 'big';
      const title = h('div', 'w-title', v.icon ? rich(v.icon + ' ') : '', o.title || v.title || key,
        item ? h('span', 'push-age w-sub', ago(item.at)) : null);
      let body;
      if (style === 'list') {
        const items = v.items || (v.value != null ? [v.value] : []);
        body = h('div', 'push-list', items.slice(0, 30).map((x) => {
          if (x && typeof x === 'object') {
            const li = h('div', 'pl-i', h('span', 'pl-l', x.label ?? x.title ?? x.name ?? ''), h('span', 'pl-v', fmtValue(x.value ?? x.status ?? '')));
            const lc = LEVEL_COLOR[x.level || levelOf({ value: x.value ?? x.status })];
            if (lc) li.style.setProperty('--lc', lc);
            return li;
          }
          return h('div', 'pl-i', h('span', 'pl-l', fmtValue(x)));
        }));
      } else if (style === 'gauge') {
        const min = v.min ?? (typeof o.min === 'number' ? o.min : 0), max = v.max ?? (typeof o.max === 'number' ? o.max : 100);
        const num = typeof v.value === 'number' ? v.value : parseFloat(v.value);
        const pct = v.progress != null ? v.progress * 100 : Number.isFinite(num) ? ((num - min) / (max - min || 1)) * 100 : 0;
        const dial = h('div', 'g-dial');
        dial.innerHTML = ringSvg(pct);
        dial.appendChild(h('div', 'g-val', fmtValue(v.value ?? Math.round(pct)), h('small', null, unit)));
        box.style.setProperty('--q', c || 'var(--cpu)');
        body = h('div', 'push-gauge', dial, v.sub ? h('div', 'g-sub', v.sub) : null);
      } else {
        body = h('div', 'push-big', h('div', 'pv', fmtValue(v.value), unit ? h('small', null, unit) : null),
          v.sub ? h('div', 'ps', String(v.sub)) : null,
          v.progress != null ? h('div', 'track', h('i')) : null);
        const bar = body.querySelector('.track i');
        if (bar) bar.style.width = Math.max(0, Math.min(100, v.progress * 100)) + '%';
      }
      box.className = box.className.replace(/\bps-\w+/g, '') + ' ps-' + style;
      box.replaceChildren(title, body);
    };
    return { update: render };
  },
};

// MQTT: the connection's state from /api/mqtt/status (only a kind of error: the phone never gets the broker, the user name or a
// topic), the values of the keys it lists, read from the pushed values as a Pushed value widget reads them, and, with its
// control option on (off by default), the actions it lists: buttons, toggles and sliders defined in Settings › General ›
// MQTT › Actions. The phone sends an action's id, and for a slider a number; the topic and the message stay on the computer.
const MQTT_ERR = (kind) => 's.mqtt.err.' + (['dns', 'refused', 'timeout'].includes(kind) ? 'network' : ['tls', 'auth', 'config'].includes(kind) ? kind : 'other');
const MQTT_ARM_MS = 4000;
// the agent's refusals by their code, in the panel's language (the agent's own English words when the code is not known)
const MQTT_REFUSED = {
  'not-allowed': () => tp('This widget may not send this action.'),
  'not-connected': () => tp('MQTT is not connected.'),
  'state-unknown': () => tp('The state of this toggle is not known yet.'),
  rate: () => tp('Too many taps. Try again in a moment.'),
  refused: () => tp('The broker did not take the message.'),
  value: () => t('panel.valueRefused'),
};
// whether a pushed value is on, as the agent reads it for a toggle (Shortcuts.PushIsOn); null while there is none
const mqttOn = (item) => {
  if (!item) return null;
  let d = item.data;
  if (d && typeof d === 'object' && !Array.isArray(d) && 'value' in d) d = d.value;
  if (d === true) return true;
  if (typeof d === 'number') return d !== 0;
  if (typeof d === 'string') return d.length > 0 && !['0', 'false', 'off', 'no'].includes(d.toLowerCase());
  return false;
};
W.mqtt = {
  needs: ['push', 'tick'],
  create(box, { o, page, w }) {
    // the subscriptions allow 32 keys, and a key is what a subscription row names
    const keys = [...new Set(String(o.keys || '').split(',').map((k) => k.trim()).filter(Boolean))].slice(0, 32);
    const actionIds = [...new Set(String(o.actions || '').split(',').map((k) => k.trim()).filter(Boolean))].slice(0, 32);
    let status = null, failed = false, lastKey = '';
    const load = async () => {
      try { status = await api('/mqtt/status'); failed = false; return true; } catch (_) { failed = true; return false; }
    };
    // a failed request wins over an answer kept from before: the agent may be gone, so its last state no longer holds
    // (the values stay: they are the push store's, and the next answer brings the state back)
    const stateText = () => {
      if (failed) return t('w.offline');
      if (!status) return t('w.loading');
      if (status.state === 'connected') return t('s.cd.connected');
      if (status.state === 'connecting') return t('panel.connecting');
      if (status.state === 'error') return t(MQTT_ERR(status.errorKind));
      return tp('Turn on MQTT in Settings › General › MQTT.');
    };
    // the parts that are drawn anew when something changes; the actions are built once and only updated, so a redraw
    // never ends a drag on a slider or forgets a tap waiting for its second
    const title = h('div', 'w-title'), state = h('div', 'mq-state'), body = h('div', 'mq-body'), acts = h('div', 'mq-acts');
    box.append(title, state, body, acts);

    // ---- actions: only with the widget's control option on, and only those the agent sent for it (cfg.mqttActions)
    let armed = null, armTimer = 0, actsKey = null;
    const busy = new Set(), parts = new Map();
    const disarm = () => { clearTimeout(armTimer); armed = null; refresh(); };
    const arm = (id) => { clearTimeout(armTimer); armed = id; armTimer = setTimeout(disarm, MQTT_ARM_MS); refresh(); };
    const send = async (a, value) => {
      haptic();
      clearTimeout(armTimer); armed = null;
      busy.add(a.id); refresh();
      try {
        // the agent checks this widget (and this phone's pages), not any other one that lists the action
        const q = '?widget=' + encodeURIComponent(`${page.id}/${w.id}`) + (value == null ? '' : '&value=' + encodeURIComponent(String(+(+value).toFixed(12))));
        const r = await fetch(`${API}/mqtt/action/${encodeURIComponent(a.id)}${q}`, { method: 'POST', cache: 'no-store', headers: PANEL_HEADERS });
        if (!r.ok) { const j = await r.json().catch(() => ({})); toast(MQTT_REFUSED[j.code]?.() || j.error || tp('Could not send it'), 'err'); }
      } catch (_) { toast(t('panel.pcNoAnswer'), 'err'); }
      busy.delete(a.id); refresh();
    };
    // a tap that may need a second one: "ask first" (on by default) arms the action, and a second tap within 4 s sends it
    const tap = (a, value) => { if (busy.has(a.id)) return; if (a.askFirst !== false && armed !== a.id) { arm(a.id); return; } send(a, value); };
    const build = (defs) => {
      parts.clear();
      acts.replaceChildren(...defs.map((a) => {
        if (a.kind === 'slider') {
          const r = a.range || { min: 0, max: 100, step: 1 };
          // as many decimals as the lowest value or the step has: a 0.01 step shows 0.04, not 0, and a 0.25 minimum with a
          // 0.5 step shows 1.25, not 1.3 (what is shown is what is sent)
          const decimalsOf = (x) => Math.min(6, (String(x).split('.')[1] || '').length);
          const decimals = Math.max(decimalsOf(r.min), decimalsOf(r.step));
          const shown = (x) => x.toFixed(decimals);
          const input = h('input', 'mq-range');
          Object.assign(input, { type: 'range', min: r.min, max: r.max, step: r.step });
          input.setAttribute('aria-label', a.name);
          const val = h('b', 'mq-sv'), go = h('button', 'mq-go', tpv('Send {value}', { value: shown(r.min) }));
          go.setAttribute('aria-label', go.textContent);
          const row = h('div', 'mq-slider', h('span', 'mq-an', a.name), input, val, go);
          const p = { row, input, val, go, dragging: false, pending: null, shown };
          input.addEventListener('pointerdown', () => { p.dragging = true; });
          // a tap that does not move the thumb fires no change: the slider follows its state again when the finger lifts
          for (const end of ['pointerup', 'pointercancel']) input.addEventListener(end, () => { p.dragging = false; });
          input.addEventListener('input', () => { val.textContent = shown(+input.value); });
          input.addEventListener('change', () => {
            p.dragging = false;
            if (a.askFirst !== false) { p.pending = +input.value; arm(a.id); } else send(a, +input.value);
          });
          go.addEventListener('click', () => { if (armed === a.id && p.pending != null) send(a, p.pending); });
          parts.set(a.id, p);
          return row;
        }
        const btn = h('button', 'mq-btn ' + (a.kind === 'toggle' ? 'toggle' : 'button'), h('span', 'mq-an', a.name), h('span', 'mq-as'));
        btn.addEventListener('click', () => tap(a));
        parts.set(a.id, { row: btn });
        return btn;
      }));
    };
    const refresh = () => {
      const all = o.control === true && Array.isArray(cfg?.mqttActions) ? cfg.mqttActions : [];
      const byId = new Map(all.map((a) => [a.id, a]));
      const defs = actionIds.map((id) => byId.get(id)).filter(Boolean);
      const key = JSON.stringify(defs);
      if (key !== actsKey) { actsKey = key; build(defs); }
      acts.hidden = !defs.length;
      for (const a of defs) {
        const p = parts.get(a.id);
        const item = a.stateKey && Object.prototype.hasOwnProperty.call(D.push, a.stateKey) ? D.push[a.stateKey] : null;
        p.row.classList.toggle('armed', armed === a.id);
        p.row.classList.toggle('busy', busy.has(a.id));
        if (a.kind === 'slider') {
          // the stored value shows where the slider stands, unless a finger is on it or a value waits to be sent
          const num = item ? +pushView(item).value : NaN;
          if (!p.dragging && armed !== a.id && Number.isFinite(num)) p.input.value = num;
          if (armed !== a.id) p.pending = null;
          p.val.textContent = p.shown(+p.input.value);
          p.go.hidden = armed !== a.id;
          p.go.textContent = tpv('Send {value}', { value: p.shown(p.pending ?? +p.input.value) });
          continue;
        }
        const on = a.kind === 'toggle' ? mqttOn(item) : null;
        p.row.classList.toggle('on', on === true);
        p.row.querySelector('.mq-as').textContent = armed === a.id ? tp('Tap again to send') : a.kind === 'toggle' ? (on == null ? '—' : fmtValue(on)) : '';
      }
    };

    const render = () => {
      refresh();
      const items = keys.map((k) => [k, Object.prototype.hasOwnProperty.call(D.push, k) ? D.push[k] : null]); // not Object.prototype for "__proto__"
      const at = status?.lastMessageAt;
      const key = JSON.stringify([status, failed, at ? ago(at) : '', items.map(([k, it]) => [k, it ? [it.at, ago(it.at)] : null]), box.clientHeight]);
      if (key === lastKey) return;
      lastKey = key;
      const rows = items.map(([k, it]) => {
        if (!it) return h('div', 'mq-row none', h('span', 'mq-k', k), h('span', 'mq-v', t('w.noDataYet')), h('span', 'mq-age'));
        const v = pushView(it), unit = v.unit ?? '';
        const row = h('div', 'mq-row', h('span', 'mq-k', v.title || k), h('b', 'mq-v', String(v.value === undefined && Array.isArray(v.items) ? v.items.map((x) => (x && typeof x === 'object' ? JSON.stringify(x) : fmtValue(x))).join(', ') : fmtValue(v.value)).slice(0, 200), unit ? h('small', null, unit) : null), h('span', 'mq-age', ago(it.at)));
        const c = v.color || LEVEL_COLOR[levelOf(v)];
        if (c) row.style.setProperty('--c', c);
        return row;
      });
      title.replaceChildren(o.title || 'MQTT', h('span', 'w-sub mq-last', tp('Last message') + ' ' + (at ? ago(at) : '—')));
      state.className = 'mq-state ' + (failed ? 'error' : status ? status.state : 'connecting');
      state.replaceChildren(h('span', 'mq-dot'), h('span', 'mq-text', stateText()));
      // the list is drawn anew: a list scrolled down to later keys stays where it was
      const top = body.querySelector('.mq-list')?.scrollTop || 0;
      body.replaceChildren(...(rows.length ? [h('div', 'mq-list', ...rows)] : []));
      const list = body.querySelector('.mq-list');
      if (list) list.scrollTop = top;
    };
    const tick = every(5000, async () => { const ok = await load(); render(); return ok; }, 15_000);
    return { update: () => { tick(); render(); }, destroy() { clearTimeout(armTimer); } };
  },
};

W.inbox = {
  needs: ['notes', 'tick'],
  create(box) {
    const list = h('div', 'inbox');
    const clear = h('button', 'mini-btn', tp('Clear'));
    clear.addEventListener('click', () => { haptic(); D.notes = []; store.set('notes', []); emit('notes'); });
    box.append(h('div', 'w-title', en('Notifications'), clear), list);
    let shown = '';
    return {
      update(kind) {
        const key = D.notes.length + ':' + (D.notes[0]?.at || 0) + ':' + Math.floor(Date.now() / 60000);
        if (key === shown && kind === 'tick') return;
        shown = key;
        list.replaceChildren(...(D.notes.length ? D.notes.map((n) => {
          const e = h('div', 'ib-i', h('div', 'ib-h', h('b', null, n.title || n.text), h('span', null, ago(n.at))), n.title && n.text ? h('div', 'ib-t', n.text) : null);
          e.style.setProperty('--lc', LEVEL_COLOR[n.level] || 'var(--dim)');
          return e;
        }) : [h('div', 'empty', t('w.notifyEmpty'))]));
      },
    };
  },
};
