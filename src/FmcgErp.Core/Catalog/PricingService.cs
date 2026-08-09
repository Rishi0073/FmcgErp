using FmcgErp.Domain;

namespace FmcgErp.Core.Catalog;

public interface IPricingService
{
    decimal GetUnitPrice(Product product, PriceTier tier);
}

public class PricingService : IPricingService
{
    /// <summary>
    /// Resolves the selling price for a tier, falling back up the chain when a tier price has
    /// not been filled in. Wholesale and feriwala rates are commonly left blank on slow-moving
    /// lines, and billing at zero would be far worse than billing at MRP.
    /// </summary>
    public decimal GetUnitPrice(Product product, PriceTier tier)
    {
        var price = tier switch
        {
            PriceTier.Wholesale => product.WholesalePrice,
            PriceTier.Feriwala => product.FeriwalaPrice,
            _ => product.RetailPrice,
        };

        if (price > 0m) return price;
        if (product.RetailPrice > 0m) return product.RetailPrice;
        return product.Mrp;
    }
}
