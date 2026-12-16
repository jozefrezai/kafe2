namespace Kafe2.Domain.Trading;

public sealed class MenuCategory
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public string Name { get; set; } = "";
}
public enum MenuItemKind { Product = 1, Bundle = 2, ExtraService = 3 }

public sealed class MenuItem
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid CategoryId { get; set; }
    public string Name { get; set; } = "";
    public string Ingredients { get; set; } = "";
    public string? PublicImageKey { get; set; }
    public MenuItemKind Kind { get; set; }
    public int PreparationMinutes { get; set; }
    public bool IsActive { get; set; }
}
public sealed class MenuVariant
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid ItemId { get; set; }
    public string SizeName { get; set; } = "";
    public int? StockOnHand { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class MenuVariantPrice
{
    public Guid Id { get; set; }
    public Guid VariantId { get; set; }
    public long PriceRial { get; set; }
    public DateTimeOffset EffectiveFromUtc { get; set; }
    public DateTimeOffset? EffectiveUntilUtc { get; set; }
}
public sealed class MenuAddOn
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid ItemId { get; set; }
    public string Name { get; set; } = "";
    public long PriceRial { get; set; }
    public bool Active { get; set; }
}
public sealed class MenuBundlePart
{
    public Guid BranchId { get; set; }
    public Guid BundleItemId { get; set; }
    public Guid VariantId { get; set; }
    public int Quantity { get; set; }
}
public sealed class MenuServingWindow
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid ItemId { get; set; }
    public DayOfWeek Weekday { get; set; }
    public TimeOnly FromLocal { get; set; }
    public TimeOnly UntilLocal { get; set; }
}
public sealed class BranchOffer
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid DraftedById { get; set; }
    public int DiscountBasisPoints { get; set; }
    public DateOnly FirstLocalDate { get; set; }
    public DateOnly LastLocalDate { get; set; }
    public TimeOnly StartsAtLocal { get; set; }
    public TimeOnly EndsAtLocal { get; set; }
    public int QuotaPerWindow { get; set; }
    public ReviewState OwnerApproval { get; set; }
    public ReviewState ManagerApproval { get; set; }
    public DateTimeOffset? StoppedUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class CommissionSchedule
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset EffectiveFromUtc { get; set; }
    public DateTimeOffset? EffectiveUntilUtc { get; set; }
}
public sealed class CommissionTier
{
    public Guid Id { get; set; }
    public Guid ScheduleId { get; set; }
    public long MinimumRialInclusive { get; set; }
    public long? MaximumRialInclusive { get; set; }
    public int RateBasisPoints { get; set; }
}
