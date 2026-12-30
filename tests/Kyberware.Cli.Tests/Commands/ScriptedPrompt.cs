using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>Answers the CLI's questions from queues the test fills, and records the questions.</summary>
/// <remarks>
/// <see cref="On"/> gives the prompt of one standard stream: it shares every queue and list with the
/// prompt it came from and also records, in <see cref="QuestionStreams"/>, on which stream each
/// question was asked. <see cref="CliHarness"/> hands such prompts to the commands, so a test can tell
/// a question on standard error from one on standard output.
/// </remarks>
internal sealed class ScriptedPrompt : IUserPrompt
{
    /// <summary>The stream name of a question asked on standard output.</summary>
    public const string StandardOutput = "stdout";

    /// <summary>The stream name of a question asked on standard error.</summary>
    public const string StandardError = "stderr";

    /// <summary>The stream name of a question asked on any other console, or on the prompt itself.</summary>
    public const string OtherStream = "other";

    /// <summary>The prompt that holds the queues and the interruption; this prompt itself unless it came from <see cref="On"/>.</summary>
    private readonly ScriptedPrompt _root;

    /// <summary>The stream this prompt asks on, recorded with every question.</summary>
    private readonly string _stream;

    /// <summary>The interruption of the next question; only the root's is used.</summary>
    private Action? _onNextQuestion;

    /// <summary>Creates a prompt with empty queues, whose questions count as asked on <see cref="OtherStream"/>.</summary>
    public ScriptedPrompt()
        : this(null, OtherStream)
    {
    }

    /// <summary>Creates a prompt over the queues of <paramref name="root"/>, or with new ones.</summary>
    /// <param name="root">The prompt whose queues and lists to share, or <see langword="null"/> for new ones.</param>
    /// <param name="stream">The stream the prompt asks on.</param>
    private ScriptedPrompt(ScriptedPrompt? root, string stream)
    {
        _root = root ?? this;
        _stream = stream;
        Answers = root?.Answers ?? new Queue<string>();
        Confirmations = root?.Confirmations ?? new Queue<bool>();
        Questions = root?.Questions ?? [];
        QuestionStreams = root?.QuestionStreams ?? [];
        SecretQuestions = root?.SecretQuestions ?? [];
        OptionalQuestions = root?.OptionalQuestions ?? [];
        ConfirmationDefaults = root?.ConfirmationDefaults ?? [];
    }

    /// <summary>Answers to <see cref="AskAsync"/>, <see cref="AskOptionalAsync"/> and <see cref="AskSecretAsync"/>, in order.</summary>
    public Queue<string> Answers { get; }

    /// <summary>Answers to <see cref="ConfirmAsync"/>, in order.</summary>
    public Queue<bool> Confirmations { get; }

    /// <summary>Every question asked, in order.</summary>
    public List<string> Questions { get; }

    /// <summary>
    /// The stream each question of <see cref="Questions"/> was asked on, at the same index:
    /// <see cref="StandardOutput"/>, <see cref="StandardError"/> or <see cref="OtherStream"/>.
    /// </summary>
    public List<string> QuestionStreams { get; }

    /// <summary>The questions asked with <see cref="AskSecretAsync"/>.</summary>
    public List<string> SecretQuestions { get; }

    /// <summary>The questions asked with <see cref="AskOptionalAsync"/>, with the default each offered.</summary>
    public List<(string Question, string Default)> OptionalQuestions { get; }

    /// <summary>The default answers of the questions asked with <see cref="ConfirmAsync"/>, in order.</summary>
    public List<bool> ConfirmationDefaults { get; }

    /// <summary>
    /// Runs once at the next question of any kind, after the question is recorded; the question then
    /// throws <see cref="OperationCanceledException"/>, as a Spectre prompt does when Ctrl+C cancels it.
    /// <see cref="CliHarness.InterruptAtNextQuestion"/> sets it to cancel the run. Shared by every prompt
    /// that <see cref="On"/> gave.
    /// </summary>
    public Action? OnNextQuestion
    {
        get => _root._onNextQuestion;
        set => _root._onNextQuestion = value;
    }

    /// <summary>The prompt of one stream, over the same queues and lists.</summary>
    /// <param name="stream">The stream, usually <see cref="StandardOutput"/> or <see cref="StandardError"/>.</param>
    /// <returns>The prompt.</returns>
    public ScriptedPrompt On(string stream)
    {
        ArgumentException.ThrowIfNullOrEmpty(stream);
        return new ScriptedPrompt(_root, stream);
    }

    public Task<string> AskAsync(string question, CancellationToken cancellationToken)
    {
        Record(question, cancellationToken);
        return Task.FromResult(Answers.Dequeue());
    }

    /// <summary>Dequeues the next answer; an empty one stands for Enter alone and answers the default.</summary>
    public Task<string> AskOptionalAsync(string question, string defaultValue, CancellationToken cancellationToken)
    {
        OptionalQuestions.Add((question, defaultValue));
        Record(question, cancellationToken);
        string answer = Answers.Dequeue();
        return Task.FromResult(answer.Length == 0 ? defaultValue : answer);
    }

    public Task<string> AskSecretAsync(string question, CancellationToken cancellationToken)
    {
        SecretQuestions.Add(question);
        Record(question, cancellationToken);
        return Task.FromResult(Answers.Dequeue());
    }

    public Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken)
    {
        ConfirmationDefaults.Add(defaultAnswer);
        Record(question, cancellationToken);
        return Task.FromResult(Confirmations.Dequeue());
    }

    /// <summary>
    /// Records a question and its stream and, once, runs <see cref="OnNextQuestion"/> and cancels the
    /// question.
    /// </summary>
    private void Record(string question, CancellationToken cancellationToken)
    {
        Questions.Add(question);
        QuestionStreams.Add(_stream);
        if (OnNextQuestion is { } interrupt)
        {
            OnNextQuestion = null;
            interrupt();
            throw new OperationCanceledException("The question was interrupted.", cancellationToken);
        }
    }
}
