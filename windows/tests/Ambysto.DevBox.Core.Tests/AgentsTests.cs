using System;
using System.Collections.Generic;
using Ambysto.DevBox.Core.Agents;
using Ambysto.Kit.Processes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.DevBox.Core.Tests;

[TestClass]
public sealed class AgentsTests
{
    private const string TestSid = "S-1-5-21-1000-2000-3000-1001";
    private const string WindowsDir = @"C:\Windows";

    private static ProcessRecord MakeProcess(
        int pid,
        string name,
        string? exePath,
        string? commandLine,
        int? parentPid = null,
        int sessionId = 1,
        long memoryBytes = 100L * 1024L * 1024L)
    {
        var counters = new ProcessCounters(memoryBytes, 1_000_000_000L, 0L, 0L);
        return ProcessRecord.Readable(
            new ProcessIdentity(pid, 133700000000000000L + pid),
            parentPid,
            name,
            sessionId,
            TestSid,
            exePath,
            @"C:\Users\alice\work\my-project",
            commandLine,
            Array.Empty<string>(),
            counters);
    }

    [TestMethod]
    public void AgentCatalog_RecognizesFiveToolsAndRejectsSystemAndDecoyPaths()
    {
        var claudeNative = MakeProcess(
            101,
            "claude.exe",
            @"C:\Users\alice\.local\bin\claude.exe",
            @"C:\Users\alice\.local\bin\claude.exe");
        var recClaude = AgentCatalog.Recognize(claudeNative, WindowsDir);
        Assert.IsNotNull(recClaude);
        Assert.AreEqual(AgentToolKind.ClaudeCode, recClaude.Tool);
        Assert.AreEqual("Claude Code", recClaude.DisplayLabel);

        var codexServer = MakeProcess(
            102,
            "codex.exe",
            @"C:\Users\alice\AppData\Roaming\npm\codex.exe",
            "codex.exe app-server");
        var recCodex = AgentCatalog.Recognize(codexServer, WindowsDir);
        Assert.IsNotNull(recCodex);
        Assert.AreEqual(AgentToolKind.Codex, recCodex.Tool);
        Assert.IsTrue(recCodex.IsCodexAppServer);

        var cursorWorker = MakeProcess(
            103,
            "cursor-agent.exe",
            @"C:\Users\alice\AppData\Local\Programs\cursor\resources\app\bin\cursor-agent.exe",
            "cursor-agent.exe --worker");
        var recCursor = AgentCatalog.Recognize(cursorWorker, WindowsDir);
        Assert.IsNotNull(recCursor);
        Assert.AreEqual(AgentToolKind.Cursor, recCursor.Tool);
        Assert.AreEqual("Cursor", recCursor.ManagedByApp);

        var geminiCli = MakeProcess(
            104,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            @"node ""C:\Users\alice\AppData\Roaming\npm\node_modules\@google\gemini-cli\dist\index.js""");
        var recGemini = AgentCatalog.Recognize(geminiCli, WindowsDir);
        Assert.IsNotNull(recGemini);
        Assert.AreEqual(AgentToolKind.GeminiCli, recGemini.Tool);
        Assert.AreEqual("Gemini CLI", recGemini.DisplayLabel);

        var aiderCli = MakeProcess(
            105,
            "aider.exe",
            @"C:\Users\alice\AppData\Local\Programs\Python\Python312\Scripts\aider.exe",
            "aider --model sonnet");
        var recAider = AgentCatalog.Recognize(aiderCli, WindowsDir);
        Assert.IsNotNull(recAider);
        Assert.AreEqual(AgentToolKind.Aider, recAider.Tool);
        Assert.AreEqual("Aider", recAider.DisplayLabel);

        // Reject Session 0
        var session0Claude = MakeProcess(
            201,
            "claude.exe",
            @"C:\Users\alice\.local\bin\claude.exe",
            "claude.exe",
            sessionId: 0);
        Assert.IsNull(AgentCatalog.Recognize(session0Claude, WindowsDir));

        // Reject C:\Windows system binaries
        var systemClaude = MakeProcess(
            202,
            "claude.exe",
            @"C:\Windows\System32\claude.exe",
            "claude.exe");
        Assert.IsNull(AgentCatalog.Recognize(systemClaude, WindowsDir));

        // Reject unrelated decoy path with no recognized install folder or CLI package marker
        var decoyClaude = MakeProcess(
            203,
            "claude.exe",
            @"C:\Random\claude.exe",
            @"C:\Random\claude.exe");
        Assert.IsNull(AgentCatalog.Recognize(decoyClaude, WindowsDir));
    }

