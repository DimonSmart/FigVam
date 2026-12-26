import { readExternalFont, validExternalFontUrl } from './external-font';

export type DocumentFontStyle = 'normal' | 'italic';
export type FontContentType = 'font/woff2' | 'font/woff' | 'font/ttf' | 'font/otf';

interface FontFaceDescriptor {
  id: string;
  weightFrom: number;
  weightTo: number;
  style: DocumentFontStyle;
}
export interface UploadedFontFace extends FontFaceDescriptor {
  assetId: string;
  sha256: string;
  contentType: FontContentType;
  byteLength: number;
  externalUrl?: never;
}
export interface ExternalFontFace extends FontFaceDescriptor {
  externalUrl: string;
  assetId?: never;
}
export type DocumentFontFace = UploadedFontFace | ExternalFontFace;

export interface DocumentFontFamily {
  id: string;
  faces: readonly DocumentFontFace[];
}

export type FontAssetLoader = (face: UploadedFontFace, signal: AbortSignal) => Promise<ArrayBuffer>;
type FaceFactory = (family: string, bytes: ArrayBuffer, descriptors: FontFaceDescriptors) => FontFace;
type FontSet = Pick<FontFaceSet, 'add' | 'delete'>;

interface LoadedFace {
  face: FontFace;
}

interface Entry {
  cssName: string;
  key: string;
  family: DocumentFontFamily;
  abort: AbortController;
  loaded: LoadedFace[];
  pending?: Promise<string>;
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const hash = /^[0-9a-f]{64}$/;
const formats = new Set<string>(['font/woff2', 'font/woff', 'font/ttf', 'font/otf']);
const cancelled = () => new DOMException('Font load cancelled', 'AbortError');

function id(value: string): string {
  if (!uuid.test(value) || /^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(value)) throw new TypeError('Invalid font identifier');
  return value.toLowerCase();
}

function validate(face: DocumentFontFace): void {
  id(face.id);
  if (face.externalUrl !== undefined) {
    if (face.assetId !== undefined || !validExternalFontUrl(face.externalUrl)) throw new TypeError('Invalid external font face');
  } else {
    id(face.assetId);
    if (!hash.test(face.sha256) || !formats.has(face.contentType) ||
      !Number.isInteger(face.byteLength) || face.byteLength < 1 || face.byteLength > 5 * 1024 * 1024)
      throw new TypeError('Invalid uploaded font face');
  }
  if (!Number.isInteger(face.weightFrom) || !Number.isInteger(face.weightTo) ||
      face.weightFrom < 1 || face.weightTo > 1000 || face.weightFrom > face.weightTo ||
      (face.style !== 'normal' && face.style !== 'italic')) throw new TypeError('Invalid font face');
}

const weight = (face: DocumentFontFace) => face.weightFrom === face.weightTo
  ? String(face.weightFrom) : face.weightFrom + ' ' + face.weightTo;

// Only validated ASCII values are used to construct the internal CSS identifier.
// The complete composition (rather than a non-cryptographic hash) makes historical
// revisions with reused identifiers but different bytes distinct.
function identity(documentId: string, family: DocumentFontFamily): { key: string; cssName: string } {
  const faces = [...family.faces].sort((a, b) => a.id.localeCompare(b.id));
  const composition = faces.map(face => {
    validate(face);
    const source = face.externalUrl !== undefined
      ? ['external', Array.from(face.externalUrl, c => c.charCodeAt(0).toString(16)).join('')]
      : [id(face.assetId), face.sha256, face.contentType.slice(5), face.byteLength];
    return [id(face.id), ...source, face.weightFrom, face.weightTo, face.style].join('-');
  }).join('--');
  const key = id(documentId) + '-' + id(family.id) + '--' + composition;
  return { key, cssName: 'figvam-font-' + key };
}

// One registry owns one rendering context. An editor can keep it across revisions;
// capture can create an isolated, revision-pinned instance and dispose it in finally.
export class DocumentFontRegistry {
  private entries = new Map<string, Entry>();
  private loader: FontAssetLoader;

