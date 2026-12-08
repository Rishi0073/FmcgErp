import json
import re

with open("sobisco_real_products.json", "r", encoding="utf-8") as f:
    products = json.load(f)

# Also generate bill format with items
sample_bill = {
    "customerName": "Abirami Biscuit Stall (Sobisco Distributor)",
    "customerPhone": "9820011223",
    "items": []
}

# Add available / in-stock products to the sample bill
for p in products:
    if p["stock"] > 0:
        sample_bill["items"].append({
            "name": f"{p['code']} - {p['name']}",
            "quantity": p["stock"],
            "price": p["boxRate"],
            "barcode": f"890600{p['code'][2:]}001"
        })

with open("sample_bills/sobisco_real_app_bill.json", "w", encoding="utf-8") as f:
    json.dump(sample_bill, f, indent=2)

print(f"Created sample_bills/sobisco_real_app_bill.json with {len(sample_bill['items'])} in-stock items!")

# Also generate the real WhatsApp order chat text in the EXACT format of sobisco_order app:
# Format:
# Abirami Biscuit Stall
# Date: 28/10/2026
# --------------------
# SB013 - MARIE BISCUITS ( 5/- RS) : 1box
# SB026 - DOUBLE TREAT BISCUITS ( 5/-RS) : 15box
# SB035 - PUFF ( LEMON ) CREAM BISCUIT(5/-RS) : 5box
# ...
chat_lines = [
    "Abirami Biscuit Stall",
    "Date: 28/10/2026",
    "--------------------"
]
total_boxes = 0
for p in products:
    if p["stock"] > 0:
        chat_lines.append(f"{p['code']} - {p['name']} : {p['stock']}box")
        total_boxes += p["stock"]

chat_lines.append("--------------------")
chat_lines.append(f"Total: {len(sample_bill['items'])} items, {total_boxes} box")

with open("sample_bills/sobisco_real_whatsapp_chat.txt", "w", encoding="utf-8") as f:
    f.write("\n".join(chat_lines))

print(f"Created sample_bills/sobisco_real_whatsapp_chat.txt ({total_boxes} total boxes)!")
