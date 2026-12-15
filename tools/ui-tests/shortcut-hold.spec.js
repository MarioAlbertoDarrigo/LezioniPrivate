// A key can have a long press: a tap runs the key, holding it runs another shortcut (its "long press" in the settings).
// The demo flips a toggle key when it runs, so a toggle is what shows which key the agent ran.
const { test, expect } = require('@playwright/test');

const SHORTCUTS = [
  { id: 'tap', label: 'Tap', icon: '🔊', color: '#6b7280', toggle: true, cmd: 'builtin:keys', longPress: 'hold' },
  { id: 'hold', label: 'Hold', icon: '🎚️', color: '#6b7280', toggle: true, cmd: 'builtin:keys' },
  { id: 'plain', label: 'Plain', icon: '🔘', color: '#6b7280', toggle: true, cmd: 'builtin:keys' },
];

const runs = (page) => page.evaluate(() => window.__runs);

async function open(page) {
  await page.addInitScript((config) => localStorage.setItem('pb-demo-config', config), JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: SHORTCUTS,
    pages: [{ id: 'hold-test', title: 'Keys', widgets: SHORTCUTS.map((s, i) => ({ id: 'b' + i, type: 'button', x: i * 4, y: 0, w: 4, h: 6, options: { id: s.id } })) }],
  }));
  await page.goto('/panel/');
  const key = (i) => page.locator('[data-id="hold-test"] .w-button').nth(i).locator('.key');
  await expect(key(0)).toBeVisible();
  // the default night hours apply until the stored settings do, and a held mouse button doesn't wait for them to go
  await expect(page.locator('body')).not.toHaveClass(/night/);
  // the demo answers in the page (no network request), so the runs are recorded around its fetch
  await page.evaluate(() => {
    const original = window.fetch; window.__runs = [];
    window.fetch = (input, init) => { const u = new URL(String(input.url || input), location.href); if (u.pathname.includes('/api/run/')) window.__runs.push(decodeURIComponent(u.pathname.split('/').pop()) + u.search); return original(input, init); };
  });
  return key;
}

/** A finger held on the key for `ms`. */
async function press(page, locator, ms) {
  const box = await locator.boundingBox();
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  await page.waitForTimeout(ms);
  await page.mouse.up();
}

test('a tap on a key with a long press still runs the key', async ({ page }) => {
  const key = await open(page);
  await key(0).click();
  await expect.poll(() => runs(page)).toEqual(['tap']);
});

test('holding a key with a long press runs the long-press shortcut once, not the key', async ({ page }) => {
  const key = await open(page);
  await press(page, key(0), 700);
  await expect.poll(() => runs(page)).toEqual(['tap?hold=true']);
  await page.waitForTimeout(300);
  expect(await runs(page)).toEqual(['tap?hold=true']);
});

test('a short press does not count as a hold, and the tap after a hold works again', async ({ page }) => {
  const key = await open(page);
  await press(page, key(0), 700);
  await expect.poll(async () => (await runs(page)).length).toBe(1);
  await key(0).click();
  await expect.poll(() => runs(page)).toEqual(['tap?hold=true', 'tap']);
});

test('a key without a long press is untouched by holding it', async ({ page }) => {
  const key = await open(page);
  await press(page, key(2), 700);
  await expect.poll(() => runs(page)).toEqual(['plain']);
});

test('moving the finger before the hold is over cancels the hold', async ({ page }) => {
  const key = await open(page);
  const box = await key(0).boundingBox();
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width / 2 + 20, box.y + box.height / 2 + 20); // still on the key, but far enough to be a drag
  await page.waitForTimeout(700);
  await page.mouse.up();
  await page.waitForTimeout(200);
  // released on the key it is an ordinary tap; what matters is that no hold ran
  expect(await runs(page)).not.toContain('tap?hold=true');
});

test('holding the right mouse button does not count as a hold', async ({ page }) => {
  const key = await open(page);
  const box = await key(0).boundingBox();
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down({ button: 'right' });
  await page.waitForTimeout(700);
  await page.mouse.up({ button: 'right' });
  await page.waitForTimeout(200);
  expect(await runs(page)).toEqual([]);
});

test('a second touch on the key neither starts a second hold nor lets the first one also tap', async ({ page }) => {
  const key = await open(page);
  // two touches on the key: the second one lands after the first has started its hold
  const box = await key(0).boundingBox(), x = box.x + box.width / 2, y = box.y + box.height / 2;
  await key(0).evaluate((el, [x, y]) => {
    const fire = (type, id) => el.dispatchEvent(new PointerEvent(type, { pointerId: id, pointerType: 'touch', clientX: x, clientY: y, bubbles: true, isPrimary: id === 7 }));
    fire('pointerdown', 7);
    window.__second = () => { fire('pointerdown', 8); fire('pointerup', 8); };
    window.__first = () => { fire('pointerup', 7); el.click(); };
  }, [x, y]);
  await page.waitForTimeout(700);                       // the first touch has held long enough
  await page.evaluate(() => window.__second());          // a second finger taps and lifts
  await page.evaluate(() => window.__first());           // then the first lifts, and the browser sends its click
  await page.waitForTimeout(200);
  expect(await runs(page)).toEqual(['tap?hold=true']);   // one hold, and no tap
});

