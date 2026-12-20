import type { LayoutBox, NodeProperties } from './canvas-model';

export function rotatesAroundCenter(origin: NodeProperties['rotationOrigin']): boolean {
  return origin?.type === 'enum' && origin.value === 'Center';
}

// The CSS origin remains the structural origin so scaling behaves as before.
// The translations change only the rotation pivot. Percentages follow live resize.
export function nodeTransform(box: LayoutBox, angle: number, scale: number, centered: boolean): string {
  const scalePart = scale === 1 ? '' : `scale(${scale}) `;
  if (angle % 360 === 0) return scalePart.trim();
  if (!centered) return `${scalePart}rotate(${angle}deg)`;
  const x = box.originX ?? 0, y = box.originY ?? 0;
  return `${scalePart}translate(calc(50% - (${x}px)), calc(50% - (${y}px))) rotate(${angle}deg) translate(calc(-50% + ${x}px), calc(-50% + ${y}px))`;
}
