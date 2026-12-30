// What the three api/objectConversion routes take and answer (camelCase JSON of the Workbench DTOs): Convert to….

// The kind of the object. Keep in sync with src/Providers/MDBNavigator.Providers.Abstractions/ObjectConversion/ObjectKind.cs.
export type ObjectKind = 'Procedure' | 'Function' | 'View';

// The object the dialog was opened for.
export interface ConvertSource {
  connectionId: string;
  databaseName: string;
  schema: string;
  name: string;
  kind: ObjectKind;
}

// The body of POST check: the object to convert and the name it gets on the target. The server reads the definition itself.
export interface ConversionRequest {
  sourceConnectionId: string;
  sourceDatabase: string;
  sourceSchema: string;
  sourceName: string;
  kind: ObjectKind;
  targetConnectionId: string;
  targetDatabase: string;
  targetSchema: string;
  targetName: string;
}

export interface ConvertRequest extends ConversionRequest {
  // The user chose to replace what has the name.
  replace: boolean;
}

export interface CreateObjectRequest extends ConvertRequest {
  // The statement that convert gave, after the user's review. The server checks it again.
  statement: string;
}

export interface ConversionCheckResult {
  // Why nothing can be made there under this name.
  problem: string | null;
  // "table", "view", "procedure", "function"...; null when the name is free.
  existingKind: string | null;
  whyNotReplace: string | null;
  // The definition is long, so the AI service's answer may be cut off.
  mayBeCutOff: boolean;
}

// Missing (the app: not in the target), Changed (the app: another kind of object), Check (the AI service). Keep in sync with
// ConversionCheck in src/Modules/Workbench/MDBNavigator.Workbench.Application/ObjectConversion/ConversionDtos.cs.
export type ConversionCheckKind = 'Missing' | 'Changed' | 'Check';

export interface ConversionCheck {
  kind: ConversionCheckKind;
  text: string;
}

// The answer of POST convert.
export interface Conversion {
  // null: converted. Otherwise why there is no script, in sentences for the user.
  notConverted: string | null;
  // For Create; null when the app can't create it, and whyNotCreate says why.
  statement: string | null;
  whyNotCreate: string | null;
  // For the editor and the review; null only with notConverted.
  script: string | null;
  checks: ConversionCheck[];
  provider: string | null;
  // Only part of the tables' names was sent.
  schemaTruncated: boolean;
}

// The answer of POST create.
export interface ObjectCreated {
  // Unknown: the server didn't answer in time or the connection broke.
  status: 'Created' | 'Failed' | 'Unknown';
  error: string | null;
  note: string | null;
  // The old object is gone and couldn't be made again: its definition, for the editor.
  oldDefinition: string | null;
}
