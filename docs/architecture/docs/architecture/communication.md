# Communication and external API

## 1. Inter-module communication matrix

Direct = request/response through public interface, not HTTP between modules. Direct I/O may be implemented asynchronously (`Task`) and awaited. TX = same PostgreSQL transaction. Event = committed message via internal dispatcher initially, durable broker for Notifications/Reconciliation in evolved stage. Work = durable scheduled command; not an automatic payment resubmission. No provider wait while DB transaction is held.

| Source → destination | Operation | Mechanism | Boundary / reason |
|---|---|---|---|
| Host → AW | Login, registration, verification, wallet views/top-up | Direct | Identity/financial ownership; T0/T6 |
| PAY → AW | Account/wallet snapshot | Direct query | Preliminary + authoritative recheck; T1 where required |
| PAY → CAT | Active service, schema, normalized inputs | Direct query | Validate current catalog; no protocol detail |
| CAT → INT | Registered integration capability | Direct query | Admin validates logical adapter/config association |
| PAY → INT | Bill inquiry | Awaited nonblocking I/O | Before transaction, biller isolation |
| PAY → FEE | Quote calculation and version check | Direct query | Accepted amount stable; T1 authoritative check |
| PAY → RISK | Preview / validate and reserve | Direct query / TX command | T1; no TOCTOU over daily limit/velocity |
| PAY → AW | Reserve funds | Direct TX command | T1; hold and payment state atomic |
| PAY → INT | Dispatch intent | Durable work + direct command | T2 claim, then external I/O outside transaction; one attempt |
| INT → PAY | BillerOutcomeObservedV1 (live/callback/requery) | Event, committed | Decouple transport from state; idempotent handling T3/T4/T5; optional fast path awaits result without separate posting logic |
| PAY → INT | Schedule status queries | Direct TX command / durable job | T5; 1/5/15 min original ref, never execution |
| PAY → AW | Capture / release | Direct TX command | T3/T4; ledger owns postings |
| PAY → FEE | Record commission | Direct TX command | T3; commission record and wallet credit atomic |
| PAY → RISK | Finalize / release daily capacity | Direct TX command | T3/T4; same financial outcome |
| AW → AUD | Append financial movement / admin audit | Direct TX command | No asynchronous audit gap |
| PAY/CAT/FEE/RISK/REC → AUD | Lifecycle/security/admin audit | Direct TX when mutation; separate durable rejection record as needed | Immutable evidence |
| AW → NOT | Verification requested | Outbox event | SMS independent; protected data |
| PAY → NOT | Payment outcome, optional refund completed | Async event → RabbitMQ evolved | Receipt delivery failure cannot affect money |
| PAY → REC | Held/Unknown/outcome events | Async event → RabbitMQ evolved | Projection/reporting; no financial change |
| Host → REC | Nightly run due | Scheduled event → RabbitMQ evolved | Durable night trigger |
| INT → REC | Settlement ready | Async event → RabbitMQ evolved | Verified normalized file independent of protocol |
| REC → INT | Request/import settlement or read rows | Direct command/query; external I/O async outside TX | Authoritative file import and evidence |
| REC → PAY | Settlement payment snapshot | Direct query | Cutoff completeness/verification; no private SQL |
| PAY → INT | Validate evidence for support resolution | Direct query | Evidence ref and source; no state edit by support |
| Support API → PAY | Resolve Unknown | Direct command | T3/T4 only with authoritative evidence |
| Support API → REC | Review discrepancy | Direct command | T8 report status only |
| PAY → AUD/AW/INT; Host → REC | Support history composition | Direct queries | Safe role-filtered views; Host aggregates REC to avoid compile cycle |
| PAY → INT / AW / FEE | Optional completed refund | Awaited I/O outside TX; direct TX postings/commission | T10 after confirmed reversal |

Dependency direction caveat: avoid a PAY↔REC implementation cycle. Host support-history composition queries REC alongside PAY, rather than PAY directly depending on REC. PAY subscribes to INT events and owns its own event contracts; INT does not import PAY implementation or contract. INT receives dispatch identifiers and canonical fields through its own API. Module references to AUD are one-way. All consumer registrations and dependency injection are host configuration. Shared transaction coordinator/transport is technical only.

## 2. Proposed external HTTP API (OpenAPI required)