test('the key editor offers the other keys as the long press, and not the key itself', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 860 });
  await page.goto('/settings/#shortcuts');
  const keys = page.locator('#deck .key:not(.add)');
  await expect(keys.first()).toBeVisible();
  const count = await keys.count();
  expect(count).toBeGreaterThan(1);
  const own = (await keys.first().locator('.kl').textContent()).trim();
  const select = page.locator('section.on select').filter({ has: page.locator('option', { hasText: /^Nothing \(a long press/ }) });
  await expect(select).toBeVisible();
  const options = await select.locator('option').allTextContents();
  expect(options.length).toBe(count); // "Nothing" plus every key but this one
  expect(options.slice(1)).not.toContain(own);
  await select.selectOption({ index: 1 });
  await expect(select).not.toHaveValue('');
});

test('a confirmation-required shortcut and a Control Deck task arm on the first tap and execute with a single-use lease on the second tap', async ({ page }) => {
  await page.addInitScript((config) => localStorage.setItem('pb-demo-config', config), JSON.stringify({
    night: { enabled: false },
    rules: [],
    shortcuts: [
      { id: 'shutdown', label: 'Spegni il Mac', icon: '🔌', color: '#ef4444', cmd: 'builtin:shutdown', confirm: true },
      { id: 'build-sc', label: 'Build', icon: '🛠️', color: '#0ea5e9', cmd: 'builtin:terminal', args: 'npm run build', confirm: true, terminal: true },
    ],
    controls: {
      actions: [
        { id: 'build', label: 'Build', kind: 'task', target: 'build-sc', enabled: true },
      ],
      profiles: [
        { id: 'work', label: 'Work profile', levels: [], actions: ['shortcut:shutdown', 'build'] },
      ],
    },
    pages: [
      {
        id: 'confirm-test',
        title: 'Confirm',
        widgets: [
          { id: 'b0', type: 'button', x: 0, y: 0, w: 4, h: 6, options: { id: 'shutdown' } },
          { id: 't0', type: 'task-runner', x: 4, y: 0, w: 4, h: 6, options: {} },
          { id: 'p0', type: 'audio-profiles', x: 8, y: 0, w: 4, h: 6, options: {} },
        ],
      },
    ],
  }));
  await page.goto('/panel/');
  const key = page.locator('[data-id="confirm-test"] .w-button .key');
  const taskBtn = page.locator('[data-id="confirm-test"] .w-task-runner .deck-button').first();
  const profBtn = page.locator('[data-id="confirm-test"] .w-audio-profiles .deck-button').first();
  await expect(key).toBeVisible();
  await expect(taskBtn).toBeVisible();
  await expect(profBtn).toBeVisible();

  await page.evaluate(() => {
    const original = window.fetch;
    window.__confirmCalls = [];
    window.fetch = (input, init) => {
      const u = new URL(String(input.url || input), location.href);
      if (u.pathname.includes('/api/run/') || u.pathname.includes('/api/controls/command/')) {
        window.__confirmCalls.push(u.pathname + u.search);
      }
      return original(input, init);
    };
  });

  // 1st tap on shortcut: arms with ?arm=true, button gets .armed class and "Confirm: Spegni il Mac", toast shows the 30 s note
  await key.click();
  await expect(key).toHaveClass(/armed/);
  await expect(key.locator('.k-label')).toContainText('Confirm: Spegni il Mac');
  await expect(page.locator('#toast')).toContainText('30 s');
  await expect.poll(() => page.evaluate(() => window.__confirmCalls)).toEqual(['/agent/api/run/shutdown?arm=true']);

  // 2nd tap on shortcut: consumes lease (?lease=...) and clears .armed
  await key.click();
  await expect(key).not.toHaveClass(/armed/);
  const callsAfterShortcut = await page.evaluate(() => window.__confirmCalls);
  expect(callsAfterShortcut).toHaveLength(2);
  expect(callsAfterShortcut[1]).toMatch(/^\/agent\/api\/run\/shutdown\?lease=demo-lease-/);

  // 1st tap on Control Deck task button: arms with op=arm
  await taskBtn.click();
  await expect(taskBtn).toHaveClass(/armed/);
  const callsAfterTaskArm = await page.evaluate(() => window.__confirmCalls);
  expect(callsAfterTaskArm).toHaveLength(3);
  expect(callsAfterTaskArm[2]).toContain('/agent/api/controls/command/action?id=build&op=arm');

  // 2nd tap on Control Deck task button: confirms with op=confirm&lease=...
  await taskBtn.click();
  await expect(taskBtn).not.toHaveClass(/armed/);
  const callsAfterTaskConfirm = await page.evaluate(() => window.__confirmCalls);
  expect(callsAfterTaskConfirm).toHaveLength(4);
  expect(callsAfterTaskConfirm[3]).toMatch(/\/agent\/api\/controls\/command\/action\?id=build&op=confirm&lease=demo-lease-/);

  // Tapping a profile with confirmation-required items applies the profile and shows a warning toast naming the skipped items
  await profBtn.click();
  await expect(page.locator('#toast')).toContainText('Spegni il Mac, Build');
});

