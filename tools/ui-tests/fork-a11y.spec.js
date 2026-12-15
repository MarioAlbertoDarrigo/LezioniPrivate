// Fork UX/UI v1.2 & accessibility verification suite (specifica-ux-ui-v1.md §11).
const { test, expect } = require('@playwright/test');
const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..', '..');
const AGENT_DIR = path.join(ROOT, 'agent', 'PhoneBox.Agent');
const WWW_DIR = path.join(ROOT, 'android', 'app', 'src', 'main', 'assets', 'www');

function parseJsonc(filePath) {
  const raw = fs.readFileSync(filePath, 'utf8');
  const withoutComments = raw
    .replace(/^\s*\/\/.*$/gm, '')
    .replace(/,(\s*[}\]])/g, '$1');
  return JSON.parse(withoutComments);
}

test('index.html loads fork.css as the last stylesheet and loads locale-zz-fork.js', async ({ page }) => {
  await page.goto('/panel/');
  const sheets = await page.evaluate(() =>
    [...document.querySelectorAll('link[rel="stylesheet"]')].map((el) => el.getAttribute('href'))
  );
  expect(sheets.length).toBeGreaterThan(1);
  expect(sheets[sheets.length - 1]).toBe('fork.css');

  const scripts = await page.evaluate(() =>
    [...document.querySelectorAll('script[src]')].map((el) => el.getAttribute('src'))
  );
  expect(scripts).toContain('locale-zz-fork.js');
});

test('--dim token meets WCAG AA contrast (>= 4.5:1) on background, card and card-hi across themes', async ({ page }) => {
  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();

  const results = await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    const parseColor = (str) => {
      if (!str) return null;
      const s = str.trim();
      if (s.startsWith('#')) {
        const hex = s.slice(1);
        if (hex.length === 3) {
          return {
            r: parseInt(hex[0] + hex[0], 16),
            g: parseInt(hex[1] + hex[1], 16),
            b: parseInt(hex[2] + hex[2], 16),
            a: 1,
          };
        }
        return {
          r: parseInt(hex.slice(0, 2), 16),
          g: parseInt(hex.slice(2, 4), 16),
          b: parseInt(hex.slice(4, 6), 16),
          a: 1,
        };
      }
      const m = s.match(/rgba?\(([^)]+)\)/);
      if (m) {
        const [r, g, b, a = 1] = m[1].split(/[ ,/]+/).filter(Boolean).map(Number);
        return { r, g, b, a };
      }
      return null;
    };
    const over = (top, under) => ({
      r: top.r * top.a + under.r * (1 - top.a),
      g: top.g * top.a + under.g * (1 - top.a),
      b: top.b * top.a + under.b * (1 - top.a),
      a: 1,
    });
    const lum = ({ r, g, b }) => {
      const f = (v) => {
        v /= 255;
        return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4;
      };
      return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b);
    };
    const contrast = (c1, c2) => {
      const l1 = lum(c1), l2 = lum(c2);
      return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
    };

    const probe = document.createElement('div');
    probe.style.cssText = 'color: var(--dim); background-color: var(--bg);';
    const cardProbe = document.createElement('div');
    cardProbe.style.cssText = 'background-color: var(--card);';
    const cardHiProbe = document.createElement('div');
    cardHiProbe.style.cssText = 'background-color: var(--card-hi);';
    document.body.append(probe, cardProbe, cardHiProbe);

    const themes = ['default', 'amoled', 'warm', 'midnight', 'graphite', 'white'];
    const out = [];
    for (const theme of themes) {
      main.cfg.display = { ...(main.cfg.display || {}), theme };
      main.applyDisplay();
      const dim = parseColor(getComputedStyle(probe).color);
      const bg = parseColor(getComputedStyle(probe).backgroundColor);
      const cardRaw = parseColor(getComputedStyle(cardProbe).backgroundColor);
      const cardHiRaw = parseColor(getComputedStyle(cardHiProbe).backgroundColor);
      const card = cardRaw ? over(cardRaw, bg) : bg;
      const cardHi = cardHiRaw ? over(cardHiRaw, bg) : bg;
      out.push({
        theme,
        onBg: Number(contrast(dim, bg).toFixed(2)),
        onCard: Number(contrast(dim, card).toFixed(2)),
        onCardHi: Number(contrast(dim, cardHi).toFixed(2)),
      });
    }
    probe.remove();
    cardProbe.remove();
    cardHiProbe.remove();
    return out;
  });

  for (const r of results) {
    expect(r.onBg, `${r.theme} --dim on --bg`).toBeGreaterThanOrEqual(4.5);
    expect(r.onCard, `${r.theme} --dim on --card`).toBeGreaterThanOrEqual(4.5);
    expect(r.onCardHi, `${r.theme} --dim on --card-hi`).toBeGreaterThanOrEqual(4.5);
  }
});

test('all visible widget text on the default fork pages has computed font-size >= 12px', async ({ page }) => {
  const defaultCfg = parseJsonc(path.join(AGENT_DIR, 'config.default.macos.json'));
  const templates = JSON.parse(fs.readFileSync(path.join(AGENT_DIR, 'templates.json'), 'utf8'));
  const byId = Object.fromEntries(templates.map((t) => [t.id, t]));
  const enabledTemplates = defaultCfg.pages.filter((p) => p.enabled !== false).map((p) => p.template);

  await page.addInitScript(({ pages, shortcuts }) => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { idleReturnSec: 0, theme: 'default' },
      pages,
      shortcuts,
    }));
  }, {
    pages: enabledTemplates.map((id) => ({
      id,
      title: byId[id].title,
      icon: byId[id].icon,
      enabled: true,
      widgets: byId[id].widgets.map((w, i) => ({ id: `${id}-${w.type}-${i}`, ...w })),
    })),
    shortcuts: defaultCfg.shortcuts,
  });

  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();

  const pageCount = enabledTemplates.length;
  const tooSmall = [];

  for (let i = 0; i < pageCount; i++) {
    await page.evaluate(async (idx) => {
      const main = await import('/panel/main.js');
      main.goPage(idx, true);
    }, i);
    await page.waitForTimeout(200);

    const smallOnPage = await page.evaluate((pageIdx) => {
      const activePage = document.querySelectorAll('#pager > .page')[pageIdx];
      if (!activePage) return [];
      const bad = [];
      const walker = document.createTreeWalker(activePage, NodeFilter.SHOW_TEXT);
      const seen = new Set();
      for (let n = walker.nextNode(); n; n = walker.nextNode()) {
        if (!n.textContent || !n.textContent.trim()) continue;
        const el = n.parentElement;
        if (!el || seen.has(el)) continue;
        seen.add(el);
        if (el.closest('svg, canvas, [aria-hidden="true"], [hidden], .sr-only')) continue;
        const cs = getComputedStyle(el);
        if (cs.display === 'none' || cs.visibility === 'hidden' || parseFloat(cs.opacity) === 0) continue;
        const rect = el.getBoundingClientRect();
        if (rect.width === 0 || rect.height === 0) continue;
        const size = parseFloat(cs.fontSize);
        if (size < 11.95) {
          bad.push(`${el.tagName.toLowerCase()}.${el.className}: ${size}px ("${n.textContent.trim().slice(0, 20)}")`);
        }
      }
      return bad;
    }, i);
    tooSmall.push(...smallOnPage);
  }

  expect(tooSmall).toEqual([]);
});

test('interactive controls show a visible focus ring on :focus-visible and every button in the DOM has a non-empty accessible name', async ({ page }) => {
  const widgets = JSON.parse(fs.readFileSync(path.join(AGENT_DIR, 'widgets.json'), 'utf8'));
  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();

  // Check accessible name for EVERY <button> and [role="button"] in the entire DOM (including hidden overlays and across all catalog widgets)
  const unnamedButtons = await page.evaluate(async (catalogWidgets) => {
    const main = await import('/panel/main.js');
    const { W } = await import('/panel/registry.js');
    const computeName = (el) => {
      const al = (el.getAttribute('aria-label') || '').trim();
      if (al) return al;
      const alb = (el.getAttribute('aria-labelledby') || '').trim();
      if (alb) {
        const refText = alb.split(/\s+/).map((id) => document.getElementById(id)?.textContent || '').join(' ').trim();
        if (refText) return refText;
      }
      const clone = el.cloneNode(true);
      clone.querySelectorAll('[aria-hidden="true"], script, style').forEach((n) => n.remove());
      const txt = (clone.textContent || '').trim();
      if (txt) return txt;
      const title = (el.getAttribute('title') || '').trim();
      if (title) return title;
      return '';
    };

    const bad = [];
    for (const btn of document.querySelectorAll('button, [role="button"]')) {
      if (!computeName(btn)) {
        bad.push(`panel-dom:${btn.id || btn.className || btn.tagName}:${btn.outerHTML.slice(0, 100)}`);
      }
    }

    // Also mount all catalog widgets across pages and verify 0 unnamed buttons both on creation and after update
    const chunks = [];
    for (let i = 0; i < catalogWidgets.length; i += 4) {
      chunks.push({
        id: `audit-${i}`,
        title: `Audit ${i}`,
        enabled: true,
        widgets: catalogWidgets.slice(i, i + 4).map((w, j) => ({
          id: `audit-${w.type}`,
          type: w.type,
          x: (j % 2) * 6,
          y: Math.floor(j / 2) * 3,
          w: 6,
          h: 3,
          options: {},
        })),
      });
    }
    const prevPages = main.cfg.pages;
    main.cfg.pages = chunks;
    main.buildLayout();
    for (const btn of document.querySelectorAll('button, [role="button"]')) {
      if (!computeName(btn)) {
        bad.push(`all-widgets:${btn.closest('.w')?.className || 'root'}:${btn.id || btn.className}:${btn.outerHTML.slice(0, 100)}`);
      }
    }
    main.cfg.pages = prevPages;
    main.buildLayout();
    return bad;
  }, widgets);
  expect(unnamedButtons).toEqual([]);

  // Check :focus-visible outline on media button, slider and shortcut key
  const playBtn = page.locator('.w-media button[data-media="playpause"]').first();
  await playBtn.focus();
  await page.keyboard.press('Tab');
  const focusedOutline = await page.evaluate(() => {
    const el = document.activeElement;
    if (!el) return null;
    const cs = getComputedStyle(el);
    return { tag: el.tagName, outlineStyle: cs.outlineStyle, outlineWidth: parseFloat(cs.outlineWidth) };
  });
  expect(focusedOutline).not.toBeNull();
  expect(focusedOutline.outlineStyle).not.toBe('none');
  expect(focusedOutline.outlineWidth).toBeGreaterThanOrEqual(2);
});

test('primary touch targets (media controls, pomodoro, volume, shortcuts, process end, mini-btn hit area) are >= 48x48 px', async ({ page }) => {
  await page.setViewportSize({ width: 780, height: 360 });
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { idleReturnSec: 0 },
      shortcuts: [
        { id: 't1', label: 'Terminal', icon: '⌨️', color: '#4b5563', cmd: 'demo' },
        { id: 't2', label: 'Browser', icon: '🌐', color: '#0ea5e9', cmd: 'demo' },
      ],
      pages: [{
        id: 'targets',
        title: 'Targets',
        enabled: true,
        widgets: [
          { id: 'm', type: 'media', x: 0, y: 0, w: 6, h: 4, options: {} },
          { id: 'p', type: 'pomodoro', x: 6, y: 0, w: 3, h: 4, options: {} },
          { id: 'v', type: 'volume', x: 9, y: 0, w: 3, h: 4, options: {} },
          { id: 's', type: 'shortcuts', x: 0, y: 4, w: 6, h: 2, options: { columns: 2 } },
          { id: 'pr', type: 'processes', x: 6, y: 4, w: 6, h: 2, options: {} },
        ],
      }],
    }));
  });

  await page.goto('/panel/');
  await expect(page.locator('.w-media')).toBeVisible();

  const selectors = [
    '.w-media [data-media="prev"]',
    '.w-media [data-media="playpause"]',
    '.w-media [data-media="next"]',
    '.w-media .mute',
    '.w-pomodoro .pb',
    '.w-volume .pb',
    '.w-shortcuts .key',
  ];

  for (const sel of selectors) {
    const count = await page.locator(sel).count();
    expect(count, `selector ${sel} should exist`).toBeGreaterThan(0);
    for (let i = 0; i < count; i++) {
      const hit = await page.locator(sel).nth(i).evaluate((el) => {
        const r = el.getBoundingClientRect();
        const after = getComputedStyle(el, '::after');
        const hasAfter = after.content && after.content !== 'none' && after.content !== 'normal';
        const parseInset = (v) => { const n = parseFloat(v); return Number.isFinite(n) && n < 0 ? n : 0; };
        const top = hasAfter ? parseInset(after.top) : 0;
        const bottom = hasAfter ? parseInset(after.bottom) : 0;
        const left = hasAfter ? parseInset(after.left) : 0;
        const right = hasAfter ? parseInset(after.right) : 0;
        return { width: r.width - left - right, height: r.height - top - bottom };
      });
      expect(hit.width, `${sel}[${i}] effective width`).toBeGreaterThanOrEqual(48);
      expect(hit.height, `${sel}[${i}] effective height`).toBeGreaterThanOrEqual(48);
    }
  }

  // Verify .mini-btn ::after hit area expansion makes effective touch target >= 48px
  const miniBtnHit = await page.evaluate(() => {
    const btn = document.createElement('button');
    btn.className = 'mini-btn';
    btn.textContent = 'Clear';
    document.body.appendChild(btn);
    const r = btn.getBoundingClientRect();
    const after = getComputedStyle(btn, '::after');
    const top = parseFloat(after.top) || 0;
    const bottom = parseFloat(after.bottom) || 0;
    const left = parseFloat(after.left) || 0;
    const right = parseFloat(after.right) || 0;
    const hitW = r.width - left - right;
    const hitH = r.height - top - bottom;
    btn.remove();
    return { hitW, hitH, content: after.content };
  });
  expect(miniBtnHit.hitW).toBeGreaterThanOrEqual(48);
  expect(miniBtnHit.hitH).toBeGreaterThanOrEqual(48);

  // Also verify narrow media widget (<= 280px wide) keeps >= 48x48 px effective hit areas on visible controls via ::after
  const narrowMediaHits = await page.evaluate(() => {
    const media = document.querySelector('.w-media');
    const prevStyle = media.style.cssText;
    media.style.width = '265px';
    const controls = [...media.querySelectorAll('.ic')].filter((el) => {
      if (el.closest('[hidden]')) return false;
      const cs = getComputedStyle(el);
      if (cs.display === 'none' || cs.visibility === 'hidden') return false;
      const r = el.getBoundingClientRect();
      return r.width > 0 && r.height > 0;
    }).map((el) => {
      const r = el.getBoundingClientRect();
      const after = getComputedStyle(el, '::after');
      const hasAfter = after.content && after.content !== 'none' && after.content !== 'normal';
      const parseInset = (v) => { const n = parseFloat(v); return Number.isFinite(n) && n < 0 ? n : 0; };
      const top = hasAfter ? parseInset(after.top) : 0;
      const bottom = hasAfter ? parseInset(after.bottom) : 0;
      const left = hasAfter ? parseInset(after.left) : 0;
      const right = hasAfter ? parseInset(after.right) : 0;
      return { w: r.width - left - right, h: r.height - top - bottom };
    });
    media.style.cssText = prevStyle;
    return controls;
  });
  expect(narrowMediaHits.length).toBeGreaterThanOrEqual(4);
  for (const hit of narrowMediaHits) {
    expect(hit.w).toBeGreaterThanOrEqual(48);
    expect(hit.h).toBeGreaterThanOrEqual(48);
  }
});

