using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Apps;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Commands.Apps;

public sealed class AppChangesTests
{
    private static readonly Guid DomainId = Guid.Parse(WorkspaceFixtures.DomainId);

    private static readonly Guid OtherDomainId = Guid.Parse(WorkspaceFixtures.OtherDomainId);

    [Fact]
    public void Values_equal_to_the_stored_ones_change_nothing()
    {
        AppChanges changes = new(WorkspaceFixtures.Read<AppResponse>(WorkspaceFixtures.IosAppObject(customScheme: "shop")));

        changes.SetTeamId("ABCDE12345");
        changes.SetStoreId(" 123456789 ");
        changes.SetStoreUrl("");
        changes.SetCustomScheme("SHOP");
        changes.SetAppClip(" ");
        changes.SetDomainIds([DomainId, DomainId]);

        Assert.False(changes.HasChanges);
        Assert.Empty(changes.Names);
        Assert.Equal("{}", JsonSerializer.Serialize(changes.ToRequest(), KyberwareJson.Default));
    }

    [Fact]
    public void Only_differing_members_are_sent_and_named_in_order()
    {
        JsonObject app = WorkspaceFixtures.AndroidAppObject();
        app["play_signing_fingerprints"] = new JsonArray(WorkspaceFixtures.Fingerprint);
        AppChanges changes = new(WorkspaceFixtures.Read<AppResponse>(app));

        changes.SetDomainIds([OtherDomainId]);
        changes.SetAppClip("x");
        changes.SetStoreId("");
        changes.SetPlaySigningFingerprints([]);
        changes.SetFingerprints([WorkspaceFixtures.OtherFingerprint]);
        changes.SetTeamId("FGHIJ67890");

        Assert.Equal(
            ["team id", "fingerprints", "Play signing fingerprints", "App Clip", "domains"],
            changes.Names.ToArray());
        Assert.True(changes.ChangesFingerprints);
        Assert.Equal([OtherDomainId], changes.DomainIds!.ToArray());
        UpdateAppRequest request = changes.ToRequest();
        Assert.Equal("FGHIJ67890", request.TeamId.Value);
        Assert.False(request.StoreId.IsGiven);
        Assert.Equal([WorkspaceFixtures.OtherFingerprint], request.CertFingerprints.Value!.ToArray());
        Assert.Empty(request.PlaySigningFingerprints.Value!);
    }

    [Fact]
    public void Clearing_a_set_member_sends_an_empty_value()
    {
        AppChanges changes = new(WorkspaceFixtures.Read<AppResponse>(WorkspaceFixtures.IosAppObject()));

        changes.SetStoreId("");

        Assert.Equal(["store id"], changes.Names.ToArray());
        Assert.Equal(Change.To<string?>(string.Empty), changes.ToRequest().StoreId);
    }

    [Fact]
    public void Fingerprints_are_compared_as_a_set_in_the_stored_form()
    {
        Assert.True(AppChanges.SameFingerprints(
            [WorkspaceFixtures.FingerprintHex, WorkspaceFixtures.OtherFingerprint.ToLowerInvariant()],
            [WorkspaceFixtures.OtherFingerprint, WorkspaceFixtures.Fingerprint, WorkspaceFixtures.Fingerprint]));
        Assert.False(AppChanges.SameFingerprints([WorkspaceFixtures.Fingerprint], [WorkspaceFixtures.OtherFingerprint]));
        Assert.False(AppChanges.SameFingerprints([], [WorkspaceFixtures.Fingerprint]));
    }

    [Fact]
    public void Merging_removes_first_and_then_adds_what_is_not_there()
    {
        List<string> merged = AppEditCommand.MergeFingerprints(
            [WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint],
            [WorkspaceFixtures.Fingerprint, WorkspaceFixtures.OtherFingerprint],
            [WorkspaceFixtures.Fingerprint]);

        Assert.Equal([WorkspaceFixtures.OtherFingerprint, WorkspaceFixtures.Fingerprint], merged.ToArray());
    }
}
