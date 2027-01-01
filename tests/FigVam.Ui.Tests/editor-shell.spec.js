const { openCreateDocument } = require('./home-dialogs');
const { test, expect, bearer } = require('./fixtures');
const { show, openSize } = require('./ui-panels');

async function openEditor(page) {
  await page.goto('/');
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await openCreateDocument(page); await page.getByLabel('Имя нового документа').fill('Editor shell test');
  await page.getByRole('button', { name: 'Создать документ', exact: true }).click();
  await expect(page.locator('#editor-view')).toBeVisible();
}

test('editor shell gives the canvas first-screen priority and retains existing tools', async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await openEditor(page);
  const geometry = await page.evaluate(() => {
    const rect = selector => {
      const { x, y, width, height } = document.querySelector(selector).getBoundingClientRect();
      return { x, y, width, height };
    };
    return {
      viewport: rect('#viewport'), left: rect('.layers-sidebar'),
      right: rect('.properties-sidebar'), header: rect('.app-toolbar'),
      bodyScroll: document.documentElement.scrollHeight,
      leftOverflow: getComputedStyle(document.querySelector('.layers-master #pages')).overflowY,
      detailOverflow: getComputedStyle(document.querySelector('.layers-detail .layer-tree-group')).overflowY,
      detailHeight: rect('.layers-detail').height,
      layerSectionHeight: rect('.layers-detail .layer-tree-group').height,
      rightOverflow: getComputedStyle(document.querySelector('.inspector-page')).overflowY
    };
  });
  expect(geometry.header.height).toBeGreaterThanOrEqual(48);
  expect(geometry.header.height).toBeLessThanOrEqual(56);
  expect(geometry.viewport.height).toBeGreaterThan(550);
  expect(geometry.viewport.width).toBeGreaterThan(600);
  expect(geometry.left.width).toBeGreaterThanOrEqual(230);
  expect(geometry.right.width).toBeGreaterThanOrEqual(280);
  expect(geometry.bodyScroll).toBeLessThanOrEqual(902);
  expect(geometry.leftOverflow).toBe('auto');
  expect(geometry.detailOverflow).toBe('auto');
  expect(Math.abs(geometry.detailHeight - geometry.layerSectionHeight)).toBeLessThanOrEqual(2);
  expect(geometry.rightOverflow).toBe('auto');

  await expect(page.getByRole('tab', { name: 'Слои' })).toHaveAttribute('aria-selected', 'true');
  await expect(page.locator('#canvas-empty')).toContainText('В документе нет страниц');
  await expect(page.locator('#canvas-empty').getByRole('button',{name:'Добавить первую страницу'})).toBeEnabled();
  const previewButton = page.getByRole('button', { name: 'Preview', exact: true });
  await expect(previewButton).toBeDisabled();
  await expect(previewButton).toHaveAccessibleDescription('Создайте или выберите экран, чтобы открыть Preview.');
  await expect(previewButton).toHaveAttribute('title', 'Создайте или выберите экран, чтобы открыть Preview.');
  await expect(page.locator('#export-json')).toBeHidden();
  await page.locator('#file-menu-trigger').click();
  await expect(page.getByRole('menuitem',{name:'История версий'})).toBeVisible();
  await expect(page.locator('#version-history-panel')).toBeHidden();
  await expect(page.getByRole('menuitem',{name:'Удалить документ'})).toHaveCount(0);
  await page.getByRole('menuitem',{name:'Экспорт',exact:true}).hover();
  await expect(page.locator('#export-json')).toBeVisible();
  await page.keyboard.press('Escape');
  await page.keyboard.press('Escape');
  await expect(page.locator('#export-json')).toBeHidden();
  await page.screenshot({ path: testInfo.outputPath('editor-shell-empty.png') });

  await page.locator('#canvas-empty').getByRole('button',{name:'Добавить первую страницу'}).click();
  await expect(page.locator('#pages button.page-select')).toHaveCount(1);
  await expect(page.locator('#canvas-empty')).toContainText('На странице нет экранов');
  await page.locator('#canvas-empty').getByRole('button',{name:'Добавить первый экран'}).click();
  await expect(page.locator('#screen-create')).toBeVisible();
  await openSize(page,'#screen-create'); await page.getByLabel('Ширина экрана').fill('800');
  await page.getByLabel('Высота экрана').fill('600');
  await page.locator('#screen-create button[type=submit]').click();
  await expect(page.locator('#pages > li > #screens')).toHaveCount(1);
  await expect(page.locator('#screen-boundary')).toBeVisible();
  await expect(page.locator('#canvas-empty')).toBeHidden();
  await expect(previewButton).toBeEnabled();
  await expect(previewButton).not.toHaveAttribute('aria-describedby', 'preview-unavailable-reason');

  const created = page.waitForResponse(res => res.url().endsWith('/commands/add-node'));
  await page.getByRole('button', { name: 'Добавить контейнер' }).click();
  expect((await created).ok()).toBeTruthy();
  await expect(page.locator('#layers [aria-selected=true]')).toHaveCount(1);
  await expect(page.locator('#visual-inspector')).toBeVisible();
  await page.screenshot({ path: testInfo.outputPath('editor-shell-selected.png') });

  const selection = await page.locator('#layers [aria-selected=true]').getAttribute('data-id');
  const zoom = await page.locator('#zoom-level').textContent();
  await page.getByRole('button', { name: 'Показать или скрыть слои' }).click();
  await expect(page.locator('.layers-sidebar')).toBeHidden();
  await page.getByRole('button', { name: 'Показать или скрыть слои' }).click();
  await expect(page.locator('#layers [aria-selected=true]')).toHaveAttribute('data-id', selection);
  await expect(page.locator('#zoom-level')).toHaveText(zoom);
  const inspections=[];
  page.on('request',req=>{if(new URL(req.url()).pathname.endsWith('/behavior'))inspections.push(req.url());});
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview=page.locator('#editor-preview'),header=preview.locator('.preview-header');
  await expect(preview).toBeVisible();
  await expect(preview.locator('#preview-viewport [data-preview-screen]')).toBeVisible();
  await expect(header.getByRole('button',{name:'Вернуться в редактор'})).toBeVisible();
  await expect(header.getByRole('button',{name:'Назад',exact:true})).toBeDisabled();
  await expect(header.getByRole('button',{name:'Сбросить',exact:true})).toBeEnabled();
  await expect(header.getByRole('group',{name:'Тема приложения'})).toHaveCount(0);
  await expect(page.locator('#application-theme-preview')).toHaveCount(0);
  await expect(preview.locator('#preview-state-inspector')).toHaveCount(0);
  expect(inspections).toHaveLength(0);
  await page.screenshot({path:testInfo.outputPath('preview-compact.png')});
  const previewHeaderHeight=(await header.boundingBox()).height;
  expect(previewHeaderHeight).toBeLessThanOrEqual(54);
  const more=header.getByRole('button',{name:'Дополнительные действия Preview'});
  const inspector=preview.locator('#preview-state-inspector');
  const display=preview.locator('#preview-display');
  const geometryBefore=await display.boundingBox();
  await more.click();
  await expect(page.getByRole('menuitem',{name:'Инспектор состояния',exact:true})).toBeVisible();
  await page.screenshot({path:testInfo.outputPath('preview-compact-menu.png')});
  await page.getByRole('menuitem',{name:'Инспектор состояния',exact:true}).click();
  await expect(inspector.getByText('На этой поверхности нет привязок')).toBeVisible();
  expect(inspections.length).toBeGreaterThan(0);
  expect(await display.boundingBox()).toEqual(geometryBefore);
  const inspectorGeometry=await inspector.boundingBox();
  const headerGeometry=await header.boundingBox();
  expect(inspectorGeometry.y-headerGeometry.y-headerGeometry.height).toBeLessThanOrEqual(12);
  await page.screenshot({path:testInfo.outputPath('preview-compact-inspector.png')});
  await inspector.getByRole('button',{name:'Закрыть инспектор состояния'}).click();
  await expect(inspector).toHaveCount(0);
  await expect(more).toBeFocused();
  await more.click();
  await page.getByRole('menuitem',{name:'Инспектор состояния',exact:true}).click();
  await inspector.getByRole('button',{name:'Закрыть инспектор состояния'}).focus();
  await page.keyboard.press('Escape');
  await expect(inspector).toHaveCount(0);
  await page.setViewportSize({width:760,height:900});
  await expect(header.getByRole('button',{name:'Вернуться в редактор'})).toBeVisible();
  await expect(more).toBeVisible();
  expect(await header.evaluate(el=>el.scrollWidth<=el.clientWidth+1)).toBeTruthy();
  await page.setViewportSize({width:1440,height:900});
  const themes = page.getByRole('group', { name: 'Тема документа', exact: true });
  await expect(themes.getByRole('button', { name: 'Светлая тема' })).toHaveAttribute('aria-pressed', 'true');
  await page.screenshot({ path: testInfo.outputPath('editor-shell-preview.png') });
  await themes.getByRole('button', { name: 'Тёмная тема' }).click();
  await expect(themes.getByRole('button', { name: 'Тёмная тема' })).toHaveAttribute('aria-pressed', 'true');
  await expect(themes.getByRole('button', { name: 'Светлая тема' })).toHaveAttribute('aria-pressed', 'false');
  await page.screenshot({ path: testInfo.outputPath('editor-shell-preview-dark.png') });
  await more.click();
  await page.getByRole('menuitem',{name:'Инспектор состояния',exact:true}).click();
  await expect(inspector).toBeVisible();
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await expect(page.locator('#layers [aria-selected=true]')).toHaveAttribute('data-id', selection);
  await previewButton.click();
  await expect(preview).toBeVisible();
  await expect(inspector).toHaveCount(0);
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
});

