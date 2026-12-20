using System.Collections.Generic;

namespace KitC4T.Services.ShoppingList;

public sealed class ShoppingListEntry
{
    public required string Category { get; init; }

    public required string Name { get; init; }

    public required int Quantity { get; init; }

    public uint? ItemId { get; init; }
}

public enum PriceStatus
{
    Pending,
    NotFound,
    NotTradable,
    NoListings,
    Ok,
    Error,
}

public sealed class PricedShoppingListItem
{
    public required string Category { get; init; }

    public required string Name { get; init; }

    public required int Quantity { get; init; }

    public uint? ItemId { get; set; }

    public ushort Icon { get; set; }

    public PriceStatus Status { get; set; } = PriceStatus.Pending;

    public long UnitPrice { get; set; }

    public string? WorldName { get; set; }

    public string? DataCenterName { get; set; }

    public long Cost { get; set; }

    public long Tax { get; set; }

    public long Total => Cost + Tax;

    public int BoughtQuantity { get; set; }

    public bool Partial { get; set; }

    public List<MarketPurchase> Purchases { get; } = new();
}

public sealed record MarketPurchase(string WorldName, string? DataCenterName, int Quantity, long PricePerUnit, long Tax);
