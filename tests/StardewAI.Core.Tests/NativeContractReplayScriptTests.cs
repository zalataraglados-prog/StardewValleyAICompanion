using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Core.Tests;

public sealed class NativeContractReplayScriptTests
{
    [Theory]
    [InlineData("missing", "input_error")]
    [InlineData("hash", "input_error")]
    [InlineData("reported-success", "rejected")]
    [InlineData("reported-success-frame", "rejected")]
    public async Task MissingOrMalformedCapturesCannotBecomePassingReplays(string fault, string expectedStatus)
    {
        var fixture = Create(fault);
        var before = File.ReadAllText(fixture.Manifest);
        var result = await Run(fixture);
        Assert.Equal(2, result.ExitCode);
        using var report = JsonDocument.Parse(File.ReadAllText(fixture.Output));
        var root = report.RootElement;
        Assert.False(root.GetProperty("game_started").GetBoolean());
        Assert.False(root.GetProperty("formal_training_authorized").GetBoolean());
        Assert.Equal(1, root.GetProperty("summary").GetProperty("unexpected_findings").GetInt32());
        Assert.Equal(expectedStatus, root.GetProperty("cases")[0].GetProperty("status").GetString());
        Assert.Equal(before, File.ReadAllText(fixture.Manifest));
    }

    [Fact]
    public async Task ExistingOutputIsNeverOverwritten()
    {
        var fixture = Create("reported-success");
        File.WriteAllText(fixture.Output, "retained-report");
        var result = await Run(fixture);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal("retained-report", File.ReadAllText(fixture.Output));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpectedRejectionCannotHideADifferentConsumerFailure(bool sameReason)
    {
        var source = Create("reported-success");
        var baseline = await Run(source);
        Assert.Equal(2, baseline.ExitCode);
        using var first = JsonDocument.Parse(File.ReadAllText(source.Output));
        var reason = first.RootElement.GetProperty("cases")[0].GetProperty("first_rejection").GetString();
        Assert.False(string.IsNullOrWhiteSpace(reason));
        var manifest = JsonNode.Parse(File.ReadAllText(source.Manifest))!;
        var item = manifest["cases"]![0]!;
        item["expected"] = "rejected";
        item["expected_rejection"] = sameReason ? reason : "a different known rejection";
        var directory = Path.GetDirectoryName(source.Manifest)!;
        var negative = new Files(Path.Combine(directory, "negative-manifest.json"), Path.Combine(directory, "negative-report.json"));
        File.WriteAllText(negative.Manifest, manifest.ToJsonString());
        var result = await Run(negative);
        Assert.Equal(sameReason ? 0 : 2, result.ExitCode);
        using var report = JsonDocument.Parse(File.ReadAllText(negative.Output));
        Assert.Equal(sameReason, report.RootElement.GetProperty("cases")[0].GetProperty("matches_expected").GetBoolean());
        Assert.Equal(sameReason ? 0 : 1, report.RootElement.GetProperty("summary").GetProperty("unexpected_findings").GetInt32());
    }

    private sealed record Files(string Manifest, string Output);

    private static Files Create(string fault)
    {
        var directory = Path.Combine(Path.GetTempPath(), "stardewai-native-contract-replay", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var inputs = new Dictionary<string, object>();
        foreach (var role in new[] { "queue", "before", "receipt", "after" })
        {
            var path = Path.Combine(directory, role + ".json");
            var payload = role == "receipt"
                ? """{"schema_version":"queue_execution_receipt.v1","status":"applied","selected_candidate_id":"declared"}"""
                : "{}";
            if (fault != "missing" || role != "before") File.WriteAllText(path, payload, new UTF8Encoding(false));
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
            if (fault == "hash" && role == "queue") hash = new string('a', 64);
            inputs[role] = new { path, sha256 = hash };
        }
        var manifest = Path.Combine(directory, "manifest.json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new
        {
            schema_version = "native_contract_replay.v1",
            cases = new[] { new { case_id = "declared-negative", run_id = "declared", executor = "product",
                scope = fault == "reported-success-frame" ? "product_frame" : "queue", expected = "accepted", inputs } }
        }));
        return new(manifest, Path.Combine(directory, "report.json"));
    }

    private static async Task<(int ExitCode, string Output)> Run(Files files)
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "StardewValleyAICompanion.sln")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-File",
                     Path.Combine(repository!.FullName, "scripts", "Test-NativeContractReplay.ps1"),
                     "-ManifestPath", files.Manifest, "-OutputPath", files.Output,
                     "-BinaryRoot", Path.GetDirectoryName(typeof(CropTeacherSiteClearance).Assembly.Location)! })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
        catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
        var output = await stdout + await stderr;
        Assert.True(File.Exists(files.Output), output);
        return (process.ExitCode, output);
    }
}
