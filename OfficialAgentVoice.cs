#:package Azure.AI.VoiceLive@*
#:package Azure.Identity@*
#:package NAudio@*
#:package Microsoft.Extensions.Configuration@*
#:package Microsoft.Extensions.Configuration.Json@*

using System.Threading.Channels;
using Azure;
using Azure.AI.VoiceLive;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using NAudio.Wave;

// .NET single-file voice assistant: run with `dotnet run OfficialAgentVoice.cs`.
var config = new ConfigurationBuilder().AddJsonFile("appsettings.json", optional: true).Build();
string? Argument(string name)
{
    var index = Array.IndexOf(args, name);
    if (index < 0) return null;
    if (index + 1 >= args.Length || args[index + 1].StartsWith("--"))
        throw new ArgumentException($"Missing value for {name}.");
    return args[index + 1];
}

var apiKey = Argument("--api-key") ?? config["VoiceLive:ApiKey"];
var endpoint = Argument("--endpoint") ?? config["VoiceLive:Endpoint"]
    ?? "https://ai-henrycanalesv-ai192839472197.services.ai.azure.com/";
var model = Argument("--model") ?? config["VoiceLive:Model"] ?? "gpt-4o";
var voice = Argument("--voice") ?? config["VoiceLive:Voice"] ?? "en-US-AvaNeural";
var instructions = Argument("--instructions") ?? config["VoiceLive:Instructions"]
    ?? "You are a helpful AI assistant. Respond naturally and concisely.";
var useTokenCredential = args.Contains("--use-token-credential");

if (string.IsNullOrWhiteSpace(apiKey) && !useTokenCredential)
{
    Console.Error.WriteLine("Provide --api-key, VoiceLive:ApiKey, or --use-token-credential.");
    return;
}

var client = useTokenCredential
    ? new VoiceLiveClient(new Uri(endpoint), new AzureCliCredential(), new VoiceLiveClientOptions())
    : new VoiceLiveClient(new Uri(endpoint), new AzureKeyCredential(apiKey!), new VoiceLiveClientOptions());

using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    shutdown.Cancel();
};

try
{
    await using var assistant = new VoiceAssistant(client, model, voice, instructions);
    await assistant.RunAsync(shutdown.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine("\nVoice assistant stopped.");
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Error: {exception.Message}");
}

sealed class VoiceAssistant(
    VoiceLiveClient client,
    string model,
    string voice,
    string instructions) : IAsyncDisposable
{
    private VoiceLiveSession? _session;
    private AudioProcessor? _audio;
    private bool _responseActive;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _session = await client.StartSessionAsync(model, cancellationToken);
        _audio = new AudioProcessor(_session);

        var options = new VoiceLiveSessionOptions
        {
            InputAudioEchoCancellation = new AudioEchoCancellation(),
            Model = model,
            Instructions = instructions,
            Voice = new AzureStandardVoice(voice),
            InputAudioFormat = InputAudioFormat.Pcm16,
            OutputAudioFormat = OutputAudioFormat.Pcm16,
            TurnDetection = new ServerVadTurnDetection
            {
                Threshold = 0.5f,
                PrefixPadding = TimeSpan.FromMilliseconds(300),
                SilenceDuration = TimeSpan.FromMilliseconds(500)
            }
        };
        options.Modalities.Clear();
        options.Modalities.Add(InteractionModality.Text);
        options.Modalities.Add(InteractionModality.Audio);

        await _session.ConfigureSessionAsync(options, cancellationToken);
        _audio.StartPlayback();
        _audio.StartCapture();
        Console.WriteLine("VOICE ASSISTANT READY — speak now, Ctrl+C to exit.");

        await foreach (var update in _session.GetUpdatesAsync(cancellationToken))
            await HandleAsync(update, cancellationToken);
    }

    private async Task HandleAsync(SessionUpdate update, CancellationToken cancellationToken)
    {
        switch (update)
        {
            case SessionUpdateInputAudioBufferSpeechStarted:
                Console.WriteLine("Listening...");
                _audio!.StopPlayback();
                if (!_responseActive) break;
                try
                {
                    await _session!.CancelResponseAsync(cancellationToken);
                }
                catch (Exception exception) when (
                    exception.Message.Contains("no active response", StringComparison.OrdinalIgnoreCase))
                {
                    // The response finished between the event and cancellation request.
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine($"Could not cancel response: {exception.Message}");
                }

                try
                {
                    await _session!.ClearStreamingAudioAsync(cancellationToken);
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine($"Could not clear streaming audio: {exception.Message}");
                }
                break;

            case SessionUpdateInputAudioBufferSpeechStopped:
                Console.WriteLine("Processing...");
                _audio!.StartPlayback();
                break;

            case SessionUpdateResponseCreated:
                _responseActive = true;
                break;

            case SessionUpdateResponseAudioDelta { Delta: not null } audio:
                _audio!.Play(audio.Delta.ToArray());
                break;

            case SessionUpdateResponseAudioDone:
                Console.WriteLine("Ready for next input...");
                break;

            case SessionUpdateResponseDone:
                _responseActive = false;
                break;

            case SessionUpdateError error:
                _responseActive = false;
                Console.Error.WriteLine($"VoiceLive error: {error.Error?.Message}");
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_audio is not null) await _audio.DisposeAsync();
        _session?.Dispose();
    }
}

sealed class AudioProcessor(VoiceLiveSession session) : IAsyncDisposable
{
    private static readonly WaveFormat Format = new(24_000, 16, 1);
    private readonly Channel<byte[]> _capturedAudio = Channel.CreateUnbounded<byte[]>();
    private readonly CancellationTokenSource _shutdown = new();
    private WaveInEvent? _input;
    private WaveOutEvent? _output;
    private BufferedWaveProvider? _playback;
    private Task? _sendTask;

    public void StartCapture()
    {
        if (_input is not null) return;
        _input = new WaveInEvent { WaveFormat = Format, BufferMilliseconds = 50, DeviceNumber = 0 };
        _input.DataAvailable += (_, eventArgs) =>
            _capturedAudio.Writer.TryWrite(eventArgs.Buffer[..eventArgs.BytesRecorded].ToArray());
        _input.StartRecording();
        _sendTask = SendAudioAsync();
    }

    public void StartPlayback()
    {
        if (_output is not null) return;
        _playback = new BufferedWaveProvider(Format)
        {
            BufferDuration = TimeSpan.FromSeconds(10),
            DiscardOnBufferOverflow = true
        };
        _output = new WaveOutEvent { DesiredLatency = 100 };
        _output.Init(_playback);
        _output.Play();
    }

    public void StopPlayback()
    {
        _playback?.ClearBuffer();
        _output?.Dispose();
        _output = null;
        _playback = null;
    }

    public void Play(byte[] audio) => _playback?.AddSamples(audio, 0, audio.Length);

    private async Task SendAudioAsync()
    {
        try
        {
            await foreach (var audio in _capturedAudio.Reader.ReadAllAsync(_shutdown.Token))
            {
                try
                {
                    await session.SendInputAudioAsync(audio, _shutdown.Token);
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine($"Could not send audio: {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _input?.StopRecording();
        _input?.Dispose();
        _capturedAudio.Writer.TryComplete();
        _shutdown.Cancel();
        if (_sendTask is not null) await _sendTask;
        StopPlayback();
        _shutdown.Dispose();
    }
}