    [TestMethod]
    public void SessionBuilder_RollsUpNearestRootFoldsWrapperHandlesOrphanedCodexAndFlagsMemoryRunaway()
    {
        // 1. Cursor root (300) -> Claude wrapper (--dangerously-skip-permissions, 301) -> Claude main (302) -> MCP child (303)
        // Claude wrapper + main + MCP child must form ONE Claude Code session (3 processes), NOT rolled into Cursor!
        var cursorRoot = MakeProcess(
            300,
            "cursor-agent.exe",
            @"C:\Users\alice\AppData\Local\Programs\cursor\resources\app\bin\cursor-agent.exe",
            "cursor-agent.exe",
            memoryBytes: 200L * 1024L * 1024L);
        var claudeWrapper = MakeProcess(
            301,
            "claude.exe",
            @"C:\Users\alice\.local\bin\claude.exe",
            "claude.exe --dangerously-skip-permissions",
            parentPid: 300,
            memoryBytes: 50L * 1024L * 1024L);
        var claudeMain = MakeProcess(
            302,
            "claude.exe",
            @"C:\Users\alice\.local\bin\claude.exe",
            "claude.exe",
            parentPid: 301,
            memoryBytes: 3L * 1024L * 1024L * 1024L);
        var mcpWorker = MakeProcess(
            303,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node mcp-server.js",
            parentPid: 302,
            memoryBytes: 2L * 1024L * 1024L * 1024L); // Total for Claude session = 50MB + 3GB + 2GB > 4 GiB -> runaway!

        // 2. Orphaned codex app-server (parent PID 99999 not in snapshot) -> CanStopSession = true
        var orphanCodex = MakeProcess(
            400,
            "codex.exe",
            @"C:\Users\alice\AppData\Local\Microsoft\WindowsApps\OpenAI.Codex_123\codex.exe",
            "codex.exe app-server",
            parentPid: null,
            memoryBytes: 120L * 1024L * 1024L);

        var allProcs = new List<ProcessRecord> { cursorRoot, claudeWrapper, claudeMain, mcpWorker, orphanCodex };
        var sampled = new List<SampledProcess>();
        foreach (var p in allProcs)
        {
            sampled.Add(new SampledProcess(p, null, null, null, null, null, null, false));
        }

        var sample = new ProcessSample(sampled, allProcs, 0, 1_000_000_000L);
        var tracker = new AgentActivityTracker();
        var nowUtc = new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

        var sessions = SessionBuilder.BuildSessions(sample, nowUtc, tracker, @"C:\Users\alice", WindowsDir);
        Assert.AreEqual(3, sessions.Count);

        var cursorSession = FindSessionByTool(sessions, AgentToolKind.Cursor);
        Assert.AreEqual("Cursor", cursorSession.ManagedByApp);
        Assert.IsFalse(cursorSession.CanStopSession);
        Assert.AreEqual(1, cursorSession.ProcessCount);

        var claudeSession = FindSessionByTool(sessions, AgentToolKind.ClaudeCode);
        Assert.IsTrue(claudeSession.CanStopSession);
        Assert.AreEqual(3, claudeSession.ProcessCount);
        Assert.IsTrue(claudeSession.IsRunaway, "Expected memory > 4 GiB to flag session as runaway.");

        var codexSession = FindSessionByTool(sessions, AgentToolKind.Codex);
        Assert.IsNull(codexSession.ManagedByApp);
        Assert.IsTrue(codexSession.CanStopSession);
    }

    [TestMethod]
    public void AgentActivityTracker_EnforcesFirstSampleGuardBusy30sAndRunaway10mCoverage()
    {
        var tracker = new AgentActivityTracker();
        var t0 = new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

        // 1. First reading (intervalSeconds == null) is never Busy or Runaway
        var first = tracker.RecordAndEvaluate("s1", t0, intervalSeconds: null, totalCpuPercent: 99.0);
        Assert.AreEqual(AgentSessionStatus.Idle, first.Status);
        Assert.IsFalse(first.IsCpuRunaway);
        Assert.IsNull(first.Avg30s);
        Assert.IsNull(first.Avg5m);

        // 2. 30-second window > 10% -> Busy
        var busyEval = tracker.RecordAndEvaluate("s1", t0.AddSeconds(10), intervalSeconds: 10.0, totalCpuPercent: 25.0);
        Assert.AreEqual(AgentSessionStatus.Busy, busyEval.Status);
        Assert.IsFalse(busyEval.IsCpuRunaway);
        Assert.IsNotNull(busyEval.Avg30s);
        Assert.IsTrue(busyEval.Avg30s.Value > 10.0);

        // 3. 10-minute window with < 90% coverage (e.g. 480s out of 600s) at 95% CPU -> IsCpuRunaway == false
        var tRun = t0;
        for (var i = 0; i < 8; i++)
        {
            tRun = tRun.AddSeconds(60);
            var partial = tracker.RecordAndEvaluate("s-runaway", tRun, intervalSeconds: 60.0, totalCpuPercent: 95.0);
            Assert.IsFalse(partial.IsCpuRunaway, $"Coverage {(i + 1) * 60}s < 540s must not trigger runaway.");
        }

        // 4. 9th minute reaches 540s (90% of 600s) at 95% CPU -> IsCpuRunaway == true
        tRun = tRun.AddSeconds(60);
        var fullCoverage = tracker.RecordAndEvaluate("s-runaway", tRun, intervalSeconds: 60.0, totalCpuPercent: 95.0);
        Assert.IsTrue(fullCoverage.IsCpuRunaway);
        Assert.AreEqual(AgentSessionStatus.Busy, fullCoverage.Status);
    }

    private static AgentSessionRow FindSessionByTool(IReadOnlyList<AgentSessionRow> sessions, AgentToolKind tool)
    {
        foreach (var s in sessions)
        {
            if (s.Tool == tool)
            {
                return s;
            }
        }

        Assert.Fail($"Session for tool {tool} was not found.");
        return null!;
    }
}
