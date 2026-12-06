/** Identity and the server's optional, conservative screen-local impact hint.
 * The client never derives component dependencies by replaying domain commands. */
export interface CommittedChange {
  documentId: string;
  revision: number;
  commandId: string;
  type: string;
  affectedScreenIds: readonly string[] | null;
}

function record(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}
export function decodeCommittedChange(value: unknown, documentId: string): CommittedChange | null {
  if (!record(value) || typeof value.documentId !== 'string' ||
      value.documentId.toLowerCase() !== documentId.toLowerCase() ||
      typeof value.revision !== 'number' || !Number.isSafeInteger(value.revision) || value.revision <= 0 ||
      typeof value.commandId !== 'string' || !value.commandId ||
      typeof value.type !== 'string' || !value.type) return null;
  return { documentId: value.documentId, revision: value.revision, commandId: value.commandId,
    type: value.type, affectedScreenIds: Array.isArray(value.affectedScreenIds) &&
      value.affectedScreenIds.every(id => typeof id === 'string' && !!id)
      ? value.affectedScreenIds.map(id => id.toLowerCase()) : null };
}

/** A range may contain already applied changes, but never a gap or reordering. */
export function contiguousChanges(documentId: string, applied: number, target: number,
  input: readonly unknown[]): CommittedChange[] | null {
  if (target < applied) return null;
  const result: CommittedChange[] = [];
  let previous = applied;
  for (const raw of input) {
    const event = decodeCommittedChange(raw, documentId);
    if (!event) return null;
    if (event.revision <= applied) continue;
    if (event.revision !== previous + 1 || event.revision > target) return null;
    result.push(event);
    previous = event.revision;
  }
  return previous === target ? result : null;
}

const scalarTypes = new Set(['SET_NODE_PROPERTY', 'SET_NODE_PROPERTIES', 'REMOVE_NODE_PROPERTIES', 'SET_NODE_NAME', 'SET_NODE_SEMANTIC_KEY', 'ADD_NODE', 'MOVE_NODE', 'DELETE_NODE', 'EXECUTE_BATCH', 'UNDO', 'REDO']);
/** Null is a broad invalidation. An unknown event or unproven dependency must never
 * be treated as an unchanged screen, including events from an older server. */
export function changedScreens(changes: readonly CommittedChange[]): ReadonlySet<string> | null {
  const result = new Set<string>();
  for (const event of changes) {
    if (!scalarTypes.has(event.type) || !event.affectedScreenIds?.length) return null;
    for (const id of event.affectedScreenIds) result.add(id.toLowerCase());
  }
  return result.size ? result : null;
}

/** These events do not change structural ownership or the set of pages/screens.
 * Unknown commands and mixed structural events are intentionally not classified here. */
export type ChangedArea = 'name' | 'pages' | 'screens' | 'history' | 'tokens' | 'styles' | 'datasets' | 'scenarios' | 'assets';
const areas: Readonly<Record<string, ChangedArea>> = {
  RENAME_DOCUMENT: 'name', RENAME_PAGE: 'pages', RENAME_SCREEN: 'screens', SAVE_VERSION: 'history',
  SET_TOKEN_VALUE: 'tokens', RENAME_TOKEN: 'tokens', ADD_TOKEN: 'tokens', IMPORT_DESIGN_TOKENS: 'tokens', DELETE_TOKEN: 'tokens',
  UPSERT_STYLE: 'styles', DELETE_STYLE: 'styles',
  ADD_DATASET: 'datasets', DELETE_DATASET: 'datasets', REPLACE_DATASET_FIXTURE: 'datasets',
  SET_DATASET_CONNECTOR: 'datasets', REMOVE_DATASET_CONNECTOR: 'datasets',
  CREATE_SCENARIO: 'scenarios', UPDATE_SCENARIO: 'scenarios', DELETE_SCENARIO: 'scenarios',
  UPLOAD_ASSET: 'assets',
};
export function changedAreas(changes: readonly CommittedChange[]): ReadonlySet<ChangedArea> | null {
  const result = new Set<ChangedArea>();
  for (const change of changes) {
    const area = areas[change.type];
    if (!area || !Object.hasOwn(areas, change.type)) return null;
    result.add(area);
  }
  return result.size ? result : null;
}

/** A scoped catalog read may also carry a complete layout dependency scope.
 * Missing dependency evidence is distinct from a proven empty screen set. */
export function catalogScreenImpact(changes: readonly CommittedChange[]): ReadonlySet<string> | null {
  const result = new Set<string>();
  for (const change of changes) {
    const area = areas[change.type];
    if (area === 'name' || area === 'pages' || area === 'screens' || area === 'history') continue;
    if ((area !== 'tokens' && area !== 'styles') || change.affectedScreenIds === null) return null;
    for (const id of change.affectedScreenIds) result.add(id);
  }
  return result;
}
