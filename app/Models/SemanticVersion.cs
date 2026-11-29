using System.Globalization;
using System.Text.RegularExpressions;

namespace XPost32Monitor.Models;

/// <summary>
/// Parses the versions the firmware and GitHub print. Two differences from the original:
/// a malformed version is reported as <see cref="IsValid"/> = false instead of throwing,
/// and comparison accepts any number of parts (the firmware can print "0.0.0+hash").
/// </summary>
public sealed partial class SemanticVersion : IComparable<SemanticVersion>
{
    private readonly int[] _parts;

    [GeneratedRegex(@"^(?:v)?(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRegex();

    public SemanticVersion(string? version)
    {
        version ??= string.Empty;

        var match = VersionRegex().Match(version);
        IsValid = match.Success;

        if (!match.Success)
        {
            _parts = [0, 0, 0, 0];
            return;
        }

        _parts = new int[4];
        for (var i = 0; i < 4; i++)
        {
            var group = match.Groups[i + 1];
            _parts[i] = group.Success && int.TryParse(group.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : 0;
        }
    }

    public bool IsValid { get; }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        for (var i = 0; i < 4; i++)
        {
            if (_parts[i] != other._parts[i])
            {
                return _parts[i].CompareTo(other._parts[i]);
            }
        }

        return 0;
    }

    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;

    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;

    public override string ToString() => string.Join('.', _parts);
}
