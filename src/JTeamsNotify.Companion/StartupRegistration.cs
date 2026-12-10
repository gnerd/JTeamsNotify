using System.Reflection;
using Microsoft.Win32;

namespace JTeamsNotify.Companion;

internal sealed class StartupRegistration
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RegistryValueName = "JTeamsNotify";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            return key?.GetValue(RegistryValueName) is string value
                && value.Equals(GetCommand(), StringComparison.OrdinalIgnoreCase);
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath, writable: true);
        if (enabled)
        {
            key.SetValue(RegistryValueName, GetCommand(), RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(RegistryValueName, throwOnMissingValue: false);
        }
    }

    private static string GetCommand()
    {
        var processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Unable to determine the companion executable path.");
        if (!Path.GetFileNameWithoutExtension(processPath)
            .Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return Quote(processPath);
        }

        var assemblyPath = Assembly.GetEntryAssembly()?.Location
            ?? throw new InvalidOperationException("Unable to determine the companion assembly path.");
        return $"{Quote(processPath)} {Quote(assemblyPath)}";
    }

    private static string Quote(string value)
    {
        return $"\"{value}\"";
    }
}