test('screen presets initialize dimensions, follow manual edits, and reset together', async ({ page }) => {
  await openEditor(page);
  await page.getByRole('button', { name: 'Создать страницу', exact: true }).click();

  await openSize(page,'#screen-create');
  const preset = page.locator('#screen-preset');
  const width = page.getByLabel('Ширина экрана');
  const height = page.getByLabel('Высота экрана');
  await expect(preset.locator('[data-preset="1440x900"]')).toHaveAttribute('aria-pressed','true');
  await expect(width).toHaveValue('1440');
  await expect(height).toHaveValue('900');

  await preset.locator('[data-preset="390x844"]').click();
  await expect(width).toHaveValue('390');
  await expect(height).toHaveValue('844');
  await width.fill('420');
  await expect(preset.locator('[aria-pressed=true]')).toHaveCount(0);

  await preset.locator('[data-preset="768x1024"]').click();
  await expect(width).toHaveValue('768');
  await expect(height).toHaveValue('1024');
  await expect(width).toHaveValue('768');
  await expect(height).toHaveValue('1024');

  await width.fill('1440');
  await expect(preset.locator('[aria-pressed=true]')).toHaveCount(0);
  await height.fill('900');
  await expect(preset.locator('[data-preset="1440x900"]')).toHaveAttribute('aria-pressed','true');

  await preset.locator('[data-preset="390x844"]').click();
  await page.locator('#screen-create').evaluate(form => form.reset());
  await expect(preset.locator('[data-preset="1440x900"]')).toHaveAttribute('aria-pressed','true');
  await expect(width).toHaveValue('1440');
  await expect(height).toHaveValue('900');

  await page.locator('#screen-create button[type=submit]').click();
  await expect(page.locator('#screens button.screen-select').first()).toContainText('1440 × 900');
});

for (const viewport of [{ width: 1200, height: 800 }, { width: 390, height: 500 }]) {
  test(`navigator menus are not clipped at ${viewport.width}px`, async ({ page }) => {
    await page.setViewportSize(viewport);
    await openEditor(page);
    if (viewport.width <= 1050)
      await page.getByRole('button', { name: 'Показать или скрыть слои' }).click();
    await page.getByRole('button', { name: 'Создать страницу', exact: true }).click();

    async function expectUnclipped(selector) {
      const popup = page.locator(selector);
      await expect(popup).toBeVisible();
      await expect.poll(() => popup.evaluate(element => {
        const { left, right, top, bottom } = element.getBoundingClientRect();
        const points = [[left + 4, top + 4], [right - 4, top + 4],
          [left + 4, bottom - 4], [right - 4, bottom - 4]];
        return left >= 0 && top >= 0 && right <= innerWidth && bottom <= innerHeight &&
          points.every(([x, y]) => element.contains(document.elementFromPoint(x, y)));
      })).toBe(true);
    }

    await expectUnclipped('.screen-options-body');
    await page.locator('#pages > li > .navigator-context-menu > summary').click({ trial: true });
    await openSize(page,'#screen-create');
    await expect(page.getByLabel('Ширина экрана')).toBeVisible();
    await page.locator('#screen-preset [data-preset="390x844"]').click();
    await expect(page.getByLabel('Ширина экрана')).toHaveValue('390');
    await expect(page.getByLabel('Высота экрана')).toHaveValue('844');
    await page.locator('#screen-create button[type=submit]').click();
    await expect(page.locator('#screens .screen-select')).toHaveCount(1);

    await page.locator('#pages > li > .navigator-context-menu > summary').click();
    await expectUnclipped('#pages > li > .navigator-context-menu > .navigator-context-body');
    await page.keyboard.press('Escape');
    await expect(page.locator('#pages > li > .navigator-context-menu > .navigator-context-body')).toBeHidden();
    await expect(page.locator('#pages > li > .navigator-context-menu > summary')).toBeFocused();
    await page.locator('#screens .navigator-context-menu > summary').click();
    await expectUnclipped('#screens .navigator-context-body');
    await expect(page.getByRole('button', { name: /Дублировать экран/ })).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(page.locator('#screens .navigator-context-body')).toBeHidden();
  });
}

