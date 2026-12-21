using System.Text;
using System.Text.Json;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum RestaurantModelPurpose : byte { Discovery=1, Support=2, OwnerDraft=3 }
public enum RestaurantModelProvider : byte { OpenAi=1, Gemini, CloudflareWorkersAi, Nvidia, OpenRouter, LocalOllama }
public sealed record RestaurantModelRouteDraft(Guid BranchId, RestaurantModelPurpose Purpose,
    RestaurantModelProvider Provider, string Model, Guid PromptRevisionId, Guid? ProtectedSecretSlotId,
    string? CloudflareAccount, byte Priority, long DailyUnits, long DailyRial, long MonthlyRial, long PerCallRial);
public sealed record RestaurantModelRoutePlan(RestaurantModelRouteDraft Draft, Uri Address)
{
    // Plans are suitable for synthetic transport rehearsal only. No live execution switch exists here.
    public bool CanSendLive => false;
}

public static class RestaurantModelRoutingCatalog
{
    public static RestaurantModelRoutePlan? Plan(RestaurantModelRouteDraft draft)
    {
        if(draft.BranchId==Guid.Empty || draft.PromptRevisionId==Guid.Empty ||
            !Enum.IsDefined(draft.Purpose) || !Enum.IsDefined(draft.Provider) || draft.Priority>99 ||
            draft.Model is not {Length:>=1 and <=100} ||
            draft.Model.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.' or ':' or '/' or '@')) ||
            draft.DailyUnits is <1 or >1_000_000_000 || draft.DailyRial is <0 or >1_000_000_000_000 ||
            draft.MonthlyRial <draft.DailyRial || draft.MonthlyRial>1_000_000_000_000 ||
            draft.PerCallRial<0 || draft.PerCallRial>draft.DailyRial)
            return null;
        if(draft.Provider==RestaurantModelProvider.LocalOllama)
        {
            if(draft.ProtectedSecretSlotId is not null || draft.CloudflareAccount is not null ||
                draft.PerCallRial!=0 || draft.DailyRial!=0 || draft.MonthlyRial!=0)
                return null;
        }
        else if(draft.ProtectedSecretSlotId is not { } slot || slot==Guid.Empty) return null;
        if(draft.Provider!=RestaurantModelProvider.CloudflareWorkersAi && draft.CloudflareAccount is not null) return null;

        var uri=draft.Provider switch
        {
            RestaurantModelProvider.OpenAi=>"https://api.openai.com/v1/chat/completions",
            RestaurantModelProvider.Gemini=>"https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
            RestaurantModelProvider.CloudflareWorkersAi when draft.CloudflareAccount is {Length:32} a && a.All(char.IsAsciiHexDigit)
                =>"https://api.cloudflare.com/client/v4/accounts/"+a.ToLowerInvariant()+"/ai/v1/chat/completions",
            RestaurantModelProvider.Nvidia=>"https://integrate.api.nvidia.com/v1/chat/completions",
            RestaurantModelProvider.OpenRouter=>"https://openrouter.ai/api/v1/chat/completions",
            RestaurantModelProvider.LocalOllama=>"http://127.0.0.1:11434/v1/chat/completions",
            _=>null
        };
        return uri is null?null:new(draft,new Uri(uri,UriKind.Absolute));
    }

    public static IReadOnlyList<RestaurantModelRoutePlan> Select(Guid branch,RestaurantModelPurpose purpose,
        IReadOnlyCollection<RestaurantModelRouteDraft> defaults,bool preferNoProviderCharge,bool permitPaid)
    {
        if(defaults.Count>60 || branch==Guid.Empty || !Enum.IsDefined(purpose)) return [];
        return defaults.Where(x=>x.BranchId==branch && x.Purpose==purpose && (permitPaid || x.PerCallRial==0))
            .Select(Plan).OfType<RestaurantModelRoutePlan>()
            .OrderBy(x=>preferNoProviderCharge&&x.Draft.PerCallRial==0?0:1)
            .ThenBy(x=>x.Draft.Priority).ThenBy(x=>x.Draft.Provider)
            .DistinctBy(x=>x.Draft.Provider).Take(2).ToArray();
    }
}

