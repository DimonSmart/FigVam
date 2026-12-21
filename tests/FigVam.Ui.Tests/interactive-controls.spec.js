const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');
const { show } = require('./ui-panels');

const text = value => ({ type: 'string', value });
const number = value => ({ type: 'number', value });
const flag = value => ({ type: 'boolean', value });
const option = value => ({ type: 'enum', value });
const rgba = (red, green, blue, alpha = 255) => ({ type: 'color', red, green, blue, alpha });
const geometry = (x, y, width, height) => ({ x: number(x), y: number(y), width: number(width), height: number(height) });
const visual = id => `[data-visual-node="${id}"]`;

async function seed(request) {
  const documentId = randomUUID(), pageId = randomUUID(), screenId = randomUUID();
  const base = `/api/v1/documents/${documentId}`;
  const headers = { Authorization: `Bearer ${bearer}` };
  async function post(path, data) {
    const response = await request.post(path, { headers, data });
    expect(response.ok(), `${path}: ${await response.text()}`).toBeTruthy();
    return response.json();
  }
  const command = (name, data) => post(`${base}/commands/${name}`, { commandId: randomUUID(), ...data });
  async function node(kind, y, properties, name = kind) {
    const nodeId = randomUUID();
    await command('add-node', { nodeId, parentId: screenId, kind, properties: { ...geometry(30, y, 240, 40), ...properties } });
    await command('set-node-name', { nodeId, name });
    return nodeId;
  }

  await post('/api/v1/documents', { documentId, name: 'Control Gallery E2E' });
  await command('add-page', { pageId });
  await command('add-screen', { pageId, screenId, dimensions: { width: 900, height: 900 } });

  const accent = randomUUID();
  await command('add-token', { tokenId: accent, name: 'control.accent', type: 0, values: {
    Light: { expression: 'literal', value: rgba(47, 87, 191) },
    Dark: { expression: 'literal', value: rgba(96, 165, 250) }
  } });
  const active = { type: 'token', tokenId: accent };

  const checkbox = await node('Checkbox', 20, { text: text('Tri-state'), allowIndeterminate: flag(true), checked: flag(false), activeColor: active });
  const radioA = await node('RadioButton', 70, { text: text('Standard'), group: text('shipping'), checked: flag(true), activeColor: active });
  const radioB = await node('RadioButton', 120, { text: text('Express'), group: text('shipping'), checked: flag(false), activeColor: active });
  const toggle = await node('Switch', 170, { text: text('Notifications'), checked: flag(false), activeColor: active });
  const select = await node('Select', 220, { options: text('one=One\ntwo=Two'), value: text('one'), placeholder: text('Choose'), activeColor: active });
  const combo = await node('ComboBox', 270, { options: text('one=One\ntwo=Two'), value: text('one'), placeholder: text('Search'), allowCustom: flag(true), activeColor: active });
  const slider = await node('Slider', 320, { minimum: number(0), maximum: number(10), step: number(.5), value: number(5), activeColor: active });
  const numeric = await node('NumericInput', 370, { minimum: number(-10), maximum: number(10), step: number(.25), value: number(2.5), activeColor: active });
  const progress = await node('ProgressBar', 420, { ...geometry(30, 420, 240, 18), minimum: number(0), maximum: number(100), value: number(30), activeColor: active });
  const indeterminate = await node('ProgressBar', 455, { ...geometry(30, 455, 240, 18), minimum: number(0), maximum: number(100), value: number(20), indeterminate: flag(true), activeColor: active }, 'Loading');
  const date = await node('DatePicker', 500, { value: text('2026-11-29'), activeColor: active });
  const time = await node('TimePicker', 550, { value: text('17:30'), activeColor: active });
  const color = await node('ColorPicker', 600, { value: text('#33669980'), showAlpha: flag(true), activeColor: active });
  const disabled = await node('Switch', 650, { text: text('Disabled'), checked: flag(false), enabled: flag(false), designState: option('Disabled'), activeColor: active });
  const invalid = await node('Select', 700, { options: text('one=One\ntwo=Two'), value: text('one'), invalid: flag(true), designState: option('Invalid'), activeColor: active }, 'Invalid select');
  const advance = await node('Button', 750, { text: text('Advance progress') }, 'Advance progress');

  const blankCheckbox = await node('Checkbox', 20, { ...geometry(330, 20, 200, 40), text: text('') }, 'Unnamed checkbox');
  const blankRadio = await node('RadioButton', 70, { ...geometry(330, 70, 200, 40), text: text(''), group: text('blank') }, 'Unnamed radio');
  const blankSwitch = await node('Switch', 120, { ...geometry(330, 120, 72, 36) }, 'Unnamed switch');
  const blankButton = await node('Button', 170, { ...geometry(330, 170, 200, 40), text: text('') }, 'Unnamed button');
  const defaultCheckbox = await node('Checkbox', 220, { ...geometry(330, 220, 200, 40) });
  const defaultRadio = await node('RadioButton', 270, { ...geometry(330, 270, 200, 40), group: text('default') });

  await command('create-scenario', { scenario: { id: randomUUID(), screenId, nodeId: toggle, event: 1,
    actions: [{ type: 'setDemoValue', nodeId: select, value: 'two' }] } });
  await command('create-scenario', { scenario: { id: randomUUID(), screenId, nodeId: advance, event: 0,
    actions: [{ type: 'setDemoValue', nodeId: progress, value: '75' }] } });

  return { documentId, screenId, checkbox, radioA, radioB, toggle, select, combo, slider, numeric, progress,
    indeterminate, date, time, color, disabled, invalid, advance, blankCheckbox, blankRadio, blankSwitch,
    blankButton, defaultCheckbox, defaultRadio };
}

