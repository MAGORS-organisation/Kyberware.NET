using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;

namespace Kyberware.Domain.Contracts;

/// <summary>
/// What the body of a <c>PATCH</c> says about one member: nothing, <see langword="null"/>, or a new value.
/// </summary>
/// <typeparam name="T">
/// The type of the member. It is nullable when a client can clear the member, for example <c>DateTimeOffset?</c>.
/// </typeparam>
/// <remarks>
/// The default is an absent member, so a member that nobody sets changes nothing. In JSON, the member has the value itself:
/// <see cref="Change.UseValues"/> is a part of <see cref="KyberwareJson.Configure"/>.
/// </remarks>
public readonly record struct Change<T> : IChange
{
    internal Change(T value)
    {
        IsGiven = true;
        Value = value;
    }

    /// <summary>Whether the member is in the body, also as <see langword="null"/>.</summary>
    public bool IsGiven { get; }

    /// <summary>The value in the body. Without the member, it is the default of the type.</summary>
    public T? Value { get; }

    /// <inheritdoc />
    Type IChange.ValueType => typeof(T);

    /// <inheritdoc />
    object? IChange.Value => Value;

    /// <summary>The value after the change.</summary>
    /// <param name="stored">The value before the change.</param>
    /// <returns>The value in the body, or <paramref name="stored"/> when the member is absent.</returns>
    public T Or(T stored) => IsGiven ? Value! : stored;

    /// <inheritdoc />
    object IChange.With(object? value) => new Change<T>((T)value!);
}

/// <summary>Makes the members of a <c>PATCH</c> body, and their JSON contract.</summary>
public static class Change
{
    /// <summary>What a client is told that sends <c>null</c> for a member that must have a value.</summary>
    public const string CannotBeNull = "The value cannot be null. Leave the member out if it must not change.";

    /// <summary>Gives the member this value. <see langword="null"/> clears it.</summary>
    /// <typeparam name="T">The type of the member.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>The change.</returns>
    public static Change<T> To<T>(T value) => new(value);

    /// <summary>
    /// Gives a member that can be cleared this value. <see langword="null"/> does not clear it here: the member is then absent.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value, or <see langword="null"/>, for example for an option that the user did not give.</param>
    /// <returns>The change.</returns>
    public static Change<T?> IfNotNull<T>(T? value) => value is null ? default : new Change<T?>(value);

    /// <summary>The names of the members that a <c>PATCH</c> body has, as they are in JSON. A member that it clears is one of them.</summary>
    /// <typeparam name="T">The type of the body.</typeparam>
    /// <param name="body">The body.</param>
    /// <returns>The names, in the order of the type.</returns>
    public static IReadOnlyList<string> GivenMembers<T>(T body)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(body);

        return
        [
            .. from member in typeof(T).GetProperties()
               where member.GetValue(body) is IChange { IsGiven: true }
               select KyberwareJson.Default.PropertyNamingPolicy!.ConvertName(member.Name),
        ];
    }

    /// <summary>
    /// Lets the serializer read and write each member of the type <see cref="Change{T}"/> as its value.
    /// </summary>
    /// <param name="type">The contract of a type.</param>
    /// <remarks>
    /// A converter could do the same, but an error in the value would then not have the name of the member, and the OpenAPI
    /// document would not have the type of the value.
    /// </remarks>
    public static void UseValues(JsonTypeInfo type)
    {
        ArgumentNullException.ThrowIfNull(type);

        for (int i = 0; type.Kind == JsonTypeInfoKind.Object && i < type.Properties.Count; i++)
        {
            if (typeof(IChange).IsAssignableFrom(type.Properties[i].PropertyType))
            {
                type.Properties[i] = AsValue(type, type.Properties[i]);
            }
        }
    }

    private static JsonPropertyInfo AsValue(JsonTypeInfo type, JsonPropertyInfo member)
    {
        IChange absent = (IChange)RuntimeHelpers.GetUninitializedObject(member.PropertyType);
        Func<object, object?> get = member.Get!;
        Action<object, object?> set = member.Set!;
        bool canBeNull = absent.ValueType.IsValueType
            ? Nullable.GetUnderlyingType(absent.ValueType) is not null
            : new NullabilityInfoContext().Create((PropertyInfo)member.AttributeProvider!).GenericTypeArguments[0].WriteState
                != NullabilityState.NotNull;

        JsonPropertyInfo value = type.CreateJsonPropertyInfo(absent.ValueType, member.Name);
        value.AttributeProvider = member.AttributeProvider;
        value.Get = body => ((IChange)get(body)!).Value;
        value.Set = (body, given) =>
            set(body, given is not null || canBeNull ? absent.With(given) : throw new JsonException(CannotBeNull));
        value.ShouldSerialize = (body, _) => ((IChange)get(body)!).IsGiven;

        // The OpenAPI document reads these two. The serializer accepts them only for a type that can be null.
        if (!absent.ValueType.IsValueType)
        {
            value.IsGetNullable = canBeNull;
            value.IsSetNullable = canBeNull;
        }

        return value;
    }
}

/// <summary>A <see cref="Change{T}"/> of any type.</summary>
internal interface IChange
{
    /// <summary>The type of the member.</summary>
    Type ValueType { get; }

    /// <summary>Whether the member is in the body.</summary>
    bool IsGiven { get; }

    /// <summary>The value in the body.</summary>
    object? Value { get; }

    /// <summary>A change of the same type with this value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The change.</returns>
    object With(object? value);
}
