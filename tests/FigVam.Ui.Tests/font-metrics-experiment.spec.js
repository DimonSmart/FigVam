const { test, expect, bearer } = require('./fixtures');
const { openMcp } = require('./synchronization-mcp');
const { randomUUID: id, createHash } = require('node:crypto');
const fs = require('node:fs/promises');
const samples = require('./fixtures/font-metrics-samples.json');

// Research-only fixture, pinned exact Latin font bytes with original OFL licenses.
test.use({ deviceScaleFactor: 1 });
test('Controlled native typography: identical bytes, Chromium, coordinates and CSS', async ({ server, page, request, context }, info) => {
  test.setTimeout(120_000);
  const documentId = id(), pageId = id(), screenId = id(), width = 780, height = 480;
  const headers = { Authorization: 'Bearer ' + bearer }, base = '/api/v1/documents/' + documentId;
  async function post(url, data) {
    const response = await request.post(url, { headers, data });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  }
  await post('/api/v1/documents', { documentId, name: 'Typography metrics experiment' });
  await post(base + '/commands/add-page', { commandId: id(), pageId });
  await post(base + '/commands/add-screen', { commandId: id(), pageId, screenId, dimensions: { width, height } });
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/documents/' + documentId);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  const mcp = await openMcp(page, server, 90_000);
  const cases = [];
  for (const [col, family] of samples.entries()) {
    const familyId = id();
    for (const f of family.faces) {
      f.base64 = f.chunks.join('');
      expect(createHash('sha256').update(Buffer.from(f.base64, 'base64')).digest('hex')).toBe(f.sha256);
      const result = await mcp.call('upload_asset', { contentType: 'font/woff2', contentBase64: f.base64,
        font: { familyId, familyName: family.name, faceId: id(), faceName: String(f.weight),
          weightFrom: f.weight, weightTo: f.weight, style: 0 } });
      expect(result.structuredContent.assetId).toBeTruthy();
    }
    const rows = [
      { key: 'regular', text: 'Manage your settings', size: 14, weight: 400, line: 1.5, spacing: 0, w: 340, h: 48, y: 20 },
      { key: 'fractional-bold', text: 'Alphabet 0123456789', size: 16.5, weight: 700, line: 1.4, spacing: .25, w: 340, h: 52, y: 85.25, dx: .25 },
      { key: 'wrap', text: 'A practical design system supports clear typography and compact screens.', size: 16, weight: 400, line: 1.5, spacing: .1, w: 210, h: 100, y: 150 },
      { key: 'native-button', kind: 'Button', text: 'Save changes', size: 16, weight: 700, line: 1.25, spacing: .1, w: 220, h: 40, y: 260 },
      { key: 'content-narrow', text: 'iiiiiiiiiiii', size: 18, weight: 400, line: 1.25, spacing: 0, w: 200, h: 40, y: 340, content: true },
      { key: 'content-wide', text: 'WWWWWWWW', size: 18, weight: 400, line: 1.25, spacing: 0, w: 200, h: 40, y: 400, content: true }
    ];
    for (const row of rows) {
      const c = { ...row, family: family.name, kind: row.kind || 'Text', x: 20 + col * 380 + (row.dx || 0) };
      const properties = {
        x: c.x, y: c.y, width: c.w, height: c.h, text: c.text,
        fontFamily: c.family, fontSize: c.size, fontWeight: c.weight, lineHeight: c.line,
        letterSpacing: c.spacing, textColor: '#171717',
        ...(c.kind === 'Button' ? { backgroundColor: '#FFFFFF', borderWidth: 0, cornerRadius: 0 } :
          { wrap: !c.content, ...(c.content ? { widthMode: 'Content' } : {}) })
      };
      c.id = (await mcp.call('create_node', { parentId: screenId, kind: c.kind, properties })).structuredContent.nodeId;
      cases.push(c);
    }
  }
  const manifest = (await mcp.call('list_assets')).structuredContent;
  expect(manifest.fonts).toHaveLength(2);
  for (const family of samples) {
    const listed = manifest.fonts.find(f => f.name === family.name);
    expect(listed.faces).toHaveLength(2);
    for (const face of family.faces) {
      const assetId = listed.faces.find(f => f.weightFrom === face.weight).assetId;
      expect(manifest.assets.find(a => a.id === assetId).sha256).toBe(face.sha256);
    }
  }
  const png = await mcp.call('render_screen', { screenId, revision: manifest.revision });
  expect(png.structuredContent.fontDiagnostics ?? []).toEqual([]);
  const captured = png.content.find(p => p.type === 'image');
  expect(captured?.data).toBeTruthy();
  await fs.writeFile(info.outputPath('figvam-mcp.png'), Buffer.from(captured.data, 'base64'));
  await page.reload();
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const viewport = page.locator('#preview-viewport');
  const selector = c => '[data-visual-node="' + c.id + '"] > .visual-surface';
  for (const c of cases) {
    const surface = viewport.locator(selector(c));
    await expect(surface).toHaveText(c.text);
    await expect.poll(() => surface.evaluate(el => {
      const family = getComputedStyle(el).fontFamily.split(',')[0].replaceAll('"', '');
      const weight = getComputedStyle(el).fontWeight;
      return family.startsWith('figvam-font-') && [...document.fonts].some(f =>
        f.family.replaceAll('"', '') === family && f.weight === weight && f.status === 'loaded');
    })).toBe(true);
  }
  await viewport.evaluate((el, {width, height}) => {
    Object.assign(el.style, { position:'fixed', left:'0px', top:'0px', margin:'0', width:width+'px', height:height+'px',
      zIndex:'1000', transform:'none' });
  }, {width, height});
  await page.mouse.move(width + 10, height + 10);
  await page.evaluate(async () => { document.activeElement?.blur(); await document.fonts.ready; await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))); });
  const actual = await page.screenshot({clip:{x:0,y:0,width,height}, scale:'css', animations:'disabled', caret:'hide', path:info.outputPath('figvam-preview.png')});

  // Independent plain HTML, no FigVam styles. Same browser and byte-exact fonts.
  const ref = await context.newPage();
  await ref.setViewportSize({width:1600,height:1000});
  await ref.setContent('<!doctype html><meta charset="utf-8"><style>html,body{margin:0;background:#fff}</style><main id="reference"></main>');
  await ref.evaluate(async ({families, cases, width, height}) => {
    for (const family of families) for (const f of family.faces) {
      const font = new FontFace(family.name, Uint8Array.from(atob(f.base64), c=>c.charCodeAt(0)), {weight:String(f.weight),style:'normal'});
      document.fonts.add(await font.load());
    }
    const root = document.querySelector('#reference');
    Object.assign(root.style,{position:'absolute',left:'0',top:'0',width:width+'px',height:height+'px',background:'#fff',overflow:'hidden'});
    for (const c of cases) {
      const el = document.createElement(c.kind === 'Button' ? 'button' : 'div'); el.id = c.id; el.textContent = c.text;
      Object.assign(el.style,{position:'absolute',boxSizing:'border-box',left:c.x+'px',top:c.y+'px',
        width:c.content?'max-content':c.w+'px',height:c.h+'px',fontFamily:'"'+c.family+'", sans-serif',
        fontSize:c.size+'px', fontWeight:String(c.weight),lineHeight:String(c.line),letterSpacing:c.spacing+'px',
        color:'#171717',margin:'0',padding:c.kind==='Button'?'4px':'0',border:'0',borderRadius:'0',
        background:'transparent',textAlign:c.kind==='Button'?'center':'start',overflow:'hidden',
        whiteSpace:c.kind==='Button' || c.content?'nowrap':'pre-wrap',overflowWrap:c.kind==='Button'?'normal':'anywhere'});
      root.append(el);
    }
    await document.fonts.ready;
    await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));
  }, {families:samples, cases, width, height});
  const reference = await ref.screenshot({clip:{x:0,y:0,width,height}, scale:'css',path:info.outputPath('reference-html.png')});
  async function metrics(locator) {
    return locator.evaluate(el=>{
      const b=el.getBoundingClientRect(), r=document.createRange(); r.selectNodeContents(el);
      const rects=[...r.getClientRects()].map(t=>({x:t.x,y:t.y,w:t.width,h:t.height}));
      const marker=document.createElement('span');
      Object.assign(marker.style,{display:'inline-block',width:'0',height:'0',padding:'0',margin:'0',verticalAlign:'baseline'});
      el.append(marker);const baseline=marker.getBoundingClientRect().top; marker.remove();
      const s=getComputedStyle(el);
      return {box:{x:b.x,y:b.y,w:b.width,h:b.height},rects,baseline,
        fontSize:s.fontSize,weight:s.fontWeight,lineHeight:s.lineHeight,letterSpacing:s.letterSpacing};
    });
  }
  const measured = [];
  for (const c of cases)
    measured.push({case:c.key,family:c.family,contentSizing:!!c.content,
      figvam:await metrics(viewport.locator(selector(c))),html:await metrics(ref.locator('[id="'+c.id+'"]'))});
  const diffs = await ref.evaluate(async ({a,b,mcp,w,h,cases})=>{
    async function pixels(data) {
      const bitmap=await createImageBitmap(new Blob([Uint8Array.from(atob(data),c=>c.charCodeAt(0))],{type:'image/png'}));
      if(bitmap.width!==w||bitmap.height!==h)throw Error('Different picture dimensions');
      const canvas=document.createElement('canvas');canvas.width=w;canvas.height=h;
      const ctx=canvas.getContext('2d');ctx.drawImage(bitmap,0,0);bitmap.close();
      return ctx.getImageData(0,0,w,h).data;
    }
    const [one,two,three]=await Promise.all([pixels(a),pixels(b),pixels(mcp)]);
    const canvas=document.createElement('canvas');canvas.width=w;canvas.height=h;
    const ctx=canvas.getContext('2d'),image=ctx.createImageData(w,h);
    function diff(lhs,rhs,x,y,width,height,paint=false){
      let exact=0,threshold=0,sum=0;
      for(let py=y;py<y+height;py++)for(let px=x;px<x+width;px++){
        const i=(py*w+px)*4,d=Math.max(...[0,1,2].map(c=>Math.abs(lhs[i+c]-rhs[i+c])));
        if(d>0)exact++;if(d>16)threshold++;sum+=d;
        if(paint){image.data[i]=255;image.data[i+1]=255-d;image.data[i+2]=255-d;image.data[i+3]=255;}
      }
      return {pixels:width*height,exactChanged:exact,deltaOver16:threshold,meanMaxChannelDelta:sum/(width*height)};
    }
    const full=diff(one,two,0,0,w,h,true);ctx.putImageData(image,0,0);
    return {full,previewVsMcp:diff(one,three,0,0,w,h),regions:cases.map(c=>({case:c.key,family:c.family,
      ...diff(one,two,Math.floor(c.x)-1,Math.floor(c.y)-1,c.w+2,c.h+2)})),image:canvas.toDataURL('image/png').split(',')[1]};
  }, {a:actual.toString('base64'),b:reference.toString('base64'),mcp:captured.data,w:width,h:height,cases});
  await fs.writeFile(info.outputPath('pixel-diff.png'),Buffer.from(diffs.image,'base64'));
  delete diffs.image;
  const report={browser:context.browser().version(),deviceScaleFactor:1,fonts:samples.map(f=>({name:f.name,package:f.package,faces:f.faces.map(({weight,sha256})=>({weight,sha256}))})),measured,diffs};
  await fs.writeFile(info.outputPath('metrics.json'),JSON.stringify(report,null,2));
  console.log(JSON.stringify({diffs,measured},null,2));
  // Research: rasterize the very same FigVam scene at higher device density.
  // This is geometry evidence independent of the DPR1 LCD/gray screenshots.
  const high = [];
  for (const scale of [4, 8]) {
    const densityContext = await context.browser().newContext({viewport:{width:1600,height:1000},deviceScaleFactor:scale});
    try {
      const highPage = await densityContext.newPage();
      await highPage.goto(new URL('/documents/' + documentId, page.url()).href);
      await highPage.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
      await highPage.getByRole('button', { name: 'Продолжить', exact: true }).click();
      await highPage.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
      await highPage.getByRole('button', { name: 'Preview', exact: true }).click();
      const highViewport = highPage.locator('#preview-viewport');
      for (const c of cases) await expect(highViewport.locator(selector(c))).toHaveText(c.text);
      await highViewport.evaluate((el,{width,height})=>Object.assign(el.style,{position:'fixed',left:'0px',top:'0px',
        margin:'0',width:width+'px',height:height+'px',zIndex:'1000',transform:'none'}),{width,height});
      await highPage.mouse.move(width + 10, height + 10);
      await highPage.evaluate(async () => { document.activeElement?.blur(); await document.fonts.ready; await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))); });
      expect(await highPage.evaluate(()=>devicePixelRatio)).toBe(scale);
      const geometry = [];
      for (const c of cases) geometry.push({case:c.key,family:c.family,figvam:await metrics(highViewport.locator(selector(c)))});
      const buffer = await highPage.screenshot({clip:{x:0,y:0,width,height},scale:'device',animations:'disabled',caret:'hide',
        path:info.outputPath('figvam-dpr'+scale+'.png')});
      expect(buffer.readUInt32BE(16)).toBe(width*scale);
      expect(buffer.readUInt32BE(20)).toBe(height*scale);
      high.push({scale,geometry});
    } finally { await densityContext.close(); }
  }
  await fs.writeFile(info.outputPath('high-density-geometry.json'),JSON.stringify(high,null,2));
  await ref.close();
});
