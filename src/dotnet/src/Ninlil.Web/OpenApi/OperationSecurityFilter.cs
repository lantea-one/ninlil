using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using Ninlil.Dns.Server.Cluster.Authentication;
using Swashbuckle.AspNetCore.SwaggerGen;

// Define our namespace.
namespace Ninlil.Web.OpenApi;

/// <summary>
/// Tells Swagger UI and generated clients which operations accept admin credentials.
/// Endpoint metadata includes controller and action policies as well as anonymous overrides.
/// </summary>
public sealed class OperationSecurityFilter : IOperationFilter
{
    /// <inheritdoc />
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        IList<object> metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any())
            return;

        IAuthorizeData[] policies = metadata.OfType<IAuthorizeData>().ToArray();
        if (policies.Length == 0)
            return;

        if (
            policies.Any(policy =>
                policy.AuthenticationSchemes
                == ClusterTsigAuthenticationDefaults.AuthenticationScheme
            )
        )
        {
            // A peer signs each request. Neither static Authorization value can supply that signature.
            string signature =
                $"This call requires a TSIG signature in the `{ClusterTsigAuthenticationDefaults.SignatureHeaderName}` header.";
            operation.Description = string.IsNullOrWhiteSpace(operation.Description)
                ? signature
                : $"{operation.Description}\n\n{signature}";
            return;
        }

        // Separate requirements let the caller choose one credential for the Authorization header.
        operation.Security =
        [
            new OpenApiSecurityRequirement
            {
                { new OpenApiSecuritySchemeReference("Bearer", context.Document), [] },
            },
            new OpenApiSecurityRequirement
            {
                { new OpenApiSecuritySchemeReference("ApiToken", context.Document), [] },
            },
        ];
    }
}