test('desktop document navigation and identity share one balanced header and theme moves with canvas controls', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await openEditor(page);
  for (const width of [1440, 1902]) {
    await page.setViewportSize({ width, height: 900 });
    await expect.poll(() => page.evaluate(() => {
      const header = document.querySelector('.app-toolbar').getBoundingClientRect();
      const bounds = selector => document.querySelector(selector).getBoundingClientRect();
      const modes = bounds('.document-mode-switch'), identity = bounds('.document-identity');
      return header.height <= 56 && [modes, identity].every(rect =>
        rect.top >= header.top && rect.bottom <= header.bottom && rect.left >= 0 && rect.right <= innerWidth) &&
        identity.right <= modes.left && Math.abs((modes.left+modes.right)/2-innerWidth/2)<=125;
    })).toBe(true);
  }
  await expect(page.locator('.app-toolbar .document-mode-switch')).toHaveCount(1);
  await expect(page.locator('.canvas-caption-row')).toHaveCount(0);
  const toolbar = page.locator('[data-toolbar-id="canvas-controls"]');
  await show(page,'canvas-view');
  const theme = page.locator('#design-theme');
  await expect(theme).toBeVisible();
  await theme.getByRole('button', { name: 'Тёмная тема' }).click();
  await expect(theme.getByRole('button', { name: 'Тёмная тема' })).toHaveAttribute('aria-pressed', 'true');
  await page.keyboard.press('Escape');
  await toolbar.getByRole('button', { name: 'Положение панели инструментов' }).click();
  await page.getByRole('menuitem', { name: 'Справа', exact: true }).click();
  await expect(toolbar).toHaveAttribute('data-placement', 'right');
  await show(page,'canvas-view');
  await expect(theme).toBeVisible();
  await theme.getByRole('button', { name: 'Светлая тема' }).click();
  await expect(theme.getByRole('button', { name: 'Светлая тема' })).toHaveAttribute('aria-pressed', 'true');
});

test('document library owns the four catalogs and preserves the last section', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await openEditor(page);
  await expect(page.getByRole('tablist',{name:'Режим документа'}).getByRole('tab')).toHaveText(['Редактор','Библиотека','Датасеты','Сценарии','Настройки']);
  await expect(page.getByRole('tablist',{name:'Разделы документа'}).getByRole('tab')).toHaveText(['Слои','Компоненты']);
  await page.locator('#document-mode-library').click();
  await expect(page.getByRole('navigation',{name:'Разделы библиотеки'}).getByRole('button')).toHaveText(['Стили','Токены','Изображения','Шрифты','Компоненты']);
  await expect(page.getByRole('heading', { name: 'Стили оформления', exact: true })).toBeVisible();
  await show(page,'tokens');
  await page.locator('#document-mode-editor').click();
  await expect(page.locator('#token-workspace')).toBeHidden();
  await page.locator('#document-mode-library').click();
  await expect(page.locator('#token-workspace')).toBeVisible();
  await show(page,'fonts');
  await expect(page.getByText('Загруженных семейств нет.')).toBeVisible();
  await page.locator('#library-components').click();
  await expect(page.getByRole('tab',{name:'Компоненты'})).toHaveAttribute('aria-selected','true');
  await expect(page.getByRole('button',{name:'Общие библиотеки',exact:true})).toBeVisible();
  await page.locator('#document-mode-library').click();
  await expect(page.getByText('Загруженных семейств нет.')).toBeVisible();
});

test('narrow editor keeps full page unscrolled and panels accessible', async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await openEditor(page);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await expect(page.locator('.layers-sidebar')).toBeHidden();
  await page.getByRole('button', { name: 'Показать или скрыть слои' }).click();
  await expect(page.locator('.layers-sidebar')).toBeVisible();
  await expect(page.getByRole('tab', { name: 'Ресурсы' })).toHaveCount(0);
  await expect(page.locator('#asset-upload-form')).toHaveCount(0);
  await page.locator('#document-mode-library').click();
  await page.locator('#library-images').click();
  await expect(page.locator('#image-workspace')).toBeVisible();
  await page.locator('#document-mode-editor').click();
  await page.getByRole('button', { name: 'Показать или скрыть слои' }).click();
  await page.getByRole('button', { name: 'Показать или скрыть инспектор' }).click();
  await expect(page.locator('.properties-sidebar')).toBeVisible();
  await page.screenshot({ path: testInfo.outputPath('editor-shell-mobile.png') });
});

test('document toolbar keeps all actions inside narrow viewports', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await openEditor(page);
  for (const width of [1440, 1280, 1121, 1024, 768, 640, 481, 480, 414, 390, 375, 361, 320]) {
    await page.setViewportSize({ width, height: 844 });
    await expect.poll(() => page.locator('#editor-design').evaluate(editor => {
      const actions = editor.querySelectorAll('#file-menu-trigger, .document-mode-switch > button');
      const outside = [...actions].filter(action => action.getClientRects().length > 0).flatMap(action => {
        const rect = action.getBoundingClientRect();
        return rect.width > 0 && rect.left >= 0 && rect.right <= innerWidth ? [] : [{
          action: action.id || action.getAttribute('aria-label') || action.textContent,
          left: rect.left, right: rect.right, width: rect.width
        }];
      });
      const overflow = Math.max(0, document.documentElement.scrollWidth - innerWidth);
      const overflowingElements = overflow === 0 ? [] : [...document.querySelectorAll('body *')].filter(element => {
        if (!element.getClientRects().length) return false;
        const rect = element.getBoundingClientRect();
        if (rect.right <= innerWidth || rect.width <= 0) return false;
        // Descendants of locally clipped/scrollable containers cannot cause page overflow.
        for (let parent = element.parentElement; parent && parent !== document.body; parent = parent.parentElement) {
          if (getComputedStyle(parent).overflowX !== 'visible') return false;
        }
        return true;
      }).slice(0, 20).map(element => ({
        element: element.tagName + (element.id ? '#' + element.id : ''),
        className: element.getAttribute('class'),
        right: element.getBoundingClientRect().right
      }));
      return { overflow, outside, overflowingElements };
    }), { message: 'Document toolbar and mode tabs at viewport width ' + width }).toEqual({ overflow: 0, outside: [], overflowingElements: [] });
    await page.locator('#file-menu-trigger').click();
    await expect(page.getByRole('menuitem', { name: 'История версий' })).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('menuitem', { name: 'История версий' })).toBeHidden();
    await show(page,'history');
    await expect(page.locator('#version-history-panel')).toBeVisible();
    await page.locator('#close-version-history').click();
    await expect(page.locator('#version-history-panel')).toBeHidden();
  }
});

