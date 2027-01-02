import { t as translate } from "../i18n/language";
import { nodeTransform } from './node-transform';
import { renderLine, renderIcon, renderPath } from './graphics';
import { bindNumericPart, numericPartInteraction, validNumeric, type NumericInteraction } from './numeric-interaction';
import { bindRangePart, rangeInteraction } from './range-interaction';
import { bindTab, tabInteraction } from './tab-interaction';
import { bindPreviewSplitter, previewSplitterInteraction } from './split-interaction';
import { resolveTokenValue, resolvePropertyToken } from '../core/tokens/token-resolution.js';
import type { NodePropertyValue, ResolvableValue, Theme, TokenMap } from '../core/tokens/token-model';
import type { Bounds, CanvasNode, CanvasKind, LayoutBox, NodeProperties, PropertyDefinitions } from './canvas-model';

export interface RenderModel {
  screen: string; nodes: ReadonlyMap<string, CanvasNode>; boxes: ReadonlyMap<string, LayoutBox>;
  overrides: ReadonlyMap<string, NodeProperties>; kinds: ReadonlyMap<string, CanvasKind>;
  tokens: TokenMap; theme: Theme; assets: ReadonlyMap<string, unknown>;
  fontFamilies?: ReadonlyMap<string, string>;
}
export type DemoValue = string | number | boolean | null;
export interface RenderOptions {
  preview: boolean;
  // Read-only library rendering uses the same native overflow clipping without runtime events.
  staticPresentation?:boolean;
  report(node: CanvasNode, name: string, message: string): void;
  trigger?(id: string, event: number, role?: string, value?: string | number | null, partKey?: string): void;
  triggerNumeric?(id:string,event:number,role?:string,value?:number):void;
  getDemo?(id: string, fallback: DemoValue): DemoValue;
  getEditorDemo?(id:string,fallback:string,password:boolean):string;
  setDemo?(id: string, value: DemoValue): void;
  setSplit?(id: string, ratio: number): void;
  commitSplit?(id: string, ratio: number): void;
  commitScroll?(id:string,x:number,y:number):void;
  setTab?(control:string, tab:string):void;
  setTabState?(header:string,state:number):void;
  setControlPartState?(part:string,state:number):void;
  setNumericValue?(id:string,value:number):void;
  getNumericDraft?(id:string):string|undefined;
  setNumericDraft?(id:string,value:string|undefined):void;
}
type Property = (name: string) => NodePropertyValue | null | undefined;
type Reporter = (name: string, message: string) => void;
interface RenderImage { assetId: string; surface: HTMLImageElement; report: Reporter }
function scalar(value: ResolvableValue | null | undefined): unknown {
  return value && 'value' in value ? value.value : undefined;
}
function string(value: unknown): string { return typeof value === 'string' ? value : ''; }
function finite(value: unknown): value is number { return typeof value === 'number' && Number.isFinite(value); }
function isInput(element: HTMLElement): element is HTMLInputElement | HTMLTextAreaElement {
  return element instanceof HTMLInputElement || element instanceof HTMLTextAreaElement;
}
function formControl(element: Element): element is HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement | HTMLButtonElement {
  return element instanceof HTMLInputElement || element instanceof HTMLTextAreaElement ||
    element instanceof HTMLSelectElement || element instanceof HTMLButtonElement;
}
const customInteractiveKinds = new Set(['Checkbox','RadioButton','Switch','Select','ComboBox','Slider','NumericInput','ProgressBar','DatePicker','TimePicker','ColorPicker']);
const statefulKinds = new Set(['Button','TextInput',...customInteractiveKinds]);
interface ChoiceOption { id: string; label: string }
function choices(raw: unknown): ChoiceOption[] {
  if (typeof raw !== 'string') return [];
  const ids = new Set<string>();
  return raw.split(/\r?\n/).flatMap(line => {
    const separator = line.indexOf('=');
    if (separator <= 0) return [];
    const id = line.slice(0, separator).trim(), label = line.slice(separator + 1).trim();
    if (!id || !label || ids.has(id)) return [];
    ids.add(id); return [{ id, label }];
  });
}
function demo(options: RenderOptions, id: string, fallback: DemoValue): DemoValue {
  const value = options.getDemo?.(id, fallback);
  return value === undefined ? fallback : value;
}
function demoBoolean(value: DemoValue, fallback = false) {
  return typeof value === 'boolean' ? value : typeof value === 'string' ? value.toLowerCase() === 'true' : fallback;
}
function demoNumber(value: DemoValue, fallback = 0) {
  if (typeof value === 'number' && Number.isFinite(value)) return value;
  if (typeof value === 'string' && value.trim() && Number.isFinite(Number(value))) return Number(value);
  return fallback;
}
function demoString(value: DemoValue) { return typeof value === 'string' ? value : value == null ? '' : String(value); }
function triggerChange(options: RenderOptions, kind: CanvasKind, id: string) {
  if (kind.previewEvents.includes(1)) options.trigger?.(id, 1);
}
function setDisabled(surface: HTMLElement, disabled: boolean) {
  if (formControl(surface)) surface.disabled = disabled;
  for (const child of surface.querySelectorAll('input,select,button,textarea'))
    if (formControl(child)) child.disabled = disabled;
  surface.toggleAttribute('data-disabled', disabled);
}

// Reconciled Preview surfaces keep their DOM identity. Dispatch through the
// latest render's interaction context instead of retaining an obsolete closure.
interface Interaction { id: string; events: readonly number[]; options: RenderOptions; templateButton?: boolean; toggle?: boolean; stateKey?:string; disabled?:boolean; role?:string }
const interactions = new WeakMap<HTMLElement, Interaction | undefined>();
interface DisclosureInteraction { part: NonNullable<CanvasNode['disclosurePart']>; owner: CanvasNode['disclosureOwner']; options: RenderOptions }
const disclosureInteractions = new WeakMap<HTMLElement, DisclosureInteraction>();
function bindInteraction(surface: HTMLElement, interaction: Interaction | undefined) {
  const bound = interactions.has(surface);
  interactions.set(surface, interaction);
  if (bound || !interaction) return;
  const trigger = (event: number) => {
    const current = interactions.get(surface);
    if (current?.events.includes(event)) {
      if(current.role&&current.options.triggerNumeric)current.options.triggerNumeric(current.id,event,current.role);
      else current.options.trigger?.(current.id,event);
    }
  };
  if (surface instanceof HTMLButtonElement || interaction.toggle) {
    surface.addEventListener('click', () => {
      const current = interactions.get(surface);
      if (!current || current.disabled || surface instanceof HTMLButtonElement && surface.disabled) return;
      if (current.toggle&&current.role&&current.options.triggerNumeric) current.options.triggerNumeric(current.id,0,current.role);
      else if (current.toggle) current.options.trigger?.(current.id, 0);
      else trigger(0);
    });
  }
  if (surface instanceof HTMLButtonElement || interaction.toggle || isInput(surface)) {
    let flags = 0;
    const state = (flag: number, active: boolean) => {
      const current = interactions.get(surface);
      if (!current?.templateButton || current.disabled || surface instanceof HTMLButtonElement && surface.disabled) return;
      const next = active ? flags | flag : flags & ~flag;
      if (next === flags) return;
      flags = next;
      current.options.setControlPartState?.(current.stateKey??current.id, flags);
    };
    surface.addEventListener('pointerenter', () => state(1, true));
    surface.addEventListener('pointerleave', () => { state(1, false); state(2, false); });
    surface.addEventListener('pointerdown', event => { if (event.button === 0) state(2, true); });
    surface.addEventListener('pointerup', () => state(2, false));
    surface.addEventListener('pointercancel', () => state(2, false));
    surface.addEventListener('focus', () => state(4, true));
    surface.addEventListener('blur', () => { state(4, false); state(2, false); });
    surface.addEventListener('keydown', event => { if (event.key === ' ' || event.key === 'Enter') state(2, true); });
    surface.addEventListener('keyup', event => {
      if (event.key === ' ' || event.key === 'Enter') {
        state(2, false);
        if (!(surface instanceof HTMLButtonElement) && interactions.get(surface)?.toggle) surface.click();
      }
    });
    if (!(surface instanceof HTMLButtonElement) && !isInput(surface)) surface.addEventListener('keydown', event => {
      if (event.key === ' ' || event.key === 'Enter') event.preventDefault();
    });
    surface.addEventListener('keydown', event => {
      if (surface.dataset.controlKind !== 'RadioButton' || !['ArrowLeft','ArrowUp','ArrowRight','ArrowDown'].includes(event.key)) return;
      const radios = [...(surface.closest('.preview-screen')?.querySelectorAll<HTMLElement>('[data-control-kind="RadioButton"]') ?? [])]
        .filter(item => item.dataset.radioGroup === surface.dataset.radioGroup && item.getAttribute('aria-disabled') !== 'true' &&
          !(item instanceof HTMLButtonElement && item.disabled) && !item.inert);
      if (!radios.length) return;
      const index = radios.indexOf(surface), delta = event.key === 'ArrowLeft' || event.key === 'ArrowUp' ? -1 : 1;
      const next = radios[(index + delta + radios.length) % radios.length];
      if (next) { event.preventDefault(); next.focus(); next.click(); }
    });
  }
  if (isInput(surface)) {
    surface.addEventListener('input', () => {
      const current = interactions.get(surface);
      if (current && current.events.includes(1)) current.options.setDemo?.(current.id, surface.value);
    });
    surface.addEventListener('change', () => trigger(1));
    if (surface instanceof HTMLInputElement) surface.addEventListener('keydown', event => {
      if (event.key === 'Enter' && !event.isComposing && interactions.get(surface)?.events.includes(4)) {
        event.preventDefault();
        trigger(4);
      }
    });
  }
}

const enumStyles: Record<'fontFallback' | 'fontWeight' | 'fontStyle' | 'textAlignment' | 'fit', Record<string, string | undefined>> = {
  fontFallback: { SansSerif: 'sans-serif', Serif: 'serif', Monospace: 'monospace' },
  fontWeight: { Normal: '400', Medium: '500', Semibold: '600', Bold: '700' },
  fontStyle: { Normal: 'normal', Italic: 'italic' },
  textAlignment: { Start: 'start', Center: 'center', End: 'end' },
  fit: { Contain: 'contain', Cover: 'cover', Stretch: 'fill' }
};

const blendModes: Readonly<Record<string, string>> = {
  Multiply:'multiply', Screen:'screen', Overlay:'overlay', Darken:'darken',
  Lighten:'lighten', SoftLight:'soft-light', HardLight:'hard-light',
  Difference:'difference', Exclusion:'exclusion'
};
const px = (value: number) => `${value}px`;

function place(wrapper: HTMLElement, { bounds, clip }: LayoutBox, parent: Bounds) {
  Object.assign(wrapper.style, {
    left: px(bounds.x - parent.x), top: px(bounds.y - parent.y),
    width: px(bounds.width), height: px(bounds.height)
  });
  if (clip) {
    wrapper.style.clipPath = !clip.width || !clip.height ? 'polygon(0 0, 0 0, 0 0)' :
      `inset(${px(clip.y - bounds.y)} ${px(bounds.x + bounds.width - clip.x - clip.width)} ${px(bounds.y + bounds.height - clip.y - clip.height)} ${px(clip.x - bounds.x)})`;
  }
}

function color(property: ResolvableValue | null, tokens: TokenMap, theme: Theme) {
  const result = resolveTokenValue(property, tokens, theme, 'Color');
  const value = result.value;
  if (result.error || value?.type !== 'color') return null;
  return 'rgba(' + [value.red, value.green, value.blue, value.alpha / 255].join(', ') + ')';
}

const cornerStyles = [
  ['radiusTopLeft', 'borderTopLeftRadius'],
  ['radiusTopRight', 'borderTopRightRadius'],
  ['radiusBottomRight', 'borderBottomRightRadius'],
  ['radiusBottomLeft', 'borderBottomLeftRadius'],
] as const;
const colorStyles = [
  ['backgroundColor', 'backgroundColor'],
  ['textColor', 'color'],
  ['borderColor', 'borderColor'],
] as const;
const sizeStyles = [
  ['borderWidth', 'borderWidth'],
  ['cornerRadius', 'borderRadius'],
  ['fontSize', 'fontSize'],
] as const;