public enum RestaurantTextEnvelopeState { Text, Invalid, ProviderUnavailable }
public sealed record RestaurantTextEnvelope(RestaurantTextEnvelopeState State,string? UntrustedText=null,int? Units=null);

/// <summary>Strict common response envelope for synthetic Chat Completions fixtures.
/// A valid envelope remains data only; the purpose-specific guard must check its contents.</summary>
public static class RestaurantModelCommonEnvelope
{
    public static RestaurantTextEnvelope Read(int httpStatus,string? body,int reservedUnits,int? outputLimit=null)
    {
        static RestaurantTextEnvelope Result(RestaurantTextEnvelopeState state)=>new(state);
        if(httpStatus is 408 or 429 || httpStatus>=500) return Result(RestaurantTextEnvelopeState.ProviderUnavailable);
        if(httpStatus!=200 || string.IsNullOrWhiteSpace(body) || reservedUnits<1 ||
            Encoding.UTF8.GetByteCount(body)>16384)
            return Result(RestaurantTextEnvelopeState.Invalid);
        try{
            using var json=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=8});
            var root=json.RootElement;
            static bool Shape(JsonElement e)=>e.ValueKind==JsonValueKind.Object&&
                e.EnumerateObject().GroupBy(p=>p.Name,StringComparer.Ordinal).All(g=>g.Count()==1);
            if(!Shape(root)||root.TryGetProperty("error",out _)||
                !root.TryGetProperty("choices",out var choices)||choices.ValueKind!=JsonValueKind.Array||choices.GetArrayLength()!=1||
                !root.TryGetProperty("usage",out var usage)||!Shape(usage)||
                !usage.TryGetProperty("total_tokens",out var total)||total.ValueKind!=JsonValueKind.Number||
                !total.TryGetInt32(out var units)||units<1||units>reservedUnits)
                return Result(RestaurantTextEnvelopeState.Invalid);
            var hasPrompt=usage.TryGetProperty("prompt_tokens",out var prompt);
            var hasCompletion=usage.TryGetProperty("completion_tokens",out var completion);
            if(hasPrompt!=hasCompletion ||
               (hasPrompt && (prompt.ValueKind!=JsonValueKind.Number || !prompt.TryGetInt32(out var input) || input<1 ||
                completion.ValueKind!=JsonValueKind.Number || !completion.TryGetInt32(out var output) || output<1 ||
                (long)input+output!=units || output>outputLimit)))
                return Result(RestaurantTextEnvelopeState.Invalid);
            var choice=choices[0];
            if(!Shape(choice)|| !choice.TryGetProperty("finish_reason",out var reason)||reason.ValueKind!=JsonValueKind.String||
                reason.GetString()!="stop" || !choice.TryGetProperty("message",out var message)||!Shape(message)||
                message.TryGetProperty("tool_calls",out _)||message.TryGetProperty("function_call",out _)||
                (message.TryGetProperty("refusal",out var refusal)&&refusal.ValueKind!=JsonValueKind.Null)|| !message.TryGetProperty("role",out var role)||role.ValueKind!=JsonValueKind.String||role.GetString()!="assistant"||
                !message.TryGetProperty("content",out var content)||content.ValueKind!=JsonValueKind.String||
                content.GetString() is not {Length:>=1 and <=2048} value||!RestaurantModelRequestRehearsal.ValidText(value,8192))
                return Result(RestaurantTextEnvelopeState.Invalid);
            return new(RestaurantTextEnvelopeState.Text,value,units);
        }catch(Exception ex) when(ex is JsonException or InvalidOperationException){return Result(RestaurantTextEnvelopeState.Invalid);}
    }
}
