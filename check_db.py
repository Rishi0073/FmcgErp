import sqlite3
import os

db_path = os.path.expandvars(r'%LOCALAPPDATA%\FmcgErp\fmcgerp.db')
conn = sqlite3.connect(db_path)
cur = conn.cursor()
cur.execute("SELECT COUNT(*) FROM Products WHERE BrandId = (SELECT Id FROM Brands WHERE Name = 'Sobisco')")
print("Total Sobisco products now in DB:", cur.fetchone()[0])
cur.execute("SELECT Sku, Name, WholesalePrice, Mrp, InternalNumber FROM Products WHERE BrandId = (SELECT Id FROM Brands WHERE Name = 'Sobisco') LIMIT 15")
for r in cur.fetchall():
    print(r)
