using FmcgErp.Core.Ai;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Ledger;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Orders;

public enum ChatOrderSort { Newest, Oldest, Number, Customer }

public sealed record ChatOrderQuery(
    string? Search = null,
    ChatOrderStatus? Status = null,
    ChatOrderSort Sort = ChatOrderSort.Newest,
    int Skip = 0,
    int Take = 50);

/// <summary>One order as it appears in the list — light enough to page through thousands.</summary>
public sealed record ChatOrderRow(
    long Id, int Number, string? CustomerName, string TextPreview, int ItemCount,
    ChatOrderStatus Status, string? StatusMessage, string? InvoiceNumber, long? SalesInvoiceId,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

public sealed record ChatOrderPage(IReadOnlyList<ChatOrderRow> Rows, int Total);

public sealed record ChatOrderCounts(
    int Total, int Draft, int NeedsReview, int ReadyToConfirm, int Confirmed, int Failed);

public sealed record ChatOrderLineEdit(
    int? ProductId, string Name, decimal Quantity, decimal UnitPrice,
    string SourceText, bool LowConfidence);

/// <summary>Everything the editor can change. <see cref="Version"/> must match what is saved.</summary>
public sealed record ChatOrderEdit(
    long Id, int Version, string OriginalText, string? CustomerName, string? CustomerPhone,
    IReadOnlyList<ChatOrderLineEdit> Lines);

public sealed record ConfirmOptions(
    int WarehouseId, int? UserId, string? PrintLanguageCode, bool SaveNewProducts);

/// <summary>A refusal the shopkeeper can read and act on as it stands.</summary>
public sealed class ChatOrderException : Exception
{
    public ChatOrderException(string message) : base(message) { }
}

/// <summary>Someone else changed the order after this editor loaded it.</summary>
public sealed class ChatOrderConflictException : Exception
{
    public ChatOrderConflictException()
        : base("This order was changed somewhere else. It has been reloaded — please redo your edit.") { }
}

public sealed record NewChatOrderDraft(
    string? CustomerName, string? CustomerPhone, string OriginalText);

public interface IChatOrderService
{
    Task<ChatOrder> CreateAsync(int companyId, int? userId, string text,
        CancellationToken ct = default);

    Task<IReadOnlyList<ChatOrder>> CreateBatchAsync(int companyId, int? userId,
        IReadOnlyList<NewChatOrderDraft> drafts, CancellationToken ct = default);

    Task<ChatOrderPage> ListAsync(int companyId, ChatOrderQuery query,
        CancellationToken ct = default);

    Task<ChatOrderCounts> CountsAsync(int companyId, CancellationToken ct = default);

    Task<ChatOrder?> GetAsync(int companyId, long id, CancellationToken ct = default);

    Task<ChatOrder> SaveAsync(int companyId, ChatOrderEdit edit, CancellationToken ct = default);

    /// <summary>Has the AI read the order's text. Never throws for an AI failure — the order is marked Failed instead.</summary>
    Task<ChatOrder> ProcessAsync(int companyId, long id, AiEndpoint endpoint,
        IReadOnlyList<ProductLookup> catalog, CancellationToken ct = default);

    Task<ChatOrder> DuplicateAsync(int companyId, long id, CancellationToken ct = default);

    Task DeleteAsync(int companyId, long id, CancellationToken ct = default);

    /// <summary>Deletes confirmed orders after their bills have been printed or saved.</summary>
    Task DeletePrintedAsync(int companyId, IReadOnlyList<long> ids, CancellationToken ct = default);

    /// <summary>
    /// Turns a checked order into a real cash-paid sales invoice. Confirming the same order twice
    /// returns the invoice it already made rather than making another.
    /// </summary>
    Task<ChatOrder> ConfirmAsync(int companyId, long id, ConfirmOptions options,
        CancellationToken ct = default);

    /// <summary>After a crash, anything left "Processing" is not being read any more.</summary>
    Task RecoverInterruptedAsync(int companyId, CancellationToken ct = default);
}

public class ChatOrderService : IChatOrderService
{
    // A line the AI was less sure of than this stays flagged until someone looks at it.
    public const double ConfidenceThreshold = 0.75;

    // Confirming writes an invoice, so two confirmations must never overlap.
    private static readonly SemaphoreSlim ConfirmLock = new(1, 1);

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IOrderChatService _ai;
    private readonly IPricingService _pricing;
    private readonly IProductLookupService _lookup;
    private readonly IProductService _products;
    private readonly ICustomerLedgerService _ledger;
    private readonly IBillingService _billing;

    public ChatOrderService(
        IDbContextFactory<AppDbContext> dbFactory,
        IOrderChatService ai,
        IPricingService pricing,
        IProductLookupService lookup,
        IProductService products,
        ICustomerLedgerService ledger,
        IBillingService billing)
    {
        _dbFactory = dbFactory;
        _ai = ai;
        _pricing = pricing;
        _lookup = lookup;
        _products = products;
        _ledger = ledger;
        _billing = billing;
    }

    // ───────────────────────── create / read ─────────────────────────

    public async Task<ChatOrder> CreateAsync(int companyId, int? userId, string text,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var order = new ChatOrder
        {
            CompanyId = companyId,
            UserId = userId,
            OriginalText = text ?? "",
            Number = await NextNumberAsync(db, companyId, ct),
        };

        db.ChatOrders.Add(order);
        await db.SaveChangesAsync(ct);
        return order;
    }

    public async Task<IReadOnlyList<ChatOrder>> CreateBatchAsync(int companyId, int? userId,
        IReadOnlyList<NewChatOrderDraft> drafts, CancellationToken ct = default)
    {
        if (drafts.Count == 0) return Array.Empty<ChatOrder>();

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var startNumber = await NextNumberAsync(db, companyId, ct);
        var orders = new List<ChatOrder>(drafts.Count);

        for (int i = 0; i < drafts.Count; i++)
        {
            var d = drafts[i];
            var order = new ChatOrder
            {
                CompanyId = companyId,
                UserId = userId,
                Number = startNumber + i,
                CustomerName = d.CustomerName,
                CustomerPhone = d.CustomerPhone,
                OriginalText = d.OriginalText ?? "",
                Status = ChatOrderStatus.Draft,
            };
            db.ChatOrders.Add(order);
            orders.Add(order);
        }

        await db.SaveChangesAsync(ct);
        return orders;
    }

    private static async Task<int> NextNumberAsync(AppDbContext db, int companyId, CancellationToken ct) =>
        (await db.ChatOrders.Where(o => o.CompanyId == companyId)
            .MaxAsync(o => (int?)o.Number, ct) ?? 0) + 1;

    public async Task<ChatOrderPage> ListAsync(int companyId, ChatOrderQuery query,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var q = db.ChatOrders.AsNoTracking().Where(o => o.CompanyId == companyId);

        if (query.Status is { } status) q = q.Where(o => o.Status == status);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim();
            var like = $"%{s}%";
            var asNumber = int.TryParse(s.TrimStart('#'), out var n) ? n : -1;
            q = q.Where(o =>
                o.Number == asNumber
                || (o.CustomerName != null && EF.Functions.Like(o.CustomerName, like))
                || (o.CustomerPhone != null && EF.Functions.Like(o.CustomerPhone, like))
                || EF.Functions.Like(o.OriginalText, like));
        }

        var total = await q.CountAsync(ct);

        q = query.Sort switch
        {
            ChatOrderSort.Oldest => q.OrderBy(o => o.CreatedAtUtc).ThenBy(o => o.Id),
            ChatOrderSort.Number => q.OrderBy(o => o.Number),
            ChatOrderSort.Customer => q.OrderBy(o => o.CustomerName).ThenBy(o => o.Number),
            _ => q.OrderByDescending(o => o.CreatedAtUtc).ThenByDescending(o => o.Id),
        };

        var raw = await q
            .Skip(Math.Max(0, query.Skip))
            .Take(Math.Clamp(query.Take, 1, 500))
            .Select(o => new
            {
                o.Id, o.Number, o.CustomerName,
                Text = o.OriginalText.Length > 120 ? o.OriginalText.Substring(0, 120) : o.OriginalText,
                Items = o.Lines.Count,
                o.Status, o.StatusMessage, o.InvoiceNumber, o.SalesInvoiceId,
                o.CreatedAtUtc, o.UpdatedAtUtc,
            })
            .ToListAsync(ct);

        var rows = raw.Select(r => new ChatOrderRow(
            r.Id, r.Number, r.CustomerName, OneLine(r.Text), r.Items, r.Status, r.StatusMessage,
            r.InvoiceNumber, r.SalesInvoiceId, r.CreatedAtUtc, r.UpdatedAtUtc)).ToList();

        return new ChatOrderPage(rows, total);
    }

    private static string OneLine(string s) =>
        string.Join(" ", s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()));

    public async Task<ChatOrderCounts> CountsAsync(int companyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var groups = await db.ChatOrders.AsNoTracking()
            .Where(o => o.CompanyId == companyId)
            .GroupBy(o => o.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        int Of(ChatOrderStatus s) => groups.FirstOrDefault(g => g.Status == s)?.Count ?? 0;

        // "Draft" for the header counts orders still being worked on before a person has looked.
        return new ChatOrderCounts(
            groups.Sum(g => g.Count),
            Of(ChatOrderStatus.Draft) + Of(ChatOrderStatus.Processing),
            Of(ChatOrderStatus.NeedsReview),
            Of(ChatOrderStatus.ReadyToConfirm),
            Of(ChatOrderStatus.Confirmed),
            Of(ChatOrderStatus.Failed));
    }

    public async Task<ChatOrder?> GetAsync(int companyId, long id, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var order = await db.ChatOrders.AsNoTracking()
            .Include(o => o.Lines)
            .FirstOrDefaultAsync(o => o.Id == id && o.CompanyId == companyId, ct);
        order?.Lines.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
        return order;
    }

    // ───────────────────────── edit ─────────────────────────

    public async Task<ChatOrder> SaveAsync(int companyId, ChatOrderEdit edit,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var order = await LoadTrackedAsync(db, companyId, edit.Id, ct);

        if (order.Status == ChatOrderStatus.Confirmed)
            throw new ChatOrderException(
                $"Order {order.Number} is already confirmed as bill {order.InvoiceNumber}, so it can't be edited.");
        if (order.Status == ChatOrderStatus.Processing)
            throw new ChatOrderException("The AI is reading this order right now. Try again in a moment.");
        if (order.Version != edit.Version) throw new ChatOrderConflictException();

        order.OriginalText = edit.OriginalText ?? "";
        order.CustomerName = Clean(edit.CustomerName);
        order.CustomerPhone = Clean(edit.CustomerPhone);

        db.ChatOrderLines.RemoveRange(order.Lines);
        order.Lines = edit.Lines
            .Select((l, i) => new ChatOrderLine
            {
                SortOrder = i,
                SourceText = l.SourceText ?? "",
                ProductId = l.ProductId,
                Name = (l.Name ?? "").Trim(),
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                LowConfidence = l.LowConfidence,
            }).ToList();

        // With no lines there is nothing to judge, so the order keeps whatever state it was in.
        if (order.Lines.Count > 0) Apply(order, Evaluate(order));

        Touch(order);
        await db.SaveChangesAsync(ct);
        return order;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void Touch(ChatOrder order)
    {
        order.Version++;
        order.UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// A line is complete when it has something to call it, a quantity and a price. The order is
    /// ready once every line is complete and no line is still waiting for someone to check it.
    /// </summary>
    public static (ChatOrderStatus Status, string? Message) Evaluate(ChatOrder order)
    {
        if (order.Lines.Count == 0)
            return (ChatOrderStatus.NeedsReview, "No items yet — add them by hand or fix the text and process again.");

        var incomplete = order.Lines.Count(l =>
            l.Quantity <= 0m || l.UnitPrice <= 0m
            || (l.ProductId is null && string.IsNullOrWhiteSpace(l.Name)));
        var unsure = order.Lines.Count(l => l.LowConfidence);

        if (incomplete > 0)
            return (ChatOrderStatus.NeedsReview, $"{incomplete} item(s) need a quantity or price.");
        if (unsure > 0)
            return (ChatOrderStatus.NeedsReview, $"{unsure} item(s) are not certain — please check them.");

        return (ChatOrderStatus.ReadyToConfirm, null);
    }

    private static void Apply(ChatOrder order, (ChatOrderStatus Status, string? Message) result)
    {
        order.Status = result.Status;
        order.StatusMessage = result.Message;
    }

    private static async Task<ChatOrder> LoadTrackedAsync(AppDbContext db, int companyId, long id,
        CancellationToken ct)
    {
        var order = await db.ChatOrders.Include(o => o.Lines)
            .FirstOrDefaultAsync(o => o.Id == id && o.CompanyId == companyId, ct)
            ?? throw new ChatOrderException("That order no longer exists.");
        order.Lines.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
        return order;
    }

    // ───────────────────────── AI processing ─────────────────────────

    public async Task<ChatOrder> ProcessAsync(int companyId, long id, AiEndpoint endpoint,
        IReadOnlyList<ProductLookup> catalog, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var order = await LoadTrackedAsync(db, companyId, id, ct);

        if (order.Status == ChatOrderStatus.Confirmed)
            throw new ChatOrderException($"Order {order.Number} is already confirmed.");
        if (order.Status == ChatOrderStatus.Processing)
            throw new ChatOrderException("The AI is already reading this order.");
        if (string.IsNullOrWhiteSpace(order.OriginalText))
            throw new ChatOrderException("Enter the order's text first.");

        order.Status = ChatOrderStatus.Processing;
        order.StatusMessage = null;
        Touch(order);
        await db.SaveChangesAsync(ct);

        OrderAnalysis analysis;
        try
        {
            analysis = await _ai.AnalyseAsync(endpoint, order.OriginalText, catalog, ct);
        }
        catch (AiException ex)
        {
            return await FailAsync(db, order, ex.Message, ct);
        }
        catch (OperationCanceledException)
        {
            return await FailAsync(db, order, "Reading was cancelled. Press Process to try again.", CancellationToken.None);
        }
        catch (Exception)
        {
            return await FailAsync(db, order, "Something went wrong reading this order. Try again.", ct);
        }

        // Only fill what the message said; never overwrite what the shopkeeper typed.
        if (string.IsNullOrWhiteSpace(order.CustomerName) && analysis.CustomerName is not null)
            order.CustomerName = analysis.CustomerName;
        if (string.IsNullOrWhiteSpace(order.CustomerPhone) && analysis.CustomerPhone is not null)
            order.CustomerPhone = analysis.CustomerPhone;

        var existing = await FindExistingAsync(companyId, order.CustomerName ?? "", order.CustomerPhone, ct);
        var tier = existing?.PriceTier ?? PriceTier.Retail;

        var byId = catalog.ToDictionary(p => p.Id);
        var matchedIds = analysis.Lines
            .Where(l => l.ProductId is int pid && byId.ContainsKey(pid))
            .Select(l => l.ProductId!.Value).Distinct().ToList();
        var products = await db.Products.Where(p => matchedIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, ct);

        db.ChatOrderLines.RemoveRange(order.Lines);
        order.Lines = analysis.Lines.Select((d, i) =>
        {
            var matched = d.ProductId is int pid && byId.ContainsKey(pid);
            return new ChatOrderLine
            {
                SortOrder = i,
                SourceText = d.Text ?? "",
                ProductId = matched ? d.ProductId : null,
                Name = matched ? byId[d.ProductId!.Value].Name : Capitalise(d.Name ?? d.Text),
                Quantity = d.Quantity > 0m ? d.Quantity : 1m,
                UnitPrice = matched && products.TryGetValue(d.ProductId!.Value, out var p)
                    ? _pricing.GetUnitPrice(p, tier) : 0m,
                LowConfidence = matched && d.Confidence < ConfidenceThreshold,
            };
        }).ToList();

        Apply(order, order.Lines.Count == 0
            ? (ChatOrderStatus.NeedsReview, "The AI found no items in that message.")
            : Evaluate(order));

        Touch(order);
        await db.SaveChangesAsync(ct);
        return order;
    }

    private static async Task<ChatOrder> FailAsync(AppDbContext db, ChatOrder order, string message,
        CancellationToken ct)
    {
        // The original text and any lines already on the order are left exactly as they were.
        order.Status = ChatOrderStatus.Failed;
        order.StatusMessage = message;
        Touch(order);
        await db.SaveChangesAsync(ct);
        return order;
    }

    private static string Capitalise(string? s) =>
        s?.Trim() is { Length: > 0 } t ? char.ToUpperInvariant(t[0]) + t[1..] : "";

    public async Task RecoverInterruptedAsync(int companyId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await db.ChatOrders
            .Where(o => o.CompanyId == companyId && o.Status == ChatOrderStatus.Processing)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, ChatOrderStatus.Failed)
                .SetProperty(o => o.StatusMessage,
                    "The app closed while this was being read. Press Process to try again.")
                .SetProperty(o => o.Version, o => o.Version + 1), ct);
    }

    // ───────────────────────── duplicate / delete ─────────────────────────

    public async Task<ChatOrder> DuplicateAsync(int companyId, long id, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var source = await LoadTrackedAsync(db, companyId, id, ct);

        var copy = new ChatOrder
        {
            CompanyId = companyId,
            UserId = source.UserId,
            Number = await NextNumberAsync(db, companyId, ct),
            OriginalText = source.OriginalText,
            CustomerId = source.CustomerId,
            CustomerName = source.CustomerName,
            CustomerPhone = source.CustomerPhone,
            Lines = source.Lines.Select(l => new ChatOrderLine
            {
                SortOrder = l.SortOrder,
                SourceText = l.SourceText,
                ProductId = l.ProductId,
                Name = l.Name,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                LowConfidence = l.LowConfidence,
            }).ToList(),
        };

        // A copy is a fresh order: never confirmed, never linked to the original's bill.
        if (copy.Lines.Count > 0) Apply(copy, Evaluate(copy));

        db.ChatOrders.Add(copy);
        await db.SaveChangesAsync(ct);
        return copy;
    }

    public async Task DeleteAsync(int companyId, long id, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var order = await db.ChatOrders
            .FirstOrDefaultAsync(o => o.Id == id && o.CompanyId == companyId, ct);
        if (order is null) return;

        if (order.Status == ChatOrderStatus.Confirmed)
            throw new ChatOrderException(
                $"Order {order.Number} became bill {order.InvoiceNumber}, so it can't be deleted here.");
        if (order.Status == ChatOrderStatus.Processing)
            throw new ChatOrderException("The AI is reading this order right now. Try again in a moment.");

        db.ChatOrders.Remove(order);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeletePrintedAsync(int companyId, IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return;
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var orders = await db.ChatOrders
            .Where(o => o.CompanyId == companyId && ids.Contains(o.Id))
            .ToListAsync(ct);

        if (orders.Count == 0) return;

        db.ChatOrders.RemoveRange(orders);
        await db.SaveChangesAsync(ct);
    }


    // ───────────────────────── confirm → real invoice ─────────────────────────

    public async Task<ChatOrder> ConfirmAsync(int companyId, long id, ConfirmOptions options,
        CancellationToken ct = default)
    {
        await ConfirmLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var order = await LoadTrackedAsync(db, companyId, id, ct);

            if (order.Status == ChatOrderStatus.Confirmed) return order;      // idempotent

            var (status, message) = Evaluate(order);
            if (status != ChatOrderStatus.ReadyToConfirm)
                throw new ChatOrderException($"Order {order.Number} isn't ready: {message}");

            var marker = Marker(order);

            // A previous attempt may have saved the invoice and then been cut off before the order
            // was updated. Finding that invoice again is what stops a retry billing twice.
            var already = await db.SalesInvoices.AsNoTracking()
                .Where(i => i.CompanyId == companyId && i.Notes == marker)
                .Select(i => new { i.Id, i.InvoiceNumber })
                .FirstOrDefaultAsync(ct);
            if (already is not null)
            {
                await MarkConfirmedAsync(db, order, already.Id, already.InvoiceNumber, order.CustomerId, ct);
                return order;
            }

            var customerId = await ResolveCustomerAsync(companyId, order, ct);
            var party = customerId is int cid
                ? await db.Parties.AsNoTracking().FirstOrDefaultAsync(p => p.Id == cid, ct)
                : null;
            var company = await db.Companies.AsNoTracking().FirstAsync(c => c.Id == companyId, ct);

            var draft = new BillDraft
            {
                CompanyId = companyId,
                WarehouseId = options.WarehouseId,
                UserId = options.UserId,
                CustomerId = party?.Id,
                CustomerName = party?.Name ?? "Cash Customer",
                CustomerMobile = party?.Mobile,
                CustomerGstin = party?.Gstin,
                CustomerStateCode = party?.StateCode,
                PriceTier = party?.PriceTier ?? PriceTier.Retail,
                IsIntraState = string.IsNullOrWhiteSpace(party?.StateCode)
                               || party!.StateCode == company.StateCode,
                ApplyGst = company.IsGstEnabled,
                Notes = marker,
                PrintLanguageCode = options.PrintLanguageCode,
            };

            foreach (var line in order.Lines)
                draft.Lines.Add(await ToDraftLineAsync(companyId, options, line, ct));

            // Paid in full, in cash, by decision: the amount comes from the same arithmetic the
            // invoice itself will use, so the balance is exactly zero.
            var preview = _billing.BuildPreview(draft);
            draft.Payments.Add(new BillDraftPayment { Mode = PaymentMode.Cash, Amount = preview.GrandTotal });

            var invoice = await _billing.SaveAsync(draft, ct);
            await MarkConfirmedAsync(db, order, invoice.Id, invoice.InvoiceNumber, customerId, ct);
            return order;
        }
        finally
        {
            ConfirmLock.Release();
        }
    }

    private static string Marker(ChatOrder order) =>
        $"Order #{order.Number} [{order.OrderGuid.ToString("N")[..8]}]";

    private static async Task MarkConfirmedAsync(AppDbContext db, ChatOrder order, long invoiceId,
        string invoiceNumber, int? customerId, CancellationToken ct)
    {
        order.Status = ChatOrderStatus.Confirmed;
        order.StatusMessage = null;
        order.SalesInvoiceId = invoiceId;
        order.InvoiceNumber = invoiceNumber;
        order.CustomerId = customerId;
        order.ConfirmedAtUtc = DateTime.UtcNow;
        Touch(order);
        await db.SaveChangesAsync(ct);
    }

    private async Task<BillDraftLine> ToDraftLineAsync(int companyId, ConfirmOptions options,
        ChatOrderLine line, CancellationToken ct)
    {
        var productId = line.ProductId;

        // An item that is not in the catalogue becomes a product only when the shopkeeper said so.
        if (productId is null && options.SaveNewProducts)
        {
            var same = (await _products.FindSimilarAsync(companyId, line.Name, ct))
                .FirstOrDefault(p => string.Equals(p.Name, line.Name, StringComparison.OrdinalIgnoreCase));
            productId = same?.Id
                        ?? (await _products.CreateAsync(companyId,
                            new NewProduct { Name = line.Name, RetailPrice = line.UnitPrice }, ct)).Id;
            line.ProductId = productId;
        }

        if (productId is null)
        {
            // Billed under the customer's own name, nothing written to the catalogue.
            return new BillDraftLine
            {
                IsQuickSale = true,
                Origin = BillLineOrigin.DirectSale,
                ProductName = line.Name,
                UomCode = "PCS",
                IsPriceInclusiveOfTax = true,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
            };
        }

        var p = await _lookup.GetByIdAsync(companyId, options.WarehouseId, productId.Value, ct)
                ?? throw new ChatOrderException($"The product '{line.Name}' no longer exists.");

        return new BillDraftLine
        {
            ProductId = p.Id,
            Origin = BillLineOrigin.Catalog,
            ProductName = p.Name,
            ProductNameHindi = p.NameHindi,
            ProductNameTamil = p.NameTamil,
            HsnCode = p.HsnCode,
            UomCode = p.UomCode,
            Quantity = line.Quantity,
            UnitPrice = line.UnitPrice,
            Mrp = p.Mrp,
            CostPrice = p.PurchasePrice,
            GstRate = p.GstRate,
            CessRate = p.CessRate,
            IsPriceInclusiveOfTax = p.IsPriceInclusiveOfTax,
        };
    }

    // ───────────────────────── customer ─────────────────────────

    /// <summary>An existing customer with this phone, else this name, else a close name.</summary>
    private async Task<LedgerParty?> FindExistingAsync(int companyId, string name, string? phone,
        CancellationToken ct)
    {
        name = name.Trim();
        if (name.Length == 0 && phone is null) return null;

        var similar = await _ledger.FindSimilarAsync(companyId, name, phone, ct);
        return (phone is null ? null : similar.FirstOrDefault(c => c.Mobile == phone))
               ?? similar.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
               ?? (name.Length >= 3 ? similar.FirstOrDefault() : null);
    }

    /// <summary>
    /// Finds the customer the order is from, or adds them. A phone number is added to an existing
    /// customer only when they have none — a saved number is never overwritten.
    /// </summary>
    private async Task<int?> ResolveCustomerAsync(int companyId, ChatOrder order, CancellationToken ct)
    {
        var name = order.CustomerName?.Trim() ?? "";
        var phone = Clean(order.CustomerPhone);

        var match = await FindExistingAsync(companyId, name, phone, ct);
        if (match is not null)
        {
            if (phone is not null && string.IsNullOrWhiteSpace(match.Mobile)
                && await _ledger.GetPartyAsync(companyId, match.Id, ct) is { } party)
            {
                await _ledger.UpdateAsync(companyId, party.Id, new CustomerDetails
                {
                    Name = party.Name, Mobile = phone, Address = party.Address, City = party.City,
                    Type = party.Type, PriceTier = party.PriceTier, CreditLimit = party.CreditLimit,
                    OpeningBalance = party.OpeningBalance, RouteName = party.RouteName,
                }, ct);
            }
            return match.Id;
        }

        if (name.Length == 0) return null;      // a phone number alone cannot make a customer

        return (await _ledger.CreateAsync(companyId, new CustomerDetails { Name = name, Mobile = phone }, ct)).Id;
    }
}