test('desktop document identity has priority over status and controls', async ({page,request},testInfo)=>{
  await page.setViewportSize({width:1440,height:940});
  const documentId=require('node:crypto').randomUUID(),name='Coffee UI Kit — Catalog and product variants';
  const response=await request.post('/api/v1/documents',{headers:{Authorization:'Bearer '+bearer},data:{documentId,name}});
  expect(response.ok(),await response.text()).toBeTruthy();
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен').fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await expect(page.locator('#document-title')).toHaveText(name);
  await expect(page.locator('.document-connection-indicator')).toHaveAttribute('data-state','connected');
  const metrics=await page.locator('#document-title').evaluate(el=>({width:el.clientWidth,scrollWidth:el.scrollWidth}));
  expect(metrics.width).toBeGreaterThanOrEqual(metrics.scrollWidth-1);
  await expect(page.locator('#revision')).toHaveClass('visually-hidden');
  await expect(page.locator('#connection-status')).toHaveClass('visually-hidden');
  const header=await page.locator('.app-toolbar').boundingBox();
  expect(header.height).toBe(52);
  await page.screenshot({path:testInfo.outputPath('document-header.png')});
});

test('document connection indicator does not imply connected during recovery', async ({page,request})=>{
  const documentId=require('node:crypto').randomUUID();
  const response=await request.post('/api/v1/documents',{headers:{Authorization:'Bearer '+bearer},data:{documentId,name:'Offline status'}});
  expect(response.ok(),await response.text()).toBeTruthy();
  let disconnected=true;
  await page.route('**/events?*',route=>disconnected?route.fulfill({status:503,body:'Unavailable'}):route.continue());
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен').fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  const indicator=page.locator('.document-connection-indicator');
  await expect(indicator).toHaveAttribute('data-state','offline',{timeout:15000});
  await expect(page.locator('#connection-status')).toContainText('Связь прервана');
  await page.locator('#file-menu-trigger').click();
  await expect(page.locator('.document-menu-status')).toContainText('Связь прервана');
  await page.keyboard.press('Escape');
  disconnected=false;
  await expect(indicator).toHaveAttribute('data-state','connected',{timeout:15000});
  await expect(page.locator('#connection-status')).toContainText('Подключено');
});

test('navigation and selected-screen layers are separate, resizable and keyboard accessible', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await openEditor(page);
  await page.getByRole('button', { name: 'Создать страницу', exact: true }).click();
  const pageNode = page.locator('#pages > li > .page-select');
  await expect(pageNode).toHaveAttribute('aria-expanded', 'true');

  await openSize(page,'#screen-create'); await page.getByLabel('Ширина экрана').fill('800');
  await page.getByLabel('Высота экрана').fill('600');
  await page.locator('#screen-create button[type=submit]').click();
  await expect(page.locator('#pages > li > #screens .screen-select')).toHaveCount(1);
  await expect(page.locator('#layers')).toHaveAttribute('role', 'tree');

  const splitter = page.getByRole('separator', { name: 'Изменить высоту навигации и дерева слоёв' });
  const previous = Number(await splitter.getAttribute('aria-valuenow'));
  await splitter.focus();
  await page.keyboard.press('ArrowDown');
  expect(Number(await splitter.getAttribute('aria-valuenow'))).toBe(previous + 5);
  await page.keyboard.press('ArrowUp');
  await expect(splitter).toHaveAttribute('aria-valuenow', String(previous));

  await pageNode.click();
  await expect(pageNode).toHaveAttribute('aria-expanded', 'false');
  await expect(page.locator('#screens')).toBeHidden();
  await pageNode.click();
  await expect(page.locator('#screens')).toBeVisible();

  const response = page.waitForResponse(res => res.url().endsWith('/commands/add-node'));
  await page.getByRole('button', { name: 'Добавить контейнер' }).click();
  expect((await response).ok()).toBeTruthy();
  await expect(page.locator('#layers [aria-selected=true]')).toHaveCount(1);
  await expect(page.locator('#pages > li > #screens .screen-select')).toHaveCount(1);
});


test('application theme is global, follows the system only in System mode and persists', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.emulateMedia({ colorScheme: 'dark' });
  await openEditor(page);
  const root = page.locator('html');
  const panels = ['.layers-sidebar', '.properties-sidebar', '.app-toolbar'];
  async function expectChrome(scheme, surface) {
    await expect(root).toHaveCSS('color-scheme', scheme);
    for (const selector of panels) {
      await expect(page.locator(selector)).toHaveCSS('background-color', surface);
    }
    await expect(page.locator('.properties-sidebar')).toHaveCSS('color-scheme', scheme);
  }
  const editorPath = new URL(page.url()).pathname;
  const preference = page.locator('#application-theme-settings');
  async function selectTheme(theme) {
    await show(page,'settings');
    const button=preference.locator('[data-theme="'+theme+'"]');
    await button.click();
    await expect(button).toHaveAttribute('aria-pressed','true');
    await page.locator('#home-documents').click();
    await page.locator('#document-list a[href="'+editorPath+'"]').click();
    await expect(page.locator('#editor-view')).toBeVisible();
  }
  const light = 'rgb(255, 255, 255)', dark = 'rgb(32, 40, 54)';
  await expectChrome('dark', dark);
  await page.emulateMedia({ colorScheme: 'light' });
  await expectChrome('light', light);
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectChrome('dark', dark);
  await selectTheme('Light');
  await expectChrome('light', light);
  await page.emulateMedia({ colorScheme: 'light' });
  await expectChrome('light', light);
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectChrome('light', light);
  await selectTheme('Dark');
  await page.emulateMedia({ colorScheme: 'light' });
  await expectChrome('dark', dark);
  await page.locator('#document-mode-library').click();
  await page.locator('#library-tokens').click();
  await expect(page.locator('#token-workspace')).toHaveCSS('color-scheme', 'dark');
  await expect(page.locator('#token-workspace')).toHaveCSS('background-color', dark);
  await page.locator('#document-mode-editor').click();
  await expectChrome('dark', dark);
  await page.getByRole('tab', { name: 'Взаимодействия', exact: true }).click();
  await expect(page.locator('#shell-prototype')).toHaveCSS('color-scheme', 'dark');
  await page.getByRole('tab', { name: 'Дизайн', exact: true }).click();
  await selectTheme('System');
  await expectChrome('light', light);
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectChrome('dark', dark);
  expect(await page.evaluate(() => localStorage.getItem('figvam.applicationTheme'))).toBe('System');
  await page.goto('/');
  const guestTheme=page.locator('#application-theme-root');
  await expect(guestTheme.locator('[data-theme=System]')).toHaveAttribute('aria-pressed','true');
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await expect(guestTheme).toHaveCount(0);
  await page.locator('#home-settings').click();
  await expect(preference.locator('[data-theme=System]')).toHaveAttribute('aria-pressed','true');
  await expect(preference.locator('[data-theme=Dark]')).toHaveAttribute('aria-pressed','false');
  await preference.locator('[data-theme=Light]').click();
  await expect(root).toHaveCSS('color-scheme', 'light');
  await page.reload();
  await expect(root).toHaveCSS('color-scheme', 'light');
  expect(await page.evaluate(() => localStorage.getItem('figvam.applicationTheme'))).toBe('Light');
});

