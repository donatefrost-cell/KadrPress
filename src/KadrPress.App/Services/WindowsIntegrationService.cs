using System.Collections.Specialized;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace KadrPress.App.Services;

public sealed record IntegrationStatus(
    bool ModernWin11MenuInstalled,
    bool ClassicMenuInstalled,
    string InstallDirectory,
    bool IsInstalledCopy);

public sealed class WindowsIntegrationService
{
    public const string DefaultInstallDirName = "KadrPress";

    public static string GetInstallDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", DefaultInstallDirName);

    public static void CopyFileToClipboard(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Файл для копирования не найден.", filePath);

        var col = new StringCollection { filePath };
        Clipboard.SetFileDropList(col);
    }

    public static void CopyTextToClipboard(string text)
    {
        if (!string.IsNullOrEmpty(text))
            Clipboard.SetText(text);
    }

    public static void RevealInExplorer(string filePath)
    {
        if (File.Exists(filePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = true
            });
        }
        else
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
        }
    }

    public static void OpenWithDefaultApp(string filePath)
    {
        if (!File.Exists(filePath)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = filePath,
            UseShellExecute = true
        });
    }

    public static void OpenFolderInExplorer(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        Directory.CreateDirectory(folderPath);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{folderPath}\"",
            UseShellExecute = true
        });
    }

    public static string GetWindowsAccentColorHex()
    {
        try
        {
            using var dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            var raw = dwm?.GetValue("AccentColor");
            if (raw is int iVal)
            {
                uint abgr = unchecked((uint)iVal);
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                return $"#{r:X2}{g:X2}{b:X2}";
            }
        }
        catch { }

        return "#4F8BFF";
    }

    public async Task<IntegrationStatus> GetIntegrationStatusAsync()
    {
        bool classicInstalled = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\SystemFileAssociations\.mp4\shell\KadrPress");
            classicInstalled = key != null;
        }
        catch { }

        bool modernInstalled = false;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell",
                Arguments = "-NoProfile -Command \"if (Get-AppxPackage -Name 'KadrPress.ShellExtension' -ErrorAction SilentlyContinue) { 'INSTALLED' }\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                var outText = await proc.StandardOutput.ReadToEndAsync();
                await proc.WaitForExitAsync();
                modernInstalled = outText.Contains("INSTALLED", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }

        var expectedDir = GetInstallDirectory();
        var currentDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        bool isInstalled = string.Equals(currentDir, expectedDir, StringComparison.OrdinalIgnoreCase);

        return new IntegrationStatus(modernInstalled, classicInstalled, expectedDir, isInstalled);
    }

    public async Task<(bool Success, string Output)> RunInstallerScriptAsync(bool uninstall)
    {
        var scriptName = uninstall ? "uninstall.ps1" : "install.ps1";
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, scriptName),
            Path.Combine(GetInstallDirectory(), scriptName)
        };

        var scriptPath = candidates.FirstOrDefault(File.Exists);
        if (scriptPath == null)
            return (false, $"Скрипт {scriptName} не найден рядом с программой.");

        var escapedPath = scriptPath.Replace("'", "''");
        var psi = new ProcessStartInfo
        {
            FileName = "powershell",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $OutputEncoding = [System.Text.Encoding]::UTF8; & '{escapedPath}'\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc == null) return (false, "Не удалось запустить PowerShell.");

        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        var combined = string.Join("\n", new[] { stdout.Trim(), stderr.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return (proc.ExitCode == 0, combined);
    }
}
