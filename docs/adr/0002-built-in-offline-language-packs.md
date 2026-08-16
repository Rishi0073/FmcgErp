# 0002 — Built-in offline language packs

**Date:** 2026-08-14
**Status:** Accepted

## Context

The app must translate its interface and transliterate product names without an internet connection, API key, or external data transfer. The previous public-service approach could leave the selected language unchanged when offline.

## Decision

Ship Hindi and Tamil UI dictionaries and phonetic product transliteration rules inside the desktop application. The chosen language remains a setting, and all product and invoice source fields stay in English.

## Consequences

Language switching works immediately and offline, with no model download or external request. The initial dictionaries and phonetic rules do not cover every possible label or English brand pronunciation; unrecognised UI strings remain English.

## Alternatives

1. Bundle neural translation models, which gives broader coverage but materially increases installer size and runtime complexity.
2. Use an online translation provider, which improves coverage but needs connectivity and sends display text outside the app.

## Payoff trigger

Replace the built-in pack with downloadable verified model packs when full-coverage translation or more accurate product pronunciation becomes necessary.
