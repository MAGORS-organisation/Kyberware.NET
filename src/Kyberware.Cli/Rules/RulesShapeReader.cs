using System.Globalization;
using System.Text.Json.Nodes;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Checks a YAML tree against <see cref="RulesSchema"/> and turns it into the JSON the API reads
/// (§3.2 steps 4 to 6), recording where every rule, field and list item is.
/// </summary>
/// <remarks>
/// <para>
/// Scalars become JSON the way the API means them, not the way YAML 1.1 would: quoted, literal and
/// folded scalars are strings; a plain <c>~</c>, <c>null</c>, <c>Null</c>, <c>NULL</c> or empty
/// scalar is null; every other plain scalar in a string field is its literal text, so <c>NO</c>,
/// <c>18</c>, <c>1.10</c> and <c>true</c> stay strings. Whole numbers (<c>percent</c>,
/// <c>hours_utc</c>, <c>days_of_week_utc</c>) may be plain or quoted. Enumerations are written in
/// their canonical spelling, and instants are checked with <see cref="RuleTime"/>.
/// </para>
/// <para>
/// A field is recorded at its key, a list item at the item, so a problem points at the line the
/// user has to change.
/// </para>
/// </remarks>
internal static class RulesShapeReader
{
    /// <summary>Reads the rules list of a document.</summary>
    /// <param name="root">The root node, not a null scalar.</param>
    /// <param name="problems">Receives the shape problems.</param>
    /// <param name="positions">Receives the position of every path that was read.</param>
    /// <returns>The JSON array of rules; meaningful only when no problem was added.</returns>
    public static JsonArray? Read(
        RulesYamlNode root, List<RuleProblem> problems, Dictionary<string, (int Line, int Column)> positions)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(problems);
        ArgumentNullException.ThrowIfNull(positions);

