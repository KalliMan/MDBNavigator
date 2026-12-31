import type { Package } from './package';

export interface PackagesDetails {
  connectionId: string;
  dataSource: string;
  databaseName: string;
  packages: Package[];
}