test('document menu opens history and metadata; the breadcrumb returns to the catalog', async ({page})=>{
  await openEditor(page);
  await page.locator('#file-menu-trigger').click();
  await expect(page.getByRole('menuitem')).toHaveCount(5);
  await expect(page.getByRole('menuitem',{name:'Поиск и замена',exact:true})).toBeVisible();
  await expect(page.getByLabel('Имя документа',{exact:true})).toBeHidden();
  await expect(page.locator('#version-history-panel')).toBeHidden();
  await expect(page.locator('.document-menu-status')).toContainText('ревизия');
  await page.getByRole('menuitem',{name:'Сведения о документе'}).click();
  const details=page.getByRole('dialog',{name:'Сведения о документе'});
  const closeDetails=details.getByRole('button',{name:'Закрыть сведения'});
  await expect(details).toBeVisible();
  await expect(details).toContainText('Editor shell test');
  await expect(details).toContainText('Владелец');
  await expect(closeDetails).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(details).toBeHidden();
  await expect(page.locator('#file-menu-trigger')).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('menuitem',{name:'Переименовать…'})).toBeFocused();
  await page.keyboard.press('End');
  await expect(page.getByRole('menuitem',{name:'Сведения о документе'})).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(closeDetails).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(details).toBeHidden();
  await expect(page.locator('#file-menu-trigger')).toBeFocused();
  await page.getByRole('link',{name:'← Документы'}).click();
  await expect(page.locator('#documents-view')).toBeVisible();
  await page.getByRole('link',{name:'Editor shell test',exact:true}).click();
  await expect(page.locator('#editor-view')).toBeVisible();
  await show(page,'history');
  await expect(page.locator('#version-history-panel')).toBeVisible();
  await page.locator('#close-version-history').click();
  await expect(page.locator('#version-history-panel')).toBeHidden();
});

test('canvas tools dock without covering the viewport and can be dragged back to floating', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await openEditor(page);
  const toolbar = page.locator('[data-toolbar-id="canvas-controls"]');
  const viewport = page.locator('#viewport');
  const surface = page.locator('.toolbar-docking-surface');
  const menu = toolbar.getByRole('button', { name: 'Положение панели инструментов' });
  await expect(toolbar).toHaveAttribute('data-placement', 'top');
  await menu.click();
  await page.getByRole('menuitem',{name:'Плавающая',exact:true}).click();
  await expect(toolbar).toHaveAttribute('data-placement','floating');
  const original = await viewport.boundingBox();
  for (const [edge, label] of [['top','Сверху'], ['bottom','Снизу'], ['left','Слева'], ['right','Справа']]) {
    await menu.click();
    await page.getByRole('menuitem', { name: label, exact: true }).click();
    await expect(toolbar).toHaveAttribute('data-placement', edge);
    await expect.poll(async () => {
      const v = await viewport.boundingBox(), t = await toolbar.boundingBox();
      if (!v || !t) return false;
      if (edge === 'top') return t.y + t.height <= v.y + 1 && v.height <= original.height + 1;
      if (edge === 'bottom') return v.y + v.height <= t.y + 1 && v.height < original.height;
      if (edge === 'left') return t.x + t.width <= v.x + 1 && v.width < original.width;
      return v.x + v.width <= t.x + 1 && v.width < original.width;
    }).toBe(true);
    await expect(page.locator('#zoom-level')).toBeVisible();
  }
  const grip = toolbar.getByRole('button', { name: 'Переместить панель инструментов' });
  const from = await grip.boundingBox(), bounds = await surface.boundingBox();
  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
  await page.mouse.down();
  await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2, { steps: 15 });
  await page.mouse.up();
  await expect(toolbar).toHaveAttribute('data-placement', 'floating');
  await menu.click();
  await page.getByRole('menuitem', { name: 'Снизу', exact: true }).click();
  await expect.poll(() => page.evaluate(() => JSON.parse(localStorage.getItem('figvam.toolbar.canvas-controls.v1')).edge)).toBe('bottom');
});

test('drawing tools dock independently and preserve the addition options', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await openEditor(page);
  const drawing = page.locator('[data-toolbar-id="drawing-tools"]');
  const canvas = page.locator('[data-toolbar-id="canvas-controls"]');
  const viewport = page.locator('#viewport');
  await expect(drawing).toHaveAttribute('data-placement', 'top');
  await expect(canvas).toHaveAttribute('data-placement', 'top');
  await expect(drawing.getByText('Инструменты', { exact: true })).toHaveCount(0);
  await expect(drawing.getByRole('button', { name: 'Выбор и перемещение' })).toHaveAttribute('title', 'Выбор и перемещение');
  await expect(canvas.getByRole('combobox', { name: 'Шаг сетки' })).toHaveCount(0);
  await show(page,'canvas-view');
  await expect(page.getByRole('combobox', { name: 'Шаг сетки' })).toBeVisible();
  await expect(page.getByRole('combobox', { name: 'Шаг сетки' })).toHaveAttribute('title', 'Шаг сетки');
  await expect(page.getByRole('button', { name: 'Показать сетку' })).toHaveAttribute('title', 'Показать сетку');
  await page.keyboard.press('Escape');
  async function dock(toolbar, label) {
    await toolbar.getByRole('button', { name: 'Положение панели инструментов' }).click();
    await page.getByRole('menuitem', { name: label, exact: true }).click();
  }
  await dock(drawing, 'Слева');
  await dock(canvas, 'Слева');
  await expect(drawing).toHaveAttribute('data-placement', 'left');
  await expect(canvas).toHaveAttribute('data-placement', 'left');
  await expect.poll(async () => {
    const d = await drawing.boundingBox(), c = await canvas.boundingBox(), v = await viewport.boundingBox();
    return !!d && !!c && !!v && d.x + d.width <= c.x + 1 && c.x + c.width <= v.x + 1;
  }).toBe(true);
  await drawing.locator('.palette-options > summary').click();
  await expect(drawing.locator('.drawing-palette-popup')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(drawing.locator('.drawing-palette-popup')).toBeHidden();
  await dock(drawing, 'Плавающая');
  await expect(drawing).toHaveAttribute('data-placement', 'floating');
  await expect(canvas).toHaveAttribute('data-placement', 'left');
  await expect(drawing.getByRole('button', { name: 'Выбор и перемещение' })).toBeVisible();
  await expect.poll(() => page.evaluate(() => JSON.parse(localStorage.getItem('figvam.toolbar.drawing-tools.v1')).mode)).toBe('floating');
  await dock(drawing, 'Сбросить положение');
  await expect(drawing).toHaveAttribute('data-placement', 'top');
});

