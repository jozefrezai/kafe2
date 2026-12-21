namespace Kafe2.Domain.Trading;

public enum VenueType { Cafe = 1, Restaurant = 2 }
public enum ReviewState { Pending, Accepted, Rejected, NeedsChanges }
public enum MinimumKind { None, PerTable, PerGuest }
public enum OccupancyKind { WalkIn = 1, OutOfService = 2 }
public enum BookingState { Held = 1, Confirmed, Arrived, Cancelled, NoShow, Expired, Transferred }
public enum EntryCredentialKind { ShortCode = 1, Qr = 2 }

public sealed class City
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string TimeZoneId { get; set; } = "Asia/Tehran";
}
public sealed class Business
{
    public Guid Id { get; set; }
    public string PublicName { get; set; } = "";
    public Guid OwnerId { get; set; }
    public Guid? RecruitedById { get; set; }
    public VenueType Type { get; set; }
}
public sealed class Branch
{
    public Guid Id { get; set; }
    public Guid BusinessId { get; set; }
    public Guid CityId { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public ReviewState BusinessReview { get; set; }
    public ReviewState OwnerAcceptance { get; set; }
    public ReviewState MapReview { get; set; }
    public bool IsSuspended { get; set; }
    public bool IsPublished => !IsSuspended && BusinessReview == ReviewState.Accepted &&
        OwnerAcceptance == ReviewState.Accepted && MapReview == ReviewState.Accepted;
}
public sealed class BranchVerification
{
    public Guid BranchId { get; set; }
    public string OwnerLegalName { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string NationalIdCiphertext { get; set; } = "";
    public string IbanCiphertext { get; set; } = "";
    public string VenueImageKey { get; set; } = "";
}
public sealed class Permission
{
    public string Key { get; set; } = "";
}
public sealed class RolePermission
{
    public Guid RoleId { get; set; }
    public string PermissionKey { get; set; } = "";
}
public sealed class ScopedRoleAssignment
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? CityId { get; set; }
}
public sealed class SeatResource
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public string Label { get; set; } = "";
    public int Seats { get; set; }
    public int OnlineSeats { get; set; }
    public int DefaultVisitMinutes { get; set; }
    public int CleanupMinutes { get; set; }
    public MinimumKind MinimumKind { get; set; }
    public long MinimumRial { get; set; }
}
public sealed class OperatingHours
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public DayOfWeek Weekday { get; set; }
    public TimeOnly OpensAt { get; set; }
    public TimeOnly ClosesAt { get; set; }
}
public sealed class BranchClosure
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid? SeatResourceId { get; set; }
    public DateTimeOffset StartsUtc { get; set; }
    public DateTimeOffset EndsUtc { get; set; }
}
public sealed class SeatOccupancy
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid SeatResourceId { get; set; }
    public OccupancyKind Kind { get; set; }
    public DateTimeOffset StartsUtc { get; set; }
    public DateTimeOffset EndsUtc { get; set; }
}
public sealed class Booking
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid SeatResourceId { get; set; }
    public Guid CustomerId { get; set; }
    public int PartySize { get; set; }
    public DateTimeOffset StartsUtc { get; set; }
    public DateTimeOffset VisitEndsUtc { get; set; }
    public DateTimeOffset BlocksUntilUtc { get; set; }
    public DateTimeOffset? HoldExpiresUtc { get; set; }
    public BookingState State { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class BookingExtension
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public DateTimeOffset RequestedUntilUtc { get; set; }
    public ReviewState State { get; set; }
    public Guid? DecidedById { get; set; }
}
public sealed class BookingTransfer
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid RequestedById { get; set; }
    public Guid? RecipientId { get; set; }
    public string RecipientLookupHash { get; set; } = "";
    public ReviewState State { get; set; }
}
public sealed class EntryCredential
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public EntryCredentialKind Kind { get; set; }
    public string SecretDigest { get; set; } = "";
    public DateTimeOffset ExpiresUtc { get; set; }
    public DateTimeOffset? InvalidatedUtc { get; set; }
}
