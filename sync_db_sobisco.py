import sqlite3
import csv
import os
from datetime import datetime, timezone

db_path = os.path.expandvars(r'%LOCALAPPDATA%\FmcgErp\fmcgerp.db')
if not os.path.exists(db_path):
    print("Database not found at", db_path)
    exit(0)

conn = sqlite3.connect(db_path)
cur = conn.cursor()

# Get company ID
cur.execute("SELECT Id FROM Companies LIMIT 1")
row = cur.fetchone()
if not row:
    print("No company found.")
    exit(0)
company_id = row[0]

# Ensure brand "Sobisco" exists
cur.execute("SELECT Id FROM Brands WHERE CompanyId = ? AND Name = 'Sobisco'", (company_id,))
b_row = cur.fetchone()
if b_row:
    brand_id = b_row[0]
else:
    cur.execute("INSERT INTO Brands (CompanyId, Name, IsActive) VALUES (?, 'Sobisco', 1)", (company_id,))
    brand_id = cur.lastrowid

# Ensure categories exist
cats = {}
for cname in ['Biscuits', 'Cakes', 'Toast', 'Noodles', 'Others']:
    cur.execute("SELECT Id FROM Categories WHERE CompanyId = ? AND Name = ?", (company_id, cname))
    crow = cur.fetchone()
    if crow:
        cats[cname] = crow[0]
    else:
        cur.execute("INSERT INTO Categories (CompanyId, Name, IsActive, SortOrder) VALUES (?, ?, 1, 0)", (company_id, cname))
        cats[cname] = cur.lastrowid

# Get UOM for PCS
cur.execute("SELECT Id FROM Uoms WHERE Code = 'PCS' LIMIT 1")
uom_pcs = cur.fetchone()[0]

now_utc = datetime.now(timezone.utc).strftime("%Y-%m-%d %H:%M:%S")

# Import from CSV
with open("sample_bills/sobisco_exact_rates.csv", "r", encoding="utf-8") as f:
    reader = csv.DictReader(f)
    count = 0
    updated = 0
    for r in reader:
        name = r["Product Name"].strip()
        code = r["Manufacturer Barcode"].strip()
        all_barcodes = r["All Barcodes"].strip()
        wp = float(r["Wholesale Price"])
        rp = float(r["Retail Price"])
        fp = float(r["Feriwala Price"])
        status = r["Status"].strip()
        is_active = 1 if status == "Active" else 0
        internal_num = int(r["Internal Search Number"]) if r["Internal Search Number"].strip() else None

        sku = code if code else (f"SOB-INT-{internal_num}" if internal_num else f"SOB-{name[:10].replace(' ', '').upper()}")
        primary_barcode = code if code else (all_barcodes if all_barcodes else (str(internal_num) if internal_num else sku))

        cat_name = 'Biscuits'
        uname = name.upper()
        if any(k in uname for k in ['CAKE', 'SWISROL', 'DONUT', 'CREAM ROLL', 'SLICE']):
            cat_name = 'Cakes'
        elif 'TOAST' in uname or 'RUSK' in uname:
            cat_name = 'Toast'
        elif 'NOODLE' in uname:
            cat_name = 'Noodles'

        cat_id = cats[cat_name]

        # Check if product exists by Name or Sku or InternalNumber
        p_row = None
        if internal_num:
            cur.execute("SELECT Id FROM Products WHERE CompanyId = ? AND InternalNumber = ?", (company_id, internal_num))
            p_row = cur.fetchone()
        if not p_row:
            cur.execute("SELECT Id FROM Products WHERE CompanyId = ? AND (Sku = ? OR Name = ?)", (company_id, sku, name))
            p_row = cur.fetchone()

        if p_row:
            pid = p_row[0]
            cur.execute("""
                UPDATE Products
                SET Name = ?, Sku = ?, WholesalePrice = ?, RetailPrice = ?, FeriwalaPrice = ?, Mrp = ?, PurchasePrice = ?,
                    InternalNumber = ?, BrandId = ?, CategoryId = ?, IsActive = ?, UpdatedAtUtc = ?
                WHERE Id = ?
            """, (name, sku, wp, rp, fp, rp, wp * 0.9, internal_num, brand_id, cat_id, is_active, now_utc, pid))
            updated += 1
        else:
            cur.execute("""
                INSERT INTO Products (
                    CompanyId, Sku, Name, SearchKey, BrandId, CategoryId, UomId,
                    HsnCode, GstRate, CessRate, PurchasePrice, Mrp, RetailPrice, WholesalePrice, FeriwalaPrice,
                    IsPriceInclusiveOfTax, ReorderLevel, InternalNumber, IsWeighed, IsActive, TrackBatches,
                    CreatedAtUtc, UpdatedAtUtc
                ) VALUES (
                    ?, ?, ?, LOWER(?), ?, ?, ?,
                    '1905', 5.0, 0.0, ?, ?, ?, ?, ?,
                    1, 10.0, ?, 0, ?, 0,
                    ?, ?
                )
            """, (
                company_id, sku, name, name, brand_id, cat_id, uom_pcs,
                wp * 0.9, rp, rp, wp, fp, internal_num, is_active,
                now_utc, now_utc
            ))
            pid = cur.lastrowid
            count += 1

        # Primary Barcode
        if primary_barcode:
            cur.execute("SELECT Id, ProductId FROM ProductBarcodes WHERE Barcode = ?", (primary_barcode,))
            existing_bc = cur.fetchone()
            if not existing_bc:
                cur.execute("INSERT INTO ProductBarcodes (ProductId, Barcode, QuantityPerScan, IsPrimary) VALUES (?, ?, 1.0, 1)", (pid, primary_barcode))
            elif existing_bc[1] != pid:
                cur.execute("UPDATE ProductBarcodes SET ProductId = ? WHERE Id = ?", (pid, existing_bc[0]))

conn.commit()
conn.close()
print(f"Database sync complete: {count} new products inserted, {updated} updated with exact rates.")
