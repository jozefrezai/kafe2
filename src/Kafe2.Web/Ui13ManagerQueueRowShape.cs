using Kafe2.Domain.Trading;

namespace Kafe2.Web;

/// <summary>Validate recorded case metadata only, never infer a refund/payment.
/// The caller checks all bounded rows including the hidden truncation sentinel.</summary>
internal static class Ui13ManagerQueueRowShape
{
    internal static bool Valid(string? branchName,ReviewState state,DateTimeOffset opened,DateTimeOffset? resolved,
        DateTimeOffset now,bool allowUnknown)
    {
        if(string.IsNullOrWhiteSpace(branchName)||branchName.Length>160||!Enum.IsDefined(state)||
            opened==default||opened>now||
            (resolved is {} end&&(end<opened||end>now)))return false;
        return state switch
        {
            ReviewState.Pending=>resolved is null,
            ReviewState.Accepted or ReviewState.Rejected=>resolved.HasValue,
            // Invoice has an explicit unknown status for this defined legacy enum.
            // Retain that classification, without interpreting a resolution as paid.
            ReviewState.NeedsChanges=>allowUnknown,
            _=>false
        };
    }
}