Versioned base `/api/v1`; paths and HTTP mappings below are reviewable architectural contracts. REST API distinct from internal public module API. Document authorization, request/response schema, status codes and examples in OpenAPI generated from actual endpoints; this table is not a completed OpenAPI file. More than 20 core endpoints; optional features not counted for minimum. `Customer/Agent` means authenticated authorized resource scope. Staff credentials never public signup. Use `Idempotency-Key` header for confirm/top-up/funding/refund requests (canonical fingerprint includes actor and input). A payment response may be 202 with status URL; no promise of completion on admission. Callback route consumes provider-specific payload within INT only.

| # | Method and route | Owner | Authorized role / purpose |
|---:|---|---|---|
| 1 | POST /auth/register | AW | Public customer registration |
| 2 | POST /auth/verify-mobile | AW | Verification challenge holder |
| 3 | POST /auth/resend-code | AW | Verification challenge holder |
| 4 | POST /auth/login | AW | Public credentials |
| 5 | GET /accounts/me | AW | Authenticated actor |
| 6 | POST /accounts/me/verification-requests | AW | Customer identity upgrade |
| 7 | POST /support/verification-requests/{id}/decision | AW | Support authorized review |
| 8 | GET /wallets/me/balance | AW | Customer/Agent |
| 9 | GET /wallets/me/movements | AW | Customer/Agent, paged |
| 10 | POST /agent/top-ups | AW | Agent, registered customer target |
| 11 | POST /admin/simulated-agent-funding | AW | Authorized admin/test-only controlled funding |
| 12 | GET /billers | CAT | Customer/Agent |
| 13 | GET /billers/{id}/services | CAT | Customer/Agent |
| 14 | GET /billers/{id}/services/{serviceId}/input-schema | CAT | Customer/Agent |
| 15 | POST /admin/billers | CAT | Product Admin |
| 16 | PUT /admin/billers/{id} | CAT | Product Admin, versioned |
| 17 | POST /admin/billers/{id}/services | CAT | Product Admin |
| 18 | PUT /admin/billers/{id}/services/{serviceId} | CAT | Product Admin |
| 19 | PATCH /admin/billers/{id}/availability | CAT | Product Admin, reason |
| 20 | PATCH /admin/billers/{id}/services/{serviceId}/availability | CAT | Product Admin, reason |
| 21 | POST /payments/inquiries | PAY | Customer/Agent, no financial side effect |
| 22 | POST /payments | PAY | Customer/Agent, confirmed quote + key |
| 23 | GET /payments/{reference} | PAY | Authorized payer/agent |
| 24 | GET /payments | PAY | Authorized payer/agent history |
| 25 | GET /support/payments/{reference} | Host/PAY | Support, exact ref and composed history |
| 26 | POST /callbacks/{billerKey} | INT | Authenticated biller, provider-specific input |
| 27 | GET /admin/fees | FEE | Product Admin |
| 28 | PUT /admin/fees/{ruleId} | FEE | Product Admin, configured rule |
| 29 | PUT /admin/promotions/{billerId} | FEE | Product Admin, dates |
| 30 | GET /admin/limits | RISK | Product Admin |
| 31 | PUT /admin/limits/{level} | RISK | Product Admin, versioned |
| 32 | POST /support/accounts/{id}/block | RISK | Support, reason |
| 33 | POST /support/accounts/{id}/unblock | RISK | Support, reason |
| 34 | GET /support/reconciliation/reports | REC | Support, paged |
| 35 | GET /support/reconciliation/reports/{id} | REC | Support |
| 36 | POST /support/reconciliation/discrepancies/{id}/review | REC | Support, reason |
| 37 | POST /support/payments/{reference}/resolve-unknown | PAY | Support, evidence ref/reason |
| 38 | GET /support/audit | AUD | Authorized staff, filtered |
| 39 | GET /support/payments/{reference}/notifications | NOT | Support, safe delivery status |
| 40 | GET /health/live ; GET /health/ready | Host | Operational health, no sensitive config |
| O1 | POST /payments/{reference}/refund-requests | PAY | Optional FR-27, authorized payer |
| O2 | POST /support/refunds/{reference}/decision | PAY | Optional FR-27, support |
| O3 | GET /refunds/{reference} | PAY | Optional FR-27, authorized viewer |
| O4 | GET /admin/daily-summary | REC | Optional FR-28, Product Admin |

Provision agents/support/admin via controlled authorized seed or administration process, not public registration; add endpoints only if agreed. External API for agent-assisted payments reuses `/payments` with actor-derived payer and optional customerAccountId, required beneficiary contact and biller inputs. No exposed endpoint for arbitrary ledger postings, state mutation, event replay, or circuit breaker reset.
