namespace FmcgErp.Domain;

public enum ChatOrderStatus
{
    /// <summary>Text entered, not yet read by the AI.</summary>
    Draft = 0,

    /// <summary>The AI is reading it right now.</summary>
    Processing = 1,

    /// <summary>Read, but something needs a person's eye before it can be confirmed.</summary>
    NeedsReview = 2,

    /// <summary>Every line is complete and checked.</summary>
    ReadyToConfirm = 3,

    /// <summary>Confirmed by the shopkeeper; a real sales invoice exists for it.</summary>
    Confirmed = 4,

    /// <summary>The AI step failed. The original text is kept and it can be retried.</summary>
    Failed = 5,
}

/// <summary>
/// A customer's order as it moves from pasted message to confirmed bill. Each one is its own
/// record with its own id, text, lines and status, so working on one can never touch another.
///
/// Confirming creates a real <see cref="SalesInvoice"/>; this row is the review record that
/// stays behind it, holding the original message and a link to the invoice it became.
/// </summary>
public class ChatOrder
{
    public long Id { get; set; }
    public int CompanyId { get; set; }

    /// <summary>Stable identity that never changes, whatever the running number does.</summary>
    public Guid OrderGuid { get; set; } = Guid.NewGuid();

    /// <summary>The short running number shown to the shopkeeper: Order 1, 2, 3 …</summary>
    public int Number { get; set; }

    public string OriginalText { get; set; } = "";

    public int? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerPhone { get; set; }

    public ChatOrderStatus Status { get; set; } = ChatOrderStatus.Draft;

    /// <summary>Why the order failed or needs review, in words the shopkeeper can act on.</summary>
    public string? StatusMessage { get; set; }

    public long? SalesInvoiceId { get; set; }
    public string? InvoiceNumber { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ConfirmedAtUtc { get; set; }
    public int? UserId { get; set; }

    /// <summary>Bumped on every change; a stale editor cannot silently overwrite a newer save.</summary>
    public int Version { get; set; }

    public List<ChatOrderLine> Lines { get; set; } = new();
}

public class ChatOrderLine
{
    public long Id { get; set; }
    public long ChatOrderId { get; set; }
    public int SortOrder { get; set; }

    /// <summary>The customer's own words for this item, kept so it can be compared with the result.</summary>
    public string SourceText { get; set; } = "";

    /// <summary>The catalogue product it was matched to; null when it is not one of the shop's products.</summary>
    public int? ProductId { get; set; }

    /// <summary>The product's name, or the name as the customer wrote it when there is no product.</summary>
    public string Name { get; set; } = "";

    public decimal Quantity { get; set; } = 1m;
    public decimal UnitPrice { get; set; }

    /// <summary>The AI was unsure about this line and nobody has checked it yet.</summary>
    public bool LowConfidence { get; set; }
}
