using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FmcgErp.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Uom> Uoms => Set<Uom>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Party> Parties => Set<Party>();
    public DbSet<PartyPayment> PartyPayments => Set<PartyPayment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<Voucher> Vouchers => Set<Voucher>();
    public DbSet<SalesReturn> SalesReturns => Set<SalesReturn>();
    public DbSet<SalesReturnLine> SalesReturnLines => Set<SalesReturnLine>();
    public DbSet<HeldBill> HeldBills => Set<HeldBill>();
    public DbSet<HeldBillLine> HeldBillLines => Set<HeldBillLine>();
    public DbSet<ChatOrder> ChatOrders => Set<ChatOrder>();
    public DbSet<ChatOrderLine> ChatOrderLines => Set<ChatOrderLine>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductBarcode> ProductBarcodes => Set<ProductBarcode>();
    public DbSet<Batch> Batches => Set<Batch>();
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();
    public DbSet<StockLedger> StockLedgers => Set<StockLedger>();
    public DbSet<SalesInvoice> SalesInvoices => Set<SalesInvoice>();
    public DbSet<SalesInvoiceLine> SalesInvoiceLines => Set<SalesInvoiceLine>();
    public DbSet<SalesPayment> SalesPayments => Set<SalesPayment>();
    public DbSet<User> Users => Set<User>();
    public DbSet<NumberSeries> NumberSeries => Set<NumberSeries>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        ConfigureDecimalStorage(b);

        b.Entity<Company>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Gstin).HasMaxLength(15);
            e.Property(x => x.StateCode).HasMaxLength(2).IsRequired();
        });

        b.Entity<Brand>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.Name }).IsUnique();
        });

        b.Entity<Category>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.Name }).IsUnique();
        });

        b.Entity<Uom>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(10).IsRequired();
            e.Property(x => x.Name).HasMaxLength(50).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<Warehouse>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.Name }).IsUnique();
        });

        b.Entity<Party>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Mobile).HasMaxLength(20);
            e.Property(x => x.Gstin).HasMaxLength(15);
            e.Property(x => x.StateCode).HasMaxLength(2);
            e.HasIndex(x => new { x.CompanyId, x.Type, x.Name });
            // Customers are looked up by phone number at the till constantly.
            e.HasIndex(x => new { x.CompanyId, x.Mobile });
        });

        b.Entity<PartyPayment>(e =>
        {
            e.Property(x => x.ReferenceNumber).HasMaxLength(60);
            e.Property(x => x.ReceiptNumber).HasMaxLength(40);
            e.Property(x => x.ReversalReason).HasMaxLength(250);
            e.HasIndex(x => new { x.CompanyId, x.PartyId, x.PaidAtUtc });
            e.HasIndex(x => new { x.CompanyId, x.ReceiptNumber });
            e.HasOne(x => x.Party).WithMany().HasForeignKey(x => x.PartyId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Allocations).WithOne(a => a.Payment)
                .HasForeignKey(a => a.PartyPaymentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PaymentAllocation>(e =>
        {
            e.HasIndex(x => x.SalesInvoiceId);
        });

        b.Entity<SalesReturn>(e =>
        {
            e.Property(x => x.ReturnNumber).HasMaxLength(40).IsRequired();
            e.Property(x => x.InvoiceNumber).HasMaxLength(40);
            e.Property(x => x.CustomerName).HasMaxLength(250);
            e.Property(x => x.Reason).HasMaxLength(250);
            e.HasIndex(x => new { x.CompanyId, x.ReturnedAtUtc });
            e.HasIndex(x => new { x.CompanyId, x.ReturnNumber }).IsUnique();
            e.HasIndex(x => x.SalesInvoiceId);
            e.HasOne(x => x.Invoice).WithMany().HasForeignKey(x => x.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Lines).WithOne(l => l.Return)
                .HasForeignKey(l => l.SalesReturnId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SalesReturnLine>(e =>
        {
            e.Property(x => x.ProductName).HasMaxLength(250);
            e.Property(x => x.UomCode).HasMaxLength(10);
            e.HasIndex(x => x.SalesInvoiceLineId);
        });

        b.Entity<HeldBill>(e =>
        {
            e.Property(x => x.CustomerName).HasMaxLength(250);
            e.HasIndex(x => new { x.CompanyId, x.HeldAtUtc });
            e.HasIndex(x => x.SessionId).IsUnique();
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Lines).WithOne(l => l.Bill)
                .HasForeignKey(l => l.HeldBillId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<HeldBillLine>(e =>
        {
            e.Property(x => x.ProductName).HasMaxLength(250);
            e.Property(x => x.UomCode).HasMaxLength(10);
            e.Property(x => x.HsnCode).HasMaxLength(20);
        });

        b.Entity<ChatOrder>(e =>
        {
            e.Property(x => x.CustomerName).HasMaxLength(250);
            e.Property(x => x.CustomerPhone).HasMaxLength(30);
            e.Property(x => x.InvoiceNumber).HasMaxLength(60);
            e.Property(x => x.StatusMessage).HasMaxLength(500);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.OrderGuid).IsUnique();
            e.HasIndex(x => new { x.CompanyId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.CompanyId, x.Status, x.CreatedAtUtc });
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.ChatOrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ChatOrderLine>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(250);
            e.Property(x => x.SourceText).HasMaxLength(500);
        });

        b.Entity<Voucher>(e =>
        {
            e.Property(x => x.VoucherNumber).HasMaxLength(40).IsRequired();
            e.Property(x => x.Category).HasMaxLength(80).IsRequired();
            e.Property(x => x.Description).HasMaxLength(250);
            e.Property(x => x.ReversalReason).HasMaxLength(250);
            e.HasIndex(x => new { x.CompanyId, x.Kind, x.VoucherDateUtc });
            e.HasIndex(x => new { x.CompanyId, x.VoucherNumber });
        });

        b.Entity<Product>(e =>
        {
            e.Property(x => x.Sku).HasMaxLength(60).IsRequired();
            e.Property(x => x.Name).HasMaxLength(250).IsRequired();
            e.Property(x => x.SearchKey).HasMaxLength(250).IsRequired();
            e.Property(x => x.HsnCode).HasMaxLength(10);

            e.HasIndex(x => new { x.CompanyId, x.Sku }).IsUnique();

            // Unique only among products that actually have a number: the filter lets every
            // barcoded product leave it null without colliding.
            e.HasIndex(x => new { x.CompanyId, x.InternalNumber })
                .IsUnique()
                .HasFilter("\"InternalNumber\" IS NOT NULL");
            // Type-ahead search over 100k+ rows leans on this; SQLite can use it for a
            // LIKE 'PREFIX%' scan because SearchKey is stored uppercased and normalised.
            e.HasIndex(x => new { x.CompanyId, x.SearchKey });
            e.HasIndex(x => new { x.CompanyId, x.IsActive });

            e.HasOne(x => x.Brand).WithMany().HasForeignKey(x => x.BrandId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Uom).WithMany().HasForeignKey(x => x.UomId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ProductBarcode>(e =>
        {
            e.Property(x => x.Barcode).HasMaxLength(60).IsRequired();
            // The single hottest lookup in the app: one indexed hit per scanner beep.
            e.HasIndex(x => x.Barcode).IsUnique();
            e.HasOne(x => x.Product).WithMany(p => p.Barcodes).HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Batch>(e =>
        {
            e.Property(x => x.BatchNo).HasMaxLength(60).IsRequired();
            e.HasIndex(x => new { x.ProductId, x.BatchNo }).IsUnique();
            e.HasIndex(x => x.ExpiryDate);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<StockLevel>(e =>
        {
            e.HasIndex(x => new { x.CompanyId, x.ProductId, x.WarehouseId, x.BatchId }).IsUnique();
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Batch).WithMany().HasForeignKey(x => x.BatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<StockLedger>(e =>
        {
            e.Property(x => x.ReferenceType).HasMaxLength(50);
            e.Property(x => x.ReferenceNumber).HasMaxLength(60);
            e.HasIndex(x => new { x.CompanyId, x.ProductId, x.MovedAtUtc });
            e.HasIndex(x => new { x.ReferenceType, x.ReferenceId });
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<SalesInvoice>(e =>
        {
            e.Property(x => x.InvoiceNumber).HasMaxLength(40).IsRequired();
            e.Property(x => x.CustomerName).HasMaxLength(200).IsRequired();
            e.Property(x => x.FinancialYear).HasMaxLength(10).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.InvoiceNumber }).IsUnique();
            e.HasIndex(x => new { x.CompanyId, x.InvoiceDateUtc });
            e.HasIndex(x => new { x.CompanyId, x.CustomerId });

            e.HasMany(x => x.Lines).WithOne(x => x.Invoice!).HasForeignKey(x => x.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Payments).WithOne(x => x.Invoice!).HasForeignKey(x => x.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SalesInvoiceLine>(e =>
        {
            e.Property(x => x.ProductName).HasMaxLength(250).IsRequired();
            e.Property(x => x.UomCode).HasMaxLength(10).IsRequired();
            e.HasIndex(x => x.ProductId);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<SalesPayment>(e =>
        {
            e.Property(x => x.ReferenceNumber).HasMaxLength(60);
        });

        b.Entity<User>(e =>
        {
            e.Property(x => x.Username).HasMaxLength(60).IsRequired();
            e.Property(x => x.FullName).HasMaxLength(150).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.Username }).IsUnique();
        });

        b.Entity<NumberSeries>(e =>
        {
            e.Property(x => x.DocumentType).HasMaxLength(50).IsRequired();
            e.Property(x => x.FinancialYear).HasMaxLength(10).IsRequired();
            e.Property(x => x.Prefix).HasMaxLength(20).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.DocumentType, x.FinancialYear }).IsUnique();
        });

        b.Entity<AppSetting>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(100).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.Key }).IsUnique();
        });

        b.Entity<AuditLog>(e =>
        {
            e.Property(x => x.Action).HasMaxLength(100).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(80);
            e.Property(x => x.EntityId).HasMaxLength(40);
            e.HasIndex(x => new { x.CompanyId, x.AtUtc });
        });
    }

    /// <summary>
    /// SQLite has no decimal type. EF Core's default is to store decimals as TEXT, which breaks
    /// ORDER BY (lexicographic: "9.00" sorts after "10.00") and blocks SQL-side SUM. Every report
    /// in this app aggregates money in the database, so decimals are stored as REAL instead.
    /// All arithmetic still happens in <c>decimal</c> in C#; doubles are only a storage format,
    /// and at 8-byte precision they carry ~15 significant digits, far more than the 2-decimal
    /// rupee amounts and 3-decimal kilogram quantities this system deals in.
    /// </summary>
    private static void ConfigureDecimalStorage(ModelBuilder b)
    {
        var converter = new ValueConverter<decimal, double>(
            v => (double)v,
            v => (decimal)v);

        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                if (property.ClrType == typeof(decimal) || property.ClrType == typeof(decimal?))
                {
                    property.SetValueConverter(property.ClrType == typeof(decimal)
                        ? converter
                        : new ValueConverter<decimal?, double?>(
                            v => v.HasValue ? (double)v.Value : null,
                            v => v.HasValue ? (decimal)v.Value : null));
                }
            }
        }
    }
}