test('horizontal toolbars share a row, wrap on resize and return to one row', async ({ page }) => {
  await page.setViewportSize({ width: 2200, height: 900 });
  await openEditor(page);
  const drawing = page.locator('[data-toolbar-id="drawing-tools"]');
  const canvas = page.locator('[data-toolbar-id="canvas-controls"]');
  const viewport = page.locator('#viewport');
  const surface = page.locator('.toolbar-docking-surface');
  const original = await viewport.boundingBox();
  const defaultX=(await canvas.boundingBox()).x;
  const grip = canvas.getByRole('button', { name: 'Переместить панель инструментов' });
  const from = await grip.boundingBox(), bounds = await surface.boundingBox();
  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
  await page.mouse.down();
  await page.mouse.move(bounds.x + bounds.width * .55, bounds.y + 12, { steps: 15 });
  await page.mouse.up();
  await expect(canvas).toHaveAttribute('data-placement', 'top');
  const sameRow = async () => {
    const d = await drawing.boundingBox(), c = await canvas.boundingBox(), v = await viewport.boundingBox();
    return !!d && !!c && !!v && Math.abs(d.y - c.y) <= 1 &&
      d.x + d.width <= c.x + 1 && c.x + c.width <= v.x + v.width + 1 &&
      Math.max(d.y + d.height, c.y + c.height) <= v.y + 1;
  };
  await expect.poll(sameRow).toBe(true);
  await expect.poll(async()=> (await canvas.boundingBox()).x).toBeLessThan(defaultX-50);
  const anchor=await page.evaluate(()=>JSON.parse(localStorage.getItem('figvam.toolbar.canvas-controls.v1')).position);
  expect(anchor).toBeGreaterThan(0);expect(anchor).toBeLessThan(1);
  await expect.poll(async () => Math.abs((await viewport.boundingBox()).height - original.height)).toBeLessThanOrEqual(10);
  await page.setViewportSize({ width: 1150, height: 900 });
  await expect.poll(async () => {
    const d = await drawing.boundingBox(), c = await canvas.boundingBox(), v = await viewport.boundingBox();
    return !!d && !!c && !!v && d.y + d.height <= c.y + 1 && c.y + c.height <= v.y + 1;
  }).toBe(true);
  await page.setViewportSize({ width: 2200, height: 900 });
  await expect.poll(sameRow).toBe(true);
  await page.reload();
  await page.getByLabel('Bearer-токен', {exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await expect(page.locator('#editor-view')).toBeVisible();
  await expect(drawing).toHaveAttribute('data-placement', 'top');
  await expect(canvas).toHaveAttribute('data-placement', 'top');
  expect(await page.evaluate(()=>JSON.parse(localStorage.getItem('figvam.toolbar.canvas-controls.v1')).position)).toBe(anchor);
  await expect.poll(sameRow).toBe(true);
  for (const toolbar of [drawing, canvas]) {
    await toolbar.getByRole('button', { name: 'Положение панели инструментов' }).click();
    await page.getByRole('menuitem', { name: 'Снизу', exact: true }).click();
  }
  await expect.poll(async () => {
    const d = await drawing.boundingBox(), c = await canvas.boundingBox(), v = await viewport.boundingBox();
    return !!d && !!c && !!v && Math.abs(d.y - c.y) <= 1 &&
      d.x + d.width <= c.x + 1 && v.y + v.height <= d.y + 1;
  }).toBe(true);
});

test('dock target thickness matches the dragged toolbar in its current orientation', async ({ page }) => {
  await page.setViewportSize({ width: 2200, height: 900 });
  await openEditor(page);
  const toolbar = page.locator('[data-toolbar-id="canvas-controls"]');
  const grip = toolbar.getByRole('button', { name: 'Переместить панель инструментов' });
  const surface = page.locator('.toolbar-docking-surface');
  for (const [label, placement, edges, dimension] of [
    ['Сверху', 'top', ['top', 'bottom'], 'height'],
    ['Слева', 'left', ['left', 'right'], 'width'],
  ]) {
    await toolbar.getByRole('button', { name: 'Положение панели инструментов' }).click();
    await page.getByRole('menuitem', { name: label, exact: true }).click();
    await expect(toolbar).toHaveAttribute('data-placement', placement);
    const from = await grip.boundingBox(), bounds = await surface.boundingBox();
    await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2, { steps: 10 });
    await expect(toolbar).toHaveAttribute('data-dragging', 'true');
    for (const edge of edges) {
      const target = page.locator(`.toolbar-dock-target[data-edge="${edge}"]`);
      await expect(target).toHaveAttribute('data-active', 'true');
      await expect.poll(async () => Math.abs((await target.boundingBox())[dimension] -
        (await toolbar.boundingBox())[dimension])).toBeLessThanOrEqual(1);
    }
    await page.keyboard.press('Escape');
    await page.mouse.up();
    await expect(toolbar).toHaveAttribute('data-dragging', 'false');
    await expect(page.locator('.toolbar-dock-target[data-active="true"]')).toHaveCount(0);
  }
});

test('canvas zoom stays compact at 1100px and View groups settings behind one labelled button', async ({page},testInfo)=>{
  await page.setViewportSize({width:1100,height:850});
  await openEditor(page);
  await page.getByRole('button',{name:'Создать страницу',exact:true}).click();
  await show(page,'screen');
  await page.locator('#screen-create').getByRole('button',{name:'Создать экран',exact:true}).click();
  await expect(page.locator('#screen-boundary')).toBeVisible();
  const toolbar=page.locator('[data-toolbar-id="canvas-controls"]');
  const view=toolbar.getByRole('button',{name:'Вид',exact:true});
  await expect(view).toBeVisible();
  await expect(toolbar.getByText('Масштаб',{exact:true})).toHaveCount(0);
  await expect(toolbar.getByRole('button',{name:'Вместить экран'})).toBeVisible();
  await expect.poll(()=>toolbar.evaluate(el=>el.scrollWidth<=el.clientWidth && el.scrollHeight<=el.clientHeight)).toBe(true);
  await expect(page.getByRole('combobox',{name:'Шаг сетки'})).toBeHidden();
  await view.focus();
  await page.keyboard.press('Enter');
  const popup=page.getByRole('dialog',{name:'Настройки вида холста'});
  await expect(popup).toBeVisible();
  for(const name of ['Сетка','Привязка','Направляющие','Отображение']){
    await expect(popup.getByRole('heading',{name,exact:true})).toBeVisible();
  }
  const step=popup.getByRole('combobox',{name:'Шаг сетки'});
  await step.selectOption('25');
  await expect(step).toHaveValue('25');
  await page.keyboard.press('Escape');
  await expect(popup).toBeHidden();
  await expect(view).toBeFocused();
  const grid=toolbar.getByRole('button',{name:'Показать сетку',exact:true});
  const shown=await grid.getAttribute('aria-pressed');
  await grid.click();
  await expect(grid).toHaveAttribute('aria-pressed', shown==='true'?'false':'true');
  await page.screenshot({path:testInfo.outputPath('canvas-view-1100.png')});
});

test('document tabs stay put and side panels resize, collapse and restore locally', async ({page},testInfo)=>{
  await page.setViewportSize({width:1440,height:940});
  await openEditor(page);
  const tabs=page.getByRole('tablist',{name:'Режим документа'}).getByRole('tab');
  const positions=()=>tabs.evaluateAll(items=>items.map(item=>{
    const {x,y,width,height}=item.getBoundingClientRect();return {x,y,width,height};
  }));
  const initial=await positions();
  for(const name of ['Библиотека','Датасеты','Сценарии','Настройки','Редактор']){
    const tab=page.getByRole('tab',{name,exact:true});
    await tab.click();
    await expect(tab).toHaveAttribute('aria-selected','true');
    await expect.poll(positions).toEqual(initial);
  }
  await page.getByRole('tab',{name:'Редактор',exact:true}).press('ArrowRight');
  await expect(page.getByRole('tab',{name:'Библиотека',exact:true})).toBeFocused();
  await page.getByRole('tab',{name:'Библиотека',exact:true}).press('Home');
  await expect(page.getByRole('tab',{name:'Редактор',exact:true})).toBeFocused();
  await expect(page.locator('.app-toolbar .sidebar-toggle')).toHaveCount(0);
  const left=page.locator('.layers-sidebar'),right=page.locator('.properties-sidebar');
  const width=async locator=>(await locator.boundingBox()).width;
  const leftInitial=await width(left),rightInitial=await width(right);
  for(const side of ['left','right'])expect(await width(page.locator('.workspace-divider--'+side))).toBe(6);
  const canvasInitial=await width(page.locator('#viewport'));
  async function drag(side,delta){
    const box=await page.locator('.workspace-divider--'+side+' .workspace-resize-handle').boundingBox();
    const x=box.x-1;
    await page.mouse.move(x,box.y+80);
    await page.mouse.down();await page.mouse.move(x+delta,box.y+80,{steps:8});await page.mouse.up();
  }
  await drag('left',90);
  await expect.poll(()=>width(left)).toBe(leftInitial+90);
  await expect.poll(()=>width(right)).toBe(rightInitial);
  await drag('right',-70);
  await expect.poll(()=>width(right)).toBe(rightInitial+70);
  await expect.poll(()=>width(page.locator('#viewport'))).toBe(canvasInitial-160);
  const rightHandle=page.getByRole('separator',{name:'Изменить ширину: инспектор'});
  await rightHandle.press('ArrowRight');
  await expect.poll(()=>width(right)).toBe(rightInitial+54);
  const leftToggle=page.getByRole('button',{name:'Показать или скрыть слои'});
  const rightToggle=page.getByRole('button',{name:'Показать или скрыть инспектор'});
  async function expectEmbedded(side,expectedWidth){
    const rail=await page.locator('.workspace-divider--'+side).boundingBox();
    const button=await page.locator('.workspace-divider--'+side+' .workspace-collapse').boundingBox();
    expect(rail.width).toBe(expectedWidth);
    expect(button.width).toBeLessThanOrEqual(rail.width);
    expect(button.x).toBeGreaterThanOrEqual(rail.x);
    expect(button.x+button.width).toBeLessThanOrEqual(rail.x+rail.width);
  }
  for(const side of ['left','right'])await expectEmbedded(side,6);
  const leftButton=await leftToggle.boundingBox();
  await page.mouse.click(leftButton.x-3,leftButton.y+leftButton.height/2);
  await rightToggle.click();
  await expect(left).toBeHidden();await expect(right).toBeHidden();
  await expect(leftToggle).toBeVisible();await expect(rightToggle).toBeVisible();
  for(const side of ['left','right'])await expectEmbedded(side,10);
  expect(await width(page.locator('#viewport'))).toBeGreaterThan(canvasInitial);
  await page.getByRole('tab',{name:'Библиотека',exact:true}).click();
  await expect(leftToggle).toBeHidden();await expect.poll(positions).toEqual(initial);
  await page.getByRole('tab',{name:'Редактор',exact:true}).click();
  await expect(left).toBeHidden();await expect(right).toBeHidden();
  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await expect(leftToggle).toBeVisible();await expect(left).toBeHidden();await expect(right).toBeHidden();
  await leftToggle.click();await rightToggle.click();
  await expect.poll(()=>width(left)).toBe(leftInitial+90);
  await expect.poll(()=>width(right)).toBe(rightInitial+54);
  await page.screenshot({path:testInfo.outputPath('workspace-resized.png')});
  await page.emulateMedia({colorScheme:'dark'});
  await expect(page.locator('html')).toHaveCSS('color-scheme','dark');
  await page.screenshot({path:testInfo.outputPath('workspace-resized-dark.png')});
  await page.setViewportSize({width:390,height:844});
  await expect(left).toBeHidden();await expect(right).toBeHidden();
  async function expectDrawerTargets(){
    for(const control of [leftToggle,rightToggle]){
      const box=await control.boundingBox();
      expect(box.width).toBeGreaterThanOrEqual(44);expect(box.height).toBeGreaterThanOrEqual(44);
      expect(box.x).toBeGreaterThanOrEqual(0);expect(box.x+box.width).toBeLessThanOrEqual(390);
    }
    await expect(page.locator('.workspace-resize-handle')).toHaveCount(0);
  }
  await expectDrawerTargets();
  const mobileTabs=await positions();
  for(const name of ['Библиотека','Датасеты','Сценарии','Настройки','Редактор']){
    await page.getByRole('tab',{name,exact:true}).click();
    await expect.poll(positions).toEqual(mobileTabs);
  }
  await leftToggle.click();await expect(left).toBeVisible();await expect(right).toBeHidden();
  await expectDrawerTargets();
  await rightToggle.click();await expect(left).toBeHidden();await expect(right).toBeVisible();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBe(390);
  await page.setViewportSize({width:1440,height:940});
  await expect.poll(()=>width(left)).toBe(leftInitial+90);
  await expect.poll(()=>width(right)).toBe(rightInitial+54);
});

test('compact workspace command bars keep document tools and screen status out of navigation',async({page},testInfo)=>{
  await page.setViewportSize({width:1640,height:940});
  await openEditor(page);
  const header=page.locator('.app-toolbar'), drawing=page.locator('[data-toolbar-id="drawing-tools"]'),
    canvas=page.locator('[data-toolbar-id="canvas-controls"]'), status=page.locator('.workspace-status-bar');
  await expect(header.locator('#undo,#redo,#open-preview')).toHaveCount(0);
  await expect(drawing.locator('#undo,#redo')).toHaveCount(2);
  await expect(canvas.locator('#open-preview')).toBeVisible();
  await expect(drawing.locator('.palette-add')).toHaveAccessibleName('Добавить элемент');
  await expect(canvas.locator('#actual-size')).toHaveText('100%');
  for(const id of ['#grid-visible','#snap-grid','#snap-objects'])await expect(canvas.locator(id)).toBeVisible();
  await expect(status).toContainText('Экран не выбран');
  await page.getByRole('button',{name:'Создать страницу',exact:true}).click();
  await show(page,'screen');
  await page.locator('#screen-create').getByRole('button',{name:'Создать экран',exact:true}).click();
  await expect(page.locator('#screen-boundary')).toBeVisible();
  await expect(page.locator('.properties-sidebar #screen-variants-trigger')).toBeVisible();
  await expect(status.locator('#diagnostics-trigger')).toHaveAccessibleName('Ошибок нет');
  await expect(status).toContainText('Базовый');
  await page.locator('#screen-variants-trigger').click();
  await page.getByLabel('Имя нового варианта').fill('Alternate');
  await page.getByRole('button',{name:'Создать пустой вариант'}).click();
  await expect(status).toContainText('Alternate');
  await page.locator('#screen-variants-list [data-variant-id=""]').click();
  await expect(status).toContainText('Базовый');
  await page.getByRole('button',{name:'Добавить контейнер'}).click();
  await expect(page.locator('#layers [aria-selected=true]')).toHaveCount(1);
  await expect(status.locator('#screen-variants-trigger')).toBeVisible();
  await expect(page.locator('.properties-sidebar #screen-variants-trigger')).toHaveCount(0);
  await status.locator('#screen-variants-trigger').click();
  await expect(page.locator('#screen-variant-create')).toBeHidden();
  await page.keyboard.press('Escape');
  await expect(page.locator('.screen-context-bar')).toHaveCount(0);
  await expect.poll(async()=>Math.max((await drawing.boundingBox()).height,(await canvas.boundingBox()).height)).toBeLessThanOrEqual(36);
  await expect.poll(async()=>Math.abs((await drawing.boundingBox()).y-(await canvas.boundingBox()).y)).toBeLessThanOrEqual(1);
  await expect.poll(async()=>(await status.boundingBox()).height).toBe(24);
  await page.screenshot({path:testInfo.outputPath('compact-toolbar-status.png')});
  for(const name of ['Библиотека','Датасеты','Сценарии']){
    await page.getByRole('tab',{name,exact:true}).click();
    await expect(page.locator('.workspace-command-bar #undo')).toBeVisible();
    await expect(page.locator('.workspace-command-bar #redo')).toBeVisible();
    await expect(page.locator('.workspace-command-bar #open-preview')).toBeVisible();
    await expect(page.locator('#undo')).toHaveCount(1);
    await expect(page.locator('#open-preview')).toHaveCount(1);
    await expect(status).toBeVisible();
    await expect(status.locator('#editor-storage-warning')).toBeVisible();
    await expect(status.locator('#diagnostics-trigger')).toHaveCount(0);
  }
  await page.getByRole('tab',{name:'Редактор',exact:true}).click();
  await expect(drawing.locator('#undo')).toBeVisible();
  await expect(status).toBeVisible();
});

test('settings tab contains only document settings; application preferences and signout live on home',async({page},testInfo)=>{
  await page.setViewportSize({width:1440,height:940});
  await openEditor(page);
  const header=page.locator('.app-toolbar'), tabs=header.getByRole('tab');
  await expect(tabs).toHaveText(['Редактор','Библиотека','Датасеты','Сценарии','Настройки']);
  await expect(header.locator('.app-header-actions,.share-menu,.mcp-menu,.settings-menu,.account-menu')).toHaveCount(0);
  const settings=page.locator('#settings-workspace');
  await page.getByRole('tab',{name:'Настройки',exact:true}).click();
  await expect(settings).toBeVisible();
  await expect(settings.getByRole('navigation').getByRole('heading')).toHaveText(['Документ']);
  await expect(settings.getByRole('navigation').getByRole('button')).toHaveText(['Общие','Совместная работа']);
  await expect(page.locator('#settings-panel-general')).toBeVisible();
  await page.locator('#settings-section-collaboration').click();
  await expect(page.locator('#member-management')).toBeVisible();
  await expect(page.getByLabel('Роль участника')).toHaveValue('Viewer');
  await expect(page.getByLabel('Ваше имя для участников')).toBeVisible();
  await expect(page.locator('#settings-section-mcp')).toHaveCount(0);
  await expect(page.locator('#settings-section-appearance,#settings-section-account')).toHaveCount(0);
  await expect(page.locator('#profile-signout')).toHaveCount(0);
  await page.locator('#settings-section-collaboration').click();
  await page.screenshot({path:testInfo.outputPath('settings-collaboration.png')});
  await page.setViewportSize({width:390,height:844});
  await expect(settings).toBeVisible();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await page.setViewportSize({width:1440,height:940});
  await page.locator('#document-mode-editor').click();
  await expect(page.locator('.workspace-status-bar')).toBeVisible();
  await expect(page.locator('#open-preview')).toBeVisible();
  await expect(settings).toBeHidden();
  await page.locator('.document-back').click();
  await expect(page.locator('#documents-view')).toBeVisible();
  await page.locator('#home-settings').click();
  const theme=page.locator('#application-theme-settings');
  await theme.locator('[data-theme=Dark]').click();
  await expect(page.locator('html')).toHaveCSS('color-scheme','dark');
  await expect(page.locator('#status')).toHaveClass('visually-hidden');
  await expect(page.locator('#profile-signout')).toHaveCount(0);
  await page.screenshot({path:testInfo.outputPath('home-application-settings.png')});
  await page.setViewportSize({width:320,height:640});
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  await page.locator('#home-profile').click();
  await expect(page.locator('#home-profile-content')).toContainText('Локальный доступ');
  await expect(page.locator('#profile-signout')).toBeVisible();
  await page.setViewportSize({width:1280,height:800});
  await page.screenshot({path:testInfo.outputPath('home-profile-local.png')});
  await page.locator('#profile-signout').click();
  await expect(page.locator('#authentication')).toBeVisible();
});
