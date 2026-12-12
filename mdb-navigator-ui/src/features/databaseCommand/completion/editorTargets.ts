// Which connection and database each editor's tab runs on, keyed by the editor model's URI. Completion is
// registered once per language, not per editor, so its service needs this to know whose names to suggest.
export interface EditorTarget {
  connectionId: string;
  databaseName: string;
}

const targets = new Map<string, EditorTarget>();

export function setEditorTarget(uri: string, target: EditorTarget): void {
  targets.set(uri, target);
}

export function clearEditorTarget(uri: string): void {
  targets.delete(uri);
}

export function editorTargetOf(uri: string): EditorTarget | undefined {
  return targets.get(uri);
}