async function open(page, documentId) {
  await page.goto(`/documents/${documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens button.screen-select').first().click();
}

test('interactive controls share Design rendering and native Preview behavior', async ({ page, request }) => {
  const f = await seed(request);
  await page.setViewportSize({ width: 1500, height: 1000 });
  await open(page, f.documentId);

  const design = page.locator('#screen-boundary');
  for (const id of [f.checkbox,f.radioA,f.radioB,f.toggle,f.select,f.combo,f.slider,f.numeric,f.progress,f.indeterminate,f.date,f.time,f.color,f.disabled,f.invalid])
    await expect(design.locator(visual(id))).toHaveCount(1);
  await expect(design.locator(visual(f.checkbox)).locator('[role=checkbox]')).toHaveAttribute('aria-checked', 'false');
  await expect(design.locator(visual(f.disabled)).locator('[role=switch]')).toBeDisabled();
  await expect(design.locator(visual(f.invalid)).locator('[data-control-role="Trigger"] > button')).toHaveAttribute('aria-invalid', 'true');

  for (const id of [f.blankCheckbox, f.blankRadio, f.blankSwitch, f.blankButton])
    await expect(design.locator(visual(id)).locator('button')).toHaveText('');
  await expect(design.locator(visual(f.defaultCheckbox)).getByRole('checkbox')).toHaveText('Checkbox');
  await expect(design.locator(visual(f.defaultRadio)).getByRole('radio')).toHaveText('Radio option');

  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const viewport = page.locator('#preview-viewport');
  const preview = viewport.locator(`[data-preview-screen="${f.screenId}"][data-preview-instance=""]`);
  async function confirmedInteraction(id, event, action) {
    const response = page.waitForResponse(r => {
      if (!r.url().endsWith('/interact') || r.request().method() !== 'POST') return false;
      const body = r.request().postDataJSON();
      return body.interactions?.some(i => i.nodeId === id && i.event === event);
    }, { timeout: 5000 });
    await action();
    const result = await response;
    expect(result.ok(), await result.text()).toBeTruthy();
    return result.json();
  }
  const checkbox = preview.locator(visual(f.checkbox)).getByRole('checkbox');
  const radioA = preview.locator(visual(f.radioA)).getByRole('radio');
  const radioB = preview.locator(visual(f.radioB)).getByRole('radio');
  const toggle = preview.locator(visual(f.toggle)).getByRole('switch');
  const select = preview.locator(visual(f.select)).locator('[data-control-role="Trigger"] > button');
  const optionItem = (id, key) => page.locator(`#preview-viewport [data-control-owner="${id}"][data-control-role="OptionItem"][data-control-part-key="${key}"] > button`);
  const combo = preview.locator(visual(f.combo)).locator('[data-control-role="InputEditor"] > input');
  const slider = preview.locator(visual(f.slider)).locator('input[type=range]');
  const numeric = preview.locator(visual(f.numeric)).locator('input[type=number]');
  const date = preview.locator(visual(f.date)).locator('[data-control-role="InputEditor"] > input');
  const time = preview.locator(visual(f.time)).locator('[data-control-role="InputEditor"] > input');
  const colorTrigger = preview.locator(visual(f.color)).locator('[data-control-role="Trigger"] > button');
  const colorPart = role => page.locator(`#preview-viewport .preview-screen[data-preview-instance]:not([data-preview-instance=""]) [data-control-owner="${f.color}"][data-control-role="${role}"] > .visual-surface`);
  const progress = preview.locator(visual(f.progress)).getByRole('progressbar');
  const loading = preview.locator(visual(f.indeterminate)).getByRole('progressbar');
  const disabled = preview.locator(visual(f.disabled)).getByRole('switch');

  for (const [id, role, name] of [[f.blankCheckbox, 'checkbox', 'Unnamed checkbox'],
    [f.blankRadio, 'radio', 'Unnamed radio'], [f.blankSwitch, 'switch', 'Unnamed switch'],
    [f.blankButton, 'button', 'Unnamed button']]) {
    const control = preview.locator(visual(id)).getByRole(role, { name, exact: true });
    await expect(control).toHaveText('');
    if (role !== 'button') {
      const stableSurface = await control.elementHandle();
      await control.hover();
      await control.click();
      await expect(control).toHaveAttribute('aria-checked', 'true');
      await expect(control).toHaveText('');
      expect(await stableSurface.evaluate(el => el.isConnected)).toBe(true);
      await stableSurface.dispose();
    }
  }
  await expect(preview.locator(visual(f.defaultCheckbox)).getByRole('checkbox')).toHaveText('Checkbox');
  await expect(preview.locator(visual(f.defaultRadio)).getByRole('radio')).toHaveText('Radio option');

  await checkbox.focus();
  await page.keyboard.press('Tab');
  await expect(radioA).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await expect(checkbox).toBeFocused();

  await page.keyboard.press('Space');
  await expect(checkbox).toHaveAttribute('aria-checked', 'true');
  await page.keyboard.press('Space');
  await expect(checkbox).toHaveAttribute('aria-checked', 'mixed');
  await page.keyboard.press('Space');
  await expect(checkbox).toHaveAttribute('aria-checked', 'false');

  await radioA.focus();
  await page.keyboard.press('ArrowDown');
  await expect(radioA).toHaveAttribute('aria-checked', 'false');
  await expect(radioB).toHaveAttribute('aria-checked', 'true');
  await radioA.click();
  await expect(radioA).toHaveAttribute('aria-checked', 'true');
  await expect(radioB).toHaveAttribute('aria-checked', 'false');
  await radioB.click();
  await expect(radioB).toHaveAttribute('aria-checked', 'true');
  await expect(radioA).toHaveAttribute('aria-checked', 'false');

  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-checked', 'true');
  await expect(select).toHaveAttribute('aria-label', 'Two');

  await select.click();
  await optionItem(f.select, 'one').click();
  await expect(select).toHaveAttribute('aria-label', 'One');
  await combo.fill('Custom value');
  await combo.press('Enter');
  await expect(combo).toHaveValue('Custom value');

  await slider.fill('7.5');
  await expect(slider).toHaveValue('7.5');
  await numeric.fill('');
  await expect(numeric).toHaveValue('');

  await date.fill('2026-12-01');
  await confirmedInteraction(f.date, 'Submit', () => date.press('Enter'));
  await expect(date).toHaveValue('2026-12-01');
  await time.fill('18:45');
  const timeResult = await confirmedInteraction(f.time, 'Submit', () => time.press('Enter'));
  await expect(time).toHaveValue('18:45');
  await expect.poll(async () => Number(await viewport.getAttribute('data-preview-session-version'))).toBeGreaterThanOrEqual(timeResult.version);
  const stableTrigger = await colorTrigger.elementHandle();
  await confirmedInteraction(f.color, 'Click', () => colorTrigger.click());
  await expect(colorTrigger).toHaveAttribute('aria-expanded', 'true');
  expect(await stableTrigger.evaluate(el => el.isConnected)).toBe(true);
  await stableTrigger.dispose();
  await colorPart('HexEditor').fill('#FF0000FF');
  await expect(colorPart('AlphaSlider')).toHaveValue('1');
  await colorPart('AlphaSlider').fill('0.5');
  await expect(colorPart('HexEditor')).toHaveValue('#FF000080');
  await confirmedInteraction(f.color, 'Click', () => colorPart('Apply').click());
  await expect(colorTrigger).toHaveText('#FF000080');
  await expect(colorTrigger).toHaveAttribute('aria-expanded', 'false');
  await expect(disabled).toBeDisabled();
  await expect(disabled).toHaveAttribute('aria-checked', 'false');

  await preview.locator(visual(f.advance)).getByRole('button', { name: 'Advance progress' }).click();
  await expect(progress).toHaveAttribute('aria-valuenow', '75');
  await expect(loading).not.toHaveAttribute('aria-valuenow', /.*/);

  await page.getByRole('button', { name: 'Тёмная тема', exact: true }).click();
  await expect(numeric).toHaveValue(''); // Invalid drafts remain local to the editor across theme changes.
  await expect(combo).toHaveValue('Custom value');
  await expect(slider).toHaveValue('7.5');
  await expect(date).toHaveValue('2026-12-01');
  await expect(time).toHaveValue('18:45');
  await expect(colorTrigger).toHaveText('#FF000080');
  await expect.poll(() => toggle.evaluate(element => getComputedStyle(element).getPropertyValue('--figvam-active-color').trim()))
    .toBe('rgba(96, 165, 250, 1)');

  await page.getByRole('button', { name: 'Сбросить Preview', exact: true }).click();
  await expect(checkbox).toHaveAttribute('aria-checked', 'false');
  await expect(radioA).toHaveAttribute('aria-checked', 'true');
  await expect(radioB).toHaveAttribute('aria-checked', 'false');
  await expect(toggle).toHaveAttribute('aria-checked', 'false');
  await expect(select).toHaveAttribute('aria-label', 'One');
  await expect(combo).toHaveValue('One');
  await expect(slider).toHaveValue('5');
  await expect(numeric).toHaveValue('2.5');
  await expect(progress).toHaveAttribute('aria-valuenow', '30');
  await expect(date).toHaveValue('2026-11-29');
  await expect(time).toHaveValue('17:30');
  await expect(colorTrigger).toHaveText('#33669980');

  await page.getByRole('button', { name: 'Вернуться в Design', exact: true }).click();
  await show(page, 'layers');
  await show(page, 'palette');
  const kind = page.getByLabel('Вид элемента');
  for (const name of ['Checkbox','RadioButton','Switch','Select','ComboBox','Slider','NumericInput','ProgressBar','DatePicker','TimePicker','ColorPicker'])
    await expect.poll(() => kind.locator('option').evaluateAll(options => options.map(option => option.value))).toContain(name);
  await kind.selectOption('Checkbox');
  await page.locator('#visual-parent').selectOption(f.screenId);
  await expect(page.locator('#visual-add')).toBeEnabled();
  const added = page.waitForResponse(response => response.url().endsWith('/commands/add-node'));
  await page.getByRole('button', { name: 'Добавить элемент', exact: true }).click();
  const addedResponse = await added;
  expect(addedResponse.ok(), await addedResponse.text()).toBeTruthy();
  const { nodeId } = await addedResponse.json();
  await expect(page.locator(`#layers [data-id="${nodeId}"]`)).toHaveCount(1);
  await page.getByRole('button', { name: 'Отменить действие', exact: true }).click();
  await expect(page.locator(`#layers [data-id="${nodeId}"]`)).toHaveCount(0);
  await page.getByRole('button', { name: 'Повторить действие', exact: true }).click();
  await expect(page.locator(`#layers [data-id="${nodeId}"]`)).toHaveCount(1);
});