test('media widget aria-label attributes are translated in Italian and English via locale-zz-fork.js', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { language: 'it', idleReturnSec: 0 },
      pages: [{ id: 'home', title: 'Home', enabled: true, widgets: [{ id: 'm', type: 'media', x: 0, y: 0, w: 6, h: 4 }] }],
    }));
  });

  await page.goto('/panel/');
  const media = page.locator('.w-media');
  await expect(media).toBeVisible();

  await expect(media.locator('[data-media="prev"]')).toHaveAttribute('aria-label', 'Precedente');
  await expect(media.locator('[data-media="playpause"]')).toHaveAttribute('aria-label', 'Riproduci/Pausa');
  await expect(media.locator('[data-media="next"]')).toHaveAttribute('aria-label', 'Successivo');
  await expect(media.locator('.mute')).toHaveAttribute('aria-label', 'Silenzia');
  await expect(media.locator('.bar[role="slider"]')).toHaveAttribute('aria-label', 'Posizione');

  // Switching language to English updates data-i18n-aria labels
  await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    main.cfg.display.language = 'en';
    main.applyDisplay();
  });

  await expect(media.locator('[data-media="prev"]')).toHaveAttribute('aria-label', 'Previous');
  await expect(media.locator('[data-media="playpause"]')).toHaveAttribute('aria-label', 'Play/Pause');
  await expect(media.locator('[data-media="next"]')).toHaveAttribute('aria-label', 'Next');
  await expect(media.locator('.mute')).toHaveAttribute('aria-label', 'Mute');
  await expect(media.locator('.bar[role="slider"]')).toHaveAttribute('aria-label', 'Position');
});

test('locale-zz-fork.js has valid translations in all 25 languages without foreign-script corruption', async ({ page }) => {
  await page.goto('/panel/');
  const issues = await page.evaluate(() => {
    const I18n = window.PhoneBoxI18n;
    const keys = [
      'w.pomodoro',
      'w.counter',
      'w.stopwatch',
      'w.volume',
      'w.timer',
      'w.a.reset',
      'w.a.running',
      'w.mediaPrev',
      'w.mediaPlayPause',
      'w.mediaNext',
      'w.mediaMute',
      'w.mediaPosition',
      'w.shortcutOutcomeOk',
      'w.shortcutOutcomeErr',
      's.display.systemFontScale',
      's.display.systemFontScaleHint',
      's.display.oldPhonePreset',
      's.display.oldPhonePresetHint',
    ];
    const hangul = /[\uac00-\ud7af\u1100-\u11ff]/;
    const cyrillic = /[\u0400-\u04ff]/;
    const greek = /[\u0370-\u03ff]/;
    const arabic = /[\u0600-\u06ff]/;
    const devanagari = /[\u0900-\u097f]/;
    const thai = /[\u0e00-\u0e7f]/;
    const cjk = /[\u4e00-\u9fff\u3040-\u30ff]/;

    const problems = [];
    for (const { code } of I18n.LANGUAGES) {
      const dict = I18n.STRINGS[code] || {};
      for (const k of keys) {
        const val = dict[k];
        if (typeof val !== 'string' || !val.trim()) {
          problems.push(`${code}:${k} missing`);
          continue;
        }
        if (code !== 'ko' && hangul.test(val)) problems.push(`${code}:${k} contains Hangul: ${val}`);
        if (code !== 'ru' && code !== 'uk' && cyrillic.test(val)) problems.push(`${code}:${k} contains Cyrillic: ${val}`);
        if (code !== 'el' && greek.test(val)) problems.push(`${code}:${k} contains Greek: ${val}`);
        if (code !== 'ar' && code !== 'fa' && arabic.test(val)) problems.push(`${code}:${k} contains Arabic: ${val}`);
        if (code !== 'hi' && devanagari.test(val)) problems.push(`${code}:${k} contains Devanagari: ${val}`);
        if (code !== 'th' && thai.test(val)) problems.push(`${code}:${k} contains Thai: ${val}`);
        if (!['zh', 'zh-Hant', 'ja'].includes(code) && cjk.test(val)) problems.push(`${code}:${k} contains CJK: ${val}`);
      }
      const panelDict = I18n.PANEL?.[code] || {};
      if (code === 'de' && panelDict.Reset !== 'Zurücksetzen') {
        problems.push(`de:PANEL.Reset expected "Zurücksetzen", got "${panelDict.Reset}"`);
      }
      if (code === 'fr' && panelDict.Reset !== 'Réinitialiser') {
        problems.push(`fr:PANEL.Reset expected "Réinitialiser", got "${panelDict.Reset}"`);
      }
      if (code === 'cs') {
        if (dict['w.a.lap'] !== 'Kolo') problems.push(`cs:w.a.lap expected "Kolo", got "${dict['w.a.lap']}"`);
        if (dict['w.a.restart'] !== 'Restartovat') problems.push(`cs:w.a.restart expected "Restartovat", got "${dict['w.a.restart']}"`);
        if (dict['w.focus'] !== 'Soustředění') problems.push(`cs:w.focus expected "Soustředění", got "${dict['w.focus']}"`);
        if (dict['w.break'] !== 'Přestávka') problems.push(`cs:w.break expected "Přestávka", got "${dict['w.break']}"`);
      }
      if (code === 'id' && dict['w.a.lap'] !== 'Putaran') {
        problems.push(`id:w.a.lap expected "Putaran", got "${dict['w.a.lap']}"`);
      }
      if (code !== 'en' && (!panelDict.Pomodoro || /^w\./.test(panelDict.Pomodoro))) {
        problems.push(`${code}:PANEL.Pomodoro invalid: "${panelDict.Pomodoro}"`);
      }
    }
    return problems;
  });
  expect(issues).toEqual([]);
});

test('Process Manager End button keeps button semantics, announces armed state via live region, and only posts kill on second tap', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { language: 'it', idleReturnSec: 0 },
      pages: [{ id: 'procs', title: 'Processes', enabled: true, widgets: [{ id: 'p', type: 'processes', x: 0, y: 0, w: 12, h: 6 }] }],
    }));
  });

  await page.goto('/panel/');
  const firstProc = page.locator('.w-processes .proc').first();
  await expect(firstProc).toBeVisible();

  await page.evaluate(() => {
    window.__killCalls = [];
    const origFetch = window.fetch;
    window.fetch = (input, init) => {
      const url = typeof input === 'string' ? input : input.url;
      if (url.includes('/procs/kill')) window.__killCalls.push(url);
      return origFetch(input, init);
    };
  });

  await firstProc.click();
  const sheet = page.locator('#pSheet');
  await expect(sheet).toBeVisible();

  const endBtn = sheet.locator('#psList .pi .ps-btn.danger:not([disabled])').first();
  const armStatus = page.locator('#armStatus');
  await expect(endBtn).toBeVisible();
  await expect(armStatus).toHaveAttribute('role', 'status');
  await expect(armStatus).toHaveAttribute('aria-live', 'polite');

  // First tap: arms the button via ?arm=true, keeps button semantics (no role="status" on button), announces in #armStatus, and sends NO actual kill execution without lease
  await endBtn.click();
  await expect(endBtn).toHaveClass(/\barmed\b/);
  expect(await endBtn.getAttribute('role')).toBeNull();
  await expect(endBtn).toHaveAttribute('aria-label', 'Conferma');
  await expect(endBtn).toHaveText('Conferma');
  await expect(armStatus).toHaveText('Conferma');
  const callsAfterArm = await page.evaluate(() => window.__killCalls);
  expect(callsAfterArm.length).toBe(1);
  expect(callsAfterArm[0]).toContain('arm=true');

  const endBox = await endBtn.boundingBox();
  expect(endBox.width).toBeGreaterThanOrEqual(48);
  expect(endBox.height).toBeGreaterThanOrEqual(48);

  // Second tap within 3.5s: consumes lease to execute kill action and clears announcement
  await endBtn.click();
  await expect.poll(() => page.evaluate(() => window.__killCalls.length)).toBe(2);
  const callsAfterConfirm = await page.evaluate(() => window.__killCalls);
  expect(callsAfterConfirm[1]).toContain('lease=');
  await expect(armStatus).toHaveText('');
});

test('default config files enable home, system, procs, deck, music, focus, disable ai and work, and keep interactive widgets >= 2 cells wide', async () => {
  const files = ['config.default.json', 'config.default.linux.json', 'config.default.macos.json'];
  const templates = JSON.parse(fs.readFileSync(path.join(AGENT_DIR, 'templates.json'), 'utf8'));
  const widgets = JSON.parse(fs.readFileSync(path.join(AGENT_DIR, 'widgets.json'), 'utf8'));

  for (const name of files) {
    const cfg = parseJsonc(path.join(AGENT_DIR, name));
    const enabled = cfg.pages.filter((p) => p.enabled !== false).map((p) => p.template);
    const allTemplates = cfg.pages.map((p) => p.template);

    expect(enabled, `${name} enabled pages`).toEqual(['home', 'system', 'procs', 'deck', 'music', 'focus']);
    expect(allTemplates, `${name} omits ai`).not.toContain('ai');
    expect(allTemplates, `${name} omits work`).not.toContain('work');
  }

  // Every widget on every template has w >= 2 (no 1x1 compressed interactive widgets)
  const narrowTemplateWidgets = templates.flatMap((tpl) =>
    (tpl.widgets || []).filter((w) => w.w < 2).map((w) => `${tpl.id}:${w.type}(${w.w}x${w.h})`)
  );
  expect(narrowTemplateWidgets).toEqual([]);

  // Primary interactive catalog widgets (media, volume, shortcuts, pomodoro, processes, topprocs, pcswitch) have minW >= 2
  const primaryInteractive = ['media', 'volume', 'shortcuts', 'pomodoro', 'processes', 'topprocs', 'pcswitch'];
  for (const type of primaryInteractive) {
    const entry = widgets.find((w) => w.type === type);
    expect(entry, `catalog entry ${type}`).toBeTruthy();
    expect(entry.minW, `${type} minW`).toBeGreaterThanOrEqual(2);
  }
});

test('old phone preset configures Flat surface, noShadows, widgetFill 100, zero blur, and amoled/graphite theme', async ({ page }) => {
  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();

  const applied = await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    const ap = window.PhoneBoxAppearance;
    main.cfg.display = ap.applyOldPhonePreset({
      ...(main.cfg.display || {}),
      wallpaper: { dim: 45, blur: 12 },
    }, 'amoled');
    main.applyDisplay();
    main.buildLayout();
    const firstCard = document.querySelector('.w.card');
    return {
      display: main.cfg.display,
      bodyTheme: document.body.dataset.theme,
      noShadowsClass: document.body.classList.contains('no-shadows'),
      tileFill: document.body.style.getPropertyValue('--global-tile-fill'),
      widgetSurface: firstCard?.dataset.widgetSurface,
      widgetBorder: firstCard?.dataset.widgetBorder,
      widgetShadow: firstCard?.dataset.widgetShadow,
    };
  });

  expect(applied.display.theme).toBe('amoled');
  expect(applied.display.noShadows).toBe(true);
  expect(applied.display.widgetFill).toBe(100);
  expect(applied.display.wallpaper.blur).toBe(0);
  expect(applied.display.appearance.style).toBe('flat');
  expect(applied.display.appearance.border).toBe(false);
  expect(applied.display.appearance.shadow).toBe(false);
  expect(applied.bodyTheme).toBe('amoled');
  expect(applied.noShadowsClass).toBe(true);
  expect(applied.tileFill).toBe('1');
  expect(applied.widgetSurface).toBe('flat');
  expect(applied.widgetBorder).toBe('false');
  expect(applied.widgetShadow).toBe('false');
});

test('shortcut keys show non-color outcome indicators (✓ / ✗ and data-outcome) and screen-reader localized outcome text across all 25 languages', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { language: 'it', idleReturnSec: 0 },
      shortcuts: [
        { id: 'ok-key', label: 'Terminal', icon: '⌨️', color: '#4b5563', cmd: 'demo' },
        { id: 'err-key', label: 'Failing', icon: '⚠️', color: '#ef4444', cmd: 'demo' },
      ],
      pages: [{
        id: 'deck',
        title: 'Deck',
        enabled: true,
        widgets: [{ id: 's', type: 'shortcuts', x: 0, y: 0, w: 6, h: 3, options: { columns: 2 } }],
      }],
    }));
  });

  await page.goto('/panel/');
  const okKey = page.locator('.key[data-id="ok-key"]');
  const errKey = page.locator('.key[data-id="err-key"]');
  await expect(okKey).toBeVisible();

  await page.evaluate(() => {
    const origFetch = window.fetch;
    window.fetch = (input, init) => {
      const url = typeof input === 'string' ? input : input.url;
      if (url.includes('/run/err-key')) return Promise.reject(new Error('failed'));
      return origFetch(input, init);
    };
  });

  await okKey.click();
  await expect(okKey).toHaveClass(/\bok\b/);
  await expect(okKey).toHaveAttribute('data-outcome', 'ok');
  await expect(okKey).toHaveAttribute('aria-label', 'Terminal · Riuscito');
  await expect(okKey.locator('.sr-only.k-outcome-sr')).toContainText('Riuscito');
  const okContent = await okKey.evaluate((el) => getComputedStyle(el, '::after').content);
  expect(okContent).toContain('✓');

  await errKey.click();
  await expect(errKey).toHaveClass(/\berr\b/);
  await expect(errKey).toHaveAttribute('data-outcome', 'err');
  await expect(errKey).toHaveAttribute('aria-label', 'Failing · Errore');
  await expect(errKey.locator('.sr-only.k-outcome-sr')).toContainText('Errore');
  const errContent = await errKey.evaluate((el) => getComputedStyle(el, '::after').content);
  expect(errContent).toContain('✗');

  // Verify all 25 languages produce localized screen-reader outcome labels when triggered
  const allLangOutcomes = await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    const I18n = window.PhoneBoxI18n;
    const missing = [];
    for (const { code } of I18n.LANGUAGES) {
      const dict = I18n.STRINGS[code] || {};
      const okStr = dict['w.shortcutOutcomeOk'];
      const errStr = dict['w.shortcutOutcomeErr'];
      if (!okStr || !errStr) {
        missing.push(`${code}: ok=${okStr} err=${errStr}`);
        continue;
      }
      main.cfg.display.language = code;
      main.applyDisplay();
      const btn = document.querySelector('.key[data-id="ok-key"]');
      await main.runShortcut(btn, 'ok-key');
      const ariaOk = btn.getAttribute('aria-label') || '';
      const srOk = btn.querySelector('.k-outcome-sr')?.textContent || '';
      if (!ariaOk.includes(okStr) || !srOk.includes(okStr)) {
        missing.push(`${code}: ok not announced (${ariaOk} / ${srOk})`);
      }
    }
    return missing;
  });
  expect(allLangOutcomes).toEqual([]);
});

