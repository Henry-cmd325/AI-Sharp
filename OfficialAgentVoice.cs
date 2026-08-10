#:package Azure.AI.VoiceLive@*
#:package Azure.Identity@*
#:package NAudio@*
#:package Microsoft.Extensions.Configuration@*
#:package Microsoft.Extensions.Configuration.Json@*
#:package Microsoft.Extensions.Logging@*
#:package Microsoft.Extensions.Logging.Console@*
#:package System.CommandLine@*

using System.CommandLine;
using System.Threading.Channels;
using Azure;
using Azure.AI.VoiceLive;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NAudio.Wave;

/// <summary>
/// DESCRIPTION:
///     This consolidated sample demonstrates the fundamental capabilities of the VoiceLive SDK by creating
///     a basic voice assistant that can engage in natural conversation with proper interruption
///     handling. This serves as the foundational example that showcases the core value
///     proposition of unified speech-to-speech interaction.
///
///     All necessary code has been consolidated into this single file for easy distribution and execution.
///
/// USAGE:
///     dotnet run
///
///     Provide an API key with --api-key, or configure VoiceLive:ApiKey in appsettings.json.
///     Configure VoiceLive:Endpoint in appsettings.json to override the endpoint default.
///
/// REQUIREMENTS:
///     - Azure.AI.VoiceLive
///     - Azure.Identity
///     - NAudio (for audio capture and playback)
///     - Microsoft.Extensions.Configuration
///     - System.CommandLine
///     - System.Threading.Channels
/// </summary>

var rootCommand = CreateRootCommand();
return await rootCommand.Parse(args).InvokeAsync();

RootCommand CreateRootCommand()
{
    var rootCommand = new RootCommand("Basic Voice Assistant using Azure VoiceLive SDK");

    var apiKeyOption = new Option<string?>("--api-key")
    {
        Description = "Azure VoiceLive API key. If not provided, the value in appsettings.json is used."
    };

    var endpointOption = new Option<string>("--endpoint")
    {
        DefaultValueFactory = _ => "wss://api.voicelive.com/v1",
        Description = "Azure VoiceLive endpoint"
    };

    var modelOption = new Option<string>("--model")
    {
        DefaultValueFactory = _ => "gpt-4o",
        Description = "VoiceLive model to use"
    };

    var voiceOption = new Option<string>("--voice")
    {
        DefaultValueFactory = _ => "en-US-AvaNeural",
        Description = "Voice to use for the assistant"
    };

    var instructionsOption = new Option<string>("--instructions")
    {
        DefaultValueFactory = _ => "You are a helpful AI assistant. Respond naturally and conversationally. Keep your responses concise but engaging.",
        Description = "System instructions for the AI assistant"
    };

    var useTokenCredentialOption = new Option<bool>("--use-token-credential")
    {
        Description = "Use the signed-in Azure CLI credential instead of an API key"
    };

    var verboseOption = new Option<bool>("--verbose")
    {
        Description = "Enable verbose logging"
    };

    rootCommand.Options.Add(apiKeyOption);
    rootCommand.Options.Add(endpointOption);
    rootCommand.Options.Add(modelOption);
    rootCommand.Options.Add(voiceOption);
    rootCommand.Options.Add(instructionsOption);
    rootCommand.Options.Add(useTokenCredentialOption);
    rootCommand.Options.Add(verboseOption);

    rootCommand.SetAction(async (parseResult, cancellationToken) =>
    {
        await RunVoiceAssistantAsync(
            parseResult.GetValue(apiKeyOption),
            parseResult.GetValue(endpointOption)!,
            parseResult.GetValue(modelOption)!,
            parseResult.GetValue(voiceOption)!,
            parseResult.GetValue(instructionsOption)!,
            parseResult.GetValue(useTokenCredentialOption),
            parseResult.GetValue(verboseOption));
    });

    return rootCommand;
}

