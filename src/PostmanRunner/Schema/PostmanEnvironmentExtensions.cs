namespace PostmanRunner.Schema;

public static class PostmanEnvironmentExtensions
{
    public static void SetVariable(this PostmanEnvironment environment, string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        environment.Variables ??= [];

        var variable = environment.Variables.LastOrDefault(x => x.Key == key);

        if (variable is null)
        {
            environment.Variables.Add(new PostmanEnvironmentVariable
            {
                Key = key,
                Value = value,
                Enabled = true
            });
        }
        else
        {
            variable.Value = value;
            variable.Enabled = true;
        }
    }
}