// SPDX-License-Identifier: Apache-2.0
using ArchPulse.Graph;

namespace ArchPulse.Guardian;

/// <summary>
/// Experimental, local-only and exact-revision edge bundling. Policy findings are
/// caller-supplied, not authenticated approval or proof of policy completeness.
/// Never use these summaries as an authorization or enforcement decision.
/// </summary>
public static class AggregatedBoundaryPlanner
{
    public const int MaxScanEdges = 100_000;
    public const int MaxScanNodes = 250_000;
    public const int MaxPolicyFindings = 200_000;
    public const int MaxGroups = 500;
    public const int MaxPageSize = 100;
    public const int WitnessPreviewSize = 20;
    public const string AccessStatus = "AuthorizationNotEvaluated";

    public static AggregatedBoundaryPlan Plan(GraphSnapshot graph, string scopeSymbolId,
        IReadOnlyCollection<ArchitectureFinding>? findings = null, int maxScanEdges = MaxScanEdges,
        int maxScanNodes = MaxScanNodes, int maxPolicyFindings = MaxPolicyFindings)
    {
        if (maxPolicyFindings is < 1 or > MaxPolicyFindings)
            throw new ArgumentOutOfRangeException(nameof(maxPolicyFindings));
        if (findings is not null && findings.Count > maxPolicyFindings)
            throw new InvalidOperationException("Boundary policy finding budget exceeded.");
        var boundaries = Index(graph, scopeSymbolId, maxScanEdges, maxScanNodes);
        // An empty caller-supplied collection is not evidence that any policy was evaluated.
        bool hasPolicyEvidence = findings is { Count: > 0 };
        var policy = ValidateFindings(graph, findings);
        var grouped = boundaries.GroupBy(w => w.Key)
            .OrderBy(g => g.Key.Direction, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Relation, StringComparer.Ordinal)
            .ThenBy(g => g.Key.ExternalScopeSymbolId, StringComparer.Ordinal)
            .Select(g =>
            {
                var entries = g.OrderBy(w => w.Edge.EdgeId, StringComparer.Ordinal).ToArray();
                var withFindings = entries.Select(w => (w.Edge.EdgeId,
                    Findings: policy.GetValueOrDefault(w.Edge.EdgeId) ?? [])).ToArray();
                // A receipt for another bundle, or only an unscoped finding,
                // cannot establish even the unverified violation counts here.
                int edgesWithCallerFindings = withFindings.Count(x => x.Findings.Length > 0);
                bool groupHasFindings = edgesWithCallerFindings > 0;
                var evidenceCounts = Enum.GetValues<EvidenceKind>().Select(kind =>
                    new GraphEvidenceModeCount(kind, entries.Count(w => w.Edge.Evidence.Kind == kind)))
                    .ToArray();
                return new AggregatedBoundaryEdge(
                    g.Key, entries.Length, evidenceCounts,
                    edgesWithCallerFindings, entries.Length - edgesWithCallerFindings,
                    groupHasFindings ? "CallerSuppliedFindingsUnverified" : "NotEvaluated",
                    groupHasFindings ? withFindings.Count(x =>
                        x.Findings.Any(f => f.Outcome == RuleOutcome.Violation)) : null,
                    groupHasFindings ? withFindings.Count(x =>
                        x.Findings.Any(f => f.Outcome == RuleOutcome.Violation &&
                            f.Severity == RuleSeverity.Blocker)) : null,
                    groupHasFindings ? withFindings.Count(x =>
                        x.Findings.Any(f => f.Outcome == RuleOutcome.Waived)) : null,
                    groupHasFindings ? withFindings.Count(x =>
                        x.Findings.Any(f => f.Outcome == RuleOutcome.Unknown)) : null,
                    entries.Take(WitnessPreviewSize).Select(w => w.Edge.EdgeId).ToArray(),
                    entries.Length > WitnessPreviewSize);
            }).ToArray();
        return new AggregatedBoundaryPlan(AggregatedBoundaryPlan.ContractSchema,
            graph.Project, graph.Revision, scopeSymbolId, AccessStatus,
            maxScanEdges, boundaries.Count, grouped,
            hasPolicyEvidence ? findings!.Count(f => f.EdgeId is null) : null,
            hasPolicyEvidence ? findings!.Count(f =>
                f.EdgeId is null && f.Severity == RuleSeverity.Blocker) : null,
            "NoAuthenticatedPolicyCoverageOrTenantPermissions");
    }

