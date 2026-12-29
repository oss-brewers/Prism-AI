using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.Testing.Models;
using PrismRag.Testing.Plugins;

namespace PrismRag.Evaluation;

/// <summary>How a run reaches its models (design 10 §7.1, §7.2).</summary>
public enum EvaluationMode
{
    /// <summary>The scripted provider's hash embeddings, the extractive answer model and the lexical judge: needs nothing, gives the same scores every time.</summary>
    Offline,

    /// <summary>The provider's models (an OpenAI-compatible endpoint when the environment names one), with every answer, judgement and embedding recorded.</summary>
    Record,

    /// <summary>The answers, judgements and embeddings of a recording, and no model at all; a request it never recorded fails the run.</summary>
    Replay,
}

/// <summary>The files of a recording, under one folder.</summary>
/// <param name="Folder">The folder.</param>
public sealed record Recording(string Folder)
{
    public string Answers => Path.Combine(Folder, "answers.cassette.json");

    public string Judge => Path.Combine(Folder, "judge.cassette.json");

    public string Embeddings => Path.Combine(Folder, "embeddings.bin");

    /// <summary>Whether a replay can run from this folder.</summary>
    public bool Exists => File.Exists(Answers) && File.Exists(Embeddings);
}

/// <summary>
/// The models and the judge of a run in a mode, and the recording it writes or reads. A run that records saves the
/// recording when it is disposed, so that the Live job can commit it for the pull-request job to replay.
/// </summary>
public sealed class EvaluationSession : IDisposable
{
    private readonly Cassette? _answers;
    private readonly Cassette? _judgements;
    private readonly EmbeddingRecorder? _embeddings;
    private readonly IChatClient? _judgeClient;
    private readonly InMemorySecretStore? _secrets;

    private EvaluationSession(EvaluationMode mode, Recording recording, EvaluationProvider provider, EvaluationModels models, IStatementJudge judge, Cassette? answers, Cassette? judgements, EmbeddingRecorder? embeddings, IChatClient? judgeClient, InMemorySecretStore? secrets)
    {
        Mode = mode;
        Recording = recording;
        Provider = provider;
        Models = models;
        Judge = judge;
        _answers = answers;
        _judgements = judgements;
        _embeddings = embeddings;
        _judgeClient = judgeClient;
        _secrets = secrets;
    }

    public EvaluationMode Mode { get; }

    public Recording Recording { get; }

    /// <summary>The provider whose models the host reaches.</summary>
    public EvaluationProvider Provider { get; }

    /// <summary>The models the host is given.</summary>
    public EvaluationModels Models { get; }

    public IStatementJudge Judge { get; }

    /// <summary>The session of a mode; <paramref name="live"/> is the endpoint a run that records reaches, the scripted provider when null.</summary>
    public static EvaluationSession Create(EvaluationMode mode, Recording recording, EvaluationProvider? live = null)
    {
        ArgumentNullException.ThrowIfNull(recording);
        switch (mode)
        {
            case EvaluationMode.Offline:
                return new EvaluationSession(mode, recording, EvaluationProvider.Scripted, new EvaluationModels(), new LexicalJudge(), null, null, null, null, null);
            case EvaluationMode.Record:
                {
                    var answers = new Cassette();
                    var embeddings = new EmbeddingRecorder();
                    var provider = live ?? EvaluationProvider.Scripted;
                    var models = new EvaluationModels
                    {
                        // Without an endpoint the run records the offline models, which is how the harness's own tests record.
                        Answers = client => new RecordingChatClient(live is null ? new ExtractiveChatClient() : client, answers),
                        Embeddings = embeddings.Wrap,
                    };
                    if (live is null)
                    {
                        return new EvaluationSession(mode, recording, provider, models, new LexicalJudge(), answers, null, embeddings, null, null);
                    }

                    var secrets = new InMemorySecretStore();
                    var judgements = new Cassette();
                    var judgeClient = new RecordingChatClient(JudgeClient(live, secrets), judgements);
                    return new EvaluationSession(mode, recording, provider, models, new ModelJudge(judgeClient), answers, judgements, embeddings, judgeClient, secrets);
                }

            case EvaluationMode.Replay:
                {
                    if (!recording.Exists)
                    {
                        throw new FileNotFoundException($"No recording to replay in {recording.Folder}: record one first (--mode record).");
                    }

                    var answers = Cassette.Load(recording.Answers);
                    RecordedEmbeddingGenerator embeddings;
                    using (var file = File.OpenRead(recording.Embeddings))
                    {
                        embeddings = RecordedEmbeddingGenerator.Load(file);
                    }

                    var models = new EvaluationModels
                    {
                        Answers = _ => new ReplayChatClient(answers),
                        Embeddings = _ => new Undisposed(embeddings),
                        Describe = descriptor => descriptor.Capabilities.HasFlag(ModelCapabilities.Embedding) ? descriptor with { EmbeddingDimensions = embeddings.Dimensions } : descriptor,
                    };
                    IStatementJudge judge = File.Exists(recording.Judge) ? new ModelJudge(new ReplayChatClient(Cassette.Load(recording.Judge))) : new LexicalJudge();
                    return new EvaluationSession(mode, recording, EvaluationProvider.Scripted, models, judge, null, null, null, null, null);
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "No such mode.");
        }
    }

    /// <summary>The name of the mode, as reports give it.</summary>
    public string ModeName => Mode switch
    {
        EvaluationMode.Record => "record",
        EvaluationMode.Replay => "replay",
        _ => "offline",
    };

    /// <summary>Saves what a run that records recorded.</summary>
    public void Save()
    {
        if (Mode != EvaluationMode.Record)
        {
            return;
        }

        Directory.CreateDirectory(Recording.Folder);
        _answers?.Save(Recording.Answers);
        _judgements?.Save(Recording.Judge);
        _embeddings?.Save(Recording.Embeddings);
    }

    public void Dispose()
    {
        _judgeClient?.Dispose();
        _secrets?.Dispose();
    }

    // The judge reaches the endpoint directly, through Prism Gateway's OpenAI-compatible provider (C2.3).
    private static IChatClient JudgeClient(EvaluationProvider live, InMemorySecretStore secrets)
    {
        _ = secrets;
        var connection = new Prism.Gateway.Providers.ConnectionContext
        {
            Tenant = "evaluation",
            Name = "judge",
            Endpoint = live.BaseUrl ?? throw new InvalidOperationException("The live judge needs the endpoint of an OpenAI-compatible provider."),
            Settings = new Dictionary<string, string>(),
            Credential = string.IsNullOrWhiteSpace(live.ApiKey) ? null : new Prism.Gateway.Hosting.SecretValue(live.ApiKey),
            Transport = new SocketsHttpHandler(),
            Time = TimeProvider.System,
        };
        var model = new Prism.Gateway.ModelDescriptor(new Prism.Gateway.ModelRef("judge", live.ChatModel), Prism.Gateway.ModelKind.Chat, Prism.Gateway.ModelCapabilities.Streaming);
        return new Prism.Gateway.Providers.OpenAI.OpenAICompatibleModelProvider().CreateChatClient(connection, model);
    }

    // A recording is shared by every generator the host asks for, which it disposes after each use.
    private sealed class Undisposed(IEmbeddingGenerator<string, Embedding<float>> inner) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            inner.GenerateAsync(values, options, cancellationToken);

        public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

        public void Dispose()
        {
        }
    }
}
