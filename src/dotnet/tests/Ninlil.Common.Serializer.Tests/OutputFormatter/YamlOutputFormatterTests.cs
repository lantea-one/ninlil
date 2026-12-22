using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using Ninlil.Common.Serializer.OutputFormatter;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.OutputFormatter;

/// <summary>
///     These tests call <see cref="YamlOutputFormatter" />'s <c>WriteResponseBodyAsync</c> directly,
///     with the response context built as in <see cref="JsonOutputFormatterTests" />.
/// </summary>
public class YamlOutputFormatterTests
{
    /// <summary>
    ///     Gives the YAML response formatter a single property to write to the in-memory body.
    /// </summary>
    public class Simple
    {
        /// <summary>
        ///     Holds the text expected in the resulting YAML mapping.
        /// </summary>
        public string Value { get; set; }
    }

    /// <summary>
    ///     Checks that the response body contains the camelCase key and the payload text.
    /// </summary>
    [Fact]
    public async Task WriteResponseBodyAsync_WritesSerializedYaml()
    {
        var httpContext = new DefaultHttpContext();
        var responseBody = new MemoryStream();
        httpContext.Response.Body = responseBody;

        var context = new OutputFormatterWriteContext(
            httpContext,
            (stream, encoding) => new StreamWriter(stream, encoding),
            typeof(Simple),
            new Simple { Value = "x" }
        );

        await new YamlOutputFormatter().WriteResponseBodyAsync(context, Encoding.UTF8);

        responseBody.Seek(0, SeekOrigin.Begin);
        string body = new StreamReader(responseBody, Encoding.UTF8).ReadToEnd();

        Assert.Contains("value", body);
        Assert.Contains("x", body);
    }
}
