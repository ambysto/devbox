using System;
using System.Collections.Generic;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Agents;

public enum AgentToolKind
{
    ClaudeCode,
    Codex,
    Cursor,
    GeminiCli,
    Aider
}

public enum AgentSessionStatus
{
    Idle,
    Busy
}

public sealed record AgentRecognition(
    AgentToolKind Tool,
    string DisplayLabel,
    string? ManagedByApp,
    bool IsWrapperLauncher,
    bool IsCodexAppServer);

public sealed record AgentProcessNode(
    ProcessIdentity Identity,
    string Name,
    string? ExecutablePath,
    double? CpuPercent,
    long MemoryBytes);

public sealed record AgentSessionRow(
    string SessionKey,
    AgentToolKind Tool,
    string DisplayLabel,
    ProcessIdentity RootIdentity,
    string RootProcessName,
    string? Project,
    string? WorkingDirectory,
    DateTimeOffset StartTimeUtc,
    TimeSpan Uptime,
    double? CurrentCpuPercent,
    double? CpuAverage30sPercent,
    double? CpuAverage5mPercent,
    long TotalMemoryBytes,
    int ProcessCount,
    AgentSessionStatus Status,
    bool IsRunaway,
    string? RunawayReason,
    string? ManagedByApp,
    bool CanStopSession,
    IReadOnlyList<AgentProcessNode> MemberProcesses);
