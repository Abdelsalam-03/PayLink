# ADR-006 — Configurable logical adapters with per-biller fault isolation

**Status:** Proposed team baseline  
**Drivers:** NFR-2, NFR-3, NFR-4; ElectroCo v2

## Context

Three heterogeneous mocks and mandatory v2 change require canonical integration contract.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| Hard-coded branching in core | Fast initial implementation | Violates NFR-4, wire details leak |
| Fully generic integration language | Config-only flexibility | High complexity, dangerous over-generalization |
| Logical adapter per biller + reusable configurable protocol primitives | Localized change, flexible mappings | Some new protocols require integration code |

## Decision

Use configurable logical adapters with registry/selection, canonical EGP DTOs, error mapping, signing, callback normalization and independent bulkhead/circuit/timeout/queue policy per biller. Never automatically retry execution after uncertainty.

## Consequences and verification

Catalog owns business fields; Integration owns protocol config/secrets. Test additions and v2 diff. Biller-specific changes confined to INT production code/config; new mock/test fixtures allowed.
