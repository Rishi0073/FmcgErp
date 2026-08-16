# 0003 — IndicXlit product transliteration

**Date:** 2026-08-14
**Status:** Accepted

## Context

Product names need approved Tamil and Hindi transliterations without affecting the existing offline UI-language packs or requiring network access.

## Decision

Store optional approved Tamil and Hindi names on the existing Product record. Invoke the supplied local IndicXlit Python model only when an owner requests a suggestion; product lookup, barcode scans, and ordinary billing read the saved values only.

## Consequences

No product data leaves the device and normal counter operations remain instant. The local Python/IndicXlit environment must be available where transliteration is requested, and suggested names need human review before being saved.

## Alternatives

1. Replace the UI language packs with a model, which would broaden UI coverage but alter the existing localization system.
2. Use a hosted transliteration service, which would add network dependency and transmit product names.

## Payoff trigger

Revisit packaging when the desktop installer must provision IndicXlit and its Python dependencies automatically.
