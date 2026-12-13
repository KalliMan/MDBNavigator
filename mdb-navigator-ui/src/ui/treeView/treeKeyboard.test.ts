import { describe, expect, it } from 'vitest'
import { treeKeyAction, visibleTreeNodes, type VisibleTreeNode } from './treeKeyboard'
import type { TreeViewNodeData } from './TreeViewNodeData'

function node(id: string, extra: Partial<TreeViewNodeData> = {}): TreeViewNodeData {
  return { id, nodeName: id, ...extra }
}

// root
//   a (expanded)
//     a1
//     a2 (collapsed, has children)
//       a2x
//   b (collapsed, has children)
//     b1
//   c
const tree = node('root', {
  isExpanded: true,
  nodes: [
    node('a', { isExpanded: true, nodes: [node('a1'), node('a2', { nodes: [node('a2x')] })] }),
    node('b', { nodes: [node('b1')] }),
    node('c'),
  ],
})

describe('visibleTreeNodes', () => {
  it('leaves out the children of collapsed nodes', () => {
    expect(visibleTreeNodes(tree, true).map(n => n.id)).toEqual(['root', 'a', 'a1', 'a2', 'b', 'c'])
  })

  it('without the root, its children are the top level', () => {
    const nodes = visibleTreeNodes(tree, false)

    expect(nodes.map(n => n.id)).toEqual(['a', 'a1', 'a2', 'b', 'c'])
    expect(nodes[0]).toEqual({ id: 'a', parentId: null, level: 1, hasChildren: true, isExpanded: true })
  })

  it('does not need the root to be expanded when it is not shown', () => {
    const collapsedRoot = { ...tree, isExpanded: false }

    expect(visibleTreeNodes(collapsedRoot, false).map(n => n.id)).toEqual(['a', 'a1', 'a2', 'b', 'c'])
    expect(visibleTreeNodes(collapsedRoot, true).map(n => n.id)).toEqual(['root'])
  })

  it('gives parent ids, levels and the children flag', () => {
    const nodes = visibleTreeNodes(tree, true)
    const byId = (id: string): VisibleTreeNode => nodes.find(n => n.id === id)!

    expect(byId('root')).toEqual({ id: 'root', parentId: null, level: 1, hasChildren: true, isExpanded: true })
    expect(byId('a1')).toEqual({ id: 'a1', parentId: 'a', level: 3, hasChildren: false, isExpanded: false })
    expect(byId('a2')).toEqual({ id: 'a2', parentId: 'a', level: 3, hasChildren: true, isExpanded: false })
  })

  it('counts a node with a loader child as having children', () => {
    const lazy = node('lazy', { nodes: [node('lazy-loader')] })

    expect(visibleTreeNodes(lazy, true)[0].hasChildren).toBe(true)
  })

  it('has no nodes for a hidden root without children', () => {
    expect(visibleTreeNodes(node('empty'), false)).toEqual([])
  })
})

describe('treeKeyAction', () => {
  const nodes = visibleTreeNodes(tree, false) // a, a1, a2, b, c
  const key = (active: string | null, k: string, shift = false) => treeKeyAction(nodes, active, k, shift)

  it('moves down and up, and stays at the ends', () => {
    expect(key('a', 'ArrowDown')).toEqual({ kind: 'move', id: 'a1' })
    expect(key('a2', 'ArrowDown')).toEqual({ kind: 'move', id: 'b' })
    expect(key('c', 'ArrowDown')).toEqual({ kind: 'move', id: 'c' })
    expect(key('c', 'ArrowUp')).toEqual({ kind: 'move', id: 'b' })
    expect(key('a', 'ArrowUp')).toEqual({ kind: 'move', id: 'a' })
  })

  it('goes to the first and last node', () => {
    expect(key('b', 'Home')).toEqual({ kind: 'move', id: 'a' })
    expect(key('b', 'End')).toEqual({ kind: 'move', id: 'c' })
  })

  it('ArrowRight expands a collapsed node', () => {
    expect(key('b', 'ArrowRight')).toEqual({ kind: 'expand', id: 'b' })
  })

  it('ArrowRight moves into an expanded node', () => {
    expect(key('a', 'ArrowRight')).toEqual({ kind: 'move', id: 'a1' })
  })

  it('ArrowRight does nothing on a leaf', () => {
    expect(key('a1', 'ArrowRight')).toEqual({ kind: 'move', id: 'a1' })
    expect(key('c', 'ArrowRight')).toEqual({ kind: 'move', id: 'c' })
  })

  it('ArrowLeft collapses an expanded node', () => {
    expect(key('a', 'ArrowLeft')).toEqual({ kind: 'collapse', id: 'a' })
  })

  it('ArrowLeft moves to the parent from a leaf or a collapsed node', () => {
    expect(key('a1', 'ArrowLeft')).toEqual({ kind: 'move', id: 'a' })
    expect(key('a2', 'ArrowLeft')).toEqual({ kind: 'move', id: 'a' })
  })

  it('ArrowLeft does nothing at the top level when the node is not expanded', () => {
    expect(key('b', 'ArrowLeft')).toEqual({ kind: 'move', id: 'b' })
    expect(key('c', 'ArrowLeft')).toEqual({ kind: 'move', id: 'c' })
  })

  it('Enter, Space, ContextMenu and Shift+F10 open the node', () => {
    expect(key('b', 'Enter')).toEqual({ kind: 'open', id: 'b' })
    expect(key('b', ' ')).toEqual({ kind: 'open', id: 'b' })
    expect(key('b', 'ContextMenu')).toEqual({ kind: 'open', id: 'b' })
    expect(key('b', 'F10', true)).toEqual({ kind: 'open', id: 'b' })
  })

  it('F10 without Shift is not the tree\'s', () => {
    expect(key('b', 'F10')).toBeNull()
  })

  it('returns null for a key that is not the tree\'s', () => {
    expect(key('b', 'a')).toBeNull()
    expect(key('b', 'Tab')).toBeNull()
    expect(key('b', 'Escape')).toBeNull()
  })

  it('counts an unknown or missing active id as the first node', () => {
    expect(key('gone', 'ArrowDown')).toEqual({ kind: 'move', id: 'a1' })
    expect(key(null, 'ArrowDown')).toEqual({ kind: 'move', id: 'a1' })
    expect(key(null, 'Enter')).toEqual({ kind: 'open', id: 'a' })
    expect(key('gone', 'ArrowLeft')).toEqual({ kind: 'collapse', id: 'a' })
  })

  it('returns null without nodes', () => {
    expect(treeKeyAction([], null, 'ArrowDown', false)).toBeNull()
    expect(treeKeyAction([], 'a', 'Enter', false)).toBeNull()
  })
})