test('ColorPicker accepts six HEX digits without changing the current draft alpha', async ({ page, request }) => {
  test.setTimeout(60_000);
  const f = await seed(request);
  await page.setViewportSize({ width: 1500, height: 1000 });
  await open(page, f.documentId);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const viewport = page.locator('#preview-viewport');
  const trigger = viewport.locator(visual(f.color)).locator('[data-control-role="Trigger"] > button');
  const part = role => viewport.locator('[data-control-owner="' + f.color + '"][data-control-role="' + role + '"] > .visual-surface');
  const hex = part('HexEditor'), hue = part('HueSlider'), alpha = part('AlphaSlider');
  const change = async (role, value) => {
    const received = page.waitForResponse(r => r.url().endsWith('/interact') && r.request().method() === 'POST' &&
      r.request().postDataJSON().interactions?.some(i => i.nodeId === f.color && i.event === 'Change' &&
        i.role === role && i.value === value));
    await part(role).fill(value);
    const response = await received;
    expect(response.ok(), await response.text()).toBe(true);
    const acknowledged = await response.json();
    await expect.poll(async () => Number(await viewport.getAttribute('data-preview-session-version'))).toBeGreaterThanOrEqual(acknowledged.version);
  };

  await expect(trigger).toHaveText('#33669980');
  await trigger.click();
  await change('HexEditor', '#ff0000');
  await expect(hex).toHaveValue('#ff0000');
  await expect(hue).toHaveValue('0');
  await expect(alpha).toHaveValue('0.5');
  await part('Apply').click();
  await expect(trigger).toHaveText('#FF000080');
  await expect(hex).toHaveCount(0);

  await trigger.click();
  await change('AlphaSlider', '0.25');
  await change('HexEditor', '#112233');
  await expect(hex).toHaveValue('#112233');
  await expect(hue).toHaveValue('210');
  await expect(alpha).toHaveValue('0.25');
  await change('HexEditor', '#xyz');
  const rejected = page.waitForResponse(r => r.url().endsWith('/interact') && r.request().method() === 'POST' &&
    r.request().postDataJSON().interactions?.some(i => i.nodeId === f.color && i.event === 'Click' && i.role === 'Apply'));
  await part('Apply').click();
  expect(await (await rejected).text()).toContain('INVALID_COLOR');
  await expect(trigger).toHaveText('#FF000080');
  await expect(hex).toHaveValue('#xyz');
  await expect(hue).toHaveValue('210');
  await expect(alpha).toHaveValue('0.25');

  // Recover from invalid input without losing the updated draft opacity.
  await change('HexEditor', '#112233');
  await hex.press('Enter');
  await expect(trigger).toHaveText('#11223340');
  await expect(hex).toHaveCount(0);
  await trigger.click();
  await change('HexEditor', '#abcdef');
  await change('HexEditor', '#abcdefc0');
  await part('Apply').click();
  await expect(trigger).toHaveText('#ABCDEFC0');

  await trigger.click();
  await change('HexEditor', '#161718');
  await part('Cancel').click();
  await expect(trigger).toHaveText('#ABCDEFC0');
  await expect(hex).toHaveCount(0);

  const snapshot = await request.get('/api/v1/documents/' + f.documentId + '/nodes/' + f.color + '?fields=properties',
    { headers: { Authorization: 'Bearer ' + bearer } });
  expect(snapshot.ok(), await snapshot.text()).toBe(true);
  expect((await snapshot.json()).items[0].properties.value).toEqual(text('#33669980'));
});
