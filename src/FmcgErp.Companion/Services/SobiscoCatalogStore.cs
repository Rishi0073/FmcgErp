using System.Text.Json;

namespace FmcgErp.Companion.Services;

public class CatalogItemJson
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Barcode { get; set; } = string.Empty;
    public decimal WholesalePrice { get; set; }
    public decimal RetailPrice { get; set; }
    public decimal FeriwalaPrice { get; set; }
    public string Status { get; set; } = "Active";
}

public static class SobiscoCatalogStore
{
    private static List<MobileProductItem>? _cached;

    public static async Task<IReadOnlyList<MobileProductItem>> GetCatalogAsync()
    {
        if (_cached != null && _cached.Count > 0)
            return _cached;

        try
        {
            using var stream = await FileSystem.OpenAppPackageFileAsync("sobisco_catalog.json");
            using var reader = new StreamReader(stream);
            var json = await reader.ReadToEndAsync();
            var items = JsonSerializer.Deserialize<List<CatalogItemJson>>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (items != null)
            {
                int id = 1;
                _cached = items.Select(i => new MobileProductItem(
                    id++,
                    i.Code,
                    i.Name,
                    string.IsNullOrWhiteSpace(i.Barcode) ? i.Code : i.Barcode,
                    i.WholesalePrice,
                    i.RetailPrice,
                    i.Status
                )).ToList();
                return _cached;
            }
        }
        catch
        {
            // Fallback to built-in core Sobisco list if asset read fails
        }

        _cached = GetDefaultSobiscoCatalog();
        return _cached;
    }

    public static List<MobileProductItem> GetDefaultSobiscoCatalog()
    {
        return new List<MobileProductItem>
        {
            new(1, "SB039", "MARIE 5/-", "SB039", 51.00m, 51.00m, "Active"),
            new(2, "SB013", "Double Treat 5/-", "SB013", 51.00m, 51.00m, "Active"),
            new(3, "SB026", "Puff Straw. 5/-", "SB026", 51.00m, 51.00m, "Active"),
            new(4, "SB075", "Cho.Fld.Cook.150/-", "SB075", 130.00m, 130.00m, "Active"),
            new(5, "SB103", "CakeSwisrol cho&van 10/-", "SB103", 102.00m, 102.00m, "Active"),
            new(6, "SB106", "CakeDsireCh&Ch.5/-", "SB106", 51.00m, 51.00m, "Active"),
            new(7, "SB201", "ElaichiToast 10/-", "SB201", 8.50m, 8.50m, "Active"),
            new(8, "SB201-BOX", "Elaichi Toast 10/- 1 BOX", "4", 340.00m, 340.00m, "Active"),
            new(9, "SB301", "YumInst.Noodles5/-", "SB301", 48.00m, 48.00m, "Active"),
            new(10, "SB034", "Black Jack 5/-", "SB034", 51.00m, 51.00m, "Active"),
            new(11, "SB110", "CAKE DESIRE MANGO/ MANGO ( 5/-RS)", "SB110", 51.00m, 51.00m, "Active"),
            new(12, "SB111", "CAKE DESIRE PINEAPPLE/ PINP (5/-RS)", "SB111", 51.00m, 51.00m, "Active"),
            new(13, "SB109", "CAKE DESIRE VENILLA / VENILLA ( 5/-RS)", "SB109", 51.00m, 51.00m, "Active"),
            new(14, "SB027", "Sweet & Salt 5/-", "SB027", 51.00m, 51.00m, "Active"),
            new(15, "SB031", "Thin Arrowroot 5/-", "SB031", 51.00m, 51.00m, "Active"),
            new(16, "SB002", "Butter Bite 5/-", "SB002", 51.00m, 51.00m, "Active")
        };
    }
}
