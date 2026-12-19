using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class ChecklistLayoutTests
{
    [Fact]
    public void The_layout_of_two_checklists_spans_the_longest_labels_of_both()
    {
        ChecklistLayout layout = ChecklistLayout.For(ChecklistSamples.Setup(), ChecklistSamples.Health());

        // "First link" is the longest label and "value" the longest detail label of the two lists.
        Assert.Equal(new ChecklistLayout("First link".Length + 3, "value".Length + 2), layout);
    }

    [Fact]
    public void A_label_of_another_list_widens_the_shared_layout()
    {
        ChecklistItem[] first = [new(ChecklistMark.Done, "App", "ok", [("next", "x")])];
        ChecklistItem[] second = [new(ChecklistMark.Done, "A much longer label", "ok", [("details", "y")])];

        Assert.Equal(new ChecklistLayout(6, 6), ChecklistLayout.For(first));
        Assert.Equal(new ChecklistLayout(22, 9), ChecklistLayout.For(first, second));
    }

    [Fact]
    public void Lists_without_items_or_details_keep_the_gaps()
    {
        ChecklistItem[] withoutDetails = [new(ChecklistMark.Open, "SDK", "none", [])];

        Assert.Equal(new ChecklistLayout(3, 2), ChecklistLayout.For());
        Assert.Equal(new ChecklistLayout(3, 2), ChecklistLayout.For(Array.Empty<ChecklistItem>()));
        Assert.Equal(new ChecklistLayout(6, 2), ChecklistLayout.For(withoutDetails));
    }
}
