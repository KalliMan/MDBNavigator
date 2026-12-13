import { TreeViewNodeData } from './TreeViewNodeData';

// What the keyboard does in the tree, worked out from the visible nodes. Pure functions, no React; the tree
// (TreeViewRoot) applies the result. Looking a node up by id is findNode in treeViewUtils.

export interface VisibleTreeNode {
  id: string;
  parentId: string | null;  // null at the top level
  level: number;            // 1 at the top level
  // node.nodes?.length > 0. A node whose children are not loaded yet holds its loader child, so it counts: the
  // key that expands it is what loads them.
  hasChildren: boolean;
  isExpanded: boolean;
}

// The nodes a user can see, depth first: the children of a collapsed node are left out. showRoot false: the root
// itself is not shown, its children are the top level (its own expanded flag does not matter).
export function visibleTreeNodes(root: TreeViewNodeData, showRoot: boolean): VisibleTreeNode[] {
  const result: VisibleTreeNode[] = [];

  function walk(node: TreeViewNodeData, parentId: string | null, level: number) {
    const hasChildren = (node.nodes?.length ?? 0) > 0;
    const isExpanded = !!node.isExpanded;
    result.push({ id: node.id, parentId, level, hasChildren, isExpanded });
    if (hasChildren && isExpanded) {
      for (const child of node.nodes!) {
        walk(child, node.id, level + 1);
      }
    }
  }

  if (showRoot) {
    walk(root, null, 1);
  } else {
    for (const child of root.nodes ?? []) {
      walk(child, null, 1);
    }
  }
  return result;
}

export type TreeKeyAction =
  | { kind: 'move'; id: string }
  | { kind: 'expand'; id: string }
  | { kind: 'collapse'; id: string }
  | { kind: 'open'; id: string };     // the node's menu, as a click does

// null: the key isn't the tree's (the caller leaves it alone). An activeId that is not among the nodes counts as
// the first node (the active one can vanish when its parent collapses or a connection goes). No nodes: null.
export function treeKeyAction(
  nodes: VisibleTreeNode[],
  activeId: string | null,
  key: string,
  shiftKey: boolean,
): TreeKeyAction | null {
  if (nodes.length === 0) {
    return null;
  }

  const found = nodes.findIndex(node => node.id === activeId);
  const index = found >= 0 ? found : 0;
  const node = nodes[index];
  const move = (target: VisibleTreeNode): TreeKeyAction => ({ kind: 'move', id: target.id });

  switch (key) {
    case 'ArrowDown':
      return move(nodes[Math.min(index + 1, nodes.length - 1)]);
    case 'ArrowUp':
      return move(nodes[Math.max(index - 1, 0)]);
    case 'Home':
      return move(nodes[0]);
    case 'End':
      return move(nodes[nodes.length - 1]);
    case 'ArrowRight': {
      if (!node.hasChildren) {
        return move(node);
      }
      if (!node.isExpanded) {
        return { kind: 'expand', id: node.id };
      }
      // Expanded: into the first child, which is the next node when its parent is this one.
      const next = nodes[index + 1];
      return move(next && next.parentId === node.id ? next : node);
    }
    case 'ArrowLeft': {
      if (node.hasChildren && node.isExpanded) {
        return { kind: 'collapse', id: node.id };
      }
      const parent = node.parentId === null ? undefined : nodes.find(candidate => candidate.id === node.parentId);
      return move(parent ?? node);
    }
    case 'Enter':
    case ' ':
    case 'ContextMenu':
      return { kind: 'open', id: node.id };
    case 'F10':
      return shiftKey ? { kind: 'open', id: node.id } : null;
    default:
      return null;
  }
}
