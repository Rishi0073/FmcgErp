---
id: 20260814180629
title: indicxlit-runtime-setup
principal: unknown
interest: unknown
hotspot: src/FmcgErp.Desktop/Services
business_capability: product-localization
payoff_trigger: IndicXlit Python environment or model path changes
quadrant: prudent-deliberate
category: infrastructure
ai_authored: true
created: 2026-08-14
---

Local product-name transliteration invokes the supplied IndicXlit Python runtime only on demand. The POS installer does not bundle or configure Python, Fairseq, Indic NLP resources, or the checkpoint; the service reports a clear local setup error when any are unavailable. This preserves offline operation and keeps barcode scans independent of model startup.
