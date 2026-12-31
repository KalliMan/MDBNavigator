// What a connection's server type can do beyond connecting and browsing, as the connect result lists it (features).
// Keep in sync with src/Providers/MDBNavigator.Providers.Abstractions/DatabaseFeature.cs.
export type DatabaseFeature =
  | 'RunQueries' | 'Scripts' | 'Autocomplete' | 'Assistant' | 'Diagram' | 'Plan'
  | 'ServerActivity' | 'CancelQuery' | 'EditData' | 'CopyTable' | 'ImportCsv'
  | 'CopyToOtherTypes' | 'CopyFromOtherTypes' | 'DatabaseScripts';

// All of them, in the server's order (tests and fixtures use it).
export const DATABASE_FEATURES: readonly DatabaseFeature[] = [
  'RunQueries', 'Scripts', 'Autocomplete', 'Assistant', 'Diagram', 'Plan',
  'ServerActivity', 'CancelQuery', 'EditData', 'CopyTable', 'ImportCsv', 'CopyToOtherTypes', 'CopyFromOtherTypes',
  'DatabaseScripts',
];
