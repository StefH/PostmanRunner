using PostmanRunner.Tool;
using Spectre.Console.Cli;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

var app = new CommandApp<RunCommand>();
app.Configure(config => config.SetApplicationName("postmanrunner"));
return await app.RunAsync(args, cancellation.Token);