test('chart and stat canvases expose role="img" and descriptive aria-label with current metric values', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { idleReturnSec: 0 },
      pages: [{
        id: 'sys',
        title: 'System',
        enabled: true,
        widgets: [
          { id: 'st', type: 'stat', x: 0, y: 0, w: 3, h: 2, options: { metric: 'cpu' } },
          { id: 'ch1', type: 'chart', x: 3, y: 0, w: 4, h: 3, options: { metrics: ['cpu'] } },
          { id: 'ch2', type: 'chart', x: 7, y: 0, w: 5, h: 3, options: { metrics: ['down', 'up'] } },
        ],
      }],
    }));
  });

  await page.goto('/panel/');
  const statCanvas = page.locator('.w-stat canvas');
  const singleChartCanvas = page.locator('.w-chart').nth(0).locator('canvas');
  const multiChartCanvas = page.locator('.w-chart').nth(1).locator('canvas');

  await expect(statCanvas).toHaveAttribute('role', 'img');
  await expect(statCanvas).toHaveAttribute('aria-label', /CPU:\s*\d+\s*%/);

  await expect(singleChartCanvas).toHaveAttribute('role', 'img');
  await expect(singleChartCanvas).toHaveAttribute('aria-label', /Processor:\s*\d+\s*%/);

  await expect(multiChartCanvas).toHaveAttribute('role', 'img');
  await expect(multiChartCanvas).toHaveAttribute('aria-label', /Network:.*DOWNLOAD.*UPLOAD/);
});

test('Pomodoro phase is readable as visible text without relying on color alone', async ({ page }) => {
  const NOON = new Date(2026, 0, 15, 12, 0, 0);
  await page.clock.install({ time: NOON });
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { language: 'it', idleReturnSec: 0 },
      pages: [{
        id: 'focus',
        title: 'Focus',
        enabled: true,
        widgets: [{ id: 'p', type: 'pomodoro', x: 0, y: 0, w: 5, h: 6, options: { focus: 1, break: 1, longEvery: 2, longBreak: 2 } }],
      }],
    }));
  });

  await page.goto('/panel/');
  const pomo = page.locator('.w-pomodoro');
  const phaseLabel = pomo.locator('.g-label');
  await expect(phaseLabel).toBeVisible();
  await expect(phaseLabel).toHaveText('Focus 1/2');

  await pomo.locator('.pb.main').click();
  await page.clock.fastForward(61_500);
  await expect(phaseLabel).toHaveText('Pausa');

  await page.clock.fastForward(61_500);
  await expect(phaseLabel).toHaveText('Focus 2/2');

  await page.clock.fastForward(61_500);
  await expect(phaseLabel).toHaveText('Pausa lunga');
});

test('fixed-grid widgets handle 125%–130% system font scale without card overflow or text clipping out of bounds', async ({ page }) => {
  await page.setViewportSize({ width: 780, height: 360 });
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { idleReturnSec: 0, appearance: { fontScale: 130 } },
      pages: [{
        id: 'home',
        title: 'Home',
        enabled: true,
        widgets: [
          { id: 'c', type: 'clock', x: 0, y: 0, w: 6, h: 4, options: { status: true, weather: true } },
          { id: 'm', type: 'media', x: 6, y: 0, w: 6, h: 4, options: {} },
          { id: 's1', type: 'stat', x: 0, y: 4, w: 3, h: 2, options: { metric: 'cpu' } },
          { id: 's2', type: 'stat', x: 3, y: 4, w: 3, h: 2, options: { metric: 'gpu' } },
          { id: 's3', type: 'stat', x: 6, y: 4, w: 3, h: 2, options: { metric: 'ram' } },
          { id: 's4', type: 'stat', x: 9, y: 4, w: 3, h: 2, options: { metric: 'net' } },
        ],
      }],
    }));
  });

  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();

  const overflows = await page.evaluate(() => {
    const grid = document.querySelector('#pager > .page > .grid');
    const bad = [];
    if (grid.scrollWidth > grid.clientWidth + 1 || grid.scrollHeight > grid.clientHeight + 1) {
      bad.push(`grid overflow: ${grid.scrollWidth}x${grid.scrollHeight} > ${grid.clientWidth}x${grid.clientHeight}`);
    }
    for (const w of grid.querySelectorAll('.w')) {
      const cs = getComputedStyle(w);
      if (cs.overflowX !== 'hidden' && w.scrollWidth > w.clientWidth + 1) {
        bad.push(`${w.id} horizontal overflow`);
      }
    }
    return bad;
  });
  expect(overflows).toEqual([]);

  // Specifically verify 4x3 (processes RAM button), 2x2 and 3x1 (+ and control buttons) have 0 card overflows at both 100% and 130%
  for (const scale of [100, 130]) {
    const compactOverflows = await page.evaluate(async (fontScale) => {
      const main = await import('/panel/main.js');
      const pages = [
        {
          id: 'p-4x3',
          title: '4x3',
          enabled: true,
          widgets: [
            { id: 'pr-4x3', type: 'processes', x: 0, y: 0, w: 4, h: 3, options: {} },
            { id: 'tp-4x3', type: 'topprocs', x: 4, y: 0, w: 4, h: 3, options: {} },
            { id: 'vl-4x3', type: 'volume', x: 8, y: 0, w: 4, h: 3, options: {} },
            { id: 'ct-4x3', type: 'counter', x: 0, y: 3, w: 4, h: 3, options: {} },
            { id: 'al-4x3', type: 'alarm', x: 4, y: 3, w: 4, h: 3, options: {} },
          ],
        },
        {
          id: 'p-2x2',
          title: '2x2',
          enabled: true,
          widgets: [
            { id: 'vl-2x2', type: 'volume', x: 0, y: 0, w: 2, h: 2, options: {} },
            { id: 'ct-2x2', type: 'counter', x: 2, y: 0, w: 2, h: 2, options: {} },
            { id: 'al-2x2', type: 'alarm', x: 4, y: 0, w: 2, h: 2, options: {} },
            { id: 'tm-2x2', type: 'timer', x: 6, y: 0, w: 2, h: 2, options: {} },
            { id: 'sw-2x2', type: 'stopwatch', x: 8, y: 0, w: 2, h: 2, options: {} },
            { id: 'pm-2x2', type: 'pomodoro', x: 10, y: 0, w: 2, h: 2, options: {} },
          ],
        },
        {
          id: 'p-3x1',
          title: '3x1',
          enabled: true,
          widgets: [
            { id: 'vl-3x1', type: 'volume', x: 0, y: 0, w: 3, h: 1, options: {} },
            { id: 'ct-3x1', type: 'counter', x: 3, y: 0, w: 3, h: 1, options: {} },
            { id: 'al-3x1', type: 'alarm', x: 6, y: 0, w: 3, h: 1, options: {} },
            { id: 'cpt-3x1', type: 'computer-time', x: 9, y: 0, w: 3, h: 1, options: {} },
          ],
        },
      ];
      main.cfg.display = { ...(main.cfg.display || {}), idleReturnSec: 0, appearance: { fontScale } };
      main.cfg.pages = pages;
      main.applyDisplay();
      main.buildLayout();

      const bad = [];
      for (let i = 0; i < pages.length; i++) {
        main.goPage(i, true);
        await new Promise((r) => setTimeout(r, 80));
        const activePage = document.querySelectorAll('#pager > .page')[main.curPage];
        for (const w of activePage.querySelectorAll('.w')) {
          const wRect = w.getBoundingClientRect();
          for (const el of w.querySelectorAll('button, [role="button"], .pb, .seg button, .al-add, .cpt-period')) {
            const cs = getComputedStyle(el);
            if (cs.display === 'none' || cs.visibility === 'hidden' || el.closest('[hidden]')) continue;
            const r = el.getBoundingClientRect();
            if (r.width === 0 || r.height === 0) continue;
            if (
              r.right > wRect.right + 1 ||
              r.bottom > wRect.bottom + 1 ||
              r.left < wRect.left - 1 ||
              r.top < wRect.top - 1
            ) {
              bad.push(`${pages[i].id}@${fontScale}%:${w.className}:${el.className || el.textContent}`);
            }
          }
        }
      }
      return bad;
    }, scale);
    expect(compactOverflows, `compact widget button overflows at ${scale}%`).toEqual([]);
  }
});

test('.cpt-period in a 3x1 computer-time widget has height and font-size at least equal to the upstream base', async ({ page }) => {
  await page.setViewportSize({ width: 780, height: 360 });
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      shortcuts: [],
      display: { language: 'en', idleReturnSec: 0 },
      computerTime: { enabled: true, idleMin: 5, ignore: [] },
      pages: [{ id: 'one', title: 'One', enabled: true, widgets: [{ id: 'ct', type: 'computer-time', x: 0, y: 0, w: 3, h: 1, options: {} }] }],
    }));
  });

  await page.goto('/panel/');
  await expect(page.locator('.w-computer-time .cpt-total')).toBeVisible();

  const metrics = await page.evaluate(() => {
    const period = document.querySelector('.w-computer-time .cpt-period');
    const forkRect = period.getBoundingClientRect();
    const forkFont = parseFloat(getComputedStyle(period).fontSize);

    const forkLink = document.querySelector('link[href="fork.css"]');
    forkLink.disabled = true;
    const baseRect = period.getBoundingClientRect();
    const baseFont = parseFloat(getComputedStyle(period).fontSize);
    forkLink.disabled = false;

    return {
      forkHeight: forkRect.height,
      baseHeight: baseRect.height,
      forkWidth: forkRect.width,
      baseWidth: baseRect.width,
      forkFont,
      baseFont,
    };
  });

  expect(metrics.forkFont).toBeGreaterThanOrEqual(12);
  expect(metrics.forkFont).toBeGreaterThanOrEqual(metrics.baseFont);
  expect(metrics.forkHeight).toBeGreaterThanOrEqual(metrics.baseHeight);
  expect(metrics.forkWidth).toBeGreaterThanOrEqual(metrics.baseWidth);
});

