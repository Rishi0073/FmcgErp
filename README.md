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
| `FmcgErp.Tests` | xUnit — 105 tests covering the money maths, receipts, pricing, CSV and a full round-trip. |

---

## The billing screen

Chrome-style tabs across the top, search and the bill in the middle, total and payment on the
right. The whole counter workflow is **search → add → price → quantity → total → payment →
print**, and nothing else is allowed on screen.

The bill table has four columns — **Name, Price, Quantity, Total** — and the first three are
editable in place. There is no discount, GST, HSN, SKU, barcode, stock or MRP column: the
counter negotiates by editing the rate, not by entering a discount.

### Multiple bills at once

Each tab is a completely separate bill with its own items, customer and total. When one customer
is slow, hold their bill and open a new tab for the next — nothing is shared between tabs. A held
bill shows an amber dot, a paid one a green dot.

### Quick Sale

For anything not in the catalogue. Only **price and quantity** are required; the name is
optional and an unnamed line simply prints as "Item". It lands on the same bill as ordinary
products, creates no product record, and needs no barcode, stock, category or HSN.

### Barcodes

A product can carry as many barcodes as it needs — the pouch, the display box, the case and a
re-labelled batch can all scan to the same item. Manage them from **Products → Barcodes**, where
you can scan straight into the box to add one. A barcode belongs to exactly one product; trying
to reuse one says which product already owns it, so nobody ends up creating a duplicate.

Products with no manufacturer barcode get a generated `INT-000001` code that scans and prints
like any other.

Repeat scans of the same item bump the quantity rather than adding rows. Turn that off in
**Settings → Scanning** if you would rather see one line per scan.

### Payment

Three amounts — Cash, Online/UPI and Credit — all typed by hand. Nothing is pre-filled, split
or guessed, because only the cashier knows what the customer actually handed over. The screen
shows **Total accounted** and **Remaining** live as you type, and any combination is accepted.

Overpaying shows the change to return. Leaving a shortfall puts it on the customer's outstanding
once you confirm — that needs a customer selected, since credit has to be charged to a ledger.

### Editing the rate

Changing a price on the bill prices **that transaction only** — the product's own price is never
touched. There is no confirmation prompt, because at a counter that is a normal act, not a
dangerous one.

## Keyboard map

Billing runs without the mouse.

A fixed F1–F10 bar sits at the bottom of the billing screen. Every key on it works from the
keyboard and by clicking. F-keys produce no characters, so they are safe to press while typing.

| Key | Action |
|---|---|
| `F1` | Shortcut help |
| `F2` | Focus the search box |
| `F3` | Add product |
| `F4` | Quick Sale |
| `F5` / `F6` | Edit price / quantity on the selected line |
| `F7` | Hold this bill and start a new one |
| `F8` | Payment |
| `F9` | Save and print |
| `F10` | New bill |
| `Del` | Remove the selected line |
| `Esc` | Close search or popup |
| `↑` `↓` | Walk the search results without leaving the box |
| `Ctrl`+`N` | New bill |
| `Ctrl`+`Tab` / `Ctrl`+`Shift`+`Tab` | Next / previous bill |
| `Ctrl`+`W` | Close current bill |
| `Ctrl`+`D` | Toggle dark & light theme |

**Scanner shorthand:** typing `3*` before a barcode adds three of that item.

**Type anywhere.** Characters typed while focus is not in a text field are redirected into the
search box. A USB scanner is just a fast keyboard and fires wherever focus happens to be, so
without this a scan could be swallowed — or trigger whatever had focus. For the same reason the
sidebar buttons are deliberately not focusable.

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

## Printing

Two independent formats, chosen in **Settings → Printer**:

**Thermal (58 mm / 80 mm)** — a compact vertical receipt built for a roll, not a shrunken A4.
Shop header, bill number, date and time, customer name, then each item with its name on a full
line and `qty × rate → amount` beneath it. Long names wrap. It ends shortly after the total and
feeds only enough to clear the cutter, so no roll is wasted.

**A4** — the detailed tax invoice, generated as a PDF and opened in your PDF viewer.

Settings also covers the Windows print queue, copies per bill, whether the second copy is marked
**OFFICE COPY**, auto-printing after payment, the cash drawer pulse, and a **test print** that
prints a full-width ruler so you can confirm the paper size is right.

The **receipt preview** renders the real receipt through the real builder at the real character
width — it is the exact layout that reaches the paper, never an A4 page.

### Customer type is internal, never printed

Every product stores **three separate prices** — Wholesale, Retail and Feriwala. Each customer
has a type, and selecting them loads the matching price automatically:

| Customer type | Lays 50g bills at |
|---|---|
| Wholesale | ₹17 |
| Retail | ₹18 |
| Feriwala | ₹16 |

The type is shown on the billing screen so the cashier can see which price is being applied, and
the cashier can still override the rate on any line — that prices the bill only and never changes
the product's stored price.

**The type never leaves the software.** It does not appear on a thermal receipt, a PDF invoice or
any other customer-facing document, and neither do the two prices that were not used. A bill
carries the customer's name and the rate actually charged, nothing more. A test renders a
wholesale customer's receipt at both paper widths and fails if the words "wholesale", "retail",
"feriwala", "type" or "category" appear anywhere in it, or if either unused price does.

---

## CSV import and export

**Products → Import CSV** takes the three prices as separate columns:

```text
Product Name,Barcode,Wholesale Price,Retail Price,Feriwala Price
Lays 50g,890123456001,17,18,16
Parle-G,890123456002,9,10,8
```

A barcode already in the catalogue updates that product's prices rather than creating a second
copy of it. Rupee signs, thousands separators and stray spaces are tolerated. A bad row is
reported and skipped rather than aborting the file — one typo in a 2,000-line price list must not
cost the whole import. **Template** writes a starter file.

**Export CSV** writes Product Name, Internal Barcode, Manufacturer Barcode, the three prices and
Status. Generated `INT-` codes and manufacturer codes go to separate columns.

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

105 tests, all passing. They cover:

- Each customer type loading its own price, and an edited rate never reaching the product
- No printed document leaking a customer type or an unused price level
- CSV import into three separate price fields, bad rows skipped, and a full export round-trip

- Every barcode on a product ringing up the same item, and a barcode refusing to move product
- The receipt fitting the roll at both widths, wrapping long names, hiding price bands, and
  ending short

- Bill tabs staying independent, holding, cycling and never closing to zero tabs
- Quick Sale with no name, saving with no product behind it and moving no stock
- Selling a product that has no stock entered at all
- Internal barcode generation (`INT-000001`) and that generated codes scan
- A rate edited on a bill not leaking back into the catalogue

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
- Barcode label printing for the generated internal codes (the codes exist and scan; only the
  label layout is missing)
- Printing an A4 invoice straight to a Windows queue — it currently opens as a PDF instead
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
