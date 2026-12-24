using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Web.Controllers;
using Ninlil.Web.Extension;

// Define our namespace.
namespace Ninlil.Web.History;

/// <summary>
///     Records the authenticated actor and operation after a successful management request.
///     The audit history receives action metadata and typed route IDs without request content.
/// </summary>
public sealed class AdminAuditFilter(HistoryBuffer history) : IAsyncActionFilter
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(
        ActionExecutingContext context,
        ActionExecutionDelegate next
    )
    {
        HttpContext httpContext = context.HttpContext;
        if (
            context.ActionDescriptor is not ControllerActionDescriptor action
            || !IsManagementAction(httpContext, action)
            || httpContext.User.Identity?.IsAuthenticated != true
            || httpContext.User.GetUserId() is not Guid actorId
            || actorId == Guid.Empty
        )
        {
            await next();
            return;
        }

        ActionExecutedContext executed = await next();
        if (executed.Canceled || executed.Exception is not null)
            return;

        string operation = $"{action.ControllerName}.{action.ActionName}";
        string method = httpContext.Request.Method.ToUpperInvariant();
        Guid? targetId = FindTargetId(context, action);
        HttpResponse response = httpContext.Response;

        // MVC can choose a different status during result execution, such as 406 if no
        // formatter can write the result. Record the status the client receives.
        response.OnCompleted(() =>
        {
            if (response.StatusCode is >= 200 and < 300)
                history.Audit(operation, actorId, targetId, method, response.StatusCode);
            return Task.CompletedTask;
        });
    }

    private static bool IsManagementAction(HttpContext context, ControllerActionDescriptor action)
    {
        string method = context.Request.Method;
        if (
            !HttpMethods.IsPost(method)
            && !HttpMethods.IsPut(method)
            && !HttpMethods.IsPatch(method)
            && !HttpMethods.IsDelete(method)
        )
            return false;

        Type controller = action.ControllerTypeInfo.AsType();
        if (controller == typeof(ApiTokensController))
            return action.MethodInfo.Name
                is nameof(ApiTokensController.Create)
                    or nameof(ApiTokensController.Revoke);

        if (
            controller == typeof(SelfUpdateController)
            && action.MethodInfo.Name == nameof(SelfUpdateController.Check)
        )
            return false;

        // A POST can also be a lookup or a sign-in step. The endpoint's permission metadata
        // identifies management operations independently of the caller's granted permissions.
        return context
                .GetEndpoint()
                ?.Metadata.GetOrderedMetadata<RequirePermissionAttribute>()
                .Any(permission =>
                    permission.Policy?.EndsWith(":write", StringComparison.Ordinal) == true
                    || permission.Policy?.EndsWith(":manage", StringComparison.Ordinal) == true
                ) == true;
    }

    private static Guid? FindTargetId(
        ActionExecutingContext context,
        ControllerActionDescriptor action
    )
    {
        foreach (
            Microsoft.AspNetCore.Mvc.Abstractions.ParameterDescriptor parameter in action.Parameters
        )
        {
            if (
                parameter.ParameterType == typeof(Guid)
                && context.RouteData.Values.TryGetValue(
                    parameter.BindingInfo?.BinderModelName ?? parameter.Name,
                    out object value
                )
                && Guid.TryParse(value?.ToString(), out Guid id)
                && id != Guid.Empty
            )
                return id;
        }
        return null;
    }
}
