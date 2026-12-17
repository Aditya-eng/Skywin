using System.Diagnostics;
using System.Globalization;
using Skywin.Actuation;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Perception;
using Skywin.Perception.Capture;
using Skywin.Perception.Windows;
using Skywin.Safety;
using Skywin.Voice;

namespace Skywin.Tasks;

/// <summary>
/// Runs the task suite in live mode: one Gemini Live session per task, the goal typed (or spoken
/// by a Windows voice into the live audio stream), success polled from the task window. Time is
/// measured from the end of the request to the moment the task's check passes.
/// </summary>
internal static class LiveBench
{
    public static async Task<int> RunAsync(UiThread ui, SafetyController safety, JsonlActionLog log, SkywinSettings settings, string? only, int runs, bool voice)
    {
        var key = ProviderFactory.GeminiKey(settings);
        if (key is null)
        {
            Console.WriteLine("No Gemini key: store one in Settings or set GEMINI_API_KEY.");
            return 3;
        }

        Console.WriteLine($"Mode: live {settings.LiveModel}, goal {(voice ? "spoken (Windows voice into the audio stream)" : "typed")}");
        Console.WriteLine("Esc Esc stops. Don't touch the mouse or keyboard while it runs.\n");
        Console.WriteLine($"{"task",-15} {"run",3} {"ok",-4} {"calls",5} {"actions",7} {"connect",8} {"to done",8}  note");

        var results = new List<(bool Ok, double Seconds)>();
        foreach (var name in BenchTask.Names.Where(n => only is null || n == only))
        {
            for (var run = 1; run <= runs; run++)
            {
                var task = ui.Invoke(() => BenchTask.Create(name));
                ui.Invoke(() => task.Form.Show());
                await Task.Delay(300);
                var hwnd = ui.Invoke(() => task.Form.Handle);
                await WindowControl.FocusAsync(hwnd, default);

                using var observer = new ScreenObserver();
                observer.TargetSelector = () => new WindowInfo(hwnd, ui.Invoke(() => task.Form.Text), "bench", Environment.ProcessId, ScreenCapture.WindowBounds(hwnd));
                var executor = new ActionExecutor(observer, safety, new DefaultRiskPolicy(settings), log, new ExecutorOptions
                {
                    IsBlockedPoint = (x, y) => WindowList.RootAt(x, y) != hwnd,
                })
                { MouseSpeed = MouseSpeed.Fast };

                using var audio = voice ? new SpokenRequest(task.Goal) : null;
                var host = new TranscriptHost();
                using var agent = new LiveAgent(observer, executor, log, host, new AppMemory(Path.Combine(Path.GetTempPath(), "skywin-bench-memory")), audio, new LiveOptions
                {
                    Model = settings.LiveModel,
                    ApiKey = key,
                    Fps = settings.LiveFps,
                });
                var heard = new System.Text.StringBuilder();
                agent.UserSaid += t => { lock (heard) { heard.Append(t); } };
                if (Environment.GetEnvironmentVariable("SKYWIN_LIVE_TRACE") == "1")
                {
                    var t0 = Stopwatch.StartNew();
                    agent.Trace += line => Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"      {t0.Elapsed.TotalSeconds,6:F2}  {(line.Length > 140 ? line[..140] : line)}"));
                }
                var clock = Stopwatch.StartNew();
                var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                agent.Status += s =>
                {
                    if (s.StartsWith("live", StringComparison.Ordinal))
                    {
                        connected.TrySetResult();
                    }
                };

                var id = safety.StartSession(task.Goal);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(safety.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(120));
                var running = agent.RunAsync(id, timeout.Token);

                string note = "ok";
                double connectS = 0, doneS = 0;
                var ok = false;
                try
                {
                    await connected.Task.WaitAsync(TimeSpan.FromSeconds(20), timeout.Token);
                    connectS = clock.Elapsed.TotalSeconds;
                    var asked = Stopwatch.StartNew();
                    if (audio is not null)
                    {
                        await audio.SpeakAsync(timeout.Token); // returns when the last word has been streamed
                    }
                    else
                    {
                        await agent.SendTextAsync("Please do this now: " + task.Goal, timeout.Token);
                    }

                    asked.Restart();
                    while (!(ok = ui.Invoke(task.Succeeded)) && asked.Elapsed < TimeSpan.FromSeconds(90) && !running.IsCompleted)
                    {
                        await Task.Delay(150, timeout.Token);
                    }

                    doneS = asked.Elapsed.TotalSeconds;
                    if (!ok)
                    {
                        note = running.IsCompleted ? "session ended: " + (await running).Reason : "timed out";
                    }
                }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
                {
                    note = running.IsCompleted ? (await running).Reason : "no connection";
                }

                var stoppedByUser = safety.State == SessionState.Stopped;
                await timeout.CancelAsync();
                var outcome = await running;
                safety.Stop("task finished");
                await Task.Delay(200);
                ui.Invoke(() => task.Form.Close());
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{name,-15} {run,3} {(ok ? "yes" : "NO"),-4} {outcome.ToolCalls,5} {outcome.Actions,7} {connectS,8:F2} {doneS,8:F2}  {note}"));
                if (!ok)
                {
                    lock (heard)
                    {
                        Console.WriteLine($"    heard: {heard}\n    said:  {host.Text.ToString().Replace('\n', ' ')}");
                    }
                }

                results.Add((ok, doneS));
                if (stoppedByUser && !ok)
                {
                    Console.WriteLine("Stopped (kill switch or human input).");
                    return 1;
                }

                await Task.Delay(1000); // stay under free-tier session rate limits
            }
        }

        var passed = results.Count(x => x.Ok);
        var times = results.Where(x => x.Ok).Select(x => x.Seconds).Order().ToList();
        var median = times.Count == 0 ? 0 : times[times.Count / 2];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"\n{passed}/{results.Count} succeeded; median {median:F2} s from request to done."));
        return passed == results.Count ? 0 : 2;
    }

    private sealed class TranscriptHost : IAgentHost
    {
        public System.Text.StringBuilder Text { get; } = new();

        public void ShowModelText(string delta)
        {
            lock (Text)
            {
                Text.Append(delta);
            }
        }

        public void Say(string text) => ShowModelText(text);

        public Task<string?> AskUserAsync(string question, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public void Annotate(Annotation annotation)
        {
        }

        public void ClearAnnotations()
        {
        }
    }

    /// <summary>Plays a Windows voice saying the goal into the live audio stream, then silence (no speakers, no mic).</summary>
    private sealed class SpokenRequest(string text) : ILiveAudio
    {
        private readonly float[] _speech = Speaker.Render(text);
        private readonly CancellationTokenSource _cts = new();
        private TaskCompletionSource? _speak;

        public event Action<float[]>? MicSamples;

        public TimeSpan PlaybackBuffered => TimeSpan.Zero;

        public void Start() => _ = Task.Run(StreamAsync);

        public Task SpeakAsync(CancellationToken ct)
        {
            _speak = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => _speak.TrySetCanceled());
            return _speak.Task;
        }

        public void Play(byte[] pcm24k)
        {
        }

        public void ClearPlayback()
        {
        }

        public void Dispose()
        {
            _cts.Cancel();
            _cts.Dispose();
        }

        private async Task StreamAsync()
        {
            var silence = new float[1600];
            var pos = 0;
            var tick = Stopwatch.StartNew();
            long sent = 0;
            while (!_cts.IsCancellationRequested)
            {
                float[] chunk;
                if (_speak is { Task.IsCompleted: false } speaking && pos < _speech.Length)
                {
                    chunk = _speech.AsSpan(pos, Math.Min(1600, _speech.Length - pos)).ToArray();
                    pos += chunk.Length;
                    if (pos >= _speech.Length)
                    {
                        speaking.TrySetResult();
                    }
                }
                else
                {
                    chunk = silence;
                }

                MicSamples?.Invoke(chunk);
                sent += 100;
                var wait = sent - tick.ElapsedMilliseconds; // real-time pacing
                if (wait > 0)
                {
                    try
                    {
                        await Task.Delay((int)wait, _cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }
    }
}
