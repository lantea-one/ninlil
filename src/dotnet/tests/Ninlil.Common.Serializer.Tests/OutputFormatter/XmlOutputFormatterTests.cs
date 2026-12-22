using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using Ninlil.Common.Serializer.OutputFormatter;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.OutputFormatter;

/// <summary>
///     These tests call <see cref="XmlOutputFormatter" />'s <c>WriteResponseBodyAsync</c> directly,
///     with the response context built as in <see cref="JsonOutputFormatterTests" />.
/// </summary>
public class XmlOutputFormatterTests
{
    /// <summary>
    ///     Provides a public model for the XML response formatter to serialize to memory.
    /// </summary>
    public class Simple
    {
        /// <summary>
        ///     Holds the response text expected inside a child element.
        /// </summary>
        public string Value { get; set; }
    }

    private static async Task<string> WriteAsync(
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
        return new StreamReader(responseBody, Encoding.UTF8).ReadToEnd();
    }

    /// <summary>
    ///     Checks that the response body contains an element with the model's property name and
    ///     value.
    /// </summary>
    [Fact]
    public async Task WriteResponseBodyAsync_WritesSerializedXml()
    {
        string body = await WriteAsync(
            new XmlOutputFormatter(),
            new Simple { Value = "x" },
            typeof(Simple)
        );

        Assert.Contains("<Value>x</Value>", body);
    }

    /// <summary>
    ///     Checks that the pretty flag indents the child element in the response.
    /// </summary>
    [Fact]
    public async Task WriteResponseBodyAsync_PrettyFlag_ProducesIndentedOutput()
    {
        string compact = await WriteAsync(
            new XmlOutputFormatter(pretty: false),
            new Simple { Value = "x" },
            typeof(Simple)
        );
        string pretty = await WriteAsync(
            new XmlOutputFormatter(pretty: true),
            new Simple { Value = "x" },
            typeof(Simple)
        );

        // XmlSerializer.SerializerOptions.IndentChars is 4 spaces.
        Assert.DoesNotContain("\n    <Value>", compact);
        Assert.Contains("\n    <Value>", pretty);
    }
}
