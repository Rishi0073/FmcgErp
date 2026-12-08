using System.Text.Json.Serialization;

namespace FmcgErp.Companion.Shared;

public class BluetoothMessage
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("payload")]
    public string Payload { get; set; } = string.Empty; // JSON serialized payload based on type
}

public static class MessageTypes
{
    public const string BillUpdate = "BILL_UPDATE";
    public const string ScanProduct = "SCAN_PRODUCT";
    public const string SelectItem = "SELECT_ITEM";
    public const string UpdateQuantity = "UPDATE_QUANTITY";
    public const string UpdatePrice = "UPDATE_PRICE";
    public const string RemoveItem = "REMOVE_ITEM";
    public const string RequestCurrentBill = "REQUEST_CURRENT_BILL";
    public const string ConnectionStatus = "CONNECTION_STATUS";
    public const string Error = "ERROR";
    public const string ImportBill = "IMPORT_BILL";
    public const string ImportSuccess = "IMPORT_SUCCESS";
    public const string PrintBill = "PRINT_BILL";
}

public class BillUpdatePayload
{
    public string BillId { get; set; } = string.Empty;
    public int Version { get; set; }
    public decimal Total { get; set; }
    public int TotalQuantity { get; set; }
    public List<BillItemDto> Items { get; set; } = new();
}

public class BillItemDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal Quantity { get; set; }
    public decimal Total { get; set; }
    public bool IsSelected { get; set; }
}

public class ScanProductPayload
{
    public string BillId { get; set; } = string.Empty;
    public int Version { get; set; }
    public string Barcode { get; set; } = string.Empty;
}

public class UpdateQuantityPayload
{
    public string BillId { get; set; } = string.Empty;
    public int Version { get; set; }
    public string ItemId { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
}

public class UpdatePricePayload
{
    public string BillId { get; set; } = string.Empty;
    public int Version { get; set; }
    public string ItemId { get; set; } = string.Empty;
    public decimal Price { get; set; }
}

public class RemoveItemPayload
{
    public string BillId { get; set; } = string.Empty;
    public int Version { get; set; }
    public string ItemId { get; set; } = string.Empty;
}

public class SelectItemPayload
{
    public string BillId { get; set; } = string.Empty;
    public int Version { get; set; }
    public string ItemId { get; set; } = string.Empty;
}

public class ErrorPayload
{
    public string Message { get; set; } = string.Empty;
}

public class ImportBillPayload
{
    public string? CustomerName { get; set; }
    public string? CustomerPhone { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal CashAmount { get; set; }
    public decimal OnlineAmount { get; set; }
    public decimal CreditAmount { get; set; }
    public bool AutoPrint { get; set; } = true;
    public string? Notes { get; set; }
    public List<ImportBillItemDto> Items { get; set; } = new();
}

public class ImportBillItemDto
{
    public string Name { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1;
    public decimal Price { get; set; }
    public string? Barcode { get; set; }
}

public class PrintBillPayload
{
    public long? SalesInvoiceId { get; set; }
    public string? InvoiceNumber { get; set; }
}

public class ImportSuccessPayload
{
    public string Message { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public long InvoiceId { get; set; }
    public bool Printed { get; set; }
}