    /// <summary>
    /// Enumerates actual source edges in one bundle by stable EdgeId cursor.
    /// The cursor is local and untrusted; never use it as a signed access token.
    /// </summary>
    public static AggregatedBoundaryWitnessPage WitnessesPage(
        GraphSnapshot graph, string scopeSymbolId, AggregatedBoundaryKey key,
        int pageSize = 50, string? afterEdgeId = null, int maxScanEdges = MaxScanEdges,
        int maxScanNodes = MaxScanNodes)
    {
        if (pageSize is < 1 or > MaxPageSize)
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (afterEdgeId is not null &&
            (string.IsNullOrWhiteSpace(afterEdgeId) || afterEdgeId.Length > 2048))
            throw new ArgumentException("Invalid local boundary witness cursor.", nameof(afterEdgeId));
        var entries = Index(graph, scopeSymbolId, maxScanEdges, maxScanNodes)
            .Where(w => w.Key == key).OrderBy(w => w.Edge.EdgeId, StringComparer.Ordinal).ToArray();
        if (entries.Length == 0)
            throw new KeyNotFoundException("Boundary bundle not found at this revision.");
        int start = 0;
        if (afterEdgeId is not null)
        {
            int found = Array.FindIndex(entries, w =>
                string.Equals(w.Edge.EdgeId, afterEdgeId, StringComparison.Ordinal));
            if (found == -1)
                throw new ArgumentException("Cursor is not a witness in this boundary bundle.",
                    nameof(afterEdgeId));
            start = found + 1;
        }
        var page = entries.Skip(start).Take(pageSize).Select(w => w.Edge).ToArray();
        bool hasMore = start + page.Length < entries.Length;
        return new AggregatedBoundaryWitnessPage(
            AggregatedBoundaryWitnessPage.ContractSchema, graph.Project, graph.Revision,
            scopeSymbolId, key, AccessStatus, entries.Length, page,
            hasMore, hasMore ? page[^1].EdgeId : null);
    }

