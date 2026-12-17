using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner.Tests;

public class PostmanExecutionContextTests
{
    [Fact]
    public void ResolveVariables_UsesScopePrecedenceAndExpandsNestedAndRepeatedReferences()
    {
        var environment = new PostmanEnvironment();
        environment.SetVariable("name", "environment");
        environment.SetVariable("nested", "hello {{name}}");
        var context = new PostmanExecutionContext(environment,
            [new PostmanVariable { Key = "name", Value = "collection" }],
            [new PostmanVariable { Key = "name", Value = "global" }]);
        context.IterationData["name"] = "iteration";
        context.Variables.Add(new PostmanVariable { Key = "name", Value = "local" });

        Assert.Equal("hello local / local", context.ResolveVariables("{{nested}} / {{name}}"));
        context.Variables.Clear();
        Assert.Equal("hello iteration", context.ResolveVariables("{{nested}}"));
    }

    [Fact]
    public void ResolveVariables_ThrowsForUndefinedAndCyclicVariables()
    {
        var context = new PostmanExecutionContext();
        context.Variables.Add(new PostmanVariable { Key = "a", Value = "{{b}}" });
        context.Variables.Add(new PostmanVariable { Key = "b", Value = "{{a}}" });

        var missing = Assert.Throws<InvalidOperationException>(() => context.ResolveVariables("{{missing}}"));
        Assert.Equal("Postman variable 'missing' is not defined.", missing.Message);
        var cycle = Assert.Throws<InvalidOperationException>(() => context.ResolveVariables("{{a}}"));
        Assert.Equal("Cyclic Postman variable reference 'a'.", cycle.Message);
        Assert.Equal("unchanged", context.ResolveVariables("unchanged"));
    }

    [Fact]
    public void ResolveVariables_EnforcesMaximumExpansionDepth()
    {
        var context = new PostmanExecutionContext();
        for (var i = 0; i < PostmanRunSettings.MaxDepth; i++)
        {
            context.Variables.Add(new PostmanVariable { Key = $"v{i}", Value = i == PostmanRunSettings.MaxDepth - 1 ? "done" : $"{{{{v{i + 1}}}}}" });
        }

        Assert.Equal("done", context.ResolveVariables("{{v0}}"));
        context.Variables.Add(new PostmanVariable { Key = "start", Value = "{{v0}}" });
        var error = Assert.Throws<InvalidOperationException>(() => context.ResolveVariables("{{start}}"));
        Assert.Equal("Postman variable expansion exceeded the maximum depth.", error.Message);
    }

    [Fact]
    public void ResolveVariables_SupportsDynamicVariables()
    {
        var context = new PostmanExecutionContext();
        Assert.True(Guid.TryParse(context.ResolveVariables("{{$guid}}"), out _));
        Assert.True(Guid.TryParse(context.ResolveVariables("{{$randomUUID}}"), out _));
        Assert.True(long.TryParse(context.ResolveVariables("{{$timestamp}}"), out var timestamp));
        Assert.InRange(timestamp, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 10, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 10);
        Assert.True(DateTime.TryParse(context.ResolveVariables("{{$isoTimestamp}}"), out _));
        Assert.True(int.TryParse(context.ResolveVariables("{{$randomInt}}"), out var random));
        Assert.InRange(random, 0, 1000);
    }
}
