using Kyberware.Cli.Domains;
using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Output;

namespace Kyberware.Cli.Tests.Overview;

public sealed class StatusItemViewTests
{
    [Theory]
    [InlineData("Ok", "Done", "ok", false)]
    [InlineData("Attention", "Attention", "attention", true)]
    [InlineData("Failed", "Failed", "failed", true)]
    [InlineData("Unknown", "Attention", "unknown", true)]
    [InlineData("Todo", "Open", "todo", false)]
    [InlineData("NotVisible", "Open", "not_visible", false)]
    [InlineData("None", "Open", "none", false)]
    public void Each_state_has_its_mark_name_and_attention(string stateName, string markName, string name, bool attention)
    {
        StatusState state = Enum.Parse<StatusState>(stateName);

        Assert.Equal(Enum.Parse<ChecklistMark>(markName), StatusItemView.MarkOf(state));
        Assert.Equal(name, StatusItemView.StateName(state));
        Assert.Equal(attention, StatusItemView.NeedsAttention(state));
    }

    [Fact]
    public void The_state_name_is_the_name_the_json_document_uses()
    {
        foreach (StatusState state in Enum.GetValues<StatusState>())
        {
            string json = OutputJson.Serialize(state);

            Assert.Equal("\"" + StatusItemView.StateName(state) + "\"", json);
        }
    }

    [Fact]
    public void The_details_are_the_record_then_next_then_each_then_and_or()
    {
        StatusItem item = new()
        {
            Id = "x",
            Label = "DNS check",
            State = StatusState.Attention,
            Summary = "waiting for the TXT record",
            DnsRecord = new DnsRecord(WorkspaceFixtures.TxtHost, "TXT", WorkspaceFixtures.TxtValue),
            Next = "first",
            Then = ["second", "third"],
            Or = "instead",
        };

        ChecklistItem line = StatusItemView.ToChecklist(item);

        Assert.Equal(ChecklistMark.Attention, line.Mark);
        Assert.Equal("DNS check", line.Label);
        Assert.Equal("waiting for the TXT record", line.Text);
        Assert.Equal(
            [
                ("name", WorkspaceFixtures.TxtHost),
                ("type", "TXT"),
                ("value", WorkspaceFixtures.TxtValue),
                ("next", "first"),
                ("then", "second"),
                ("then", "third"),
                ("or", "instead"),
            ],
            line.Details);
    }

    [Fact]
    public void An_item_without_commands_has_no_details()
    {
        StatusItem item = new() { Id = "abuse", Label = "Abuse", State = StatusState.Ok, Summary = "0 new reports" };

        ChecklistItem line = StatusItemView.ToChecklist(item);

        Assert.Empty(line.Details);
        Assert.Equal(ChecklistMark.Done, line.Mark);
    }

    [Fact]
    public void The_checklists_of_the_spec_example_print_as_in_the_spec()
    {
        // The status items behind the §1.21 example render to the same lines as the output samples.
        StatusItem[] setup =
        [
            new() { Id = "domain", Label = "Domain", State = StatusState.Ok, Summary = "go.example.com, default" },
            new()
            {
                Id = "dns_check",
                Label = "DNS check",
                State = StatusState.Attention,
                Summary = "waiting for the TXT record",
                DnsRecord = new DnsRecord("_kyberware-verify.go.example.com", "TXT", ChecklistSamples.TxtValue),
                Then = ["kyberware domains verify go.example.com"],
            },
            new() { Id = "app", Label = "App", State = StatusState.Ok, Summary = "iOS · com.example.shop" },
            new() { Id = "first_link", Label = "First link", State = StatusState.Todo, Summary = "none yet", Next = "kyberware links create <url>" },
            new()
            {
                Id = "sdk_key",
                Label = "SDK key",
                State = StatusState.Todo,
                Summary = "optional · needed by the Kyberware SDK in your app",
                Next = "kyberware apps sdk-keys create com.example.shop",
                Optional = true,
            },
        ];

        Assert.Equal(ChecklistSamples.Setup(), StatusItemView.ToChecklist(setup), ChecklistComparer.Instance);
    }

    /// <summary>Compares checklist lines by value, details included.</summary>
    private sealed class ChecklistComparer : IEqualityComparer<ChecklistItem>
    {
        public static readonly ChecklistComparer Instance = new();

        public bool Equals(ChecklistItem? x, ChecklistItem? y) =>
            x is not null
            && y is not null
            && x.Mark == y.Mark
            && string.Equals(x.Label, y.Label, StringComparison.Ordinal)
            && string.Equals(x.Text, y.Text, StringComparison.Ordinal)
            && x.Details.SequenceEqual(y.Details);

        public int GetHashCode(ChecklistItem obj) => HashCode.Combine(obj.Mark, obj.Label, obj.Text);
    }
}
