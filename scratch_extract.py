import re
import json

seed_text = """
  { code:"SB013", name:"MARIE BISCUITS 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:1,  openingChains:0 },
  { code:"SB026", name:"DOUBLE TREAT BISCUITS 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:15, openingChains:0 },
  { code:"SB035", name:"PUFF LEMON 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:5,  openingChains:0 },
  { code:"SB037", name:"PUFF CHOCOLATE VAN 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:8,  openingChains:0 },
  { code:"SB039", name:"PUFF STRAWBERRY 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:35, openingChains:0 },
  { code:"SB041", name:"PUFF CHOCOLATE 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:10, openingChains:0 },
  { code:"SB043", name:"PUFF OR/OR 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:8,  openingChains:0 },
  { code:"SB062", name:"COCONUT CRUNCH 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:2,  openingChains:0 },
  { code:"SB075", name:"CHOCO FILLED COOKIES 150/-", chainPerBox:6, basicRate:647.12, pcsPerBox:6, openingBoxes:20, openingChains:0 },
  { code:"SB103", name:"CAKE SWISSROL CHO/VAN 10/-", chainPerBox:6, basicRate:517.69, pcsPerBox:6, openingBoxes:25, openingChains:0 },
  { code:"SB104", name:"CAKE SWISSROL VAN/STW 10/-", chainPerBox:6, basicRate:517.69, pcsPerBox:6, openingBoxes:10, openingChains:0 },
  { code:"SB129", name:"CAKE SWISSROL PINEAPPLE 10/-", chainPerBox:6, basicRate:517.69, pcsPerBox:6, openingBoxes:5, openingChains:0 },
  { code:"SB105", name:"CAKE DESIRE CHOCO/VAN 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:20, openingChains:0 },
  { code:"SB106", name:"CAKE DESIRE CHOCO/CHOCHO 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:45, openingChains:0 },
  { code:"SB107", name:"CAKE DESIRE ORANGE 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:10, openingChains:0 },
  { code:"SB108", name:"CAKE DESIRE VAN/STR 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:25, openingChains:0 },
  { code:"SB109", name:"CAKE DESIRE VANILLA 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:10, openingChains:0 },
  { code:"SB110", name:"CAKE DESIRE MANGO 5/-", chainPerBox:12, basicRate:534.05, pcsPerBox:144, openingBoxes:10, openingChains:0 },
  { code:"SB112", name:"SLICE CAKE CHOCO 10/-", chainPerBox:8, basicRate:517.69, pcsPerBox:72, openingBoxes:10, openingChains:0 },
  { code:"SB113", name:"SLICE CAKE ASSORTED 10/-", chainPerBox:8, basicRate:517.69, pcsPerBox:72, openingBoxes:25, openingChains:0 },
  { code:"SB133", name:"VEG DONUT CHOCO 20/-", chainPerBox:4, basicRate:575.23, pcsPerBox:4, openingBoxes:2, openingChains:0 },
  { code:"SB134", name:"VEG DONUT STRAW 20/-", chainPerBox:4, basicRate:575.23, pcsPerBox:4, openingBoxes:2, openingChains:0 },
  { code:"SB201", name:"ELAICHI TOAST 10/-", chainPerBox:40, basicRate:305.79, pcsPerBox:40, openingBoxes:30, openingChains:0 },
  { code:"SB301", name:"YUMYUM NOODLES 5/-", chainPerBox:12, basicRate:495.90, pcsPerBox:144, openingBoxes:12, openingChains:0 },
  { code:"SB303", name:"YUMYUM NOODLES 10/-", chainPerBox:12, basicRate:490.45, pcsPerBox:72, openingBoxes:10, openingChains:0 }
"""

seed_info = {}
for line in seed_text.strip().split('\n'):
    m = re.search(r'code:"([^"]+)".*?basicRate:([0-9.]+).*?pcsPerBox:(\d+).*?chainPerBox:(\d+)', line)
    if m:
        seed_info[m.group(1)] = {
            "basicRate": float(m.group(2)),
            "pcsPerBox": int(m.group(3)),
            "chainPerBox": int(m.group(4))
        }

with open(r'c:\Users\rishi\OneDrive\Pictures\complain box\sobisco_order\lib\main.dart', 'r', encoding='utf-8') as f:
    dart_text = f.read()

products = re.findall(r"Product\(\s*'([^']+)'\s*,\s*'([^']+)'\s*,\s*(\d+)\s*\)", dart_text)

catalog = []
for code, name, stock in products:
    # Extract MRP if present in name like (5/- RS) or 10/-
    mrp_match = re.search(r'(\d+)/-', name)
    mrp = float(mrp_match.group(1)) if mrp_match else 10.0
    
    info = seed_info.get(code)
    if info:
        basic_rate = info["basicRate"]
        pcs_per_box = info["pcsPerBox"]
        # landed purchase per piece = (basic_rate * 1.05) / pcs_per_box
        purchase_pc = round((basic_rate * 1.05) / pcs_per_box, 2)
        # wholesale box rate = basic_rate
        box_rate = basic_rate
    else:
        # standard FMCG biscuit margins: 12-15% retail margin
        purchase_pc = round(mrp * 0.82, 2)
        pcs_per_box = 144 if mrp <= 5 else (72 if mrp <= 10 else 24)
        box_rate = round(purchase_pc * pcs_per_box, 2)

    wholesale_pc = round(purchase_pc * 1.05, 2)

    cat = "Biscuits"
    uname = name.upper()
    if any(k in uname for k in ['CAKE', 'SWISROL', 'DONUT', 'CREAM ROLL', 'SLICE']):
        cat = "Cakes"
    elif 'TOAST' in uname or 'RUSK' in uname:
        cat = "Toast"
    elif 'NOODLE' in uname:
        cat = "Noodles"

    catalog.append({
        "code": code,
        "name": name,
        "category": cat,
        "mrp": mrp,
        "purchasePiece": purchase_pc,
        "wholesalePiece": wholesale_pc,
        "boxRate": box_rate,
        "pcsPerBox": pcs_per_box,
        "stock": int(stock)
    })

print(f"Generated {len(catalog)} real Sobisco products from Sobisco app!")
with open("sobisco_real_products.json", "w", encoding="utf-8") as f:
    json.dump(catalog, f, indent=2)

for item in catalog[:15]:
    print(f"{item['code']:6} | {item['name']:40} | MRP: {item['mrp']:5.1f} | BoxRate: {item['boxRate']:7.2f} | Pcs/Box: {item['pcsPerBox']:3}")
