import type { components } from '../api/schema.generated';
import type { Theme } from '../core/tokens/token-model';

import type { GridSettings } from './visual-geometry';
export interface CanvasChromeState {pathEditing?:import('./path-editor').PathEditingState|null;authoring?:{rootId:string;name:string;depth:number;variantName?:string;sampleIndex?:number};caption:string;zoomPercent:number;available:boolean;canEditGuides?:boolean;hint:string;grid:GridSettings;showDataPreview?:boolean;showPresenceCursors?:boolean}
export interface FeedbackState {status:string;diagnostics:readonly string[];canRetry:boolean}
export interface PlaygroundTemplateSource {
  nodeId:string;role:string;tabId?:string;
  assignment:components['schemas']['ControlTemplateAssignment'];
  overrides?:Record<string,components['schemas']['ComponentValue']>;
}
export interface PlaygroundStateTarget {
  id:string;label:string;address:components['schemas']['ControlPartStateOverride'];visualNodeId:string;flags:readonly string[];derived:readonly string[];
}
export interface PlaygroundRuntimeTarget {
  id:string;label:string;visualNodeId:string;occurrenceId:string;surfaceId:string;visualSurfaceId:string;role?:string;
  tabId?:string;partKey?:string;
  bounds:import('./canvas-model').Bounds;
}
export interface PlaygroundChromeState {
  definition:components['schemas']['ComponentDefinition'];
  configuration:components['schemas']['ComponentPlaygroundStart'];
  templateKind:string|null;revision:number;editorTheme:Theme;busy:boolean;sourceChanged:boolean;error?:string;
  resources?:import('../ui/property-control-contract').PropertyModel;
  sourceInstance?:components['schemas']['ComponentInstance'];
  sourceTemplate?:PlaygroundTemplateSource;
  slotComponents?:components['schemas']['ComponentDefinition'][];
  slotComponentsTotal?:number;
  datasetTotal?:number;
  variables?:readonly components['schemas']['PrototypeVariable'][];
  runtimeVariables?:Readonly<Record<string,components['schemas']['PrototypeValue']>>;
  slotComponentsLoading?:boolean;datasetLoading?:boolean;
  slotComponentsError?:string;datasetError?:string;
  slotHighlight?:string;
  slotVisualNodes?:Readonly<Record<string,readonly string[]>>;
  journal?:readonly components['schemas']['PlaygroundEventEntry'][];
  comparison?:{active:'A'|'B';other:'A'|'B';busy:boolean;error?:string};
  side?:'A'|'B';
  inspecting?:boolean;inspectTargets?:readonly PlaygroundStateTarget[];
  forcedStates?:readonly components['schemas']['ControlPartStateOverride'][];
  inspectControl?:components['schemas']['ControlPartStateOverride'];
  inspectVariant?:string;
  runtimeTargets?:readonly PlaygroundRuntimeTarget[];runtimeSelected?:string;
  runtimeInspection?:Readonly<Record<string,unknown>>;runtimeInspectionError?:string;runtimeInspectionLoading?:boolean;
  controlContext?:components['schemas']['PlaygroundControlContext'];
  contextBindings?:Readonly<Record<string,string>>;
  templateContract?:components['schemas']['ControlTemplateContract'];
  templateRole?:string;
  anchorId?:string;
  sizeFields?:readonly components['schemas']['PlaygroundContextField'][];
  diagnostics?:readonly components['schemas']['StructureError'][];
  datasets?:readonly components['schemas']['PlaygroundDatasetChoice'][];
  zoom?:number|'Fit';background?:string;
  effective?:components['schemas']['ComponentResponse']['effectiveParameters'];
}
export interface PreviewChromeState {guided?:import('./guided-preview').GuidedView;active:boolean;available:boolean;theme:Theme;canGoBack:boolean;screenName?:string;presentationMode?:import('./preview-presentation').PreviewPresentationMode;responsiveWidth?:import('./preview-presentation').ResponsiveWidth;responsiveViewportWidth?:number;playground?:PlaygroundChromeState;
  collectionInspection?:components['schemas']['PreviewCollectionInspection'];
  collectionRepeater?:string;collectionItem?:string;collectionLoading?:boolean;collectionError?:string;
  behavior?:readonly {id:string;name:string;initial:string;current:string;changed:boolean}[];lastAction?:string;
  inspection?:{version:number;surfaceId:string;items:readonly {nodeId:string;name:string;property:string;value:string}[];total:number;offset:number;limit:number;lastActions:readonly string[]};
  inspectionSurfaces?:readonly {id:string;name:string}[];inspectionSurface?:string;inspectionLoading?:boolean;inspectionError?:string;behaviorError?:string}
export interface CanvasChromeSink {patch(next:Partial<CanvasChromeState>):void}
export interface RenderFeedbackSink {getSnapshot():FeedbackState;patch(next:Partial<FeedbackState>):void;addDiagnostic(message:string):void}
export interface PreviewChromeSink {
  patch(next:Partial<PreviewChromeState>):void;
  design:RenderFeedbackSink;
  preview:RenderFeedbackSink;
}
