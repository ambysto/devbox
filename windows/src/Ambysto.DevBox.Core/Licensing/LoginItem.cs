using System;
using System.IO;
using Microsoft.Win32;

namespace Ambysto.DevBox.Core.Licensing;

public sealed class LoginItem
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Ambysto DevBox";

    private readonly string _executablePath;
    private readonly string _keyPath;

    public LoginItem(string executablePath, string keyPath = RunKeyPath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathRooted(executablePath))
        {
            throw new ArgumentException("A rooted executable path is required.", nameof(executablePath));
        }

        if (string.IsNullOrWhiteSpace(keyPath))
        {
            throw new ArgumentException("A registry key path is required.", nameof(keyPath));
        }

        _executablePath = executablePath.Trim();
        _keyPath = keyPath.Trim();
    }

    public bool IsOn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: false);
            var raw = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            var unquoted = raw.Trim().Trim('"');
            return string.Equals(unquoted, _executablePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void TurnOn()
    {
        using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
        key?.SetValue(ValueName, $"\"{_executablePath}\"", RegistryValueKind.String);
    }

    public void TurnOff()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
