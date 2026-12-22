using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;

namespace Kafe2.Infrastructure.Persistence;

// Pure candidate: no persistence, token generation, grant creation, identity mutation or HTTP.
// All facts come from a fresh server transaction; never bind IssueFacts or ExistingInvitation
// from external JSON. The new capability must not be granted implicitly.
internal static class PendingMarketerProvisioningPolicy
{
    internal const string PermissionKey = "Roles.ProvisionMarketer";
    internal enum Outcome { Closed, Unauthorized, Invalid, Forbidden, Conflict, ReplayWithoutSecret, IssueRestrictedInvitation }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Command(Guid RequestId, Guid CityId, string? Login, string? Mobile, bool? Confirm)
    {
        public override string ToString() => nameof(Command);
    }

    // The pair is an explicit joined DB assignment and its matching permission;
    // a mismatched RoleId cannot confer authority.
    internal sealed record Grant(ScopedRoleAssignment Assignment, RolePermission Permission);
    internal sealed record ExistingInvitation(Guid RequestId, Guid IssuerId, Guid CityId,
        string NormalizedLogin, bool PhoneBindingMatches)
    {
        public override string ToString() => nameof(ExistingInvitation);
    }
    internal sealed record IssueFacts(
        bool NormalProfile, bool GateAccepted, bool Https, bool ExactOrigin, bool CleanRequest,
        Guid ActorId, bool ManagerMfaAuthenticated, bool FreshManagerReauthentication,
        IReadOnlyList<Grant> Grants, bool CityExists, bool SyntheticCity, bool SelfTarget,
        bool IdentityLoginExists, bool IdentityPhoneExists, bool PendingOwnerLoginExists,
        bool PendingMarketerLoginExists, bool PendingMarketerPhoneExists,
        ExistingInvitation? Prior)
    {
        public override string ToString() => nameof(IssueFacts);
    }

    internal static string? NormalizeLogin(string? login)
    {
        if (login is not { Length: >= 4 and <= 48 } || !char.IsAsciiLetter(login[0]) ||
            !login.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) return null;
        return login.ToUpperInvariant();
    }

    internal static bool ValidCanonicalMobile(string? mobile) =>
        mobile is { Length: 11 } && mobile.StartsWith("09", StringComparison.Ordinal) && mobile.All(char.IsAsciiDigit);

    internal static Outcome DecideIssue(Command? command, IssueFacts facts)
    {
        if (!facts.NormalProfile || !facts.GateAccepted || !facts.Https || !facts.ExactOrigin || !facts.CleanRequest)
            return Outcome.Closed;
        if (facts.ActorId == Guid.Empty || !facts.ManagerMfaAuthenticated || !facts.FreshManagerReauthentication)
            return Outcome.Unauthorized;
        if (command is null || command.RequestId == Guid.Empty || command.CityId == Guid.Empty ||
            NormalizeLogin(command.Login) is not { } normalized || !ValidCanonicalMobile(command.Mobile) ||
            command.Confirm is not true)
            return Outcome.Invalid;

        // City-wide onboarding requires a city or explicit global *issuer* grant.
        // A branch-specific delegation cannot create a city-scoped marketer.
        var admitted = facts.Grants.Any(g =>
            g.Assignment.UserId == facts.ActorId && g.Assignment.RoleId != Guid.Empty &&
            g.Assignment.RoleId == g.Permission.RoleId &&
            string.Equals(g.Permission.PermissionKey, PermissionKey, StringComparison.Ordinal) &&
            g.Assignment.BranchId is null &&
            (g.Assignment.CityId is null || g.Assignment.CityId == command.CityId));
        if (!admitted || !facts.CityExists || facts.SyntheticCity || facts.SelfTarget)
            return Outcome.Forbidden;

        // Rechecking authorization precedes replay. Never reveal invitation material twice.
        if (facts.Prior is { } prior)
            return prior.RequestId == command.RequestId && prior.IssuerId == facts.ActorId &&
                   prior.CityId == command.CityId && string.Equals(prior.NormalizedLogin, normalized, StringComparison.Ordinal) &&
                   prior.PhoneBindingMatches
                ? Outcome.ReplayWithoutSecret : Outcome.Conflict;
        if (facts.IdentityLoginExists || facts.IdentityPhoneExists || facts.PendingOwnerLoginExists ||
            facts.PendingMarketerLoginExists || facts.PendingMarketerPhoneExists)
            return Outcome.Conflict;
        return Outcome.IssueRestrictedInvitation;
    }
}
