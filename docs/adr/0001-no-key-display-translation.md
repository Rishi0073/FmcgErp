# 0001 — No-key display translation fallback

**Date:** 2026-08-14
**Status:** Superseded by built-in offline language packs

## Context

The desktop app must display its interface and product names in Hindi or Tamil without changing the English product and invoice data stored by the shop. The requested first release has no translation API key, so a translation provider must not become a login or billing blocker.

## Decision

Use no-key public translation and transliteration endpoints only for on-screen English source text, cache results in memory for the session, and retain English whenever a request fails or is rate-limited. The selected display language is a per-shop app setting; product names are transliterated (same pronunciation, Hindi/Tamil script) rather than translated, and product and invoice name fields are never written by the translation path.

## Consequences

The feature works without setup and keeps business data unchanged, but translations require internet access and can be rate-limited or vary in quality. English remains the dependable fallback, and a future paid or self-hosted provider can replace the endpoint behind the translation service.

## Alternatives

1. Require a managed translation API key, which provides predictable availability but adds account setup and cost.
2. Ship a self-hosted/offline translation engine, which avoids sending text outside the computer but adds a large runtime and model-download burden.

## Payoff trigger

Replace the no-key endpoint when a shop needs reliable high-volume translation, offline operation, or a privacy-controlled provider.