test('non-regression, >= 48x48 real hit areas, 42-point hit-test grid, Range text non-coverage, zero card scroll overflow, and real action verification across all sizes (including 3x1 and media 4x2/4x3/6x2) for pomodoro, timer, counter, stopwatch, volume, media, and computer-time at 100%, 130% app fontScale, and 130% system textZoom', async ({ page }) => {
  await page.setViewportSize({ width: 780, height: 360 });
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      shortcuts: [],
      display: { language: 'en', idleReturnSec: 0 },
      computerTime: { enabled: true, idleMin: 5, ignore: [] },
      pages: [{ id: 'p', title: 'P', enabled: true, widgets: [] }],
    }));
  });
  await page.goto('/panel/');
  await page.mouse.click(10, 10);

  const sizesByType = {
    pomodoro: [
      { w: 2, h: 2 },
      { w: 3, h: 1 },
      { w: 3, h: 2 },
      { w: 4, h: 2 },
      { w: 4, h: 3 },
      { w: 5, h: 6 },
      { w: 6, h: 2 },
      { w: 6, h: 4 },
      { w: 12, h: 6 },
    ],
    timer: [
      { w: 2, h: 2 },
      { w: 3, h: 1 },
      { w: 3, h: 2 },
      { w: 4, h: 2 },
      { w: 4, h: 3 },
      { w: 5, h: 6 },
      { w: 6, h: 2 },
      { w: 6, h: 4 },
      { w: 12, h: 6 },
    ],
    counter: [
      { w: 2, h: 2 },
      { w: 3, h: 1 },
      { w: 3, h: 2 },
      { w: 4, h: 2 },
      { w: 4, h: 3 },
      { w: 6, h: 2 },
      { w: 3, h: 4 },
      { w: 5, h: 6 },
      { w: 12, h: 6 },
    ],
    stopwatch: [
      { w: 2, h: 2 },
      { w: 3, h: 1 },
      { w: 3, h: 2 },
      { w: 4, h: 2 },
      { w: 4, h: 3 },
      { w: 6, h: 2 },
      { w: 3, h: 4 },
      { w: 5, h: 6 },
      { w: 12, h: 6 },
    ],
    volume: [
      { w: 2, h: 2 },
      { w: 3, h: 1 },
      { w: 3, h: 2 },
      { w: 4, h: 2 },
      { w: 4, h: 3 },
      { w: 6, h: 2 },
      { w: 3, h: 4 },
      { w: 5, h: 6 },
      { w: 12, h: 6 },
    ],
    media: [
      { w: 4, h: 2 },
      { w: 4, h: 3 },
      { w: 5, h: 3 },
      { w: 6, h: 2 },
      { w: 6, h: 4 },
      { w: 5, h: 6 },
      { w: 12, h: 6 },
    ],
    'computer-time': [
      { w: 3, h: 1 },
      { w: 4, h: 2 },
      { w: 4, h: 3 },
      { w: 6, h: 2 },
      { w: 6, h: 4 },
      { w: 3, h: 6 },
      { w: 12, h: 6 },
    ],
  };

  // Reference df016649 value font-size (px) at BOTH 100% AND 130% app (fontScale: 130) and minimum readable .w-title width (px) at 780x360
  const dfValueFontByTypeSize = {
    'pomodoro:2x2': [13.75, 17.87],
    'pomodoro:3x1': [5.22, 6.79],
    'pomodoro:3x2': [13.75, 17.87],
    'pomodoro:4x2': [13.75, 17.87],
    'pomodoro:4x3': [22.27, 28.96],
    'pomodoro:5x6': [47.85, 62.20],
    'pomodoro:6x2': [13.75, 17.87],
    'pomodoro:6x4': [30.80, 40.04],
    'pomodoro:12x6': [47.85, 62.20],
    'stopwatch:2x2': [13.90, 18.07],
    'stopwatch:3x1': [8.65, 11.24],
    'stopwatch:3x2': [23.40, 30.42],
    'stopwatch:4x2': [25.70, 33.41],
    'stopwatch:4x3': [32.90, 42.77],
    'stopwatch:6x2': [25.70, 33.41],
    'stopwatch:3x4': [23.40, 30.42],
    'stopwatch:5x6': [42.40, 55.12],
    'stopwatch:12x6': [93.90, 122.07],
    'counter:2x2': [24.09, 31.32],
    'counter:3x1': [13.84, 17.99],
    'counter:3x2': [41.12, 53.45],
    'counter:4x2': [41.12, 53.45],
    'counter:4x3': [66.40, 86.30],
    'counter:6x2': [41.12, 53.45],
    'counter:3x4': [46.80, 60.84],
    'counter:5x6': [84.80, 110.24],
    'counter:12x6': [150.24, 195.31],
    'volume:2x2': [12.00, 15.60],
    'volume:3x1': [12.00, 15.60],
    'volume:3x2': [12.00, 15.60],
    'volume:4x2': [12.00, 15.60],
    'volume:4x3': [13.00, 16.90],
    'volume:6x2': [12.00, 15.60],
    'volume:3x4': [18.10, 23.50],
    'volume:5x6': [22.00, 28.60],
    'volume:12x6': [22.00, 28.60],
  };
  const dfTitleMinWidthByTypeSize = {
    'counter:2x2': 45.0,
    'counter:3x1': 44.0,
    'counter:3x2': 28.0,
    'counter:4x2': 65.0,
    'counter:4x3': 65.0,
    'counter:6x2': 65.0,
    'counter:3x4': 65.0,
    'counter:5x6': 65.0,
    'counter:12x6': 65.0,
    'stopwatch:2x2': 90.0,
    'stopwatch:3x1': 84.0,
    'stopwatch:3x2': 85.0,
    'stopwatch:4x2': 95.0,
    'stopwatch:4x3': 95.0,
    'stopwatch:6x2': 95.0,
    'stopwatch:3x4': 95.0,
    'stopwatch:5x6': 95.0,
    'stopwatch:12x6': 95.0,
  };

  for (const scaleMode of ['100%', 'app-130%', 'sys-textzoom-130%']) {
    const failures = await page.evaluate(async ({ sizesByType, scaleMode, dfValueFontByTypeSize, dfTitleMinWidthByTypeSize }) => {
      const main = await import('/panel/main.js');
      main.cfg.night = { enabled: false };
      document.body.classList.remove('night');
      main.cfg.computerTime = { enabled: true, idleMin: 5, ignore: [] };
      const fontScale = scaleMode === 'app-130%' ? 130 : 100;
      main.cfg.display = { ...(main.cfg.display || {}), idleReturnSec: 0, appearance: { fontScale } };
      main.applyDisplay();
      window.__font100 = window.__font100 || {};

      const measureRealHitArea = (el) => {
        const r = el.getBoundingClientRect();
        const cx = r.left + r.width / 2;
        const cy = r.top + r.height / 2;
        let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
        const x0 = Math.floor(r.left - 38), x1 = Math.ceil(r.right + 38);
        const y0 = Math.floor(r.top - 38), y1 = Math.ceil(r.bottom + 38);
        for (let x = x0; x <= x1; x += 1) {
          const hit = document.elementFromPoint(x + 0.5, cy);
          if (hit && el.contains(hit)) {
            if (x < minX) minX = x;
            if (x + 1 > maxX) maxX = x + 1;
          }
        }
        for (let y = y0; y <= y1; y += 1) {
          const hit = document.elementFromPoint(cx, y + 0.5);
          if (hit && el.contains(hit)) {
            if (y < minY) minY = y;
            if (y + 1 > maxY) maxY = y + 1;
          }
        }
        return {
          realW: minX <= maxX ? maxX - minX : 0,
          realH: minY <= maxY ? maxY - minY : 0,
        };
      };

      const getEffectiveHitBox = (el) => {
        const r = el.getBoundingClientRect();
        const after = getComputedStyle(el, '::after');
        const hasAfter = after.content && after.content !== 'none' && after.content !== 'normal';
        const parseNeg = (v) => { const n = parseFloat(v); return Number.isFinite(n) && n < 0 ? n : 0; };
        return {
          left: r.left + (hasAfter ? parseNeg(after.left) : 0),
          right: r.right - (hasAfter ? parseNeg(after.right) : 0),
          top: r.top + (hasAfter ? parseNeg(after.top) : 0),
          bottom: r.bottom - (hasAfter ? parseNeg(after.bottom) : 0),
        };
      };

      // Android WebView textZoom=130 scales font-size by 1.3 on elements with text (unless pure cqi/cqh without px/rem/em)
      const scaleSubtreeTextZoom = (w) => {
        if (scaleMode !== 'sys-textzoom-130%') return;
        const all = [w, ...w.querySelectorAll('*')];
        for (const el of all) {
          if (!el.dataset.origFont) {
            const px = parseFloat(getComputedStyle(el).fontSize);
            if (px > 0) el.dataset.origFont = String(px);
          }
        }
        for (const el of all) {
          if (el.dataset.origFont) {
            if (el.matches('svg, svg *')) continue;
            const basePx = parseFloat(el.dataset.origFont);
            el.style.fontSize = `${basePx * 1.3}px`;
          }
        }
      };

      const bad = [];
      main.cfg.night = { enabled: false };
      for (const [type, sizes] of Object.entries(sizesByType)) {
        for (const sz of sizes) {
          for (const k of Object.keys(localStorage)) {
            if (k !== 'pb-demo-config') localStorage.removeItem(k);
          }
          main.cfg.pages = [{
            id: 'nr',
            title: `${type} ${sz.w}x${sz.h}`,
            enabled: true,
            widgets: [{ id: `w-${type}`, type, x: 0, y: 0, w: sz.w, h: sz.h, options: {} }],
          }];
          localStorage.setItem('pb-demo-config', JSON.stringify(main.cfg));
          main.buildLayout();
          main.setActive();
          await new Promise((r) => setTimeout(r, 40));
          main.tick();
          await new Promise((r) => setTimeout(r, 20));

          const w = document.querySelector('#pager > .page .w');
          if (!w) {
            bad.push(`${type} ${sz.w}x${sz.h}@${scaleMode}: widget not mounted`);
            continue;
          }
          scaleSubtreeTextZoom(w);
          const wRect = w.getBoundingClientRect();

          const inspectState = (stateLabel) => {
            // m3: Verify zero internal card scroll overflow (scrollWidth <= clientWidth && scrollHeight <= clientHeight)
            if (w.scrollWidth > w.clientWidth || w.scrollHeight > w.clientHeight) {
              const wr = w.getBoundingClientRect();
              const childrenInfo = [...w.querySelectorAll('.w-title, .ct-n, .sw-t, .pomo-btns, .pb, .vb-row')].map((c) => {
                const cr = c.getBoundingClientRect();
                return `${c.className}[top=${(cr.top - wr.top).toFixed(1)},bot=${(cr.bottom - wr.top).toFixed(1)},h=${cr.height.toFixed(1)}]`;
              }).join(' | ');
              bad.push(
                `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: card scroll overflow (${w.scrollWidth}x${w.scrollHeight} > ${w.clientWidth}x${w.clientHeight}) [${childrenInfo}]`
              );
            }

            // PO-2 & Blocker-2 & m6: Verify main value font-size >= df016649 at BOTH 100% AND 130% app (and 130% sys for volume)!
            if (stateLabel === 'init' && ['pomodoro', 'stopwatch', 'counter', 'volume'].includes(type)) {
              const sizeKey = `${sz.w}x${sz.h}`;
              const typeSizeKey = `${type}:${sizeKey}`;
              const valEl = w.querySelector('.g-val, .sw-t, .ct-n, .vb-v');
              const valFont = parseFloat(getComputedStyle(valEl).fontSize);
              const refPair = dfValueFontByTypeSize[typeSizeKey] || [12, 15.6];
              if (scaleMode === '100%') {
                window.__font100[typeSizeKey] = valFont;
                const minFont = refPair[0];
                if (valFont < minFont - 0.1) {
                  bad.push(`${typeSizeKey}@100%: value font-size ${valFont.toFixed(2)}px < df016649 ${minFont.toFixed(2)}px`);
                }
              } else if (scaleMode === 'app-130%' || ((type === 'volume' || type === 'counter') && scaleMode === 'sys-textzoom-130%')) {
                const minFont130 = refPair[1];
                if (valFont < minFont130 - 0.1) {
                  bad.push(`${typeSizeKey}@${scaleMode}: value font-size ${valFont.toFixed(2)}px < df016649 ${minFont130.toFixed(2)}px`);
                }
              }
              if (scaleMode === '100%' && (type === 'counter' || type === 'stopwatch')) {
                const titleEl = w.querySelector('.w-title-text') || w.querySelector('.w-title');
                const titleW = titleEl.getBoundingClientRect().width;
                const minTitleW = dfTitleMinWidthByTypeSize[typeSizeKey] || 28;
                if (titleW < minTitleW - 0.5) {
                  bad.push(`${type} ${sizeKey}: .w-title width ${titleW.toFixed(1)}px < minimum readable ${minTitleW}px`);
                }
              }
              if (type === 'volume' && sz.h >= 2) {
                const wtEl = w.querySelector('.w-title');
                if (wtEl && getComputedStyle(wtEl).display !== 'none') {
                  const wtFont = parseFloat(getComputedStyle(wtEl).fontSize);
                  const minWtFont = scaleMode === '100%' ? 12.0 : 15.6;
                  if (wtFont < minWtFont - 0.1) {
                    bad.push(`volume:${sizeKey}@${scaleMode}: .w-title font-size ${wtFont.toFixed(2)}px < df016649 ${minWtFont.toFixed(2)}px`);
                  }
                }
              }
            }

            // Blocker-3 & Minor-1: Counter 4x3 and 6x2 MUST have visible Reset (.mini-btn) with visible box >= 44x40px and realHitArea >= 48x48px
            if (type === 'counter' && ((sz.w === 4 && sz.h === 3) || (sz.w === 6 && sz.h === 2))) {
              const mb = w.querySelector('.mini-btn');
              if (!mb || getComputedStyle(mb).display === 'none') {
                bad.push(`counter ${sz.w}x${sz.h}@${scaleMode}: Reset (.mini-btn) must be visible`);
              } else {
                const mbr = mb.getBoundingClientRect();
                if (mbr.width < 44 - 0.2 || mbr.height < 40 - 0.2) {
                  bad.push(`counter ${sz.w}x${sz.h}@${scaleMode}: Reset visible box ${mbr.width.toFixed(1)}x${mbr.height.toFixed(1)} < 44x40`);
                }
              }
            }

            // PO-3, PO-8 & Blocker-4: Counter 2x2 .ct-n box must have 0.0px overlap with .w-title and .pomo-btns, and 7x7 grid inside .ct-n must hit .ct-n!
            if (type === 'counter' && sz.w === 2 && sz.h === 2) {
              const ctnEl = w.querySelector('.ct-n');
              const ctnBox = ctnEl.getBoundingClientRect();
              const titleBox = w.querySelector('.w-title').getBoundingClientRect();
              const btnsBox = w.querySelector('.pomo-btns').getBoundingClientRect();
              if (titleBox.bottom > ctnBox.top + 0.2) {
                bad.push(`counter(${stateLabel}) 2x2@${scaleMode}: .w-title (${titleBox.bottom.toFixed(1)}) overlaps .ct-n (${ctnBox.top.toFixed(1)})`);
              }
              if (ctnBox.bottom > btnsBox.top + 0.2) {
                bad.push(`counter(${stateLabel}) 2x2@${scaleMode}: .ct-n box (${ctnBox.bottom.toFixed(1)}) invades .pomo-btns (${btnsBox.top.toFixed(1)})`);
              }
              let lostGrid = 0;
              for (let gx = 1; gx <= 7; gx++) {
                for (let gy = 1; gy <= 7; gy++) {
                  const px = ctnBox.left + (ctnBox.width * gx) / 8;
                  const py = ctnBox.top + (ctnBox.height * gy) / 8;
                  const hit = document.elementFromPoint(px, py);
                  if (!hit || !ctnEl.contains(hit)) lostGrid++;
                }
              }
              if (lostGrid > 0) {
                bad.push(`counter(${stateLabel}) 2x2@${scaleMode}: .ct-n lost ${lostGrid}/49 hit points on 7x7 grid`);
              }
            }
            if (type === 'pomodoro' && sz.w === 2 && sz.h === 2) {
              const dial = w.querySelector('.g-dial');
              const svg = dial?.querySelector('svg');
              for (const [nm, el] of [['.g-dial', dial], ['svg', svg]]) {
                if (!el) continue;
                const r = el.getBoundingClientRect();
                if (r.top < wRect.top - 0.5 || r.bottom > wRect.bottom + 0.5 || r.left < wRect.left - 0.5 || r.right > wRect.right + 0.5) {
                  bad.push(`pomodoro 2x2@${scaleMode}: ${nm} out of card (top=${(r.top - wRect.top).toFixed(1)}, bottom=${(r.bottom - wRect.bottom).toFixed(1)})`);
                }
              }
              const lbl = w.querySelector('.g-label');
              const btnsBox = w.querySelector('.pomo-btns').getBoundingClientRect();
              if (lbl && lbl.getBoundingClientRect().bottom > btnsBox.top + 0.2) {
                bad.push(`pomodoro 2x2@${scaleMode}: .g-label overlaps .pomo-btns`);
              }
            }

            // B-VOL: Mandatory check that .w-title is never clipped and never overlapped (> 0.5px) by any sibling element
            const wt = w.querySelector('.w-title');
            if (wt && getComputedStyle(wt).display !== 'none') {
              const tHost = wt.querySelector('.w-title-text') || wt.querySelector(':not(.mini-btn):not(.cpt-period)') || wt;
              if (tHost.scrollHeight > tHost.clientHeight + 1) {
                bad.push(`B-VOL ${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: .w-title vertical clipping (scrollH=${tHost.scrollHeight} > clientH=${tHost.clientHeight})`);
              }
              const hostR = tHost.getBoundingClientRect();
              const range = document.createRange();
              range.selectNodeContents(tHost);
              const tr = range.getBoundingClientRect();
              const visTr = {
                left: Math.max(hostR.left, tr.left),
                right: Math.min(hostR.right, tr.right),
                top: Math.max(hostR.top, tr.top),
                bottom: Math.min(hostR.bottom, tr.bottom),
              };
              if (tr.top < hostR.top - 0.5 || tr.bottom > hostR.bottom + 0.5 || tr.left < hostR.left - 0.5) {
                bad.push(`B-VOL ${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: .w-title textRect (${tr.top.toFixed(1)}..${tr.bottom.toFixed(1)}) outside titleEl (${hostR.top.toFixed(1)}..${hostR.bottom.toFixed(1)})`);
              }
              for (const sib of w.querySelectorAll('.vb-row, .vb, .vb-v, .g-dial, .ct-n, .sw-t, .pomo-btns, .tm-btns, .cpt-body, .cpt-total')) {
                if (getComputedStyle(sib).display === 'none') continue;
                const sr = sib.getBoundingClientRect();
                const ox = Math.min(visTr.right, sr.right) - Math.max(visTr.left, sr.left);
                const oy = Math.min(visTr.bottom, sr.bottom) - Math.max(visTr.top, sr.top);
                if (ox > 0.5 && oy > 0.5) {
                  bad.push(`B-VOL ${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: .w-title overlaps ${sib.className} by ${ox.toFixed(1)}x${oy.toFixed(1)}`);
                }
              }
            }

            // m6.1: Mandatory visibility, containment, Range text measurement, and non-coverage of primary value and title
            const requiredElements = {
              pomodoro: sz.h === 1 ? ['.g-dial', '.g-val'] : ['.g-dial', '.g-val', '.g-label'],
              timer: stateLabel === 'run' ? ['.g-dial', '.g-val'] : (sz.h === 1 ? [] : ['.w-title']),
              counter: ['.w-title', '.ct-n'],
              stopwatch: ['.w-title', '.sw-t'],
              volume: sz.h === 1 ? ['.vb', '.vb-v'] : ['.w-title', '.vb', '.vb-v'],
              'computer-time': ['.w-title', '.cpt-total', '.cpt-period'],
              media: sz.h >= 3 ? ['.m-title'] : [],
            }[type] || [];

            const visibleBtns = [...w.querySelectorAll('.pb, .mini-btn, .ic, .chip-btn')].filter((b) => {
              const cs = getComputedStyle(b);
              return cs.display !== 'none' && cs.visibility !== 'hidden' && !b.closest('[hidden]') && b.getBoundingClientRect().width > 0;
            });

            // Verify zero overlap between effective hit areas (::after) of visible primary buttons AND between timer preset chips
            const primaryBtns = visibleBtns.filter((b) => b.matches('.pb, .mini-btn, .ic'));
            for (let i = 0; i < primaryBtns.length; i++) {
              for (let j = i + 1; j < primaryBtns.length; j++) {
                const a = getEffectiveHitBox(primaryBtns[i]);
                const b = getEffectiveHitBox(primaryBtns[j]);
                const ox = Math.min(a.right, b.right) - Math.max(a.left, b.left);
                const oy = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
                if (ox > 0.5 && oy > 0.5) {
                  bad.push(
                    `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: button ${primaryBtns[i].className} hit area overlaps ${primaryBtns[j].className} by ${ox.toFixed(1)}x${oy.toFixed(1)}`
                  );
                }
              }
            }
            const chipBtns = visibleBtns.filter((b) => b.matches('.chip-btn'));
            for (let i = 0; i < chipBtns.length; i++) {
              for (let j = i + 1; j < chipBtns.length; j++) {
                const a = chipBtns[i].getBoundingClientRect();
                const b = chipBtns[j].getBoundingClientRect();
                const ox = Math.min(a.right, b.right) - Math.max(a.left, b.left);
                const oy = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
                if (ox > 0.5 && oy > 0.5) {
                  bad.push(
                    `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: chip-btn "${chipBtns[i].textContent}" overlaps "${chipBtns[j].textContent}" by ${ox.toFixed(1)}x${oy.toFixed(1)}`
                  );
                }
              }
            }

            for (const sel of requiredElements) {
              const el = w.querySelector(sel);
              if (!el) {
                bad.push(`${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: missing required element ${sel}`);
                continue;
              }
              const cs = getComputedStyle(el);
              if (cs.display === 'none' || cs.visibility === 'hidden' || el.closest('[hidden]')) {
                bad.push(`${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: required element ${sel} is hidden`);
                continue;
              }
              const r = el.getBoundingClientRect();
              if (r.width <= 0 || r.height <= 0) {
                bad.push(`${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: required element ${sel} has 0 size (${r.width}x${r.height})`);
                continue;
              }
              if (
                r.left < wRect.left - 0.5 ||
                r.right > wRect.right + 0.5 ||
                r.top < wRect.top - 0.5 ||
                r.bottom > wRect.bottom + 0.5
              ) {
                bad.push(
                  `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: ${sel} out of card (left=${(r.left - wRect.left).toFixed(1)}, right=${(r.right - wRect.right).toFixed(1)}, top=${(r.top - wRect.top).toFixed(1)}, bottom=${(r.bottom - wRect.bottom).toFixed(1)})`
                );
              }

              // Measure real rendered text via Range.getBoundingClientRect() for text elements
              if (!el.classList.contains('g-dial') && !el.classList.contains('vb')) {
                const textNodeHost = sel === '.w-title'
                  ? (el.querySelector('.w-title-text') || el.querySelector(':not(.mini-btn):not(.cpt-period)') || el)
                  : el;
                const hostRect = textNodeHost.getBoundingClientRect();
                const range = document.createRange();
                range.selectNodeContents(textNodeHost);
                const tr = range.getBoundingClientRect();
                if (tr.width <= 0 || tr.height <= 0) {
                  bad.push(`${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: ${sel} Range textRect is empty`);
                  continue;
                }
                if (sel !== '.w-title' && sel !== '.m-title') {
                  if (
                    tr.left < wRect.left - 0.5 ||
                    tr.right > wRect.right + 0.5 ||
                    tr.top < wRect.top - 0.5 ||
                    tr.bottom > wRect.bottom + 0.5
                  ) {
                    bad.push(`${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: ${sel} Range textRect out of card`);
                  }
                  if (tr.right > hostRect.right + 1.5 || tr.left < hostRect.left - 1.5) {
                    bad.push(
                      `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: ${sel} Range textRect (${tr.width.toFixed(1)}px) overflows element box (${hostRect.width.toFixed(1)}px)`
                    );
                  }
                }
                const visRect = {
                  left: Math.max(hostRect.left, tr.left),
                  right: sel === '.w-title' || sel === '.m-title' ? Math.min(hostRect.right, tr.right) : Math.max(hostRect.right, tr.right),
                  top: Math.max(hostRect.top, tr.top),
                  bottom: Math.min(hostRect.bottom, tr.bottom),
                };
                for (const btn of visibleBtns) {
                  if (el.contains(btn) || btn.contains(el)) continue;
                  const bh = getEffectiveHitBox(btn);
                  const ox = Math.min(visRect.right, bh.right) - Math.max(visRect.left, bh.left);
                  const oy = Math.min(visRect.bottom, bh.bottom) - Math.max(visRect.top, bh.top);
                  if (ox > 1 && oy > 1) {
                    bad.push(
                      `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: ${sel} Range text/box overlaps button ${btn.className} hit area by ${ox.toFixed(1)}x${oy.toFixed(1)}`
                    );
                  }
                }
              }

              // Check elementFromPoint at center and key points to ensure no button or ::after intercepts/covers it
              const testXPoints = el.classList.contains('w-title')
                ? [r.left + Math.min(14, r.width / 2)]
                : [r.left + r.width * 0.25, r.left + r.width * 0.5, r.left + r.width * 0.75];
              const cy = r.top + r.height / 2;
              for (const px of testXPoints) {
                const hit = document.elementFromPoint(px, cy);
                const btnHit = hit?.closest('.pb, .mini-btn, .ic, .chip-btn');
                if (btnHit && !el.contains(btnHit) && !btnHit.contains(el)) {
                  bad.push(
                    `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}: ${sel} covered at (${px.toFixed(1)},${cy.toFixed(1)}) by button ${btnHit.className}`
                  );
                }
              }
            }

            const checkSelectors = '.g-dial, .g-label, .g-sub, .pb, .chip-btn, .mini-btn, .w-title, .cpt-total, .cpt-period, .cpt-list, .cpt-chart, .vb, .ic';
            for (const el of w.querySelectorAll(checkSelectors)) {
              const cs = getComputedStyle(el);
              if (cs.display === 'none' || cs.visibility === 'hidden' || el.closest('[hidden]')) continue;
              const r = el.getBoundingClientRect();
              if (r.width === 0 || r.height === 0) continue;
              if (
                r.top < wRect.top - 1 ||
                r.bottom > wRect.bottom + 1 ||
                r.left < wRect.left - 1 ||
                r.right > wRect.right + 1
              ) {
                bad.push(
                  `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}:${el.className} out of card (top=${Math.round(r.top - wRect.top)}, bottom=${Math.round(r.bottom - wRect.bottom)}, left=${Math.round(r.left - wRect.left)}, right=${Math.round(r.right - wRect.right)})`
                );
              }
              if (el.classList.contains('cpt-total')) {
                const fontPx = parseFloat(cs.fontSize);
                if (r.height < fontPx - 0.5 || el.scrollHeight > el.clientHeight + 1 || el.scrollWidth > el.clientWidth + 1) {
                  bad.push(
                    `${type} ${sz.w}x${sz.h}@${scaleMode}:cpt-total clipped (h=${r.height.toFixed(1)}, font=${fontPx.toFixed(1)}, scrollH=${el.scrollHeight}, clientH=${el.clientHeight})`
                  );
                }
              }
              if (type === 'timer' && sz.w === 2 && sz.h === 2 && el.classList.contains('chip-btn')) {
                if (r.width < 34.5 || r.height < 17.5) {
                  bad.push(
                    `timer 2x2@${scaleMode}:chip-btn "${el.textContent}" too small (${r.width.toFixed(1)}x${r.height.toFixed(1)} < 35x18)`
                  );
                }
              }
            }

            const controls = [...w.querySelectorAll('button, [role="button"]:not(.ct-n):not(.sw-t):not(.g-val):not(.vb-v), .vb')].filter((el) => {
              const cs = getComputedStyle(el);
              if (cs.display === 'none' || cs.visibility === 'hidden' || el.closest('[hidden]')) return false;
              const r = el.getBoundingClientRect();
              return r.width > 0 && r.height > 0;
            });
            for (const el of controls) {
              const r = el.getBoundingClientRect();
              const cs = getComputedStyle(el);
              const isRound = parseFloat(cs.borderRadius) >= Math.min(r.width, r.height) * 0.4;
              let stolen = 0;
              for (let ix = 1; ix <= 7; ix++) {
                for (let iy = 1; iy <= 6; iy++) {
                  if (isRound && (ix === 1 || ix === 7) && (iy === 1 || iy === 6)) continue;
                  const px = r.left + (r.width * ix) / 8;
                  const py = r.top + (r.height * iy) / 7;
                  const hit = document.elementFromPoint(px, py);
                  if (!hit || !el.contains(hit)) stolen++;
                }
              }
              if (stolen > 0) {
                bad.push(
                  `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}:${el.className}("${(el.textContent || el.getAttribute('aria-label') || '').trim()}") lost ${stolen} hit points`
                );
              }
              // m5: Verify full >= 48x48 px real elementFromPoint hit area for every visible .pb, .mini-btn, and .ic
              if (el.matches('.pb, .mini-btn, .ic')) {
                const { realW, realH } = measureRealHitArea(el);
                if (realW < 48 || realH < 48) {
                  bad.push(
                    `${type}(${stateLabel}) ${sz.w}x${sz.h}@${scaleMode}:${el.className}("${(el.textContent || el.getAttribute('aria-label') || '').trim()}") realHitArea=${realW}x${realH} < 48x48`
                  );
                }
              }
              // Also verify edge-inclusive 7x6 = 42 points on timer .chip-btn (3x1, 3x2, 2x2, etc.)
              if (el.classList.contains('chip-btn')) {
                let edgeStolen = 0;
                for (let ix = 0; ix < 7; ix++) {
                  for (let iy = 0; iy < 6; iy++) {
                    const px = r.left + 1 + ((r.width - 2) * ix) / 6;
                    const py = r.top + 1 + ((r.height - 2) * iy) / 5;
                    const hit = document.elementFromPoint(px, py);
                    if (!hit || !el.contains(hit)) edgeStolen++;
                  }
                }
                if (edgeStolen > 0) {
                  bad.push(
                    `${type} ${sz.w}x${sz.h}@${scaleMode}:chip-btn("${el.textContent}") lost ${edgeStolen}/42 edge-inclusive points`
                  );
                }
              }
            }
          };

          inspectState('init');

          // Real action verification at center of each visible button across all sizes
          const clickElCenter = (el) => {
            const r = el.getBoundingClientRect();
            const target = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
            if (!target || !el.contains(target)) {
              bad.push(`${type} ${sz.w}x${sz.h}@${scaleMode}: center of ${el.className} hit ${target?.className || 'null'} instead`);
              return;
            }
            target.click();
          };

          if (type === 'counter') {
            const num = w.querySelector('.ct-n');
            const minus = w.querySelector('.pb:not(.main)');
            const plus = w.querySelector('.pb.main');
            const reset = w.querySelector('.mini-btn');
            // Blocker-3 & Blocker-4: Verify single and multi-digit counter values ('1', '5', '-12', '12', '123', '999') have 0.0 px overlap with buttons and card!
            for (const testVal of ['1', '5', '-12', '12', '123', '999']) {
              num.textContent = testVal;
              if (testVal.length >= 2) num.dataset.digits = String(testVal.length);
              else delete num.dataset.digits;
              if (scaleMode === 'sys-textzoom-130%') {
                num.style.fontSize = '';
                delete num.dataset.origFont;
                const px = parseFloat(getComputedStyle(num).fontSize);
                num.dataset.origFont = String(px);
                num.style.fontSize = `${px * 1.3}px`;
              }
              inspectState(`digits:${testVal}`);
            }
            num.textContent = '0';
            delete num.dataset.digits;
            if (scaleMode === 'sys-textzoom-130%') {
              num.style.fontSize = '';
              delete num.dataset.origFont;
              const px = parseFloat(getComputedStyle(num).fontSize);
              num.dataset.origFont = String(px);
              num.style.fontSize = `${px * 1.3}px`;
            }

            clickElCenter(minus);
            if (num.textContent !== '-1') bad.push(`counter ${sz.w}x${sz.h}@${scaleMode}: minus gave ${num.textContent}`);
            clickElCenter(plus);
            clickElCenter(plus);
            if (num.textContent !== '1') bad.push(`counter ${sz.w}x${sz.h}@${scaleMode}: plus gave ${num.textContent}`);
            if (reset && getComputedStyle(reset).display !== 'none') {
              clickElCenter(reset);
              if (num.textContent !== '0') bad.push(`counter ${sz.w}x${sz.h}@${scaleMode}: reset gave ${num.textContent}`);
            } else {
              clickElCenter(minus);
              if (num.textContent !== '0') bad.push(`counter ${sz.w}x${sz.h}@${scaleMode}: minus back to 0 gave ${num.textContent}`);
            }
          } else if (type === 'stopwatch') {
            const restart = w.querySelector('.pb:not(.main)');
            const start = w.querySelector('.pb.main');
            if (restart && getComputedStyle(restart).display !== 'none') {
              clickElCenter(restart);
              if (w.classList.contains('run')) bad.push(`stopwatch ${sz.w}x${sz.h}@${scaleMode}: restart started stopwatch`);
            }
            clickElCenter(start);
            if (!w.classList.contains('run')) bad.push(`stopwatch ${sz.w}x${sz.h}@${scaleMode}: start did not start`);
            clickElCenter(start);
            if (w.classList.contains('run')) bad.push(`stopwatch ${sz.w}x${sz.h}@${scaleMode}: pause did not pause`);
            if (restart && getComputedStyle(restart).display !== 'none') {
              clickElCenter(restart);
            }
          } else if (type === 'pomodoro') {
            const pbs = w.querySelectorAll('.pb');
            const restart = pbs[0], start = pbs[1], skip = pbs[2];
            clickElCenter(restart);
            if (w.classList.contains('run')) bad.push(`pomodoro ${sz.w}x${sz.h}@${scaleMode}: restart started pomodoro`);
            clickElCenter(start);
            if (!w.classList.contains('run')) bad.push(`pomodoro ${sz.w}x${sz.h}@${scaleMode}: start did not start`);
            clickElCenter(restart);
            if (w.classList.contains('run')) bad.push(`pomodoro ${sz.w}x${sz.h}@${scaleMode}: restart did not stop`);
            if (skip && getComputedStyle(skip).display !== 'none') {
              clickElCenter(skip);
              if (!w.classList.contains('brk')) bad.push(`pomodoro ${sz.w}x${sz.h}@${scaleMode}: skip did not enter break`);
              clickElCenter(skip);
            }
          } else if (type === 'timer') {
            const firstChip = w.querySelector('.chip-btn');
            clickElCenter(firstChip);
            await new Promise((r) => setTimeout(r, 20));
            scaleSubtreeTextZoom(w);
            if (!w.classList.contains('run')) bad.push(`timer ${sz.w}x${sz.h}@${scaleMode}: preset 1m did not start timer`);
            inspectState('run');
            const dial = w.querySelector('.g-dial');
            const val = w.querySelector('.g-val');
            const dRect = dial?.getBoundingClientRect();
            if (!dRect || dRect.width < 20 || dRect.height < 20 || !/^(1:00|0:5\d)$/.test(val?.textContent || '')) {
              bad.push(`timer(run) ${sz.w}x${sz.h}@${scaleMode}: active dial/time not visible (${dRect?.width}x${dRect?.height}, "${val?.textContent}")`);
            }
            const clearBtn = w.querySelector('.pb:not(.main)');
            clickElCenter(clearBtn);
            await new Promise((r) => setTimeout(r, 20));
            if (w.classList.contains('run') || !w.querySelector('.chip-btn')) {
              bad.push(`timer ${sz.w}x${sz.h}@${scaleMode}: clear did not return to presets`);
            }
          }
        }
      }
      return bad;
    }, { sizesByType, scaleMode, dfValueFontByTypeSize, dfTitleMinWidthByTypeSize });

    expect(failures, `non-regression, >=48x48 hit areas & real actions at ${scaleMode}`).toEqual([]);
  }
});

