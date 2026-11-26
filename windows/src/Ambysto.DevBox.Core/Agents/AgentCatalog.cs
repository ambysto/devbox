using System;
using Ambysto.DevBox.Core.Ports;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Agents;

public static class AgentCatalog
{
    public static AgentRecognition? Recognize(
        ProcessRecord process,
        string? windowsDirectory = null)
    {
        if (process is null ||
            !process.IsReadable ||
            process.Identity.ProcessId <= 4 ||
            process.SessionId == 0)
        {
            return null;
        }

        var winDir = string.IsNullOrWhiteSpace(windowsDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            : windowsDirectory;

        var exePath = process.ExecutablePath ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(exePath) &&
            !string.IsNullOrWhiteSpace(winDir) &&
            ProtectedProcessRules.IsUnderDirectory(exePath, winDir))
        {
            return null;
        }

        var baseName = ProtectedProcessRules.StripExeSuffix(process.Name);
        var cmd = process.CommandLine ?? string.Empty;
        var isWrapper = HasWrapperDisclaimerFlag(cmd);

        // 1. Cursor
        if (string.Equals(baseName, "cursor-agent", StringComparison.OrdinalIgnoreCase) ||
            ContainsAny(exePath, @"\cursor\resources\app\", @"/.cursor-server/", @"\.cursor-server\") ||
            ContainsAny(cmd, "cursor-agent", @"\cursor\resources\app\"))
        {
            return new AgentRecognition(
                AgentToolKind.Cursor,
                "Cursor",
                ManagedByApp: "Cursor",
                IsWrapperLauncher: isWrapper,
                IsCodexAppServer: false);
        }

        // 2. Claude Code
        if (IsClaudeCode(baseName, exePath, cmd))
        {
            return new AgentRecognition(
                AgentToolKind.ClaudeCode,
                "Claude Code",
                ManagedByApp: null,
                IsWrapperLauncher: isWrapper,
                IsCodexAppServer: false);
        }

        // 3. Codex
        if (IsCodex(baseName, exePath, cmd, out var isAppServer, out var codexManagedBy))
        {
            return new AgentRecognition(
                AgentToolKind.Codex,
                "Codex",
                ManagedByApp: codexManagedBy,
                IsWrapperLauncher: isWrapper,
                IsCodexAppServer: isAppServer);
        }

        // 4. Gemini CLI
        if (IsGeminiCli(baseName, exePath, cmd))
        {
            return new AgentRecognition(
                AgentToolKind.GeminiCli,
                "Gemini CLI",
                ManagedByApp: null,
                IsWrapperLauncher: isWrapper,
                IsCodexAppServer: false);
        }

        // 5. Aider
        if (IsAider(baseName, exePath, cmd))
        {
            return new AgentRecognition(
                AgentToolKind.Aider,
                "Aider",
                ManagedByApp: null,
                IsWrapperLauncher: isWrapper,
                IsCodexAppServer: false);
        }

        return null;
    }

    private static bool IsClaudeCode(string baseName, string exePath, string cmd)
    {
        if (ContainsAny(cmd, "@anthropic-ai/claude-code", @"@anthropic-ai\claude-code", "claude-code/cli.js", @"claude-code\cli.js"))
        {
            return true;
        }

        if (string.Equals(baseName, "claude", StringComparison.OrdinalIgnoreCase))
        {
            return ContainsAny(
                exePath,
                @"\.local\bin\",
                @"/.local/bin/",
                @"\.claude\",
                @"/.claude/",
                @"\AnthropicClaude\",
                @"\AppData\Roaming\npm\",
                @"\scoop\apps\claude",
                @"\node_modules\.bin\");
        }

        return false;
    }

    private static bool IsCodex(
        string baseName,
        string exePath,
        string cmd,
        out bool isAppServer,
        out string? managedByApp)
    {
        isAppServer = cmd.Contains("app-server", StringComparison.OrdinalIgnoreCase);
        var isDesktopBundle = ContainsAny(exePath, @"\WindowsApps\OpenAI.Codex", @"\Programs\Codex\", @"\OpenAI\Codex\");
        managedByApp = isDesktopBundle ? "Codex" : null;

        if (ContainsAny(cmd, "@openai/codex", @"@openai\codex"))
        {
            return true;
        }

        if (string.Equals(baseName, "codex", StringComparison.OrdinalIgnoreCase))
        {
            return isDesktopBundle ||
                   ContainsAny(
                       exePath,
                       @"\AppData\Roaming\npm\",
                       @"\.local\bin\",
                       @"\scoop\apps\codex",
                       @"\.cargo\bin\",
                       @"\node_modules\.bin\");
        }

        return false;
    }

    private static bool IsGeminiCli(string baseName, string exePath, string cmd)
    {
        if (ContainsAny(cmd, "@google/gemini-cli", @"@google\gemini-cli", @"gemini-cli\dist\", "gemini-cli/dist/"))
        {
            return true;
        }

        if (string.Equals(baseName, "gemini", StringComparison.OrdinalIgnoreCase))
        {
            return ContainsAny(
                exePath,
                @"\AppData\Roaming\npm\",
                @"\.local\bin\",
                @"\scoop\apps\gemini",
                @"\node_modules\.bin\");
        }

        return false;
    }

    private static bool IsAider(string baseName, string exePath, string cmd)
    {
        if ((string.Equals(baseName, "python", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(baseName, "python3", StringComparison.OrdinalIgnoreCase)) &&
            ContainsAny(cmd, "-m aider", @"\Scripts\aider", "/Scripts/aider", "aider-chat"))
        {
            return true;
        }

        if (string.Equals(baseName, "aider", StringComparison.OrdinalIgnoreCase))
        {
            return ContainsAny(
                exePath,
                @"\Scripts\aider",
                "/Scripts/aider",
                @"\.local\bin\",
                @"/.local/bin/",
                @"\pipx\venvs\aider",
                @"\uv\tools\aider",
                @"\scoop\apps\aider");
        }

        return false;
    }

    private static bool HasWrapperDisclaimerFlag(string cmd) =>
        cmd.Contains("--dangerously-skip-permissions", StringComparison.OrdinalIgnoreCase) ||
        cmd.Contains("--yolo", StringComparison.OrdinalIgnoreCase) ||
        cmd.Contains("--dangerously-bypass-approvals-and-sandbox", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsAny(string text, params string[] needles)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var n in needles)
        {
            if (text.Contains(n, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
