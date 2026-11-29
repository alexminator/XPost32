using System.Globalization;
using System.Text.RegularExpressions;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Turns one firmware line into a decoded code. The lookup order and the name format
/// follow the original monitor, with OS errors added as a pass (the original downloaded
/// oserrors.csv and then never consulted it).
/// </summary>
public sealed partial class CodeDecoder
{
    // The firmware pads flavors to three columns ("SP ", "OS ") and may append the
    // timestamp, so the pattern is not anchored to the end of the line. The code can be
    // shorter than four digits ("SP : 0x2"); the original required 4+ and silently
    // dropped those lines.
    [GeneratedRegex(@"^\s*(?<flavor>SMC|SP|CPU|OS)\s*:\s*0x?(?<code>[0-9a-fA-F]{1,})\b")]
    private static partial Regex CodeLine();

    private readonly MetadataService _metadata;

    public CodeDecoder(MetadataService metadata) => _metadata = metadata;

    public DecodedCode? Decode(string rawLine, ConsoleType console)
    {
        var match = CodeLine().Match(rawLine);
        if (!match.Success)
        {
            return null;
        }

        var flavor = CodeFlavorExtensions.FromCsv(match.Groups["flavor"].Value);
        if (!ulong.TryParse(
                match.Groups["code"].Value,
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out var code))
        {
            return null;
        }

        // 1. Exact code.
        var exact = _metadata.PostCodes.FirstOrDefault(x =>
            x.Code == code &&
            x.Flavor == flavor &&
            x.Bitmask is null &&
            AppliesTo(x.Consoles, console));

        if (exact is not null)
        {
            return new DecodedCode
            {
                Flavor = flavor,
                Code = code,
                Severity = exact.IsError ? CodeSeverity.Error : CodeSeverity.Info,
                Name = $"{flavor.Label()}_{exact.Name}",
                Description = exact.Description,
            };
        }

        // 2. Bitmask entries of postcodes.csv: every bit that matches is a name segment,
        // ordered MSB -> LSB so the result reads like the original.
        var bitmaskMatches = _metadata.PostCodes
            .Where(x =>
                x.Flavor == flavor &&
                x.Bitmask is not null &&
                AppliesTo(x.Consoles, console) &&
                (code & x.Bitmask!.Value) == x.Code)
            .OrderByDescending(x => x.Bitmask!.Value)
            .ToList();

        if (bitmaskMatches.Count > 0)
        {
            return new DecodedCode
            {
                Flavor = flavor,
                Code = code,
                Severity = bitmaskMatches.Any(x => x.IsError) ? CodeSeverity.Error : CodeSeverity.Info,
                Name = $"{flavor.Label()}_{string.Join("_", bitmaskMatches.Select(x => x.Name))}",
                Description = string.Concat(bitmaskMatches.Select(x => x.Description)),
            };
        }

        // 3. OS errors (NTSTATUS values) are exact codes and only make sense for OS flavor.
        var osError = _metadata.OSErrors.FirstOrDefault(x =>
            x.Flavor == flavor &&
            x.Code == code &&
            AppliesTo(x.Consoles, console));

        if (osError is not null)
        {
            return new DecodedCode
            {
                Flavor = flavor,
                Code = code,
                Severity = CodeSeverity.Error,
                Name = $"{flavor.Label()}_{osError.Name}",
                Description = osError.Description,
            };
        }

        // 4. Generic error masks.
        var errorMask = _metadata.ErrorMasks.FirstOrDefault(x =>
            x.Flavor == flavor &&
            AppliesTo(x.Consoles, console) &&
            (code & x.Bitmask) == x.Code);

        if (errorMask is not null)
        {
            return new DecodedCode
            {
                Flavor = flavor,
                Code = code,
                Severity = CodeSeverity.Error,
                Name = $"{flavor.Label()}_{errorMask.Name}_{code:X4}",
                Description = errorMask.Description,
            };
        }

        // Valid code, but the catalogue has nothing to say about it.
        return new DecodedCode { Flavor = flavor, Code = code };
    }

    /// <summary>
    /// A row applies when it names the selected console or is marked ALL. An empty/unknown
    /// console column is treated as generic instead of throwing (the original called
    /// First() on a possibly empty array).
    /// </summary>
    private static bool AppliesTo(ConsoleType[] consoles, ConsoleType console)
    {
        if (consoles.Length == 0)
        {
            return true;
        }

        return consoles.Contains(ConsoleType.All) || consoles.Contains(console);
    }
}
