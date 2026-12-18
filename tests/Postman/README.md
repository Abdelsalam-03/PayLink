# PayLink Postman collection

Import [PayLink.local.postman_collection.json](PayLink.local.postman_collection.json) into Postman. If you previously imported an older copy, import this file again and use the updated collection. The collection includes its own variables; no separate Postman environment file is needed.

Run the folders **in order**. A manual customer activation step is required between folders 01 and 02, so running the entire collection in one click will fail.

## Start the local API and mocks

From the repository root in Windows PowerShell 5.1 or PowerShell 7:

~~~powershell
$dc = @('-f', 'compose.yaml', '-f', 'compose.part3.yaml', '-f', 'tests/Postman/compose.demo-refusal.yaml')
$env:PAYLINK_LOCAL_CALLBACK_DELAY_MS = '5000'
docker compose @dc up --build -d
docker compose @dc ps
curl.exe -i http://localhost:8080/health/ready
~~~

Wait until `/health/ready` returns HTTP 200. The final Compose file configures AquaCo's `AboveBill` response. If the containers were already started without it, run `docker compose @dc up -d --force-recreate aquaco`.

Create local test administrator, agent, and support bearer sessions:

~~~powershell
.\tests\Postman\prepare-local.ps1
~~~

This script and the collection use fictional identities and test-only tokens.

## Request order

| Step | Run | Depends on / saves |
| --- | --- | --- |
| 1 | Folder **01 Register** | Check readiness, then register a customer. Its pre-request script generates `customerMobile`; its test script saves `customerId`. |
| 2 | Activate that customer locally | Copy `customerId` from the collection's **Variables** tab and run the command below. |
| 3 | Folder **02 Configure and fund** | Login saves `customerToken`. Catalog requests create ElectroCo and AquaCo services and fee rules. Schema requests save `schemaVersion` and `aquaSchemaVersion`. The agent receives funding and tops up the customer by 500 EGP. |
| 4 | Folder **03 Pay ElectroCo** | Inquiry saves `quoteJson` and `normalizedInputsJson`; confirmation uses them and saves `paymentReference`. Re-run **Get payment** after a few seconds until status is `Completed` (JSON value 3). |
| 5 | Folder **04 AquaCo refusal (start)** | Requires the ElectroCo payment to finish. It adds 250 EGP, saves `aquaBalanceBefore`, inquires AquaCo, confirms payment, and saves `aquaPaymentReference`. |
| 6 | Folder **05 AquaCo refund (verify after 10 seconds)** | Wait about 10 seconds after step 5. It checks payment `Refunded` (JSON value 7), hold `Released` (JSON value 2), restored available balance, and support history. If dispatch is still running, wait and run this folder again. |
| 7 | Folder **06 Failure and duplicate cases** | Requires folder 03's quote, original payment reference, and idempotency key. It checks a duplicate request, a conflicting reuse of the key, an unknown meter, and authentication failures. |

Manual activation command after folder 01:

~~~powershell
.\tests\Postman\prepare-local.ps1 -CustomerId '<paste-customerId>'
~~~

## Postman variables and expected responses

- The collection has `baseUrl=http://localhost:8080` and the local staff tokens already set. Folder 02 saves the customer token after login.
- Send the **exact quote** saved by the inquiry request. The confirmation body references the stored quote and normalized inputs automatically. Do not paste a previous run's quote into a new payment.
- The first payment confirmation may return HTTP 202 while the provider dispatch job runs. Use the follow-up GET request to observe its final state.
- Existing catalog or fee records may return HTTP 409 during folder 02. Those setup requests accept 201/200 or 409; the later schema and inquiry requests establish whether the existing configuration works. Funding and payment operation keys are generated per customer run.
- Folder 06 deliberately includes requests that return errors. Its Postman tests expect those responses.

## Current limits of this HTTP walkthrough

The app creates a registered customer as inactive, but mobile verification requires a bearer token and login rejects inactive accounts. The activation command above is a **test-only workaround**; it does not test OTP delivery or verification. The local notification sender logs deliveries instead of sending SMS or push. TopUpNet's callback currently gets HTTP 401 because its signed mock request has no bearer token; the payment walkthrough uses ElectroCo and AquaCo.

To stop containers while retaining the database volume:

~~~powershell
docker compose @dc down
~~~

