export type PreviewPresentationMode = 'fit' | 'actual' | 'responsive';
export interface PreviewSize { width: number; height: number }
export type ResponsiveWidth = 'auto' | number;
export const responsiveWidths = [320, 390, 768, 1024, 1280, 1440, 1920] as const;
export const maxResponsiveWidth = 10000;
export function clampResponsiveWidth(width: number) {
  return Math.min(maxResponsiveWidth, Math.max(1, Math.round(width)));
}

// Only Responsive changes the logical runtime viewport. Fit and Actual share
// the authored screen size; the browser's presentation is a separate concern.
export function previewPresentation(mode: PreviewPresentationMode, design: PreviewSize, available: PreviewSize, responsiveWidth: ResponsiveWidth = 'auto') {
  const width = Math.max(1, Math.floor(available.width));
  const height = Math.max(1, Math.floor(available.height));
  const viewport = mode === 'responsive'
    ? { width: clampResponsiveWidth(responsiveWidth === 'auto' ? width : responsiveWidth), height: Math.min(design.height, height) }
    : { ...design };
  return { viewport, scale: previewScale(mode, viewport, { width, height }) };
}

export function previewScale(mode: PreviewPresentationMode, viewport: PreviewSize, available: PreviewSize) {
  return mode === 'fit'
    ? Math.min(1, Math.max(1, Math.floor(available.width)) / viewport.width,
      Math.max(1, Math.floor(available.height)) / viewport.height)
    : 1;
}