test('command widget never runs on GET, opens localized confirmation dialog on POST 428, cancels with 0 runs, confirms with 1 run, and handles expired challenge and workflow confirmation', async ({ page }) => {
  await page.addInitScript((config) => localStorage.setItem('pb-demo-config', config), JSON.stringify({
    night: { enabled: false },
    rules: [],
    shortcuts: [],
    controls: {
      actions: [
        { id: 'wf-deploy', label: 'Deploy CI', kind: 'workflow', target: 'owner/repo', argument: 'ci.yml', enabled: true },
      ],
    },
    pages: [
      {
        id: 'cmd-confirm-page',
        title: 'Commands',
        widgets: [
          {
            id: 'cmd0',
            type: 'command',
            x: 0,
            y: 0,
            w: 6,
            h: 6,
            options: { title: 'Server Uptime', command: 'uptime', commandUnix: 'Uptime: 14 days, load 0.12' },
          },
          {
            id: 'wf0',
            type: 'workflow-runner',
            x: 6,
            y: 0,
            w: 6,
            h: 6,
            options: {},
          },
        ],
      },
    ],
  }));
  await page.goto('/panel/');

  const cmdWidget = page.locator('[data-id="cmd-confirm-page"] .w-command');
  const cmdOut = cmdWidget.locator('.cmd-o');
  const wfBtn = page.locator('[data-id="cmd-confirm-page"] .w-workflow-runner .deck-button').first();
  await expect(cmdWidget).toBeVisible();
  await expect(wfBtn).toBeVisible();

  // 1. Initial GET never starts a command (shows "(confirmation required)" and 0 runs)
  await expect(cmdOut).toHaveText('(confirmation required)');
  expect(await page.evaluate(() => window.__pbDemoCommandRuns || 0)).toBe(0);

  // 2. Clicking command widget -> POST 428 with challenge -> localized confirmation dialog -> click Cancel -> 0 runs
  await cmdWidget.click();
  const dialog = page.locator('#confirmDialog');
  await expect(dialog).toBeVisible();
  await expect(dialog.locator('.confirm-title')).toContainText('Confirm: Server Uptime');
  await dialog.locator('.confirm-cancel').click();
  await expect(dialog).toHaveCount(0);
  expect(await page.evaluate(() => window.__pbDemoCommandRuns || 0)).toBe(0);
  await expect(cmdOut).toHaveText('(confirmation required)');

  // 3. Clicking command widget -> dialog -> advance clock past 30 s TTL -> click Confirm -> 428 expired -> 0 runs
  await page.evaluate(() => { window.__pbDemoNow = Date.now(); });
  await cmdWidget.click();
  await expect(dialog).toBeVisible();
  await page.evaluate(() => { window.__pbDemoNow += 31000; });
  await dialog.locator('.confirm-ok').click();
  await expect(dialog).toHaveCount(0);
  expect(await page.evaluate(() => window.__pbDemoCommandRuns || 0)).toBe(0);
  await expect(page.locator('#toast')).toContainText('Confirmation');

  // 4. Clicking command widget -> dialog -> click Confirm within 30 s -> POST with challenge -> 200 OK -> output shown, 1 run!
  await cmdWidget.click();
  await expect(dialog).toBeVisible();
  await dialog.locator('.confirm-ok').click();
  await expect(dialog).toHaveCount(0);
  await expect(cmdOut).toHaveText('Uptime: 14 days, load 0.12');
  expect(await page.evaluate(() => window.__pbDemoCommandRuns || 0)).toBe(1);

  // 5. Workflow button in Control Deck has confirm = true: 1st tap arms, 2nd tap confirms and dispatches workflow
  await wfBtn.click();
  await expect(wfBtn).toHaveClass(/armed/);
  await wfBtn.click();
  await expect(wfBtn).not.toHaveClass(/armed/);
  await expect(wfBtn.locator('small')).toHaveText('Workflow dispatched');
});
