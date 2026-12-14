using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Asisya.Api.Controllers;
using Asisya.Application.Products;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;

namespace Asisya.Api.Infrastructure;

internal sealed class ApiOperationTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var action = context.Description.ActionDescriptor;

        if (!action.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security = [new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(BearerSecuritySchemeTransformer.SchemeName, context.Document)] = [],
            }];
        }

        foreach (var responseType in context.Description.SupportedResponseTypes)
        {
            if (responseType.Type is not null && typeof(ProblemDetails).IsAssignableFrom(responseType.Type) &&
                operation.Responses?.TryGetValue(responseType.StatusCode.ToString(CultureInfo.InvariantCulture), out var item) == true &&
                item is OpenApiResponse { Content.Count: > 0 } response)
            {
                var mediaType = response.Content.Values.First();
                if (responseType.StatusCode == StatusCodes.Status409Conflict && mediaType.Schema is { } problemSchema)
                {
                    mediaType.Schema = new OpenApiSchema
                    {
                        AllOf = [problemSchema],
                        Properties = new Dictionary<string, IOpenApiSchema>
                        {
                            ["code"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Stable conflict reason code." },
                        },
                        Required = new HashSet<string>(StringComparer.Ordinal) { "code" },
                    };
                }

                response.Content = new Dictionary<string, OpenApiMediaType> { ["application/problem+json"] = mediaType };
            }
        }

        if (operation.Parameters is not null && action.Parameters.Any(p => p.ParameterType == typeof(ProductListQuery)))
        {
            foreach (var parameter in operation.Parameters.OfType<OpenApiParameter>())
            {
                if (parameter.In != ParameterLocation.Query || parameter.Name is not { } name)
                {
                    continue;
                }

                parameter.Name = JsonNamingPolicy.CamelCase.ConvertName(name);
                if (parameter.Name == "sortBy" && parameter.Schema is OpenApiSchema schema)
                {
                    schema.Enum = ProductListQuery.SortFieldNames.Select(name => (JsonNode)JsonValue.Create(name)).ToList();
                }
            }
        }

        if (action is ControllerActionDescriptor { ControllerTypeInfo: var controller, ActionName: var productAction }
            && controller.AsType() == typeof(ProductsController))
        {
            var success = productAction switch
            {
                nameof(ProductsController.Get) or nameof(ProductsController.Update) => "200",
                nameof(ProductsController.Create) => "201",
                _ => null,
            };

            if (success is not null && operation.Responses?.TryGetValue(success, out var item) == true
                && item is OpenApiResponse response)
            {
                response.Headers ??= new Dictionary<string, IOpenApiHeader>();
                response.Headers[HeaderNames.ETag] = new OpenApiHeader
                {
                    Description = "Strong product version tag. Send it unchanged in If-Match when updating.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                };
            }

            if (productAction == nameof(ProductsController.Update) && operation.Parameters?.OfType<OpenApiParameter>()
                .FirstOrDefault(p => p.In == ParameterLocation.Header && p.Name == HeaderNames.IfMatch) is { } ifMatch)
            {
                ifMatch.Required = true;
                ifMatch.Description = "Send the quoted product ETag. Wildcards are not accepted.";
            }
        }

        return Task.CompletedTask;
    }
}
