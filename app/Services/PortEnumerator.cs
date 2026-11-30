using System.IO.Ports;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Lists serial ports with the friendly name Windows shows in Device Manager, plus
/// the USB identity (VID:PID and instance path) when the registry has it.
///
/// The original queried WMI (System.Management, a NuGet dependency). Reading
/// HKLM\SYSTEM\CurrentControlSet\Enum gives the same "USB Serial Device (COM4)"
/// strings without pulling in a package, and works in the single-file build.
///
/// The instance path is the stable identifier: Windows renumbers COM4 to COM7 when
/// the board moves to another USB port, but USB\VID_303A&amp;PID_1001\&lt;serial&gt; stays.
/// </summary>
public static partial class PortEnumerator
{
    private static readonly string[] EnumRoots = ["USB", "FTDIBUS"];

    [GeneratedRegex(@"(?:^|[^A-Za-z0-9])(COM\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ComInName();

    [GeneratedRegex(@"VID_([0-9A-Fa-f]{4})[&+]PID_([0-9A-Fa-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPid();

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

        var devices = OperatingSystem.IsWindows() ? ReadUsbDevices() : new Dictionary<string, UsbDevice>();

        return names
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                devices.TryGetValue(name, out var device);
                return new PortInfo(name, device?.Description, device?.Vid, device?.Pid, device?.DevicePath);
            })
            .ToList();
    }

    private sealed record UsbDevice(string DevicePath, string Vid, string Pid, string? Description);

    /// <summary>
    /// Walks Enum\USB\&lt;VID_PID&gt;\&lt;instance&gt; and maps each COM port to its USB
    /// identity. Only a couple of hundred keys, read once per refresh.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static Dictionary<string, UsbDevice> ReadUsbDevices()
    {
        var result = new Dictionary<string, UsbDevice>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var rootName in EnumRoots)
            {
                using var root = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{rootName}");
                if (root is null)
                {
                    continue;
                }

                foreach (var vidPidName in root.GetSubKeyNames())
                {
                    var ids = VidPid().Match(vidPidName);
                    if (!ids.Success)
                    {
                        continue;
                    }

                    using var vidPidKey = root.OpenSubKey(vidPidName);
                    if (vidPidKey is null)
                    {
                        continue;
                    }

                    foreach (var instanceName in vidPidKey.GetSubKeyNames())
                    {
                        using var instance = vidPidKey.OpenSubKey(instanceName);
                        if (instance is null)
                        {
                            continue;
                        }

                        var com = TryGetCom(ReadValue(instance, "PortName") ?? ReadValue(instance, "FriendlyName"));
                        if (com is null)
                        {
                            continue;
                        }

                        var description = StripCom(ReadValue(instance, "FriendlyName")
                                                   ?? ReadValue(instance, "DeviceDesc"));

                        result[com] = new UsbDevice(
                            $@"{rootName}\{vidPidName}\{instanceName}",
                            ids.Groups[1].Value.ToUpperInvariant(),
                            ids.Groups[2].Value.ToUpperInvariant(),
                            description);
                    }
                }
            }
        }
        catch (Exception)
        {
            // Registry inaccessible: ports are still listed by name.
        }

        return result;
    }

    /// <summary>PortName lives on the instance key or in its "Device Parameters" child.</summary>
    [SupportedOSPlatform("windows")]
    private static string? ReadValue(RegistryKey key, string name)
    {
        if (key.GetValue(name) is string direct)
        {
            return direct;
        }

        using var parameters = key.OpenSubKey("Device Parameters");
        return parameters?.GetValue(name) as string;
    }

    private static string? TryGetCom(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = ComInName().Match(text);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    private static string? StripCom(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = ComInName().Match(text);
        var trimmed = match.Success ? text[..match.Index] : text;
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed.Trim();
    }
}
