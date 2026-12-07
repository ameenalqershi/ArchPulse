// SPDX-License-Identifier: Apache-2.0
import { describe, expect, it } from 'vitest';
import { breadcrumb, childrenOf, edgesWithin, exportMermaid, relatedEdges, rootNode } from './graph';
import type { GraphNode, GraphEdge, GraphSnapshot, SourceEvidence } from './graph';

const evidence: SourceEvidence = {
  revision: 'rev-1', relativeFile: 'src/Example.cs', line: 17, column: 3, kind: 'Static'
};
const node = (symbolId: string, kind: GraphNode['kind'], parentSymbolId: string | null,
  label = symbolId): GraphNode => ({ symbolId, kind, parentSymbolId, label, evidence });
const edge = (edgeId: string, fromSymbolId: string, toSymbolId: string,
  relation = 'Calls'): GraphEdge => ({ edgeId, fromSymbolId, toSymbolId, relation, evidence });
const snapshot = (nodes: GraphNode[] = [], edges: GraphEdge[] = []): GraphSnapshot =>
  ({ project: 'Example', revision: 'rev-1', nodes, edges, diagnostics: [] });

describe('graph presentation boundaries', () => {
  it('returns no fabricated root, children, trail or edges for an empty graph', () => {
    const g = snapshot();
    expect(rootNode(g)).toBeUndefined();
    expect(childrenOf(g, 'missing')).toEqual([]);
    expect(breadcrumb(g, 'missing')).toEqual([]);
    expect(relatedEdges(g, 'missing')).toEqual([]);
    expect(edgesWithin(g, [])).toEqual([]);
  });

  it('prefers a parentless solution to a preceding unrelated root', () => {
    const g = snapshot([node('orphan', 'Class', null), node('s', 'Solution', null)]);
    expect(rootNode(g)?.symbolId).toBe('s');
  });

  it('falls back to a parentless node and never chooses a nested solution', () => {
    const g = snapshot([node('nested', 'Solution', 'p'), node('p', 'Project', null)]);
    expect(rootNode(g)?.symbolId).toBe('p');
    expect(rootNode(snapshot([node('nested', 'Solution', 'missing')]))).toBeUndefined();
  });

  it('preserves leaf identity but does not substitute a different node for a missing selection', () => {
    const leaf = node('m', 'Method', 'p');
    const g = snapshot([node('p', 'Project', null), leaf]);
    expect(childrenOf(g, 'm')).toEqual([leaf]);
    expect(childrenOf(g, 'M')).toEqual([]);
  });

  it('sorts immediate children by kind and identity without including grandchildren or mutating nodes', () => {
    const g = snapshot([node('p', 'Project', null), node('z', 'Method', 'p'),
      node('b', 'Class', 'p'), node('a', 'Class', 'p'), node('inner', 'Method', 'a')]);
    const before = JSON.stringify(g);
    expect(childrenOf(g, 'p').map(n => n.symbolId)).toEqual(['a', 'b', 'z']);
    expect(JSON.stringify(g)).toBe(before);
  });

  it('retains the known trail for a missing ancestor without inventing it', () => {
    const g = snapshot([node('c', 'Class', 'missing'), node('m', 'Method', 'c')]);
    expect(breadcrumb(g, 'm').map(n => n.symbolId)).toEqual(['c', 'm']);
    expect(breadcrumb(g, 'missing')).toEqual([]);
  });

  it.each([
    [snapshot([node('a', 'Class', 'a')]), 'a'],
    [snapshot([node('a', 'Class', 'b'), node('b', 'Class', 'a')]), 'a']
  ] as const)('rejects cyclic canonical ancestry', (g, id) => {
    expect(() => breadcrumb(g, id)).toThrow('Cycle in canonical graph hierarchy');
  });

  it('returns sorted incoming and outgoing edges, preserving evidence and excluding unrelated edges', () => {
    const g = snapshot([], [edge('z', 'a', 'b'), edge('x', 'c', 'd'), edge('a', 'b', 'a')]);
    expect(relatedEdges(g, 'a')).toEqual([g.edges[2], g.edges[0]]);
    expect(relatedEdges(g, 'A')).toEqual([]);
    expect(relatedEdges(g, 'a')[0]?.evidence).toEqual(evidence);
    expect(g.edges.map(e => e.edgeId)).toEqual(['z', 'x', 'a']);
  });

  it('requires both endpoints in the visible scope, including correct self-loop handling', () => {
    const a = node('a', 'Class', null), b = node('b', 'Class', null);
    const g = snapshot([a, b], [edge('ab', 'a', 'b'), edge('ba', 'b', 'a'),
      edge('aa', 'a', 'a'), edge('external', 'a', 'outside')]);
    expect(edgesWithin(g, [a])).toEqual([g.edges[2]]);
    expect(edgesWithin(g, [a, b])).toEqual(g.edges.slice(0, 3));
    expect(edgesWithin(g, [])).toEqual([]);
  });

  it('exports an empty selection without inventing node or edge definitions', () => {
    expect(exportMermaid(snapshot(), [])).toBe(
      'flowchart TD\n%% Node identity mapping (exact ArchPulse GraphRef):');
  });

  it('exports stable exact IDs for reordered visible nodes and excludes off-scope edges', () => {
    const a = node('a', 'Class', null, 'Same label'), b = node('b', 'Class', null, 'Same label');
    const c = node('outside', 'Class', null);
    const g = snapshot([a, b, c], [edge('ab', 'a', 'b', 'DependsOn'), edge('bc', 'b', 'outside')]);
    const selection = [b, a];
    const before = JSON.stringify(g);
    const out = exportMermaid(g, selection);
    expect(out).toBe(exportMermaid(g, [a, b]));
    expect(out).toContain('n0 -->|"DependsOn"| n1');
    expect(out).toContain('%% n0 = a');
    expect(out).toContain('%% n1 = b');
    expect(out).not.toContain('outside');
    expect(selection).toEqual([b, a]);
    expect(JSON.stringify(g)).toBe(before);
  });

  it('escapes angle brackets and line breaks in labels and edge relations', () => {
    const a = node('a', 'Class', null, 'A <tag>\nnext');
    const b = node('b', 'Class', null);
    const out = exportMermaid(snapshot([a, b], [edge('ab', 'a', 'b', 'R <type>\nnext')]), [a, b]);
    expect(out).toContain('A &lt;tag&gt; next');
    expect(out).toContain('R &lt;type&gt; next');
    expect(out).not.toContain('<tag>');
    expect(out).not.toContain('<type>');
  });
});
