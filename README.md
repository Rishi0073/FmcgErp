# FMCG ERP — Wholesale Billing, Stock & GST

A native Windows desktop application (.NET 8 + WPF, MVVM) for a wholesale FMCG business.
Offline-first on SQLite, keyboard-driven billing, barcode scanning, GST invoicing and
58 mm / 80 mm thermal printing.

> **Status: Milestone 1 — POS billing core.** The billing path is complete and verified
> end-to-end. Several modules from the full brief are not built yet — see
> [What is not built yet](#what-is-not-built-yet).

---

## Running it

```bash
dotnet run --project src/FmcgErp.Desktop
```

First launch creates and seeds the database, then opens the sign-in window.

**Default credentials: `admin` / `admin`, PIN `1234`. Change these before going live.**

### Requirements

- Windows 10 or 11
- .NET 8 SDK (to build) — the app itself needs only the .NET 8 Desktop Runtime

---

## Where your data lives

The SQLite database is at:

```
%LOCALAPPDATA%\FmcgErp\fmcgerp.db
```

It is deliberately **not** stored beside the executable or in OneDrive/Dropbox. Cloud sync
clients lock and re-upload files mid-write, which corrupts SQLite's WAL journal and can lose a
day of billing. Logs are in `%LOCALAPPDATA%\FmcgErp\logs\`, PDF invoices in
`%LOCALAPPDATA%\FmcgErp\Invoices\`.

---

## Solution layout

| Project | What it holds |
|---|---|
| `FmcgErp.Domain` | Entities and enums. No dependencies. |
| `FmcgErp.Data` | EF Core `AppDbContext`, configurations, migrations. |
| `FmcgErp.Core` | Business logic: tax, pricing, billing, stock, seeding, hashing. |
| `FmcgErp.Printing` | ESC/POS thermal receipts and QuestPDF A4 invoices. |
| `FmcgErp.Desktop` | WPF UI, view-models, DI host, theming. |
| `FmcgErp.Tests` | xUnit — 39 tests covering the money maths and a full billing round-trip. |

---

## Keyboard map

Billing is designed to be run without touching the mouse.

| Key | Action |
|---|---|
| `F2` | Focus the scan / search box |
| `F9` | Cash — save & print |
| `F10` | Payment options (split tender) |
| `Del` | Remove the selected line |
| `Ctrl`+`N` | New bill |
| `Esc` | Close search / clear the box |
| `↑` `↓` | Walk the search results without leaving the box |
| `Enter` | Pick the highlighted result — opens the quantity prompt |
| `Ctrl`+`1/2/3` | Billing / Products / Dashboard |
| `Ctrl`+`D` | Toggle dark & light theme |

**Scanner shorthand:** typing `3*` before a barcode adds three of that item.

### Adding an item

Picking a product from the search list — with `Enter` or a mouse click — opens a quantity prompt
showing the name, MRP, stock on hand and the tier rate, with the quantity box focused so you can
type a number and press `Enter`. Loose goods get quick-weight buttons (100 g / 250 g / 500 g /
1 kg / 2 kg) and the rate is editable per line.

A **barcode scan adds instantly with no prompt** — that is the point of a scanner. The one
exception is loose goods sold by weight, which always ask, because there is nothing to bill
until the weight comes off the scale.

---

## How the money maths works

This is the part worth understanding, because it is where billing software usually gets
things subtly wrong.

**Rounding is half-away-from-zero, never banker's.** `Math.Round` in .NET defaults to banker's
rounding, which turns ₹0.125 into ₹0.12 and quietly under-bills. All currency goes through
`Money.Round`.

**Tax is derived at the line, not per unit.** For 3 packets at ₹20 MRP inclusive of 5% GST,
the taxable value is `60 / 1.05 = 57.14`, not `19.05 × 3 = 57.15`. The second approach totals
₹60.01 and breaks the printed MRP.

**Inclusive pricing back-calculates and then takes the remainder.** The tax is computed from
the gross first, and the taxable value is defined as `net − tax`. This guarantees
`taxable + CGST + SGST + cess` re-adds to exactly the MRP, whatever the rate.

**CGST and SGST are halved once.** `CGST = round(gst/2)`, and SGST takes the remainder, so odd
paisa amounts never lose a unit between the two halves.

**Bill-level discounts spread proportionally across lines** before tax is worked out, so each
HSN keeps a correct taxable value on the GST return.

**Inter-state supply flips the whole bill to IGST**, decided by comparing the customer's GST
state code against the company's.

---

## Hardware

| Device | How it is supported |
|---|---|
| USB barcode scanner | Acts as a keyboard; the scan box is always focused. No driver needed. |
| Thermal printer 58/80 mm | Raw ESC/POS bytes sent to the Windows spooler (`winspool.drv`), bypassing driver rasterisation. |
| Cash drawer | `ESC p` pulse over the printer's RJ11 port. |
| A4 / PDF | QuestPDF. |

Printer settings live in the `AppSettings` table under the `print.*` keys. **The settings UI for
choosing a printer is not built yet** — set `print.thermal.printer` to the Windows queue name
directly for now. With no printer configured, bills fall back to saving a PDF.

---

## Verification

```bash
dotnet test
```

39 tests, all passing. They cover:

- GST inclusive/exclusive, intra vs inter-state, cess, zero-rated
- The invariant that an MRP bill totals exactly the MRP, across many rates
- Discount clamping and proportional bill-discount distribution
- Rounding direction and rupee round-off
- A full round-trip against a real SQLite file: migrate → seed → scan barcode → save invoice →
  assert stock deducted, ledger written, invoice numbered, customer ledger updated
- Fractional-weight (farsan) billing
- PDF and thermal byte generation for both paper widths

---

## GST is off by default

`Company.IsGstEnabled` is **false**, so out of the box this behaves as a non-GST till:

- Bills are plain totals — no CGST/SGST is charged, shown, or printed
- The GST% and TAX columns are hidden on the billing screen and the product list
- The totals panel reads "Sub total" rather than "Taxable value"
- The A4 document prints as **INVOICE**, not **TAX INVOICE**, and drops the HSN/taxable/tax
  columns and the GSTIN and place-of-supply lines
- Saved invoice lines store a zero rate, so a reprint years later can never show a rate sitting
  next to a nil tax amount

Nothing is lost by this. Per-product GST rates stay in the database, so switching the flag back
on restores full tax invoicing without re-entering anything.

**To turn GST on** (there is no settings screen yet — see the not-built list):

```sql
UPDATE Companies SET IsGstEnabled = 1;
```

⚠️ **If you do turn it on, the seeded GST rates and HSN codes are placeholders.** They have not
been verified against current law, and Indian slabs have been restructured more than once.
Confirm every rate with your CA and correct them before billing a registered customer.

---

## What is not built yet

Milestone 1 covered the daily-driver billing path. From the original brief, still to come:

- **Feriwala module** — stock issue/return, partial return, damage/missing, daily settlement,
  vendor ledger, route management, issue slip and settlement receipt
- **Purchase & supplier flow** — purchase entry, purchase returns, supplier ledger
- Sales returns and bill cancellation
- Multi-warehouse transfers, physical stock verification, expiry/damage handling
- Batch and expiry tracking at the point of sale (schema is in place, UI is not)
- Accounting — cash/bank book, P&L, balance sheet, GSTR-1/3B exports
- Product add/edit UI (the list is read-only today), barcode label printing
- Multi-user LAN mode on PostgreSQL/SQL Server (the data layer is provider-agnostic; only the
  SQLite provider is wired up)
- Backup/restore UI, cloud sync, automatic updates, MSI installer
- Settings screens for printers, company profile, users, and the GST on/off switch (today it is
  a database flag)
- Weighing-scale serial integration (weighed items accept manual entry today)
- Excel/PDF report exports and sales charts

---

## Notes for whoever picks this up next

- `Product.SearchKey` is a normalised, uppercased copy of the name. It exists so type-ahead is
  an indexed `LIKE 'PREFIX%'` rather than a per-row function call. **It must be rebuilt whenever
  a product name changes** — `SearchKeys.Normalize` is the single place that defines the format.
- Decimals are stored as SQLite `REAL`. SQLite has no decimal type, and EF Core's default TEXT
  mapping breaks `ORDER BY` and blocks SQL-side `SUM`, which every report needs. All arithmetic
  still happens in `decimal` in C#. See `AppDbContext.ConfigureDecimalStorage`.
- `StockLedger` is append-only and is the source of truth; `StockLevel` is a running cache that
  can be rebuilt from it.
- `BillLineViewModel` implements the same `IBillLineInput` the persistence path uses, so the
  totals on screen and the totals saved to the database come from one calculator. Do not add a
  second implementation of the tax maths.
- Invoice numbers are reserved inside the same transaction that inserts the invoice, so a crash
  cannot burn a number and leave a gap.
- QuestPDF is used under its **Community licence** — free below the revenue threshold stated in
  its licence. Review this before commercial distribution.
