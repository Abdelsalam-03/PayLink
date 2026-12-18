# Codex task — PayLink architecture foundation

Act as a senior .NET software engineer. Restructure the existing PayLink repository to implement the provisionally accepted layered modular monolith foundation. The aim is to enable four module owners to work independently, not to implement their business logic.

## Read before editing

Inspect the actual repository, including all `.sln`/`.slnx`, `.csproj`, source files, tests, CI, Docker/Compose and documentation. Read the root-level `architecture/OVERVIEW.md`, `architecture/docs/architecture/README.md`, `contracts.md`, `communication.md`, `quality.md`, `diagrams/`, and `architecture/docs/adr/`. Read the instructor brief if available, existing requirements/design and AGENTS.md. Read the handoff files `WORK-DISTRIBUTION.md`, `FOUNDATION-STRUCTURE.md`, and `CONTRACT-MANIFEST.md` (locate actual paths; expected together in `architecture/phase2/`). Treat the original architecture as the source of business semantics. Flag conflicting sources and missing facts instead of silently inventing them.

## Step 1 — Inspect and propose

1. Identify the current project tree, references, target frameworks, tests, dependencies, working endpoints and deployment paths. Run existing build/tests if available and report baseline failures.
2. Present the target tree and allowed reference graph, identify which paths will be moved/retained, and map old names to new names.
3. Present the public contract implementation plan: interface names, operation coverage, DTO/event module ownership, transaction context and rollback convention, common technical infrastructure, any gaps from original contract tables.
4. Select a shared PostgreSQL transaction approach compatible with the existing stack. Explain how modules will enlist in one transaction without a shared business DbContext or independent commits. Explain initial durable in-process dispatch and safe job scheduling.
5. Flag ambiguities and show trade-offs. Wait for my explicit approval of the plan before editing. Do not treat this prompt as approval to alter business requirements.

## Step 2 — Restructure after approval

Work on `chore/architecture-foundation` (verify current branch; do not overwrite uncommitted work). Implement the approved structure and references in the existing solution, preserving current working functionality. Use .NET 10 and PostgreSQL 17.

- Establish exactly one C# class-library project per business module (nine module projects total). Put public interfaces, DTOs, commands, queries and events in `Contracts/` within that same project. Keep `Presentation/`, `Application/`, `Domain/` and `Infrastructure/` as folders. Do not create separate `.Contracts.csproj` files for business modules or projects for individual layers. Preserve the two shared technical projects and host as described in FOUNDATION-STRUCTURE.md. Use `public` only for module contracts and necessary host/framework entry points; use `internal` for implementation details. Other modules reference the owning module project and consume only its `Contracts` namespace/subnamespaces. Keep module registration hooks and test boundaries.
- Generate compilable, strongly typed C# interfaces, command/query DTOs, result DTOs, common value types and versioned event payloads for **every core operation** in the contract manifest. Preserve source semantics. Domain internals and database tables are not public contracts. Never expose provider-specific fields or mutable domain objects across boundaries. Make optional FR-27/28 clearly deferred or isolated.
- Implement the common technical infrastructure agreed in the plan: transaction coordinator and opaque transaction context, infrastructure-only DB connection bridge, clock and actor/correlation integration, transactional outbox, durable initial in-process dispatch/inbox, generic scheduler/worker primitives, shared technical migrations, DI/composition and health. If scope is too large, split into foundation A (projects/contracts/fakes) then B (working common transaction and event/job infrastructure) with separate reviewable commits/PRs. Do not claim readiness for financial integration until B is verified. RabbitMQ evolution is Part 4's later task; no dependency on broker at baseline startup.
- Provide test-only fakes, contract fixture builders, test clock, and an integration harness against PostgreSQL; do not wire fakes into the production host. Check the allowed project-reference graph and absence of cycles; verify cross-module code consumes public contract types only, even through transitive references. Keep architecture checks lightweight and use normal C# visibility rather than new tooling. Test rollback/commit across multiple participants and outbox/inbox behavior with technical test fixtures; never claim a payment is implemented just because a test fake succeeds.
- Adapt existing solution, Docker, Compose and workflows as required to preserve current build/test/health. Avoid broad unrelated rewrites. Keep original Phase 1 documents intact. If needed create/update AGENTS.md to document stable boundaries and commands. Record important proposed technical decisions and unresolved issues.

## Hard restrictions

Do not implement module-specific business logic, domain entity models, repositories, financial calculations, state-machine implementation, auth credential behavior, biller adapters, fees, fraud rules, notification handlers or reconciliation logic. These belong to the respective module owners. No fake successful endpoints; do not advertise unfinished endpoints in OpenAPI as working. No provider/broker I/O in a financial transaction. No implicit retry of ambiguous biller execution, no release while Unknown, no bypassing the state machine, no direct access to other module data. No fabricated tests or coverage. No commits, pushes or merges without explicit approval. No secrets in code or logs.

## Step 3 — Verify and hand over

Run relevant real commands (`dotnet restore`, `dotnet build`, `dotnet test`, Docker/Compose checks and PostgreSQL integration checks where possible). Report each actual outcome and environment blocker. Validate the contract manifest coverage, one-project-per-module rule, public/internal visibility and allowed dependency graph; report differences. Deliver the resulting tree, changed files, interface/DTO/event inventory, shared infrastructure ownership, test results, outstanding work and decisions. The host must start without unfinished module implementations, and the four teams must be able to develop against the same contracts and test-only fakes. The assignment's architecture evolution and ElectroCo v2 change must remain possible without changing core business contracts.

End with a proposed PR description for team review. Do not make a final claim of implementation or performance beyond verified results.
