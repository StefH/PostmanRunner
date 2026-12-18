using System.Text.Json;
using PostmanRunner.Schema;

namespace PostmanRunner.Tests;

public partial class PostmanExecutionContextTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateHttpRequest_Auth_AppliesApiKeyAuthenticationInHeader(bool explicitLocation)
    {
        // Arrange
        var location = explicitLocation ? ", { \"key\": \"in\", \"value\": \"header\" }" : "";
        var requestJson = $$"""
        {
          "method": "POST",
          "url": "https://example.com/",
          "auth": {
            "type": "apikey",
            "apikey": [
              { "key": "key", "value": "my-key", "type": "string" },
              { "key": "value", "value": "12345", "type": "string" }
              {{location}}
            ]
          }
        }
        """;

        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("12345", Assert.Single(request.Headers.GetValues("my-key")));
        Assert.Equal("https://example.com/", request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void CreateHttpRequest_Auth_AppliesApiKeyAuthenticationInQuery()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "POST",
              "url": "https://example.com/api",
              "auth": {
                "type": "apikey",
                "apikey": [
                  { "key": "key", "value": "my-key", "type": "string" },
                  { "key": "value", "value": "12345", "type": "string" },
                  { "key": "in", "value": "query", "type": "string" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("https://example.com/api?my-key=12345", request.RequestUri!.AbsoluteUri);
        Assert.False(request.Headers.Contains("my-key"));
    }

    [Theory]
    [InlineData("header")]
    [InlineData("query")]
    public void CreateHttpRequest_Auth_ResolvesApiKeyAuthenticationVariables(string location)
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/api",
              "auth": {
                "type": "apikey",
                "apikey": [
                  { "key": "key", "value": "{{apiKeyName}}" },
                  { "key": "value", "value": "{{apiKeyValue}}" },
                  { "key": "in", "value": "{{apiKeyLocation}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.Variables.Add(new PostmanVariable { Key = "apiKeyName", Value = "X-Api-Key" });
        context.Variables.Add(new PostmanVariable { Key = "apiKeyValue", Value = "secret-value" });
        context.Variables.Add(new PostmanVariable { Key = "apiKeyLocation", Value = location });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        if (location == "header")
        {
            Assert.Equal("secret-value", Assert.Single(request.Headers.GetValues("X-Api-Key")));
            Assert.Empty(request.RequestUri!.Query);
        }
        else
        {
            Assert.Equal("?X-Api-Key=secret-value", request.RequestUri!.Query);
            Assert.False(request.Headers.Contains("X-Api-Key"));
        }
    }

    [Fact]
    public void CreateHttpRequest_Auth_ApiKeyAuthenticationReplacesExistingHeader()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "header": [
                { "key": "X-Api-Key", "value": "old-value" },
                { "key": "x-api-key", "value": "another-value" },
                { "key": "X-Custom", "value": "preserved" }
              ],
              "auth": {
                "type": "apikey",
                "apikey": [
                  { "key": "key", "value": "X-Api-Key" },
                  { "key": "value", "value": "new-value" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("new-value", Assert.Single(request.Headers.GetValues("X-Api-Key")));
        Assert.Equal("preserved", Assert.Single(request.Headers.GetValues("X-Custom")));
    }

    [Fact]
    public void CreateHttpRequest_Auth_ApiKeyAuthenticationReplacesExistingQueryParameter()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/api?my-key=old&filter=active&my-key=duplicate&page=2#section",
              "auth": {
                "type": "apikey",
                "apikey": [
                  { "key": "key", "value": "my-key" },
                  { "key": "value", "value": "new-value" },
                  { "key": "in", "value": "query" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("?filter=active&page=2&my-key=new-value", request.RequestUri!.Query);
        Assert.Equal("#section", request.RequestUri.Fragment);
        Assert.False(request.Headers.Contains("my-key"));
    }

    [Theory]
    [InlineData("my key", "a b", "?my%20key=a%20b")]
    [InlineData("my-key", "a+b", "?my-key=a%2Bb")]
    [InlineData("my-key", "a&b=c", "?my-key=a%26b%3Dc")]
    [InlineData("my-key", "a/b?c#d", "?my-key=a%2Fb%3Fc%23d")]
    [InlineData("my-key", "100%", "?my-key=100%25")]
    [InlineData("my-key", "already%20encoded", "?my-key=already%2520encoded")]
    [InlineData("my-key", "", "?my-key=")]
    public void CreateHttpRequest_Auth_ApiKeyAuthenticationEncodesQueryParameters(string key, string value, string expectedQuery)
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "apikey",
                "apikey": [
                  { "key": "key", "value": "{{apiKeyName}}" },
                  { "key": "value", "value": "{{apiKeyValue}}" },
                  { "key": "in", "value": "query" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.Variables.Add(new PostmanVariable { Key = "apiKeyName", Value = key });
        context.Variables.Add(new PostmanVariable { Key = "apiKeyValue", Value = value });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal(expectedQuery, request.RequestUri!.Query);
    }

    [Fact]
    public void CreateHttpRequest_Auth_ApiKeyAuthenticationPreservesStructuredQueryParameters()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": {
                "protocol": "https",
                "host": ["example", "com"],
                "path": ["api"],
                "query": [
                  { "key": "search", "value": "{{search}}" },
                  { "key": "page", "value": "2" },
                  { "key": "ignored", "value": "value", "disabled": true }
                ]
              },
              "auth": {
                "type": "apikey",
                "apikey": [
                  { "key": "key", "value": "my-key" },
                  { "key": "value", "value": "12345" },
                  { "key": "in", "value": "query" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.Variables.Add(new PostmanVariable { Key = "search", Value = "a & b" });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("https://example.com/api?search=a%20%26%20b&page=2&my-key=12345", request.RequestUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("header")]
    [InlineData("query")]
    public void CreateHttpRequest_Auth_ApiKeyAuthenticationUsesCurrentVariableValues(string location)
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "apikey",
                "apikey": [
                  { "key": "key", "value": "my-key" },
                  { "key": "value", "value": "{{apiKey}}" },
                  { "key": "in", "value": "{{location}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        var apiKey = new PostmanVariable { Key = "apiKey", Value = "original" };
        context.Variables.Add(apiKey);
        context.Variables.Add(new PostmanVariable { Key = "location", Value = location });

        // Act
        using var first = context.CreateHttpRequest();

        apiKey.Value = "updated";

        using var second = context.CreateHttpRequest();

        // Assert
        if (location == "header")
        {
            Assert.Equal("original", Assert.Single(first.Headers.GetValues("my-key")));
            Assert.Equal("updated", Assert.Single(second.Headers.GetValues("my-key")));
        }
        else
        {
            Assert.Equal("?my-key=original", first.RequestUri!.Query);
            Assert.Equal("?my-key=updated", second.RequestUri!.Query);
        }
    }

    [Theory]
    [InlineData("[]", "The API key authentication name is missing.")]
    [InlineData("[{\"key\":\"value\",\"value\":\"12345\"}]", "The API key authentication name is missing.")]
    [InlineData("[{\"key\":\"key\",\"value\":\"\"},{\"key\":\"value\",\"value\":\"12345\"}]", "The API key authentication name is missing.")]
    [InlineData("[{\"key\":\"key\",\"value\":\" \"},{\"key\":\"value\",\"value\":\"12345\"}]", "The API key authentication name is missing.")]
    [InlineData("[{\"key\":\"key\",\"value\":\"my-key\"}]", "The API key authentication value is missing.")]
    public void CreateHttpRequest_Auth_RejectsMissingApiKeyAuthenticationParameters(string parameters, string expectedMessage)
    {
        // Arrange
        var requestJson = $$"""
        {
          "method": "GET",
          "url": "https://example.com/",
          "auth": {
            "type": "apikey",
            "apikey": {{parameters}}
          }
        }
        """;

        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };

        // Act
        var exception = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);

        // Assert
        Assert.Equal(expectedMessage, exception.Message);
    }

    [Theory]
    [InlineData("body")]
    [InlineData("cookie")]
    [InlineData("invalid")]
    public void CreateHttpRequest_Auth_RejectsUnsupportedApiKeyAuthenticationLocation(string location)
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "apikey",
                "apikey": [
                  { "key": "key", "value": "my-key" },
                  { "key": "value", "value": "12345" },
                  { "key": "in", "value": "{{location}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.Variables.Add(new PostmanVariable { Key = "location", Value = location });

        // Act
        var exception = Assert.Throws<NotSupportedException>(context.CreateHttpRequest);

        // Assert
        Assert.Equal($"API key authentication location '{location}' is not supported.", exception.Message);
    }

    [Theory]
    [InlineData("key")]
    [InlineData("value")]
    [InlineData("in")]
    public void CreateHttpRequest_Auth_RejectsUndefinedApiKeyAuthenticationVariables(string parameter)
    {
        // Arrange
        var parameters = new[]
        {
        new { key = "key", value = parameter == "key" ? "{{missing}}" : "my-key" },
        new { key = "value", value = parameter == "value" ? "{{missing}}" : "12345" },
        new { key = "in", value = parameter == "in" ? "{{missing}}" : "header" }
    };

        var requestJson = $$"""
        {
          "method": "GET",
          "url": "https://example.com/",
          "auth": {
            "type": "apikey",
            "apikey": {{JsonSerializer.Serialize(parameters)}}
          }
        }
        """;

        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };

        // Act
        var exception = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);

        // Assert
        Assert.Equal("Postman variable 'missing' is not defined.", exception.Message);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"type\":\"noauth\"}")]
    public void CreateHttpRequest_Auth_DoesNotApplyAuthenticationWhenNotConfigured(string auth)
    {
        // Arrange
        var requestJson = $$"""
        {
          "method": "GET",
          "url": "https://example.com/",
          "auth": {{auth}}
        }
        """;

        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Empty(request.Headers);
        Assert.Empty(request.RequestUri!.Query);
    }

    [Theory]
    [InlineData("aa", "bb", "YWE6YmI=")]
    [InlineData("user", "password", "dXNlcjpwYXNzd29yZA==")]
    [InlineData("user", "", "dXNlcjo=")]
    [InlineData("", "password", "OnBhc3N3b3Jk")]
    [InlineData("", "", "Og==")]
    [InlineData("user", "a:b", "dXNlcjphOmI=")]
    public void CreateHttpRequest_Auth_AppliesBasicAuthentication(string username, string password, string expectedParameter)
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "POST",
              "url": "https://example.com/api",
              "auth": {
                "type": "basic",
                "basic": [
                  { "key": "username", "value": "{{username}}", "type": "string" },
                  { "key": "password", "value": "{{password}}", "type": "string" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.Variables.Add(new PostmanVariable { Key = "username", Value = username });
        context.Variables.Add(new PostmanVariable { Key = "password", Value = password });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.NotNull(request.Headers.Authorization);
        Assert.Equal("Basic", request.Headers.Authorization.Scheme);
        Assert.Equal(expectedParameter, request.Headers.Authorization.Parameter);
        Assert.Equal($"Basic {expectedParameter}", Assert.Single(request.Headers.GetValues("Authorization")));
        Assert.Empty(request.RequestUri!.Query);
    }

    [Fact]
    public void CreateHttpRequest_Auth_AppliesBasicAuthenticationWithLiteralValues()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "POST",
              "url": "https://example.com/api",
              "auth": {
                "type": "basic",
                "basic": [
                  { "key": "password", "value": "bb", "type": "string" },
                  { "key": "username", "value": "aa", "type": "string" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
        Assert.Equal("YWE6YmI=", request.Headers.Authorization.Parameter);
    }

    [Fact]
    public void CreateHttpRequest_Auth_BasicAuthenticationSupportsUnicodeCredentials()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "basic",
                "basic": [
                  { "key": "username", "value": "gebruikér" },
                  { "key": "password", "value": "wachtwörd€" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        var expected = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("gebruikér:wachtwörd€"));

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
        Assert.Equal(expected, request.Headers.Authorization.Parameter);
    }

    [Fact]
    public void CreateHttpRequest_Auth_BasicAuthenticationReplacesExistingAuthorizationHeader()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "header": [
                { "key": "authorization", "value": "Bearer old-token" },
                { "key": "X-Custom", "value": "preserved" }
              ],
              "auth": {
                "type": "basic",
                "basic": [
                  { "key": "username", "value": "aa" },
                  { "key": "password", "value": "bb" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Basic YWE6YmI=", Assert.Single(request.Headers.GetValues("Authorization")));
        Assert.Equal("preserved", Assert.Single(request.Headers.GetValues("X-Custom")));
    }

    [Fact]
    public void CreateHttpRequest_Auth_BasicAuthenticationUsesCurrentVariableValues()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "basic",
                "basic": [
                  { "key": "username", "value": "{{username}}" },
                  { "key": "password", "value": "{{password}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        var username = new PostmanVariable { Key = "username", Value = "aa" };
        var password = new PostmanVariable { Key = "password", Value = "bb" };

        context.Variables.Add(username);
        context.Variables.Add(password);

        // Act
        using var first = context.CreateHttpRequest();

        username.Value = "cc";
        password.Value = "dd";

        using var second = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Basic", first.Headers.Authorization!.Scheme);
        Assert.Equal("YWE6YmI=", first.Headers.Authorization.Parameter);
        Assert.Equal("Basic", second.Headers.Authorization!.Scheme);
        Assert.Equal("Y2M6ZGQ=", second.Headers.Authorization.Parameter);
    }

    [Fact]
    public void CreateHttpRequest_Auth_BasicAuthenticationResolvesNestedVariables()
    {
        // Arrange
        var environment = new PostmanEnvironment();
        environment.SetVariable("username", "{{actualUsername}}");
        environment.SetVariable("password", "{{actualPassword}}");

        var context = new PostmanExecutionContext(environment)
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "basic",
                "basic": [
                  { "key": "username", "value": "{{username}}" },
                  { "key": "password", "value": "{{password}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.Variables.Add(new PostmanVariable { Key = "actualUsername", Value = "aa" });
        context.Variables.Add(new PostmanVariable { Key = "actualPassword", Value = "bb" });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Basic YWE6YmI=", Assert.Single(request.Headers.GetValues("Authorization")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"key\":\"username\",\"value\":\"aa\"}]")]
    [InlineData("[{\"key\":\"password\",\"value\":\"bb\"}]")]
    public void CreateHttpRequest_Auth_RejectsMissingBasicAuthenticationParameters(string parameters)
    {
        // Arrange
        var requestJson = $$"""
        {
          "method": "GET",
          "url": "https://example.com/",
          "auth": {
            "type": "basic",
            "basic": {{parameters}}
          }
        }
        """;

        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };

        // Act
        var exception = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);

        // Assert
        Assert.Contains("Basic", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("username")]
    [InlineData("password")]
    public void CreateHttpRequest_Auth_RejectsUndefinedBasicAuthenticationVariables(string parameter)
    {
        // Arrange
        var parameters = new[]
        {
        new { key = "username", value = parameter == "username" ? "{{missing}}" : "aa" },
        new { key = "password", value = parameter == "password" ? "{{missing}}" : "bb" }
    };

        var requestJson = $$"""
        {
          "method": "GET",
          "url": "https://example.com/",
          "auth": {
            "type": "basic",
            "basic": {{JsonSerializer.Serialize(parameters)}}
          }
        }
        """;

        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };

        // Act
        var exception = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);

        // Assert
        Assert.Equal("Postman variable 'missing' is not defined.", exception.Message);
    }

    [Theory]
    [InlineData("abc123")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NSJ9.signature")]
    [InlineData("abc-123_def.456")]
    [InlineData("abc+/123=")]
    public void CreateHttpRequest_Auth_AppliesBearerAuthentication(string token)
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/api",
              "auth": {
                "type": "bearer",
                "bearer": [
                  { "key": "token", "value": "{{accessToken}}", "type": "string" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.Variables.Add(new PostmanVariable { Key = "accessToken", Value = token });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.NotNull(request.Headers.Authorization);
        Assert.Equal("Bearer", request.Headers.Authorization.Scheme);
        Assert.Equal(token, request.Headers.Authorization.Parameter);
        Assert.Equal($"Bearer {token}", Assert.Single(request.Headers.GetValues("Authorization")));
        Assert.Empty(request.RequestUri!.Query);
    }

    [Fact]
    public void CreateHttpRequest_Auth_AppliesBearerAuthenticationWithLiteralValue()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "bearer",
                "bearer": [
                  { "key": "token", "value": "literal-token", "type": "string" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("literal-token", request.Headers.Authorization.Parameter);
    }

    [Fact]
    public void CreateHttpRequest_Auth_BearerAuthenticationReplacesExistingAuthorizationHeader()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "header": [
                { "key": "authorization", "value": "Basic YWE6YmI=" },
                { "key": "X-Custom", "value": "preserved" }
              ],
              "auth": {
                "type": "bearer",
                "bearer": [
                  { "key": "token", "value": "new-token" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Bearer new-token", Assert.Single(request.Headers.GetValues("Authorization")));
        Assert.Equal("preserved", Assert.Single(request.Headers.GetValues("X-Custom")));
    }

    [Fact]
    public void CreateHttpRequest_Auth_BearerAuthenticationUsesCurrentVariableValues()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "bearer",
                "bearer": [
                  { "key": "token", "value": "{{accessToken}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        var accessToken = new PostmanVariable { Key = "accessToken", Value = "original-token" };
        context.Variables.Add(accessToken);

        // Act
        using var first = context.CreateHttpRequest();

        accessToken.Value = "updated-token";

        using var second = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Bearer original-token", Assert.Single(first.Headers.GetValues("Authorization")));
        Assert.Equal("Bearer updated-token", Assert.Single(second.Headers.GetValues("Authorization")));
    }

    [Fact]
    public void CreateHttpRequest_Auth_BearerAuthenticationResolvesNestedVariables()
    {
        // Arrange
        var environment = new PostmanEnvironment();
        environment.SetVariable("accessToken", "{{actualToken}}");

        var context = new PostmanExecutionContext(environment)
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "bearer",
                "bearer": [
                  { "key": "token", "value": "{{accessToken}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.Variables.Add(new PostmanVariable { Key = "actualToken", Value = "resolved-token" });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Bearer resolved-token", Assert.Single(request.Headers.GetValues("Authorization")));
    }

    [Fact]
    public void CreateHttpRequest_Auth_BearerAuthenticationUsesVariableScopePrecedence()
    {
        // Arrange
        var environment = new PostmanEnvironment();
        environment.SetVariable("accessToken", "environment-token");

        var context = new PostmanExecutionContext(environment,
            [new PostmanVariable { Key = "accessToken", Value = "collection-token" }],
            [new PostmanVariable { Key = "accessToken", Value = "global-token" }])
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "bearer",
                "bearer": [
                  { "key": "token", "value": "{{accessToken}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        context.IterationData["accessToken"] = "iteration-token";
        context.Variables.Add(new PostmanVariable { Key = "accessToken", Value = "local-token" });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("Bearer local-token", Assert.Single(request.Headers.GetValues("Authorization")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"key\":\"token\",\"value\":\"\"}]")]
    [InlineData("[{\"key\":\"token\",\"value\":\" \"}]")]
    [InlineData("[{\"key\":\"token\",\"value\":null}]")]
    [InlineData("[{\"key\":\"other\",\"value\":\"abc123\"}]")]
    public void CreateHttpRequest_Auth_RejectsMissingBearerAuthenticationToken(string parameters)
    {
        // Arrange
        var requestJson = $$"""
        {
          "method": "GET",
          "url": "https://example.com/",
          "auth": {
            "type": "bearer",
            "bearer": {{parameters}}
          }
        }
        """;

        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };

        // Act
        var exception = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);

        // Assert
        Assert.Contains("Bearer", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreateHttpRequest_Auth_RejectsUndefinedBearerAuthenticationVariable()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "GET",
              "url": "https://example.com/",
              "auth": {
                "type": "bearer",
                "bearer": [
                  { "key": "token", "value": "{{missing}}" }
                ]
              }
            }
            """, PostmanConverter.Settings)!
        };

        // Act
        var exception = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);

        // Assert
        Assert.Equal("Postman variable 'missing' is not defined.", exception.Message);
    }

    [Theory]
    [InlineData("basic", "{\"basic\":[{\"key\":\"username\",\"value\":\"aa\"},{\"key\":\"password\",\"value\":\"bb\"}]}")]
    [InlineData("bearer", "{\"bearer\":[{\"key\":\"token\",\"value\":\"abc123\"}]}")]
    public async Task CreateHttpRequest_Auth_AuthenticationPreservesRequestBodyAndHeaders(string authType, string authParameters)
    {
        // Arrange
        using var authDocument = JsonDocument.Parse(authParameters);

        var auth = new Dictionary<string, object?>
        {
            ["type"] = authType
        };

        foreach (var property in authDocument.RootElement.EnumerateObject())
        {
            auth[property.Name] = property.Value.Clone();
        }

        var requestJson = $$"""
        {
          "method": "POST",
          "url": "https://example.com/api?page=2",
          "header": [
            { "key": "X-Custom", "value": "preserved" }
          ],
          "body": {
            "mode": "raw",
            "raw": "request body"
          },
          "auth": {{JsonSerializer.Serialize(auth)}}
        }
        """;

        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://example.com/api?page=2", request.RequestUri!.AbsoluteUri);
        Assert.Equal("preserved", Assert.Single(request.Headers.GetValues("X-Custom")));
        Assert.Equal("request body", await request.Content!.ReadAsStringAsync());
        Assert.Equal(authType == "basic" ? "Basic" : "Bearer", request.Headers.Authorization!.Scheme);
    }
}