test('every function of counter, stopwatch, pomodoro, and volume is reachable across all matrix sizes (via >= 48x48 visible button or >= 48x48 long-press/keyboard action menu) and works without accidental reset on long-press alone', async ({ page }) => {
  await page.setViewportSize({ width: 780, height: 360 });
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      shortcuts: [],
      display: { language: 'en', idleReturnSec: 0 },
      pages: [{ id: 'p', title: 'P', enabled: true, widgets: [] }],
    }));
  });
  await page.goto('/panel/');
  await page.mouse.click(10, 10);

  const failures = await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    main.cfg.night = { enabled: false };
    document.body.classList.remove('night');
    main.cfg.display = { ...(main.cfg.display || {}), idleReturnSec: 0, appearance: { fontScale: 100 } };
    main.applyDisplay();

    const measureRealHitArea = (el) => {
      const r = el.getBoundingClientRect();
      const cx = r.left + r.width / 2;
      const cy = r.top + r.height / 2;
      let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
      const x0 = Math.floor(r.left - 38), x1 = Math.ceil(r.right + 38);
      const y0 = Math.floor(r.top - 38), y1 = Math.ceil(r.bottom + 38);
      for (let x = x0; x <= x1; x += 1) {
        const hit = document.elementFromPoint(x + 0.5, cy);
        if (hit && el.contains(hit)) {
          if (x < minX) minX = x;
          if (x + 1 > maxX) maxX = x + 1;
        }
      }
      for (let y = y0; y <= y1; y += 1) {
        const hit = document.elementFromPoint(cx, y + 0.5);
        if (hit && el.contains(hit)) {
          if (y < minY) minY = y;
          if (y + 1 > maxY) maxY = y + 1;
        }
      }
      return {
        realW: minX <= maxX ? maxX - minX : 0,
        realH: minY <= maxY ? maxY - minY : 0,
      };
    };

    const isVisible = (el) => {
      if (!el || el.closest('[hidden]')) return false;
      const cs = getComputedStyle(el);
      return cs.display !== 'none' && cs.visibility !== 'hidden' && el.getBoundingClientRect().width > 0;
    };

    const triggerLongPress = async (w) => {
      const r = w.getBoundingClientRect();
      const x = r.left + 12;
      const y = r.top + r.height / 2;
      w.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, clientX: x, clientY: y, button: 0 }));
      await new Promise((res) => setTimeout(res, 530));
      w.dispatchEvent(new PointerEvent('pointerup', { bubbles: true, clientX: x, clientY: y, button: 0 }));
      await new Promise((res) => setTimeout(res, 20));
    };

    const clickMenuItem = (item) => {
      const r = item.getBoundingClientRect();
      const cx = r.left + r.width / 2;
      const cy = r.top + r.height / 2;
      item.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, clientX: cx, clientY: cy, button: 0 }));
      item.dispatchEvent(new PointerEvent('pointerup', { bubbles: true, clientX: cx, clientY: cy, button: 0 }));
      item.click();
    };

    const checkMenuSpec = (menu, tag) => {
      if (!menu) return;
      const ariaLbl = (menu.getAttribute('aria-label') || '').trim();
      if (!ariaLbl || ariaLbl === 'CounterReset' || ariaLbl === 'Focus' || /^w\./.test(ariaLbl)) {
        bad.push(`${tag}: invalid menu aria-label "${ariaLbl}"`);
      }
      const bg = getComputedStyle(menu).backgroundColor;
      if (!bg.startsWith('rgb(') || bg.includes('rgba(')) {
        bad.push(`${tag}: menu background is not 100% opaque (${bg})`);
      }
      const mr = menu.getBoundingClientRect();
      if (mr.left < 0 || mr.top < 0 || mr.right > window.innerWidth || mr.bottom > window.innerHeight) {
        bad.push(`${tag}: menu box (${mr.left.toFixed(1)},${mr.top.toFixed(1)}..${mr.right.toFixed(1)},${mr.bottom.toFixed(1)}) outside viewport (${window.innerWidth}x${window.innerHeight})`);
      }
    };

    const bad = [];
    const matrix = {
      counter: [{ w: 2, h: 2 }, { w: 3, h: 1 }, { w: 3, h: 2 }, { w: 4, h: 2 }, { w: 4, h: 3 }, { w: 6, h: 2 }, { w: 3, h: 4 }, { w: 5, h: 6 }, { w: 12, h: 6 }],
      stopwatch: [{ w: 2, h: 2 }, { w: 3, h: 1 }, { w: 3, h: 2 }, { w: 4, h: 2 }, { w: 4, h: 3 }, { w: 6, h: 2 }, { w: 3, h: 4 }, { w: 5, h: 6 }, { w: 12, h: 6 }],
      pomodoro: [{ w: 2, h: 2 }, { w: 3, h: 1 }, { w: 3, h: 2 }, { w: 4, h: 2 }, { w: 4, h: 3 }, { w: 5, h: 6 }, { w: 6, h: 2 }, { w: 6, h: 4 }, { w: 12, h: 6 }],
      volume: [{ w: 2, h: 2 }, { w: 3, h: 1 }, { w: 3, h: 2 }, { w: 4, h: 2 }, { w: 4, h: 3 }, { w: 6, h: 2 }, { w: 3, h: 4 }, { w: 5, h: 6 }, { w: 12, h: 6 }],
    };

    main.cfg.night = { enabled: false };
    for (const [type, sizes] of Object.entries(matrix)) {
      for (const sz of sizes) {
        const tag = `${type} ${sz.w}x${sz.h}`;
        for (const k of Object.keys(localStorage)) {
          if (k !== 'pb-demo-config') localStorage.removeItem(k);
        }
        main.cfg.pages = [{ id: 'act', title: tag, enabled: true, widgets: [{ id: 'w1', type, x: 0, y: 0, w: sz.w, h: sz.h, options: {} }] }];
        localStorage.setItem('pb-demo-config', JSON.stringify(main.cfg));
        main.buildLayout();
        main.setActive();
        await new Promise((r) => setTimeout(r, 35));

        const w = document.querySelector('#pager > .page .w');
        const focusEl = w.querySelector('.ct-n, .sw-t, .g-val, .vb-v');

        if (type === 'counter') {
          const num = w.querySelector('.ct-n');
          const minus = w.querySelector('.pb:not(.main)');
          const plus = w.querySelector('.pb.main');
          const reset = w.querySelector('.mini-btn');
          plus.click();
          plus.click();
          if (num.textContent !== '2') bad.push(`${tag}: plus x2 gave ${num.textContent}`);
          minus.click();
          if (num.textContent !== '1') bad.push(`${tag}: minus gave ${num.textContent}`);

          if (isVisible(reset)) {
            if (focusEl.hasAttribute('role') || focusEl.hasAttribute('tabindex') || focusEl.hasAttribute('aria-haspopup')) {
              bad.push(`${tag}: focusEl should NOT have role/tabindex/aria-haspopup when all controls are visible`);
            }
            const m = measureRealHitArea(reset);
            if (m.realW < 48 || m.realH < 48) bad.push(`${tag}: visible Reset realHitArea=${m.realW}x${m.realH} < 48x48`);
            reset.click();
            if (num.textContent !== '0') bad.push(`${tag}: visible Reset did not reset to 0`);
          } else {
            if (focusEl.getAttribute('role') !== 'button' || focusEl.getAttribute('tabindex') !== '0' || focusEl.getAttribute('aria-haspopup') !== 'menu') {
              bad.push(`${tag}: focusEl must have role="button", tabindex="0" and aria-haspopup="menu" when secondary controls are hidden`);
            }
            // Long press (~500ms) opens menu WITHOUT resetting directly!
            await triggerLongPress(w);
            const menu = document.querySelector('.w-action-menu');
            if (!menu) {
              bad.push(`${tag}: long-press did not open action menu`);
              continue;
            }
            checkMenuSpec(menu, tag);
            if (num.textContent !== '1') {
              bad.push(`${tag}: long-press alone reset value to ${num.textContent} without clicking menu item!`);
            }
            // Test Escape closes menu without resetting
            document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
            await new Promise((r) => setTimeout(r, 15));
            if (document.querySelector('.w-action-menu')) bad.push(`${tag}: Escape did not close action menu`);
            if (num.textContent !== '1') bad.push(`${tag}: Escape changed value to ${num.textContent}`);

            // Test keyboard activation on focusable value element (.ct-n)
            num.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
            await new Promise((r) => setTimeout(r, 20));
            const menuKb = document.querySelector('.w-action-menu');
            if (!menuKb) bad.push(`${tag}: Enter on .ct-n did not open action menu`);
            // Test outside pointerdown closes menu
            document.body.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, clientX: 5, clientY: 5 }));
            await new Promise((r) => setTimeout(r, 15));
            if (document.querySelector('.w-action-menu')) bad.push(`${tag}: outside tap did not close action menu`);

            // Open again and click Reset item with a fresh pointerdown+click
            await triggerLongPress(w);
            const item = document.querySelector('.w-action-item');
            if (!item) { bad.push(`${tag}: missing .w-action-item`); continue; }
            const m = measureRealHitArea(item);
            if (m.realW < 48 || m.realH < 48) bad.push(`${tag}: menu item realHitArea=${m.realW}x${m.realH} < 48x48`);
            if (!(item.getAttribute('aria-label') || '').trim()) bad.push(`${tag}: menu item missing aria-label`);
            clickMenuItem(item);
            if (num.textContent !== '0') bad.push(`${tag}: menu Reset item did not reset counter to 0 (got ${num.textContent})`);
          }
        } else if (type === 'stopwatch') {
          const startBtn = w.querySelector('.pb.main');
          const secBtn = w.querySelector('.pb:not(.main)');
          const lapsEl = w.querySelector('.sw-laps');

          if (isVisible(secBtn)) {
            if (focusEl.hasAttribute('role') || focusEl.hasAttribute('tabindex') || focusEl.hasAttribute('aria-haspopup')) {
              bad.push(`${tag}: focusEl should NOT have role/tabindex/aria-haspopup when all controls are visible`);
            }
            const m = measureRealHitArea(secBtn);
            if (m.realW < 48 || m.realH < 48) bad.push(`${tag}: visible Lap/Restart realHitArea=${m.realW}x${m.realH} < 48x48`);
            startBtn.click();
            if (!w.classList.contains('run')) bad.push(`${tag}: Start did not start stopwatch`);
            await new Promise((r) => setTimeout(r, 25));
            secBtn.click(); // Lap while running
            if (lapsEl.children.length !== 1) bad.push(`${tag}: visible Lap did not record lap (got ${lapsEl.children.length})`);
            startBtn.click(); // Pause
            secBtn.click(); // Restart while paused
            if (lapsEl.children.length !== 0 || w.querySelector('.sw-t')?.textContent !== '0:00.00' || w.classList.contains('run')) {
              bad.push(`${tag}: visible Restart did not reset stopwatch and stay stopped`);
            }
          } else {
            if (focusEl.getAttribute('role') !== 'button' || focusEl.getAttribute('tabindex') !== '0' || focusEl.getAttribute('aria-haspopup') !== 'menu') {
              bad.push(`${tag}: focusEl must have role="button", tabindex="0" and aria-haspopup="menu" when secondary controls are hidden`);
            }
            // PO-9: When stopped, Lap item in menu must be disabled (disabled + aria-disabled="true")
            await triggerLongPress(w);
            const menuStopped = document.querySelector('.w-action-menu');
            checkMenuSpec(menuStopped, tag);
            const itemsStopped = [...document.querySelectorAll('.w-action-item')];
            if (itemsStopped.length < 2) { bad.push(`${tag}: stopwatch menu should have Lap and Restart items`); continue; }
            if (!itemsStopped[0].disabled || itemsStopped[0].getAttribute('aria-disabled') !== 'true') {
              bad.push(`${tag}: Lap menu item must be disabled when stopwatch is stopped`);
            }
            document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
            await new Promise((r) => setTimeout(r, 15));

            // Start stopwatch -> Lap becomes enabled!
            startBtn.click();
            if (!w.classList.contains('run')) bad.push(`${tag}: Start did not start stopwatch`);
            await new Promise((r) => setTimeout(r, 25));

            await triggerLongPress(w);
            const itemsRun = [...document.querySelectorAll('.w-action-item')];
            for (const it of itemsRun) {
              const m = measureRealHitArea(it);
              if (m.realW < 48 || m.realH < 48) bad.push(`${tag}: menu item "${it.textContent}" real=${m.realW}x${m.realH} < 48x48`);
            }
            if (itemsRun[0].disabled) bad.push(`${tag}: Lap menu item must be enabled while stopwatch is running`);
            clickMenuItem(itemsRun[0]); // Lap while running
            if (lapsEl.children.length !== 1) bad.push(`${tag}: menu Lap did not record lap (got ${lapsEl.children.length})`);

            // PO-9: Restart while running resets time & laps AND continues running!
            await triggerLongPress(w);
            const itemsRestartRun = [...document.querySelectorAll('.w-action-item')];
            clickMenuItem(itemsRestartRun[1]);
            if (lapsEl.children.length !== 0 || !w.classList.contains('run')) {
              bad.push(`${tag}: Restart while running must clear laps and continue running`);
            }
            await new Promise((r) => setTimeout(r, 25));

            // Pause, then Restart while stopped resets time & laps AND stays stopped!
            startBtn.click();
            if (w.classList.contains('run')) bad.push(`${tag}: Pause did not stop stopwatch`);
            await triggerLongPress(w);
            const items2 = [...document.querySelectorAll('.w-action-item')];
            clickMenuItem(items2[1]);
            if (lapsEl.children.length !== 0 || w.querySelector('.sw-t')?.textContent !== '0:00.00' || w.classList.contains('run')) {
              bad.push(`${tag}: menu Restart while stopped did not reset stopwatch and stay stopped`);
            }
          }
        } else if (type === 'pomodoro') {
          const pbs = w.querySelectorAll('.pb');
          const restart = pbs[0], start = pbs[1], skip = pbs[2];
          start.click();
          if (!w.classList.contains('run')) bad.push(`${tag}: Start did not start pomodoro`);
          restart.click();
          if (w.classList.contains('run')) bad.push(`${tag}: Restart did not stop pomodoro`);

          if (isVisible(skip)) {
            if (focusEl.hasAttribute('role') || focusEl.hasAttribute('tabindex') || focusEl.hasAttribute('aria-haspopup')) {
              bad.push(`${tag}: focusEl should NOT have role/tabindex/aria-haspopup when all controls are visible`);
            }
            const m = measureRealHitArea(skip);
            if (m.realW < 48 || m.realH < 48) bad.push(`${tag}: visible Skip realHitArea=${m.realW}x${m.realH} < 48x48`);
            skip.click();
            if (!w.classList.contains('brk')) bad.push(`${tag}: visible Skip did not enter break`);
            skip.click();
          } else {
            if (focusEl.getAttribute('role') !== 'button' || focusEl.getAttribute('tabindex') !== '0' || focusEl.getAttribute('aria-haspopup') !== 'menu') {
              bad.push(`${tag}: focusEl must have role="button", tabindex="0" and aria-haspopup="menu" when secondary controls are hidden`);
            }
            await triggerLongPress(w);
            const menu = document.querySelector('.w-action-menu');
            checkMenuSpec(menu, tag);
            const item = document.querySelector('.w-action-item');
            if (!item) { bad.push(`${tag}: pomodoro menu did not open on long-press`); continue; }
            const m = measureRealHitArea(item);
            if (m.realW < 48 || m.realH < 48) bad.push(`${tag}: pomodoro menu Skip real=${m.realW}x${m.realH} < 48x48`);
            clickMenuItem(item);
            if (!w.classList.contains('brk')) bad.push(`${tag}: menu Skip did not enter break`);
            await triggerLongPress(w);
            const item2 = document.querySelector('.w-action-item');
            if (item2) clickMenuItem(item2);
          }
        } else if (type === 'volume') {
          const pbs = w.querySelectorAll('.pb');
          if (isVisible(pbs[1]) && isVisible(pbs[2])) {
            if (focusEl.hasAttribute('role') || focusEl.hasAttribute('tabindex') || focusEl.hasAttribute('aria-haspopup')) {
              bad.push(`${tag}: focusEl should NOT have role/tabindex/aria-haspopup when all controls are visible`);
            }
          } else {
            if (focusEl.getAttribute('role') !== 'button' || focusEl.getAttribute('tabindex') !== '0' || focusEl.getAttribute('aria-haspopup') !== 'menu') {
              bad.push(`${tag}: focusEl must have role="button", tabindex="0" and aria-haspopup="menu" when secondary controls are hidden`);
            }
            await triggerLongPress(w);
            const menu = document.querySelector('.w-action-menu');
            checkMenuSpec(menu, tag);
            const items = [...document.querySelectorAll('.w-action-item')];
            if (items.length < 2) bad.push(`${tag}: volume menu should have Vol- and Vol+`);
            document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
            await new Promise((r) => setTimeout(r, 15));
          }
        }
      }
    }

    // PO-1: Raw touch long-press test (touchstart + pointerdown -> wait 550ms -> touchend + pointerup + click on item under finger)
    // must NEVER activate the menu item under the finger or close the menu on release!
    const rawTouchTargets = [
      { type: 'counter', w: 2, h: 2 },
      { type: 'stopwatch', w: 3, h: 1 },
      { type: 'stopwatch', w: 3, h: 2 },
      { type: 'pomodoro', w: 3, h: 2 },
      { type: 'volume', w: 2, h: 2 },
      { type: 'volume', w: 3, h: 1 },
    ];
    for (const t of rawTouchTargets) {
      const tag = `raw-touch ${t.type} ${t.w}x${t.h}`;
      for (const k of Object.keys(localStorage)) {
        if (k !== 'pb-demo-config') localStorage.removeItem(k);
      }
      main.cfg.pages = [{ id: 'rt', title: tag, enabled: true, widgets: [{ id: 'w1', type: t.type, x: 0, y: 0, w: t.w, h: t.h, options: {} }] }];
      localStorage.setItem('pb-demo-config', JSON.stringify(main.cfg));
      main.buildLayout();
      main.setActive();
      await new Promise((r) => setTimeout(r, 35));

      const w = document.querySelector('#pager > .page .w');
      if (t.type === 'counter') {
        w.querySelector('.pb.main').click();
        if (w.querySelector('.ct-n').textContent !== '1') bad.push(`${tag}: setup increment failed`);
      }

      const wr = w.getBoundingClientRect();
      const x = wr.left + 14;
      const y = wr.top + wr.height / 2;

      try {
        const touchObj = new Touch({ identifier: 1, target: w, clientX: x, clientY: y, pageX: x, pageY: y });
        w.dispatchEvent(new TouchEvent('touchstart', { bubbles: true, cancelable: true, touches: [touchObj], targetTouches: [touchObj], changedTouches: [touchObj] }));
      } catch (_) {}
      w.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, cancelable: true, pointerType: 'touch', clientX: x, clientY: y, button: 0 }));

      await new Promise((r) => setTimeout(r, 550));
      const menu = document.querySelector('.w-action-menu');
      if (!menu) {
        bad.push(`${tag}: menu did not open after 550ms hold`);
        continue;
      }

      // Now simulate finger release (touchend + pointerup + synthetic click) right on the first menu item!
      const firstItem = menu.querySelector('.w-action-item');
      const ir = firstItem.getBoundingClientRect();
      const ix = ir.left + ir.width / 2;
      const iy = ir.top + ir.height / 2;
      try {
        const touchEndObj = new Touch({ identifier: 1, target: firstItem, clientX: ix, clientY: iy, pageX: ix, pageY: iy });
        firstItem.dispatchEvent(new TouchEvent('touchend', { bubbles: true, cancelable: true, touches: [], targetTouches: [], changedTouches: [touchEndObj] }));
      } catch (_) {}
      firstItem.dispatchEvent(new PointerEvent('pointerup', { bubbles: true, cancelable: true, pointerType: 'touch', clientX: ix, clientY: iy, button: 0 }));
      firstItem.dispatchEvent(new MouseEvent('mouseup', { bubbles: true, cancelable: true, clientX: ix, clientY: iy, button: 0 }));
      firstItem.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, detail: 1, clientX: ix, clientY: iy, button: 0 }));

      await new Promise((r) => setTimeout(r, 25));
      if (!document.querySelector('.w-action-menu')) {
        bad.push(`${tag}: releasing finger closed the menu or triggered the item under finger!`);
      }
      if (t.type === 'counter' && w.querySelector('.ct-n').textContent !== '1') {
        bad.push(`${tag}: releasing finger accidentally reset counter to ${w.querySelector('.ct-n').textContent}!`);
      }
      if (t.type === 'pomodoro' && w.classList.contains('brk')) {
        bad.push(`${tag}: releasing finger accidentally skipped pomodoro phase!`);
      }

      // Clean up menu before next iteration
      document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
      await new Promise((r) => setTimeout(r, 15));
    }

    return bad;
  });

  expect(failures).toEqual([]);
});

