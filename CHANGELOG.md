# Changelog

Versions follow [semantic versioning](https://semver.org): tag `v0.1.0` publishes `0.1.0` to NuGet. Below 1.0, a minor version adds or changes generated code and a patch version only fixes; from 1.0, a major version is a breaking change or a new pinned API version. Each entry names the API version the release pins; a release that moves the pin to a new API version says "breaking" at the top.

## 0.1.0 (2026-12-05)

API version `2026-10-01`. Targets .NET 10 (`net10.0`).

- First version: the client generated from the API's OpenAPI document (openapi-generator 7.28.0, `generichost`), and `TrackberryClient` on top with the token, the pinned `Trackberry-Version`, retries, automatic idempotency keys, `TrackberryException` and its subclasses, `ListAllAsync` pagination, `Webhook.Verify` and `IsSandboxAsync`.