// Paint layers are presentation-only children of ordinary shape surfaces.
// Image layers reuse the Image node loader in Design, Preview and capture.
function renderFills(surface:HTMLElement, fills:Extract<NodePropertyValue,{type:'fills'}>,
  model:RenderModel,images:RenderImage[],report:Reporter){
  surface.style.backgroundColor='transparent';
  surface.style.backgroundImage='none';
  surface.dataset.fillStack='';
  for(const layer of [...fills.layers].reverse()){
    if(!layer.enabled)continue;
    const token=layer.tokenId?resolveTokenValue({type:'token',tokenId:layer.tokenId},model.tokens,model.theme,'Fill'):null;
    const paint=token?.value?.type==='fill'?token.value.paint:layer.paint;
    if(!paint){report('fills',token?.error??translate("Не удалось разрешить заливку."));continue;}
    const element=paint.kind==='image'?document.createElement('img'):document.createElement('div');
    element.className='visual-fill-layer';
    element.dataset.fillLayer=layer.id;
    element.setAttribute('aria-hidden','true');
    if(paint.kind==='image' && element instanceof HTMLImageElement){
      if(!model.assets.has(paint.assetId)){report('fills',translate("Ассет отсутствует в документе."));continue;}
      element.alt='';element.draggable=false;element.dataset.assetId=paint.assetId;
      element.style.objectFit=enumStyles.fit[paint.fit]??'fill';
      if(paint.fit==='Cover')element.style.objectPosition=`${paint.focalX*100}% ${paint.focalY*100}%`;
      images.push({assetId:paint.assetId,surface:element,report});
    }else if(paint.kind==='solid'){
      const rgba=color(paint.colorTokenId?{type:'token',tokenId:paint.colorTokenId}:paint.color?{type:'color',...paint.color}:null,model.tokens,model.theme);
      if(!rgba){report('fills',translate("Не удалось разрешить цветовой токен."));continue;}
      element.style.backgroundColor=rgba;
    }else if(paint.kind==='linear'||paint.kind==='radial'){
      const stops=[...paint.stops].sort((a,b)=>a.position-b.position).map(stop=>{
        const rgba=color(stop.tokenId?{type:'token',tokenId:stop.tokenId}:stop.color?{type:'color',...stop.color}:null,model.tokens,model.theme);
        return rgba&&`${rgba} ${stop.position*100}%`;
      });
      if(stops.length<2||!stops.every(Boolean)){report('fills',translate("Не удалось разрешить цветовые точки градиента."));continue;}
      element.style.backgroundImage=paint.kind==='linear'?
        `linear-gradient(${paint.angle%360}deg, ${stops.join(', ')})`:
        `radial-gradient(ellipse at ${paint.centerX*100}% ${paint.centerY*100}%, ${stops.join(', ')})`;
    }
    surface.append(element);
  }
}
function renderEffects(wrapper:HTMLElement,surface:HTMLElement,effects:Extract<NodePropertyValue,{type:'effects'}>,
  tokens:TokenMap,theme:Theme,report:Reporter){
  const outer:string[]=[],inner:string[]=[],layer:string[]=[],background:string[]=[];
  for(const {enabled,effect} of effects.layers){
    if(!enabled)continue;
    const token=effect.tokenId?resolveTokenValue({type:'token',tokenId:effect.tokenId},tokens,theme,
      effect.kind==='shadow'?'Shadow':'Dimension',effect.kind==='shadow'?null:'Radius'):null;
    if(token?.error){report('effects',token.error);continue;}
    if(effect.kind==='shadow'){
      const shadow=token?.value?.type==='shadow'?token.value:effect.shadow;
      if(!shadow)continue;
      const {offsetX,offsetY,blurRadius,spreadRadius,color:c}=shadow;
      const css=[offsetX,offsetY,blurRadius,spreadRadius].map(px).join(' ')+
        ' rgba('+[c.red,c.green,c.blue,c.alpha/255].join(', ')+')';
      if(effect.inner)inner.push('inset '+css);else outer.push(css);
    }else{
      const radius=token?.value?scalar(token.value):effect.radius;
      if(finite(radius)&&radius>0)(effect.background?background:layer).push(`blur(${px(radius)})`);
    }
  }
  wrapper.style.borderRadius=surface.style.borderRadius;
  wrapper.style.boxShadow=outer.join(', ');
  wrapper.style.filter=layer.join(' ');
  wrapper.style.backdropFilter=background.join(' ');
  if(surface.hasAttribute('data-fill-stack')&&inner.length){
    const overlay=document.createElement('div');overlay.className='visual-fill-layer';
    overlay.dataset.innerShadow='';overlay.setAttribute('aria-hidden','true');overlay.style.boxShadow=inner.join(', ');
    surface.append(overlay);
  }else surface.style.boxShadow=inner.join(', ');
}

function appearance(surface: HTMLElement, property: Property, tokens: TokenMap, theme: Theme, bounds: Bounds, report: Reporter, definitions: PropertyDefinitions, fontFamilies?: ReadonlyMap<string, string>) {
  function resolved(name: string) {
    const value = property(name);
    if (!value) return null;
    if (value.type !== 'token') return value;
    const definition = definitions[name];
    if (!definition) return null;
    const result = resolvePropertyToken(value, tokens, theme, definition);
    if (result.error) report(name, result.error);
    return result.error ? null : result.value;
  }
  const style = surface.style;
  const pattern = scalar(property('borderPattern'));
  if (pattern === 'Solid' || pattern === 'Dashed' || pattern === 'Dotted') style.borderStyle = pattern.toLowerCase();
  for (const [name, key] of colorStyles) {
    const value = property(name);
    if (!value) continue;
    const resolved = color(value, tokens, theme);
    if (resolved) style[key] = resolved;
    else report(name, translate("Не удалось разрешить цветовой токен."));
  }
  for (const [name, key] of sizeStyles) {
    const propertyValue = resolved(name);
    const value = propertyValue?.type === 'geometry' ? propertyValue.radius : scalar(propertyValue);
    if (finite(value)) style[key] = px(name === 'borderWidth' ? Math.min(value, bounds.width / 2, bounds.height / 2) : value);
  }
  // Longhands are applied after the uniform border, so omitted sides inherit it.
  for (const side of ['Top','Right','Bottom','Left'] as const) {
    const colorName = `border${side}Color` as const;
    const widthName = `border${side}Width` as const;
    if (definitions[colorName] && property(colorName)) {
      const rgba = color(property(colorName)??null, tokens, theme);
      if (rgba) style[colorName] = rgba;
      else report(colorName, translate("Не удалось разрешить цветовой токен."));
    }
    const width = definitions[widthName] ? scalar(resolved(widthName)) : undefined;
    if (finite(width)) style[widthName] = px(Math.min(width, bounds.width / 2, bounds.height / 2));
  }
  for (const [name, key] of cornerStyles) {
    const radius = resolved(name);
    const value = radius?.type === 'geometry' ? radius.radius : scalar(radius);
    if (finite(value)) style[key] = px(value);
  }
  const gradient = property('linearGradient');
  if (property('fills')?.type!=='fills'&&gradient?.type === 'linearGradient') {
    const stops = [...gradient.stops].sort((a,b)=>a.position-b.position).map(stop => {
      const rgba = stop.tokenId ? color({type:'token',tokenId:stop.tokenId}, tokens, theme) :
        stop.color ? color({type:'color',...stop.color}, tokens, theme) : null;
      return rgba && `${rgba} ${stop.position*100}%`;
    });
    if (stops.length >= 2 && stops.every(Boolean))
      style.backgroundImage = `linear-gradient(${gradient.angle % 360}deg, ${stops.join(', ')})`;
    else report('linearGradient', translate("Не удалось разрешить цветовые точки градиента."));
  }
  for (const name of ['fontStyle', 'textAlignment'] as const) {
    const value = enumStyles[name][string(scalar(property(name)))];
    if (value) style[name === 'textAlignment' ? 'textAlign' : name] = value;
  }
  const decorations = [scalar(property('underline')) === true ? 'underline' : '',
    scalar(property('strikethrough')) === true ? 'line-through' : ''].filter(Boolean);
  if (property('underline') || property('strikethrough')) style.textDecorationLine = decorations.join(' ') || 'none';
  const weight = scalar(resolved('fontWeight'));
  const weightValue = enumStyles.fontWeight[String(weight)] ?? (finite(weight) && Number.isInteger(weight) && weight >= 1 && weight <= 1000 ? String(weight) : null);
  if (weightValue) style.fontWeight = weightValue;
  const requestedFamily = string(scalar(resolved('fontFamily')));
  const family = fontFamilies?.get(requestedFamily.toLowerCase()) ?? requestedFamily;
  const fallback = enumStyles.fontFallback[string(scalar(property('fontFallback')))];
  if (fallback) style.fontFamily = family && /^[\p{L}\p{N}][\p{L}\p{M}\p{N} _-]*$/u.test(family) ? `"${family}", ${fallback}` : fallback;
  const lineHeight = scalar(resolved('lineHeight'));
  if (finite(lineHeight)) style.lineHeight = String(lineHeight);
  const letterSpacing = scalar(resolved('letterSpacing'));
  if (finite(letterSpacing)) style.letterSpacing = px(letterSpacing);
  if (scalar(property('wrap')) === false) style.whiteSpace = 'pre';
  const disabledOpacity = scalar(resolved('disabledOpacity'));
  if (finite(disabledOpacity)) style.setProperty('--figvam-disabled-opacity', String(disabledOpacity));
  if (property('focusBorderStyle')?.type === 'style') surface.dataset.focusBorderStyle = 'true';
  const focusWidth = scalar(resolved('focusBorderWidth'));
  if (finite(focusWidth)) style.setProperty('--figvam-focus-width', px(Math.min(focusWidth, bounds.width / 2, bounds.height / 2)));
  for (const [name, variable] of [
    ['activeColor', '--figvam-active-color'], ['trackColor', '--figvam-track-color'],
    ['hoverBackgroundColor', '--figvam-hover-bg'], ['pressedBackgroundColor', '--figvam-pressed-bg'],
    ['focusBorderColor', '--figvam-focus-color'], ['invalidBorderColor', '--figvam-invalid-color']
  ] as const) {
    const raw = property(name);
    if (!raw) continue;
    const rgba = color(raw, tokens, theme);
    if (rgba) style.setProperty(variable, rgba);
    else report(name, translate("Не удалось разрешить цветовой токен."));
  }
  const stateTextColors = [];
  for (const [state, name] of [['Hover', 'hoverTextColor'], ['Pressed', 'pressedTextColor'], ['Focused', 'focusTextColor']] as const) {
    const raw = property(name);
    if (!raw) continue;
    const rgba = color(raw, tokens, theme);
    if (rgba) {
      style.setProperty('--figvam-text-' + state.toLowerCase(), rgba);
      stateTextColors.push(state);
    } else report(name, translate("Не удалось разрешить цветовой токен."));
  }
  if (stateTextColors.length) surface.dataset.stateTextColors = stateTextColors.join(' ');
  if (isInput(surface)) {
    for (const name of ['paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft'] as const) {
      const value = scalar(resolved(name));
      if (finite(value)) style[name] = px(Math.min(value, name === 'paddingTop' || name === 'paddingBottom' ? bounds.height / 2 : bounds.width / 2));
    }
    for (const [name, variable] of [['placeholderColor', '--figvam-placeholder-color'], ['focusBorderColor', '--figvam-focus-color']] as const) {
      const value = property(name);
      if (!value) continue;
      const rgba = color(value, tokens, theme);
      if (rgba) style.setProperty(variable, rgba);
      else report(name, translate("Не удалось разрешить цветовой токен."));
    }
    if (property('focusBorderColor') || property('focusBorderWidth')) surface.dataset.customFocus = 'true';
  }
}

function intersects({ bounds, clip }: LayoutBox) {
  return bounds.width > 0 && bounds.height > 0 && (!clip || (
    Math.min(bounds.x + bounds.width, clip.x + clip.width) > Math.max(bounds.x, clip.x) &&
    Math.min(bounds.y + bounds.height, clip.y + clip.height) > Math.max(bounds.y, clip.y)));
}

