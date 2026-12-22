using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Routing;
using Ninlil.Common.Serializer.ModelBinder;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.ModelBinder;

/// <summary>
///     These tests bind XML query values with <see cref="FromXmlQueryModelBinder" />, using a
///     binding context built as in <see cref="FromJsonQueryModelBinderTests" />.
/// </summary>
public class FromXmlQueryModelBinderTests
{
    /// <summary>
    ///     Bypasses object validation so the test can exercise XML parsing without an MVC host.
    /// </summary>
    private class NoOpObjectModelValidator : IObjectModelValidator
    {
        /// <summary>
        ///     Lets parsed values reach the binding result without applying validation rules.
        /// </summary>
        public void Validate(
            ActionContext actionContext,
            ValidationStateDictionary validationState,
            string prefix,
            object model
        ) { }
    }

    /// <summary>
    ///     Provides a public model for the XML serializer to populate through query binding.
    /// </summary>
    public class Simple
    {
        /// <summary>
        ///     Holds the text read from the XML embedded in the query.
        /// </summary>
        public string Value { get; set; }
    }

    private static ModelBindingContext BuildContext(
        string fieldName,
        string queryValue,
        Type modelType
    )
    {
        var httpContext = new DefaultHttpContext();
        if (queryValue is not null)
            httpContext.Request.QueryString = new QueryString($"?{fieldName}={queryValue}");

        var actionContext = new ActionContext(
            httpContext,
            new RouteData(),
            new ActionDescriptor(),
            new ModelStateDictionary()
        );

        var valueProvider = new QueryStringValueProvider(
            BindingSource.Query,
            httpContext.Request.Query,
            CultureInfo.InvariantCulture
        );

        var metadataProvider = new EmptyModelMetadataProvider();
        ModelMetadata metadata = metadataProvider.GetMetadataForType(modelType);

        return DefaultModelBindingContext.CreateBindingContext(
            actionContext,
            valueProvider,
            metadata,
            bindingInfo: null,
            modelName: fieldName
        );
    }

    /// <summary>
    ///     Checks that a valid XML query sets the expected typed model and its property value.
    /// </summary>
    [Fact]
    public async Task BindModelAsync_ValidXmlInQuery_BindsSuccessfully()
    {
        ModelBindingContext context = BuildContext(
            "model",
            Uri.EscapeDataString("<Simple><Value>x</Value></Simple>"),
            typeof(Simple)
        );

        await new FromXmlQueryModelBinder(new NoOpObjectModelValidator()).BindModelAsync(context);

        Assert.True(context.Result.IsModelSet);
        var simple = Assert.IsType<Simple>(context.Result.Model);
        Assert.Equal("x", simple.Value);
    }

    /// <summary>
    ///     Leaves the result unset when the query omits the parameter.
    /// </summary>
    [Fact]
    public async Task BindModelAsync_MissingQueryValue_LeavesResultUnset()
    {
        ModelBindingContext context = BuildContext("model", null, typeof(Simple));

        await new FromXmlQueryModelBinder(new NoOpObjectModelValidator()).BindModelAsync(context);

        Assert.False(context.Result.IsModelSet);
    }

    /// <summary>
    ///     Checks that invalid XML marks model state invalid.
    /// </summary>
    [Fact]
    public async Task BindModelAsync_MalformedXml_AddsModelError()
    {
        ModelBindingContext context = BuildContext(
            "model",
            Uri.EscapeDataString("not xml"),
            typeof(Simple)
        );

        await new FromXmlQueryModelBinder(new NoOpObjectModelValidator()).BindModelAsync(context);

        Assert.False(context.ModelState.IsValid);
    }
}
