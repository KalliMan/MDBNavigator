export interface TreeViewSettings {
  allowKeepSelectedNode: boolean;
  // False: the root node itself is not shown, its children are the top level.
  showRoot: boolean;
  // The tree's accessible name, read out when the focus enters it.
  label: string;
}

export const DefaultTreeViewSettings: TreeViewSettings = {
  allowKeepSelectedNode: true,
  showRoot: true,
  label: 'Tree',
};
