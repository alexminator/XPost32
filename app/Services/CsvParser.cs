using System.Globalization;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Minimal RFC 4180 reader. The catalogue CSVs are plain: comma separated, double-quoted
/// fields, doubles quotes to escape, CRLF line endings. Avoiding CsvHelper keeps the app
/// dependency-free (and the single-file exe small).
/// </summary>
public static class CsvParser
{
    public static List<string[]> ReadRows(string text)
    {
        var rows = new List<string[]>();
        var fields = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(field.ToString());
                    field.Clear();
                    rows.Add(fields.ToArray());
                    fields.Clear();
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString());
            rows.Add(fields.ToArray());
        }

        return rows;
    }

    public static List<PostCodeDefinition> ParsePostCodes(string csv) =>
        ReadTable(csv, "postcodes", row => new PostCodeDefinition
        {
            Consoles = ParseConsoles(row("Console")),
            Flavor = CodeFlavorExtensions.FromCsv(row("Type")),
            Code = ParseHex(row("Code")) ?? 0,
            Bitmask = ParseHex(row("Bitmask")),
            IsError = ParseBool(row("IsError")),
            Name = row("Name"),
            Description = row("Description"),
        });

    public static List<ErrorMaskDefinition> ParseErrorMasks(string csv) =>
        ReadTable(csv, "errormasks", row => new ErrorMaskDefinition
        {
            Consoles = ParseConsoles(row("Console")),
            Flavor = CodeFlavorExtensions.FromCsv(row("Type")),
            Bitmask = ParseHex(row("Bitmask")) ?? 0,
            Code = ParseHex(row("Code")) ?? 0,
            Name = row("Name"),
            Description = row("Description"),
        });

    public static List<OSErrorDefinition> ParseOSErrors(string csv) =>
        ReadTable(csv, "oserrors", row => new OSErrorDefinition
        {
            Consoles = ParseConsoles(row("Console")),
            Flavor = CodeFlavorExtensions.FromCsv(row("Type")),
            Code = ParseHex(row("Code")) ?? 0,
            Name = row("Name"),
            Description = row("Description"),
        });

    private static List<T> ReadTable<T>(string csv, string what, Func<Func<string, string>, T> map)
    {
        var result = new List<T>();
        var rows = ReadRows(csv);
        if (rows.Count == 0)
        {
            return result;
        }

        var header = rows[0]
            .Select((name, index) => (Name: name.Trim().Trim('"').ToLowerInvariant(), Index: index))
            .GroupBy(x => x.Name)
            .ToDictionary(g => g.Key, g => g.First().Index);

        for (var r = 1; r < rows.Count; r++)
        {
            var values = rows[r];
            if (values.Length == 0 || values.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            string Get(string column) =>
                header.TryGetValue(column.ToLowerInvariant(), out var index) && index < values.Length
                    ? values[index]
                    : string.Empty;

            try
            {
                result.Add(map(Get));
            }
            catch (Exception)
            {
                // One malformed row must not discard the rest of the catalogue.
            }
        }

        _ = what;
        return result;
    }

    private static ConsoleType[] ParseConsoles(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return [];
        }

        return csv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ConsoleTypeExtensions.FromCsv)
            .ToArray();
    }

    private static ulong? ParseHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }

        return ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static bool ParseBool(string? text) =>
        text?.Trim().Trim('"').ToLowerInvariant() is "1" or "true" or "yes";
}
