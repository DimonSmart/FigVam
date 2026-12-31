import { t as translate } from "../i18n/language";
import type { components } from './schema.generated';

/** Decode the actual JSON response; OpenAPI's number|string also describes accepted request representations. */
type WireDocumentListItem = components['schemas']['DocumentListItem'];
type WireDocumentListResponse = components['schemas']['DocumentListResponse'];

export type DocumentListItem = Pick<WireDocumentListItem, 'documentId' | 'name' | 'role'> & {
  storageBytes: number | null;
  coverAssetId: string | null;
  storageSchemaVersion: number | null;
  profileId: string | null;
  profileVersion: number | null;
  currentProfileVersion: number | null;
  revision: number | null;
  compatibilityIssue: string | null;
};

export type DocumentListResponse = Pick<WireDocumentListResponse, 'nextCursor'> & {
  items: DocumentListItem[];
  folders: string[];
  ownedStorageBytes: number | null;
  userQuotaBytes: number | null;
};

function record(value: unknown): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value))
    throw new TypeError(translate("Некорректный ответ списка документов"));
  return value as Record<string, unknown>;
}

function string(value: unknown): string {
  if (typeof value !== 'string') throw new TypeError(translate("Некорректный ответ списка документов"));
  return value;
}

function optionalString(value: unknown): string | null {
  return value == null ? null : string(value);
}

function optionalNumber(value: unknown): number | null {
  if (value == null) return null;
  if (typeof value !== 'number' || !Number.isFinite(value))
    throw new TypeError(translate("Некорректный ответ списка документов"));
  return value;
}

function optionalBytes(value: unknown): number | null {
  const size = optionalNumber(value);
  if (size !== null && (!Number.isSafeInteger(size) || size < 0))
    throw new TypeError(translate("Некорректный размер документа"));
  return size;
}

export type UserStorageUsage = { ownedStorageBytes: number | null; userQuotaBytes: number | null; readOnly?: boolean; canMaintain?: boolean; documentBytes?: number; freePageBytes?: number; savedVersionCount?: number };
export function parseUserStorageUsage(value: unknown): UserStorageUsage {
  const data = record(value);
  const userQuotaBytes = optionalBytes(data.userQuotaBytes);
  if (userQuotaBytes === 0) throw new TypeError(translate("Некорректная квота хранилища"));
  return { ownedStorageBytes: optionalBytes(data.ownedStorageBytes), userQuotaBytes,
    ...(typeof data.readOnly === 'boolean' ? {readOnly:data.readOnly} : {}),
    ...(typeof data.canMaintain === 'boolean' ? {canMaintain:data.canMaintain} : {}),
    ...(data.documentBytes == null ? {} : {documentBytes:optionalBytes(data.documentBytes)!}),
    ...(data.freePageBytes == null ? {} : {freePageBytes:optionalBytes(data.freePageBytes)!}),
    ...(data.savedVersionCount == null ? {} : {savedVersionCount:optionalBytes(data.savedVersionCount)!}) };
}

export function parseDocumentList(value: unknown): DocumentListResponse {
  const response = record(value);
  if (!Array.isArray(response.items)) throw new TypeError(translate("Некорректный ответ списка документов"));
  return {
    items: response.items.map((value: unknown) => {
      const item = record(value);
      return {
        documentId: string(item.documentId), name: string(item.name), role: string(item.role),
        storageBytes: optionalBytes(item.storageBytes),
        coverAssetId: optionalString(item.coverAssetId),
        storageSchemaVersion: optionalNumber(item.storageSchemaVersion),
        profileId: optionalString(item.profileId), profileVersion: optionalNumber(item.profileVersion),
        currentProfileVersion: optionalNumber(item.currentProfileVersion), revision: optionalNumber(item.revision),
        compatibilityIssue: optionalString(item.compatibilityIssue),
      };
    }),
    folders: Array.isArray(response.folders) ? response.folders.map(string) : [],
    ...parseUserStorageUsage(response),
    nextCursor: optionalString(response.nextCursor),
  };
}
