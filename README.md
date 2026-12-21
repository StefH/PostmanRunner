# PostmanRunner

![Postman icon](resources/postman.png)

[![NuGet](https://img.shields.io/nuget/v/PostmanRunner)](https://www.nuget.org/packages/PostmanRunner)

A .NET 10 library and command-line tool for running folders from a Postman collection.

It uses a [PostmanSandbox](https://github.com/StefH/PostmanRunner/blob/main/src/PostmanRunner/PostmanSandbox.md) to load the Postman JavaScript boot code. 

## Supported Postman features

### Collection & Folders & Requests
Allows running a selected top-level folder or all top-level folders from a Postman collection, including:
- requests with headers, query parameters, and body
- pre-request and test scripts with assertions and access to the Postman API
- using environment variables and globals

### Authentication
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
- optionally name a top-level collection folder to run; omit the name to run all top-level folders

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

var result = await runner.RunAsync(collection, environment, folderName: "My Folder");
Console.WriteLine($"Success: {result.Success}");
Console.WriteLine($"Requests: {result.TotalRequests}");
Console.WriteLine($"Passed assertions: {result.SuccessfulAssertions}");
Console.WriteLine($"Failed assertions: {result.FailedAssertions}");
```

`AddPostmanRunner()` registers the HTTP client and `PostmanCollectionRunner` in the service collection. The `RunAsync` overload shown takes parsed collection and environment objects; overloads are also available for file paths or JSON strings. Pass `null` for the environment when the collection does not need one. An optional `PostmanRunSettings` controls execution settings, and a cancellation token can stop a run.

Pass a folder name to run only that top-level collection folder; omit it or pass `null` to run all top-level folders.
The result reports request and assertion counts, duration, and success; request-level details are available on `result.Requests`.

## Command-line tool

[![NuGet](https://img.shields.io/nuget/v/PostmanRunner.Tool)](https://www.nuget.org/packages/PostmanRunner.Tool)

The `postmanrunner` .NET tool requires .NET 10. Once the `PostmanRunner.Tool` package is published to NuGet, install or update it with:

```sh
dotnet tool install --global PostmanRunner.Tool
dotnet tool update --global PostmanRunner.Tool
```

Alternatively, build and install it from a local package source:

```sh
dotnet pack src/PostmanRunner.Tool/PostmanRunner.Tool.csproj --configuration Release --output ./packages
dotnet tool install --global PostmanRunner.Tool --add-source ./packages
```

Run the tool with a collection file and optional folder, environment, and execution settings:

```text
postmanrunner <collection> [folderName] [-e|--environment <path>]
  [--delay-between-requests-ms <milliseconds>]
  [--wait-for-event-timeout-ms <milliseconds>]
  [-l|--logging <level>]
```

Omit `folderName` to run all top-level folders. Use `-e` or `--environment` to supply a Postman environment JSON file; omit it if no environment is needed. The settings options correspond to `PostmanRunSettings`: request delay defaults to 500 ms and sandbox event timeout defaults to 10,000 ms. Values must be non-negative integers in milliseconds. Use `-l` or `--logging` with any `ILogger` level (`Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, or `None`) to enable console logging; logging is disabled by default.

```sh
postmanrunner collection.json
postmanrunner collection.json "My Folder" --environment environment.json
postmanrunner collection.json --delay-between-requests-ms 0 --wait-for-event-timeout-ms 15000
postmanrunner collection.json --logging Information
postmanrunner --help
```

The tool shows a live progress bar with the current request's HTTP verb, URL, and collection path, then prints request results and request and assertion totals. It returns zero for a successful run and a nonzero exit code for failed requests, assertions, or errors. Use Ctrl+C to cancel execution.

## License & Credits

- The library is licensed under the [MIT License](LICENSE). The Postman icon is from [Dashboard Icons](https://dashboardicons.com/icons/postman) and is distributed under the Apache 2.0 license; see [the icon attribution](resources/NOTICE.txt) and [license](resources/LICENSE-Dashboard-Icons.txt).
- The `PostmanCollection.cs` is copied from https://github.com/HamedFathi/PostmanCollectionReader.


## Sponsors

[Entity Framework Extensions](https://entityframework-extensions.net/?utm_source=StefH&utm_medium=AnyOf) and [Dapper Plus](https://dapper-plus.net/?utm_source=StefH) are major sponsors and proud to contribute to the development of **AnyOf**, **AnyOf.Newtonsoft.Json** and **AnyOf.System.Text.Json**.

[![Entity Framework Extensions](https://raw.githubusercontent.com/StefH/resources/main/sponsor/entity-framework-extensions-sponsor.png)](https://entityframework-extensions.net/bulk-insert?utm_source=StefH)

[![Dapper Plus](https://raw.githubusercontent.com/StefH/resources/main/sponsor/dapper-plus-sponsor.png)](https://dapper-plus.net/bulk-insert?utm_source=StefH)