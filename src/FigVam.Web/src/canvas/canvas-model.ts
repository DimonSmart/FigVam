import type { NodePropertyValue, PropertyDefinition, Theme, TokenMap } from '../core/tokens/token-model';

export interface Bounds { x: number; y: number; width: number; height: number }
export interface LayoutBox { bounds: Bounds; clip?: Bounds | null; originX?: number | null; originY?: number | null; gridColumnBounds?: Bounds[]; gridRowBounds?: Bounds[]; gridColumnFillResize?: number[]; gridRowFillResize?: number[]; gridColumn?: number; gridRow?: number; splitterBounds?: Bounds; splitActualRatio?: number; splitAvailableLength?: number; splitMinimumRatio?: number; splitMaximumRatio?: number }
export type NodeProperties = Record<string, NodePropertyValue | undefined>;
export type PropertyDefinitions = Record<string, PropertyDefinition | undefined>;
export interface TabHeader {controlId:string;tabId:string;title:string;enabled:boolean;selected:boolean;vertical:boolean}
export interface CanvasTabs {tabs:{contentNodeId:string;title:string;enabled:boolean}[];defaultTabId:string|null}
export interface CanvasNode { tabHeader?:TabHeader;tabControl?:CanvasTabs;templateVisual?:boolean;tabHeaderPanel?:boolean; id: string; parentId: string; kind: string; name?: string; childCount?:number; canContainChildren?:boolean; properties: NodeProperties }
export interface CanvasKind { properties: PropertyDefinitions; semanticRole: string; canContainChildren: boolean; previewEvents: number[] }
export interface CanvasModel {
  screen: string; revision: number; theme?: Theme; nodes: ReadonlyMap<string, CanvasNode>; orderedNodes: CanvasNode[];
  kinds: ReadonlyMap<string, CanvasKind>; boxes: ReadonlyMap<string, LayoutBox>; tokens: TokenMap;
}
