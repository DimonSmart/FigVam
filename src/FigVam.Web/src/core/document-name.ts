import { pathSegments } from './resource-folders';

/** New catalog names use nonempty slash-separated segments. Legacy names still load unchanged. */
export function validDocumentCatalogName(name:string):boolean {
  return !!name.trim() && name.length<=256 &&
    !/[\u0000-\u001f\u007f-\u009f]/.test(name) &&
    pathSegments(name).every(part=>!!part.trim());
}
