# FmcgErp — Restore Guide After Laptop Reset

This repository contains the complete **FmcgErp** application (including all features: Billing, Bill Languages, Order Chat, Companion App, Products, Sale History) and a full backup of your local database and files in `backup_data/`.

## Steps to Restore

1. **Install prerequisites** (if not already installed):
   - [.NET 8 / 9 SDK](https://dotnet.microsoft.com/download)
   - [Git](https://git-scm.com/downloads)

2. **Clone this repository**:
   ```powershell
   git clone https://github.com/Rishi0073/FmcgErp.git
   cd FmcgErp
   ```

3. **Restore your database, invoices, and product images**:
   ```powershell
   $dst = "$env:LOCALAPPDATA\FmcgErp"
   New-Item -ItemType Directory -Force -Path $dst | Out-Null
   Copy-Item ".\backup_data\fmcgerp.db" "$dst\fmcgerp.db" -Force
   if (Test-Path ".\backup_data\Invoices") { Copy-Item ".\backup_data\Invoices" "$dst\Invoices" -Recurse -Force }
   if (Test-Path ".\backup_data\ProductImages") { Copy-Item ".\backup_data\ProductImages" "$dst\ProductImages" -Recurse -Force }
   ```

4. **Run the application**:
   ```powershell
   dotnet run --project src/FmcgErp.Desktop
   ```