async Task RunVoiceAssistantAsync(
    string? apiKey,
    string endpoint,
    string model,
    string voice,
    string instructions,
    bool useTokenCredential,
    bool verbose)
{
    var configuration = new ConfigurationBuilder()
        .AddJsonFile("appsettings.json", optional: true)
        .Build();

    apiKey ??= configuration["VoiceLive:ApiKey"];
    endpoint = configuration["VoiceLive:Endpoint"] ?? "https://ai-henrycanalesv-ai192839472197.services.ai.azure.com/";
    model = configuration["VoiceLive:Model"] ?? model;
    voice = configuration["VoiceLive:Voice"] ?? voice;
    instructions = configuration["VoiceLive:Instructions"] ?? instructions;

    using var loggerFactory = LoggerFactory.Create(builder =>
    {
        builder.AddConsole();
        if (verbose)
            builder.SetMinimumLevel(LogLevel.Debug);
        else
            builder.SetMinimumLevel(LogLevel.Information);
    });

    var logger = loggerFactory.CreateLogger("OfficialAgentVoice");

    if (string.IsNullOrEmpty(apiKey) && !useTokenCredential)
    {
        Console.WriteLine("Error: No authentication provided");
        Console.WriteLine("Please provide an API key using --api-key or configure VoiceLive:ApiKey in appsettings.json,");
        Console.WriteLine("or use --use-token-credential for Azure authentication.");
        return;
    }

    if (!CheckAudioSystem(logger))
        return;

    try
    {
        VoiceLiveClient client;
        if (useTokenCredential)
        {
            var tokenCredential = new AzureCliCredential();
            client = new VoiceLiveClient(new Uri(endpoint), tokenCredential, new VoiceLiveClientOptions());
            logger.LogInformation("Using Azure CLI credential");
        }
        else
        {
            var keyCredential = new AzureKeyCredential(apiKey!);
            client = new VoiceLiveClient(new Uri(endpoint), keyCredential, new VoiceLiveClientOptions());
            logger.LogInformation("Using API key credential");
        }

        using var assistant = new BasicVoiceAssistant(
            client,
            model,
            voice,
            instructions,
            loggerFactory);

        using var cancellationTokenSource = new CancellationTokenSource();
        Console.CancelKeyPress += (sender, e) =>
        {
            e.Cancel = true;
            logger.LogInformation("Received shutdown signal");
            cancellationTokenSource.Cancel();
        };

        await assistant.StartAsync(cancellationTokenSource.Token);
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine("\nVoice assistant shut down. Goodbye!");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Fatal error");
        Console.WriteLine($"Error: {ex.Message}");
    }
}

bool CheckAudioSystem(ILogger logger)
{
    try
    {
        using (var waveIn = new WaveInEvent
        {
            WaveFormat = new WaveFormat(24000, 16, 1),
            BufferMilliseconds = 50
        })
        {
            waveIn.DataAvailable += (_, __) => { };
            waveIn.StartRecording();
            waveIn.StopRecording();
        }

        var buffer = new BufferedWaveProvider(new WaveFormat(24000, 16, 1))
        {
            BufferDuration = TimeSpan.FromMilliseconds(200)
        };

        using (var waveOut = new WaveOutEvent { DesiredLatency = 100 })
        {
            waveOut.Init(buffer);
            waveOut.Play();
            waveOut.Stop();
        }

        logger.LogInformation("Audio system check passed (default input/output initialized).");
        return true;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Audio system check failed: {ex.Message}");
        return false;
    }
}

/// <summary>
/// Basic voice assistant implementing the VoiceLive SDK patterns.
/// </summary>
public class BasicVoiceAssistant : IDisposable
{
    private readonly VoiceLiveClient _client;
    private readonly string _model;
    private readonly string _voice;
    private readonly string _instructions;
    private readonly ILogger<BasicVoiceAssistant> _logger;
    private readonly ILoggerFactory _loggerFactory;

    private VoiceLiveSession? _session;
    private AudioProcessor? _audioProcessor;
    private bool _disposed;
    private bool _responseActive;
    private bool _canCancelResponse;

    public BasicVoiceAssistant(
        VoiceLiveClient client,
        string model,
        string voice,
        string instructions,
        ILoggerFactory loggerFactory)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _voice = voice ?? throw new ArgumentNullException(nameof(voice));
        _instructions = instructions ?? throw new ArgumentNullException(nameof(instructions));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _logger = loggerFactory.CreateLogger<BasicVoiceAssistant>();
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation("Connecting to VoiceLive API with model {Model}", _model);

            _session = await _client.StartSessionAsync(_model, cancellationToken);

            _audioProcessor = new AudioProcessor(_session, _loggerFactory.CreateLogger<AudioProcessor>());

