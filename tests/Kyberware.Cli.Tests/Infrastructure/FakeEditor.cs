using System.Text;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Infrastructure.Editing;

namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>
/// An editor that plays scripted rounds instead of starting a program. Each round edits the file
/// (a text function or raw bytes, or nothing), reports an exit code and an elapsed time, and may
/// press Ctrl+C while it runs, which goes through the <see cref="InterruptGate"/> as the real signal
/// handler does. Every text it was shown is recorded.
/// </summary>
internal sealed class FakeEditor : IExternalEditor
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly InterruptGate _interrupts;

    private readonly Queue<(Func<string, string>? Edit, byte[]? Bytes, int ExitCode, TimeSpan Elapsed, bool Interrupt)> _rounds = new();

    /// <summary>Creates the editor; its Ctrl+C presses go through <paramref name="interrupts"/>.</summary>
    public FakeEditor(InterruptGate interrupts)
    {
        _interrupts = interrupts;
    }

    /// <inheritdoc/>
    public string DisplayName { get; set; } = "fake-editor --wait";

    /// <summary>The text of the file at the start of every round, in order.</summary>
    public List<string> Shown { get; } = [];

    /// <summary>The path of the file of every round, in order.</summary>
    public List<string> Paths { get; } = [];

    /// <summary>What the gate answered to each Ctrl+C pressed during a round.</summary>
    public List<InterruptAction> InterruptActions { get; } = [];

    /// <summary>How many scripted rounds are left; a round beyond them leaves the file unchanged.</summary>
    public int RoundsLeft => _rounds.Count;

    /// <summary>Adds a round that replaces the text of the file with what <paramref name="edit"/> returns.</summary>
    public FakeEditor Edit(Func<string, string> edit, int exitCode = 0, TimeSpan? elapsed = null, bool pressCtrlC = false)
    {
        _rounds.Enqueue((edit, null, exitCode, elapsed ?? TimeSpan.FromSeconds(5), pressCtrlC));
        return this;
    }

    /// <summary>Adds a round that writes raw bytes, for example text that is not UTF-8.</summary>
    public FakeEditor WriteBytes(byte[] bytes, int exitCode = 0, TimeSpan? elapsed = null, bool pressCtrlC = false)
    {
        _rounds.Enqueue((null, bytes, exitCode, elapsed ?? TimeSpan.FromSeconds(5), pressCtrlC));
        return this;
    }

    /// <summary>Adds a round that leaves the file as it is.</summary>
    public FakeEditor Unchanged(int exitCode = 0, TimeSpan? elapsed = null, bool pressCtrlC = false)
    {
        _rounds.Enqueue((null, null, exitCode, elapsed ?? TimeSpan.FromSeconds(5), pressCtrlC));
        return this;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Like the real editor, the token is checked before the round only; the round itself is never
    /// cancelled.
    /// </remarks>
    public Task<EditorRun> EditAsync(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Paths.Add(filePath);
        string text = File.ReadAllText(filePath, Utf8);
        Shown.Add(text);

        (Func<string, string>? edit, byte[]? bytes, int exitCode, TimeSpan elapsed, bool interrupt) =
            _rounds.Count > 0 ? _rounds.Dequeue() : (null, null, 0, TimeSpan.FromSeconds(5), false);

        if (interrupt)
        {
            InterruptActions.Add(_interrupts.Signal());
        }

        if (bytes is not null)
        {
            File.WriteAllBytes(filePath, bytes);
        }
        else if (edit is not null)
        {
            File.WriteAllText(filePath, edit(text), Utf8);
        }

        return Task.FromResult(new EditorRun(exitCode, elapsed));
    }
}
