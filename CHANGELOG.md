# Changelog

Versions follow [semantic versioning](https://semver.org): tag `v0.1.0` publishes `0.1.0` to NuGet. Below 1.0, a minor version adds or changes generated code and a patch version only fixes; from 1.0, a major version is a breaking change or a new pinned API version. Each entry names the API version the release pins; a release that moves the pin to a new API version says "breaking" at the top.

## 0.5.0 (2026-12-30)

API version `2026-10-01`. Targets .NET 10 (`net10.0`).

- ERP entries: `ShipmentActions.RecordErpEntryAsync` keeps what a program entered in the ERP for a shipment and what the ERP showed for each value, and `AddErpEntryPictureAsync` adds pictures of its screens, which are kept for 90 days. `Shipments.ListErpEntriesAsync` and `GetErpEntryAsync` read them back. An entry is a record only: `RecordErpExportAsync` still marks the shipment as exported.
- `ListAllAsync` also walks the ERP entries and, missing in 0.4.0, the ERP setups.
- Make the entry's `Key` once, store it, and send it with every retry: a key the shipment has already is answered with that entry, in `Ok()` instead of `Created()`.
- Recompile against this version, and store the enums by name: the new error codes sit between the old ones, so the numbers behind `ErrorError.CodeEnum` have moved.

## 0.4.0 (2026-12-26)

API version `2026-10-01`. Targets .NET 10 (`net10.0`).

- ERP setups: `client.ErpSetups` keeps how an integration fills in an ERP's screens and shares it between an organization's computers (`ListErpSetupsAsync`, `GetErpSetupAsync`, `CreateErpSetupAsync`, `UpdateErpSetupAsync`). Every version is kept.
- ERP forms: `client.ErpForms` has a picture of one page of an ERP's entry form read by AI, which says which control takes which value (`CreateErpFormReadingAsync`, then `GetErpFormReadingAsync` until it is no longer pending). A person must check the matches before anything is entered.
- Also regenerated from the API as it is now: `SavedView.PageEnum.TradingView`, and the error codes added since.
- Recompile against this version, and store the enums by name: the new members sit between the old ones, so the numbers behind `ErrorError.CodeEnum` and `SavedView.PageEnum` have moved. An assembly built against 0.3.0 would match the wrong member.
- A large setup (over about 256 KB) whose answer is lost on the way can fail its automatic retry with `idempotency_response_too_large` although it was saved: list the setups before you send it again.

## 0.3.0 (2026-12-24)

API version `2026-10-01`. Targets .NET 10 (`net10.0`).

- ERP reservations: `ReserveShipmentForErpAsync` sets a shipment aside before you enter it in the ERP, so that a second computer does not enter it too, and `ReleaseErpReservationAsync` gives it back. `RecordErpExportRequest` takes a `ReservationId`, which ends the reservation, and `ErpConsignment` and `ErpExport` have `Reservation`, the one that is open.
- Also regenerated from the API as it is now: a warehouse's delivery instructions, transit times and unloading mode, and new fields on the free time summary, share links and packing lines.

## 0.2.1 (2026-12-23)

API version `2026-10-01`. Targets .NET 10 (`net10.0`).

- Security: the package now brings `System.Text.Json` 11.0.1 (through the `Microsoft.Extensions` packages, 11.0.1) instead of 11.0.0, which has two high-severity vulnerabilities, CVE-2026-128145 and CVE-2026-136570. No change to the client itself.
- New example, `examples/ErpWorker`: a reference ERP sync worker (a work poll, a dates poll, a state file, every error case) to copy. Not part of the NuGet package.
- README: the `RecordErpExportAsync` example no longer shows an idempotency key built from the shipment and the figures version. Trackberry keeps the first answer to a key for 24 hours, errors included, so such a key keeps replaying `erp_not_ready` after the shipment is confirmed. The client's own key per call is the right one.

## 0.2.0 (2026-12-06)

API version `2026-10-01`. Targets .NET 10 (`net10.0`).

- ERP sync helpers on `TrackberryClient`: `SyncProductAsync` / `SyncProductsAsync` upsert ERP articles (found by ERP article and sub-article number, then by SKU) and `SyncCompanyAsync` / `SyncCompaniesAsync` upsert ERP customers, suppliers or forwarders (found by ERP code and role, aliases added, never an `erp_code` change). They trim their input, create, send a PATCH with only what differs, or send nothing, and answer with an `ErpSyncOutcome` (`Created`, `Updated`, `Unchanged`, `Failed`) per item; a failed result carries the record when there is one. A lookup that finds more than one record fails with `AmbiguousLookupException`, and an ERP code held by a company of another role with `ErpSyncConflictException`, rather than guessing. A batch records the API's 4xx errors about an item and carries on, but aborts on a bad token, a missing scope, the rate limit, a 5xx, transport failures, cancellation and JSON errors. See "Keeping articles and customers in sync" in the README.
- Enum lists (a company's `roles`, a product's `wildcard_attributes`) are now written and read in snake_case.

## 0.1.0 (2026-12-05)

API version `2026-10-01`. Targets .NET 10 (`net10.0`).

- First version: the client generated from the API's OpenAPI document (openapi-generator 7.28.0, `generichost`), and `TrackberryClient` on top with the token, the pinned `Trackberry-Version`, retries, automatic idempotency keys, `TrackberryException` and its subclasses, `ListAllAsync` pagination, `Webhook.Verify` and `IsSandboxAsync`.
