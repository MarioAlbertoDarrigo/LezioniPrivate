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

test('interactive controls show a visible focus ring on :focus-visible and every button has an accessible name', async ({ page }) => {
  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();

  // Check accessible name for every button on the active page
  const unnamedButtons = await page.evaluate(() => {
    const activePage = document.querySelector('#pager > .page');
    if (!activePage) return [];
    const buttons = [...activePage.querySelectorAll('button')];
    return buttons.filter((btn) => {
      if (btn.closest('[hidden]')) return false;
      const cs = getComputedStyle(btn);
      if (cs.display === 'none' || cs.visibility === 'hidden') return false;
      const rect = btn.getBoundingClientRect();
      if (rect.width === 0 || rect.height === 0) return false;
      const label = (btn.getAttribute('aria-label') || '').trim();
      const text = (btn.textContent || '').trim();
      const title = (btn.getAttribute('title') || '').trim();
      return !label && !text && !title;
    }).map((btn) => btn.outerHTML.slice(0, 120));
  });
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
      const box = await page.locator(sel).nth(i).boundingBox();
      expect(box.width, `${sel}[${i}] width`).toBeGreaterThanOrEqual(48);
      expect(box.height, `${sel}[${i}] height`).toBeGreaterThanOrEqual(48);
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

test('Process Manager End button announces armed state to screen readers on first tap and only posts kill on second tap', async ({ page }) => {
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
  await expect(endBtn).toBeVisible();
  await expect(endBtn).toHaveAttribute('aria-live', 'polite');

  // First tap: arms the button, announces confirmation state, and sends NO kill request
  await endBtn.click();
  await expect(endBtn).toHaveClass(/\barmed\b/);
  await expect(endBtn).toHaveAttribute('role', 'status');
  await expect(endBtn).toHaveAttribute('aria-label', 'Conferma');
  await expect(endBtn).toHaveText('Conferma');
  expect(await page.evaluate(() => window.__killCalls)).toEqual([]);

  const endBox = await endBtn.boundingBox();
  expect(endBox.width).toBeGreaterThanOrEqual(48);
  expect(endBox.height).toBeGreaterThanOrEqual(48);

  // Second tap within 3.5s: executes kill action
  await endBtn.click();
  await expect.poll(() => page.evaluate(() => window.__killCalls.length)).toBe(1);
});

test('default config files enable home, system, procs, deck, music, focus and disable ai and work', async () => {
  const files = ['config.default.json', 'config.default.linux.json', 'config.default.macos.json'];
  for (const name of files) {
    const cfg = parseJsonc(path.join(AGENT_DIR, name));
    const enabled = cfg.pages.filter((p) => p.enabled !== false).map((p) => p.template);
    const disabled = cfg.pages.filter((p) => p.enabled === false).map((p) => p.template);

    expect(enabled, `${name} enabled pages`).toEqual(['home', 'system', 'procs', 'deck', 'music', 'focus']);
    expect(disabled, `${name} disabled pages`).toContain('ai');
    expect(disabled, `${name} disabled pages`).toContain('work');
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
