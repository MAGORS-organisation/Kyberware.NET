using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class InterruptGateTests
{
    [Fact]
    public void The_first_signal_cancels_and_a_second_one_terminates()
    {
        InterruptGate gate = new();

        Assert.Equal(InterruptAction.Cancel, gate.Signal());
        Assert.Equal(InterruptAction.Terminate, gate.Signal());
        Assert.Equal(InterruptAction.Terminate, gate.Signal());
        Assert.False(gate.InterruptedWhileSuppressed);
    }

    [Fact]
    public void Signals_while_suppressed_are_ignored_and_recorded()
    {
        InterruptGate gate = new();

        using (gate.Suppress())
        {
            Assert.Equal(InterruptAction.Ignore, gate.Signal());
            Assert.Equal(InterruptAction.Ignore, gate.Signal());
            Assert.True(gate.InterruptedWhileSuppressed);
        }

        Assert.True(gate.InterruptedWhileSuppressed);
        Assert.Equal(InterruptAction.Cancel, gate.Signal());
        Assert.Equal(InterruptAction.Terminate, gate.Signal());
    }

    [Fact]
    public void A_new_suppression_resets_the_record()
    {
        InterruptGate gate = new();
        using (gate.Suppress())
        {
            _ = gate.Signal();
        }

        using IDisposable second = gate.Suppress();

        Assert.False(gate.InterruptedWhileSuppressed);
    }

    [Fact]
    public void Suppressions_nest_and_disposing_twice_releases_once()
    {
        InterruptGate gate = new();
        IDisposable outer = gate.Suppress();
        IDisposable inner = gate.Suppress();

        inner.Dispose();
        inner.Dispose();
        Assert.Equal(InterruptAction.Ignore, gate.Signal());

        outer.Dispose();
        Assert.Equal(InterruptAction.Cancel, gate.Signal());
    }

    [Fact]
    public async Task Ctrl_c_during_the_fake_editor_goes_through_the_gate()
    {
        InterruptGate gate = new();
        FakeEditor editor = new FakeEditor(gate).Unchanged(pressCtrlC: true);
        string path = Path.Combine(Path.GetTempPath(), "kyberware-gate-" + Path.GetRandomFileName() + ".yaml");
        await File.WriteAllTextAsync(path, "rules: []\n", TestContext.Current.CancellationToken);
        try
        {
            using (gate.Suppress())
            {
                await editor.EditAsync(path, TestContext.Current.CancellationToken);
            }

            Assert.Equal(new[] { InterruptAction.Ignore }, editor.InterruptActions);
            Assert.True(gate.InterruptedWhileSuppressed);
            Assert.Equal(new[] { "rules: []\n" }, editor.Shown);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
