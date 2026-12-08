using System;
using System.Text.Json;
using System.Threading.Tasks;
using FmcgErp.Companion.Shared;

namespace FmcgErp.Companion.Simulator;

class Program
{
    private static int _currentVersion = 0;
    private static string _currentBillId = "";
    
    static async Task Main(string[] args)
    {
        Console.WriteLine("==================================================");
        Console.WriteLine("FMCG ERP ANDROID COMPANION SIMULATOR");
        Console.WriteLine("==================================================");
        Console.WriteLine();

        using var client = new BluetoothClient();
        
        client.MessageReceived += (s, msg) => 
        {
            if (msg.Type == MessageTypes.BillUpdate)
            {
                var update = JsonSerializer.Deserialize<BillUpdatePayload>(msg.Payload);
                if (update != null)
                {
                    _currentVersion = update.Version;
                    _currentBillId = update.BillId;

                    Console.WriteLine("\n--- BILL UPDATE RECEIVED ---");
                    Console.WriteLine($"Total: {update.Total:C} (Version {update.Version})");
                    foreach (var item in update.Items)
                    {
                        var sel = item.IsSelected ? ">" : " ";
                        Console.WriteLine($"{sel} {item.Name} - {item.Quantity}x @ {item.Price} = {item.Total}");
                    }
                    Console.WriteLine("----------------------------\n> ");
                }
            }
        };

        client.Disconnected += (s, e) => Console.WriteLine("\nDisconnected from server.");
        client.ErrorOccurred += (s, e) => Console.WriteLine($"\nError: {e}");

        Console.WriteLine("Connecting to Windows POS...");
        if (!await client.ConnectAsync())
        {
            Console.WriteLine("Press any key to exit.");
            Console.ReadKey();
            return;
        }

        Console.WriteLine("\nCommands:");
        Console.WriteLine("scan [barcode]  - Scan an item");
        Console.WriteLine("qty [id] [val]  - Update quantity");
        Console.WriteLine("rm [id]         - Remove item");
        Console.WriteLine("sel [id]        - Select item");
        Console.WriteLine("quit            - Exit");
        
        while (true)
        {
            Console.Write("> ");
            var input = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(input)) continue;

            if (input.Equals("quit", StringComparison.OrdinalIgnoreCase)) break;

            var parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var cmd = parts[0].ToLowerInvariant();

            try
            {
                switch (cmd)
                {
                    case "scan":
                        if (parts.Length < 2) continue;
                        await client.SendMessageAsync(MessageTypes.ScanProduct, new ScanProductPayload 
                        {
                            Barcode = parts[1],
                            Version = _currentVersion,
                            BillId = _currentBillId
                        });
                        break;
                    case "qty":
                        if (parts.Length < 3) continue;
                        await client.SendMessageAsync(MessageTypes.UpdateQuantity, new UpdateQuantityPayload
                        {
                            ItemId = parts[1],
                            Quantity = decimal.Parse(parts[2]),
                            Version = _currentVersion,
                            BillId = _currentBillId
                        });
                        break;
                    case "rm":
                        if (parts.Length < 2) continue;
                        await client.SendMessageAsync(MessageTypes.RemoveItem, new RemoveItemPayload
                        {
                            ItemId = parts[1],
                            Version = _currentVersion,
                            BillId = _currentBillId
                        });
                        break;
                    case "sel":
                        if (parts.Length < 2) continue;
                        await client.SendMessageAsync(MessageTypes.SelectItem, new SelectItemPayload
                        {
                            ItemId = parts[1],
                            Version = _currentVersion,
                            BillId = _currentBillId
                        });
                        break;
                    default:
                        Console.WriteLine("Unknown command.");
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Command failed: {ex.Message}");
            }
        }
    }
}
