// JSON discriminators mirror the server contracts in DesignTokens.cs and NodeProperties.cs.
export const tokenTypes = ['Color', 'Spacing', 'Typography', 'Geometry', 'Dimension', 'Number', 'FontFamily', 'FontWeight', 'Shadow', 'Fill'] as const;
export const tokenCategories = ['Spacing', 'FontSize', 'Radius', 'BorderWidth', 'Size', 'LineHeight', 'Opacity', 'LetterSpacing'] as const;
export type TokenType = typeof tokenTypes[number];
export type TokenCategory = typeof tokenCategories[number];
export type Theme = 'Light' | 'Dark';
export type ColorChannels = { red: number; green: number; blue: number; alpha: number };
export type ColorValue = { type: 'color' } & ColorChannels;
export interface TypographyValue {
  type: 'typography';
  fontFamily: string;
  fontSize: number;
  fontWeight: number;
  lineHeight: number;
  letterSpacing?: number;
}
export const typographyFields = ['fontFamily','fontSize','fontWeight','lineHeight','letterSpacing'] as const;
export type TypographyField = typeof typographyFields[number];
export const isTypographyField=(field:string):field is TypographyField=>typographyFields.includes(field as TypographyField);
export type TypographyFieldsValue = { type: 'typographyFields' } & Partial<Record<TypographyField, TokenExpression>>;
export interface ShadowValue {
  type: 'shadow';
  offsetX: number;
  offsetY: number;
  blurRadius: number;
  spreadRadius: number;
  color: ColorChannels;
}
export type ShadowFieldsValue = Omit<ShadowValue, "type" | "color"> & {type:"shadowFields";color:TokenExpression};
export type TokenValue = FillValue | ColorValue | TypographyValue | TypographyFieldsValue | ShadowValue | ShadowFieldsValue
  | { type: 'spacing' | 'dimension' | 'number' | 'fontWeight'; value: number }
  | { type: 'geometry'; radius: number }
  | { type: 'fontFamily'; value: string };
export type TokenExpression = { expression: 'literal'; value: TokenValue }
  | { expression: 'alias'; tokenId: string };
export interface DesignToken {
  id: string;
  name: string;
  type: TokenType | number;
  category?: TokenCategory | number | null;
  values?: Partial<Record<Theme, TokenExpression>>;
}
export type TokenReference = { type: 'token'; tokenId: string };
export interface GradientStop { position: number; color?: ColorChannels | null; tokenId?: string | null }
export interface LinearGradientValue { type: 'linearGradient'; angle: number; stops: GradientStop[] }
export type FillPaint =
  | {kind:'solid';color?:ColorChannels|null;colorTokenId?:string|null}
  | {kind:'linear';angle:number;stops:GradientStop[]}
  | {kind:'radial';centerX:number;centerY:number;stops:GradientStop[]}
  | {kind:'image';assetId:string;fit:'Cover'|'Contain'|'Stretch';focalX:number;focalY:number};
export interface FillValue {type:'fill';paint:FillPaint}
export interface FillLayer {id:string;enabled:boolean;paint?:FillPaint|null;tokenId?:string|null}
export interface FillsValue {type:'fills';layers:FillLayer[]}
export type AppearanceEffect =
  | {kind:'shadow';inner:boolean;shadow?:ShadowValue|null;tokenId?:string|null}
  | {kind:'blur';background:boolean;radius?:number|null;tokenId?:string|null};
export interface EffectLayer {id:string;enabled:boolean;effect:AppearanceEffect}
export interface EffectsValue {type:'effects';layers:EffectLayer[]}
export interface PathPoint {x:number;y:number}
export interface PathAnchor extends PathPoint {incoming?:PathPoint|null;outgoing?:PathPoint|null;smooth?:boolean}
export interface PathValue {type:'path';closed:boolean;points:PathAnchor[]}
export interface RichTextRun {text:string;bold?:boolean|null;italic?:boolean|null;underline?:boolean|null;fontSize?:number|null;color?:string|null;colorTokenId?:string|null}
export interface RichTextValue {type:"richText";runs:RichTextRun[]}
export type NodePropertyValue = RichTextValue | FillsValue | EffectsValue | TokenReference | ColorValue | ShadowValue | LinearGradientValue | PathValue
  | { type: 'string' | 'enum'; value: string }
  | { type: 'number'; value: number }
  | { type: 'boolean'; value: boolean }
  | { type: 'asset'; assetId: string }
  | { type: 'style'; styleId: string }
  | { type: 'typography'; value: TokenValue };
export type ResolvableValue = TokenValue | NodePropertyValue;
export type TokenMap = ReadonlyMap<string, DesignToken>;
export interface PropertyDefinition {
  type?: string;
  dataBindingExpectedTypes?: number[];
  enumValues?: string[];
  required?: boolean;
  pattern?: string | null;
  styleType?: number | string | null;
  tokenType?: TokenType | number | null;
  tokenCategory?: TokenCategory | number | null;
  legacyTokenType?: TokenType | number | null;
  minimum?: number | null;
  maximum?: number | null;
  maxLength?: number | null;
  numericFontWeight?: boolean;
  richTextAllowed?:boolean;
  defaultValue?: NodePropertyValue | null;
}
export interface Resolution<T = ResolvableValue> {
  value: T | null;
  error: string | null;
  token?: DesignToken;
}
