export type PreviewPresentationMode = 'fit' | 'actual' | 'responsive';
export interface PreviewSize { width: number; height: number }

// Only Responsive changes the logical runtime viewport. Fit and Actual share
// the authored screen size; the browser's presentation is a separate concern.
export function previewPresentation(mode: PreviewPresentationMode, design: PreviewSize, available: PreviewSize) {
  const width = Math.max(1, Math.floor(available.width));
  const height = Math.max(1, Math.floor(available.height));
  const viewport = mode === 'responsive'
    ? { width: Math.min(design.width, width), height: Math.min(design.height, height) }
    : { ...design };
  return { viewport, scale: previewScale(mode, viewport, { width, height }) };
}

export function previewScale(mode: PreviewPresentationMode, viewport: PreviewSize, available: PreviewSize) {
  return mode === 'fit'
    ? Math.min(1, Math.max(1, Math.floor(available.width)) / viewport.width,
      Math.max(1, Math.floor(available.height)) / viewport.height)
    : 1;
}
