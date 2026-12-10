import type { NodePropertyValue, PropertyDefinition, Theme, TokenMap } from '../core/tokens/token-model';

export interface Bounds { x: number; y: number; width: number; height: number }
export interface LayoutBox { bounds: Bounds; clip?: Bounds | null; originX?: number | null; originY?: number | null; gridColumnBounds?: Bounds[]; gridRowBounds?: Bounds[]; gridColumnFillResize?: number[]; gridRowFillResize?: number[]; gridColumn?: number; gridRow?: number; splitterBounds?: Bounds; splitActualRatio?: number; splitAvailableLength?: number; splitMinimumRatio?: number; splitMaximumRatio?: number }
export type NodeProperties = Record<string, NodePropertyValue | undefined>;
export type PropertyDefinitions = Record<string, PropertyDefinition | undefined>;
export interface TabHeader {controlId:string;tabId:string;title:string;enabled:boolean;selected:boolean;vertical:boolean}
export type CanvasTabs = import('../api/schema.generated').components['schemas']['TabControlDefinition'];
export interface NumericPart {controlId:string;role:string;stateKey:string;value:number;minimum:number;maximum:number;step:number;placeholder:string;enabled:boolean;invalid:boolean;canIncrement:boolean;canDecrement:boolean}
export type ControlTemplateConfiguration = import('../api/schema.generated').components['schemas']['ControlTemplateConfiguration'];
export interface TogglePart {controlId:string;kind:string;text:string;group:string;checked:boolean;indeterminate:boolean;allowIndeterminate:boolean;enabled:boolean;invalid:boolean;stateKey:string;state:number;native:boolean}
export interface TextInputPart {controlId:string;role:string;value:string;placeholder:string;hasValue:boolean;enabled:boolean;invalid:boolean;multiline:boolean;isPassword:boolean;stateKey:string;state:number;native:boolean}
export interface RangePart {controlId:string;kind:string;value:number;minimum:number;maximum:number;step:number;normalizedValue:number;orientation:string;enabled:boolean;invalid:boolean;indeterminate:boolean;stateKey:string;state:number;native:boolean;referenceId?:string;thumbId?:string}
export interface CanvasNode { rangePart?:RangePart;textInputPart?:TextInputPart;togglePart?:TogglePart;buttonState?:number;buttonUsesNativeState?:boolean;numericPart?:NumericPart;numericTemplateOwner?:boolean;controlTemplate?:ControlTemplateConfiguration; tabHeader?:TabHeader;tabControl?:CanvasTabs;templateVisual?:boolean;tabHeaderPanel?:boolean; id: string; parentId: string; kind: string; name?: string; childCount?:number; canContainChildren?:boolean; properties: NodeProperties }
export interface CanvasKind { properties: PropertyDefinitions; semanticRole: string; canContainChildren: boolean; previewEvents: number[] }
export interface CanvasModel {
  screen: string; revision: number; theme?: Theme; nodes: ReadonlyMap<string, CanvasNode>; orderedNodes: CanvasNode[];
  kinds: ReadonlyMap<string, CanvasKind>; boxes: ReadonlyMap<string, LayoutBox>; tokens: TokenMap;
}