  constructor(
    loader: FontAssetLoader,
    private readonly fonts: FontSet = document.fonts,
    private readonly createFace: FaceFactory = (name, bytes, descriptors) => new FontFace(name, bytes, descriptors),
  ) {
    this.loader = loader;
  }

  replace(documentId: string, families: readonly DocumentFontFamily[], loader = this.loader): void {
    id(documentId);
    if (families.length > 64) throw new TypeError('Too many font families');
    let count = 0, bytes = 0, externalCount = 0;
    const seen = new Set<string>();
    const hashes = new Set<string>();
    const next = new Map<string, Entry>();
    for (const family of families) {
      const familyId = id(family.id);
      if (!family.faces.length || seen.has(familyId)) throw new TypeError('Invalid font family');
      seen.add(familyId);
      const snapshot = { id: familyId, faces: family.faces.map(face => ({ ...face })) };
      const { key, cssName } = identity(documentId, snapshot);
      for (const face of snapshot.faces) {
        if (++count > 128 || seen.has(id(face.id))) throw new TypeError('Invalid font manifest');
        seen.add(id(face.id));
        if (face.externalUrl !== undefined) {
          if (++externalCount > 8) throw new TypeError('Too many external font faces');
        } else {
          bytes += face.byteLength;
          if (bytes > 32 * 1024 * 1024 || seen.has(id(face.assetId)) || hashes.has(face.sha256))
            throw new TypeError('Invalid font manifest');
          seen.add(id(face.assetId)); hashes.add(face.sha256);
        }
      }
      const previous = this.entries.get(familyId);
      next.set(familyId, previous?.key === key ? previous :
        { cssName, key, family: snapshot, abort: new AbortController(), loaded: [] });
    }
    for (const [familyId, entry] of this.entries)
      if (next.get(familyId) !== entry) this.release(entry);
    this.loader = loader;
    this.entries = next;
  }

  cssName(familyId: string): string | undefined {
    return this.entries.get(id(familyId))?.cssName;
  }

  ensure(familyId: string): Promise<string> {
    const entry = this.entries.get(id(familyId));
    if (!entry) return Promise.reject(new Error('Document font family not found'));
    if (entry.pending) return entry.pending;
    const loader = this.loader;
    const promise = this.load(entry, loader);
    entry.pending = promise;
    void promise.catch(() => {
      if (entry.pending === promise) entry.pending = undefined;
    });
    return promise;
  }

  private async load(entry: Entry, loader: FontAssetLoader): Promise<string> {
    const signal = entry.abort.signal;
    const faces: LoadedFace[] = [];
    try {
      // Sequential fetches bound peak decode memory and avoid leaving other
      // registration operations running after a single face fails.
      for (const descriptor of entry.family.faces) {
        if (signal.aborted) throw cancelled();
        const bytes = descriptor.externalUrl !== undefined ? await readExternalFont(descriptor.externalUrl, signal) : await loader(descriptor, signal);
        if (signal.aborted) throw cancelled();
        if (descriptor.externalUrl === undefined && bytes.byteLength !== descriptor.byteLength) throw new Error('Font content length mismatch');
        const face = this.createFace(entry.cssName, bytes, { weight: weight(descriptor), style: descriptor.style });
        await face.load();
        if (signal.aborted) throw cancelled();
        faces.push({ face });
      }
      // A family is published atomically only after all faces loaded.
      for (const loaded of faces) {
        this.fonts.add(loaded.face);
        entry.loaded.push(loaded);
      }
      return entry.cssName;
    } catch (error) {
      for (const loaded of entry.loaded) this.fonts.delete(loaded.face);
      entry.loaded = [];
      throw error;
    }
  }

  dispose(): void {
    for (const entry of this.entries.values()) this.release(entry);
    this.entries.clear();
  }

  private release(entry: Entry): void {
    entry.abort.abort();
    for (const loaded of entry.loaded) this.fonts.delete(loaded.face);
    entry.loaded = [];
  }
}
