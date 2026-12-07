# Local aggregated boundary edges (T122 / S27 — experimental)

This read-only prototype groups **existing** graph interaction edges crossing an exact canonical scope. It neither manufactures an architectural relation nor changes the original `GraphSnapshot`. The local planner belongs to `ArchPulse.Guardian` and depends only on the existing Graph and Guardian contracts.

## Contracts

- `AggregatedBoundaryPlanner.Plan(graph, scopeId, findings?, maxScanEdges)` returns exact project/revision/scope, explicit `AuthorizationNotEvaluated`, total underlying crossing edges and grouped counts.
- Group key = direction (Inbound/Outbound), exact relation, nearest **external canonical project** (or canonical root if a project is absent). Internal edges, external-to-external edges and parent containment do not become crossing edges. Nearest-project ownership is memoized across deep/sibling canonical ancestors to avoid repeating long parent walks for every source edge; this remains a validated, local in-memory scan, **not** a measured throughput guarantee.
- Each group separately counts `Designed / Static / Observed / Inferred / Verified / Unknown` evidence. `Verified` means only the existing source's declared EvidenceKind; it is **not** independent runtime verification.
- Optional existing `ArchitectureFinding` values are exact-edge checked, counted by distinct EdgeId, including **Blocker** violations even if omitted from the first 20 preview IDs. `Waived` and `Unknown` are separate; no empty collection establishes zero risk. Non-edge-specific policy findings (including unevaluated blockers) remain visible in separate summary counts, not silently assigned to a bundle. Caller-supplied policy findings are labeled `CallerSuppliedFindingsUnverified`.
- `WitnessesPage(graph, scopeId, groupKey, pageSize, afterEdgeId)` re-exposes actual source-backed `GraphEdge` objects in stable `EdgeId` order (up to 100/page). Unknown or cross-group cursors fail explicitly. The local raw-ID cursor is **not authenticated**.
- An absent **or empty** policy finding receipt is `NotEvaluated`, with nullable/unknown policy violation counts; an empty collection must never become an apparent zero-risk result. **Every boundary bundle is evaluated independently**: when the caller supplies findings only for other bundles (or exclusively unscoped findings), this bundle still reports `NotEvaluated` and nullable/unknown counts, never a misleading zero. Non-empty matched findings remain caller-supplied and unverified. `EdgesWithCallerFindingsCount` and `EdgesWithoutCallerFindingsCount` are exact disjoint **source edge counts**; they sum to `SourceEdgeCount`, even with duplicate rules per source edge. These counts measure how many source edges have at least one caller-supplied finding, **not** complete rule evaluation or verified policy coverage.
- A bound of 100,000 scanned edges, 250,000 canonical nodes, 200,000 caller-supplied policy findings and 500 groups is enforced by explicit failure, not silent omission. The optional `maxScanNodes` and `maxPolicyFindings` parameters may lower but not raise their global ceilings. If a graph has too many nodes, or too many policy findings are supplied, **no partial aggregate** is returned. A crossing edge with an ID longer than 2,048 characters also fails the entire local projection; otherwise a returned witness cursor might be impossible to pass back to the page reader. Snapshot validation is still whole-graph; no claim of end-to-end constant memory or a bounded snapshot read.
- Edge-specific policy findings must bind to the source edge's endpoints and evidence. Unscoped findings must have a nonblank rule ID/version, defined severity/outcome and **no** edge IDs, endpoint IDs or source evidence; otherwise the projection fails rather than publishing an ambiguous blocker count. All caller-supplied findings remain unverified.

## Trust and rollout limitations

No tenant permission evaluation, RBAC, authentication, trusted policy approval, rule-set completeness, runtime sampling/coverage proof, remote API exposure, Studio integration, persistent index, signed cursor, or large-corpus benchmark. This is not a security enforcement gate and is never safe to expose via unauthenticated public API. Source-file paths may be sensitive and must only be returned to an authorized local caller; the current prototype does not implement this authorization.

T120/T121/T019 and S27 are still partially implemented/proposed. Do **not** mark T122 Verified or ADR-0022 Approved from a green local/hosted test alone.

## Reproduction

```bash
dotnet restore ArchPulse.sln --locked-mode
dotnet build ArchPulse.sln -c Release --no-restore
dotnet test ArchPulse.sln -c Release --no-build
dotnet run --project tooling/ArchPulse.RepositoryValidator -- --adr
dotnet run --project tooling/ArchPulse.TraceabilityValidator -- --baseline
```

Focused tests: `tests/ArchPulse.Guardian.Tests/AggregatedBoundaryPlannerTests.cs`. The local persistence integration case saves a 250-edge exact-revision snapshot with `GraphSnapshotStore`, reloads it, evaluates a real Guardian forbidden-dependency rule, checks 249 inferred/unknown versus one static blocker, and walks all original witnesses through bounded pages. It deliberately does not expose an HTTP or MCP endpoint. They cover 250 calls with a late blocker, 100-item witness pages, a 2048-level ownership chain across 300 outgoing witnesses, real local Guardian evaluation, unscoped blockers, evidence-mode/direction/relation grouping, empty-receipt unknown-risk semantics, unknown/waived findings, invalid cursors, corrupt graph, group-budget, edge-budget, node-budget and policy-finding-budget rejection. Additional regression tests cover malformed unscoped policy findings, incomplete finding receipts, and overlong source IDs (including a valid max-length cursor). A deterministic upper-bound regression validates one **100,000-edge** cross-scope bundle with mixed provenance and first/last 100-item witness pages; it explicitly rejects 100,001 edges. This is a correctness/capacity boundary test, **not** a measured performance, latency, throughput or access-control E2E qualification.


## Graphify dependency cross-check (2026-12-06)

Graphify's indexed **main** graph at `305522e0f0944033111281602cbd35f741b6e24d` resolves `GraphTools.GuardianCheck -> ArchitectureGuardian.Evaluate`, direct Guardian tests and source snapshot-store tests. This graph is valuable for selecting affected code and test dependencies but does **not** contain the unmerged T122 planner in [PR #99](https://github.com/ameenalqershi/ArchPulse/pull/99). Therefore every T122 implementation assertion and CI verdict must be checked against the **exact PR head**, not inferred from Graphify's main-branch snapshot. Graphify reported no automated review on PR #99 at this check. No runtime coverage, independent security approval or policy-completeness proof follows from static graph links.