    private static List<BoundaryWitness> Index(
        GraphSnapshot graph, string scopeSymbolId, int maxScanEdges, int maxScanNodes)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (string.IsNullOrWhiteSpace(scopeSymbolId) || scopeSymbolId.Length > 2048)
            throw new ArgumentException("Exact bounded canonical scope required.", nameof(scopeSymbolId));
        if (maxScanEdges is < 1 or > MaxScanEdges)
            throw new ArgumentOutOfRangeException(nameof(maxScanEdges));
        if (maxScanNodes is < 1 or > MaxScanNodes)
            throw new ArgumentOutOfRangeException(nameof(maxScanNodes));
        if (graph.Nodes is null || graph.Nodes.Count > maxScanNodes)
            throw new InvalidOperationException("Boundary node scan budget exceeded.");
        if (graph.Edges is null || graph.Edges.Count > maxScanEdges)
            throw new InvalidOperationException("Boundary scan budget exceeded.");
        GraphSnapshotStore.Validate(graph);
        var nodes = graph.Nodes.ToDictionary(n => n.SymbolId, StringComparer.Ordinal);
        if (!nodes.ContainsKey(scopeSymbolId))
            throw new KeyNotFoundException("Canonical scope not present in the requested revision.");
        var children = graph.Nodes.Where(n => n.ParentSymbolId is not null)
            .ToLookup(n => n.ParentSymbolId!, n => n.SymbolId, StringComparer.Ordinal);
        var inside = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(scopeSymbolId);
        while (pending.TryPop(out var id))
        {
            if (!inside.Add(id)) continue;
            foreach (var child in children[id]) pending.Push(child);
        }
        // Reuse nearest-project ownership across sibling witnesses instead of
        // walking deep canonical parent chains independently for every edge.
        // GraphSnapshotStore.Validate has already rejected canonical cycles.
        var externalProjects = new Dictionary<string, string>(StringComparer.Ordinal);
        string ExternalScope(string id)
        {
            if (externalProjects.TryGetValue(id, out var resolved))
                return resolved;
            var path = new List<string>();
            string cursor = id;
            while (!externalProjects.TryGetValue(cursor, out resolved))
            {
                var node = nodes[cursor];
                if (node.Kind == GraphNodeKind.Project || node.ParentSymbolId is null)
                {
                    resolved = cursor;
                    externalProjects[cursor] = resolved;
                    break;
                }
                path.Add(cursor);
                cursor = node.ParentSymbolId!;
            }
            foreach (var symbol in path)
                externalProjects.Add(symbol, resolved);
            return resolved;
        }
        var result = new List<BoundaryWitness>();
        var groupKeys = new HashSet<AggregatedBoundaryKey>();
        foreach (var edge in graph.Edges)
        {
            bool from = inside.Contains(edge.FromSymbolId);
            bool to = inside.Contains(edge.ToSymbolId);
            if (from == to) continue;
            // A returned witness ID must also be usable as the next page cursor.
            // Fail the entire projection rather than publishing a page that cannot resume.
            if (edge.EdgeId.Length > 2048)
                throw new InvalidOperationException("Boundary witness ID exceeds local cursor budget.");
            string externalId = from ? edge.ToSymbolId : edge.FromSymbolId;
            var key = new AggregatedBoundaryKey(from ? "Outbound" : "Inbound",
                edge.Relation, ExternalScope(externalId));
            if (groupKeys.Add(key) && groupKeys.Count > MaxGroups)
                throw new InvalidOperationException("Boundary aggregation group budget exceeded.");
            result.Add(new BoundaryWitness(key, edge));
        }
        return result;
    }

    private static Dictionary<string, ArchitectureFinding[]> ValidateFindings(
        GraphSnapshot graph, IReadOnlyCollection<ArchitectureFinding>? findings)
    {
        var result = new Dictionary<string, ArchitectureFinding[]>(StringComparer.Ordinal);
        if (findings is null) return result;
        var edges = graph.Edges.ToDictionary(e => e.EdgeId, StringComparer.Ordinal);
        foreach (var f in findings)
        {
            if (f is null || string.IsNullOrWhiteSpace(f.RuleId) ||
                string.IsNullOrWhiteSpace(f.RuleVersion) || !Enum.IsDefined(f.Severity) ||
                !Enum.IsDefined(f.Outcome))
                throw new ArgumentException("Policy finding fields are invalid.", nameof(findings));
            if (f.EdgeId is null)
            {
                // A global/unevaluated policy finding has no source-edge identity.
                // A partially populated witness must not evade the exact-edge check.
                if (f.FromSymbolId is not null || f.ToSymbolId is not null ||
                    f.Evidence is not null)
                    throw new ArgumentException("Unscoped policy finding has source-edge fields.",
                        nameof(findings));
                continue;
            }
            if (!edges.TryGetValue(f.EdgeId, out var source) ||
                f.FromSymbolId != source.FromSymbolId ||
                f.ToSymbolId != source.ToSymbolId ||
                f.Evidence != source.Evidence)
                throw new ArgumentException("Policy finding does not bind to an exact source edge.",
                    nameof(findings));
        }
        foreach (var g in findings.Where(f => f.EdgeId is not null).GroupBy(f => f.EdgeId!,
            StringComparer.Ordinal))
            result.Add(g.Key, g.ToArray());
        return result;
    }

    private sealed record BoundaryWitness(AggregatedBoundaryKey Key, GraphEdge Edge);
}

public sealed record AggregatedBoundaryKey(
    string Direction, string Relation, string ExternalScopeSymbolId);

public sealed record AggregatedBoundaryEdge(
    AggregatedBoundaryKey Key, int SourceEdgeCount,
    IReadOnlyList<GraphEvidenceModeCount> EvidenceCounts,
    int EdgesWithCallerFindingsCount, int EdgesWithoutCallerFindingsCount,
    string PolicyEvidenceStatus, int? ViolationEdgeCount, int? BlockingViolationEdgeCount,
    int? WaivedEdgeCount, int? UnknownPolicyEdgeCount,
    IReadOnlyList<string> PreviewWitnessEdgeIds, bool HasMoreWitnesses);

public sealed record AggregatedBoundaryPlan(
    string Schema, string Project, string Revision, string ScopeSymbolId,
    string AccessStatus, int MaxScanEdges, int TotalBoundaryEdges,
    IReadOnlyList<AggregatedBoundaryEdge> Bundles,
    int? UnscopedPolicyFindingsCount, int? UnscopedBlockerFindingsCount,
    string TrustLimitation)
{
    public const string ContractSchema = "archpulse.local-aggregated-boundaries/v1";
}

public sealed record AggregatedBoundaryWitnessPage(
    string Schema, string Project, string Revision, string ScopeSymbolId,
    AggregatedBoundaryKey Key, string AccessStatus, int TotalWitnesses,
    IReadOnlyList<GraphEdge> Witnesses, bool HasMore, string? NextAfterEdgeId)
{
    public const string ContractSchema = "archpulse.local-aggregated-boundary-witnesses/v1";
}
