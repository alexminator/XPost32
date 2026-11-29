using System.IO.Ports;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Lists serial ports with the friendly name Windows shows in Device Manager.
///
/// The original queried WMI (System.Management, a NuGet dependency). Reading
/// HKLM\SYSTEM\CurrentControlSet\Enum gives the same "USB Serial Device (COM4)" strings
/// without pulling in a package, and works in the single-file build.
/// </summary>
public static partial class PortEnumerator
{
    private static readonly string[] EnumRoots = ["USB", "FTDIBUS"];

    [GeneratedRegex(@"\((COM\d+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex ComInName();

    public static IReadOnlyList<PortInfo> GetPorts()
    {
        string[] names;
        try
        {
            names = SerialPort.GetPortNames();
        }
        catch (Exception)
        {
            return [];
        }

        var descriptions = OperatingSystem.IsWindows() ? ReadFriendlyNames() : new Dictionary<string, string>();

        return names
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => new PortInfo(name, descriptions.GetValueOrDefault(name)))
            .ToList();
    }

    [SupportedOSPlatform("windows")]
    private static Dictionary<string, string> ReadFriendlyNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var rootName in EnumRoots)
            {
                using var root = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{rootName}");
                if (root is null)
                {
                    continue;
                }

                Scan(root, depth: 3, result);
            }
        }
        catch (Exception)
        {
            // Registry inaccessible: ports are still listed by name.
        }

        return result;
    }

    [SupportedOSPlatform("windows")]
    private static void Scan(RegistryKey key, int depth, Dictionary<string, string> result)
    {
        foreach (var childName in key.GetSubKeyNames())
        {
            using var child = key.OpenSubKey(childName);
            if (child is null)
            {
                continue;
            }

            foreach (var valueName in new[] { "FriendlyName", "DeviceDesc", "PortName" })
            {
                if (child.GetValue(valueName) is not string text)
                {
                    continue;
                }

                var match = ComInName().Match(text);
                if (match.Success)
                {
                    // Keep the device description without the "(COMx)" suffix.
                    result[match.Groups[1].Value] = text[..match.Index].Trim();
                }
            }

            if (depth > 0)
            {
                Scan(child, depth - 1, result);
            }
        }
    }
}
