import type { DrawingModel } from './screen-model-reader';
import type { Context } from './screen-context';
import type { CanvasNode, NodeProperties } from './canvas-model';
import type { ResolvableValue } from '../core/tokens/token-model';
import { resolvePropertyToken } from '../core/tokens/token-resolution';
import { anchor } from './parent-constraints';

function scalar(value:ResolvableValue|null|undefined):unknown{return value&&'value' in value?value.value:undefined;}

export function isolateDrawing(model:DrawingModel,rootId:string|null|undefined):DrawingModel{
  if(!rootId)return model;
  const ids=new Set<string>();
  for(const node of model.orderedNodes){
    if(node.id===rootId||ids.has(node.parentId))ids.add(node.id);
  }
  const orderedNodes=model.orderedNodes.filter(n=>ids.has(n.id)).map(n=>n.id===rootId?{...n,parentId:model.screen}:n);
  const nodes=new Map(orderedNodes.map(n=>[n.id,{...model.nodes.get(n.id)!,parentId:n.parentId}]));
  return {...model,orderedNodes,nodes};
}


export function createDesignPropertyPreview() {
  const propertyPreviews = new Map<string, Map<string, NodeProperties>>();
  const previewKey = (documentId:string|null, screen:string, variantId:string|null|undefined) => JSON.stringify([documentId, screen, variantId ?? null]);
  const visualProperties = new Set(['fills','effects','visible', 'opacity', 'layerBlur', 'backgroundBlur', 'blendMode', 'innerShadow', 'focalX', 'focalY', 'tintColor', 'text', 'textColor', 'textAlignment', 'fontSize', 'fontFamily', 'fontFallback', 'fontWeight', 'fontStyle','underline','strikethrough', 'lineHeight', 'letterSpacing', 'wrap', 'breakLongWords', 'textDirection', 'digitWidth', 'maxLines', 'textOverflow', 'enabled', 'placeholder', 'value', 'multiline', 'inputType', 'backgroundColor', 'borderColor', 'borderWidth', 'cornerRadius', 'shadow', 'altText', 'fit', 'overflow', 'scrollbarVisibility', 'rotation', 'transformScale', 'iconName', 'strokeColor', 'strokeWidth', 'lineDirection', 'startArrow', 'endArrow', 'borderPattern', 'imageClip', 'pathData', 'pathStrokeAlignment', 'linearGradient', 'borderTopWidth','borderTopColor','borderRightWidth','borderRightColor','borderBottomWidth','borderBottomColor','borderLeftWidth','borderLeftColor','radiusTopLeft', 'radiusTopRight', 'radiusBottomRight', 'radiusBottomLeft',
    'checked', 'allowIndeterminate', 'indeterminate', 'group', 'options', 'allowEmpty', 'allowCustom', 'minimum', 'maximum', 'step',
    'orientation', 'trackColor', 'activeColor', 'invalid', 'designState', 'hoverBackgroundColor', 'pressedBackgroundColor', 'hoverTextColor', 'pressedTextColor', 'focusTextColor',
    'invalidBorderColor', 'showAlpha', 'minimumDate', 'maximumDate', 'dateFormat', 'weekStartsOn', 'minimumTime', 'maximumTime', 'minuteStep', 'hourCycle', 'swatches']);

  function projected(model:DrawingModel, context:Context|null):DrawingModel {
    if (!context || !model) return model;
    const edits = propertyPreviews.get(previewKey(context.documentId, model.screen, context.variantId));
    if (!edits?.size) return model;
    const nodes = new Map(model.nodes), boxes = new Map(model.boxes), overrides = new Map(model.overrides);
    for (const [id, properties] of edits) {
      const node = nodes.get(id), box = boxes.get(id);
      if (!node || !box) continue;
      const definitions = model.kinds.get(node.kind)?.properties ?? {};
      const appearance:NodeProperties = Object.fromEntries(Object.entries(properties).filter(([name]) => visualProperties.has(name)));
      if(properties.rotation)appearance.rotationOrigin={type:'enum',value:'Center'};
      nodes.set(id, { ...node, properties: { ...node.properties, ...appearance } });
      overrides.set(id, { ...overrides.get(id), ...appearance });
      const parent = nodes.get(node.parentId);
      const parentLayout = parent && scalar(parent.properties.layout ?? model.kinds.get(parent.kind)?.properties.layout?.defaultValue);
      // Do not approximate stack/auto-sizing or container geometry: server layout is authoritative.
      const autoSized=(item:CanvasNode)=>['widthMode','heightMode'].some(name=>{
        const mode=scalar(item.properties[name]??model.kinds.get(item.kind)?.properties[name]?.defaultValue);
        return mode==='Content'||mode==='Fill';
      });
      if (anchor(model,node,true)!=='Start'||anchor(model,node,false)!=='Start'||autoSized(node) || (parent && (parent.kind === 'Group' || parentLayout !== 'Free' || autoSized(parent))) || model.kinds.get(node.kind)?.canContainChildren || !boxes.has(node.parentId)) continue;
      const parentBounds = boxes.get(node.parentId)?.bounds, bounds = { ...box.bounds };
      if(!parentBounds)continue;
      for (const name of ['x', 'y', 'width', 'height'] as const) {
        const raw = properties[name];
        if (!raw) continue;
        if ((name === 'width' || name === 'height') && scalar(node.properties[name + 'Mode'] ?? definitions[name + 'Mode']?.defaultValue) !== 'Fixed') continue;
        const value = raw.type === 'token' ? resolvePropertyToken(raw, model.tokens, model.theme, definitions[name]??{}).value : raw;
        const n=scalar(value);
        if (typeof n==='number'&&Number.isFinite(n)) bounds[name] = n + (name === 'x' || name === 'y' ? parentBounds[name] : 0);
      }
      boxes.set(id, { ...box, bounds });
    }
    return { ...model, nodes, boxes, overrides };
  }

  function set(target: {documentId:string|null;screen:string;variantId?:string|null;nodeId:string}, properties: NodeProperties) {
    const key = previewKey(target.documentId, target.screen, target.variantId);
    if (!propertyPreviews.has(key)) propertyPreviews.set(key, new Map());
    const edits = propertyPreviews.get(key);
    if(!edits)return;
    if (Object.keys(properties).length) edits.set(target.nodeId, properties);
    else edits.delete(target.nodeId);
    if (!edits.size) propertyPreviews.delete(key);
  }
  return { projected, set, clear: () => propertyPreviews.clear() };
}