        RulesShapeContext context = new(problems, positions);
        switch (root.Kind)
        {
            case RulesYamlNodeKind.Sequence:
                context.Record(RulesSchema.RulesKey, root);
                return ReadRules(root, context);

            case RulesYamlNodeKind.Mapping:
                return ReadRootMapping(root, context);

            default:
                context.Problem(RulesSchema.RulesKey, RulesSchema.RootMessage, root);
                return null;
        }
    }

    /// <summary>Reads a root mapping, whose only key is <c>rules</c>.</summary>
    /// <param name="root">The root mapping.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON array of rules, or <see langword="null"/>.</returns>
    private static JsonArray? ReadRootMapping(RulesYamlNode root, RulesShapeContext context)
    {
        RulesYamlNode? rules = null;
        foreach ((RulesYamlNode key, RulesYamlNode value) in root.Entries)
        {
            string name = key.Value ?? string.Empty;
            if (string.Equals(name, RulesSchema.RulesKey, StringComparison.Ordinal))
            {
                context.Record(RulesSchema.RulesKey, key);
                rules = value;
            }
            else
            {
                context.Problem(RulesSchema.RulesKey, RulesSchema.UnknownField(name, RulesSchema.RootKeys), key);
            }
        }

        if (rules is null)
        {
            // An unknown key already says that "rules" is the key to use.
            if (root.Entries.Count == 0)
            {
                context.Problem(RulesSchema.RulesKey, RulesSchema.RootMessage, root);
            }

            return null;
        }

        if (rules.IsNull)
        {
            return new JsonArray();
        }

        if (rules.Kind != RulesYamlNodeKind.Sequence)
        {
            context.Problem(RulesSchema.RulesKey, RulesSchema.ExpectedList, rules);
            return null;
        }

        return ReadRules(rules, context);
    }

    /// <summary>Reads the list of rules.</summary>
    /// <param name="list">The sequence of rules.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON array of rules.</returns>
    private static JsonArray ReadRules(RulesYamlNode list, RulesShapeContext context)
    {
        JsonArray rules = new();
        for (int i = 0; i < list.Items.Count; i++)
        {
            RulesYamlNode item = list.Items[i];
            string path = Index(RulesSchema.RulesKey, i);
            context.Record(path, item);
            if (item.Kind != RulesYamlNodeKind.Mapping)
            {
                context.Problem(path, RulesSchema.ExpectedMapping, item);
                continue;
            }

            Append(rules, ReadRule(item, path, context));
        }

        return rules;
    }

    /// <summary>Reads one rule: <c>id</c> and <c>then</c> required, <c>when</c> optional.</summary>
    /// <param name="node">The rule mapping.</param>
    /// <param name="path">The path of the rule, <c>rules[i]</c>.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON object of the rule.</returns>
    private static JsonObject ReadRule(RulesYamlNode node, string path, RulesShapeContext context)
    {
        JsonObject rule = new();
        bool hasId = false;
        bool hasThen = false;
        foreach ((RulesYamlNode key, RulesYamlNode value) in node.Entries)
        {
            string name = key.Value ?? string.Empty;
            string fieldPath = path + "." + name;
            switch (name)
            {
                case "id":
                    hasId = true;
                    context.Record(fieldPath, key);

                    // A null id stays in the document so that the server's own check names it.
                    rule["id"] = ReadString(value, fieldPath, context);
                    break;

                case "when":
                    context.Record(fieldPath, key);
                    Set(rule, "when", ReadCondition(value, fieldPath, context));
                    break;

                case "then":
                    hasThen = true;
                    context.Record(fieldPath, key);
                    Set(rule, "then", ReadAction(value, fieldPath, context));
                    break;

                default:
                    context.Problem(fieldPath, RulesSchema.UnknownField(name, RulesSchema.RuleKeys), key);
                    break;
            }
        }

        if (!hasId)
        {
            context.Problem(path, RulesSchema.MissingField("id"), node);
        }

        if (!hasThen)
        {
            context.Problem(path, RulesSchema.MissingField("then"), node);
        }

        return rule;
    }

    /// <summary>Reads a <c>when</c> mapping; null means the default rule.</summary>
    /// <param name="node">The value of <c>when</c>.</param>
    /// <param name="path">The path, <c>rules[i].when</c>.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON object, or <see langword="null"/> for a null or invalid value.</returns>
    private static JsonObject? ReadCondition(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.IsNull)
        {
            return null;
        }

        if (node.Kind != RulesYamlNodeKind.Mapping)
        {
            context.Problem(path, RulesSchema.ExpectedMapping, node);
            return null;
        }

        JsonObject when = new();
        foreach ((RulesYamlNode key, RulesYamlNode value) in node.Entries)
        {
            string name = key.Value ?? string.Empty;
            string fieldPath = path + "." + name;
            if (RulesSchema.IsOneOf(RulesSchema.ConditionListKeys, name))
            {
                context.Record(fieldPath, key);
                Set(when, name, ReadStringList(value, fieldPath, context));
            }
            else if (RulesSchema.IsOneOf(RulesSchema.ConditionVersionKeys, name))
            {
                context.Record(fieldPath, key);
                Set(when, name, ReadVersion(value, fieldPath, context));
            }
            else if (string.Equals(name, "time_window", StringComparison.Ordinal))
            {
                context.Record(fieldPath, key);
                Set(when, name, ReadTimeWindow(value, fieldPath, context));
            }
            else if (string.Equals(name, "ab", StringComparison.Ordinal))
            {
                context.Record(fieldPath, key);
                Set(when, name, ReadAb(value, fieldPath, context));
            }
            else
            {
                context.Problem(fieldPath, RulesSchema.UnknownField(name, RulesSchema.ConditionKeys), key);
            }
        }

        return when;
    }

    /// <summary>Reads a list of strings; a single value is read as a one-item list.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path of the list.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON array, or <see langword="null"/> for a null or invalid value.</returns>
    private static JsonArray? ReadStringList(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.IsNull)
        {
            return null;
        }

        switch (node.Kind)
        {
            case RulesYamlNodeKind.Scalar:
                context.Record(Index(path, 0), node);
                return OneItem(JsonValue.Create(node.Value));

            case RulesYamlNodeKind.Mapping:
                context.Problem(path, RulesSchema.ExpectedList, node);
                return null;
        }

        JsonArray list = new();
        for (int k = 0; k < node.Items.Count; k++)
        {
            RulesYamlNode item = node.Items[k];
            string itemPath = Index(path, k);
            context.Record(itemPath, item);
            if (item.Kind != RulesYamlNodeKind.Scalar)
            {
                context.Problem(itemPath, RulesSchema.ExpectedScalar, item);
                continue;
            }

            Append(list, item.IsNull ? null : JsonValue.Create(item.Value));
        }

        return list;
    }

    /// <summary>Reads a version predicate (<c>eq</c>, <c>gt</c>, <c>gte</c>, <c>lt</c>, <c>lte</c>).</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path, <c>rules[i].when.os_version</c> or <c>…app_version</c>.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON object, or <see langword="null"/> for a null or invalid value.</returns>
    private static JsonObject? ReadVersion(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.IsNull)
        {
            return null;
        }

        if (node.Kind != RulesYamlNodeKind.Mapping)
        {
            context.Problem(path, RulesSchema.ExpectedMapping, node);
            return null;
        }

        JsonObject predicate = new();
        foreach ((RulesYamlNode key, RulesYamlNode value) in node.Entries)
        {
            string name = key.Value ?? string.Empty;
            string fieldPath = path + "." + name;
            if (RulesSchema.IsOneOf(RulesSchema.VersionKeys, name))
            {
                context.Record(fieldPath, key);
                Set(predicate, name, ReadString(value, fieldPath, context));
            }
            else
            {
                context.Problem(fieldPath, RulesSchema.UnknownField(name, RulesSchema.VersionKeys), key);
            }
        }

        return predicate;
    }

    /// <summary>Reads a <c>time_window</c> mapping.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path, <c>rules[i].when.time_window</c>.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON object, or <see langword="null"/> for a null or invalid value.</returns>
    private static JsonObject? ReadTimeWindow(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.IsNull)
        {
            return null;
        }

        if (node.Kind != RulesYamlNodeKind.Mapping)
        {
            context.Problem(path, RulesSchema.ExpectedMapping, node);
            return null;
        }

        JsonObject window = new();
        foreach ((RulesYamlNode key, RulesYamlNode value) in node.Entries)
        {
            string name = key.Value ?? string.Empty;
            string fieldPath = path + "." + name;
            if (RulesSchema.IsOneOf(RulesSchema.TimeWindowInstantKeys, name))
            {
                context.Record(fieldPath, key);
                Set(window, name, ReadInstant(value, fieldPath, context));
            }
            else if (RulesSchema.IsOneOf(RulesSchema.TimeWindowKeys, name))
            {
                context.Record(fieldPath, key);
                Set(window, name, ReadNumberList(value, fieldPath, context));
            }
            else
            {
                context.Problem(fieldPath, RulesSchema.UnknownField(name, RulesSchema.TimeWindowKeys), key);
            }
        }

        return window;
    }

    /// <summary>Reads the list of A/B variants.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path, <c>rules[i].when.ab</c>.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON array, or <see langword="null"/> for a null or invalid value.</returns>
    private static JsonArray? ReadAb(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.IsNull)
        {
            return null;
        }

        if (node.Kind != RulesYamlNodeKind.Sequence)
        {
            context.Problem(path, RulesSchema.ExpectedList, node);
            return null;
        }

        JsonArray variants = new();
        for (int j = 0; j < node.Items.Count; j++)
        {
            RulesYamlNode item = node.Items[j];
            string itemPath = Index(path, j);
            context.Record(itemPath, item);
            if (item.Kind != RulesYamlNodeKind.Mapping)
            {
                context.Problem(itemPath, RulesSchema.ExpectedMapping, item);
                continue;
            }

            JsonObject variant = new();
            bool hasVariant = false;
            bool hasPercent = false;
            foreach ((RulesYamlNode key, RulesYamlNode value) in item.Entries)
            {
                string name = key.Value ?? string.Empty;
                string fieldPath = itemPath + "." + name;
                switch (name)
                {
                    case "variant":
                        hasVariant = true;
                        context.Record(fieldPath, key);
                        variant["variant"] = ReadString(value, fieldPath, context);
                        break;

                    case "percent":
                        hasPercent = true;
                        context.Record(fieldPath, key);
                        Set(variant, name, ReadNumber(value, fieldPath, context));
                        break;

                    default:
                        context.Problem(fieldPath, RulesSchema.UnknownField(name, RulesSchema.AbKeys), key);
                        break;
                }
            }

            if (!hasVariant)
            {
                context.Problem(itemPath, RulesSchema.MissingField("variant"), item);
            }

            if (!hasPercent)
            {
                context.Problem(itemPath, RulesSchema.MissingField("percent"), item);
            }

            Append(variants, variant);
        }

        return variants;
    }

    /// <summary>Reads a <c>then</c> mapping: <c>action</c> required, the URLs and the interstitial mode optional.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path, <c>rules[i].then</c>.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON object, or <see langword="null"/> for an invalid value.</returns>
    private static JsonObject? ReadAction(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.Kind != RulesYamlNodeKind.Mapping)
        {
            context.Problem(path, RulesSchema.ExpectedMapping, node);
            return null;
        }

        JsonObject then = new();
        bool hasAction = false;
        foreach ((RulesYamlNode key, RulesYamlNode value) in node.Entries)
        {
            string name = key.Value ?? string.Empty;
            string fieldPath = path + "." + name;
            if (string.Equals(name, "action", StringComparison.Ordinal))
            {
                hasAction = true;
                context.Record(fieldPath, key);
                Set(then, name, ReadEnum(value, fieldPath, RulesSchema.Actions, RulesSchema.UnknownAction, context, required: true));
            }
            else if (string.Equals(name, "interstitial", StringComparison.Ordinal))
            {
                context.Record(fieldPath, key);
                Set(
                    then,
                    name,
                    ReadEnum(value, fieldPath, RulesSchema.InterstitialModes, RulesSchema.UnknownInterstitial, context, required: false));
            }
            else if (RulesSchema.IsOneOf(RulesSchema.ActionStringKeys, name))
            {
                context.Record(fieldPath, key);
                Set(then, name, ReadString(value, fieldPath, context));
            }
            else
            {
                context.Problem(fieldPath, RulesSchema.UnknownField(name, RulesSchema.ActionKeys), key);
            }
        }

        if (!hasAction)
        {
            context.Problem(path, RulesSchema.MissingField("action"), node);
        }

        return then;
    }

    /// <summary>Reads an enumeration value and writes it in its canonical spelling.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path of the field.</param>
    /// <param name="allowed">The canonical values.</param>
    /// <param name="unknown">Builds the message for a value that is not allowed.</param>
    /// <param name="context">The problems and positions.</param>
    /// <param name="required">Whether a null value counts as a missing field (else it means the default).</param>
    /// <returns>The JSON string, or <see langword="null"/>.</returns>
    private static JsonValue? ReadEnum(
        RulesYamlNode node,
        string path,
        IReadOnlyList<string> allowed,
        Func<string, string> unknown,
        RulesShapeContext context,
        bool required)
    {
        if (node.Kind != RulesYamlNodeKind.Scalar)
        {
            context.Problem(path, RulesSchema.ExpectedScalar, node);
            return null;
        }

        if (node.IsNull)
        {
            if (required)
            {
                context.Problem(path, RulesSchema.MissingField(path[(path.LastIndexOf('.', StringComparison.Ordinal) + 1)..]), node);
            }

            return null;
        }

        string text = node.Value ?? string.Empty;
        string? canonical = RulesSchema.NormalizeEnum(text, allowed);
        if (canonical is null)
        {
            context.Problem(path, unknown(text), node);
            return null;
        }

        return JsonValue.Create(canonical);
    }

    /// <summary>Reads a single string value.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path of the field.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON string, or <see langword="null"/> for a null or invalid value.</returns>
    private static JsonValue? ReadString(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.Kind != RulesYamlNodeKind.Scalar)
        {
            context.Problem(path, RulesSchema.ExpectedScalar, node);
            return null;
        }

        return node.IsNull ? null : JsonValue.Create(node.Value);
    }

    /// <summary>Reads a time window instant with <see cref="RuleTime.TryParse(string, out DateTimeOffset)"/>.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path of the field.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON instant, or <see langword="null"/> for a null or invalid value.</returns>
    private static JsonValue? ReadInstant(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.Kind != RulesYamlNodeKind.Scalar)
        {
            context.Problem(path, RulesSchema.ExpectedScalar, node);
            return null;
        }

        if (node.IsNull)
        {
            return null;
        }

        if (!RuleTime.TryParse(node.Value ?? string.Empty, out DateTimeOffset instant))
        {
            context.Problem(path, RuleTime.OffsetRequired, node);
            return null;
        }

        return JsonValue.Create(instant);
    }

    /// <summary>Reads a list of whole numbers; a single value is read as a one-item list.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path of the list.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON array, or <see langword="null"/> for a null or invalid value.</returns>
    private static JsonArray? ReadNumberList(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.IsNull)
        {
            return null;
        }

        switch (node.Kind)
        {
            case RulesYamlNodeKind.Scalar:
                string itemPath = Index(path, 0);
                context.Record(itemPath, node);
                return OneItem(ReadNumber(node, itemPath, context));

            case RulesYamlNodeKind.Mapping:
                context.Problem(path, RulesSchema.ExpectedList, node);
                return null;
        }

        JsonArray list = new();
        for (int k = 0; k < node.Items.Count; k++)
        {
            RulesYamlNode item = node.Items[k];
            string elementPath = Index(path, k);
            context.Record(elementPath, item);
            Append(list, ReadNumber(item, elementPath, context));
        }

        return list;
    }

    /// <summary>Reads a whole number, plain or quoted: an optional sign and ASCII digits within 32 bits.</summary>
    /// <param name="node">The value.</param>
    /// <param name="path">The path of the field or item.</param>
    /// <param name="context">The problems and positions.</param>
    /// <returns>The JSON number, or <see langword="null"/> after a problem.</returns>
    private static JsonValue? ReadNumber(RulesYamlNode node, string path, RulesShapeContext context)
    {
        if (node.Kind == RulesYamlNodeKind.Scalar && !node.IsNull && TryParseWholeNumber(node.Value, out int number))
        {
            return JsonValue.Create(number);
        }

        context.Problem(path, RulesSchema.ExpectedWholeNumber, node);
        return null;
    }

    /// <summary>Whether a text is <c>^[-+]?[0-9]+$</c> and fits in 32 bits.</summary>
    /// <param name="text">The text.</param>
    /// <param name="number">The number.</param>
    /// <returns><see langword="true"/> for a whole number.</returns>
    private static bool TryParseWholeNumber(string? text, out int number)
    {
        number = 0;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        int start = text[0] is '+' or '-' ? 1 : 0;
        if (start == text.Length)
        {
            return false;
        }

        for (int i = start; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i]))
            {
                return false;
            }
        }

        return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>Sets a member when the value is present.</summary>
    /// <param name="target">The object.</param>
    /// <param name="name">The member name.</param>
    /// <param name="value">The value, or <see langword="null"/> to leave the member out.</param>
    private static void Set(JsonObject target, string name, JsonNode? value)
    {
        if (value is not null)
        {
            target[name] = value;
        }
    }

    /// <summary>Appends a node to an array (a JSON null for <see langword="null"/>).</summary>
    /// <param name="target">The array.</param>
    /// <param name="value">The node.</param>
    private static void Append(JsonArray target, JsonNode? value) => target.Add(value);

    /// <summary>Creates an array of one node.</summary>
    /// <param name="value">The node.</param>
    /// <returns>The array.</returns>
    private static JsonArray OneItem(JsonNode? value)
    {
        JsonArray array = new();
        Append(array, value);
        return array;
    }

    /// <summary>The path of a list item.</summary>
    /// <param name="path">The path of the list.</param>
    /// <param name="index">The 0-based index.</param>
    /// <returns><c>path[index]</c>.</returns>
    private static string Index(string path, int index) => string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");
}
