using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData("unchanged")]
    [InlineData("changed_after_binding")]
    [InlineData("changed_before_binding")]
    [InlineData("missing")]
    public void FreshNativeDependenciesRemainPinnedThroughSettlement(string fault)
    {
        using var f = new Fixture();
        var support = f.Open();
        var marker = f.Mark(support);
        var original = f.Verify(support, marker, f.Transition());
        Directory.CreateDirectory(f.RepositoryPath);
        var dependency = Path.Combine(f.RepositoryPath, "fresh-compile.json");
        File.WriteAllText(dependency, "original");
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dependency))).ToLowerInvariant();
        var proof = original.Proof with { NativeSourceSha256 = new Dictionary<string, string> { [dependency] = hash } };
        var supply = typeof(CropTeacherSeedPurchaseSettlement).GetField("beforeSupply", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(original)!;
        var constructor = typeof(CropTeacherSeedPurchaseSettlement).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        if (fault == "changed_before_binding") File.WriteAllText(dependency, "changed");
        if (fault == "missing") File.Delete(dependency);
        CropTeacherSeedPurchaseSettlement Bind() => (CropTeacherSeedPurchaseSettlement)constructor.Invoke(
            [Id, "support.step.1", marker.Ledger!, supply, proof, f.After, Path.Combine(f.RepositoryPath, "bound-proof.json"), null]);
        if (fault is "changed_before_binding" or "missing")
        {
            Assert.Throws<TargetInvocationException>(() => Bind());
            return;
        }
        var bound = Bind();
        if (fault == "changed_after_binding")
        {
            File.WriteAllText(dependency, "changed");
            Assert.Throws<InvalidDataException>(() => bound.SettlementRequest);
        }
        else
        {
            Assert.NotNull(bound.SettlementRequest);
            bound.VerifySettlementReply(f.Settle(bound, marker));
        }
    }

    [Fact]
    public void ImmutableSeedProofDoesNotAcquireAnEmptyNativeDependencyProperty()
    {
        using var f = new Fixture();
        var support = f.Open();
        var proof = f.Verify(support, f.Mark(support), f.Transition()).Proof;
        Assert.Null(proof.NativeSourceSha256);
        Assert.DoesNotContain("native_source_sha256", JsonSerializer.Serialize(proof));
    }
}
