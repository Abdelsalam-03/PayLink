# PayLink

**PayLink** is a payment service provider, it helps link between customers and billers.

## Technology stack

- **Backend:** C# / ASP.NET Core Web API (.NET 10)
- **Database:** PostgreSQL 17
- **Tests:** xUnit
- **Containers:** Docker and Docker Compose
- **CI:** GitHub Actions

## Quick start

**Prerequisites:** Git and Docker Desktop. Make sure Docker is running.

```bash
git clone git@github.com:Abdelsalam-03/PayLink.git
cd PayLink
docker compose up --build
```

In a second terminal, verify the API:

```bash
curl http://localhost:8080/health
```

Expected JSON:

```json
{"status":"ok"}
```

On Windows PowerShell, you can also use:

```powershell
Invoke-RestMethod http://localhost:8080/health
```

Verify PostgreSQL independently:

```bash
docker compose exec db psql -U paylink -d paylink -c "SELECT 1;"
```

## Run without Docker

**Prerequisite:** .NET 10 SDK.

From the repository root:

```bash
dotnet restore
dotnet build
dotnet test
```

Run the API using the location of `PayLink.Api.csproj` in this repository:

```bash
# If the API project is in the repository root:
dotnet run --project PayLink.Api --urls http://localhost:5080

# If the API project is under src/ instead, use:
# dotnet run --project src/PayLink.Api --urls http://localhost:5080
```

Then visit `http://localhost:5080/health`.

## Automated tests

The initial xUnit test covers the `HealthStatus` helper used by the `/health` endpoint. Run all available tests with:

```bash
dotnet test
```

This initial unit test does not replace later API, database, concurrency, or payment tests.

## Continuous integration

The GitHub Actions workflow is located at `.github/workflows/ci.yml`. It runs for pushes and pull requests targeting `main` and performs:

1. .NET dependency restore
2. Release build
3. Formatting verification (`dotnet format --verify-no-changes`)
4. Automated tests (`dotnet test`)
5. Docker image build

Contributors should wait for the CI checks and another team member's review before merging a pull request into `main`.

Contributors should wait for the CI checks and another team member's review before merging a pull request into `main`.

## Repository organization

```text
PayLink/
├── .github/
│   └── workflows/
│       └── ci.yml                       # GitHub Actions CI
├── docs/
│   ├── requirements.md                  # FINAL: consolidated requirements pack
│   ├── prompt-log.md                    # FINAL: consolidated AI prompt log
│   ├── design/                          # FINAL: editable PlantUML diagram sources
│   │   ├── use-case.puml
│   │   ├── domain-class.puml
│   │   ├── database-er.puml
│   │   ├── payment-state.puml
│   │   ├── pay-bill-sequence.puml
│   │   └── refund-sequence.puml
│   └── drafts/                          # WORK IN PROGRESS: contributions to consolidate
│       ├── README.md                    # Drafting and handoff instructions
│       ├── user-stories/
│       │   ├── member-1-fr-01-07.md    # FR-1 through FR-7
│       │   ├── member-2-fr-08-14.md    # FR-8 through FR-14
│       │   ├── member-3-fr-15-21.md    # FR-15 through FR-21
│       │   └── member-4-fr-22-28.md    # FR-22 through FR-28
│       └──prompt-log/
│          ├── member-1.md
│          ├── member-2.md
│          ├── member-3.md
│          └── member-4.md
├── PayLink.Api/                         # ASP.NET Core API (or src/PayLink.Api/)
├── PayLink.Tests/                       # xUnit tests (or tests/PayLink.Tests/)
├── Dockerfile
├── .dockerignore
├── .gitignore
├── compose.yaml
├── PayLink.slnx
└── README.md
```
The exact API/test folder locations depend on the repository layout; the checked-in `Dockerfile` and `.slnx` are the authoritative references.

### Documentation ownership and handoff

| Contributor | Draft file(s) | Final destination / owner |
| --- | --- | --- |
| Member 1 | `docs/drafts/user-stories/member-1-fr-01-07.md` | Member 2 consolidates into `docs/requirements.md` |
| Member 2 | `docs/drafts/user-stories/member-2-fr-08-14.md` | Member 2 consolidates into `docs/requirements.md` |
| Member 3 | `docs/drafts/user-stories/member-3-fr-15-21.md` | Member 2 consolidates into `docs/requirements.md` |
| Member 4 | `docs/drafts/user-stories/member-4-fr-22-28.md` | Member 2 consolidates into `docs/requirements.md` |
| All members | `docs/drafts/prompt-log/member-*.md` | Member 1 assembles `docs/prompt-log.md` |
| All members | `docs/drafts/shared/member-*-input.md` | Member 2 reviews requirements decisions; diagram owners incorporate design decisions |
| Member 3 | Use-case, domain-class and database-ER source diagrams | `docs/design/` (final diagram sources) |
| Member 4 | Payment-state and both sequence source diagrams | `docs/design/` (final diagram sources) |

**Draft workflow:**

1. Each member edits **their own** draft file(s) on a feature branch and opens a pull request. Keep requirements identified by their original `FR-` numbers and include **priority** plus **Given/When/Then acceptance criteria** for every user story.
2. When a draft PR is merged into `main`, Member 2 reviews `docs/drafts/user-stories/` and incorporates all 28 stories into **one** `docs/requirements.md`. Member 2 also includes the problem summary, stakeholders, six measurable non-functional requirements, and the ambiguity/decision log in that final document.
3. Each member places actual AI prompt interactions and corrections in their own `docs/drafts/prompt-log/member-*.md`; Member 1 consolidates at least five entries into `docs/prompt-log.md`, including two genuine AI corrections.
4. Use `docs/drafts/shared/` for supporting research, unresolved questions, review notes and proposed decisions. Record final decisions in the appropriate requirements or diagram source files. Members should **not edit each other's drafts directly** without coordinating.
5. Final reviewers verify consistency across `docs/requirements.md` and all **six editable diagrams** in `docs/design/`. Drafts are working material; **they do not replace the final deliverables**.

The assignment also requires a single Phase 1 PDF report to be uploaded to the course page. Assemble that report from the reviewed final documentation; the `.md` and `.puml` source files remain committed in the repository.

## Collaboration

- Use a separate branch for each task; do not push directly to `main`.
- Open a pull request with a short description and relevant test evidence.
- Have a teammate review changes before merging.
- Keep user stories, diagrams, and the AI prompt log under `docs/`.
- Do not commit passwords, real personal information, or generated build outputs.