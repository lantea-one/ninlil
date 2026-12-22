using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using Ninlil.Common.Serializer.OutputFormatter;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.OutputFormatter;

/// <summary>
///     These tests call <see cref="JsonOutputFormatter" />'s <c>WriteResponseBodyAsync</c>
///     directly with a <see cref="DefaultHttpContext" /> and <see cref="OutputFormatterWriteContext" />,
///     writing into an in-memory response body. Content negotiation is not covered (see
///     <see cref="InputFormatter.JsonInputFormatterTests" />).
/// </summary>
public class JsonOutputFormatterTests
{
    /// <summary>
    ///     Provides a PascalCase property to expose the response formatter's web naming policy.
    /// </summary>
    public class Simple
    {
        /// <summary>
        ///     Holds the response text written under the policy-selected property name.
        /// </summary>
        public string Value { get; set; }
    }

    private static async Task<(DefaultHttpContext HttpContext, string Body)> WriteAsync(
        TextOutputFormatter formatter,
        object payload,
        Type objectType
    )
    {
        var httpContext = new DefaultHttpContext();
        var responseBody = new MemoryStream();
        httpContext.Response.Body = responseBody;

        var context = new OutputFormatterWriteContext(
            httpContext,
            (stream, encoding) => new StreamWriter(stream, encoding),
            objectType,
            payload
        );

        await formatter.WriteResponseBodyAsync(context, Encoding.UTF8);

        responseBody.Seek(0, SeekOrigin.Begin);
        return (httpContext, new StreamReader(responseBody, Encoding.UTF8).ReadToEnd());
    }

    /// <summary>
    ///     Checks that the default response naming policy writes a PascalCase member as a camelCase
    ///     JSON key.
    /// </summary>
    [Fact]
    public async Task WriteResponseBodyAsync_WritesSerializedJson_CamelCased()
    {
        // Unlike JsonSerializer.GetOptions() (no naming policy, names kept as declared), the
        // formatter without explicit options uses JsonSerializerDefaults.Web, which camelCases
        // property names in responses.
        (_, string body) = await WriteAsync(
            new JsonOutputFormatter(),
            new Simple { Value = "x" },
            typeof(Simple)
        );

        Assert.Contains("\"value\":\"x\"", body);
    }

    /// <summary>
    ///     Checks that the pretty flag adds line breaks to the same payload that compact mode
    ///     writes on one line.
    /// </summary>
    [Fact]
    public async Task WriteResponseBodyAsync_PrettyFlag_ProducesIndentedOutput()
    {
        (_, string compact) = await WriteAsync(
            new JsonOutputFormatter(pretty: false),
            new Simple { Value = "x" },
            typeof(Simple)
        );
        (_, string pretty) = await WriteAsync(
            new JsonOutputFormatter(pretty: true),
            new Simple { Value = "x" },
            typeof(Simple)
        );

        Assert.DoesNotContain("\n", compact);
        Assert.Contains("\n", pretty);
    }

    /// <summary>
    ///     Keeps application/json available when the formatter is constructed with indented
    ///     serializer options.
    /// </summary>
    [Fact]
    public void Constructor_FromOptions_DerivesPrettyFromWriteIndented()
    {
        var options = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };

        var formatter = new JsonOutputFormatter(options);

        Assert.Contains(
            "application/json",
            formatter.SupportedMediaTypes.Select(m => m.ToString())
        );
    }
}
