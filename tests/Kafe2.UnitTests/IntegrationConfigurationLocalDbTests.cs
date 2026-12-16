using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class IntegrationConfigurationLocalDbTests
{
    [LocalDbFact]
    public async Task ScopedRevisionDoesNotEnableLiveAndDisabledOverrideDoesNotFallBack()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var operatorUser = new KafeUser { Id = Guid.NewGuid() };
        var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        const string key = "Integrations.Configure";
        seed.AddRange(operatorUser, role, new Permission { Key = key }, new RolePermission { RoleId = role.Id, PermissionKey = key },
            new ScopedRoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = operatorUser.Id });
        await seed.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        var draft = new IntegrationDraft(Guid.NewGuid(), IntegrationKind.Payment, "mock-payment", true, null, null, 10, true);
        await using var denied = Phase02SqlFixture.Context();
        Assert.Equal(IntegrationRevisionOutcome.Forbidden, (await new IntegrationConfigurationWriter(denied, clock)
            .SaveAsync(data.Other, draft)).Outcome);
        await using var writer = Phase02SqlFixture.Context();
        Assert.Equal(IntegrationRevisionOutcome.LiveRequiresVerification, (await new IntegrationConfigurationWriter(writer, clock)
            .SaveAsync(operatorUser.Id, draft with { Sandbox = false, ProviderKey = "candidate-live" })).Outcome);
        Assert.Equal(1, (await new IntegrationConfigurationWriter(writer, clock).SaveAsync(operatorUser.Id, draft)).Revision);
        await using var replay = Phase02SqlFixture.Context();
        Assert.Equal(IntegrationRevisionOutcome.Replayed, (await new IntegrationConfigurationWriter(replay, clock)
            .SaveAsync(operatorUser.Id, draft)).Outcome);
        Assert.Equal("mock-payment", (await new IntegrationConfigurationWriter(replay, clock)
            .ResolveSandboxAsync(IntegrationKind.Payment, data.Branch))!.Provider);
        var candidate = new IntegrationDraft(Guid.NewGuid(), IntegrationKind.Map, "local-map", true, null,
            data.Branch, 7, true, Options: new(MapCenter: new(28.91m, 50.84m)));
        await using var map = Phase02SqlFixture.Context();
        var mapSettings = new IntegrationConfigurationWriter(map, clock);
        Assert.Equal(IntegrationRevisionOutcome.Invalid, (await mapSettings.SaveAsync(operatorUser.Id,
            candidate with { Options = new(MapCenter: new(123m, 50.84m)) })).Outcome);
        Assert.Equal(IntegrationRevisionOutcome.Invalid, (await mapSettings.SaveAsync(operatorUser.Id,
            candidate with { Options = new(Template: "not-a-map-setting") })).Outcome);
        Assert.Equal(IntegrationRevisionOutcome.Changed, (await mapSettings.SaveAsync(operatorUser.Id, candidate)).Outcome);
        Assert.Equal(candidate.Options, (await mapSettings.ResolveSandboxAsync(IntegrationKind.Map, data.Branch))!.Options);
        Assert.Equal(IntegrationRevisionOutcome.ChangedRequest, (await mapSettings.SaveAsync(operatorUser.Id,
            candidate with { Options = new(MapCenter: new(28.92m, 50.84m)) })).Outcome);
        await using var off = Phase02SqlFixture.Context();
        var local = new IntegrationConfigurationWriter(off, clock);
        Assert.Equal(1, (await local.SaveAsync(operatorUser.Id, draft with { RequestId = Guid.NewGuid(), BranchId = data.Branch, Enable = false })).Revision);
        Assert.Null(await local.ResolveSandboxAsync(IntegrationKind.Payment, data.Branch));
    }
}
