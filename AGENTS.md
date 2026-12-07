# PayLink

Keep the .NET 10 solution in `PayLink.slnx`. Use PostgreSQL 17 for integration checks. Standard checks are `dotnet restore PayLink.slnx`, `dotnet build PayLink.slnx --no-restore`, `dotnet test PayLink.slnx --no-build`, and `dotnet format PayLink.slnx --verify-no-changes --no-restore`.

Each directory in `src/Modules` is one project. Put public module APIs, DTOs and events in its `Contracts` namespace. Keep presentation, application, domain and infrastructure implementations internal. The module registration entry point is for API composition. The project reference rules are in the Phase 2 foundation guide and enforced by `PayLink.Architecture.Tests`.

A transaction-bound command joins its caller's `ITransactionContext`. A coordinator owns the commit or rollback. Repositories write only to their module's schema. Defer network calls until after commit. Integration owns the unique payment dispatch claim. The generic retry scheduler serves repeatable work such as status queries.

Use producer-owned, versioned contracts for events. Enqueue in the producer transaction. Consumers commit their inbox record together with local effects. Use the original initiator and correlation metadata when context crosses into background work.

Keep test fixtures and fakes under `tests`. `PAYLINK_TEST_POSTGRES` points to a disposable PostgreSQL instance using a test role with `CREATEDB`. See the [Phase 2 foundation guide](docs/phase-2-foundation.md) for setup and ownership.
