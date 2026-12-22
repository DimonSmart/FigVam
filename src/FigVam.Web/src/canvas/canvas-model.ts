import type { NodePropertyValue, PropertyDefinition, Theme, TokenMap } from '../core/tokens/token-model';

export interface Bounds { x: number; y: number; width: number; height: number }
export interface LayoutBox { viewportBounds?:Bounds; viewportClip?:Bounds|null; scrollState?:{x:number;y:number;minimumX:number;maximumX:number;minimumY:number;maximumY:number}; stickyOffsetX?:number; stickyOffsetY?:number; bounds: Bounds; clip?: Bounds | null; originX?: number | null; originY?: number | null; gridColumnBounds?: Bounds[]; gridRowBounds?: Bounds[]; gridColumnFillResize?: number[]; gridRowFillResize?: number[]; gridColumn?: number; gridRow?: number; splitterBounds?: Bounds; splitActualRatio?: number; splitAvailableLength?: number; splitMinimumRatio?: number; splitMaximumRatio?: number }
export type NodeProperties = Record<string, NodePropertyValue | undefined>;
export type PropertyDefinitions = Record<string, PropertyDefinition | undefined>;
export interface TabHeader {controlId:string;tabId:string;title:string;enabled:boolean;selected:boolean;vertical:boolean}
export type CanvasTabs = import('../api/schema.generated').components['schemas']['TabControlDefinition'];
export interface NumericPart {controlId:string;role:string;stateKey:string;value:number;minimum:number;maximum:number;step:number;placeholder:string;enabled:boolean;invalid:boolean;canIncrement:boolean;canDecrement:boolean}
export type ControlTemplateConfiguration = import('../api/schema.generated').components['schemas']['ControlTemplateConfiguration'];
export interface TogglePart {controlId:string;kind:string;text:string;group:string;checked:boolean;indeterminate:boolean;allowIndeterminate:boolean;enabled:boolean;invalid:boolean;stateKey:string;state:number;native:boolean}
export interface TextInputPart {controlId:string;role:string;value:string;placeholder:string;hasValue:boolean;enabled:boolean;invalid:boolean;multiline:boolean;isPassword:boolean;stateKey:string;state:number;native:boolean}
export interface RangePart {controlId:string;kind:string;value:number;minimum:number;maximum:number;step:number;normalizedValue:number;orientation:string;enabled:boolean;invalid:boolean;indeterminate:boolean;stateKey:string;state:number;native:boolean;referenceId?:string;thumbId?:string}
export interface DisclosureOption { id: string; label: string }
export interface DisclosureOwner {
  controlId: string; kind: string; value: string; displayValue: string; placeholder: string;
  hasValue: boolean; enabled: boolean; invalid: boolean; expanded: boolean; query: string | null; activeKey: string | null;
  allowEmpty: boolean; allowCustom: boolean; minimumDate: string; maximumDate: string; weekStartsOn: string;
  month: number; year: number; today: string; selectedDate: string; activeDate: string;
  minimumTime: string; maximumTime: string; minuteStep: number; hourCycle: string; hour: number; minute: number;
  draftTime: string; showAlpha: boolean; draftColor: string; hue: number; alpha: number;
  options: DisclosureOption[]; swatches: string[];
}
export interface DisclosurePart {
  controlId: string; kind: string; role: string; key: string | null; value: string; label: string;
  enabled: boolean; selected: boolean; active: boolean; invalid: boolean; state: string; stateKey: string; native?: boolean;
}
export interface DisclosureVisualPart { controlId: string; kind: string; role: string; stateKey: string }

export interface DesignCollectionInfo {datasetId:string;datasetName:string;templateNodeId:string;sourceCount:number;visibleCount:number;displayedCount:number}
export interface DesignCollectionOccurrence {repeaterId:string;templateNodeId:string;sourceNodeId:string;itemKey:string|null;occurrenceId:string}
export interface CanvasNode { designComponentOwnerId?:string; authoredParentId?:string; designCollection?:DesignCollectionInfo; designOccurrence?:DesignCollectionOccurrence; repeater?:import('../api/schema.generated').components['schemas']['NodeRepeater']; disclosureOwner?:DisclosureOwner|null;disclosurePart?:DisclosurePart|null;disclosureVisualPart?:DisclosureVisualPart|null;rangePart?:RangePart;textInputPart?:TextInputPart;togglePart?:TogglePart;buttonState?:number;buttonUsesNativeState?:boolean;numericPart?:NumericPart;numericTemplateOwner?:boolean;controlTemplate?:ControlTemplateConfiguration; tabHeader?:TabHeader;tabControl?:CanvasTabs;templateVisual?:boolean;tabHeaderPanel?:boolean; id: string; parentId: string; kind: string; name?: string; childCount?:number; canContainChildren?:boolean; properties: NodeProperties }
/** Render-only descendants of an authored component instance, never editable layers. */
export function isComponentVisual(node:{id:string;designComponentOwnerId?:string}|undefined):boolean {
  return !!node?.designComponentOwnerId&&node.designComponentOwnerId!==node.id;
}
export function authoredParent(node:CanvasNode):string{return node.authoredParentId??node.parentId;}
export interface CanvasKind { properties: PropertyDefinitions; semanticRole: string; canContainChildren: boolean; previewEvents: number[] }
export interface CanvasModel {
  screen: string; revision: number; theme?: Theme; nodes: ReadonlyMap<string, CanvasNode>; orderedNodes: CanvasNode[];
  kinds: ReadonlyMap<string, CanvasKind>; boxes: ReadonlyMap<string, LayoutBox>; tokens: TokenMap;
}
