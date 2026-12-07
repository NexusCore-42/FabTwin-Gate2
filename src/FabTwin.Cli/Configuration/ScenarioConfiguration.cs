using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FabTwin.Contracts;

namespace FabTwin.Cli.Configuration;

public sealed record ScenarioConfiguration(
    int SchemaVersion,
    ulong Seed,
    long UntilMicroseconds,
    int MaxEventsPerTime,
    int MaxDelta,
    ImmutableArray<ScenarioCommand> Commands)
{
    public const int DefaultMaxEventsPerTime = 100_000;
    public const int DefaultMaxDelta = 1_024;

    public static ScenarioConfiguration Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path, new UTF8Encoding(false, true)));
    }

    public static ScenarioConfiguration Parse(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var root = new Dictionary<string, Field>(StringComparer.Ordinal);
        var commands = ImmutableArray.CreateBuilder<ScenarioCommand>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var lines = ReadLines(yaml);

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.Indent != 0)
                throw new ScenarioConfigurationException("Expected a top-level configuration field.", line.Number);

            var (key, field) = ParseField(line.Text, line.Number);
            if (key is not ("schemaVersion" or "seed" or "untilMicroseconds" or "maxEventsPerTime" or "maxDelta" or "commands"))
                throw new ScenarioConfigurationException($"Unknown configuration field '{key}'.", line.Number);

            Add(root, key, field);
            if (key != "commands")
                continue;

            var content = StripPlainComment(field.Text);
            if (content == "[]")
                continue;
            if (content.Length != 0)
                throw new ScenarioConfigurationException("Expected a block command sequence or [].", line.Number);

            var firstCommand = index + 1;
            while (index + 1 < lines.Count && lines[index + 1].Indent > 0)
            {
                var commandLine = lines[++index];
                if (commandLine.Indent != 2 || !commandLine.Text.StartsWith("- ", StringComparison.Ordinal))
                    throw new ScenarioConfigurationException("Expected a command item introduced by two spaces and '- '.", commandLine.Number);

                var fields = new Dictionary<string, Field>(StringComparer.Ordinal);
                AddCommandField(fields, commandLine.Text[2..].TrimStart(), commandLine.Number);
                while (index + 1 < lines.Count && lines[index + 1].Indent > 2)
                {
                    var fieldLine = lines[++index];
                    if (fieldLine.Indent != 4)
                        throw new ScenarioConfigurationException("Expected a command field indented by four spaces.", fieldLine.Number);
                    AddCommandField(fields, fieldLine.Text, fieldLine.Number);
                }

                var idField = Required(fields, "id", commandLine.Number);
                var id = ReadString(idField);
                if (!id.All(IsIdentifierCharacter))
                    throw new ScenarioConfigurationException("Command id must use ASCII letters, digits, '.', '_' or '-'.", idField.Line);
                if (!ids.Add(id))
                    throw new ScenarioConfigurationException($"Duplicate command id '{id}'.", idField.Line);

                var phaseField = Required(fields, "phase", commandLine.Number);
                var phase = ReadString(phaseField) switch
                {
                    "completion" => EventPhase.Completion,
                    "availability" => EventPhase.Availability,
                    "domain" => EventPhase.Domain,
                    _ => throw new ScenarioConfigurationException(
                        "Command phase must be completion, availability or domain.", phaseField.Line),
                };

                commands.Add(new ScenarioCommand(
                    id,
                    ReadNonnegativeInt64(Required(fields, "atMicroseconds", commandLine.Number), "atMicroseconds"),
                    phase,
                    ReadString(Required(fields, "message", commandLine.Number)),
                    fields.TryGetValue("then", out var then) ? ReadString(then) : null,
                    fields.TryGetValue("randomStream", out var stream) ? ReadString(stream) : null));
            }

            if (index < firstCommand)
                throw new ScenarioConfigurationException("Use commands: [] for a scenario without commands.", line.Number);
        }

        Required(root, "commands");
        var schema = Required(root, "schemaVersion");
        if (ReadNonnegativeInt64(schema, "schemaVersion") != 1)
            throw new ScenarioConfigurationException("Only schemaVersion 1 is supported.", schema.Line);

        var seed = Required(root, "seed");
        if (!ulong.TryParse(StripPlainComment(seed.Text), NumberStyles.None, CultureInfo.InvariantCulture, out var seedValue))
            throw new ScenarioConfigurationException("seed must be a decimal unsigned 64-bit integer.", seed.Line);

        return new ScenarioConfiguration(
            1,
            seedValue,
            ReadNonnegativeInt64(Required(root, "untilMicroseconds"), "untilMicroseconds"),
            ReadLimit(root, "maxEventsPerTime", DefaultMaxEventsPerTime, minimum: 1),
            ReadLimit(root, "maxDelta", DefaultMaxDelta, minimum: 0),
            commands.ToImmutable());
    }

    internal static List<YamlLine> ReadLines(string yaml)
    {
        var lines = new List<YamlLine>();
        using var reader = new StringReader(yaml.TrimStart('\uFEFF'));
        for (var number = 1; reader.ReadLine() is { } raw; number++)
        {
            var indent = 0;
            while (indent < raw.Length && raw[indent] == ' ')
                indent++;

            var text = raw[indent..];
            if (text.StartsWith('\t'))
                throw new ScenarioConfigurationException("Tabs cannot indent YAML.", number);
            if (text.Any(character => character < ' ' && character != '\t'))
                throw new ScenarioConfigurationException("The input contains a non-printable control character.", number);
            if (!string.IsNullOrWhiteSpace(text) && text[0] != '#')
                lines.Add(new YamlLine(number, indent, text));
        }
        if (lines.Count > 0 && lines[0].Indent == 0 && StripPlainComment(lines[0].Text) == "---")
            lines.RemoveAt(0);
        if (lines.Count > 0 && lines[^1].Indent == 0 && StripPlainComment(lines[^1].Text) == "...")
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    internal static (string Key, Field Field) ParseField(string text, int line)
    {
        var separator = text.IndexOf(':');
        if (separator <= 0 || (separator + 1 < text.Length && !char.IsWhiteSpace(text[separator + 1])))
            throw new ScenarioConfigurationException("Expected a YAML field of the form key: value.", line);
        return (text[..separator], new Field(text[(separator + 1)..].Trim(), line));
    }

    private static void AddCommandField(Dictionary<string, Field> fields, string text, int line)
    {
        var (key, field) = ParseField(text, line);
        if (key is not ("id" or "atMicroseconds" or "phase" or "message" or "then" or "randomStream"))
            throw new ScenarioConfigurationException($"Unknown command field '{key}'.", line);
        Add(fields, key, field);
    }

    internal static void Add(Dictionary<string, Field> fields, string key, Field field)
    {
        if (!fields.TryAdd(key, field))
            throw new ScenarioConfigurationException($"Duplicate field '{key}'.", field.Line);
    }

    internal static Field Required(Dictionary<string, Field> fields, string key, int? line = null) =>
        fields.TryGetValue(key, out var field)
            ? field
            : throw new ScenarioConfigurationException($"Missing required field '{key}'.", line);

    internal static long ReadNonnegativeInt64(Field field, string name)
    {
        if (!long.TryParse(StripPlainComment(field.Text), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            throw new ScenarioConfigurationException($"{name} must be a nonnegative decimal 64-bit integer.", field.Line);
        return value;
    }

    internal static int ReadLimit(Dictionary<string, Field> fields, string key, int defaultValue, int minimum)
    {
        if (!fields.TryGetValue(key, out var field))
            return defaultValue;

        var value = ReadNonnegativeInt64(field, key);
        if (value < minimum || value > int.MaxValue)
            throw new ScenarioConfigurationException($"{key} is outside the supported 32-bit range.", field.Line);
        return (int)value;
    }

    internal static string ReadString(Field field)
    {
        var text = field.Text;
        var value = text.Length == 0 ? "" : text[0] switch
        {
            '\'' => ReadQuoted(field, '\''),
            '"' => ReadQuoted(field, '"'),
            _ => ReadPlain(field),
        };
        if (string.IsNullOrWhiteSpace(value))
            throw new ScenarioConfigurationException("Expected a nonempty text value.", field.Line);
        return value;
    }

    private static string ReadPlain(Field field)
    {
        var value = StripPlainComment(field.Text);
        if (value.Length == 0)
            return value;
        if ("&*![{}]|>%@,\u0060]".Contains(value[0]) ||
            (value[0] is '-' or '?' or ':' && (value.Length == 1 || char.IsWhiteSpace(value[1]))))
            throw new ScenarioConfigurationException("Unsupported YAML construct. Quote this value if it is text.", field.Line);

        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == ':' && (i + 1 == value.Length || char.IsWhiteSpace(value[i + 1])))
                throw new ScenarioConfigurationException("Quote text containing a mapping separator.", field.Line);
        }
        return value;
    }

    private static string ReadQuoted(Field field, char quote)
    {
        var text = field.Text;
        for (var i = 1; i < text.Length; i++)
        {
            if (quote == '"' && text[i] == '\\')
            {
                i++;
                continue;
            }
            if (text[i] != quote)
                continue;
            if (quote == '\'' && i + 1 < text.Length && text[i + 1] == '\'')
            {
                i++;
                continue;
            }
            if (i + 1 < text.Length &&
                (!char.IsWhiteSpace(text[i + 1]) || StripPlainComment(text[(i + 1)..].TrimStart()).Length != 0))
                throw new ScenarioConfigurationException("Unexpected text after a quoted value.", field.Line);

            if (quote == '\'')
                return text[1..i].Replace("''", "'", StringComparison.Ordinal);
            try
            {
                return JsonSerializer.Deserialize<string>(text[..(i + 1)])!;
            }
            catch (JsonException exception)
            {
                throw new ScenarioConfigurationException("Invalid escape in a double-quoted value.", field.Line, exception);
            }
        }
        throw new ScenarioConfigurationException("Unterminated quoted value.", field.Line);
    }

    internal static string StripPlainComment(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '#' && (i == 0 || char.IsWhiteSpace(text[i - 1])))
                return text[..i].TrimEnd();
        }
        return text.TrimEnd();
    }

    private static bool IsIdentifierCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-';

    internal readonly record struct YamlLine(int Number, int Indent, string Text);
    internal readonly record struct Field(string Text, int Line);
}

public sealed record ScenarioCommand(
    string Id, long AtMicroseconds, EventPhase Phase, string Message, string? Then, string? RandomStream);

public sealed class ScenarioConfigurationException(string message, int? line = null, Exception? innerException = null)
    : FormatException(line is null ? message : $"YAML line {line}: {message}", innerException)
{
    public int? Line { get; } = line;
}
