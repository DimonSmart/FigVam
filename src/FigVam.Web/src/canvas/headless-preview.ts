import { DocumentFontRegistry } from './document-font-registry';
import { loadPreviewFonts } from './preview-fonts';
import { initializeScrollContainers, renderScreen } from './screen-renderer';
import { previewSurface, readSurfacePresentation } from './preview-surface';
import { readRenderModel } from './render-model';
import { requiredRecord, text, array } from '../api/decode';

const status = document.documentElement.dataset;
status.renderStatus = 'loading';
let phase = 'SNAPSHOT';
try {
  const node = document.getElementById('snapshot');
  const host = document.getElementById('preview-viewport');
  if (!node?.textContent || !host) throw new Error('Missing render snapshot');
  const snapshot = requiredRecord(JSON.parse(node.textContent));
  node.remove();
  const data = requiredRecord(snapshot.assetData), values = requiredRecord(snapshot.values);
  const surfaces = array(snapshot.surfaces, requiredRecord);
  const images: Promise<void>[] = [];
  phase = 'FONTS';
  const fonts = new DocumentFontRegistry(async () => { throw new Error('No font asset loader'); });
  const fontDiagnostics:string[]=[];
  const fontFamilies = await loadPreviewFonts(fonts, text(snapshot.documentId), snapshot.fonts, snapshot.assets, async face =>
    Uint8Array.from(atob(text(data[face.assetId])), c => c.charCodeAt(0)).buffer, (name,error,external) => {if(!external)throw error;fontDiagnostics.push(name);});
  status.fontDiagnostics=JSON.stringify(fontDiagnostics);
  phase = 'DOM';
  // Report only bounded, text-free property diagnostics. Rendering can still succeed.
  const renderDiagnostics=new Map<string,{code:string;objectId:string;property:string;message:string}>();
  for (const [index, surface] of surfaces.entries()) {
    const model = readRenderModel({ ...surface, assets: snapshot.assets, tokens: snapshot.tokens, kinds: snapshot.kinds });
    const surfaceValues = surface.values == null ? values : requiredRecord(surface.values);
    const drawing = renderScreen({ ...model, fontFamilies }, {
      preview: snapshot.designDataPreview !== true, staticPresentation: snapshot.designDataPreview === true,
      report(node,property) {
        const key=node.id+':'+property;
        if(renderDiagnostics.size<32&&!renderDiagnostics.has(key))renderDiagnostics.set(key,{code:'RENDER_PROPERTY_ISSUE',objectId:node.id,property,message:'Browser renderer reported a property issue.'});
      },
      getDemo: (id, fallback) => Object.hasOwn(surfaceValues, id) ? (surfaceValues[id] == null ? null : text(surfaceValues[id])) : fallback
    });
    const presentation = surface.surfaceLayout == null ? undefined : readSurfacePresentation(surface.surfaceLayout);
    host.append(previewSurface(model, drawing.root, presentation?.interactive ?? index === surfaces.length - 1, presentation));
    for (const { assetId, surface } of drawing.images) {
      const asset = requiredRecord(model.assets.get(assetId));
      const encoded = text(data[assetId]), type = text(asset.contentType);
      surface.src = type === 'image/svg+xml' ? 'data:image/svg+xml;base64,' + encoded :
        URL.createObjectURL(new Blob([Uint8Array.from(atob(encoded), c => c.charCodeAt(0))], { type }));
      images.push(surface.decode());
    }
  }
  initializeScrollContainers(host);
  phase = 'IMAGES';
  await Promise.all(images);
  phase = 'FONTS';
  await document.fonts.ready;
  phase = 'LAYOUT';
  await new Promise<void>(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve())));
  status.renderDiagnostics=JSON.stringify([...renderDiagnostics.values()]);
  status.renderStatus = 'ready';
} catch {
  // A fixed diagnostic code is safe to return; do not expose document values.
  status.renderError = phase;
  status.renderStatus = 'failed';
}
