using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed class NativeWireOptionalParameterTests
{
    [Theory]
    [InlineData("artifact_spots_dug_before")]
    [InlineData("defense_book_mail_before")]
    public void OriginalMapperNullableEmptyPlaceholderIsNotAChangedWireValue(string name)
    {
        var (wire, command) = Fixture(name, "");
        Assert.Null(wire[name]);
        Verify(wire, command);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("zero")]
    [InlineData("nonempty")]
    [InlineData("nonnullable")]
    [InlineData("string-null")]
    [InlineData("conflict")]
    public void EmptyPlaceholderCompatibilityNeverAcceptsMissingOrDifferentValue(string change)
    {
        var (wire, command) = Fixture("artifact_spots_dug_before", "");
        switch (change)
        {
            case "missing": wire.Remove("artifact_spots_dug_before"); break;
            case "zero": wire["artifact_spots_dug_before"] = 0; break;
            case "nonempty": command.Parameters[0].Value = "0"; break;
            case "nonnullable": command.Parameters[0].Name = "max_crops"; wire["max_crops"] = null; break;
            case "string-null": command.Parameters[0].Name = "required_tool_kind"; wire["required_tool_kind"] = null; break;
            case "conflict": command.Parameters = [command.Parameters[0], new() { Name = "artifact_spots_dug_before", Value = "0" }]; break;
        }
        var error = Assert.Throws<TargetInvocationException>(() => Verify(wire, command));
        Assert.IsType<InvalidDataException>(error.InnerException);
    }

    [Fact]
    public void ExistingExplicitNullableZeroKeepsItsExactWireMeaning()
    {
        var (wire, command) = Fixture("artifact_spots_dug_before", "0");
        Assert.Equal(0, wire["artifact_spots_dug_before"]!.GetValue<int>());
        Verify(wire, command);
    }

    [Theory]
    [InlineData("expected_dialogue_key", "expected_dialogue_key", "Marnie")]
    [InlineData("dialogue_response_key", "dialogue_response_key", "Supplies")]
    [InlineData("expected_shop_id", "expected_shop_id", "AnimalShop")]
    [InlineData("expected_mine_level_after", "expected_mine_level_after", "0")]
    [InlineData("expected_bomb_object_hits", "expected_bomb_object_hits", "2")]
    [InlineData("bomb_qualified_item_id", "bomb_qualified_item_id", "(O)287")]
    [InlineData("route_wait_until_time", "wait_until_time", "930")]
    [InlineData("route_wait_max_slices", "wait_max_slices", "3")]
    public void WireProjectionAndReplayCheckTheSameFieldIndependently(string queueName, string field, string value)
    {
        var (wire, command) = Fixture(queueName, value);
        Assert.Equal(field, TrainingExecutionParameterBindings.Resolve(queueName)!.Name);
        Assert.Equal(value, wire[field]!.ToString());
        Verify(wire, command);
        wire[field] = "wrong";
        var error = Assert.Throws<TargetInvocationException>(() => Verify(wire, command));
        Assert.IsType<InvalidDataException>(error.InnerException);
    }

    private static (JsonObject Wire, NormalizedCommand Command) Fixture(string name, string value)
    {
        var command = new NormalizedCommand { Parameters = [new() { Name = name, Value = value }] };
        var item = new JsonObject { ["queue_item_id"] = "clear-item", ["option_id"] = "executor.clear_obstacle",
            ["normalized_command"] = JsonSerializer.SerializeToNode(command) };
        var request = (TrainingExecutionRequest)typeof(LiveTrainingOptions).Assembly.GetType("Program")!
            .GetMethod("BuildExecutionRequest", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null,
                new object[] { new LiveTrainingOptions(), item, new string('a', 64), "original-queue", "executor.clear_obstacle" })!;
        return (JsonSerializer.SerializeToNode(request)!.AsObject(), command);
    }

    private static void Verify(JsonObject wire, NormalizedCommand command) =>
        typeof(NativeExecutionFrameReader)
            .GetMethod("ValidateWireParameters", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object[] { JsonSerializer.SerializeToElement(wire), command });
}
