# AquaCo HC3 refusal fixture for Payments and Notifications

The exact fixture is [`tests/Fixtures/AquaCo/hc3-refusal.json`](../../tests/Fixtures/AquaCo/hc3-refusal.json).
The mock uses fictional account `00004127` and invoice `AQ-INV-520`. Start it with
`AquaCo__Scenario=AboveBill`. `AquaCo__DelayMilliseconds` defaults to `3000` for
normal 2–4 second behavior and can be set to `0` for fast hard-case tests.

1. Inquiry sends `GetBill` with `AccountNo=00004127`. AquaCo quotes `150.00 EGP`
   and `InvoiceNo=AQ-INV-520`.
2. Payments holds the exact `150.00 EGP` principal, plus its separately quoted fee.
   The current AquaCo due amount becomes `125.00 EGP` before execution.
3. The fresh claimant sends `PayBill` with `ClientTxnId=PL-AQ-HC3-0001`,
   `InvoiceNo=AQ-INV-520`, and `PaymentAmount=150.00`. The mock durably records a
   final non-execution decision for that original reference before responding.
4. AquaCo responds after the configured delay with `AQ-102`,
   `AttemptedAmount=150.00`, `Currency=EGP`, and `CurrentDueAmount=125.00`.
   Status by the same `ClientTxnId` repeats `AQ-102`; changed execution fields
   receive a conflict fault and cannot turn this reference into a payment.

The adapter maps the matching `AQ-102` to `OutcomeEvidence` with
`Outcome=Refused`, `IsAuthoritative=true`, `Source=LiveResponse`,
`Principal=150.00 EGP`, `ReasonCode=ABOVE_BILL_AMOUNT`, and the unchanged payment
reference. This is the only AquaCo refusal code with agreed terminal authority.
Generic SOAP faults, malformed or mismatched XML, timeouts, `AQ-404`, and unknown
codes remain `Unknown` and retain the hold.

**Payments owner:** After verifying evidence against the payment, T4 must record
Failed then Refunded history, release the exact held amount once, release the
original-day capacity if reserved, and publish its payment outcome. It must not
retry execution. A duplicate `AQ-102` from status or event delivery must not
release money twice.

**Notifications owner:** On the Payments failure outcome, create one failure
notification intent per configured channel with safe reason `ABOVE_BILL_AMOUNT`.
Delivery failure must not roll back Payments' Failed/Refunded transaction.

This repository currently has no Payments T4 implementation or Notifications
consumer, so the end-to-end money and notification assertions belong in the
owners' HC3 test. Integration's PostgreSQL test proves claim, one send, durable
refusal evidence and outbox enqueue for this fixture.
