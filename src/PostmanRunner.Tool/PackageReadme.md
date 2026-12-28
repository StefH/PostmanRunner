# PostmanRunner.Tool

![Postman icon](resources/postman.png)

[![NuGet](https://img.shields.io/nuget/v/PostmanRunner.Tool)](https://www.nuget.org/packages/PostmanRunner.Tool)

The `postmanrunner` .NET tool runs a folder or all top-level folders from a Postman collection.

## Requirements

The tool requires .NET 10.

## Installation

```sh
dotnet tool install --global PostmanRunner.Tool
dotnet tool update --global PostmanRunner.Tool
```

To build and install from a local package source:

```sh
dotnet pack src/PostmanRunner.Tool/PostmanRunner.Tool.csproj --configuration Release --output ./packages
dotnet tool install --global PostmanRunner.Tool --add-source ./packages
```

## Usage

```text
postmanrunner <collection> [folderName] [-e|--environment <path>]
  [--delay-between-requests-ms <milliseconds>]
  [--wait-for-event-timeout-ms <milliseconds>]
  [-l|--logging <level>]
```

- `collection`: Path to the Postman collection JSON file.
- `folderName`: Optional top-level collection folder name. Omit it to run all top-level folders.
- `-e|--environment`: Optional path to a Postman environment JSON file.
- `--delay-between-requests-ms`: Delay between requests in milliseconds; defaults to 500.
- `--wait-for-event-timeout-ms`: Maximum sandbox event wait time in milliseconds; defaults to 10,000.
- `-l|--logging`: Console logging level: `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, or `None`. Logging is disabled by default.

```sh
postmanrunner collection.json
postmanrunner collection.json "My Folder" --environment environment.json
postmanrunner collection.json --delay-between-requests-ms 0 --wait-for-event-timeout-ms 15000
postmanrunner collection.json --logging Information
postmanrunner --help
```

The tool shows live request progress, then prints request results and request and assertion totals. It exits with code 0 for a successful run and code 1 for failed requests, assertions, or run errors. Use Ctrl+C to cancel execution.

## Supported collection features

The tool runs requests with headers, query parameters, and bodies. It supports pre-request and test scripts, assertions, environment variables and globals, and these authentication methods:

- none
- ApiKey
- Basic
- Bearer
- OAuth1
- OAuth2
- Digest
- Hawk
- AWS v4
- NTLM

For script behavior and collection support details, see [PostmanSandbox](https://github.com/StefH/PostmanRunner/blob/main/src/PostmanRunner/PostmanSandbox.md).

## License & Credits

The tool is licensed under the [MIT License](LICENSE). The Postman icon is from [Dashboard Icons](https://dashboardicons.com/icons/postman) and is distributed under the Apache 2.0 license; see [the icon attribution](resources/NOTICE.txt) and [license](resources/LICENSE-Dashboard-Icons.txt).

## Sponsors

[Entity Framework Extensions](https://entityframework-extensions.net/?utm_source=StefH&utm_medium=PostmanRunner) and [Dapper Plus](https://dapper-plus.net/?utm_source=StefH) are major sponsors and proud to contribute to the development of **PostmanRunner**.

[![Entity Framework Extensions](https://raw.githubusercontent.com/StefH/resources/main/sponsor/entity-framework-extensions-sponsor.png)](https://entityframework-extensions.net/bulk-insert?utm_source=StefH)

[![Dapper Plus](https://raw.githubusercontent.com/StefH/resources/main/sponsor/dapper-plus-sponsor.png)](https://dapper-plus.net/bulk-insert?utm_source=StefH)