            await SetupSessionAsync(cancellationToken);

            await _audioProcessor.StartPlaybackAsync();
            await _audioProcessor.StartCaptureAsync();

            _logger.LogInformation("Voice assistant ready! Start speaking...");
            Console.WriteLine();
            Console.WriteLine("=" + new string('=', 59));
            Console.WriteLine("VOICE ASSISTANT READY");
            Console.WriteLine("Start speaking to begin conversation");
            Console.WriteLine("Press Ctrl+C to exit");
            Console.WriteLine("=" + new string('=', 59));
            Console.WriteLine();

            await ProcessEventsAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Received cancellation signal, shutting down...");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Connection error");
            throw;
        }
        finally
        {
            if (_audioProcessor != null)
                await _audioProcessor.CleanupAsync();
        }
    }

    private async Task SetupSessionAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Setting up voice conversation session...");

        var azureVoice = new AzureStandardVoice(_voice);

        var turnDetectionConfig = new ServerVadTurnDetection
        {
            Threshold = 0.5f,
            PrefixPadding = TimeSpan.FromMilliseconds(300),
            SilenceDuration = TimeSpan.FromMilliseconds(500)
        };

        var sessionOptions = new VoiceLiveSessionOptions
        {
            InputAudioEchoCancellation = new AudioEchoCancellation(),
            Model = _model,
            Instructions = _instructions,
            Voice = azureVoice,
            InputAudioFormat = InputAudioFormat.Pcm16,
            OutputAudioFormat = OutputAudioFormat.Pcm16,
            TurnDetection = turnDetectionConfig
        };

        sessionOptions.Modalities.Clear();
        sessionOptions.Modalities.Add(InteractionModality.Text);
        sessionOptions.Modalities.Add(InteractionModality.Audio);

        await _session!.ConfigureSessionAsync(sessionOptions, cancellationToken);

        _logger.LogInformation("Session configuration sent");
    }

    private async Task ProcessEventsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (SessionUpdate serverEvent in _session!.GetUpdatesAsync(cancellationToken))
            {
                await HandleSessionUpdateAsync(serverEvent, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Event processing cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing events");
            throw;
        }
    }

    private async Task HandleSessionUpdateAsync(SessionUpdate serverEvent, CancellationToken cancellationToken)
    {
        _logger.LogDebug("Received event: {EventType}", serverEvent.GetType().Name);

        switch (serverEvent)
        {
            case SessionUpdateSessionCreated sessionCreated:
                await HandleSessionCreatedAsync(sessionCreated, cancellationToken);
                break;

            case SessionUpdateSessionUpdated sessionUpdated:
                _logger.LogInformation("Session updated successfully");
                if (_audioProcessor != null)
                    await _audioProcessor.StartCaptureAsync();
                break;

            case SessionUpdateInputAudioBufferSpeechStarted speechStarted:
                _logger.LogInformation("User started speaking - stopping playback");
                Console.WriteLine("Listening...");

                if (_audioProcessor != null)
                    await _audioProcessor.StopPlaybackAsync();

                if (_responseActive && _canCancelResponse)
                {
                    try
                    {
                        await _session!.CancelResponseAsync(cancellationToken);
                        _logger.LogInformation("Active response cancelled due to user barge-in");
                    }
                    catch (Exception ex)
                    {
                        if (ex.Message.Contains("no active response", StringComparison.OrdinalIgnoreCase))
                            _logger.LogDebug("Cancellation benign: response already completed");
                        else
                            _logger.LogWarning(ex, "Response cancellation failed during barge-in");
                    }

                    try
                    {
                        await _session!.ClearStreamingAudioAsync(cancellationToken);
                        _logger.LogInformation("Cleared streaming audio after cancellation");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "ClearStreamingAudio call failed (may not be supported in all scenarios)");
                    }
                }
                else
                {
                    _logger.LogDebug("No active/cancellable response during barge-in; skipping cancellation");
                }
                break;

            case SessionUpdateInputAudioBufferSpeechStopped speechStopped:
                _logger.LogInformation("User stopped speaking");
                Console.WriteLine("Processing...");

                if (_audioProcessor != null)
                    await _audioProcessor.StartPlaybackAsync();
                break;

            case SessionUpdateResponseCreated responseCreated:
                _logger.LogInformation("Assistant response created");
                _responseActive = true;
                _canCancelResponse = true;
                break;

            case SessionUpdateResponseAudioDelta audioDelta:
                _logger.LogDebug("Received audio delta");

                if (audioDelta.Delta != null && _audioProcessor != null)
                {
                    byte[] audioData = audioDelta.Delta.ToArray();
                    await _audioProcessor.QueueAudioAsync(audioData);
                }
                break;

            case SessionUpdateResponseAudioDone audioDone:
                _logger.LogInformation("Assistant finished speaking");
                Console.WriteLine("Ready for next input...");
                break;

            case SessionUpdateResponseDone responseDone:
                _logger.LogInformation("Response complete");
                _responseActive = false;
                _canCancelResponse = false;
                break;

            case SessionUpdateError errorEvent:
                _logger.LogError("VoiceLive error: {ErrorMessage}", errorEvent.Error?.Message);
                Console.WriteLine($"Error: {errorEvent.Error?.Message}");
                _responseActive = false;
                _canCancelResponse = false;
                break;

            default:
                _logger.LogDebug("Unhandled event type: {EventType}", serverEvent.GetType().Name);
                break;
        }
    }

    private async Task HandleSessionCreatedAsync(SessionUpdateSessionCreated sessionCreated, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Session ready: {SessionId}", sessionCreated.Session?.Id);

        if (_audioProcessor != null)
            await _audioProcessor.StartCaptureAsync();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _audioProcessor?.Dispose();
        _session?.Dispose();
        _disposed = true;
    }
}

