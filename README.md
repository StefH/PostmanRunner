# PostmanRunner

![Postman icon](resources/postman.png)

[![NuGet](https://img.shields.io/nuget/v/PostmanRunner)](https://www.nuget.org/packages/PostmanRunner)

A .NET 10 library for running a selected API from a Postman collection, with its environment, scripts, and assertions.

Supported authentication methods:
- none
- ApiKey
- Basic
- Bearer

## Install

```sh
dotnet add package PostmanRunner
```

The example below uses the .NET hosting and dependency-injection APIs. Add the hosting package if it is not already part of your application:

```sh
dotnet add package Microsoft.Extensions.Hosting
```

## Usage

The example follows the setup and execution flow in [`Program.cs`](https://github.com/StefH/PostmanRunner/blob/main/example/PostmanRunner.ConsoleApp/Program.cs): 
- register the runner
- load a collection and environment
- then name the API (top-level collection folder) to run

``` csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PostmanRunner;
using PostmanRunner.Extensions;
using PostmanRunner.Schema;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPostmanRunner();
using var host = builder.Build();

var runner = host.Services.GetRequiredService<IPostmanCollectionRunner>();
var collection = PostmanCollection.FromJson(
    await File.ReadAllTextAsync("collection.json"))!;
var environment = PostmanCollection.EnvironmentFromJson(
    await File.ReadAllTextAsync("environment.json"))!;

var result = await runner.RunAsync(collection, environment, "My API");
Console.WriteLine($"Success: {result.Success}");
Console.WriteLine($"Requests: {result.TotalRequests}");
Console.WriteLine($"Passed assertions: {result.SuccessfulAssertions}");
Console.WriteLine($"Failed assertions: {result.FailedAssertions}");
```

`AddPostmanRunner()` registers the HTTP client and `PostmanCollectionRunner` in the service collection. The `RunAsync` overload shown takes parsed collection and environment objects; overloads are also available for file paths or JSON strings. Pass `null` for the environment when the collection does not need one. An optional `PostmanRunSettings` controls execution settings, and a cancellation token can stop a run.

Each invocation runs the named top-level API group from the collection. The result reports request and assertion counts, duration, and success; request-level details are available on `result.Requests`. See the [console example](https://github.com/StefH/PostmanRunner/tree/main/example/PostmanRunner.ConsoleApp) and its sample collection/environment files for a complete hosted application.

The console example uses the Google URL in its environment file. The integration tests override that URL with a local WireMock.Net server; no external Google request is needed to run them.

Run the sandbox and local HTTP integration tests with:

```sh
dotnet test test/PostmanRunner.Tests/PostmanRunner.Tests.csproj
```

## License & Credits

- The library is licensed under the [MIT License](LICENSE). The Postman icon is from [Dashboard Icons](https://dashboardicons.com/icons/postman) and is distributed under the Apache 2.0 license; see [the icon attribution](resources/NOTICE.txt) and [license](resources/LICENSE-Dashboard-Icons.txt).
- The `PostmanCollection.cs` is copied from https://github.com/HamedFathi/PostmanCollectionReader.


## Sponsors

[Entity Framework Extensions](https://entityframework-extensions.net/?utm_source=StefH&utm_medium=AnyOf) and [Dapper Plus](https://dapper-plus.net/?utm_source=StefH) are major sponsors and proud to contribute to the development of **AnyOf**, **AnyOf.Newtonsoft.Json** and **AnyOf.System.Text.Json**.

[![Entity Framework Extensions](https://raw.githubusercontent.com/StefH/resources/main/sponsor/entity-framework-extensions-sponsor.png)](https://entityframework-extensions.net/bulk-insert?utm_source=StefH)

[![Dapper Plus](https://raw.githubusercontent.com/StefH/resources/main/sponsor/dapper-plus-sponsor.png)](https://dapper-plus.net/bulk-insert?utm_source=StefH)