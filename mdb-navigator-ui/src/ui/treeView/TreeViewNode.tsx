import { CoordPosition } from "../../types/coordPosition";
import { useTreeViewContext } from "./useTreeViewContext";
import TreeViewIExpandedIcon from "./TreeViewIExpandedIcon";
import { NodeDataActionTypes } from "./TreeViewNodeActionTypes";
import { TreeViewNodeData } from "./TreeViewNodeData";
import { TreeViewSettings } from "./TreeViewSettings";

export interface Props {
  node: TreeViewNodeData;
  settings: TreeViewSettings;
  // 1 at the top level (aria-level).
  level: number;
  // The DOM id of each visible node, by node id. A node inside a collapsed parent has none.
  domIds: ReadonlyMap<string, string>;
  // The node the keys act on, and whether the tree has the focus (the active node shows a ring only then).
  activeId: string | null;
  focused: boolean;

  onActivate: (id: string) => void;
  // The one expand/collapse path, shared with the keys (see TreeViewRoot).
  onSetExpanded: (node: TreeViewNodeData, expanded: boolean) => void;
  onNodeClick: (node: TreeViewNodeData, target: CoordPosition) => void;
}

export function TreeViewNode({node, settings, level, domIds, activeId, focused, onActivate, onSetExpanded, onNodeClick}: Props) {
  const {dispatch} = useTreeViewContext();
  const domId = domIds.get(node.id);

  function handleOnClick(e: React.MouseEvent<HTMLSpanElement, MouseEvent>) {
    e.preventDefault();
    onActivate(node.id);
    onNodeClick(node, {
      x: e.pageX,
      y: e.pageY
    });

    if (settings.allowKeepSelectedNode) {
      dispatch({
        type: NodeDataActionTypes.SELECT_NODE,
        payload: {
          id: node.id,
          selected: true
        }
      });
    }
  }

  function handleSetIsExpanded() {
    onActivate(node.id);
    onSetExpanded(node, !node.isExpanded);
  }

  const hasChildNodes = node.nodes && node.nodes?.length > 0;
  const iconExpanded = node.IconExpanded ?? node.Icon;
  const icon = node.isExpanded ? iconExpanded : node.Icon;
  const isActive = focused && node.id === activeId;

  return (
    // The row is the treeitem and the children's group sits next to it (aria-owns), not inside it. A treeitem that
    // held its whole subtree would have all of that text as visible content, which never matches its name (the text
    // alone, aria-labelledby): axe's label-content-name-mismatch rule. A node inside a collapsed parent has no id,
    // and nothing points at it either.
    <li role="none">
      <div
        role="treeitem"
        id={domId}
        aria-level={level}
        aria-expanded={hasChildNodes ? !!node.isExpanded : undefined}
        aria-selected={!!node.isSelected}
        aria-labelledby={domId ? `${domId}-label` : undefined}
        aria-owns={domId && hasChildNodes && node.isExpanded ? `${domId}-group` : undefined}
        className={`flex h-6 items-center gap-1 pr-3 ${isActive ? 'ring-1 ring-inset ring-accent' : ''} ${node.isSelected ? 'bg-selected text-on-selected' : 'hover:bg-hover'} ${node.className ?? ''}`}
      >
        {hasChildNodes ? (
          <TreeViewIExpandedIcon
            isExpanded={node.isExpanded}
            onExpand={handleSetIsExpanded}
          />
        ) : (
          // Same width as the chevron, so leaves line up with their siblings.
          <span className="w-4 flex-none" aria-hidden="true" />
        )}
        <span className={`flex flex-none items-center ${node.isSelected ? '' : 'text-fg-muted'}`}>
          {icon}
        </span>
        {/* eslint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/no-static-element-interactions -- the tree takes the keys (treeKeyAction) */}
        <span
          id={domId ? `${domId}-label` : undefined}
          className="ml-1 whitespace-nowrap select-none"
          title={node.nodeTitle}
          onClick={handleOnClick}
        >
          {node.nodeTextElement ?? node.nodeText ?? node.nodeName}
        </span>
      </div>

      {/* Collapsed: out of the accessibility tree and unfocusable, but kept in the DOM for the animation. */}
      <div
        aria-hidden={!node.isExpanded || undefined}
        inert={!node.isExpanded}
        className={`overflow-hidden ${
          node.isExpanded ? "opacity-100 " : "opacity-0 max-h-0 h-0 pointer-events-none"
        } transition-all ease-in-out delay-150 duration-150`}
      >
        {hasChildNodes && (
          <ul role="group" id={domId ? `${domId}-group` : undefined} className="pl-4">
            {node.nodes?.map((childNode) => (
              <TreeViewNode
                key={childNode.id}
                node={childNode}
                settings={settings}
                level={level + 1}
                domIds={domIds}
                activeId={activeId}
                focused={focused}
                onActivate={onActivate}
                onSetExpanded={onSetExpanded}
                onNodeClick={onNodeClick}
              />
            ))}
          </ul>
        )}
      </div>
    </li>
  );
}
