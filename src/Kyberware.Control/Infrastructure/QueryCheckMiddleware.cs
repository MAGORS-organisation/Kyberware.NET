using System.ComponentModel.DataAnnotations;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Primitives;

namespace Kyberware.Control.Infrastructure;

/// <summary>
/// Refuses a request to the management API whose query string has a parameter that the route does not have, or a value
/// that is not valid. The answer names each of them.
/// </summary>
/// <remarks>
/// <para>
/// The rules come from the parameters of the handler: the name from <c>[FromQuery(Name = "…")]</c>, the form from the
/// type and the limits from <c>[Range]</c>. The OpenAPI document reads the same attributes. A route has no list of
/// names of its own, so there is none to forget. A value that only the handler can check, for example the name of a
/// dimension, is not in this answer.
/// </para>
/// <para>
/// The framework ignores an unknown parameter, and it does not name a parameter whose value it cannot read. Thus the
/// check is before the handler, and before the filter that reserves an idempotency key.
/// </para>
/// </remarks>
internal sealed class QueryCheckMiddleware
{
    private readonly ConditionalWeakTable<Endpoint, QueryRules> _rules = [];
    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next component in the pipeline.</param>
    public QueryCheckMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>Checks the query string, or passes the request on.</summary>
    /// <param name="context">The request, after authorization and rate limiting.</param>
    /// <returns>A task that completes when the request has been handled.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Request.Query.Count > 0
            && ManagementApi.Owns(context.Request)
            && context.GetEndpoint() is { } endpoint)
        {
            Dictionary<string, string[]> errors = _rules
                .GetValue(endpoint, static found => new QueryRules(found))
                .Check(context.Request.Query);

            if (errors.Count > 0)
            {
                return KyberwareProblem.Validation(errors).ExecuteAsync(context);
            }
        }

        return _next(context);
    }
}

/// <summary>Marks the route of a paged list.</summary>
/// <param name="Order">The order of the list, which knows its cursors.</param>
internal sealed record PagedListMetadata(IPageOrder Order);

/// <summary>The query parameters of one route.</summary>
internal sealed class QueryRules
{
    private readonly Dictionary<string, (Type Type, RangeAttribute? Range)> _parameters = new(StringComparer.Ordinal);
    private readonly IPageOrder? _order;

    /// <summary>Reads the rules of a route.</summary>
    /// <param name="endpoint">The route.</param>
    internal QueryRules(Endpoint endpoint)
    {
        foreach (IParameterBindingMetadata parameter in endpoint.Metadata.GetOrderedMetadata<IParameterBindingMetadata>())
        {
            object[] attributes = parameter.ParameterInfo.GetCustomAttributes(inherit: true);

            if (attributes.OfType<IFromQueryMetadata>().FirstOrDefault() is { } query)
            {
                Type type = parameter.ParameterInfo.ParameterType;
                _parameters[query.Name ?? parameter.Name] =
                    (Nullable.GetUnderlyingType(type) ?? type, attributes.OfType<RangeAttribute>().FirstOrDefault());
            }
        }

        _order = endpoint.Metadata.GetMetadata<PagedListMetadata>()?.Order;
    }

    /// <summary>The names of the parameters.</summary>
    internal IReadOnlyCollection<string> Names => _parameters.Keys;

    /// <summary>Checks a query string.</summary>
    /// <param name="query">The query string.</param>
    /// <returns>Per name, what is wrong. Empty when the route can read all of it.</returns>
    internal Dictionary<string, string[]> Check(IQueryCollection query)
    {
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        foreach ((string name, StringValues values) in query)
        {
            string? problem =
                !_parameters.TryGetValue(name, out (Type Type, RangeAttribute? Range) parameter) ? Unknown(name)
                : values.Count != 1 ? "Send this parameter only once."
                : Problem(name, values[0] ?? string.Empty, parameter.Type, parameter.Range);

            if (problem is not null)
            {
                errors[name] = [problem];
            }
        }

        return errors;
    }

    private string Unknown(string name)
    {
        string snake = JsonNamingPolicy.SnakeCaseLower.ConvertName(name);

        return _parameters.ContainsKey(snake) ? "This route has no such parameter. Its name is " + snake + "."
            : _parameters.Count == 0 ? "This route has no query parameters."
            : "This route has no such parameter. It has: " + string.Join(", ", _parameters.Keys) + ".";
    }

    private string? Problem(string name, string value, Type type, RangeAttribute? range)
    {
        if (value.Contains('\0', StringComparison.Ordinal))
        {
            return "The value has the character U+0000, which is not permitted.";
        }

        if (type == typeof(int))
        {
            int least = range?.Minimum as int? ?? int.MinValue;
            int most = range?.Maximum as int? ?? int.MaxValue;

            return !BigInteger.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger number)
                ? "The value must be a whole number."
                : number >= least && number <= most
                    ? null
                    : string.Create(CultureInfo.InvariantCulture, $"The value must be from {least} to {most}.");
        }

        if (type == typeof(bool))
        {
            return bool.TryParse(value, out _) ? null : "The value must be true or false.";
        }

        if (type == typeof(Guid))
        {
            return Guid.TryParse(value, CultureInfo.InvariantCulture, out _) ? null : "The value must be a UUID.";
        }

        if (type == typeof(DateTimeOffset))
        {
            // The framework reads the value again, and it rounds a long fraction up. So it has no time for the last
            // nanosecond of its calendar, which some languages use for "without an end".
            return !Rfc3339.TryParse(value, out _) ? Rfc3339.Expected + " In a query string, + is %2B."
                : DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, out _) ? null
                : "The year must be before 9999.";
        }

        return name == "cursor" && _order?.Accepts(value) == false
            ? "The value is not a cursor of this list. Without this parameter, the list starts with the first page."
            : null;
    }
}
