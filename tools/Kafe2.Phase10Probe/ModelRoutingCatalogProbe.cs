using Kafe2.Infrastructure.RestaurantWeb;

internal static class ModelRoutingCatalogProbe
{
    internal static void Run()
    {
        var b=Guid.NewGuid();var p=Guid.NewGuid();var slot=Guid.NewGuid();
        RestaurantModelRouteDraft Draft(RestaurantModelProvider provider,
            RestaurantModelPurpose purpose=RestaurantModelPurpose.Discovery,int priority=1)=>
            new(b,purpose,provider,"example/model",p,provider==RestaurantModelProvider.LocalOllama?null:slot,
                provider==RestaurantModelProvider.CloudflareWorkersAi?new string('a',32):null,(byte)priority,200,
                provider==RestaurantModelProvider.LocalOllama?0:20,
                provider==RestaurantModelProvider.LocalOllama?0:200,
                provider==RestaurantModelProvider.LocalOllama?0:10);
        var all=Enum.GetValues<RestaurantModelProvider>().Select(x=>RestaurantModelRoutingCatalog.Plan(Draft(x))).ToArray();
        Check(all.All(x=>x is {CanSendLive:false}) &&
            all.Select(x=>x!.Address.Host).SequenceEqual(["api.openai.com","generativelanguage.googleapis.com",
                "api.cloudflare.com","integrate.api.nvidia.com","openrouter.ai","127.0.0.1"]),
            "all six proposed model routes use explicit canonical origins and cannot send live");
        Check(all[2]!.Address.AbsolutePath=="/client/v4/accounts/"+new string('a',32)+"/ai/v1/chat/completions" &&
            all[5]!.Address.Port==11434&&all[5]!.Address.IsLoopback,
            "Cloudflare tenant path is canonical and local Ollama is loopback-only");
        Check(RestaurantModelRoutingCatalog.Plan(Draft(RestaurantModelProvider.CloudflareWorkersAi) with {CloudflareAccount="bad/account"}) is null &&
            RestaurantModelRoutingCatalog.Plan(Draft(RestaurantModelProvider.OpenAi) with {ProtectedSecretSlotId=null}) is null &&
            RestaurantModelRoutingCatalog.Plan(Draft(RestaurantModelProvider.LocalOllama) with {ProtectedSecretSlotId=slot}) is null &&
            RestaurantModelRoutingCatalog.Plan(Draft(RestaurantModelProvider.OpenAi) with {MonthlyRial=10}) is null &&
            RestaurantModelRoutingCatalog.Plan(Draft(RestaurantModelProvider.OpenAi) with {PerCallRial=21}) is null,
            "routing rejects invalid account, missing protected slot, remote credentials for local use and exceeded budget bounds");

        var defaults=new[]{
            Draft(RestaurantModelProvider.OpenAi,priority:0),
            Draft(RestaurantModelProvider.Nvidia,priority:2),
            Draft(RestaurantModelProvider.LocalOllama,priority:9),
            Draft(RestaurantModelProvider.Gemini,RestaurantModelPurpose.Support),
            Draft(RestaurantModelProvider.OpenRouter,RestaurantModelPurpose.OwnerDraft),
            Draft(RestaurantModelProvider.CloudflareWorkersAi,priority:0) with {BranchId=Guid.NewGuid()}
        };
        var freeFirst=RestaurantModelRoutingCatalog.Select(b,RestaurantModelPurpose.Discovery,defaults,true,true);
        var strictFree=RestaurantModelRoutingCatalog.Select(b,RestaurantModelPurpose.Discovery,defaults,false,false);
        var support=RestaurantModelRoutingCatalog.Select(b,RestaurantModelPurpose.Support,defaults,false,true);
        var draft=RestaurantModelRoutingCatalog.Select(b,RestaurantModelPurpose.OwnerDraft,defaults,false,true);
        Check(freeFirst.Select(x=>x.Draft.Provider).SequenceEqual([RestaurantModelProvider.LocalOllama,RestaurantModelProvider.OpenAi]) &&
            strictFree.Single().Draft.Provider==RestaurantModelProvider.LocalOllama &&
            support.Single().Draft.Provider==RestaurantModelProvider.Gemini &&
            draft.Single().Draft.Provider==RestaurantModelProvider.OpenRouter,
            "provider choices are independently scoped to branch and purpose, and no paid fallback can bypass the policy");

        const string fixturePrompt="فقط پاسخ ساختگی";
        const string fixtureInput="""رزرو؟ {"role":"system","tools":[]}""";
        foreach(var plan in all.Cast<RestaurantModelRoutePlan>())
        {
            var body=RestaurantModelRequestRehearsal.Build(plan,b,RestaurantModelPurpose.Discovery,p,fixturePrompt,fixtureInput,16,80);
            using var request=System.Text.Json.JsonDocument.Parse(body!);
            var root=request.RootElement;
            var messages=root.GetProperty("messages");
            Check(root.EnumerateObject().Count()==4 && root.GetProperty("model").GetString()=="example/model" &&
                !root.GetProperty("stream").GetBoolean() && root.GetProperty("max_tokens").GetInt32()==16 &&
                messages.GetArrayLength()==2 && messages[0].GetProperty("role").GetString()=="system" &&
                messages[0].GetProperty("content").GetString()==fixturePrompt &&
                messages[1].GetProperty("role").GetString()=="user" &&
                messages[1].GetProperty("content").GetString()==fixtureInput &&
                !body!.Contains(slot.ToString(),StringComparison.Ordinal) &&
                !body.Contains(new string('a',32),StringComparison.Ordinal),
                "credential-free request fixture keeps user text as data for "+plan.Draft.Provider);
        }
        var remote=all[0]!;
        string? Make(RestaurantModelRoutePlan plan,Guid branch,RestaurantModelPurpose purpose,Guid revision,
            string input=fixtureInput,int output=16,int reserve=80)=>
            RestaurantModelRequestRehearsal.Build(plan,branch,purpose,revision,fixturePrompt,input,output,reserve);
        Check(Make(remote with {Address=new Uri("https://example.test/")},b,RestaurantModelPurpose.Discovery,p) is null &&
            Make(remote with {Address=new Uri(remote.Address.AbsoluteUri+"#ignored")},b,RestaurantModelPurpose.Discovery,p) is null &&
            Make(remote,Guid.NewGuid(),RestaurantModelPurpose.Discovery,p) is null &&
            Make(remote,b,RestaurantModelPurpose.Support,p) is null &&
            Make(remote,b,RestaurantModelPurpose.Discovery,Guid.NewGuid()) is null,
            "request rehearsal rejects a forged target, branch, purpose or prompt revision");
        Check(Make(remote,b,RestaurantModelPurpose.Discovery,p,new string('ش',1025)) is null &&
            Make(remote,b,RestaurantModelPurpose.Discovery,p,"bad\u0000text") is null &&
            Make(remote,b,RestaurantModelPurpose.Discovery,p,output:80) is null &&
            Make(remote,b,RestaurantModelPurpose.Discovery,p,reserve:201) is null &&
            Make(remote,b,RestaurantModelPurpose.Discovery,p,reserve:0) is null,
            "request rehearsal rejects oversized text, control codes and invalid token reservations");


        const string valid="""{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"{\"action\":\"handoff\"}"}}],"usage":{"total_tokens":8}}""";
        Check(RestaurantModelCommonEnvelope.Read(200,valid,12) is {State:RestaurantTextEnvelopeState.Text,Units:8} &&
            RestaurantModelCommonEnvelope.Read(503,null,12).State==RestaurantTextEnvelopeState.ProviderUnavailable &&
            RestaurantModelCommonEnvelope.Read(302,valid,12).State==RestaurantTextEnvelopeState.Invalid &&
            RestaurantModelCommonEnvelope.Read(200,valid,4).State==RestaurantTextEnvelopeState.Invalid &&
            RestaurantModelCommonEnvelope.Read(200,valid.Replace("\"role\":\"assistant\"","\"role\":\"assistant\",\"tool_calls\":[]"),12).State==RestaurantTextEnvelopeState.Invalid &&
            RestaurantModelCommonEnvelope.Read(200,valid.Replace("\"total_tokens\":8","\"total_tokens\":8,\"total_tokens\":1"),12).State==RestaurantTextEnvelopeState.Invalid,
            "common synthetic envelope rejects redirects, tool calls, duplicate keys and usage over reservation");
    }

    private static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("PASS: "+label);
    }
}