/// <summary>
/// Handles real-time audio capture and playback for the voice assistant.
/// </summary>
public class AudioProcessor : IDisposable
{
    private readonly VoiceLiveSession _session;
    private readonly ILogger<AudioProcessor> _logger;

    private const int SampleRate = 24000;
    private const int Channels = 1;
    private const int BitsPerSample = 16;

    private WaveInEvent? _waveIn;
    private WaveOutEvent? _waveOut;
    private BufferedWaveProvider? _playbackBuffer;

    private bool _isCapturing;
    private bool _isPlaying;

    private readonly Channel<byte[]> _audioSendChannel;
    private readonly Channel<byte[]> _audioPlaybackChannel;
    private readonly ChannelWriter<byte[]> _audioSendWriter;
    private readonly ChannelReader<byte[]> _audioSendReader;
    private readonly ChannelWriter<byte[]> _audioPlaybackWriter;
    private readonly ChannelReader<byte[]> _audioPlaybackReader;

    private Task? _audioSendTask;
    private Task? _audioPlaybackTask;
    private readonly CancellationTokenSource _cancellationTokenSource;
    private CancellationTokenSource _playbackCancellationTokenSource;

    public AudioProcessor(VoiceLiveSession session, ILogger<AudioProcessor> logger)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _audioSendChannel = Channel.CreateUnbounded<byte[]>();
        _audioSendWriter = _audioSendChannel.Writer;
        _audioSendReader = _audioSendChannel.Reader;

        _audioPlaybackChannel = Channel.CreateUnbounded<byte[]>();
        _audioPlaybackWriter = _audioPlaybackChannel.Writer;
        _audioPlaybackReader = _audioPlaybackChannel.Reader;

        _cancellationTokenSource = new CancellationTokenSource();
        _playbackCancellationTokenSource = new CancellationTokenSource();