test('real CDP touch long-press (Input.dispatchTouchEvent) opens action menu without activating item on release, and next tap activates item', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { language: 'it', idleReturnSec: 0 },
      pages: [{ id: 'cdp', title: 'CDP Touch', enabled: true, widgets: [] }],
    }));
  });

  await page.goto('/panel/');
  await expect(page.locator('#pager')).toBeVisible();

  const client = await page.context().newCDPSession(page);
  const cases = [
    { type: 'counter', w: 2, h: 2 },
    { type: 'counter', w: 3, h: 2 },
    { type: 'pomodoro', w: 2, h: 2 },
    { type: 'pomodoro', w: 3, h: 2 },
    { type: 'volume', w: 2, h: 2 },
    { type: 'volume', w: 3, h: 1 },
    { type: 'stopwatch', w: 3, h: 1 },
    { type: 'stopwatch', w: 3, h: 2 },
  ];

  let idx = 0;
  for (const c of cases) {
    idx++;
    const tag = `${c.type} ${c.w}x${c.h}`;
    // First configure widget and find the exact coordinates of the first .w-action-item
    const targetPoint = await page.evaluate(async ({ type, w, h, tag, idx }) => {
      const main = await import('/panel/main.js');
      if (type === 'volume') {
        await main.api('/volume?level=42', 'POST').catch(() => {});
        if (main.D?.state?.audio) {
          main.D.state.audio.volume = 42;
          main.D.state.audio.muted = false;
        }
      }
      for (const k of Object.keys(localStorage)) {
        if (k !== 'pb-demo-config') localStorage.removeItem(k);
      }
      main.cfg.night = { enabled: false };
      document.getElementById('night')?.removeAttribute('style');
      document.getElementById('night')?.setAttribute('hidden', '');
      main.cfg.pages = [{ id: `cdp${idx}`, title: tag, enabled: true, widgets: [{ id: `w${idx}`, type, x: 0, y: 0, w, h, options: type === 'pomodoro' ? { focus: 25 + idx } : {} }] }];
      localStorage.setItem('pb-demo-config', JSON.stringify(main.cfg));
      main.buildLayout();
      main.setActive();
      await new Promise((r) => setTimeout(r, 40));

      const card = document.querySelector('#pager > .page .w');
      if (type === 'counter') {
        const plus = card.querySelector('.pb.main');
        plus.click();
        plus.click();
        plus.click();
      } else if (type === 'stopwatch') {
        card.querySelector('.pb.main').click();
        await new Promise((r) => setTimeout(r, 30));
      }

      // Briefly open menu via keyboard to measure exact center of first .w-action-item
      const focusEl = card.querySelector('.ct-n, .sw-t, .g-val, .vb-v');
      focusEl.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
      await new Promise((r) => setTimeout(r, 20));
      const item = document.querySelector('.w-action-item');
      const ir = item.getBoundingClientRect();
      // Pick a point inside .w-action-item where document.elementFromPoint (when menu is closed) is inside card and NOT a button/.vb
      let px = Math.round(ir.left + ir.width / 2);
      let py = Math.round(ir.top + ir.height / 2);
      document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
      await new Promise((r) => setTimeout(r, 30));
      let found = false;
      for (const candY of [ir.top + 8, ir.top + ir.height / 2, ir.bottom - 8]) {
        for (const candX of [ir.left + 12, ir.left + ir.width / 2, ir.right - 12]) {
          const hit = document.elementFromPoint(candX, candY);
          const hitBtn = hit?.closest('button, .vb, input, select, textarea, a[href]');
          if (hit && card.contains(hit) && (!hitBtn || hitBtn === focusEl)) {
            px = Math.round(candX);
            py = Math.round(candY);
            found = true;
            break;
          }
        }
        if (found) break;
      }
      if (!found) {
        const cr = card.getBoundingClientRect();
        px = Math.round(cr.left + 14);
        py = Math.round(cr.top + 14);
      }
      const initialVol = card.querySelector('.vb-v')?.textContent || '42%';
      return { x: px, y: py, initialVol };
    }, { ...c, tag, idx });

    // Dispatch real CDP touchStart -> hold 600ms -> touchEnd at the exact same point (on top of .w-action-item!)
    await client.send('Input.dispatchTouchEvent', {
      type: 'touchStart',
      touchPoints: [{ x: targetPoint.x, y: targetPoint.y, radiusX: 2, radiusY: 2, force: 1, id: 1 }],
    });
    await page.waitForTimeout(600);
    const midHold = await page.evaluate(() => Boolean(document.querySelector('.w-action-menu')));
    await client.send('Input.dispatchTouchEvent', {
      type: 'touchEnd',
      touchPoints: [],
    });
    await page.waitForTimeout(120);

    const afterRelease = await page.evaluate(({ type }) => {
      const card = document.querySelector('#pager > .page .w');
      const menu = document.querySelector('.w-action-menu');
      const focusEl = card.querySelector('.ct-n, .sw-t, .g-val, .vb-v');
      const focusAria = focusEl?.getAttribute('aria-label') || '';
      const menuAria = menu?.getAttribute('aria-label') || '';
      return {
        menuOpen: Boolean(menu),
        menuAria,
        focusAria,
        focusRole: focusEl?.getAttribute('role'),
        counterVal: card.querySelector('.ct-n')?.textContent,
        pomoBrk: card.classList.contains('brk'),
        volVal: card.querySelector('.vb-v')?.textContent,
        swLaps: card.querySelector('.sw-laps')?.children.length ?? 0,
      };
    }, c);

    expect(afterRelease.menuOpen, `${tag}: menu must remain open after CDP touchEnd`).toBe(true);
    expect(afterRelease.menuAria, `${tag}: menu aria-label must not contain raw key`).not.toMatch(/^w\./);
    expect(afterRelease.focusAria, `${tag}: focusEl aria-label must not contain raw key`).not.toMatch(/w\./);
    expect(afterRelease.focusRole, `${tag}: focusEl must have role="button"`).toBe('button');
    if (c.type === 'counter') expect(afterRelease.counterVal, `${tag}: counter must stay 3 after long-press release`).toBe('3');
    if (c.type === 'pomodoro') expect(afterRelease.pomoBrk, `${tag}: pomodoro must stay in Focus after long-press release`).toBe(false);
    if (c.type === 'volume') expect(afterRelease.volVal, `${tag}: volume must stay ${targetPoint.initialVol} after long-press release`).toBe(targetPoint.initialVol);
    if (c.type === 'stopwatch') expect(afterRelease.swLaps, `${tag}: stopwatch must have 0 laps after long-press release`).toBe(0);

    // Now tap the first .w-action-item with a real CDP touch tap (touchStart + touchEnd) and verify it activates on first tap!
    const itemCenter = await page.evaluate(() => {
      const item = document.querySelector('.w-action-item');
      const r = item.getBoundingClientRect();
      return { x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2) };
    });
    await client.send('Input.dispatchTouchEvent', {
      type: 'touchStart',
      touchPoints: [{ x: itemCenter.x, y: itemCenter.y, radiusX: 2, radiusY: 2, force: 1, id: 2 }],
    });
    await page.waitForTimeout(30);
    await client.send('Input.dispatchTouchEvent', {
      type: 'touchEnd',
      touchPoints: [],
    });
    await page.waitForTimeout(220);

    const afterTap = await page.evaluate(({ type }) => {
      const card = document.querySelector('#pager > .page .w');
      return {
        menuOpen: Boolean(document.querySelector('.w-action-menu')),
        counterVal: card.querySelector('.ct-n')?.textContent,
        pomoBrk: card.classList.contains('brk'),
        volVal: card.querySelector('.vb-v')?.textContent,
        swLaps: card.querySelector('.sw-laps')?.children.length ?? 0,
      };
    }, c);

    expect(afterTap.menuOpen, `${tag}: menu must close after tapping item`).toBe(false);
    if (c.type === 'counter') expect(afterTap.counterVal, `${tag}: tapping Reset must reset counter to 0`).toBe('0');
    if (c.type === 'pomodoro') expect(afterTap.pomoBrk, `${tag}: tapping Skip must switch pomodoro to Break`).toBe(true);
    if (c.type === 'volume') {
      const expVol = `${parseInt(targetPoint.initialVol, 10) - 5}%`;
      expect(afterTap.volVal, `${tag}: tapping Vol- must decrease volume to ${expVol}`).toBe(expVol);
      await page.evaluate((v) => {
        if (window.__demoState?.audio) window.__demoState.audio.volume = v;
      }, parseInt(expVol, 10));
    }
    if (c.type === 'stopwatch') expect(afterTap.swLaps, `${tag}: tapping Lap must record 1 lap`).toBe(1);
  }
});

