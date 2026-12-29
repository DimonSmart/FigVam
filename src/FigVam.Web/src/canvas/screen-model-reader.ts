import { t as translate } from '../i18n/language';
import type { ApiClient } from '../api/api-client';
import type { components } from '../api/schema.generated';
import { requiredRecord, text, array } from '../api/decode';
import type { DesignToken, NodePropertyValue, Theme } from '../core/tokens/token-model';
import type { CanvasNode, CanvasKind, NodeProperties } from './canvas-model';
import type { RenderModel, createDesignScreenTemplate } from './screen-renderer';
import { number, kind, token, nodeProperty } from './render-model';
import { readScreenLayout, type LayoutDiagnostic, type LayoutParameters } from './screen-layout';
import { readScreenSourceNodes, type ScreenSourceNode } from './screen-source-nodes';
import { ScreenModelCache } from './screen-model-cache';
import { DocumentFontRegistry } from './document-font-registry';
import { loadPreviewFonts } from './preview-fonts';
import { sourceNodes, type Context, type InputContext } from './screen-context';

type Schema = components['schemas'];
type PreviewAction={type:'setDemoValue';nodeId:string}|{type:'resetPreview'}|{type:'other'};
interface Scenario {nodeId:string;event:number;actions:PreviewAction[]}
interface Asset {id:string;width:number;height:number;contentType?:string}
interface Style {id:string;name:string;type:number|string;fields:Record<string,NodePropertyValue>;basedOnStyleId:string|null}
interface Resources {fontDiagnostics?: string[];fontFamilies?: ReadonlyMap<string,string>;kinds:Map<string,CanvasKind & {kind:string}>;assets:Map<string,Asset>;tokens:Map<string,DesignToken>;styles:Map<string,Style>}
export interface DrawingModel extends Omit<RenderModel,'theme'|'assets'|'kinds'|'tokens'>, Resources {
  screen:string;revision:number;theme:Theme;scenarios:Scenario[];diagnostics:LayoutDiagnostic[];orderedNodes:CanvasNode[];sourceNodes:ScreenSourceNode[];slotVisualNodes?:Readonly<Record<string,readonly string[]>>;
}
interface DesignDrawing {
  instantiate: NonNullable<ReturnType<typeof createDesignScreenTemplate>>;
  diagnostics: string[];
}
type Query=Record<string,string|number>;
function scenario(value:unknown):Scenario{const v=requiredRecord(value);return{nodeId:text(v.nodeId),event:number(v.event),actions:array(v.actions,a=>{const x=requiredRecord(a);return x.type==='setDemoValue'?{type:'setDemoValue',nodeId:text(x.nodeId)}:x.type==='resetPreview'?{type:'resetPreview'}:{type:'other'};})};}
function asset(value:unknown):Asset{const a=requiredRecord(value);return{id:text(a.id),width:number(a.width),height:number(a.height),contentType:typeof a.contentType==='string'?a.contentType:undefined};}
function style(value:unknown):Style{const a=requiredRecord(value);return{id:text(a.id),name:text(a.name),type:typeof a.type==='number'?a.type:text(a.type),fields:Object.fromEntries(Object.entries(requiredRecord(a.fields??{})).map(([key,v])=>[key,nodeProperty(v)])),basedOnStyleId:a.basedOnStyleId==null?null:text(a.basedOnStyleId)};}

interface Options {
  request: ApiClient;
  getContext(): InputContext; // Current workspace (including changes not yet rendered).
  getActiveContext(): Context | null; // Design or pinned Preview source.
  documentSignal(): AbortSignal;
  isPlayground(): boolean;
  onResourceReset(): void;
}

