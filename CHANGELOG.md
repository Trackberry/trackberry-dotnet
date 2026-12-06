# Changelog

Versions follow [semantic versioning](https://semver.org): tag `v0.1.0` publishes `0.1.0` to NuGet. Below 1.0, a minor version adds or changes generated code and a patch version only fixes; from 1.0, a major version is a breaking change or a new pinned API version. Each entry names the API version the release pins; a release that moves the pin to a new API version says "breaking" at the top.

## Unreleased

- ERP sync helpers on `TrackberryClient`: `SyncProductAsync` / `SyncProductsAsync` upsert ERP articles (found by ERP article and sub-article number, else SKU) and `SyncCompanyAsync` / `SyncCompaniesAsync` upsert ERP customers, suppliers or forwarders (found by ERP code and role, aliases added). They create, send a PATCH with only what differs, or send nothing, and answer with an `ErpSyncOutcome` (`Created`, `Updated`, `Unchanged`, `Failed`) per item. A lookup that finds more than one record fails with `AmbiguousLookupException` rather than guessing. See "Keeping articles and customers in sync" in the README.

## 0.1.0 (2026-12-05)

API version `2026-10-01`. Targets .NET 10 (`net10.0`).

- First version: the client generated from the API's OpenAPI document (openapi-generator 7.28.0, `generichost`), and `TrackberryClient` on top with the token, the pinned `Trackberry-Version`, retries, automatic idempotency keys, `TrackberryException` and its subclasses, `ListAllAsync` pagination, `Webhook.Verify` and `IsSandboxAsync`.
