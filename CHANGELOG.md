# Changelog

Versions are `YYYY.MM.DD.N` (published to NuGet without leading zeros). Each entry names the API version the release pins; a release that moves the pin to a new API version says "breaking" at the top.

## Unreleased

API version `2026-10-01`.

- First version: the client generated from the API's OpenAPI document (openapi-generator 7.28.0, `generichost`), and `TrackberryClient` on top with the token, the pinned `Trackberry-Version`, retries, automatic idempotency keys, `TrackberryException` and its subclasses, `ListAllAsync` pagination, `Webhook.Verify` and `IsSandboxAsync`.