// Each editor owns its revision-pinned server reads, resource lifetime and bounded model caches.
export function createScreenModelReader({ request, getContext, getActiveContext, documentSignal, isPlayground, onResourceReset }: Options) {
  const previewSourceNodes=new Map<string,Promise<ScreenSourceNode[]>>(),screenScenarios=new Map<string,Promise<Scenario[]>>(),assetUrls=new Map<string,Promise<string>>();
  const screenModels = new ScreenModelCache<DrawingModel>();
  const designDrawings = new Map<DrawingModel, DesignDrawing>();
  let modelScope: string | null = null;
  let retainedDesignRevision: { previous: number; revision: number; screen: string } | null = null;
  let resources:Promise<Resources>|null=null;
  let resourceDocument: string | null = null, resourceRevision: number | null = null;
  let resourceEpoch: number | null = null;
  let resourceController = new AbortController();
  const fonts = new DocumentFontRegistry(async () => { throw new Error('No font asset loader'); });
  function currentContext(): Context {
    const context = getActiveContext();
    if (!context) throw new Error('No active screen');
    return context;
  }
  function synchronizeModelScope(next: InputContext) {
    const scope = JSON.stringify([next.navigationEpoch, next.documentId, next.revision]);
    if (modelScope !== scope) {
      screenModels.clear();
      designDrawings.clear();
      modelScope = scope;
    }
  }
  /** Advance only when the server proved that other screens and shared resources
   * are unchanged. Keep the existing LRU/weight limits and discard affected drawings. */
  function advanceKnownRevision(previous: number, revision: number, affected: ReadonlySet<string>, nextTokens?: unknown[], nextStyles?: unknown[]) {
    if(isPlayground())return; // A running experiment remains on its source revision.
    const next = getContext();
    retainedDesignRevision = null;
    if (next.revision !== previous ||
        modelScope !== JSON.stringify([next.navigationEpoch, next.documentId, previous])) return;
    const context = getActiveContext();
    if (context?.revision === previous && !affected.has(context.screen.id.toLowerCase()))
      retainedDesignRevision = { previous, revision, screen: context.screen.id };
    const retainedDrawings = new Map<DrawingModel, DesignDrawing>();
    const tokenMap = nextTokens ? new Map(nextTokens.map(token).map(t => [t.id, t])) : undefined;
    const styleMap = nextStyles ? new Map(nextStyles.map(style).map(s => [s.id, s])) : undefined;
    if (resources && (tokenMap || styleMap)) {
      const loading = resources.then(shared => ({ ...shared, tokens: tokenMap ?? shared.tokens, styles: styleMap ?? shared.styles }));
      resources = loading;
      void loading.catch(() => { if (resources === loading) resources = null; });
    }
    screenModels.advanceRevision(affected, model => {
      const rebased = { ...model, revision, tokens: tokenMap ?? model.tokens, styles: styleMap ?? model.styles };
      const drawing = designDrawings.get(model);
      if (drawing) retainedDrawings.set(rebased, drawing);
      return rebased;
    });
    designDrawings.clear();
    for (const [model, drawing] of retainedDrawings) designDrawings.set(model, drawing);
    modelScope = JSON.stringify([next.navigationEpoch, next.documentId, revision]);
  }
  function cachedSourceNodes(documentId: string, screen: string, revision: number) {
    const next = getContext();
    synchronizeModelScope(next);
    if (next.documentId === documentId && next.revision === revision) return screenModels.getNodes(screen);
  }
  function rememberSourceNodes(documentId: string, screen: string, revision: number, nodes: ScreenSourceNode[]) {
    const next = getContext();
    synchronizeModelScope(next);
    if (next.documentId === documentId && next.revision === revision) screenModels.setNodes(screen, nodes);
  }
  function clearResourceReads() {
    resourceController.abort();
    resourceController = new AbortController();
    for (const url of assetUrls.values()) void url.then(value => { if (value.startsWith('blob:')) URL.revokeObjectURL(value); }, () => {});
    assetUrls.clear();
    resources = null;
    onResourceReset();
  }
  function refreshResources(next: InputContext, nodeEdit: boolean): boolean {
    const documentChanged = next.documentId !== resourceDocument || next.navigationEpoch !== resourceEpoch;
    if (documentChanged || next.revision !== resourceRevision) {
      if (documentChanged) fonts.dispose();
      if (!nodeEdit || documentChanged) clearResourceReads();
      resourceDocument = next.documentId;
      resourceRevision = next.revision;
      resourceEpoch = next.navigationEpoch;
    }
    return documentChanged;
  }

  function retainDesignTabs(previous: number | undefined, next: Context | null): boolean {
    const retained = retainedDesignRevision;
    const retain = retained !== null && next !== null && retained.previous === previous &&
      retained.revision === next.revision && retained.screen === next.screen.id;
    retainedDesignRevision = null;
    return retain;
  }

  function clearScreenReads() { previewSourceNodes.clear(); screenScenarios.clear(); }
  function clearScreenModels() { screenModels.clear(); }
  function clearModels() { clearScreenModels(); designDrawings.clear(); clearScreenReads(); }
  function getDrawing(model: DrawingModel) { return designDrawings.get(model); }
  function rememberDrawing(model: DrawingModel, drawing: DesignDrawing) {
    designDrawings.delete(model);
    designDrawings.set(model, drawing);
    for (const oldest of designDrawings.keys()) {
      if (designDrawings.size <= 2) break;
      designDrawings.delete(oldest);
    }
  }

  function readPath(path:string, params:Query, signal:AbortSignal) {
    const {revision,documentId}=currentContext();
    const base = `/api/v1/documents/${documentId}`;
    const query = new URLSearchParams(Object.entries({ revision, ...params }).map(([k,v])=>[k,String(v)]));
    return request(`${base}/${path}?${query}`, {}, signal).then(value => {
      const result=requiredRecord(value);
      if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
      if (result.revision !== revision) throw new Error(translate("Получен ответ для другой ревизии документа."));
      return result;
    });
  }

  async function readScenarios(screenId:string, signal:AbortSignal):Promise<Scenario[]> {
    let total:number;
    const items:Scenario[] = [];
    do {
      const page = await readPath('scenarios', { screenId, limit: 100, offset: items.length }, signal);
      total = number(page.total);
      const values = page.items;
      if (!Array.isArray(values) || !Number.isSafeInteger(total) || total < items.length + values.length ||
        page.offset !== items.length || !values.length && items.length < total)
        throw new Error(translate("Сервер вернул неполный список сценариев."));
      items.push(...values.map(scenario));
    } while (items.length < total);
    return items;
  }

  function readResources() {
    if (resources) return resources;
    const signal=resourceController.signal,ctx=currentContext();
    const tokens=new Map(ctx.tokens.map(token).map(t=>[t.id,t]));
    const styles=new Map((ctx.styles??[]).map(style).map(s=>[s.id,s]));
    const loading = Promise.all([readPath('profile', {}, signal), readPath('assets', {}, signal)])
      .then(async ([profile, manifest]) => {
        if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
        const fontDiagnostics:string[]=[];
        const fontFamilies = await loadPreviewFonts(fonts, ctx.documentId, manifest.fonts, manifest.assets, async (face, fontSignal) => {
          if (!request.readFont) throw new Error('Font asset loading unavailable');
          return request.readFont(`/api/v1/documents/${ctx.documentId}/assets/${face.assetId}?revision=${ctx.revision}`, face.contentType, fontSignal);
        }, (name,error,external) => {if(!external)throw error;fontDiagnostics.push(translate("Не удалось загрузить шрифт: ")+name);});
        if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
        return { fontFamilies, fontDiagnostics, kinds: new Map(array(profile.kinds,kind).map(k=>[k.kind,k])),
          assets: new Map(array(manifest.assets,asset).map(a=>[a.id,a])), tokens, styles };
      }).catch(error => {
        if (resources === loading) resources = null;
        throw error;
      });
    resources = loading;
    return loading;
  }

  function readCached<T>(cache:Map<string,Promise<T>>, key:string, read:()=>Promise<T>):Promise<T> {
    if (!cache.has(key)) {
      const loading = read().catch(error => {
        if (cache.get(key) === loading) cache.delete(key);
        throw error;
      });
      cache.set(key, loading);
    }
    const result=cache.get(key);if(!result)throw new Error('Missing cached resource');return result;
  }

  function readNodes(screen:string) {
    const current = currentContext();
    if (screen === current.screen.id) return sourceNodes(current.sourceNodes);
    const cached = screenModels.getNodes(screen);
    if (cached) return cached;
    if (!previewSourceNodes.has(screen) && previewSourceNodes.size >= 4) {
      const oldest = previewSourceNodes.keys().next().value;
      if (oldest !== undefined) previewSourceNodes.delete(oldest);
    }
    return readCached(previewSourceNodes, screen, () =>
      readScreenSourceNodes(request, current.documentId, screen, current.revision, documentSignal()));
  }

  async function readDesignModel() {
    const current = currentContext();
    const variant = current.variantId;
    const [shared, variants, nodes, authoringList, inheritedVariant] = await Promise.all([
      readResources(),
      variant ? readPath(`screens/${current.screen.id}/variants`,
        { variantId: variant, offset: 0, limit: 1 }, documentSignal()) : null,
      sourceNodes(current.sourceNodes),
      current.authoringRoot?readPath('components',{rootNodeId:current.authoringRoot,limit:1},documentSignal()):null,
      current.breakpointId&&current.manualVariantId?readPath(`screens/${current.screen.id}/variants`,{variantId:current.manualVariantId,offset:0,limit:1},documentSignal()):null
    ]);
    if(getActiveContext()!==current)throw new DOMException('Cancelled','AbortError');
    const authoringDefinition=authoringList?array(authoringList.items,requiredRecord)[0] as unknown as Schema['ComponentDefinition']|undefined:undefined;
    const authoring=authoringDefinition?await readPath('components/'+authoringDefinition.id,current.authoringVariant?{variantId:current.authoringVariant}:{},documentSignal()):null;
    const inherited = new Map(nodes.map(node=>[node.id,{...node.properties}]));
    const inheritedItem=inheritedVariant?array(inheritedVariant.items,requiredRecord)[0]:null;
    for(const item of array(inheritedItem?.overrides??[],requiredRecord)){
      const fields=inherited.get(text(item.nodeId));if(fields)fields[text(item.property)]=nodeProperty(item.value);
    }
    const overrides = new Map<string,NodeProperties>();
    const variantItem=variants?array(variants.items,requiredRecord)[0]:null;
    for (const item of array(variantItem?.overrides??[],requiredRecord)) {
      const id=text(item.nodeId), values=overrides.get(id)??{};
      values[text(item.property)]=nodeProperty(item.value);overrides.set(id,values);
    }
    if(authoringDefinition&&authoring){const values=requiredRecord(authoring.effectiveParameters);for(const b of authoringDefinition.bindings??[]){const value=requiredRecord(requiredRecord(values[b.parameterId]).value);const type=value.valueType;const converted=nodeProperty({...value,type:type==='text'?'string':type==='bool'?'boolean':type});const fields=overrides.get(b.nodeId)??{};fields[b.property]=converted;overrides.set(b.nodeId,fields);}}
    return {
      ...shared, authoringDefinition, baseProperties: inherited, overridden: new Map([...overrides].map(([id, values]) => [id, new Set(Object.keys(values))])),
      nodes: new Map(nodes.map(node => [node.id, {
        ...node, properties: { ...inherited.get(node.id), ...overrides.get(node.id) }
      }]))
    };
  }

  async function readScreen(screen:string, parameters:LayoutParameters|null, theme:Theme, signal:AbortSignal, cacheKey?:string):Promise<DrawingModel> {
    if (cacheKey !== undefined) {
      const cached = screenModels.getModel(screen, cacheKey);
      if (cached) return cached;
    }
    const start = currentContext();
    const currentSignal = documentSignal();
    const [shared, structure, layout, scenarios] = await Promise.all([
      readResources(),
      isPlayground()&&parameters?.previewSessionId ? Promise.resolve([] as ScreenSourceNode[]) : readNodes(screen),
      readScreenLayout(request, start.documentId, screen, start.revision, parameters ?? {}, signal),
      parameters?.previewWidth != null && !isPlayground() ? readCached(screenScenarios, screen, () => readScenarios(screen, currentSignal)) : null
    ]);
    signal.throwIfAborted();
    currentSignal.throwIfAborted();
    const authored=new Map(structure.map(n=>[n.id,n]));
    const orderedNodes = (layout.renderNodes ?? structure).map(node=>{
      const source=authored.get(node.id);
      return parameters?.previewWidth==null&&source&&source.parentId!==node.parentId
        ? {...node,authoredParentId:source.parentId}:node;
    });
    const overrides = new Map(layout.overrides.map(item => [item.nodeId, item.properties]));
    const model: DrawingModel = {
      ...shared, screen, revision: start.revision, theme, scenarios: scenarios ?? [], diagnostics: layout.diagnostics,
      orderedNodes, sourceNodes:structure,
      nodes: new Map(orderedNodes.map(node => [node.id, {
        ...node, properties: { ...node.properties,
          ...overrides.get(node.id) }
      }])),
      boxes: new Map(layout.items.map(box => [box.objectId, box])),
      overrides,slotVisualNodes:layout.slotVisualNodes
    };
    if (cacheKey !== undefined && model.boxes.has(screen)) {
      if (!screenModels.getNodes(screen)) screenModels.setNodes(screen, structure);
      const weight = JSON.stringify([layout, model.scenarios]).length * 2 + model.nodes.size * 128;
      screenModels.setModel(screen, cacheKey, structure, model, weight);
    }
    return model;
  }

  function readAsset(id:string) {
    const { documentId, revision } = currentContext();
    const signal = resourceController.signal;
    return readCached(assetUrls, id, async () => {
      const data = await request.readPng(`/api/v1/documents/${documentId}/assets/${id}?revision=${revision}`, {}, signal);
      if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
      // SVG data URLs have an opaque origin even if opened outside the img context.
      // Do not mint same-origin navigable SVG blob documents.
      if (data.type === 'image/svg+xml') {
        return new Promise<string>((resolve, reject) => {
          const reader = new FileReader();
          reader.onerror = () => reject(reader.error);
          reader.onload = () => signal.aborted ? reject(new DOMException('Cancelled', 'AbortError')) : resolve(String(reader.result));
          reader.readAsDataURL(data);
        });
      }
      return URL.createObjectURL(data);
    });
  }

  return { readPath, readResources, readDesignModel, readScreen, readAsset,
    synchronizeModelScope, advanceKnownRevision, cachedSourceNodes, rememberSourceNodes,
    refreshResources, retainDesignTabs, clearResourceReads, clearScreenReads, clearScreenModels, clearModels,
    getDrawing, rememberDrawing, disposeFonts: () => fonts.dispose() };
}