        _logger.LogInformation("AudioProcessor initialized with {SampleRate}Hz PCM16 mono audio", SampleRate);
    }

    public Task StartCaptureAsync()
    {
        if (_isCapturing)
            return Task.CompletedTask;

        _isCapturing = true;

        try
        {
            _waveIn = new WaveInEvent
            {
                WaveFormat = new WaveFormat(SampleRate, BitsPerSample, Channels),
                BufferMilliseconds = 50
            };

            _waveIn.DataAvailable += OnAudioDataAvailable;
            _waveIn.RecordingStopped += OnRecordingStopped;

            _waveIn.DeviceNumber = 0;

            _waveIn.StartRecording();

            _audioSendTask = ProcessAudioSendAsync(_cancellationTokenSource.Token);

            _logger.LogInformation("Started audio capture");
            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start audio capture");
            _isCapturing = false;
            throw;
        }
    }

    public async Task StopCaptureAsync()
    {
        if (!_isCapturing)
            return;

        _isCapturing = false;

        if (_waveIn != null)
        {
            _waveIn.StopRecording();
            _waveIn.DataAvailable -= OnAudioDataAvailable;
            _waveIn.RecordingStopped -= OnRecordingStopped;
            _waveIn.Dispose();
            _waveIn = null;
        }

        _audioSendWriter.TryComplete();
        if (_audioSendTask != null)
        {
            await _audioSendTask;
            _audioSendTask = null;
        }

        _logger.LogInformation("Stopped audio capture");
    }

    public Task StartPlaybackAsync()
    {
        if (_isPlaying)
            return Task.CompletedTask;

        _isPlaying = true;

        try
        {
            _waveOut = new WaveOutEvent
            {
                DesiredLatency = 100
            };

            _playbackBuffer = new BufferedWaveProvider(new WaveFormat(SampleRate, BitsPerSample, Channels))
            {
                BufferDuration = TimeSpan.FromSeconds(10),
                DiscardOnBufferOverflow = true
            };

            _waveOut.Init(_playbackBuffer);
            _waveOut.Play();

            _playbackCancellationTokenSource = new CancellationTokenSource();

            _audioPlaybackTask = ProcessAudioPlaybackAsync();

            _logger.LogInformation("Audio playback system ready");
            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize audio playback");
            _isPlaying = false;
            throw;
        }
    }

    public async Task StopPlaybackAsync()
    {
        if (!_isPlaying)
            return;

        _isPlaying = false;

        while (_audioPlaybackReader.TryRead(out _)) { }

        if (_playbackBuffer != null)
            _playbackBuffer.ClearBuffer();

        if (_waveOut != null)
        {
            _waveOut.Stop();
            _waveOut.Dispose();
            _waveOut = null;
        }

        _playbackBuffer = null;

        _playbackCancellationTokenSource.Cancel();

        if (_audioPlaybackTask != null)
        {
            await _audioPlaybackTask;
            _audioPlaybackTask = null;
        }

        _logger.LogInformation("Stopped audio playback");
    }

    public async Task QueueAudioAsync(byte[] audioData)
    {
        if (_isPlaying && audioData.Length > 0)
            await _audioPlaybackWriter.WriteAsync(audioData);
    }

    private void OnAudioDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_isCapturing && e.BytesRecorded > 0)
        {
            byte[] audioData = new byte[e.BytesRecorded];
            Array.Copy(e.Buffer, 0, audioData, 0, e.BytesRecorded);

            if (!_audioSendWriter.TryWrite(audioData))
                _logger.LogWarning("Failed to queue audio data for sending - channel may be full");
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null)
            _logger.LogError(e.Exception, "Audio recording stopped due to error");
    }

    private async Task ProcessAudioSendAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (byte[] audioData in _audioSendReader.ReadAllAsync(cancellationToken))
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                try
                {
                    await _session.SendInputAudioAsync(audioData, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error sending audio data to VoiceLive");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in audio send processing");
        }
    }

    private async Task ProcessAudioPlaybackAsync()
    {
        try
        {
            using var combinedTokenSource = CancellationTokenSource.CreateLinkedTokenSource(
                _playbackCancellationTokenSource.Token, _cancellationTokenSource.Token);
            var cancellationToken = combinedTokenSource.Token;

            await foreach (byte[] audioData in _audioPlaybackReader.ReadAllAsync(cancellationToken))
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                try
                {
                    if (_playbackBuffer != null && _isPlaying)
                        _playbackBuffer.AddSamples(audioData, 0, audioData.Length);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in audio playback");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in audio playback processing");
        }
    }

    public async Task CleanupAsync()
    {
        await StopCaptureAsync();
        await StopPlaybackAsync();

        _cancellationTokenSource.Cancel();

        var tasks = new List<Task>();
        if (_audioSendTask != null)
            tasks.Add(_audioSendTask);
        if (_audioPlaybackTask != null)
            tasks.Add(_audioPlaybackTask);

        if (tasks.Count > 0)
            await Task.WhenAll(tasks);

        _logger.LogInformation("Audio processor cleaned up");
    }

    public void Dispose()
    {
        CleanupAsync().Wait();
        _cancellationTokenSource.Dispose();
    }
}
