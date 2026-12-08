import csv
import json

rows = []
with open("sample_bills/sobisco_exact_rates.csv", "r", encoding="utf-8") as f:
    reader = csv.DictReader(f)
    for r in reader:
        rows.append(r)

print(f"Read {len(rows)} products from CSV.")

# Create sobisco_catalog.json
catalog = []
for r in rows:
    name = r["Product Name"]
    mfg_code = r["Manufacturer Barcode"]
    barcode = mfg_code if mfg_code else (r["All Barcodes"] if r["All Barcodes"] else f"8906{r['Internal Search Number']}001")
    wp = float(r["Wholesale Price"])
    rp = float(r["Retail Price"])
    fp = float(r["Feriwala Price"])
    status = r["Status"]

    catalog.append({
        "code": mfg_code,
        "name": name,
        "barcode": barcode,
        "wholesalePrice": wp,
        "retailPrice": rp,
        "feriwalaPrice": fp,
        "status": status
    })

with open("sample_bills/sobisco_catalog.json", "w", encoding="utf-8") as f:
    json.dump(catalog, f, indent=2)

print("Saved sample_bills/sobisco_catalog.json")

# Create a sample bill with active products
active_items = [c for c in catalog if c["status"] == "Active" and c["wholesalePrice"] > 0]
sample_bill = {
    "customerName": "Abirami Biscuit Stall",
    "customerPhone": "9820011223",
    "items": [
        { "name": "MARIE 5/-", "quantity": 10, "price": 51.0, "barcode": "SB013" },
        { "name": "Double Treat 5/-", "quantity": 15, "price": 51.0, "barcode": "SB026" },
        { "name": "Puff Straw. 5/-", "quantity": 35, "price": 51.0, "barcode": "SB039" },
        { "name": "Cho.Fld.Cook.150/-", "quantity": 20, "price": 130.0, "barcode": "SB075" },
        { "name": "CakeSwisrol cho&van 10/-", "quantity": 25, "price": 102.0, "barcode": "SB103" },
        { "name": "CakeDsireCh&Ch.5/-", "quantity": 40, "price": 51.0, "barcode": "SB106" },
        { "name": "ElaichiToast 10/-", "quantity": 25, "price": 8.5, "barcode": "SB201" },
        { "name": "Elaichi Toast 10/- 1 BOX", "quantity": 2, "price": 340.0, "barcode": "4" },
        { "name": "YumInst.Noodles5/-", "quantity": 12, "price": 48.0, "barcode": "SB301" }
    ]
}

with open("sample_bills/sobisco_real_app_bill.json", "w", encoding="utf-8") as f:
    json.dump(sample_bill, f, indent=2)

# Create order chat text
chat_text = """Abirami Biscuit Stall
Date: 28/10/2026
--------------------
MARIE 5/- : 10
Double Treat 5/- : 15
Puff Straw. 5/- : 35
Cho.Fld.Cook.150/- : 20
CakeSwisrol cho&van 10/- : 25
CakeDsireCh&Ch.5/- : 40
ElaichiToast 10/- : 25
Elaichi Toast 10/- 1 BOX : 2
YumInst.Noodles5/- : 12
--------------------"""

with open("sample_bills/sobisco_real_whatsapp_chat.txt", "w", encoding="utf-8") as f:
    f.write(chat_text)

print("Generated sample bills and order chat.")
