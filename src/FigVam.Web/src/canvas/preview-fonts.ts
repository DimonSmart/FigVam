import { requiredRecord, text, array } from '../api/decode';
import { number } from './render-model';
import { DocumentFontRegistry, type FontAssetLoader, type FontContentType, type DocumentFontStyle, type DocumentFontFace } from './document-font-registry';

// Both render paths resolve user-facing family names to isolated, revision-specific CSS names.
export async function loadPreviewFonts(registry: DocumentFontRegistry, documentId: string, rawFamilies: unknown, rawAssets: unknown, loader: FontAssetLoader, report?: (name:string,error:unknown,external:boolean)=>void): Promise<ReadonlyMap<string, string>> {
  const assets = new Map(array(rawAssets, item => { const a = requiredRecord(item); return [text(a.id), a] as const; }));
  const families = array(rawFamilies ?? [], item => {
    const family = requiredRecord(item);
    const faces = array(family.faces, (item):DocumentFontFace => {
      const face = requiredRecord(item);
      const style: DocumentFontStyle | null = face.style === 0 || face.style === 'Normal' ? 'normal' : face.style === 1 || face.style === 'Italic' ? 'italic' : null;
      if (!style) throw new TypeError('Invalid font style');
      const descriptor = { id: text(face.id), weightFrom: number(face.weightFrom), weightTo: number(face.weightTo), style };
      if (face.externalUrl != null) {
        if (face.assetId != null) throw new TypeError('External font cannot also have an asset');
        return { ...descriptor, externalUrl: text(face.externalUrl) };
      }
      const assetId = text(face.assetId), asset = requiredRecord(assets.get(assetId));
      return { ...descriptor, assetId, sha256: text(asset.sha256), contentType: text(asset.contentType) as FontContentType,
        byteLength: number(asset.byteLength) };
    });
    return { id: text(family.id), name: text(family.name), faces };
  });
  registry.replace(documentId, families, loader);
  const names = new Map<string, string>();
  for (const family of families) {
    try{names.set(family.name.toLowerCase(), await registry.ensure(family.id));}
    catch(error){
      if(!report || error instanceof DOMException && error.name === 'AbortError')throw error;
      report(family.name,error,family.faces.some(face=>face.externalUrl!==undefined));
      // The private, unregistered alias forces the existing per-node fallback;
      // do not silently substitute an unrelated system font of the same name.
      names.set(family.name.toLowerCase(),registry.cssName(family.id)!);
    }
  }
  return names;
}