test('right-click (contextmenu) on both the focusable value [role="button"] and the card opens the action menu across all widgets/sizes with menus at 100%, 130% app, and 130% system, and Chromium AXTree exposes localized title + live value on role="button"', async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false },
      rules: [],
      display: { language: 'en', idleReturnSec: 0 },
      pages: [{ id: 'ctx', title: 'ContextMenu & AX', enabled: true, widgets: [] }],
    }));
  });

  await page.goto('/panel/');
  await expect(page.locator('#pager')).toBeVisible();

  // 1. Verify contextmenu (both on focusEl [role="button"] and on card) across all widgets & sizes with menus at 100%, 130% app, and 130% system
  const ctxFailures = await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    const bad = [];
    const menuMatrix = {
      counter: [{ w: 2, h: 2 }, { w: 3, h: 1 }, { w: 3, h: 2 }, { w: 4, h: 2 }],
      stopwatch: [{ w: 3, h: 1 }, { w: 3, h: 2 }, { w: 4, h: 2 }],
      pomodoro: [{ w: 2, h: 2 }, { w: 3, h: 1 }, { w: 3, h: 2 }, { w: 4, h: 3 }],
      volume: [{ w: 2, h: 2 }, { w: 3, h: 1 }],
    };
    let seq = 0;
    main.cfg.night = { enabled: false };
    for (const scaleMode of ['100%', 'app-130%', 'sys-textzoom-130%']) {
      main.cfg.appearance = scaleMode === 'app-130%' ? { fontScale: 130 } : {};
      for (const [type, sizes] of Object.entries(menuMatrix)) {
        for (const sz of sizes) {
          seq++;
          const tag = `${type} ${sz.w}x${sz.h}@${scaleMode}`;
          main.cfg.pages = [{ id: `cm${seq}`, title: tag, enabled: true, widgets: [{ id: `w${seq}`, type, x: 0, y: 0, w: sz.w, h: sz.h, options: {} }] }];
          localStorage.setItem('pb-demo-config', JSON.stringify(main.cfg));
          main.buildLayout();
          main.setActive();
          await new Promise((r) => setTimeout(r, 30));

          const w = document.querySelector('#pager > .page .w');
          if (scaleMode === 'sys-textzoom-130%') {
            for (const el of [w, ...w.querySelectorAll('*')]) {
              if (el.matches('svg, svg *')) continue;
              const px = parseFloat(getComputedStyle(el).fontSize);
              if (px > 0) el.style.fontSize = `${px * 1.3}px`;
            }
          }

          const focusEl = w.querySelector('.ct-n, .sw-t, .g-val, .vb-v');
          if (!focusEl || focusEl.getAttribute('role') !== 'button' || focusEl.getAttribute('aria-haspopup') !== 'menu') {
            bad.push(`${tag}: focusEl missing role="button" or aria-haspopup="menu"`);
            continue;
          }

          // Right-click directly on focusEl ([role="button"])
          const fr = focusEl.getBoundingClientRect();
          focusEl.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: fr.left + fr.width / 2, clientY: fr.top + fr.height / 2, button: 2 }));
          await new Promise((r) => setTimeout(r, 15));
          if (!document.querySelector('.w-action-menu')) {
            bad.push(`${tag}: contextmenu on focusEl [role="button"] did NOT open menu`);
          }
          document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
          await new Promise((r) => setTimeout(r, 15));

          // Right-click on card background
          const wr = w.getBoundingClientRect();
          w.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: wr.left + 6, clientY: wr.top + 6, button: 2 }));
          await new Promise((r) => setTimeout(r, 15));
          if (!document.querySelector('.w-action-menu')) {
            bad.push(`${tag}: contextmenu on card did NOT open menu`);
          }
          document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
          await new Promise((r) => setTimeout(r, 15));
        }
      }
    }
    return bad;
  });
  expect(ctxFailures).toEqual([]);

  // 2. Verify via CDP Accessibility.getFullAXTree that the role="button" node includes BOTH localized title AND current live value, and updates dynamically when the value changes!
  const client = await page.context().newCDPSession(page);
  await client.send('Accessibility.enable');

  const getButtonAxNames = async () => {
    const { nodes } = await client.send('Accessibility.getFullAXTree');
    return nodes
      .filter((n) => n.role?.value === 'button' && n.name?.value)
      .map((n) => n.name.value);
  };

  // Mount counter 2x2, volume 2x2, pomodoro 2x2, stopwatch 3x2 together on one page in English
  await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    await main.api('/volume?level=42', 'POST').catch(() => {});
    if (main.D?.state?.audio) { main.D.state.audio.volume = 42; main.D.state.audio.muted = false; }
    for (const k of Object.keys(localStorage)) {
      if (k !== 'pb-demo-config') localStorage.removeItem(k);
    }
    main.cfg.appearance = {};
    main.cfg.display = { ...main.cfg.display, language: 'en' };
    window.PhoneBoxI18n.setLang('en');
    main.cfg.pages = [{
      id: 'axpage',
      title: 'AX Tree',
      enabled: true,
      widgets: [
        { id: 'w-ct', type: 'counter', x: 0, y: 0, w: 2, h: 2, options: {} },
        { id: 'w-vol', type: 'volume', x: 2, y: 0, w: 2, h: 2, options: {} },
        { id: 'w-pomo', type: 'pomodoro', x: 4, y: 0, w: 2, h: 2, options: { focus: 25 } },
        { id: 'w-sw', type: 'stopwatch', x: 6, y: 0, w: 3, h: 2, options: {} },
      ],
    }];
    localStorage.setItem('pb-demo-config', JSON.stringify(main.cfg));
    main.buildLayout();
    main.setActive();
    main.tick();
    await new Promise((r) => setTimeout(r, 60));
    // Increment counter to 3
    const ctPlus = document.querySelector('.w-counter .pb.main');
    ctPlus.click(); ctPlus.click(); ctPlus.click();
    await new Promise((r) => setTimeout(r, 30));
  });

  const namesBefore = await getButtonAxNames();
  expect(namesBefore).toContain('Counter, 3');
  expect(namesBefore).toContain('Volume, 42%');
  expect(namesBefore.some((n) => /^Pomodoro, Focus 25:00$/.test(n))).toBe(true);
  expect(namesBefore).toContain('Stopwatch, 0:00.00');

  // Now mutate each widget's value without rebuilding the DOM and verify the AX tree updates!
  await page.evaluate(async () => {
    document.querySelector('.w-counter .pb.main').click(); // 3 -> 4
    // Volume down via action menu (42% -> 37%)
    const volFocus = document.querySelector('.w-volume .vb-v');
    volFocus.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    await new Promise((r) => setTimeout(r, 20));
    document.querySelector('.w-action-item').click();
    await new Promise((r) => setTimeout(r, 80));
    // Pomodoro skip via action menu (Focus -> Break)
    const pomoFocus = document.querySelector('.w-pomodoro .g-val');
    pomoFocus.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    await new Promise((r) => setTimeout(r, 20));
    document.querySelector('.w-action-item').click();
    await new Promise((r) => setTimeout(r, 50));
  });

  const namesAfter = await getButtonAxNames();
  expect(namesAfter).toContain('Counter, 4');
  expect(namesAfter).toContain('Volume, 37%');
  expect(namesAfter.some((n) => /^Pomodoro, Break 0?5:00$/.test(n))).toBe(true);

  // 3. Verify Stopwatch accessible name behavior via CDP AXTree:
  // - When stopped/paused: includes current value ('Stopwatch, 0:00.00' / 'Stopwatch, 0:00.xx')
  // - While running: stays stable as 'Stopwatch, running' across ticks (does NOT re-announce every hundredth of a second) and has NO aria-live
  // - When menu is opened while running (or when paused): includes the current elapsed value!
  const swHasAriaLive = await page.evaluate(() => document.querySelector('.w-stopwatch .sw-t')?.hasAttribute('aria-live') || false);
  expect(swHasAriaLive).toBe(false);

  await page.evaluate(async () => {
    document.querySelector('.w-stopwatch .pb.main').click(); // Start stopwatch
    await new Promise((r) => setTimeout(r, 80));
  });
  const namesRunning1 = await getButtonAxNames();
  expect(namesRunning1).toContain('Stopwatch, running');
  await page.waitForTimeout(120);
  const namesRunning2 = await getButtonAxNames();
  expect(namesRunning2).toContain('Stopwatch, running');

  // Open stopwatch action menu while running -> accessible name on .sw-t and menu aria-label include the current elapsed time!
  const menuOpenLabels = await page.evaluate(async () => {
    const swFocus = document.querySelector('.w-stopwatch .sw-t');
    swFocus.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    await new Promise((r) => setTimeout(r, 20));
    const menuAria = document.querySelector('.w-action-menu')?.getAttribute('aria-label') || '';
    const focusAria = swFocus.getAttribute('aria-label') || '';
    return { menuAria, focusAria };
  });
  expect(menuOpenLabels.focusAria).toMatch(/^Stopwatch, \d+:\d{2}\.\d{1,2}$/);
  expect(menuOpenLabels.menuAria).toMatch(/^Stopwatch, \d+:\d{2}\.\d{1,2}$/);
  const namesWhileMenuOpen = await getButtonAxNames();
  expect(namesWhileMenuOpen.some((n) => /^Stopwatch, \d+:\d{2}\.\d{1,2}$/.test(n))).toBe(true);

  // Close menu and pause stopwatch -> accessible name while paused includes the paused elapsed value!
  await page.evaluate(async () => {
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await new Promise((r) => setTimeout(r, 20));
    document.querySelector('.w-stopwatch .pb.main').click(); // Pause
    await new Promise((r) => setTimeout(r, 30));
  });
  const namesPaused = await getButtonAxNames();
  expect(namesPaused.some((n) => /^Stopwatch, \d+:\d{2}\.\d{1,2}$/.test(n))).toBe(true);
});

test('no CSS animation or pulse flashes faster than 3 Hz (WCAG 2.3.1)', async ({ page }) => {
  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();

  const fastAnimations = await page.evaluate(() => {
    const bad = [];
    for (const sheet of document.styleSheets) {
      let rules;
      try { rules = sheet.cssRules; } catch (_) { continue; }
      const checkRules = (list) => {
        for (const r of list || []) {
          if (r.cssRules) checkRules(r.cssRules);
          if (!r.style) continue;
          const count = r.style.animationIterationCount;
          const durStr = r.style.animationDuration;
          const anim = r.style.animation;
          if (count === 'infinite' || /\binfinite\b/.test(anim)) {
            const m = (durStr || anim).match(/(\d*\.?\d+)(ms|s)\b/);
            if (m) {
              const sec = m[2] === 'ms' ? parseFloat(m[1]) / 1000 : parseFloat(m[1]);
              // A full blink cycle < 0.34s would exceed 3 flashes per second (3 Hz)
              if (sec > 0 && sec < 0.34) {
                bad.push(`${r.selectorText}: ${sec}s`);
              }
            }
          }
        }
      };
      checkRules(rules);
    }
    return bad;
  });
  expect(fastAnimations).toEqual([]);
});
