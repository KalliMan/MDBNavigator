import { useEffect, useId, useMemo, useRef, useState } from "react";
import type { FocusEvent, KeyboardEvent } from "react";
import { TreeViewNodeData } from "./TreeViewNodeData";
import { NodeDataActionTypes } from "./TreeViewNodeActionTypes";
import { useTreeViewContext } from "./useTreeViewContext";
import { TreeViewNode } from "./TreeViewNode";
import { CoordPosition } from "../../types/coordPosition";
import { TreeViewSettings } from "./TreeViewSettings";
import { treeKeyAction, visibleTreeNodes } from "./treeKeyboard";
import { findNode, findSelectedNode } from "./treeViewUtils";

export interface Props {
  root: TreeViewNodeData;
  onNodeClick: (node: TreeViewNodeData, target: CoordPosition) => void;
  onExpand: (id: string, expanded: boolean) => void;

  settings: TreeViewSettings;
}

// The tree is one Tab stop and the arrow keys move inside it (treeKeyAction), as in a file explorer. The focus
// stays on the list; aria-activedescendant names the active node. A big tree must not be hundreds of Tab stops,
// and lazy loading keeps re-rendering the nodes, which a roving tab index would fight.
export function TreeViewRoot({root, settings, onNodeClick, onExpand}: Props) {
  const {dispatch, state} = useTreeViewContext();
  const treeId = useId();
  const treeRef = useRef<HTMLUListElement>(null);
  const [activeId, setActiveId] = useState<string | null>(null);
  const [focused, setFocused] = useState(false);
  // True after a key moved the active node, so it is scrolled into view. A click needs no scrolling.
  const keyboardMove = useRef(false);

  useEffect(() => {
    dispatch({type: NodeDataActionTypes.SET_NODES, payload: root})
  }, [dispatch, root]);

  const nodes = useMemo(
    () => (state.nodeData ? visibleTreeNodes(state.nodeData, settings.showRoot) : []),
    [state.nodeData, settings.showRoot]);

  // Only visible nodes have a DOM id (the children of a collapsed node are out of the accessibility tree), so
  // aria-activedescendant never points at an element that is not there.
  const domIds = useMemo(
    () => new Map(nodes.map((node, index) => [node.id, `${treeId}-${index}`])),
    [nodes, treeId]);

  // The active node can vanish (its parent collapsed, a connection went): then the selected node if it is
  // visible, else the first one.
  const selectedId = state.nodeData ? findSelectedNode(state.nodeData)?.id : undefined;
  const effectiveActiveId =
    activeId !== null && domIds.has(activeId) ? activeId
    : selectedId !== undefined && domIds.has(selectedId) ? selectedId
    : nodes[0]?.id ?? null;
  const activeDomId = effectiveActiveId !== null ? domIds.get(effectiveActiveId) : undefined;

  useEffect(() => {
    if (keyboardMove.current) {
      keyboardMove.current = false;
      if (effectiveActiveId !== null) {
        const domId = domIds.get(effectiveActiveId);
        // The treeitem is the row itself; its children sit beside it.
        (domId ? document.getElementById(domId) : null)?.scrollIntoView({ block: 'nearest' });
      }
    }
  }, [effectiveActiveId, domIds]);

  if (!state.nodeData) {
    return null;
  }

  // The one way to expand or collapse, for the chevron and the keys alike: onExpand is what loads a node's
  // children on demand (tables, columns, ...), so a key must go through it too.
  function setExpanded(node: TreeViewNodeData, expanded: boolean) {
    onExpand(node.id, expanded);

    dispatch({
      type: NodeDataActionTypes.EXPAND_NODE,
      payload: {
        id: node.id,
        expand: expanded
      }
    })
  }

  // A click on a node or its chevron: that node is the active one, and the tree has the focus, so the keys work
  // right after (the chevron is a button, which would take the focus away).
  function activate(id: string) {
    setActiveId(id);
    if (document.activeElement !== treeRef.current) {
      treeRef.current?.focus({ preventScroll: true });
    }
  }

  function handleFocus() {
    setFocused(true);
  }

  function handleBlur(e: FocusEvent<HTMLUListElement>) {
    // The focus moving to something inside the tree (a chevron) is not leaving it.
    if (!e.currentTarget.contains(e.relatedTarget)) {
      setFocused(false);
    }
  }

  function handleKeyDown(e: KeyboardEvent<HTMLUListElement>) {
    // Alt+Left is the browser's Back, Ctrl+Home and the like are not ours.
    if (e.altKey || e.ctrlKey || e.metaKey) {
      return;
    }

    const action = treeKeyAction(nodes, effectiveActiveId, e.key, e.shiftKey);
    if (!action) {
      return;
    }
    e.preventDefault();

    switch (action.kind) {
      case 'move':
        if (action.id !== effectiveActiveId) {
          keyboardMove.current = true;
          setActiveId(action.id);
        }
        break;
      case 'expand':
      case 'collapse': {
        const node = findNode(state.nodeData!, action.id);
        if (node) {
          setExpanded(node, action.kind === 'expand');
        }
        break;
      }
      case 'open': {
        const node = findNode(state.nodeData!, action.id);
        const domId = domIds.get(action.id);
        // The menu opens under the node's text, where a click would have put it.
        const text = domId ? document.getElementById(`${domId}-label`) : null;
        if (!node || !text) {
          break;
        }
        const rect = text.getBoundingClientRect();
        onNodeClick(node, { x: rect.left + window.scrollX, y: rect.bottom + window.scrollY });

        if (settings.allowKeepSelectedNode) {
          dispatch({
            type: NodeDataActionTypes.SELECT_NODE,
            payload: {
              id: node.id,
              selected: true
            }
          });
        }
        break;
      }
    }
  }

  const nodeProps = {
    settings,
    domIds,
    activeId: effectiveActiveId,
    focused,
    onActivate: activate,
    onSetExpanded: setExpanded,
    onNodeClick,
  };

  return (
    <div className="w-fit min-w-full py-1 text-left cursor-pointer">
      <ul
        ref={treeRef}
        role="tree"
        aria-label={settings.label}
        tabIndex={0}
        aria-activedescendant={activeDomId}
        onKeyDown={handleKeyDown}
        onFocus={handleFocus}
        onBlur={handleBlur}
        className="pl-1 outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
      >
        {settings.showRoot ? (
          <TreeViewNode
            node={state.nodeData}
            level={1}
            {...nodeProps}
          />
        ) : (
          state.nodeData.nodes?.map(childNode => (
            <TreeViewNode
              key={childNode.id}
              node={childNode}
              level={1}
              {...nodeProps}
            />
          ))
        )}
      </ul>
    </div>
  );
}
