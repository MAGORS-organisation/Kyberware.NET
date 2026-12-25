using System.Text.Json;

using Kyberware.Cli.Workspaces;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Workspaces;

public sealed class WorkspaceChangesTests
{
    private static readonly TenantResponse Acme = new()
    {
        Id = Guid.Parse("0193b114-8e2f-7a10-b3c4-4e7f0a31c9d2"),
        Slug = "acme",
        Name = "Acme Corp",
        Status = "active",
        ConsentMode = "aggregate_only",
        CreatedAt = new DateTimeOffset(2026, 12, 1, 9, 12, 0, TimeSpan.Zero),
    };

    [Fact]
    public void Values_not_given_change_nothing()
    {
        WorkspaceChanges changes = WorkspaceChanges.Compare(Acme, name: null, consentMode: null, status: null);

        Assert.False(changes.Any);
        Assert.Empty(changes.Names);
    }

    [Fact]
    public void The_same_values_change_nothing_with_the_case_rules_of_each_member()
    {
        WorkspaceChanges changes = WorkspaceChanges.Compare(Acme, "Acme Corp", "AGGREGATE_ONLY", "Active");

        Assert.False(changes.Any);
        Assert.Equal(new WorkspaceChanges(null, null, null), changes);
    }

    [Fact]
    public void A_name_is_compared_ordinally()
    {
        WorkspaceChanges changes = WorkspaceChanges.Compare(Acme, "acme corp", null, null);

        Assert.True(changes.Any);
        Assert.Equal("acme corp", changes.Name);
        Assert.Equal(["name"], changes.Names);
    }

    [Fact]
    public void Each_changed_member_is_kept_and_named_in_order()
    {
        WorkspaceChanges changes = WorkspaceChanges.Compare(Acme, "Acme Group", "full", "suspended");

        Assert.Equal(new WorkspaceChanges("Acme Group", "full", "suspended"), changes);
        Assert.Equal(["name", "consent mode", "status"], changes.Names);
    }

    [Fact]
    public void Only_the_members_that_differ_are_kept()
    {
        WorkspaceChanges changes = WorkspaceChanges.Compare(Acme, "Acme Corp", "off", "active");

        Assert.Equal(new WorkspaceChanges(null, "off", null), changes);
        Assert.Equal(["consent mode"], changes.Names);
    }

    [Fact]
    public void A_status_change_alone_is_named()
    {
        WorkspaceChanges changes = WorkspaceChanges.Compare(Acme, null, null, "suspended");

        Assert.Equal(["status"], changes.Names);
    }

    [Fact]
    public void The_request_leaves_the_members_that_stay_out_of_the_json()
    {
        Assert.Equal(
            """{"consent_mode":"off"}""",
            JsonSerializer.Serialize(new WorkspaceChanges(null, "off", null).ToRequest(), KyberwareJson.Default));
        Assert.Equal(
            """{"name":"Acme Group","status":"suspended"}""",
            JsonSerializer.Serialize(new WorkspaceChanges("Acme Group", null, "suspended").ToRequest(), KyberwareJson.Default));
        Assert.Equal(
            """{"name":"Acme Group","consent_mode":"full","status":"active"}""",
            JsonSerializer.Serialize(new WorkspaceChanges("Acme Group", "full", "active").ToRequest(), KyberwareJson.Default));
    }

    [Fact]
    public void The_request_for_the_own_workspace_leaves_them_out_too()
    {
        Assert.Equal(
            """{"consent_mode":"off"}""",
            JsonSerializer.Serialize(new WorkspaceChanges(null, "off", null).ToOwnRequest(), KyberwareJson.Default));
        Assert.Equal(
            """{"name":"Acme Group","consent_mode":"full"}""",
            JsonSerializer.Serialize(new WorkspaceChanges("Acme Group", "full", null).ToOwnRequest(), KyberwareJson.Default));
    }
}
