using System.Text.Json;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum SandboxSupportTopic { Bookings, Cancellation, Attendance }
public sealed record SandboxSupportAdvice(SyntheticSuggestionState State,string Text,bool HumanReview)
{
    public bool CanAct => false;
}

/// <summary>Only selects a trusted help card. Neither prompts nor account data are sent to a service.</summary>
internal static class SandboxSupportGuide
{
    internal static SandboxSupportAdvice End(SyntheticSuggestionState state) =>
        new(state,"برای بررسی مورد خاص، از بخش پشتیبانی با کارشناس پیگیری کنید.",true);

    internal static (SandboxSupportAdvice Value,bool Valid) Resolve(SandboxSupportTopic requested,string? reply)
    {
        var rejected=End(SyntheticSuggestionState.Handoff);
        if(string.IsNullOrWhiteSpace(reply)||reply.Length>360) return (rejected,false);
        var (topic,advice)=requested switch {
            SandboxSupportTopic.Bookings=>("bookings","در «رزروهای من» رزروهای جاری و تاریخچه را ببینید. برای رسید، جزئیات همان رزرو را باز کنید."),
            SandboxSupportTopic.Cancellation=>("cancellation","شرایط لغو و بازگشت وجه را در جزئیات همان رزرو ببینید. مبلغ به زمان لغو و شرایط رزرو بستگی دارد."),
            SandboxSupportTopic.Attendance=>("attendance","کد حضور را از جزئیات رزرو بگیرید و هنگام مراجعه به کارکنان همان شعبه نشان دهید."),
            _=>("","")
        };
        try
        {
            using var doc=JsonDocument.Parse(reply,new JsonDocumentOptions {MaxDepth=3});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object ||
               !root.TryGetProperty("action",out var action)||action.ValueKind!=JsonValueKind.String) return (rejected,false);
            if(action.GetString()=="handoff" && root.EnumerateObject().Count()==1) return (rejected,true);
            if(action.GetString()!="help"||root.EnumerateObject().Count()!=2||!root.TryGetProperty("topic",out var selected)||
                selected.ValueKind!=JsonValueKind.String||selected.GetString()!=topic||topic.Length==0) return (rejected,false);
            return (new(SyntheticSuggestionState.Advised,advice,false),true);
        }
        catch(JsonException){return (rejected,false);}
    }
}
