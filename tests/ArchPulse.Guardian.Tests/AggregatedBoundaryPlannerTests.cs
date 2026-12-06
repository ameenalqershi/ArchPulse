// SPDX-License-Identifier: Apache-2.0
using ArchPulse.Graph;
using ArchPulse.Guardian;
using Xunit;

namespace ArchPulse.Guardian.Tests;

public sealed class AggregatedBoundaryPlannerTests
{
    private static GraphSnapshot MakeGraph(int count = 250, string revision = "r1")
    {
        var e = new SourceEvidence(revision, "src/Calls.cs", 5, 2, EvidenceKind.Static);
        var outside = e with { Kind = EvidenceKind.Observed };
        var nodes = new List<GraphNode>
        {
            new("root", GraphNodeKind.Solution, "System", null, e),
            new("inside", GraphNodeKind.Project, "Inside", "root", e),
            new("outside", GraphNodeKind.Project, "Outside", "root", e)
        };
        var edges = new List<GraphEdge>();
        for (int i = 0; i < count; i++)
        {
            string a = $"in:{i:D4}";
            string b = $"out:{i:D4}";
            nodes.Add(new(a, GraphNodeKind.Method, a, "inside", e));
            nodes.Add(new(b, GraphNodeKind.Method, b, "outside", outside));
            edges.Add(new($"call:{i:D4}", a, b, "Calls", e));
        }
        return new GraphSnapshot("Demo", revision, nodes, edges, []);
    }

    private static ArchitectureFinding Finding(GraphEdge edge,
        RuleOutcome outcome = RuleOutcome.Violation,
        RuleSeverity severity = RuleSeverity.Blocker) =>
        new("NO-CALL", "v1", severity, outcome, edge.EdgeId,
            edge.FromSymbolId, edge.ToSymbolId, edge.Evidence, "Test-only local policy finding.");

