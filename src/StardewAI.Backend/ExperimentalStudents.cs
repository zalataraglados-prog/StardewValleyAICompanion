using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StardewAI.Core.Training;

// The host owns the executable allowlist. HTTP callers can only select a registered id.
public sealed class ExperimentalStudents : IDisposable
{
    public sealed record Profile(string Id, string Version, string Executable, string[] Arguments, int TimeoutSeconds);
    private sealed record Score([property: JsonRequired] int Index, [property: JsonRequired] double Value);
    private sealed record Reply(string Request, string Engine, string Version, Score[]? Scores, string? Error = null);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly Dictionary<string, Profile> profiles = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string? configurationError;
    private Process? worker;
    private volatile string? loaded;

    public ExperimentalStudents(IConfiguration configuration)
    {
        var path = configuration["ExperimentalStudents:Registry"];
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            LoadProfiles(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidDataException or JsonException)
        {
            profiles.Clear();
            configurationError = "Experimental registry is missing or invalid.";
        }
    }

    private void LoadProfiles(string path)
    {
        foreach (var profile in JsonSerializer.Deserialize<Profile[]>(File.ReadAllBytes(path), Json)
            ?? throw new InvalidDataException("Invalid experimental student registry."))
        {
            if (profile is null || string.IsNullOrWhiteSpace(profile.Id) || profile.Id == "default" ||
                string.IsNullOrWhiteSpace(profile.Version) || !Path.IsPathFullyQualified(profile.Executable) ||
                !File.Exists(profile.Executable) || profile.Arguments is null || profile.TimeoutSeconds is < 1 or > 300 ||
                !profiles.TryAdd(profile.Id, profile))
                throw new InvalidDataException("Invalid experimental student profile.");
        }
    }

    public object Catalog() => new
    {
        default_id = "default",
        error = configurationError,
        loaded,
        engines = profiles.Values.Select(p => new { p.Id, p.Version }).ToArray()
    };

    public string? Source(string id) =>
        profiles.TryGetValue(id, out var p) ? $"experimental/{id}/{p.Version}" : null;

    public async Task<double[]> ScoreAsync(string id, string goal, StudentAction[] actions, CancellationToken token)
    {
        if (!profiles.TryGetValue(id, out var p) || actions.Length is < 1 or > 1024)
            throw new ArgumentException("Unknown student or invalid candidate count.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(p.TimeoutSeconds));
        var ct = deadline.Token;
        await gate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (loaded != id || worker is null || worker.HasExited)
            {
                Stop(graceful: true);
                var start = new ProcessStartInfo(p.Executable)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true,
                    StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
                };
                // A local scorer needs no cloud access credentials.
                foreach (var key in start.Environment.Keys.ToArray())
                    if (key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("SECRET", StringComparison.OrdinalIgnoreCase) ||
                        key.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase))
                        start.Environment.Remove(key);
                foreach (var arg in p.Arguments)
                    start.ArgumentList.Add(arg);
                worker = Process.Start(start) ?? throw new IOException("Cannot start student.");
                loaded = id;
            }

            // A blocked Windows pipe may not observe ReadAsync cancellation by itself.
            var active = worker;
            using var watchdog = ct.Register(() =>
            {
                try { active.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { } // already exited
                catch (System.ComponentModel.Win32Exception) { } // Stop retries under the gate
            });
            var request = Guid.NewGuid().ToString("N");
            var line = JsonSerializer.Serialize(new { request, engine = id, p.Version, goal, actions }, Json);
            await worker.StandardInput.WriteLineAsync(line.AsMemory(), ct);
            await worker.StandardInput.FlushAsync(ct);
            var reply = JsonSerializer.Deserialize<Reply>(await ReadReply(worker.StandardOutput, ct), Json);
            if (reply is null || reply.Request != request || reply.Engine != id || reply.Version != p.Version)
                throw new InvalidDataException("Unbound student reply.");
            if (reply.Error == "unsupported" && reply.Scores is null)
                throw new NotSupportedException("Student does not cover this goal or action set.");
            if (reply.Error != null || reply.Scores is null || reply.Scores.Length != actions.Length)
                throw new InvalidDataException("Incomplete student reply.");
            var scores = new double[actions.Length];
            var seen = new bool[actions.Length];
            foreach (var row in reply.Scores)
            {
                if (row is null || (uint)row.Index >= seen.Length || seen[row.Index] || !double.IsFinite(row.Value))
                    throw new InvalidDataException("Invalid score or index.");
                seen[row.Index] = true;
                scores[row.Index] = row.Value;
            }
            ct.ThrowIfCancellationRequested();
            return scores;
        }
        catch (Exception ex) when (ex is not NotSupportedException)
        {
            Stop();
            ct.ThrowIfCancellationRequested();
            throw;
        }
        finally { gate.Release(); }
    }

    private static async Task<string> ReadReply(StreamReader output, CancellationToken token)
    {
        var buffer = new char[65536];
        for (var offset = 0; offset < buffer.Length;)
        {
            var n = await output.ReadAsync(buffer.AsMemory(offset), token);
            if (n == 0)
                throw new EndOfStreamException();
            var end = Array.IndexOf(buffer, '\n', offset, n);
            if (end >= 0)
            {
                if (end != offset + n - 1)
                    throw new InvalidDataException("Extra student output.");
                return new string(buffer, 0, end);
            }
            offset += n;
        }
        throw new InvalidDataException("Student response too large.");
    }

    public async Task ReleaseAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try { Stop(graceful: true); }
        finally { gate.Release(); }
    }

    private void Stop(bool graceful = false)
    {
        if (worker is null)
            return;
        loaded = null;
        // On Windows the venv launcher can exit ahead of its GPU child on a forced kill.
        // EOF lets an idle worker free its context before the launcher returns.
        if (graceful && !worker.HasExited)
        {
            try { worker.StandardInput.Close(); }
            catch (IOException) { }
            worker.WaitForExit(3000);
        }
        if (!worker.HasExited)
        {
            worker.Kill(entireProcessTree: true);
            if (!worker.WaitForExit(5000))
                throw new IOException("Previous worker is still running.");
        }
        worker.Dispose();
        worker = null;
    }

    public void Dispose() => ReleaseAsync(CancellationToken.None).GetAwaiter().GetResult();
}