// The native scroll range starts at a nonnegative physical coordinate. Retain
// the logical origin even when content extends above or to the left of it.
const initializedScrollHosts = new WeakSet<HTMLElement>();
const scrollInteractions = new WeakMap<HTMLElement,{id:string;options:RenderOptions}>();
const scrollTimers = new WeakMap<HTMLElement,number>();
function scrollOffset(host:HTMLElement,axis:'X'|'Y'){return Number(host.dataset[axis==='X'?'scrollOffsetX':'scrollOffsetY']??0);}
function scrollOrigin(host: HTMLElement, axis: 'X' | 'Y') {
  return Number(host.dataset[axis === 'X' ? 'scrollOriginX' : 'scrollOriginY'] ?? 0);
}
export function initializeScrollContainers(root: HTMLElement, reset = false) {
  for (const host of root.querySelectorAll<HTMLElement>('[data-scroll-container]')) {
    if (!reset && initializedScrollHosts.has(host)) continue;
    const left = scrollOrigin(host, 'X')+scrollOffset(host,'X');
    const top = scrollOrigin(host, 'Y')+scrollOffset(host,'Y');
    // New hosts start at zero. Writing zero during mount forces browser layout.
    if (reset || left !== 0) host.scrollLeft = left;
    if (reset || top !== 0) host.scrollTop = top;
    initializedScrollHosts.add(host);
    host.addEventListener('scroll', constrainScroll);
  }
}
function constrainScroll(event: Event) {
  const host = event.currentTarget;
  if (!(host instanceof HTMLElement)) return;
  if (host.dataset.scrollContainer === 'ScrollVertical' && host.scrollLeft !== 0) host.scrollLeft = 0;
  if (host.dataset.scrollContainer === 'ScrollHorizontal' && host.scrollTop !== 0) host.scrollTop = 0;
  if(!scrollInteractions.get(host)?.options.commitScroll)return;
  window.clearTimeout(scrollTimers.get(host));
  scrollTimers.set(host,window.setTimeout(()=>{
    const interaction=scrollInteractions.get(host);
    if(!host.isConnected||!interaction)return;
    const x=host.scrollLeft-scrollOrigin(host,'X'),y=host.scrollTop-scrollOrigin(host,'Y');
    if(Math.abs(x-scrollOffset(host,'X'))<0.5&&Math.abs(y-scrollOffset(host,'Y'))<0.5)return;
    interaction.options.commitScroll?.(interaction.id,x,y);
  },100));
}