    [Fact]
    public void Collapse250CallsRetainsAllCountsAndHiddenBlocker()
    {
        var graph = MakeGraph();
        var blocker = Finding(graph.Edges[^1]);
        var summary = AggregatedBoundaryPlanner.Plan(graph, "inside", [blocker]);
        Assert.Equal(AggregatedBoundaryPlan.ContractSchema, summary.Schema);
        Assert.Equal("r1", summary.Revision);
        Assert.Equal(250, summary.TotalBoundaryEdges);
        Assert.Equal("AuthorizationNotEvaluated", summary.AccessStatus);
        var bundle = Assert.Single(summary.Bundles);
        Assert.Equal(new AggregatedBoundaryKey("Outbound", "Calls", "outside"), bundle.Key);
        Assert.Equal(250, bundle.SourceEdgeCount);
        Assert.Equal(1, bundle.EdgesWithCallerFindingsCount);
        Assert.Equal(249, bundle.EdgesWithoutCallerFindingsCount);
        Assert.Equal(250, bundle.EvidenceCounts.Single(x => x.Kind == EvidenceKind.Static).Count);
        Assert.Equal(0, bundle.EvidenceCounts.Single(x => x.Kind == EvidenceKind.Observed).Count);
        Assert.Equal(1, bundle.ViolationEdgeCount);
        Assert.Equal(1, bundle.BlockingViolationEdgeCount);
        Assert.Equal("CallerSuppliedFindingsUnverified", bundle.PolicyEvidenceStatus);
        Assert.Equal(20, bundle.PreviewWitnessEdgeIds.Count);
        Assert.DoesNotContain("call:0249", bundle.PreviewWitnessEdgeIds);
        Assert.True(bundle.HasMoreWitnesses);

        var ids = new List<string>();
        string? cursor = null;
        do
        {
            var page = AggregatedBoundaryPlanner.WitnessesPage(graph, "inside", bundle.Key,
                pageSize: 100, afterEdgeId: cursor);
            Assert.Equal("r1", page.Revision);
            Assert.Equal(250, page.TotalWitnesses);
            Assert.All(page.Witnesses, e => Assert.Equal("r1", e.Evidence.Revision));
            ids.AddRange(page.Witnesses.Select(x => x.EdgeId));
            cursor = page.NextAfterEdgeId;
        } while (cursor is not null);
        Assert.Equal(250, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("call:0000", ids[0]);
        Assert.Equal("call:0249", ids[^1]);
    }

    [Fact]
    public void DoesNotConflateDirectionRelationOrEvidenceModes()
    {
        var graph = MakeGraph(2);
        var e = graph.Edges[0].Evidence;
        graph = graph with
        {
            Edges = graph.Edges.Concat([
                new GraphEdge("incoming", "out:0000", "in:0000", "Calls",
                    e with { Kind = EvidenceKind.Inferred }),
                new GraphEdge("dependency", "in:0000", "out:0000", "DependsOn",
                    e with { Kind = EvidenceKind.Observed }),
                new GraphEdge("internal", "in:0000", "in:0001", "Calls", e),
                new GraphEdge("external", "out:0000", "out:0001", "Calls", e)
            ]).ToArray()
        };
        var result = AggregatedBoundaryPlanner.Plan(graph, "inside");
        Assert.Equal(4, result.TotalBoundaryEdges);
        Assert.Equal(3, result.Bundles.Count);
        Assert.All(result.Bundles, g =>
        {
            Assert.Equal("NotEvaluated", g.PolicyEvidenceStatus);
            Assert.Null(g.ViolationEdgeCount);
            Assert.Null(g.BlockingViolationEdgeCount);
        });
        Assert.Equal(1, result.Bundles.Single(x => x.Key.Direction == "Inbound")
            .EvidenceCounts.Single(x => x.Kind == EvidenceKind.Inferred).Count);
        Assert.Equal(1, result.Bundles.Single(x => x.Key.Relation == "DependsOn")
            .EvidenceCounts.Single(x => x.Kind == EvidenceKind.Observed).Count);
    }

    [Fact]
    public void CountPolicyFindingsPerEdgeNotPerRuleAndKeepUnknownSeparate()
    {
        var graph = MakeGraph(3);
        var edges = graph.Edges;
        var findings = new[]
        {
            Finding(edges[0]), Finding(edges[0]) with { RuleId = "OTHER" },
            Finding(edges[1], RuleOutcome.Unknown),
            Finding(edges[2], RuleOutcome.Waived)
        };
        var bundle = Assert.Single(AggregatedBoundaryPlanner.Plan(graph, "inside", findings).Bundles);
        Assert.Equal(3, bundle.EdgesWithCallerFindingsCount);
        Assert.Equal(0, bundle.EdgesWithoutCallerFindingsCount);
        Assert.Equal(1, bundle.ViolationEdgeCount);
        Assert.Equal(1, bundle.BlockingViolationEdgeCount);
        Assert.Equal(1, bundle.UnknownPolicyEdgeCount);
        Assert.Equal(1, bundle.WaivedEdgeCount);
    }

    [Fact]
    public void RejectInvalidSourcePolicyCursorAndUnsafeBudgets()
    {
        var graph = MakeGraph(3);
        var key = Assert.Single(AggregatedBoundaryPlanner.Plan(graph, "inside").Bundles).Key;
        Assert.Throws<ArgumentException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside",
                [Finding(graph.Edges[0]) with { Evidence = new SourceEvidence(
                    "other", "wrong", 1, 1, EvidenceKind.Static) }]));
        Assert.Throws<ArgumentException>(() =>
            AggregatedBoundaryPlanner.WitnessesPage(graph, "inside", key, afterEdgeId: "absent"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AggregatedBoundaryPlanner.WitnessesPage(graph, "inside", key, pageSize: 101));
        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside", maxScanEdges: 2));
        Assert.Throws<KeyNotFoundException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "unknown"));
        var broken = graph with
        {
            Nodes = graph.Nodes.Select(n => n.SymbolId == "root"
                ? n with { ParentSymbolId = "in:0000" } : n).ToArray()
        };
        Assert.Throws<InvalidDataException>(() =>
            AggregatedBoundaryPlanner.Plan(broken, "inside"));
    }

    [Fact]
    public void ActualGuardianEvaluationSurfacesBlockingFindingInSourceBundle()
    {
        var e = new SourceEvidence("r1", "Service.cs", 8, 4, EvidenceKind.Static);
        var graph = new GraphSnapshot("Demo", "r1",
        [
            new("solution", GraphNodeKind.Solution, "Demo", null, e),
            new("project:Inside", GraphNodeKind.Project, "Inside", "solution", e),
            new("project:Outside", GraphNodeKind.Project, "Outside", "solution", e),
            new("Inside::M:Caller", GraphNodeKind.Method, "Caller", "project:Inside", e),
            new("Outside::M:Callee", GraphNodeKind.Method, "Callee", "project:Outside", e)
        ],
        [new("call:1", "Inside::M:Caller", "Outside::M:Callee", "Calls", e)], []);
        var findings = ArchitectureGuardian.Evaluate(graph,
            [new ForbiddenDependencyRule("NO-CROSS-CALL", "v1", "Inside", "Outside",
                "Calls", RuleSeverity.Blocker)]);
        Assert.Equal(RuleOutcome.Violation, Assert.Single(findings).Outcome);
        var bundle = Assert.Single(
            AggregatedBoundaryPlanner.Plan(graph, "project:Inside", findings).Bundles);
        Assert.Equal(1, bundle.SourceEdgeCount);
        Assert.Equal(1, bundle.ViolationEdgeCount);
        Assert.Equal(1, bundle.BlockingViolationEdgeCount);
        Assert.Equal("call:1", Assert.Single(bundle.PreviewWitnessEdgeIds));
        var unevaluated = ArchitectureGuardian.Evaluate(graph,
            [new ForbiddenDependencyRule("MISSING", "v1", "Inside", "Unknown",
                "Calls", RuleSeverity.Blocker)]);
        var unresolved = AggregatedBoundaryPlanner.Plan(graph, "project:Inside", unevaluated);
        Assert.Equal(1, unresolved.UnscopedPolicyFindingsCount);
        Assert.Equal(1, unresolved.UnscopedBlockerFindingsCount);
        Assert.Equal("NotEvaluated", Assert.Single(unresolved.Bundles).PolicyEvidenceStatus);
        Assert.Null(Assert.Single(unresolved.Bundles).BlockingViolationEdgeCount);
    }

    [Fact]
    public void RejectMoreThan500DistinctBoundaryGroupsInsteadOfSilentlyDroppingThem()
    {
        var graph = MakeGraph(501);
        graph = graph with
        {
            Edges = graph.Edges.Select((edge, i) =>
                edge with { Relation = $"Relation:{i:D4}" }).ToArray()
        };
        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside"));
    }

    [Fact]
    public void UnscopedPolicyFindingsCannotSmuggleInvalidMetadataOrPartialEdgeIdentity()
    {
        var graph = MakeGraph(1);
        var unresolved = new ArchitectureFinding("MISSING-PROJECT", "v1",
            RuleSeverity.Blocker, RuleOutcome.NotEvaluated,
            null, null, null, null, "Project is not indexed.");
        var projection = AggregatedBoundaryPlanner.Plan(graph, "inside", [unresolved]);
        Assert.Equal(1, projection.UnscopedPolicyFindingsCount);
        Assert.Equal(1, projection.UnscopedBlockerFindingsCount);

        Assert.Throws<ArgumentException>(() => AggregatedBoundaryPlanner.Plan(graph,
            "inside", [unresolved with { RuleId = "" }]));
        Assert.Throws<ArgumentException>(() => AggregatedBoundaryPlanner.Plan(graph,
            "inside", [unresolved with { RuleVersion = " " }]));
        Assert.Throws<ArgumentException>(() => AggregatedBoundaryPlanner.Plan(graph,
            "inside", [unresolved with { Severity = (RuleSeverity)999 }]));
        Assert.Throws<ArgumentException>(() => AggregatedBoundaryPlanner.Plan(graph,
            "inside", [unresolved with { Outcome = (RuleOutcome)999 }]));
        Assert.Throws<ArgumentException>(() => AggregatedBoundaryPlanner.Plan(graph,
            "inside", [unresolved with { FromSymbolId = "in:0000" }]));
        Assert.Throws<ArgumentException>(() => AggregatedBoundaryPlanner.Plan(graph,
            "inside", [unresolved with { ToSymbolId = "out:0000" }]));
        Assert.Throws<ArgumentException>(() => AggregatedBoundaryPlanner.Plan(graph,
            "inside", [unresolved with { Evidence = graph.Edges[0].Evidence }]));
    }

    [Fact]
    public void OversizedSourceEdgeIdFailsBeforeCreatingAnUnusableWitnessCursor()
    {
        var graph = MakeGraph(2);
        var key = Assert.Single(AggregatedBoundaryPlanner.Plan(graph, "inside").Bundles).Key;
        var oversized = graph with
        {
            Edges = graph.Edges.Select((e, i) =>
                i == 0 ? e with { EdgeId = new string('x', 2049) } : e).ToArray()
        };

        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.Plan(oversized, "inside"));
        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.WitnessesPage(oversized, "inside", key, pageSize: 1));

        // The exact limit is accepted and its returned cursor is usable.
        var atLimit = graph with
        {
            Edges = graph.Edges.Select((e, i) =>
                i == 0 ? e with { EdgeId = new string('a', 2048) } : e).ToArray()
        };
        var limitedKey = Assert.Single(AggregatedBoundaryPlanner.Plan(atLimit, "inside").Bundles).Key;
        var page = AggregatedBoundaryPlanner.WitnessesPage(atLimit, "inside", limitedKey, 1);
        Assert.True(page.HasMore);
        Assert.Equal(new string('a', 2048), page.NextAfterEdgeId);
        Assert.Single(AggregatedBoundaryPlanner.WitnessesPage(atLimit, "inside",
            limitedKey, 1, page.NextAfterEdgeId).Witnesses);
    }

    [Fact]
    public void EmptyPolicyReceiptDoesNotClaimZeroViolationsOrSuccessfulEvaluation()
    {
        var graph = MakeGraph(2);
        var absent = AggregatedBoundaryPlanner.Plan(graph, "inside");
        var empty = AggregatedBoundaryPlanner.Plan(graph, "inside",
            Array.Empty<ArchitectureFinding>());

        foreach (var plan in new[] { absent, empty })
        {
            var bundle = Assert.Single(plan.Bundles);
            Assert.Equal("NotEvaluated", bundle.PolicyEvidenceStatus);
            Assert.Equal(0, bundle.EdgesWithCallerFindingsCount);
            Assert.Equal(2, bundle.EdgesWithoutCallerFindingsCount);
            Assert.Null(bundle.ViolationEdgeCount);
            Assert.Null(bundle.BlockingViolationEdgeCount);
            Assert.Null(bundle.WaivedEdgeCount);
            Assert.Null(bundle.UnknownPolicyEdgeCount);
            Assert.Null(plan.UnscopedPolicyFindingsCount);
            Assert.Null(plan.UnscopedBlockerFindingsCount);
            Assert.Equal("AuthorizationNotEvaluated", plan.AccessStatus);
            Assert.Equal(2, plan.TotalBoundaryEdges);
        }

        var realReceipt = AggregatedBoundaryPlanner.Plan(graph, "inside",
            [Finding(graph.Edges[1])]);
        Assert.Equal("CallerSuppliedFindingsUnverified",
            Assert.Single(realReceipt.Bundles).PolicyEvidenceStatus);
        Assert.Equal(1, Assert.Single(realReceipt.Bundles).BlockingViolationEdgeCount);
    }

    [Fact]
    public void NodeAndPolicyFindingBudgetsFailClosedWithoutSilentlyTruncating()
    {
        var graph = MakeGraph(3); // root, two projects, six endpoints = nine nodes
        Assert.Equal(9, graph.Nodes.Count);
        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside", maxScanNodes: 8));
        var key = Assert.Single(AggregatedBoundaryPlanner.Plan(graph, "inside",
            maxScanNodes: 9).Bundles).Key;
        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.WitnessesPage(graph, "inside", key,
                maxScanNodes: 8));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside", maxScanNodes: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AggregatedBoundaryPlanner.WitnessesPage(graph, "inside", key,
                maxScanNodes: AggregatedBoundaryPlanner.MaxScanNodes + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside", maxPolicyFindings: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside",
                maxPolicyFindings: AggregatedBoundaryPlanner.MaxPolicyFindings + 1));

        var findings = graph.Edges.Select(e => Finding(e)).ToArray();
        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside", findings,
                maxPolicyFindings: 2));
        var accepted = AggregatedBoundaryPlanner.Plan(graph, "inside", findings,
            maxPolicyFindings: 3);
        Assert.Equal(3, Assert.Single(accepted.Bundles).BlockingViolationEdgeCount);
    }

    [Fact]
    public void DeepCanonicalOwnersAreGroupedByNearestExternalProject()
    {
        var evidence = new SourceEvidence("r1", "Deep.cs", 4, 1, EvidenceKind.Static);
        var nodes = new List<GraphNode>
        {
            new("root", GraphNodeKind.Solution, "Root", null, evidence),
            new("inside", GraphNodeKind.Project, "Inside", "root", evidence),
            new("outside-a", GraphNodeKind.Project, "Outside A", "root", evidence),
            new("outside-b", GraphNodeKind.Project, "Outside B", "root", evidence)
        };
        string parent = "outside-a";
        for (int i = 0; i < 2048; i++)
        {
            var id = $"ancestor:{i:D4}";
            nodes.Add(new GraphNode(id, GraphNodeKind.Method, id, parent, evidence));
            parent = id;
        }

        var edges = new List<GraphEdge>();
        for (int i = 0; i < 300; i++)
        {
            var id = $"leaf:{i:D4}";
            nodes.Add(new GraphNode(id, GraphNodeKind.Method, id, parent, evidence));
            edges.Add(new GraphEdge($"cross:{i:D4}", "inside", id, "Calls", evidence));
        }
        edges.Add(new GraphEdge("incoming", "outside-b", "inside", "Calls", evidence));
        var graph = new GraphSnapshot("Demo", "r1", nodes, edges, []);
        var plan = AggregatedBoundaryPlanner.Plan(graph, "inside",
            maxScanNodes: nodes.Count);

        Assert.Equal(301, plan.TotalBoundaryEdges);
        Assert.Equal(2, plan.Bundles.Count);
        var outbound = Assert.Single(plan.Bundles, x =>
            x.Key.Direction == "Outbound" &&
            x.Key.ExternalScopeSymbolId == "outside-a");
        Assert.Equal(300, outbound.SourceEdgeCount);
        Assert.Equal(300, outbound.EvidenceCounts.Single(x =>
            x.Kind == EvidenceKind.Static).Count);
        var inbound = Assert.Single(plan.Bundles, x =>
            x.Key.Direction == "Inbound" &&
            x.Key.ExternalScopeSymbolId == "outside-b");
        Assert.Equal(1, inbound.SourceEdgeCount);

        // A receipt attached to only one bundle must not make another bundle
        // appear evaluated or risk-free merely because the caller supplied a list.
        var withOneFinding = AggregatedBoundaryPlanner.Plan(graph, "inside",
            [Finding(edges[0])], maxScanNodes: nodes.Count);
        Assert.Equal(1, Assert.Single(withOneFinding.Bundles, x =>
            x.Key.Direction == "Outbound").BlockingViolationEdgeCount);
        var unevaluatedInbound = Assert.Single(withOneFinding.Bundles, x =>
            x.Key.Direction == "Inbound");
        Assert.Equal("NotEvaluated", unevaluatedInbound.PolicyEvidenceStatus);
        Assert.Null(unevaluatedInbound.BlockingViolationEdgeCount);
        Assert.Null(unevaluatedInbound.ViolationEdgeCount);

        var first = AggregatedBoundaryPlanner.WitnessesPage(graph, "inside",
            outbound.Key, pageSize: 100, maxScanNodes: nodes.Count);
        Assert.True(first.HasMore);
        Assert.Equal(100, first.Witnesses.Count);
        Assert.All(first.Witnesses, edge =>
            Assert.StartsWith("cross:", edge.EdgeId));
    }

    [Fact]
    public void PersistedRevisionGuardianFindingsAndBoundaryPagesPreserveSourceProvenance()
    {
        const string revision = "source-build-456";
        var staticEvidence = new SourceEvidence(revision, "Billing/Calls.cs", 42, 2,
            EvidenceKind.Static);
        var inferredEvidence = staticEvidence with { Kind = EvidenceKind.Inferred };
        var nodes = new List<GraphNode>
        {
            new("solution:Billing", GraphNodeKind.Solution, "Billing", null, staticEvidence),
            new("project:Billing.Service", GraphNodeKind.Project, "Billing.Service",
                "solution:Billing", staticEvidence),
            new("project:Billing.Contracts", GraphNodeKind.Project, "Billing.Contracts",
                "solution:Billing", staticEvidence)
        };
        var edges = new List<GraphEdge>();
        for (int i = 0; i < 250; i++)
        {
            string caller = $"Billing.Service::M:Caller{i:D4}";
            string callee = $"Billing.Contracts::M:Callee{i:D4}";
            var evidence = i == 249 ? staticEvidence : inferredEvidence;
            nodes.Add(new GraphNode(caller, GraphNodeKind.Method, caller,
                "project:Billing.Service", evidence));
            nodes.Add(new GraphNode(callee, GraphNodeKind.Method, callee,
                "project:Billing.Contracts", evidence));
            edges.Add(new GraphEdge($"call:{i:D4}", caller, callee, "Calls", evidence));
        }
        var snapshot = new GraphSnapshot("Billing", revision, nodes, edges, []);
        string directory = Path.Combine(Path.GetTempPath(),
            $"archpulse-t122-{Guid.NewGuid():N}");
        try
        {
            var store = new GraphSnapshotStore(directory);
            string storedPath = store.Save(snapshot);
            Assert.True(File.Exists(storedPath));
            Assert.Equal(storedPath, store.Save(snapshot));
            Assert.Null(store.Load("Billing", "a-different-revision"));

            var reloaded = Assert.IsType<GraphSnapshot>(store.Load("Billing", revision));
            var rule = new ForbiddenDependencyRule("NO-CROSS-CALL", "v1",
                "Billing.Service", "Billing.Contracts", "Calls", RuleSeverity.Blocker);
            var findings = ArchitectureGuardian.Evaluate(reloaded, [rule]);
            Assert.Equal(250, findings.Count);
            Assert.Equal(249, findings.Count(f => f.Outcome == RuleOutcome.Unknown));
            var violation = Assert.Single(findings,
                f => f.Outcome == RuleOutcome.Violation);
            Assert.Equal("call:0249", violation.EdgeId);
            Assert.Equal(revision, violation.Evidence?.Revision);

            var plan = AggregatedBoundaryPlanner.Plan(reloaded, "project:Billing.Service",
                findings);
            Assert.Equal("AuthorizationNotEvaluated", plan.AccessStatus);
            Assert.Equal(revision, plan.Revision);
            Assert.Equal(250, plan.TotalBoundaryEdges);
            var bundle = Assert.Single(plan.Bundles);
            Assert.Equal(1, bundle.BlockingViolationEdgeCount);
            Assert.Equal(249, bundle.UnknownPolicyEdgeCount);
            Assert.Equal(249, Assert.Single(bundle.EvidenceCounts,
                x => x.Kind == EvidenceKind.Inferred).Count);
            Assert.Equal(1, Assert.Single(bundle.EvidenceCounts,
                x => x.Kind == EvidenceKind.Static).Count);
            Assert.DoesNotContain("call:0249", bundle.PreviewWitnessEdgeIds);

            var ids = new List<string>();
            string? after = null;
            do
            {
                var page = AggregatedBoundaryPlanner.WitnessesPage(reloaded,
                    plan.ScopeSymbolId, bundle.Key, pageSize: 100, afterEdgeId: after);
                Assert.Equal(plan.Revision, page.Revision);
                Assert.Equal(250, page.TotalWitnesses);
                Assert.Equal("AuthorizationNotEvaluated", page.AccessStatus);
                ids.AddRange(page.Witnesses.Select(x => x.EdgeId));
                after = page.NextAfterEdgeId;
            } while (after is not null);
            Assert.Equal(250, ids.Count);
            Assert.Equal(250, ids.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal("call:0249", ids[^1]);

            // A modified snapshot identity must not gain access to this source
            // revision merely by retaining the original node/edge collections.
            Assert.Throws<InvalidDataException>(() => AggregatedBoundaryPlanner.Plan(
                reloaded with { Revision = "untrusted-revision" },
                "project:Billing.Service", findings));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void IncompleteCallerFindingCoverageNeverCertifiesTheOtherSourceEdges()
    {
        var graph = MakeGraph(250);
        var findings = new[] { Finding(graph.Edges[249]) };
        var plan = AggregatedBoundaryPlanner.Plan(graph, "inside", findings);
        var bundle = Assert.Single(plan.Bundles);

        Assert.Equal(250, bundle.SourceEdgeCount);
        Assert.Equal(1, bundle.EdgesWithCallerFindingsCount);
        Assert.Equal(249, bundle.EdgesWithoutCallerFindingsCount);
        Assert.Equal(250, bundle.EdgesWithCallerFindingsCount +
            bundle.EdgesWithoutCallerFindingsCount);
        Assert.Equal(1, bundle.ViolationEdgeCount);
        Assert.Equal(1, bundle.BlockingViolationEdgeCount);
        Assert.Equal("CallerSuppliedFindingsUnverified", bundle.PolicyEvidenceStatus);
        Assert.Equal("AuthorizationNotEvaluated", plan.AccessStatus);

        // Even a receipt for each source edge is still unverified and does
        // not imply approved policy coverage, a user identity or authorization.
        var completeUnverified = AggregatedBoundaryPlanner.Plan(graph, "inside",
            graph.Edges.Select(edge => Finding(edge)).ToArray());
        var all = Assert.Single(completeUnverified.Bundles);
        Assert.Equal(250, all.EdgesWithCallerFindingsCount);
        Assert.Equal(0, all.EdgesWithoutCallerFindingsCount);
        Assert.Equal("CallerSuppliedFindingsUnverified", all.PolicyEvidenceStatus);
        Assert.Equal("AuthorizationNotEvaluated", completeUnverified.AccessStatus);
    }

    [Fact]
    public void ExactOneHundredThousandEdgeBudgetRetainsCountsAndOrderedSourcePages()
    {
        var small = MakeGraph(1);
        var staticEvidence = small.Edges[0].Evidence;
        var inferredEvidence = staticEvidence with { Kind = EvidenceKind.Inferred };
        var edges = Enumerable.Range(0, AggregatedBoundaryPlanner.MaxScanEdges)
            .Select(i => new GraphEdge($"bulk:{i:D6}", "in:0000", "out:0000", "Calls",
                i % 2 == 0 ? staticEvidence : inferredEvidence))
            .Reverse().ToArray();
        var graph = small with { Edges = edges };
        var plan = AggregatedBoundaryPlanner.Plan(graph, "inside");
        var bundle = Assert.Single(plan.Bundles);

        Assert.Equal(AggregatedBoundaryPlanner.MaxScanEdges, plan.TotalBoundaryEdges);
        Assert.Equal(AggregatedBoundaryPlanner.MaxScanEdges, bundle.SourceEdgeCount);
        Assert.Equal(50_000, Assert.Single(bundle.EvidenceCounts,
            x => x.Kind == EvidenceKind.Static).Count);
        Assert.Equal(50_000, Assert.Single(bundle.EvidenceCounts,
            x => x.Kind == EvidenceKind.Inferred).Count);
        Assert.Equal(0, bundle.EdgesWithCallerFindingsCount);
        Assert.Equal(100_000, bundle.EdgesWithoutCallerFindingsCount);
        Assert.Equal("NotEvaluated", bundle.PolicyEvidenceStatus);

        var first = AggregatedBoundaryPlanner.WitnessesPage(graph, "inside",
            bundle.Key, pageSize: 100);
        Assert.Equal("bulk:000000", first.Witnesses[0].EdgeId);
        Assert.Equal("bulk:000099", first.NextAfterEdgeId);
        Assert.True(first.HasMore);

        var last = AggregatedBoundaryPlanner.WitnessesPage(graph, "inside",
            bundle.Key, pageSize: 100, afterEdgeId: "bulk:099899");
        Assert.Equal(100, last.Witnesses.Count);
        Assert.Equal("bulk:099900", last.Witnesses[0].EdgeId);
        Assert.Equal("bulk:099999", last.Witnesses[^1].EdgeId);
        Assert.False(last.HasMore);
        Assert.Null(last.NextAfterEdgeId);

        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.Plan(graph, "inside", maxScanEdges: 99_999));
        var overflow = graph with
        {
            Edges = edges.Append(new GraphEdge("bulk:100000", "in:0000", "out:0000",
                "Calls", staticEvidence)).ToArray()
        };
        Assert.Throws<InvalidOperationException>(() =>
            AggregatedBoundaryPlanner.Plan(overflow, "inside"));
    }

    [Fact]
    public void RevisionAndGroupIdentityPreventCrossScopeWitnessReuse()
    {
        var graph = MakeGraph(3);
        var first = Assert.Single(AggregatedBoundaryPlanner.Plan(graph, "inside").Bundles);
        var page = AggregatedBoundaryPlanner.WitnessesPage(graph, "inside", first.Key, 1);
        Assert.True(page.HasMore);
        Assert.Throws<KeyNotFoundException>(() =>
            AggregatedBoundaryPlanner.WitnessesPage(graph, "outside",
                first.Key, 1, page.NextAfterEdgeId));
        var revised = MakeGraph(2, "r2");
        Assert.Throws<ArgumentException>(() =>
            AggregatedBoundaryPlanner.WitnessesPage(revised, "inside",
                first.Key, 1, "call:0002")); // cursor no longer exists in this revision
    }
}
