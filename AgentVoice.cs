#:package Azure.AI.VoiceLive@*
#:package Azure.Identity@*
#:package NAudio@*
#:package Microsoft.Extensions.Configuration@*
#:package Microsoft.Extensions.Configuration.Json@*

using System.Threading.Channels;
using Azure;
using Azure.AI.VoiceLive;
using Microsoft.Extensions.Configuration;
using NAudio.Wave;

var configuration = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", optional: true)
    .Build();

var endpoint = configuration["VoiceLive:AgentEndpoint"]
    ?? "https://ai-henrycanalesv-ai192839472197.services.ai.azure.com/api/projects/ai-henrycanalesv-ai1928-agents";
var apiKey = configuration["VoiceLive:ApiKey"]
    ?? throw new InvalidOperationException("VoiceLive:ApiKey must be configured in appsettings.json.");

const string model = "gpt-4o-mini";
const string voice = "en-US-Ava:DragonHDLatestNeural";
const string instructions = "Eres un asistente útil. Responde de forma natural, breve y conversacional.";

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var client = new VoiceLiveClient(new Uri(endpoint), new AzureKeyCredential(apiKey), new VoiceLiveClientOptions());
await using var session = await client.StartSessionAsync(model, cts.Token);

await session.ConfigureSessionAsync(new VoiceLiveSessionOptions
{
    Model = model,
    Instructions = instructions,
    Voice = new AzureStandardVoice(voice),
    InputAudioFormat = InputAudioFormat.Pcm16,
    OutputAudioFormat = OutputAudioFormat.Pcm16,
    InputAudioEchoCancellation = new AudioEchoCancellation(),
    TurnDetection = new ServerVadTurnDetection
    {
        Threshold = 0.5f,
        PrefixPadding = TimeSpan.FromMilliseconds(400),
        SilenceDuration = TimeSpan.FromMilliseconds(500)
    },
    Modalities = { InteractionModality.Text, InteractionModality.Audio }
}, cts.Token);

using var audio = new MicSpeaker(session, cts.Token);
audio.Start();

Console.WriteLine("🎤 Listo. Empieza a hablar (Ctrl+C para salir)...\n");

var responseActive = false;
try
{
    await foreach (var update in session.GetUpdatesAsync(cts.Token))
    {
        switch (update)
        {
            case SessionUpdateInputAudioBufferSpeechStarted:
                Console.WriteLine("🎤 Escuchando...");
                audio.StopPlayback();
                if (responseActive) await session.CancelResponseAsync(cts.Token);
                break;

            case SessionUpdateInputAudioBufferSpeechStopped:
                Console.WriteLine("🤔 Procesando...");
                audio.StartPlayback();
                break;

            case SessionUpdateResponseCreated:
                responseActive = true;
                break;

            case SessionUpdateResponseAudioDelta delta when delta.Delta is not null:
                audio.Enqueue(delta.Delta.ToArray());
                break;

            case SessionUpdateResponseDone:
                responseActive = false;
                Console.WriteLine("✅ Listo para lo siguiente...\n");
                break;

            case SessionUpdateError err:
                Console.WriteLine($"❌ Error: {err.Error?.Message}");
                break;
        }
    }
}
catch (OperationCanceledException)
{
    Console.WriteLine("\n👋 ¡Hasta luego!");
}

// ---- Captura y reproducción de audio con NAudio ----
sealed class MicSpeaker : IDisposable
{
    const int SampleRate = 24000, Channels = 1, Bits = 16;

    readonly VoiceLiveSession _session;
    readonly CancellationToken _ct;
    readonly Channel<byte[]> _outbound = Channel.CreateUnbounded<byte[]>();
    WaveInEvent? _mic;
    WaveOutEvent? _speaker;
    BufferedWaveProvider? _buffer;

    public MicSpeaker(VoiceLiveSession session, CancellationToken ct)
    {
        _session = session;
        _ct = ct;
    }

    public void Start()
    {
        _mic = new WaveInEvent { WaveFormat = new WaveFormat(SampleRate, Bits, Channels), BufferMilliseconds = 50 };
        _mic.DataAvailable += (_, e) =>
        {
            var chunk = new byte[e.BytesRecorded];
            Array.Copy(e.Buffer, chunk, e.BytesRecorded);
            _outbound.Writer.TryWrite(chunk);
        };
        _mic.StartRecording();
        _ = SendLoopAsync();
        StartPlayback();
    }

    async Task SendLoopAsync()
    {
        await foreach (var chunk in _outbound.Reader.ReadAllAsync(_ct))
        {
            try { await _session.SendInputAudioAsync(chunk, _ct); }
            catch (OperationCanceledException) { }
        }
    }

    public void StartPlayback()
    {
        if (_speaker is not null) return;
        _buffer = new BufferedWaveProvider(new WaveFormat(SampleRate, Bits, Channels))
        {
            BufferDuration = TimeSpan.FromSeconds(10),
            DiscardOnBufferOverflow = true
        };
        _speaker = new WaveOutEvent { DesiredLatency = 100 };
        _speaker.Init(_buffer);
        _speaker.Play();
    }

    public void StopPlayback()
    {
        _buffer?.ClearBuffer();
        _speaker?.Stop();
        _speaker?.Dispose();
        _speaker = null;
        _buffer = null;
    }

    public void Enqueue(byte[] pcm) => _buffer?.AddSamples(pcm, 0, pcm.Length);

    public void Dispose()
    {
        _mic?.StopRecording();
        _mic?.Dispose();
        StopPlayback();
        _outbound.Writer.TryComplete();
    }
}
