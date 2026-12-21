using Kafe2.Infrastructure.RestaurantWeb;

internal static class ModelRoutingCatalogProbe
{
    internal static async Task Run()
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
        Check(Make(remote,b,RestaurantModelPurpose.Discovery,p,"\uD800") is null &&
            Make(remote,b,RestaurantModelPurpose.Discovery,p,"\uDC00") is null &&
            RestaurantModelRequestRehearsal.Build(remote,b,RestaurantModelPurpose.Discovery,p,"\uD800",fixtureInput,16,80) is null &&
            Make(remote,b,RestaurantModelPurpose.Discovery,p,"سلام \uD83C\uDF75") is not null,
            "common request rejects malformed Unicode in both text fields and keeps valid Persian and supplementary characters");
        const string contentMarker="""{"action":"handoff"}""";
        var normal=System.Text.Json.JsonSerializer.Serialize(contentMarker);
        var invalidScalar=valid.Replace("\"{\\\"action\\\":\\\"handoff\\\"}\"","\"\\uD800\"",StringComparison.Ordinal);
        var invalidControl=valid.Replace("\"{\\\"action\\\":\\\"handoff\\\"}\"","\"bad\\u0000text\"",StringComparison.Ordinal);
        Check(invalidScalar!=valid && invalidControl!=valid &&
            RestaurantModelCommonEnvelope.Read(200,invalidScalar,12).State==RestaurantTextEnvelopeState.Invalid &&
            RestaurantModelCommonEnvelope.Read(200,invalidControl,12).State==RestaurantTextEnvelopeState.Invalid &&
            RestaurantModelCommonEnvelope.Read(200,valid.Replace("\"{\\\"action\\\":\\\"handoff\\\"}\"",normal),12).State==RestaurantTextEnvelopeState.Text,
            "common response fails closed on unpaired JSON surrogates and control characters without returning provider text");
        RestaurantModelHttpFixture Fixture(RestaurantModelRoutePlan route,int status=200,string media="application/json",
            byte[]? bytes=null,TimeSpan? delay=null,Uri? redirect=null)=>
            new(route.Address,status,media,bytes??System.Text.Encoding.UTF8.GetBytes(valid),delay??TimeSpan.Zero,redirect);
        Task<RestaurantTextEnvelope> Transport(RestaurantModelFixtureHandler handler,RestaurantModelRoutePlan route,
            int budget=12,int milliseconds=500,CancellationToken cancel=default)=>
            RestaurantModelHttpRehearsal.RunAsync(handler,route,b,RestaurantModelPurpose.Discovery,p,
                fixturePrompt,fixtureInput,4,budget,TimeSpan.FromMilliseconds(milliseconds),cancel);
        using var known=new RestaurantModelFixtureHandler(all.Cast<RestaurantModelRoutePlan>().Select(x=>Fixture(x)));
        foreach(var route in all.Cast<RestaurantModelRoutePlan>())
            Check(await Transport(known,route) is {State:RestaurantTextEnvelopeState.Text,Units:8},
                "sealed synthetic-only transport rehearses response on canonical route "+route.Draft.Provider);
        using var moved=new RestaurantModelFixtureHandler([Fixture(remote,302,redirect:all[1]!.Address),Fixture(all[1]!)]);
        using var oversized=new RestaurantModelFixtureHandler([Fixture(remote,bytes:new byte[16385])]);
        using var invalidUtf8=new RestaurantModelFixtureHandler([Fixture(remote,bytes:[0xc3,0x28])]);
        using var wrongMime=new RestaurantModelFixtureHandler([Fixture(remote,media:"text/html")]);
        Check((await Transport(moved,remote)).State==RestaurantTextEnvelopeState.Invalid &&
            (await Transport(oversized,remote)).State==RestaurantTextEnvelopeState.Invalid &&
            (await Transport(invalidUtf8,remote)).State==RestaurantTextEnvelopeState.Invalid &&
            (await Transport(wrongMime,remote)).State==RestaurantTextEnvelopeState.Invalid &&
            (await Transport(known,remote,budget:7)).State==RestaurantTextEnvelopeState.Invalid &&
            (await Transport(known,remote with {Address=new Uri("https://example.test/")})).State==RestaurantTextEnvelopeState.Invalid,
            "synthetic transport rejects redirects without following, oversized and invalid bodies, forged routes and over-budget usage");
        byte[] Breakdown(string counts)=>System.Text.Encoding.UTF8.GetBytes(
            valid.Replace("\"total_tokens\":8","\"total_tokens\":8,"+counts));
        using var goodCounts=new RestaurantModelFixtureHandler(
            [Fixture(remote,bytes:Breakdown("\"prompt_tokens\":5,\"completion_tokens\":3"))]);
        using var overOutput=new RestaurantModelFixtureHandler(
            [Fixture(remote,bytes:Breakdown("\"prompt_tokens\":3,\"completion_tokens\":5"))]);
        using var wrongTotal=new RestaurantModelFixtureHandler(
            [Fixture(remote,bytes:Breakdown("\"prompt_tokens\":4,\"completion_tokens\":3"))]);
        using var partialCounts=new RestaurantModelFixtureHandler(
            [Fixture(remote,bytes:Breakdown("\"prompt_tokens\":5"))]);
        Check((await Transport(goodCounts,remote)) is { State:RestaurantTextEnvelopeState.Text,Units:8 } &&
            (await Transport(overOutput,remote)).State==RestaurantTextEnvelopeState.Invalid,
            "synthetic transport accepts consistent token counts and rejects output above its own limit");
        Check((await Transport(wrongTotal,remote)).State==RestaurantTextEnvelopeState.Invalid &&
            (await Transport(partialCounts,remote)).State==RestaurantTextEnvelopeState.Invalid &&
            RestaurantModelCommonEnvelope.Read(200,valid.Replace("\"role\":\"assistant\"",
                "\"role\":\"assistant\",\"refusal\":\"no\""),12).State==RestaurantTextEnvelopeState.Invalid,
            "synthetic envelope rejects partial or inconsistent token counts and refuses to act on a provider refusal");
        using var failedConnection=new RestaurantModelFixtureHandler([Fixture(remote) with {ConnectionFails=true}]);
        Check((await Transport(failedConnection,remote)).State==RestaurantTextEnvelopeState.ProviderUnavailable,
            "shared model transport normalizes synthetic connection failure without leaking provider details");
        using var slow=new RestaurantModelFixtureHandler([Fixture(remote,delay:TimeSpan.FromMilliseconds(250))]);
        Check((await Transport(slow,remote,milliseconds:20)).State==RestaurantTextEnvelopeState.ProviderUnavailable,
            "synthetic timeout is bounded and returns unavailable without retry");
        using var canceled=new CancellationTokenSource(20);
        try {
            await Transport(slow,remote,cancel:canceled.Token);
            throw new InvalidOperationException("Caller cancellation was not propagated.");
        }catch(OperationCanceledException) when(canceled.IsCancellationRequested) {
            Check(true,"caller cancellation propagates distinctly from the rehearsal timeout");
        }

    }

    private static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("PASS: "+label);
    }
}