export function renderScreen(model: RenderModel, options: RenderOptions) {
  const { screen, nodes, boxes, overrides, kinds, tokens, theme, assets } = model;
  const parentsWithContent = new Set([...nodes.values()].map(node => node.parentId));
  const buttonVisuals = new Set<string>();
  const activeTabHeaders = new Map<string, CanvasNode>();
  const numericVisuals = new Set<string>();
  const toggleVisuals = new Set<string>();
  // Only hosts on a path to a functional disclosure part need native interaction.
  // Decorative children of a trigger button remain inert.
  const disclosureVisuals = new Set<string>();
  for (const node of [...nodes.values()].reverse())
    if (node.disclosurePart || disclosureVisuals.has(node.id)) disclosureVisuals.add(node.parentId);
  for (const node of [...nodes.values()].reverse()) if (node.togglePart && !node.togglePart.native || node.textInputPart && !node.textInputPart.native || node.rangePart?.kind==='Slider'&&!node.rangePart.native || toggleVisuals.has(node.id))
    toggleVisuals.add(node.parentId);
  for (const node of nodes.values()) {
    if (node.kind==='Button' || buttonVisuals.has(node.parentId)) buttonVisuals.add(node.id);
    if (node.tabHeader?.selected) activeTabHeaders.set(node.tabHeader.tabId, node);
    if (node.numericTemplateOwner || node.templateVisual && numericVisuals.has(node.parentId)) numericVisuals.add(node.id);
  }
  const root = document.createDocumentFragment();
  const elements = new Map<string, DocumentFragment | HTMLElement>([[screen, root]]);
  const images: RenderImage[] = [];
  const rotated = new Set<string>();
  // Static clips are screen-space rectangles at scroll offset zero. A scrolling
  // subtree must instead use its live DOM clipping and hit testing.
  const scrollingDescendants = new Set<string>();
  const selectedRadioGroups = new Set<string>();
  // Union logical bounds through visible descendants; clipping and nested scroll
  // hosts form their own independent scroll ranges.
  const minima = new Map<string, {x:number;y:number}>();
  const origins = new Map<string, {x:number;y:number}>();
  if (options.preview||options.staticPresentation) for (const [id, node] of [...nodes].reverse()) {
    const box = boxes.get(id);
    if (!box) continue;
    const definition = kinds.get(node.kind)?.properties.overflow;
    const overflow = scalar(overrides.get(id)?.overflow ?? node.properties.overflow ?? definition?.defaultValue);
    const inner = minima.get(id);
    if (overflow === 'ScrollVertical' || overflow === 'ScrollHorizontal' || overflow === 'ScrollBoth')
      origins.set(id, {
        x: overflow === 'ScrollVertical' ? 0 : Math.max(0, box.bounds.x - (inner?.x ?? box.bounds.x)),
        y: overflow === 'ScrollHorizontal' ? 0 : Math.max(0, box.bounds.y - (inner?.y ?? box.bounds.y))
      });
    const x = Math.min(box.bounds.x, overflow == null || overflow === 'Visible' ? inner?.x ?? box.bounds.x : box.bounds.x);
    const y = Math.min(box.bounds.y, overflow == null || overflow === 'Visible' ? inner?.y ?? box.bounds.y : box.bounds.y);
    const parent = minima.get(node.parentId);
    minima.set(node.parentId, {x: Math.min(x, parent?.x ?? x), y: Math.min(y, parent?.y ?? y)});
  }
  for (const [id, node] of nodes) {
    const kind = kinds.get(node.kind);
    const box = boxes.get(id);
    const parent = elements.get(node.parentId);
    if (!kind || !box || !parent) throw new Error(translate("Структура компонентов не соответствует рассчитанной геометрии."));
    const nodeOverrides = overrides.get(id);
    const property: Property = name => {
      const definition = kind.properties[name];
      return definition && (nodeOverrides?.[name] ?? node.properties[name] ?? definition.defaultValue);
    };
    const value = (name: string) => scalar(property(name));
    const role = kind.semanticRole;
    const report: Reporter = (name, message) => options.report(node, name, message);
    const wrapper = document.createElement('div');
    wrapper.className = 'visual-node';
    wrapper.dataset.visualNode = id;
    if(!options.preview&&node.designComponentOwnerId)wrapper.dataset.designComponentOwner=node.designComponentOwnerId;
    if(!options.preview&&node.designCollection){
      const c=node.designCollection;
      wrapper.dataset.designCollection=c.datasetName+' · '+c.visibleCount+' items'+(c.displayedCount<c.visibleCount?' · showing first '+c.displayedCount:'');
      wrapper.dataset.designCollectionTemplate=c.templateNodeId;
    }
    if(!options.preview&&node.designOccurrence){
      wrapper.dataset.designOccurrence=node.designOccurrence.repeaterId;
      if(node.parentId===node.designOccurrence.repeaterId)wrapper.dataset.designOccurrenceRoot='true';
    }
    wrapper.dataset.semanticRole = role;
    if(node.disclosureOwner){
      wrapper.dataset.controlOwner=node.disclosureOwner.controlId;wrapper.dataset.disclosureKind=node.disclosureOwner.kind;
      wrapper.dataset.disclosureOwner='true';wrapper.dataset.draftColor=node.disclosureOwner.draftColor;
      wrapper.dataset.hue=String(node.disclosureOwner.hue);wrapper.dataset.alpha=String(node.disclosureOwner.alpha);
    }
    if(node.disclosurePart){wrapper.dataset.controlOwner=node.disclosurePart.controlId;wrapper.dataset.controlRole=node.disclosurePart.role;if(node.disclosurePart.key)wrapper.dataset.controlPartKey=node.disclosurePart.key;}
    if(node.disclosureVisualPart){wrapper.dataset.controlOwner=node.disclosureVisualPart.controlId;wrapper.dataset.controlRole=node.disclosureVisualPart.role;}
    // Native clipping in Design follows live bounds during a local gesture.
    const parentBox = boxes.get(node.parentId);
    if (!parentBox) throw new Error(translate("Отсутствует геометрия родительского слоя."));
    // A node's own clip is for descendants; only the inherited clip may clip its effect.
    const rotation = value('rotation'), scale = value('transformScale');
    wrapper.style.transformOrigin = `${box.originX ?? 0}px ${box.originY ?? 0}px`;
    if ((finite(rotation) && rotation % 360 !== 0) || (finite(scale) && scale !== 1)) {
      wrapper.style.transform = nodeTransform(box, finite(rotation) ? rotation : 0, finite(scale) ? scale : 1,
        value('rotationOrigin') === 'Center');
      rotated.add(id);
    }
    if (rotated.has(node.parentId)) rotated.add(id);
    const parentHost = parent instanceof HTMLElement ? parent : null;
    if (scrollingDescendants.has(node.parentId) || parentHost?.hasAttribute('data-scroll-container'))
      scrollingDescendants.add(id);
    const staticClip = options.preview && !rotated.has(id) && !scrollingDescendants.has(id);
    place(wrapper, { bounds: box.bounds, clip: staticClip ? parentBox.clip : null }, parentBox.bounds);
    const origin = origins.get(node.parentId);
    if (origin) {
      wrapper.style.left = px(box.bounds.x - parentBox.bounds.x + origin.x);
      wrapper.style.top = px(box.bounds.y - parentBox.bounds.y + origin.y);
    }
    if ((options.preview||options.staticPresentation) && (box.stickyOffsetX || box.stickyOffsetY)) {
      // The reference layout already computed the displacement relative to the
      // confirmed native scroll state. Do not apply viewport coordinates again.
      wrapper.style.translate = `${px(box.stickyOffsetX ?? 0)} ${px(box.stickyOffsetY ?? 0)}`;
      // Keep pinned content above ordinary scrolling siblings, inside the
      // containing stacking context rather than above unrelated surfaces.
      wrapper.style.zIndex = '1';
    }
    if (value('visible') === false) wrapper.style.visibility = 'hidden';
    const opacityValue = property('opacity');
    const resolvedOpacity = opacityValue?.type === 'token'
      ? resolvePropertyToken(opacityValue, tokens, theme, kind.properties.opacity ?? {}) : { value: opacityValue, error: null };
    if (resolvedOpacity.error) report('opacity', resolvedOpacity.error);
    const opacity = scalar(resolvedOpacity.value);
    if (finite(opacity)) wrapper.style.opacity = String(opacity);
    const effectDefinitions = kind.properties;
    function effectValue(name: string) {
      const raw = property(name);
      const result = raw?.type === 'token' ? resolvePropertyToken(raw, tokens, theme, effectDefinitions[name] ?? {}) : { value: raw, error: null };
      if (result.error) report(name, result.error);
      return result.value;
    }
    const layerBlur = scalar(effectValue('layerBlur'));
    if (property('effects')?.type!=='effects'&&finite(layerBlur) && layerBlur > 0) wrapper.style.filter = `blur(${px(layerBlur)})`;
    const blend = blendModes[string(value('blendMode'))];
    if (blend) wrapper.style.mixBlendMode = blend;
    // Descendants must paint together with their parent, below later siblings in tree order.
    wrapper.style.isolation = 'isolate';

    let surface: HTMLElement;
    const support: HTMLElement[] = [];
    const enabled = value('enabled') !== false;
    if (node.disclosurePart) {
      const part=node.disclosurePart;
      const send=(event:number,value?:string|number,partKey?:string)=>{
        const current=disclosureInteractions.get(surface);
        if(current?.options.preview&&current.part.enabled)
          current.options.trigger?.(current.part.controlId,event,current.part.role,value,partKey);
      };
      if(part.role==='InputEditor'||part.role==='HexEditor'){
        const input=document.createElement('input');input.type='text';
        input.value=part.role==='HexEditor' ? part.value : node.disclosureOwner?.displayValue??string(value('value'));
        if(part.kind==='DatePicker'||part.kind==='TimePicker'){
          input.dataset.committedDisplay=node.disclosureOwner?.value??'';
          input.dataset.draftValue=node.disclosureOwner?.draftTime??'';
        }
        input.placeholder=string(value('placeholder'));
        input.disabled=!part.enabled;input.setAttribute('aria-label',node.name||input.placeholder||part.kind);
        input.setAttribute('aria-invalid',String(part.invalid));
        if(part.kind==='ComboBox'){
          input.setAttribute('role','combobox');input.setAttribute('aria-autocomplete','list');
          input.setAttribute('aria-expanded',String(node.disclosureOwner?.expanded??false));
        } else if(part.kind==='DatePicker'||part.kind==='TimePicker'){
          input.setAttribute('aria-haspopup','dialog');
          input.setAttribute('aria-expanded',String(node.disclosureOwner?.expanded??false));
        }
        if(options.preview){
          if(part.role==='InputEditor')input.addEventListener('click',()=>send(0));
          input.addEventListener('input',()=>send(1,input.value));
          input.addEventListener('keydown',event=>{
            if(event.isComposing)return;
            const owner=disclosureInteractions.get(input)?.owner;
            if(event.key==='Enter'){
              event.preventDefault();
              const typed=(part.kind==='DatePicker'||part.kind==='TimePicker')&&
                (input.value!==owner?.displayValue||input.dataset.draftValue!==input.dataset.committedDisplay);
              if(part.role==='HexEditor')send(7,'Enter');
              else if(typed)send(4,input.value);
              else send(7,'Enter');
            } else if(['ArrowDown','ArrowUp','Escape','Tab'].includes(event.key)||
              part.kind==='DatePicker'&&['ArrowLeft','ArrowRight','Home','End','PageUp','PageDown'].includes(event.key)){
              if(event.key!=='Tab')event.preventDefault();
              send(7,event.key);
            }
          });
        } else input.readOnly=true;
        surface=input;
      } else if(part.role==='HueSlider'||part.role==='AlphaSlider'){
        const input=document.createElement('input');input.type='range';
        input.min=String(value('minimum')??(part.role==='HueSlider'?0:0));
        input.max=String(value('maximum')??(part.role==='HueSlider'?360:1));
        input.step=String(value('step')??(part.role==='HueSlider'?1:0.01));
        input.value=String(value('value')??(part.role==='HueSlider'?0:1));
        input.disabled=!part.enabled;input.setAttribute('aria-label',part.role);
        if(options.preview)input.addEventListener('input',()=>send(1,input.value));
        surface=input;
      } else if(part.role==='ColorField'){
        const field=document.createElement('div');
        const owner=node.disclosureOwner;
        const initial=/^#[0-9a-f]{8}$/i.test(owner?.draftColor??part.value)?(owner?.draftColor??part.value):'#2F57BFFF';
        const bytes=initial.slice(1,7).match(/.{2}/g)!.map(value=>parseInt(value,16)/255);
        const max=Math.max(...bytes),min=Math.min(...bytes),delta=max-min;
        let saturation=max===0?0:delta/max,brightness=max;
        const hue=owner?.hue??0,alpha=owner?.alpha??parseInt(initial.slice(7,9),16)/255;
        const clamp=(value:number)=>Math.max(0,Math.min(1,value));
        const hsvHex=(h:number,s:number,v:number,a:number)=>{
          const chroma=v*s,segment=((h%360)+360)%360/60;
          const x=chroma*(1-Math.abs(segment%2-1)),m=v-chroma;
          const rgb=segment<1?[chroma,x,0]:segment<2?[x,chroma,0]:segment<3?[0,chroma,x]:segment<4?[0,x,chroma]:segment<5?[x,0,chroma]:[chroma,0,x];
          return '#'+[...rgb.map(value=>Math.round((value+m)*255)),Math.round(clamp(a)*255)]
            .map(value=>value.toString(16).padStart(2,'0')).join('').toUpperCase();
        };
        field.setAttribute('role','group');field.setAttribute('aria-label','Saturation and brightness');
        field.setAttribute('aria-disabled',String(!part.enabled));field.tabIndex=part.enabled?0:-1;
        field.dataset.colorField='';field.dataset.partState=part.state;
        field.style.position='relative';field.style.width='100%';field.style.minWidth='120px';
        field.style.aspectRatio='1 / 1';field.style.borderRadius='6px';field.style.border='1px solid #8B929E';
        field.style.overflow='hidden';field.style.cursor=part.enabled?'crosshair':'not-allowed';
        field.style.opacity=part.enabled?'1':'0.55';
        field.style.backgroundColor='hsl('+hue+' 100% 50%)';
        field.style.backgroundImage='linear-gradient(to top, #000, transparent), linear-gradient(to right, #fff, transparent)';
        const marker=document.createElement('span');
        marker.style.position='absolute';marker.style.width='12px';marker.style.height='12px';
        marker.style.border='2px solid white';marker.style.borderRadius='50%';
        marker.style.boxShadow='0 0 0 1px #222';marker.style.transform='translate(-50%,-50%)';
        marker.style.pointerEvents='none';
        const placeMarker=()=>{marker.style.left=(saturation*100)+'%';marker.style.top=((1-brightness)*100)+'%';};
        placeMarker();field.append(marker);
        const colorAt=(x:number,y:number,sendChange:boolean)=>{
          const rect=field.getBoundingClientRect();
          if(rect.width<=0||rect.height<=0)return;
          saturation=clamp((x-rect.left)/rect.width);brightness=1-clamp((y-rect.top)/rect.height);
          placeMarker();const color=hsvHex(hue,saturation,brightness,alpha);
          field.setAttribute('aria-valuetext',color);
          if(sendChange&&options.preview)send(1,color);
        };
        let pointerId:number|null=null;
        if(options.preview&&part.enabled){
          field.addEventListener('pointerdown',event=>{
            pointerId=event.pointerId;field.setPointerCapture(event.pointerId);
            colorAt(event.clientX,event.clientY,false);event.preventDefault();
          });
          field.addEventListener('pointermove',event=>{
            if(pointerId===event.pointerId)colorAt(event.clientX,event.clientY,false);
          });
          field.addEventListener('pointerup',event=>{
            if(pointerId!==event.pointerId)return;
            colorAt(event.clientX,event.clientY,true);pointerId=null;
            if(field.hasPointerCapture(event.pointerId))field.releasePointerCapture(event.pointerId);
          });
          field.addEventListener('pointercancel',()=>{pointerId=null;});
          field.addEventListener('keydown',event=>{
            const step=event.shiftKey?0.1:0.02;
            if(!['ArrowLeft','ArrowRight','ArrowUp','ArrowDown'].includes(event.key))return;
            if(event.key==='ArrowLeft')saturation=clamp(saturation-step);
            if(event.key==='ArrowRight')saturation=clamp(saturation+step);
            if(event.key==='ArrowUp')brightness=clamp(brightness+step);
            if(event.key==='ArrowDown')brightness=clamp(brightness-step);
            placeMarker();const color=hsvHex(hue,saturation,brightness,alpha);
            field.setAttribute('aria-valuetext',color);send(1,color);event.preventDefault();
          });
        }
        surface=field;
      } else {
        const button=document.createElement('button');button.type='button';button.disabled=!part.enabled;
        const calendarTrigger=part.role==='Trigger'&&part.kind==='DatePicker';
        const label=part.role==='Trigger'&&part.kind==='Select'||calendarTrigger&&parentsWithContent.has(id)
          ? '' : calendarTrigger ? string(value('text')) : string(value('text'))||part.label;
        button.textContent=label;
        const accessibleLabel=part.role==='Trigger'&&part.kind==='Select'
          ? node.disclosureOwner?.displayValue||node.disclosureOwner?.placeholder||'Select'
          : calendarTrigger ? part.label : node.name||label||part.role;
        button.setAttribute('aria-label',accessibleLabel);
        if(part.role==='Trigger'){
          button.setAttribute('aria-haspopup',part.kind==='Select'?'listbox':'dialog');
          button.setAttribute('aria-expanded',String(node.disclosureOwner?.expanded??false));
        }
        button.setAttribute('aria-selected',String(part.selected));
        button.setAttribute('aria-invalid',String(part.invalid));
        if(part.state.includes('Today'))button.setAttribute('aria-current','date');
        button.dataset.partState=part.state;
        if(part.active)button.dataset.active='true';
        if(part.selected)button.dataset.selected='true';
        if(part.role==='PresetSwatch'&&/^#[0-9a-f]{8}$/i.test(part.value)){
          button.style.backgroundColor=part.value.slice(0,7);button.title=part.value;button.textContent='';
        }
        if(options.preview)button.addEventListener('click',()=>{
          const dynamic=['OptionItem','CalendarDay','TimeOption','HourOption','MinuteOption','PresetSwatch'].includes(part.role);
          const current=disclosureInteractions.get(button)?.part;
          if(current)send(0,dynamic?current.value:undefined,dynamic?current.key??undefined:undefined);
        });
        const monthNavigation=part.role==='PreviousMonth'||part.role==='NextMonth';
        if(options.preview&&(monthNavigation||['Trigger','OptionItem','CalendarDay','TimeOption','HourOption','MinuteOption'].includes(part.role)))
          button.addEventListener('keydown',event=>{
            // Month navigation uses native Enter/Space clicks, but Escape closes the picker.
            const keys=monthNavigation?['Escape']:calendarTrigger
              ? ['ArrowDown','ArrowUp','Escape','Tab']
              : part.role==='Trigger'
              ? ['ArrowDown','ArrowUp','Home','End','Enter',' ','Escape','Tab']
              : part.role==='CalendarDay'
                ? ['ArrowDown','ArrowUp','ArrowLeft','ArrowRight','Home','End','PageUp','PageDown','Enter',' ','Escape','Tab']
                : ['ArrowDown','ArrowUp','Home','End','Enter',' ','Escape','Tab'];
            if(!keys.includes(event.key)&&!(part.kind==='Select'&&event.key.length===1&&!event.ctrlKey&&!event.altKey&&!event.metaKey))return;
            if(event.key!=='Tab')event.preventDefault();
            send(7,event.key===' '?'Space':event.key,part.key??undefined);
          });
        surface=button;
      }
      disclosureInteractions.set(surface,{part,owner:node.disclosureOwner,options});
    } else if (node.numericPart?.role === 'ValueEditor') {
      const field=document.createElement('input');field.type='number';field.dataset.numericEditor='';
      const part=node.numericPart;
      field.min=String(part.minimum);field.max=String(part.maximum);field.step=String(part.step);
      field.placeholder=part.placeholder;field.value=options.getNumericDraft?.(part.controlId)??String(part.value);
      field.required=true;field.readOnly=!options.preview;field.setAttribute('aria-label',node.name||'Numeric input');
      field.setAttribute('aria-invalid',String(part.invalid || (options.preview && part.enabled && !validNumeric(field.valueAsNumber,part))));surface=field;
    } else if (node.kind === 'Checkbox' || node.kind === 'RadioButton' || node.kind === 'Switch') {
      const button = document.createElement('button');
      button.type = 'button';
      button.dataset.controlKind = node.kind;
      const fallback = Boolean(value('checked'));
      const triState = node.kind === 'Checkbox' && value('allowIndeterminate') === true;
      const initial: DemoValue = triState && value('indeterminate') === true ? 'indeterminate' : fallback;
      const current = demo(options, id, initial);
      let checked: boolean | null = triState && current === 'indeterminate' ? null : demoBoolean(current, fallback);
      const group = string(value('group'));
      if (node.togglePart?.native && current === initial) checked = node.togglePart.indeterminate ? null : node.togglePart.checked;
      if (node.kind === 'RadioButton') {
        button.dataset.radioGroup = group;
        if (!node.togglePart && checked === true) {
          if (selectedRadioGroups.has(group)) checked = false;
          else selectedRadioGroups.add(group);
        }
      }
      const paint = () => {
        button.dataset.checked = checked === true ? 'true' : checked === null ? 'mixed' : 'false';
        button.setAttribute('aria-checked', checked === null ? 'mixed' : checked ? 'true' : 'false');
      };
      button.setAttribute('role', node.kind === 'Switch' ? 'switch' : node.kind === 'RadioButton' ? 'radio' : 'checkbox');
      button.textContent = string(value('text'));
      if (!button.textContent) button.setAttribute('aria-label', node.name || node.kind);
      paint();
      if (options.preview && !node.templateVisual) {
        bindInteraction(button, { id, events: kind.previewEvents, options, toggle: true, role:node.togglePart?'ClickSurface':undefined,
          templateButton: !!node.togglePart, stateKey:node.togglePart?.stateKey });
      }
      button.dataset.controlNode = id;
      surface = button;
    } else if (node.kind === 'Select') {
      const select = document.createElement('select');
      const list = choices(value('options'));
      if (value('allowEmpty') !== false) {
        const empty = document.createElement('option'); empty.value = ''; empty.textContent = string(value('placeholder')) || 'Select…';
        select.append(empty);
      }
      for (const item of list) { const option=document.createElement('option');option.value=item.id;option.textContent=item.label;select.append(option); }
      const fallback=string(value('value')), current=demoString(demo(options,id,fallback));
      select.value=list.some(item=>item.id===current)||current===''?current:'';
      select.setAttribute('aria-label',node.name||string(value('placeholder'))||'Select');
      if(options.preview) select.addEventListener('change',()=>{options.setDemo?.(id,select.value||null);triggerChange(options,kind,id);});
      surface=select;
    } else if (node.kind === 'ComboBox') {
      const input=document.createElement('input');input.type='text';input.placeholder=string(value('placeholder'));
      const list=choices(value('options')),fallback=string(value('value')),current=demoString(demo(options,id,fallback));
      const selected=list.find(item=>item.id===current);input.value=selected?.label??current;
      const datalist=document.createElement('datalist');datalist.id='figvam-options-'+id;
      for(const item of list){const option=document.createElement('option');option.value=item.label;option.dataset.optionId=item.id;datalist.append(option);}
      input.setAttribute('list',datalist.id);support.push(datalist);input.setAttribute('aria-label',node.name||input.placeholder||'Combo box');
      if(options.preview){
        let committed=current;
        const commit=()=>{const match=list.find(item=>item.label===input.value||item.id===input.value);let next:string|undefined;
          if(match){input.value=match.label;next=match.id;}
          else if(value('allowCustom')===true)next=input.value;
          else {input.value=list.find(item=>item.id===committed)?.label??committed;return;}
          if(next!==committed){committed=next;options.setDemo?.(id,next);triggerChange(options,kind,id);}
        };
        input.addEventListener('change',commit);
        input.addEventListener('keydown',event=>{if(event.key==='Enter'&&!event.isComposing&&kind.previewEvents.includes(4)){commit();options.trigger?.(id,4);}});
      } else input.readOnly=true;
      surface=input;
    } else if (node.kind === 'Slider') {
      const input=document.createElement('input');input.type='range';
      const min=finite(value('minimum'))?value('minimum') as number:0,max=finite(value('maximum'))?value('maximum') as number:100,step=finite(value('step'))?value('step') as number:1;
      input.min=String(min);input.max=String(max);input.step=String(step);
      const fallback=finite(value('value'))?value('value') as number:min;input.value=String(Math.min(max,Math.max(min,demoNumber(demo(options,id,fallback),fallback))));
      input.dataset.orientation=string(value('orientation'));input.setAttribute('aria-label',node.name||'Slider');
      if(options.preview&&!node.rangePart){input.addEventListener('input',()=>{if(Number.isFinite(input.valueAsNumber))options.setDemo?.(id,input.valueAsNumber);});input.addEventListener('change',()=>triggerChange(options,kind,id));}
      surface=input;
    } else if (node.kind === 'NumericInput') {
      const input=document.createElement('input');input.type='number';
      const min=value('minimum'),max=value('maximum'),step=value('step');if(finite(min))input.min=String(min);if(finite(max))input.max=String(max);if(finite(step))input.step=String(step);
      input.placeholder=string(value('placeholder'));const fallback=finite(value('value'))?value('value') as number:0;input.value=String(demoNumber(demo(options,id,fallback),fallback));
      input.setAttribute('aria-label',node.name||input.placeholder||'Numeric input');
      if(options.preview){let committed=input.valueAsNumber;input.addEventListener('input',()=>{if(Number.isFinite(input.valueAsNumber))options.setDemo?.(id,input.valueAsNumber);});
        input.addEventListener('change',()=>{if(Number.isFinite(input.valueAsNumber)&&input.valueAsNumber!==committed){committed=input.valueAsNumber;triggerChange(options,kind,id);}});
        input.addEventListener('keydown',event=>{if(event.key==='Enter'&&!event.isComposing&&kind.previewEvents.includes(4)&&Number.isFinite(input.valueAsNumber))options.trigger?.(id,4);});}
      else input.readOnly=true;surface=input;
    } else if (node.kind === 'ProgressBar') {
      const progress=document.createElement('progress');const min=finite(value('minimum'))?value('minimum') as number:0,max=finite(value('maximum'))?value('maximum') as number:100,fallback=finite(value('value'))?value('value') as number:min;
      const current=demoNumber(demo(options,id,fallback),fallback);progress.max=100;
      if(value('indeterminate')!==true)progress.value=max<=min?0:Math.min(100,Math.max(0,(current-min)/(max-min)*100));
      progress.setAttribute('role','progressbar');progress.setAttribute('aria-valuemin',String(min));progress.setAttribute('aria-valuemax',String(max));
      if(value('indeterminate')!==true)progress.setAttribute('aria-valuenow',String(current));surface=progress;
    } else if (node.kind === 'DatePicker' || node.kind === 'TimePicker') {
      const input=document.createElement('input');input.type=node.kind==='DatePicker'?'date':'time';const fallback=string(value('value'));input.value=demoString(demo(options,id,fallback));
      input.setAttribute('aria-label',node.name||node.kind);if(options.preview)input.addEventListener('change',()=>{options.setDemo?.(id,input.value||null);triggerChange(options,kind,id);});else input.readOnly=true;surface=input;
    } else if (node.kind === 'ColorPicker') {
      const picker=document.createElement('div');picker.dataset.compositeControl='color';picker.setAttribute('role','group');picker.setAttribute('aria-label',node.name||'Color picker');
      const fallback=string(value('value'))||'#000000FF',current=demoString(demo(options,id,fallback));let colorValue=/^#[0-9a-f]{8}$/i.test(current)?current.toUpperCase():fallback.toUpperCase();
      const rgb=document.createElement('input');rgb.type='color';rgb.value=colorValue.slice(0,7);rgb.setAttribute('aria-label','RGB');
      const alpha=document.createElement('input');alpha.type='range';alpha.min='0';alpha.max='255';alpha.step='1';alpha.value=String(parseInt(colorValue.slice(7,9),16));alpha.setAttribute('aria-label','Alpha');
      const commit=()=>{colorValue=rgb.value.toUpperCase()+Number(alpha.value).toString(16).padStart(2,'0').toUpperCase();options.setDemo?.(id,colorValue);};
      if(options.preview){rgb.addEventListener('input',commit);alpha.addEventListener('input',commit);rgb.addEventListener('change',()=>triggerChange(options,kind,id));alpha.addEventListener('change',()=>triggerChange(options,kind,id));}
      else {rgb.disabled=true;alpha.disabled=true;}picker.append(rgb);if(value('showAlpha')!==false)picker.append(alpha);surface=picker;
    } else if (role === 'Button') {
      const button = document.createElement('button');
      button.type = 'button';
      surface = button;
      const label = string(value('text'));
      if (node.kind === 'Button' && parentsWithContent.has(id)) {
        surface.setAttribute('aria-label', node.name || label || 'Button');
      } else {
        surface.textContent = label;
        if (!surface.textContent) surface.setAttribute('aria-label', node.name || translate("Кнопка"));
        // A text-only Button has one intrinsic content item. Honor the same
        // flow axes as its structural content without changing legacy centered
        // native controls or introducing another interactive/visual node.
        if (node.kind === 'Button') {
          const flow = value('layout'), main = value('mainAlignment'), cross = value('crossAlignment');
          if ((flow === 'Horizontal' || flow === 'Vertical') && (main !== 'Center' || cross !== 'Center')) {
            button.style.display = 'flex';
            button.style.flexDirection = flow === 'Vertical' ? 'column' : 'row';
            button.style.justifyContent = main === 'Start' || main === 'SpaceBetween' ? 'flex-start' :
              main === 'End' ? 'flex-end' : 'center';
            button.style.alignItems = cross === 'Start' ? 'flex-start' : cross === 'End' ? 'flex-end' : 'center';
          }
        }
      }
    } else if (role === 'TextInput') {
      const input = value('multiline') ? document.createElement('textarea') : document.createElement('input');
      surface = input;
      if (input instanceof HTMLInputElement) input.type = value('inputType') === 'Password' ? 'password' : 'text';
      input.placeholder = string(value('placeholder'));
      const fallback = node.textInputPart?.value??string(value('value'));
      const owner=node.textInputPart?.controlId??id;
      input.value = options.getEditorDemo?.(owner,fallback,node.textInputPart?.isPassword??false)??demoString(demo(options, owner, fallback));
      const maxLength = kind.properties.value?.maxLength;
      if (finite(maxLength) && Number.isInteger(maxLength)) input.maxLength = maxLength;
      input.setAttribute('aria-label', node.name || input.placeholder || translate("Поле ввода"));
      if (!options.preview) input.readOnly = true;
    } else if (role === 'Image') {
      const asset = property('asset');
      const assetId = asset?.type === 'asset' ? asset.assetId : undefined;
      const alt = string(value('altText'));
      surface = document.createElement('div');
      if (assetId && assets.has(assetId)) {
        const image = document.createElement('img');
        surface = image;
        image.alt = alt;
        image.draggable = false;
        image.style.objectFit = enumStyles.fit[string(value('fit'))] ?? 'fill';
        if (value('fit') === 'Cover') {
          const x = value('focalX'), y = value('focalY');
          image.style.objectPosition = `${finite(x) ? x * 100 : 50}% ${finite(y) ? y * 100 : 50}%`;
        }
        image.dataset.assetId = assetId;
        const tint=property('tintColor');
        if(tint && (assets.get(assetId) as {contentType?:string}|undefined)?.contentType==='image/svg+xml'){
          const resolved=resolveTokenValue(tint,tokens,theme,'Color');
          const c=resolved.value;
          if(resolved.error||c?.type!=='color')report('tintColor',resolved.error??translate("Не удалось разрешить цветовой токен."));
          else {
            // Generated filter uses numeric color channels only. The original, untrusted
            // SVG remains an external <img>; SourceAlpha preserves holes and opacity.
            const filter='<svg xmlns="http://www.w3.org/2000/svg"><filter id="tint" color-interpolation-filters="sRGB"><feFlood flood-color="rgb('+[c.red,c.green,c.blue].join(',')+')" flood-opacity="'+c.alpha/255+'"/><feComposite in2="SourceAlpha" operator="in"/></filter></svg>';
            image.style.filter='url("data:image/svg+xml;base64,'+btoa(filter)+'#tint")';
          }
        }
        images.push({ assetId, surface: image, report });
      } else if (assetId) {
        surface.textContent = alt || translate("Изображение недоступно");
        report('asset', translate("Ассет отсутствует в документе."));
      }
    } else {
      surface = document.createElement('div');
      if (role === 'Text') {
        const rich = property('text');
        if(rich?.type==='richText'){
          surface.dataset.richText='true';
          for(const run of rich.runs){
            const span=document.createElement('span');span.textContent=run.text;
            if(run.bold!=null)span.style.fontWeight=run.bold?'700':'400';
            if(run.italic!=null)span.style.fontStyle=run.italic?'italic':'normal';
            if(run.underline!=null)span.dataset.runUnderline=String(run.underline);
            if(run.fontSize!=null)span.style.fontSize=px(run.fontSize);
            const c=run.colorTokenId?color({type:'token',tokenId:run.colorTokenId},tokens,theme):run.color;
            if(c)span.style.color=c;
            surface.append(span);
          }
        }else surface.textContent = string(value('text'));
      }
    }
    if (options.preview && !node.templateVisual && !customInteractiveKinds.has(node.kind) && (isInput(surface) || surface instanceof HTMLButtonElement))
      bindInteraction(surface, { id, events: kind.previewEvents, options, templateButton: node.kind === 'Button' && node.buttonState !== undefined });
    surface.className = 'visual-surface';
    // The projected variant already owns these state visuals; native
    // semantics (disabled, interaction routing, ARIA) remain unchanged.
    if (node.buttonUsesNativeState === false || node.disclosurePart?.native === false)
      surface.dataset.resolvedStateStyle = 'true';
    if (statefulKinds.has(node.kind)) {
      wrapper.dataset.control = node.kind;
      const buttonState = node.buttonState;
      const authoredState = string(value('designState')) || 'Default';
      if (buttonState !== undefined) {
        if (options.preview) surface.dataset.runtimeState = 'true';
        surface.dataset.designState = buttonState & 16 ? 'Disabled'
          : node.buttonUsesNativeState === false ? authoredState
          : [buttonState & 1 ? 'Hover' : '', buttonState & 2 ? 'Pressed' : '', buttonState & 4 ? 'Focused' : ''].filter(Boolean).join(' ') ||
            (options.preview ? 'Default' : authoredState);
      } else {
        surface.dataset.designState = options.preview ? 'Default' : authoredState;
      }
      if (value('invalid') === true) surface.dataset.invalid = 'true';
    }
    if (staticClip && !intersects(box)) surface.inert = true;
    if (!enabled) setDisabled(surface, true);
    if (!options.preview) {
      if (customInteractiveKinds.has(node.kind)) surface.inert = true;
      if (formControl(surface)) surface.tabIndex = -1;
      if (surface.firstElementChild) {
        for (const child of surface.querySelectorAll('input,select,button,textarea')) if (formControl(child)) child.tabIndex = -1;
      }
    }
    appearance(surface, property, tokens, theme, box.bounds, report, kind.properties, model.fontFamilies);
    if (role === 'Text') {
      // CSS text-decoration on a parent propagates even through a child with
      // decoration:none. Move the resolved block decoration to runs so an
      // explicit false is honored and an omitted flag inherits.
      if(surface.dataset.richText==='true'){
        const inherited=surface.style.textDecorationLine.split(' ');
        surface.style.textDecorationLine='none';
        for(const child of surface.children){
          if(!(child instanceof HTMLElement))continue;
          const underline=child.dataset.runUnderline===undefined?inherited.includes('underline'):child.dataset.runUnderline==='true';
          child.style.textDecorationLine=[underline?'underline':'',inherited.includes('line-through')?'line-through':''].filter(Boolean).join(' ')||'none';
        }
      }
      const direction = value('textDirection');
      surface.dir = direction === 'Auto' ? 'auto' : direction === 'RTL' ? 'rtl' : 'ltr';
      const digits = value('digitWidth');
      if (digits === 'Tabular' || digits === 'Proportional')
        surface.style.fontVariantNumeric = digits === 'Tabular' ? 'tabular-nums' : 'proportional-nums';
      const wraps = value('wrap') !== false;
      if (wraps && value('breakLongWords') === false) surface.style.overflowWrap = 'normal';
      const overflow = value('textOverflow');
      const maxLines = value('maxLines');
      const limit = finite(maxLines) && maxLines > 0 ? maxLines : Infinity;
      surface.dataset.intentionalTextLimit = String(limit < Infinity || overflow === 'Clip' || overflow === 'Ellipsis');
      const ellipsis = overflow === 'Ellipsis' || (overflow !== 'Clip' && !wraps);
      if (ellipsis && !wraps) surface.style.textOverflow = 'ellipsis';
      if(surface.dataset.richText==='true'){
        if(wraps&&limit<Infinity){surface.style.display='-webkit-box';surface.style.webkitBoxOrient='vertical';surface.style.webkitLineClamp=String(limit);}
      } else if (limit < Infinity || overflow === 'Ellipsis' || overflow === 'Clip') {
        // Use the effective typography already resolved by the common renderer.
        // Each line of a plain Text has the same line-height.
        const leading = (parseFloat(surface.style.fontSize) || 16) * (parseFloat(surface.style.lineHeight) || 1.25);
        const visibleLines = Math.min(limit, Math.floor((box.bounds.height + 1e-6) / leading));
        surface.style.maxHeight = px(visibleLines * leading);
        if (ellipsis && visibleLines > 0 && (wraps || visibleLines > 1)) {
          surface.style.display = '-webkit-box';
          surface.style.webkitBoxOrient = 'vertical';
          surface.style.webkitLineClamp = String(visibleLines);
        }
      }
    }
    if (node.disclosurePart?.role === 'PresetSwatch' && /^#[0-9a-f]{8}$/i.test(node.disclosurePart.value)) {
      surface.style.backgroundColor = node.disclosurePart.value;
    }
    if(node.disclosurePart?.role==='ColorField'){
      const popup=wrapper.closest('[data-disclosure-owner="true"]') as HTMLElement|null;
      const hue=Number(popup?.dataset.hue??0);
      surface.style.borderRadius='4px';surface.style.backgroundColor='transparent';
      surface.style.backgroundImage='linear-gradient(to top,#000,transparent),linear-gradient(to right,#fff,hsl('+hue+',100%,50%))';
      surface.style.touchAction='none';
    }
    if ((role === 'Ellipse' && node.disclosurePart?.role !== 'ColorField') || role === 'Image' && value('imageClip') === 'Ellipse') surface.style.borderRadius = '50%';
    else if (role === 'Image' && value('imageClip') !== 'RoundedRectangle') surface.style.borderRadius = '0';
    if(role==='Path') {
      const geometry=property('pathData');
      if(geometry?.type==='path'){
        const stroke=property('borderColor'),fill=property('backgroundColor'),width=property('borderWidth');
        const thickness=scalar(width?.type==='token'?resolvePropertyToken(width,tokens,theme,kind.properties.borderWidth??{}).value:width);
        const gradient=property('linearGradient');
        const stops=gradient?.type==='linearGradient'?[...gradient.stops].sort((a,b)=>a.position-b.position).map(stop=>({position:stop.position,color:stop.tokenId?color({type:'token',tokenId:stop.tokenId},tokens,theme):stop.color?color({type:'color',...stop.color},tokens,theme):null})):[];
        const usable=stops.flatMap(stop=>stop.color?[{position:stop.position,color:stop.color}]:[]);
        surface.style.backgroundColor='transparent';surface.style.backgroundImage='none';surface.style.borderWidth='0';
        surface.append(renderPath(box.bounds,geometry,{fill:fill?color(fill,tokens,theme)??'transparent':'transparent',stroke:stroke?color(stroke,tokens,theme)??'transparent':'transparent',thickness:finite(thickness)?(geometry.closed&&value('pathStrokeAlignment')==='Inside'?Math.min(thickness,box.bounds.width/2,box.bounds.height/2):thickness):0,pattern:string(value('borderPattern')),inside:value('pathStrokeAlignment')==='Inside',gradient:gradient?.type==='linearGradient'&&usable.length===stops.length?{angle:gradient.angle,stops:usable}:undefined}));
      }
    }
    if (role === 'Icon' || role === 'Line') {
      const strokeColor = property('strokeColor');
      const stroke = strokeColor ? color(strokeColor, tokens, theme) : null;
      const raw = property('strokeWidth');
      const resolved = raw?.type === 'token' ? resolvePropertyToken(raw, tokens, theme, kind.properties.strokeWidth ?? {}).value : raw;
      const width = scalar(resolved);
      const thickness = finite(width) ? width : 2;
      if (role === 'Icon') {
        const icon = renderIcon(string(value('iconName')), stroke ?? 'currentColor', thickness);
        if (icon) surface.append(icon);
        else report('iconName', translate("Иконка отсутствует в каталоге Lucide."));
      } else surface.append(renderLine(box.bounds, string(value('lineDirection')), stroke ?? 'currentColor', thickness,
        string(value('borderPattern')), string(value('startArrow')), string(value('endArrow'))));
    }
    const fills=property('fills');
    if(fills?.type==='fills')renderFills(surface,fills,model,images,report);
    const effects=property('effects');
    if(effects?.type==='effects')renderEffects(wrapper,surface,effects,tokens,theme,report);
    else {
    const backgroundBlur = scalar(effectValue('backgroundBlur'));
    if (finite(backgroundBlur) && backgroundBlur > 0) {
      wrapper.style.borderRadius = surface.style.borderRadius;
      wrapper.style.backdropFilter = `blur(${px(backgroundBlur)})`;
    }
    for (const name of ['shadow', 'innerShadow'] as const) {
      const shadow = effectValue(name);
      if (shadow?.type !== 'shadow') continue;
      const { offsetX, offsetY, blurRadius, spreadRadius, color: rgba } = shadow;
      if (![offsetX, offsetY, blurRadius, spreadRadius].every(Number.isFinite) || !rgba) continue;
      const css = [offsetX, offsetY, blurRadius, spreadRadius].map(px).join(' ') +
        ' rgba(' + [rgba.red, rgba.green, rgba.blue, rgba.alpha / 255].join(', ') + ')';
      if (name === 'innerShadow') surface.style.boxShadow = 'inset ' + css;
      else {
        wrapper.style.borderRadius = surface.style.borderRadius;
        wrapper.style.boxShadow = css;
      }
    }
    // Keep an old inner shadow above the paint stack when only fills were upgraded.
    if(fills?.type==='fills'&&surface.style.boxShadow){
      const overlay=document.createElement('div');overlay.className='visual-fill-layer';overlay.dataset.innerShadow='';
      overlay.setAttribute('aria-hidden','true');overlay.style.boxShadow=surface.style.boxShadow;surface.style.boxShadow='';surface.append(overlay);
    }
    }
    if (node.disclosureOwner && (node.disclosureVisualPart?.role === 'Popup' || node.disclosureVisualPart?.role === 'CalendarPopup')) {
      const kind=node.disclosureOwner.kind;
      surface.setAttribute('role',kind==='Select'||kind==='ComboBox'?'listbox':'dialog');
      surface.setAttribute('aria-label',kind==='Select'||kind==='ComboBox'?'Options':kind==='DatePicker'?'Choose date':kind==='TimePicker'?'Choose time':'Choose color');
      surface.setAttribute('aria-modal','false');
    }
    if (node.disclosureVisualPart?.role === 'PreviewSwatch') {
      const owner = wrapper.closest('[data-disclosure-owner="true"]') as HTMLElement | null;
      const color = node.disclosureOwner?.draftColor ?? owner?.dataset.draftColor;
      if (color && /^#[0-9a-f]{6,8}$/i.test(color)) surface.style.backgroundColor = color;
    }
    if (node.kind !== 'Group') { wrapper.append(surface); for (const item of support) wrapper.append(item); }
    else {
      wrapper.dataset.group = '';
      // A structural wrapper must not intercept clicks in the gaps in Preview.
      if (options.preview) wrapper.style.pointerEvents = 'none';
    }
    parent.append(wrapper);
    // Clip descendants on a square host, independently of the rounded shadow caster.
    const childHost = kind.canContainChildren && (node.kind !== 'Button' || parentsWithContent.has(id)) ? document.createElement('div') : null;
    if (childHost) {
      childHost.className = 'visual-children';
      const overflow = value('overflow');
      const horizontal = overflow === 'ScrollHorizontal' || overflow === 'ScrollBoth';
      const vertical = overflow === 'ScrollVertical' || overflow === 'ScrollBoth';
      // Design intentionally leaves scroll contents exposed and editable; geometry
      // is unchanged. Preview (including server capture) uses native scrolling.
      childHost.style.overflow = overflow === 'Clip' ? 'clip' : 'visible';
      if ((options.preview || options.staticPresentation || node.tabHeaderPanel) && (horizontal || vertical)) {
        const visibility = value('scrollbarVisibility');
        const axisOverflow = visibility === 'Always' ? 'scroll' : 'auto';
        childHost.dataset.scrollContainer = String(overflow);
        if(box.scrollState){
          childHost.dataset.scrollOffsetX=String(box.scrollState.x);
          childHost.dataset.scrollOffsetY=String(box.scrollState.y);
          // Native overflow must include the same trailing padding and negative
          // origin as the server's scroll range, even with positioned children.
          const extent=document.createElement('span');
          extent.dataset.scrollExtent='';
          extent.setAttribute('aria-hidden','true');
          Object.assign(extent.style,{position:'absolute',left:'0',top:'0',
            width:`${box.bounds.width+box.scrollState.maximumX-box.scrollState.minimumX}px`,
            height:`${box.bounds.height+box.scrollState.maximumY-box.scrollState.minimumY}px`,
            visibility:'hidden',pointerEvents:'none'});
          childHost.append(extent);
          if(options.preview)scrollInteractions.set(childHost,{id,options});
        }
        childHost.style.overflowX = horizontal ? axisOverflow : 'hidden';
        childHost.style.overflowY = vertical ? axisOverflow : 'hidden';
        childHost.style.pointerEvents = 'auto';
        childHost.tabIndex = node.templateVisual || !options.preview&&node.designComponentOwnerId ? -1 : 0;
        childHost.setAttribute('aria-label', node.name || 'Scroll container');
        childHost.dataset.scrollbarVisibility = String(visibility ?? 'Auto');
        const origin = origins.get(id);
        if (origin && (origin.x || origin.y)) {
          childHost.dataset.scrollOriginX = String(origin.x);
          childHost.dataset.scrollOriginY = String(origin.y);
          childHost.style.setProperty('--scroll-origin-x', px(origin.x));
          childHost.style.setProperty('--scroll-origin-y', px(origin.y));
        }
      }
      if (options.preview && node.kind === 'Button') {
        // The native button underneath is the only click and keyboard target.
        childHost.inert = true;
        childHost.tabIndex = -1;
        childHost.style.pointerEvents = 'none';
      }
      if (node.templateVisual && !node.tabHeaderPanel) {
        const disclosureHost = disclosureVisuals.has(id) && node.kind !== 'Button';
        childHost.inert = (!numericVisuals.has(id) || !!node.numericPart) && !toggleVisuals.has(id) && !disclosureHost && (options.preview || !buttonVisuals.has(id));
        if (!disclosureHost || !childHost.hasAttribute('data-scroll-container')) childHost.style.pointerEvents = 'none';
      }
      if (node.tabHeaderPanel) {
        childHost.setAttribute('role', 'tablist');
        childHost.setAttribute('aria-orientation', value('layout') === 'Horizontal' ? 'horizontal' : 'vertical');
      }
    }
    if (node.templateVisual) {
      wrapper.dataset.templateVisual = '';
      surface.inert = true;
      surface.style.pointerEvents = 'none';
      if (!node.tabHeaderPanel) wrapper.style.pointerEvents = 'none';
    }
    if (node.numericTemplateOwner) {
      wrapper.dataset.numericTemplateOwner='';
      wrapper.dataset.control='NumericInput';
      surface.style.pointerEvents='none';
    }
    if (node.togglePart && !node.togglePart.native) {
      const p=node.togglePart;
      wrapper.dataset.controlPart='ClickSurface';wrapper.dataset.controlOwner=p.controlId;
      wrapper.dataset.controlKind=p.kind;wrapper.dataset.radioGroup=p.group;
      wrapper.setAttribute('role',p.kind==='RadioButton'?'radio':p.kind==='Switch'?'switch':'checkbox');
      wrapper.setAttribute('aria-label',p.text||nodes.get(p.controlId)?.name||node.name||p.kind);
      wrapper.setAttribute('aria-checked',p.indeterminate?'mixed':String(p.checked));
      wrapper.setAttribute('aria-disabled',String(!p.enabled));
      if(options.preview){
        wrapper.style.pointerEvents='auto';wrapper.tabIndex=p.enabled?0:-1;
        wrapper.style.cursor=p.enabled?'pointer':'default';
        if(staticClip&&!intersects(box))wrapper.inert=true;
        bindInteraction(wrapper,{id:p.controlId,events:[],options,role:'ClickSurface',toggle:true,templateButton:true,stateKey:p.stateKey,disabled:!p.enabled});
      }
    }
    if (node.textInputPart) {
      const p=node.textInputPart;
      if(p.role==='InputEditor'&&isInput(surface))surface.setAttribute('aria-invalid',String(p.invalid));
      wrapper.dataset.controlPart=p.role;wrapper.dataset.controlOwner=p.controlId;
      wrapper.setAttribute('aria-disabled',String(!p.enabled));
      if(options.preview){
        wrapper.style.pointerEvents='auto';
        if(p.role==='InputEditor'&&isInput(surface)){
          surface.inert=staticClip&&!intersects(box);surface.style.pointerEvents='auto';surface.disabled=!p.enabled;
          bindInteraction(surface,{id:p.controlId,events:[1,4],options,role:p.role,templateButton:true,stateKey:p.stateKey,disabled:!p.enabled});
        }else if(p.role==='ClearButton'){
          wrapper.setAttribute('role','button');wrapper.setAttribute('aria-label','Clear');wrapper.tabIndex=p.enabled?0:-1;
          wrapper.style.cursor=p.enabled?'pointer':'default';
          if(staticClip&&!intersects(box))wrapper.inert=true;
          bindInteraction(wrapper,{id:p.controlId,events:[0],options,role:p.role,toggle:true,templateButton:true,stateKey:p.stateKey,disabled:!p.enabled});
        }
      }
    }
    if (node.rangePart) {
      const p=node.rangePart;
      if(p.kind==='ProgressBar'){
        // Native <progress> already exposes its own accessibility role.
        if(!(surface instanceof HTMLProgressElement)){
        wrapper.setAttribute('role','progressbar');wrapper.setAttribute('aria-label',node.name||'Progress');
        wrapper.setAttribute('aria-valuemin',String(p.minimum));wrapper.setAttribute('aria-valuemax',String(p.maximum));
        if(!p.indeterminate)wrapper.setAttribute('aria-valuenow',String(p.value));
        }
      }else{
        wrapper.dataset.controlPart='SliderSurface';wrapper.dataset.controlOwner=p.controlId;
        const native=p.native&&surface instanceof HTMLInputElement;
        const hit=native?surface:wrapper;
        if(!native){wrapper.setAttribute('role','slider');wrapper.setAttribute('aria-label',node.name||'Slider');
          wrapper.setAttribute('aria-valuemin',String(p.minimum));wrapper.setAttribute('aria-valuemax',String(p.maximum));
          wrapper.setAttribute('aria-valuenow',String(p.value));wrapper.setAttribute('aria-orientation',p.orientation.toLowerCase());}
        hit.setAttribute('aria-disabled',String(!p.enabled));hit.setAttribute('aria-invalid',String(p.invalid));
        if(options.preview){
          wrapper.style.pointerEvents='auto';hit.style.pointerEvents='auto';hit.inert=staticClip&&!intersects(box);
          hit.tabIndex=p.enabled?0:-1;if(native&&surface instanceof HTMLInputElement)surface.disabled=!p.enabled;
          else {hit.style.cursor=p.enabled?'pointer':'default';hit.style.touchAction='none';}
          bindRangePart(hit,{part:p,read:()=>demoNumber(demo(options,p.controlId,p.value),p.value),
            draft:next=>options.setDemo?.(p.controlId,next),state:flags=>options.setControlPartState?.(p.stateKey,flags),
            change:next=>{if(options.triggerNumeric)options.triggerNumeric(p.controlId,1,'SliderSurface',next);else options.trigger?.(p.controlId,1);}});
        }
      }
    }
    if (node.numericPart) {
      const part=node.numericPart;
      wrapper.dataset.controlPart=part.role;wrapper.dataset.controlOwner=part.controlId;
      wrapper.setAttribute('aria-disabled',String(!part.enabled));
      if(options.preview){
        wrapper.style.pointerEvents='auto';
        const interaction:NumericInteraction={part,read:()=>demoNumber(demo(options,part.controlId,part.value),part.value),
          change:next=>options.setNumericValue?.(part.controlId,next),
          draft:next=>options.setNumericDraft?.(part.controlId,next),
          state:flags=>options.setControlPartState?.(part.stateKey,flags),
          trigger:(event,role,value)=>{if(options.triggerNumeric)options.triggerNumeric(part.controlId,event,role,value);else options.trigger?.(part.controlId,event===0?1:event);}};
        if(part.role==='ValueEditor'&&surface instanceof HTMLInputElement){
          surface.inert=staticClip&&!intersects(box);surface.style.pointerEvents='auto';surface.disabled=!part.enabled;
          bindNumericPart(surface,interaction);
        }else{
          wrapper.setAttribute('role','button');wrapper.setAttribute('aria-label',part.role);
          wrapper.tabIndex=part.enabled?0:-1;wrapper.style.cursor=part.enabled?'pointer':'default';
          if(staticClip&&!intersects(box))wrapper.inert=true;
          bindNumericPart(wrapper,interaction);
        }
      }
    }
    if (node.disclosurePart) {
      const part=node.disclosurePart;
      wrapper.dataset.controlPart=part.role;wrapper.dataset.controlOwner=part.controlId;
      wrapper.dataset.controlKind=part.kind;wrapper.setAttribute('aria-disabled',String(!part.enabled));
      surface.dataset.partState=part.state;
      if (options.preview && statefulKinds.has(node.kind)) {
        const flags = part.state.split(',').map(flag => flag.trim()).filter(Boolean);
        surface.dataset.runtimeState = 'true';
        surface.dataset.designState = flags.join(' ') || 'Default';
        if (part.invalid) surface.dataset.invalid = 'true';
      }
      wrapper.setAttribute('aria-invalid',String(part.invalid));wrapper.setAttribute('aria-selected',String(part.selected));
      if(options.preview){
        wrapper.style.pointerEvents='auto';wrapper.style.cursor=part.enabled?'pointer':'default';
        surface.inert=staticClip&&!intersects(box);surface.style.pointerEvents='auto';
        if(surface instanceof HTMLInputElement||surface instanceof HTMLButtonElement)surface.disabled=!part.enabled;
        surface.tabIndex=part.enabled?0:-1;
        bindInteraction(surface,{id:part.controlId,events:[],options,templateButton:true,stateKey:part.stateKey,disabled:!part.enabled});
        if(!part.enabled)wrapper.setAttribute('aria-disabled','true');
        if(staticClip&&!intersects(box))wrapper.inert=true;
      }
    }
    if (node.tabHeader) {
      const h=node.tabHeader;
      wrapper.id='tab-'+screen+'-'+id;
      wrapper.setAttribute('role','tab');wrapper.setAttribute('aria-label',h.title);
      if(h.selected)wrapper.setAttribute('aria-controls','tabpanel-'+screen+'-'+h.tabId);
      wrapper.setAttribute('aria-selected',String(h.selected));wrapper.setAttribute('aria-disabled',String(!h.enabled));
      wrapper.tabIndex=(h.enabled||!options.preview)&&h.selected?0:-1;wrapper.style.pointerEvents='auto';wrapper.style.cursor=h.enabled||!options.preview?'pointer':'default';
      bindTab(wrapper,{header:h,design:!options.preview,select:options.setTab,state:options.setTabState});
    }
    const activeHeader = activeTabHeaders.get(id);
    if(activeHeader?.tabHeader?.controlId===node.parentId && activeHeader){wrapper.id='tabpanel-'+screen+'-'+id;wrapper.setAttribute('role','tabpanel');wrapper.setAttribute('aria-labelledby','tab-'+screen+'-'+activeHeader.id);}
    if (childHost) wrapper.append(childHost);
    if (box.splitterBounds) {
      const rect = box.splitterBounds, splitHorizontal = value('splitOrientation') !== 'Vertical';
      const handle = document.createElement('div'), paint = document.createElement('div');
      handle.className = 'visual-splitter';
      handle.dataset.splitter = id;
      const hitWidth = splitHorizontal ? Math.max(8, rect.width) : rect.width;
      const hitHeight = splitHorizontal ? rect.height : Math.max(8, rect.height);
      Object.assign(handle.style, {position:'absolute', left:px(rect.x-(hitWidth-rect.width)/2),
        top:px(rect.y-(hitHeight-rect.height)/2), width:px(hitWidth),height:px(hitHeight),
        zIndex:'1',pointerEvents:'auto',touchAction:'none',cursor:splitHorizontal?'ew-resize':'ns-resize'});
      Object.assign(paint.style, {position:'absolute',left:px((hitWidth-rect.width)/2),top:px((hitHeight-rect.height)/2),
        width:px(rect.width),height:px(rect.height),pointerEvents:'none'});
      const raw = property('splitterColor'), rgba = raw && color(raw, tokens, theme);
      if (rgba) paint.style.backgroundColor = rgba;
      else report('splitterColor',translate("Не удалось разрешить цвет разделителя."));
      handle.append(paint);
      handle.setAttribute('role','separator');
      handle.setAttribute('aria-label',node.name ? node.name+' splitter' : 'Splitter');
      handle.setAttribute('aria-orientation',splitHorizontal?'vertical':'horizontal');
      handle.setAttribute('aria-valuemin',String((box.splitMinimumRatio??0)*100));
      handle.setAttribute('aria-valuemax',String((box.splitMaximumRatio??1)*100));
      handle.setAttribute('aria-valuenow',String((box.splitActualRatio??0.5)*100));
      if (node.templateVisual || !options.preview&&node.designComponentOwnerId) {handle.inert=true;handle.style.pointerEvents='none';}
      if (options.preview && !node.templateVisual && options.setSplit) {
        handle.tabIndex=0;
        const change=options.setSplit;
        const stored=value('splitRatio');
        bindPreviewSplitter(handle,{box,horizontal:splitHorizontal,savedRatio:finite(stored)?stored:0.5,change:ratio=>change(id,ratio),commit:ratio=>options.commitSplit?.(id,ratio)});
      }
      wrapper.append(handle);
    }
    if(!options.preview&&node.designOccurrence){
      // Do not disable authored visuals or change their opacity. Only block input.
      wrapper.tabIndex=-1;
      for(const child of wrapper.querySelectorAll<HTMLElement>('input,button,select,textarea,[tabindex],[data-splitter]'))child.tabIndex=-1;
    }
    if(!options.preview&&node.designComponentOwnerId){
      // A component is painted as a whole and receives selection on its wrapper.
      // Keep the child host live for real authored slot children; only this
      // occurrence's native controls and generated interaction surfaces are inert.
      wrapper.style.pointerEvents='auto';
      wrapper.tabIndex=-1;
      surface.inert=true;
      surface.tabIndex=-1;
      surface.style.pointerEvents='none';
      if(childHost){childHost.inert=false;childHost.tabIndex=-1;childHost.style.pointerEvents='none';}
      for(const element of wrapper.querySelectorAll<HTMLElement>('input,button,select,textarea,[tabindex],[data-control-part],[data-splitter]')){
        if(element===childHost)continue;
        element.inert=true;element.tabIndex=-1;element.style.pointerEvents='none';
      }
    }
    elements.set(id, childHost ?? wrapper);
  }
  return { root, images };
}

export function createDesignScreenTemplate(model: RenderModel, root: DocumentFragment) {
  if (root.querySelectorAll('*').length > 5000) return;
  // Capture before the editor applies selection, image URLs and local geometry.
  const template = document.importNode(root, true);
  const selectedIndices = Array.from(root.querySelectorAll('select'), select => select.selectedIndex);
  return (selectTab: RenderOptions['setTab']) => {
    const drawing = document.importNode(template, true);
    // DOM cloning does not preserve the current selection of a native select.
    for (const [index, select] of drawing.querySelectorAll('select').entries()) {
      select.selectedIndex = selectedIndices[index] ?? -1;
    }
    for (const tab of drawing.querySelectorAll<HTMLElement>('[role="tab"][data-visual-node]')) {
      const header = model.nodes.get(tab.dataset.visualNode ?? '')?.tabHeader;
      if (header) bindTab(tab, { header, design: true, select: selectTab });
    }
    return drawing;
  };
}

// Patch a Design view by stable node IDs. The renderer remains the source of
// appearance and layout; only the DOM reconciliation is incremental.
export function reconcileScreen(host: HTMLElement, next: DocumentFragment | HTMLElement) {
  const existing = new Map([...host.querySelectorAll<HTMLElement>('[data-visual-node]')]
    .map(node => [node.dataset.visualNode, node] as const));

  function attributes(current: HTMLElement, target: HTMLElement, preserve = new Set<string>()) {
    // CSP permits individual CSSOM changes, but rejects setAttribute('style', ...).
    // A remote document revision must update the existing wrapper's geometry.
    for (const attribute of [...current.attributes]) {
      if (attribute.name === 'style') continue;
      if (!preserve.has(attribute.name) && !target.hasAttribute(attribute.name))
        current.removeAttribute(attribute.name);
    }
    for (const attribute of target.attributes) {
      if (attribute.name === 'style') continue;
      if (!preserve.has(attribute.name) && current.getAttribute(attribute.name) !== attribute.value)
        current.setAttribute(attribute.name, attribute.value);
    }
    for (const property of [...current.style]) {
      if (!target.style.getPropertyValue(property)) current.style.removeProperty(property);
    }
    for (const property of target.style) {
      const value = target.style.getPropertyValue(property);
      const priority = target.style.getPropertyPriority(property);
      if (current.style.getPropertyValue(property) !== value ||
          current.style.getPropertyPriority(property) !== priority)
        current.style.setProperty(property, value, priority);
    }
  }

  // Read every native offset before any ancestor is changed. Moving an ancestor
  // or temporarily shrinking its extent can reset descendant scroll positions.
  const scrollPositions = new Map([...host.querySelectorAll<HTMLElement>('[data-scroll-container]')].map(el =>
    [el, {left: el.scrollLeft - scrollOrigin(el, 'X'), top: el.scrollTop - scrollOrigin(el, 'Y')}] as const));
  const restoreScroll: {host:HTMLElement;left:number;top:number}[] = [];

  function update(current: HTMLElement, target: HTMLElement) {
    if (interactions.has(target) || interactions.has(current)) bindInteraction(current, interactions.get(target));
    bindTab(current,tabInteraction(target));
    bindNumericPart(current,numericPartInteraction(target));
    bindRangePart(current,rangeInteraction(target));
    attributes(current, target, new Set(['data-selected', 'data-canvas-editable', 'data-editor-locked']));
    const before = current.querySelector<HTMLElement>(':scope > .visual-surface');
    const after = target.querySelector<HTMLElement>(':scope > .visual-surface');
    if (!before || !after || before.tagName !== after.tagName) {
      if (before && after) before.replaceWith(after);
      else if (before) before.remove();
      else if (after) current.prepend(after);
    } else {
      if (interactions.has(after)) bindInteraction(before, interactions.get(after));
      const disclosure=disclosureInteractions.get(after);
      if(disclosure)disclosureInteractions.set(before,disclosure);
      else disclosureInteractions.delete(before);
      bindNumericPart(before,numericPartInteraction(after));
      bindRangePart(before,rangeInteraction(after));
      const hadPaintStack=before.hasAttribute('data-fill-stack');
      const hadRichText=before.hasAttribute('data-rich-text');
      const assetChanged = before.dataset.assetId !== after.dataset.assetId;
      attributes(before, after, before.tagName === 'IMG' ? new Set(['src', 'data-loaded-asset']) : new Set());
      if (assetChanged && before.tagName === 'IMG') {
        before.removeAttribute('src');
        delete before.dataset.loadedAsset;
      }
      if (isInput(before) && isInput(after)) {
        if (before.value !== after.value && !rangeInteraction(before)?.dragging) before.value = after.value;
      } else if (hadPaintStack||after.hasAttribute('data-fill-stack')) {
        const oldLayers=new Map([...before.children].filter((x):x is HTMLElement=>x instanceof HTMLElement&&x.dataset.fillLayer!==undefined).map(x=>[x.dataset.fillLayer,x]));
        const children=[...after.children].map(element=>{
          if(!(element instanceof HTMLElement))return element;
          const previous=oldLayers.get(element.dataset.fillLayer);
          if(previous instanceof HTMLImageElement&&element instanceof HTMLImageElement&&previous.dataset.assetId===element.dataset.assetId){
            attributes(previous,element,new Set(['src','data-loaded-asset']));return previous;
          }
          return element;
        });
        before.replaceChildren(...children);
      } else if(hadRichText||after.hasAttribute('data-rich-text')){
        before.replaceChildren(...after.childNodes);
      } else if (after.firstElementChild instanceof SVGElement || before.firstElementChild instanceof SVGElement) {
        if (!before.firstElementChild?.isEqualNode(after.firstElementChild)) before.replaceChildren(...after.childNodes);
      } else if (before.tagName !== 'IMG' && before.textContent !== after.textContent)
        before.textContent = after.textContent;
    }
    const oldSplitter = current.querySelector<HTMLElement>(':scope > .visual-splitter');
    const newSplitter = target.querySelector<HTMLElement>(':scope > .visual-splitter');
    if (oldSplitter && newSplitter) {
      attributes(oldSplitter,newSplitter);
      const oldPaint=oldSplitter.firstElementChild, newPaint=newSplitter.firstElementChild;
      if(oldPaint instanceof HTMLElement && newPaint instanceof HTMLElement) attributes(oldPaint,newPaint);
      bindPreviewSplitter(oldSplitter,previewSplitterInteraction(newSplitter));
    } else if (oldSplitter) oldSplitter.remove();
    else if (newSplitter) current.append(newSplitter);
    const beforeChildren = current.querySelector<HTMLElement>(':scope > .visual-children');
    const afterChildren = target.querySelector<HTMLElement>(':scope > .visual-children');
    if (beforeChildren && afterChildren) {
      const wasScrolling = beforeChildren.hasAttribute('data-scroll-container');
      const saved = scrollPositions.get(beforeChildren);
      const left = saved?.left ?? beforeChildren.scrollLeft - scrollOrigin(beforeChildren, 'X');
      const top = saved?.top ?? beforeChildren.scrollTop - scrollOrigin(beforeChildren, 'Y');
      const desiredLeft=scrollOffset(beforeChildren,'X')===scrollOffset(afterChildren,'X')?left:scrollOffset(afterChildren,'X');
      const desiredTop=scrollOffset(beforeChildren,'Y')===scrollOffset(afterChildren,'Y')?top:scrollOffset(afterChildren,'Y');
      const scrollInteraction=scrollInteractions.get(afterChildren);
      if(scrollInteraction)scrollInteractions.set(beforeChildren,scrollInteraction);else scrollInteractions.delete(beforeChildren);
      attributes(beforeChildren, afterChildren);
      const oldExtent=beforeChildren.querySelector<HTMLElement>(':scope > [data-scroll-extent]');
      const extent=afterChildren.querySelector<HTMLElement>(':scope > [data-scroll-extent]');
      if(oldExtent && extent) attributes(oldExtent,extent);
      else if(oldExtent) oldExtent.remove();
      else if(extent) beforeChildren.prepend(extent.cloneNode(true));
      children(beforeChildren, afterChildren);
      if (afterChildren.hasAttribute('data-scroll-container') && wasScrolling) {
        restoreScroll.push({host:beforeChildren,
          left:afterChildren.dataset.scrollContainer === 'ScrollVertical' ? 0 : desiredLeft + scrollOrigin(beforeChildren, 'X'),
          top:afterChildren.dataset.scrollContainer === 'ScrollHorizontal' ? 0 : desiredTop + scrollOrigin(beforeChildren, 'Y')});
      } else if (!wasScrolling || !afterChildren.hasAttribute('data-scroll-container')) {
        initializedScrollHosts.delete(beforeChildren);
      }
    } else if (afterChildren) current.append(afterChildren);
    else if (beforeChildren) beforeChildren.remove();
    else children(current, target);
  }

  function children(parent: HTMLElement, template: HTMLElement | DocumentFragment) {
    const wanted = [...template.children].filter((child): child is HTMLElement => child instanceof HTMLElement && child.hasAttribute('data-visual-node'));
    const ids = new Set(wanted.map(child => child.dataset.visualNode));
    let nextSibling = parent.querySelector(':scope > .canvas-resize-handle');
    for (let index = wanted.length - 1; index >= 0; index--) {
      const fresh = wanted[index];
      if (!fresh) continue;
      const id = fresh.dataset.visualNode;
      let node = existing.get(id);
      // Composite native controls with render-local closures still require replacement.
      // Controls bound through the current interaction context can be patched in place:
      // Hover/Pressed must not detach a pointer target, focused editor or captured slider.
      const stableNumericTemplate = node?.hasAttribute('data-numeric-template-owner') &&
        fresh.hasAttribute('data-numeric-template-owner');
      const stableDisclosure = node?.dataset.controlPart === fresh.dataset.controlPart &&
        node?.dataset.disclosureKind === fresh.dataset.disclosureKind &&
        node?.dataset.controlOwner === fresh.dataset.controlOwner &&
        fresh.hasAttribute('data-control-owner');
      const stableNativeControl = node?.dataset.control === fresh.dataset.control &&
        ['Checkbox','RadioButton','Switch','Slider','ProgressBar'].includes(fresh.dataset.control ?? '');
      if (node && node.dataset.semanticRole === fresh.dataset.semanticRole &&
          (stableNumericTemplate || stableDisclosure || stableNativeControl || !customInteractiveKinds.has(fresh.dataset.control ?? ''))) update(node, fresh);
      else if (node) {
        const active = document.activeElement;
        const focusables = [...node.querySelectorAll<HTMLElement>('button,input,select,textarea,[tabindex]')];
        const focusIndex = active instanceof HTMLElement ? focusables.indexOf(active) : -1;
        node.replaceWith(fresh);
        node = fresh;
        existing.set(id, node);
        if (focusIndex >= 0)
          [...node.querySelectorAll<HTMLElement>('button,input,select,textarea,[tabindex]')][focusIndex]?.focus();
      } else {
        node = fresh;
        existing.set(id, node);
      }
      if (node.parentNode !== parent || node.nextElementSibling !== nextSibling)
        parent.insertBefore(node, nextSibling);
      nextSibling = node;
    }
    for (const child of [...parent.children]) {
      if (child instanceof HTMLElement && child.hasAttribute('data-visual-node') && !ids.has(child.dataset.visualNode)) child.remove();
    }
  }

  children(host, next);
  // Restore after the entire tree is attached, outer hosts before inner hosts.
  for (const entry of restoreScroll.reverse()) {
    if (entry.host.scrollLeft !== entry.left) entry.host.scrollLeft = entry.left;
    if (entry.host.scrollTop !== entry.top) entry.host.scrollTop = entry.top;
  }
}
