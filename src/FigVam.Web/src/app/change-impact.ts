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

const nodeChanges = new Set(['SET_NODE_PROPERTY', 'SET_NODE_PROPERTIES', 'REMOVE_NODE_PROPERTIES', 'SET_NODE_NAME', 'SET_NODE_SEMANTIC_KEY',
  'ADD_NODE', 'MOVE_NODE', 'DELETE_NODE', 'EXECUTE_BATCH', 'UNDO', 'REDO']);
type ChangedArea = 'name' | 'pages' | 'screens' | 'history' | 'tokens' | 'styles';
const areas: Readonly<Record<string, ChangedArea>> = {
  RENAME_DOCUMENT: 'name', RENAME_PAGE: 'pages', RENAME_SCREEN: 'screens', SAVE_VERSION: 'history',
  SET_TOKEN_VALUE: 'tokens', RENAME_TOKEN: 'tokens', ADD_TOKEN: 'tokens', IMPORT_DESIGN_TOKENS: 'tokens', DELETE_TOKEN: 'tokens',
  UPSERT_STYLE: 'styles', DELETE_STYLE: 'styles',
};
export interface ChangeImpact {
  areas: ReadonlySet<ChangedArea>;
  affectedScreens: ReadonlySet<string>;
  nodesChanged: boolean;
}

/** Missing dependency evidence is distinct from a proven empty screen set. */
export function changeImpact(changes: readonly CommittedChange[]): ChangeImpact | null {
  const changedAreas = new Set<ChangedArea>();
  const affectedScreens = new Set<string>();
  let nodesChanged = false;
  for (const change of changes) {
    const area = Object.hasOwn(areas, change.type) ? areas[change.type] : undefined;
    if (area) {
      changedAreas.add(area);
      if (area !== 'tokens' && area !== 'styles') continue;
    } else {
      if (!nodeChanges.has(change.type)) return null;
      nodesChanged = true;
    }
    if (!change.affectedScreenIds) return null;
    for (const id of change.affectedScreenIds) affectedScreens.add(id.toLowerCase());
  }
  return { areas: changedAreas, affectedScreens, nodesChanged };
}
